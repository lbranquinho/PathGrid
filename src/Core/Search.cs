using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    // O que se procura no nome. Sem * nem ?, o nome tem de conter o texto; com um deles, o nome inteiro tem de casar com
    // o molde (* vale por qualquer trecho, ? por um caractere). Nos dois modos, sem diferenciar maiúsculas nem acentos.
    public sealed class SearchPattern
    {
        public readonly string Text;        // como foi digitado, sem os espaços das pontas
        public readonly bool Wildcards;
        readonly string _folded;            // minúsculo e sem acento
        readonly string _foldedNoExt;       // molde terminado em ".*": o mesmo sem esse fim (casa o nome sem extensão), ou null

        SearchPattern(string text, bool wildcards, string folded)
        {
            Text = text;
            Wildcards = wildcards;
            _folded = folded;
            if (wildcards && folded.Length > 2 && folded.EndsWith(".*", StringComparison.Ordinal))
                _foldedNoExt = folded.Substring(0, folded.Length - 2);
        }

        // null quando o texto não serve; error diz por quê.
        public static SearchPattern Parse(string text, out string error)
        {
            error = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0) { error = SearchRules.TextEmpty; return null; }
            if (t.IndexOfAny(Forbidden) >= 0) { error = SearchRules.TextBadChars; return null; }
            bool wild = t.IndexOf('*') >= 0 || t.IndexOf('?') >= 0;
            return new SearchPattern(t, wild, Fold(t));
        }

        // O que um nome de arquivo não pode ter (fora * e ?, que aqui são os coringas).
        static readonly char[] Forbidden = { '\\', '/', ':', '"', '<', '>', '|' };

        public bool Matches(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = Fold(name);
            if (!Wildcards) return n.IndexOf(_folded, StringComparison.Ordinal) >= 0;
            // como no Windows: "*.*" casa tudo e "nome.*" casa também "nome", sem extensão
            return Wild(_folded, n) || (_foldedNoExt != null && n.IndexOf('.') < 0 && Wild(_foldedNoExt, n));
        }

        // Só ASCII (quase todos os nomes): minúsculas sem passar pela normalização do Unicode.
        static string Fold(string s)
        {
            bool upper = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 128) return ListModel.Fold(s);
                if (c >= 'A' && c <= 'Z') upper = true;
            }
            return upper ? s.ToLowerInvariant() : s;
        }

        // O molde p contra o nome s inteiro, os dois já minúsculos e sem acento. Sem recursão: ao falhar depois de um *,
        // volta a ele e dá mais um caractere para ele engolir.
        static bool Wild(string p, string s)
        {
            int i = 0, j = 0, star = -1, mark = 0;
            while (i < s.Length)
            {
                if (j < p.Length && p[j] != '*' && (p[j] == '?' || p[j] == s[i])) { i++; j++; }
                else if (j < p.Length && p[j] == '*') { star = j++; mark = i; }
                else if (star >= 0) { j = star + 1; i = ++mark; }
                else return false;
            }
            while (j < p.Length && p[j] == '*') j++;
            return j == p.Length;
        }
    }

    // O andamento de uma busca. A thread da busca escreve; qualquer thread lê.
    public sealed class SearchProgress
    {
        long _seen, _skipped, _matches;
        volatile bool _truncated;
        readonly List<string> _skippedPaths = new List<string>();

        public long FoldersSeen { get { return Interlocked.Read(ref _seen); } }         // pastas listadas até o fim
        public long FoldersSkipped { get { return Interlocked.Read(ref _skipped); } }   // pastas que não puderam ser listadas
        public long Matches { get { return Interlocked.Read(ref _matches); } }
        public bool Truncated { get { return _truncated; } }                            // parou no limite de resultados

        // As primeiras pastas puladas e o motivo de cada uma (até Tuning.SearchSkippedKept), para o registro.
        public IList<string> SkippedPaths { get { lock (_skippedPaths) return _skippedPaths.ToArray(); } }

        internal void Seen() { Interlocked.Increment(ref _seen); }
        internal void Found(int n) { Interlocked.Add(ref _matches, n); }
        internal void Truncate() { _truncated = true; }

        internal void Skip(string dir, Exception why)
        {
            Interlocked.Increment(ref _skipped);
            lock (_skippedPaths)
                if (_skippedPaths.Count < Tuning.SearchSkippedKept) _skippedPaths.Add(dir + ": " + (why == null ? "" : why.Message));
        }
    }

    public enum SearchState { Running, Done, Cancelled }

    // A busca por nome a partir de uma pasta, descendo às subpastas. Roda inteira na thread de quem chama (nunca a da
    // interface) e entrega os achados conforme aparecem.
    public static class FolderSearch
    {
        // A lista de uma pasta para no meio quando o limite de resultados chega.
        sealed class LimitReached : Exception { }

        // found recebe cada grupo de itens achados (nunca vazio), na ordem em que as pastas são listadas. tick roda depois
        // de cada pasta, achando ou não: quem mostra o andamento junta os achados e solta de tempos em tempos.
        // includeHidden false: itens ocultos e de sistema ficam fora, e as pastas ocultas não são percorridas.
        // Junção e link simbólico de pasta aparecem como achado, mas nunca são percorridos (não há laço). A pasta que não
        // pôde ser listada (sem permissão, caminho longo demais, sumiu) é contada como pulada e a busca continua; o que
        // ela entregou antes de falhar vale. Cancelada, lança OperationCanceledException. Um erro lançado por found ou
        // por tick não é da pasta: sai daqui como veio (é falha da busca, não "pasta pulada").
        public static void Run(ILocation loc, string root, SearchPattern pattern, bool includeHidden, SearchProgress progress,
                               Action<IList<Item>> found, Action tick, CancellationToken ct)
        {
            if (loc == null) throw new ArgumentNullException("loc");
            if (pattern == null) throw new ArgumentNullException("pattern");
            if (progress == null) throw new ArgumentNullException("progress");
            var pending = new Stack<string>();   // pastas por listar; a de cima é a próxima
            var subdirs = new List<string>();
            Exception fromFound = null;   // o que found lançou, para não ser confundido com falha da listagem
            pending.Push(root);
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = pending.Pop();
                subdirs.Clear();
                try
                {
                    loc.List(dir, delegate(IList<Item> chunk)
                    {
                        ct.ThrowIfCancellationRequested();
                        List<Item> hits = null;
                        for (int i = 0; i < chunk.Count; i++)
                        {
                            Item it = chunk[i];
                            if (it == null) continue;
                            string name = it.Name ?? "";
                            if (PathUtil.IsTempName(name)) it.Flags |= ItemFlags.Hidden;   // temporário de uma cópia em andamento
                            if (!includeHidden && (it.Flags & (ItemFlags.Hidden | ItemFlags.System)) != 0) continue;
                            if (it.IsDir && (it.Flags & ItemFlags.DirLink) == 0) subdirs.Add(it.Path);
                            if (!pattern.Matches(name)) continue;
                            if (hits == null) hits = new List<Item>();
                            hits.Add(it);
                        }
                        if (hits == null) return;
                        long room = Tuning.SearchMaxResults - progress.Matches;
                        bool full = hits.Count >= room;
                        if (hits.Count > room) hits.RemoveRange((int)Math.Max(0, room), hits.Count - (int)Math.Max(0, room));
                        if (hits.Count > 0)
                        {
                            progress.Found(hits.Count);
                            if (found != null)
                            {
                                try { found(hits); }
                                catch (Exception ex)
                                {
                                    fromFound = ex;
                                    throw;
                                }
                            }
                        }
                        if (full) throw new LimitReached();
                    }, ct);
                    progress.Seen();
                }
                catch (LimitReached)
                {
                    progress.Truncate();
                    if (tick != null) tick();
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // o erro é de quem recebe os achados (mesmo que o local o tenha embrulhado): a busca falha com ele
                    if (fromFound != null)
                    {
                        if (ReferenceEquals(ex, fromFound)) throw;
                        throw new InvalidOperationException(fromFound.Message, fromFound);
                    }
                    // um aparelho que cancela a própria leitura quando o pedido é cancelado não vira "pasta pulada"
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    progress.Skip(dir, ex);
                }
                for (int i = subdirs.Count - 1; i >= 0; i--) pending.Push(subdirs[i]);   // na ordem da listagem
                if (tick != null) tick();
            }
        }
    }

    // Os textos da busca e as contas que dá para testar sem a janela.
    public static class SearchRules
    {
        public const string TextEmpty = "Digite o que procurar. Use * e ? como coringas.";
        public const string TextBadChars = "O nome procurado não pode ter \\ / : \" < > |.";
        public const string TextNotInComputer = "Abra uma pasta para buscar dentro dela.";
        public const string TextNotInResults = "Não disponível nos resultados da busca. Use \"Abrir local do item\" (Ctrl+Enter) para ir à pasta.";
        public const string TextOtherIsResults = "O outro painel mostra resultados de busca. Escolha uma pasta nele.";
        public const string TextPickOne = "Selecione um resultado para abrir o local dele.";
        public const string TextHint = "Enter busca nas subpastas · Esc fecha · * e ? são coringas";
        public const string TextMenuSearch = "Buscar nesta pasta (Ctrl+F)";
        public const string TextMenuShowInFolder = "Abrir local do item (Ctrl+Enter)";
        public const string TextMenuClose = "Fechar a busca (Esc)";
        public const string TextColumnFolder = "Pasta";
        public const string TextHere = "(esta pasta)";

        // A linha da busca: "Buscando “x”… 12 resultados · 340 pastas vistas · 2 puladas".
        public static string Status(string pattern, SearchState state, SearchProgress p)
        {
            return Status(pattern, state, p.Matches, p.FoldersSeen, p.FoldersSkipped, p.Truncated);
        }

        public static string Status(string pattern, SearchState state, long matches, long seen, long skipped, bool truncated)
        {
            string head;
            if (state == SearchState.Running) head = "Buscando “" + pattern + "”… ";
            else if (truncated) head = "Busca por “" + pattern + "” parou no limite: ";
            else if (state == SearchState.Cancelled) head = "Busca por “" + pattern + "” cancelada: ";
            else head = "Busca por “" + pattern + "” concluída: ";
            return head + Format.Count(matches) + (matches == 1 ? " resultado" : " resultados") +
                " · " + Format.Count(seen) + (seen == 1 ? " pasta vista" : " pastas vistas") +
                " · " + Format.Count(skipped) + (skipped == 1 ? " pulada" : " puladas");
        }

        // Onde o item está, a partir da pasta da busca: "2021\Praia", ou TextHere para a própria pasta. Um caminho que
        // não fica dentro dela (não deveria acontecer) aparece inteiro.
        public static string RelativeFolder(string searchRoot, string itemDir)
        {
            string root = (searchRoot ?? "").TrimEnd('\\'), dir = (itemDir ?? "").TrimEnd('\\');
            if (string.Equals(root, dir, StringComparison.OrdinalIgnoreCase)) return TextHere;
            if (dir.Length > root.Length + 1 && dir[root.Length] == '\\' && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return dir.Substring(root.Length + 1);
            return itemDir ?? "";
        }

        // Dois resultados de pastas diferentes podem ter o mesmo nome; copiados juntos para uma pasta só, um ficaria por
        // cima do outro. Devolve o primeiro nome repetido da seleção (sem diferenciar maiúsculas), ou null.
        public static string RepeatedName(IList<Item> items)
        {
            if (items == null) return null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Item it in items)
            {
                string name = it == null ? null : it.Name ?? PathUtil.Name(it.Path ?? "");
                if (!string.IsNullOrEmpty(name) && !seen.Add(name)) return name;
            }
            return null;
        }

        public static string TextSameNames(string name)
        {
            return "Há mais de um item selecionado com o nome “" + name + "”. Copie ou mova um de cada vez.";
        }

        // A pasta de um item da lista de resultados.
        public static string FolderOf(Item it)
        {
            if (it == null) return "";
            return it.Dir ?? PathUtil.Parent(it.Path ?? "");
        }
    }
}
