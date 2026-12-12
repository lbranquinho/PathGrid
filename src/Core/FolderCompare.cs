using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    // O que a comparação concluiu sobre um nome. NotCompared nunca vale por "igual": é o que não deu para saber.
    public enum CompareState { Same, Different, OnlyLeft, OnlyRight, Folder, NotCompared }

    // O motivo, para os diferentes e para os não comparados.
    public enum CompareWhy
    {
        None,
        Size,            // diferentes: tamanhos diferentes, datas iguais
        LeftNewer,       // diferentes: o da esquerda tem a data mais nova
        RightNewer,      // diferentes: o da direita tem a data mais nova
        Content,         // diferentes: mesmo tamanho e mesma data, conteúdo diferente
        Kind,            // diferentes: arquivo de um lado, pasta do outro
        ReadFailed,      // não comparado: o conteúdo não pôde ser lido
        CloudOnly,       // não comparado: só na nuvem, e ler o conteúdo baixaria o arquivo
        HiddenPair,      // não comparado: o par do outro lado está oculto e os ocultos estão escondidos
        DuplicateName,   // não comparado: do mesmo lado há dois nomes que só diferem em maiúsculas
        ChangedInRead,   // não comparado: o arquivo mudou enquanto o conteúdo era lido (ou já não era o da listagem)
        Pending          // não comparado: esperando a leitura do conteúdo (nunca fica num resultado entregue)
    }

    public sealed class CompareOptions
    {
        public bool Content;           // arquivos de mesmo tamanho são comparados pelo conteúdo (resumo XXH64)
        public bool IgnoreHourShift;   // datas a horas inteiras exatas uma da outra contam como iguais (fuso, horário de verão)
        public bool ShowHidden;        // false: itens ocultos e de sistema ficam fora, como na lista do painel
    }

    // Um nome e o que há dele de cada lado. Left e Right são os itens como estavam quando a comparação os leu.
    public sealed class CompareRow
    {
        public Item Left, Right;
        public CompareState State;
        public CompareWhy Why;
        public string Error;               // ReadFailed: o que a leitura disse
        public bool StaleLeft, StaleRight; // o item deste lado mudou, sumiu ou apareceu depois da comparação (CompareResult.Refresh)

        public bool Stale { get { return StaleLeft || StaleRight; } }
        public string Name { get { return Left != null ? Left.Name : Right != null ? Right.Name : null; } }
    }

    // O andamento da leitura do conteúdo, lido pela interface de tempos em tempos.
    public sealed class CompareProgress
    {
        int _filesDone, _filesTotal;
        long _bytesDone, _bytesTotal;

        public int FilesDone { get { return Volatile.Read(ref _filesDone); } }
        public int FilesTotal { get { return Volatile.Read(ref _filesTotal); } }
        public long BytesDone { get { return Interlocked.Read(ref _bytesDone); } }
        public long BytesTotal { get { return Interlocked.Read(ref _bytesTotal); } }

        internal void Start(int files, long bytes)
        {
            Volatile.Write(ref _filesTotal, files);
            Interlocked.Exchange(ref _bytesTotal, bytes);
        }

        internal void FileDone() { Interlocked.Increment(ref _filesDone); }
        internal void AddBytes(long n) { Interlocked.Add(ref _bytesDone, n); }
    }

    // A comparação não pôde nem começar; a mensagem já está pronta para a linha de estado.
    public sealed class CompareException : Exception
    {
        public CompareException(string message) : base(message) { }
    }

    public sealed class CompareResult
    {
        public readonly List<CompareRow> Rows = new List<CompareRow>();
        public readonly bool Content;
        public readonly bool ShowHidden;   // a comparação foi feita com os ocultos à mostra
        public int Same, Different, OnlyLeft, OnlyRight, Folders, NotCompared;
        public int HiddenSkipped;   // itens ocultos deixados de fora (os dois lados somados)

        // por lado, pelo nome exato; _fold junta os dois lados sem diferenciar maiúsculas
        readonly Dictionary<string, CompareRow> _left = new Dictionary<string, CompareRow>(StringComparer.Ordinal);
        readonly Dictionary<string, CompareRow> _right = new Dictionary<string, CompareRow>(StringComparer.Ordinal);
        readonly Dictionary<string, List<CompareRow>> _fold = new Dictionary<string, List<CompareRow>>(StringComparer.OrdinalIgnoreCase);
        // ocultos deixados de fora: conhecidos (não são "item novo" numa releitura)
        readonly HashSet<string> _skippedLeft = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _skippedRight = new HashSet<string>(StringComparer.Ordinal);
        int _newLeft, _newRight;
        internal readonly List<CompareRow> Pending = new List<CompareRow>();

        internal CompareResult(bool content, bool showHidden)
        {
            Content = content;
            ShowHidden = showHidden;
        }

        internal void Add(CompareRow row)
        {
            Rows.Add(row);
            if (row.Left != null) _left[row.Left.Name ?? ""] = row;
            if (row.Right != null) _right[row.Right.Name ?? ""] = row;
            string name = row.Name ?? "";
            List<CompareRow> same;
            if (!_fold.TryGetValue(name, out same)) _fold[name] = same = new List<CompareRow>(1);
            same.Add(row);
        }

        internal void Skip(bool left, Item it)
        {
            (left ? _skippedLeft : _skippedRight).Add(it.Name ?? "");
            HiddenSkipped++;
        }

        internal void Count()
        {
            Same = Different = OnlyLeft = OnlyRight = Folders = NotCompared = 0;
            foreach (CompareRow r in Rows)
                switch (r.State)
                {
                    case CompareState.Same: Same++; break;
                    case CompareState.Different: Different++; break;
                    case CompareState.OnlyLeft: OnlyLeft++; break;
                    case CompareState.OnlyRight: OnlyRight++; break;
                    case CompareState.Folder: Folders++; break;
                    default: NotCompared++; break;
                }
        }

        // A linha de um item mostrado num painel, ou null: o item não entrou na comparação, ou ele (ou o par dele) mudou
        // depois dela. Uma linha velha não é mostrada como "igual".
        public CompareRow Find(bool left, Item shown)
        {
            if (shown == null) return null;
            CompareRow row;
            if (!(left ? _left : _right).TryGetValue(shown.Name ?? "", out row) || row.Stale) return null;
            return Changed(left ? row.Left : row.Right, shown) ? null : row;
        }

        // Com os ocultos escondidos, passar a oculto (ou deixar de ser) também muda o que a comparação diria do item.
        bool Changed(Item then, Item now)
        {
            if (then.IsDir != now.IsDir) return true;
            if (!ShowHidden && FolderCompare.Visible(then, false) != FolderCompare.Visible(now, false)) return true;
            return FolderCompare.FileChanged(then, now);
        }

        // Depois que um painel relê a pasta: now são todos os itens dela (com os ocultos). Marca como velhas as linhas
        // cujo item deste lado mudou ou sumiu, e as do nome de um item que apareceu. Refeito a cada chamada: um item
        // que voltou a ser o que era deixa de ser velho.
        public void Refresh(bool left, IList<Item> now)
        {
            var map = left ? _left : _right;
            var skipped = left ? _skippedLeft : _skippedRight;
            var names = new Dictionary<string, Item>(StringComparer.Ordinal);
            if (now != null)
                foreach (Item it in now)
                    if (it != null) names[it.Name ?? ""] = it;
            foreach (CompareRow row in Rows)
            {
                Item then = left ? row.Left : row.Right;
                bool stale = false;
                if (then != null)
                {
                    Item n;
                    stale = !names.TryGetValue(then.Name ?? "", out n) || Changed(then, n);
                }
                if (left) row.StaleLeft = stale;
                else row.StaleRight = stale;
            }
            int fresh = 0;
            foreach (KeyValuePair<string, Item> p in names)
            {
                if (map.ContainsKey(p.Key)) continue;
                // um oculto deixado de fora que continua oculto não é novidade; se ficou à vista, é
                if (skipped.Contains(p.Key) && !FolderCompare.Visible(p.Value, ShowHidden)) continue;
                // O nome pode ter linha: do outro lado como "só aqui" (deixou de ser verdade), ou deste lado com outras
                // maiúsculas (o item mudou de nome). A linha fica velha e é ela que conta; sem linha, é um item novo.
                List<CompareRow> same;
                if (_fold.TryGetValue(p.Key, out same))
                    foreach (CompareRow row in same)
                        if (left) row.StaleLeft = true;
                        else row.StaleRight = true;
                else fresh++;
            }
            if (left) _newLeft = fresh;
            else _newRight = fresh;
        }

        // Quantos nomes mudaram depois da comparação: linhas velhas e itens que apareceram sem linha (cada nome uma vez).
        public int ChangedSince
        {
            get
            {
                int n = _newLeft + _newRight;
                foreach (CompareRow r in Rows)
                    if (r.Stale) n++;
                return n;
            }
        }

        // Os nomes a selecionar num painel para copiar ao outro: os diferentes e os que só existem deste lado.
        public HashSet<string> NamesToSelect(bool left)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (CompareRow r in Rows)
            {
                if (r.Stale) continue;
                Item it = left ? r.Left : r.Right;
                if (it == null) continue;
                if (r.State == CompareState.Different || r.State == (left ? CompareState.OnlyLeft : CompareState.OnlyRight))
                    names.Add(it.Name ?? "");
            }
            return names;
        }

        // "Comparação por tamanho e data: 3 iguais · 2 diferentes · 1 só à esquerda · 0 só à direita", com as pastas e os
        // não comparados quando há, e o aviso do que mudou depois.
        public string Summary()
        {
            var parts = new List<string>
            {
                FolderCompare.Plural(Same, "igual", "iguais"),
                FolderCompare.Plural(Different, "diferente", "diferentes"),
                Format.Count(OnlyLeft) + " só à esquerda",
                Format.Count(OnlyRight) + " só à direita"
            };
            if (Folders > 0) parts.Add(FolderCompare.Plural(Folders, "pasta", "pastas"));
            if (NotCompared > 0) parts.Add(FolderCompare.Plural(NotCompared, "não comparado", "não comparados"));
            string text = (Content ? FolderCompare.TextSummaryContent : FolderCompare.TextSummaryPlain) + string.Join(" · ", parts);
            int changed = ChangedSince;
            if (changed > 0)
                text += " · " + FolderCompare.Plural(changed, "item mudou", "itens mudaram") + FolderCompare.TextChangedSince;
            return text;
        }

        // Para a linha de estado de um painel: "2 diferentes, 1 só aqui", ou "sem diferenças".
        public string SideNote(bool left)
        {
            int different = 0, only = 0, unknown = 0;
            foreach (CompareRow r in Rows)
            {
                if (r.Stale || (left ? r.Left : r.Right) == null) continue;
                if (r.State == CompareState.Different) different++;
                else if (r.State == CompareState.OnlyLeft || r.State == CompareState.OnlyRight) only++;
                else if (r.State == CompareState.NotCompared && r.Why != CompareWhy.HiddenPair) unknown++;
                else if (r.State == CompareState.NotCompared && FolderCompare.Visible(left ? r.Left : r.Right, false)) unknown++;
            }
            var parts = new List<string>();
            if (different > 0) parts.Add(FolderCompare.Plural(different, "diferente", "diferentes"));
            if (only > 0) parts.Add(Format.Count(only) + " só aqui");
            if (unknown > 0) parts.Add(FolderCompare.Plural(unknown, "não comparado", "não comparados"));
            return parts.Count == 0 ? FolderCompare.TextNoDifferences : string.Join(", ", parts);
        }
    }

    // Comparar pastas: a do painel esquerdo com a do direito, só o nível aberto, por nome (sem diferenciar maiúsculas),
    // tamanho e data; com a opção de conteúdo, os arquivos de mesmo tamanho são lidos e comparados pelo resumo XXH64, e
    // aí é o conteúdo que decide (datas diferentes com o mesmo conteúdo contam como iguais). Subpastas presentes dos dois
    // lados aparecem como "pasta", sem olhar dentro. Nada aqui é da thread da interface: Run lista e lê o disco.
    public static class FolderCompare
    {
        public const string TextMenuCompare = "Comparar pastas (Shift+F2)";
        public const string TextMenuRecompare = "Recomparar pastas (Shift+F2)";
        public const string TextMenuContent = "Comparar pelo conteúdo";
        public const string TextMenuHourShift = "Ignorar diferença de horas inteiras (fuso)";
        public const string TextMenuSelect = "Selecionar diferentes (Ctrl+Shift+F2)";
        public const string TextMenuEnd = "Encerrar comparação";
        public const string TextNeedsFolders = "Para comparar, abra uma pasta em cada painel.";
        public const string TextSameFolder = "Os dois painéis mostram a mesma pasta: não há o que comparar.";
        public const string TextListing = "Comparando pastas…";
        public const string TextCancelled = "Comparação cancelada.";
        public const string TextEnded = "Comparação encerrada.";
        public const string TextEndedByFolder = "Comparação encerrada: a pasta de um dos painéis mudou.";
        public const string TextFailed = "Não foi possível comparar as pastas: ";
        public const string TextNotActive = "Não há comparação em andamento. Compare as pastas primeiro (Shift+F2).";
        public const string TextNothingToSelect = "Nenhuma diferença para selecionar.";
        public const string TextSummaryPlain = "Comparação por tamanho e data: ";
        public const string TextSummaryContent = "Comparação por conteúdo: ";
        public const string TextChangedSince = " depois da comparação (Shift+F2 recompara)";
        public const string TextNoDifferences = "sem diferenças";
        public const string TextContentOn = "Comparação pelo conteúdo ligada: arquivos de mesmo tamanho são lidos por inteiro.";
        public const string TextContentOff = "Comparação pelo conteúdo desligada: valem tamanho e data.";
        public const string TextHourShiftOn = "Diferenças de horas inteiras nas datas passam a contar como iguais.";
        public const string TextHourShiftOff = "Diferenças de horas inteiras nas datas voltam a contar como diferença.";

        internal static string Plural(long n, string one, string many)
        {
            return Format.Count(n) + " " + (n == 1 ? one : many);
        }

        // "Comparando o conteúdo: 12 de 340 arquivos (1,2 GB de 3,4 GB)… Esc cancela"
        public static string ProgressText(CompareProgress p)
        {
            if (p == null || p.FilesTotal == 0) return TextListing;
            return "Comparando o conteúdo: " + Format.Count(p.FilesDone) + " de " + Plural(p.FilesTotal, "arquivo", "arquivos") +
                " (" + Format.Size(p.BytesDone) + " de " + Format.Size(p.BytesTotal) + ")… Esc cancela";
        }

        // "Selecionados para copiar: 3 à esquerda e 1 à direita. F5 copia a seleção do painel ativo para o outro."
        public static string SelectedText(int left, int right)
        {
            if (left == 0 && right == 0) return TextNothingToSelect;
            return "Selecionados para copiar: " + Format.Count(left) + " à esquerda e " + Format.Count(right) +
                " à direita. F5 copia a seleção do painel ativo para o outro.";
        }

        // null: dá para comparar. Senão, o porquê ("Este Computador" de um lado, a mesma pasta dos dois).
        public static string CheckFolders(string leftDir, string rightDir)
        {
            if (string.IsNullOrEmpty(leftDir) || string.IsNullOrEmpty(rightDir)) return TextNeedsFolders;
            return SamePath(leftDir, rightDir) ? TextSameFolder : null;
        }

        static bool SamePath(string a, string b)
        {
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // A marca de uma linha, como o painel deste lado a escreve.
        public static string Label(CompareRow row, bool left)
        {
            if (row == null) return "";
            switch (row.State)
            {
                case CompareState.Same: return "igual";
                case CompareState.Folder: return "pasta";
                case CompareState.OnlyLeft:
                case CompareState.OnlyRight: return "só aqui";
                case CompareState.Different:
                    switch (row.Why)
                    {
                        case CompareWhy.LeftNewer: return left ? "diferente · mais novo" : "diferente · mais antigo";
                        case CompareWhy.RightNewer: return left ? "diferente · mais antigo" : "diferente · mais novo";
                        case CompareWhy.Size: return "diferente · tamanho";
                        case CompareWhy.Content: return "diferente · conteúdo";
                        case CompareWhy.Kind: return "diferente · tipo";
                        default: return "diferente";
                    }
                default:
                    switch (row.Why)
                    {
                        case CompareWhy.ReadFailed: return "não comparado · leitura falhou";
                        case CompareWhy.CloudOnly: return "não comparado · só na nuvem";
                        case CompareWhy.ChangedInRead: return "não comparado · mudou durante a leitura";
                        case CompareWhy.HiddenPair: return "não comparado · par oculto";
                        case CompareWhy.DuplicateName: return "não comparado · nome repetido";
                        default: return "não comparado";
                    }
            }
        }

        // A mesma regra da lista do painel: ocultos e de sistema só aparecem com "Itens ocultos" ligado.
        // Um arquivo deixou de ser o que era: outro tamanho ou outra data. Pastas não contam (a data delas muda sozinha).
        internal static bool FileChanged(Item then, Item now)
        {
            return !then.IsDir && (then.Size != now.Size || then.ModifiedUtc != now.ModifiedUtc);
        }

        internal static bool Visible(Item it, bool showHidden)
        {
            return showHidden || (it.Flags & (ItemFlags.Hidden | ItemFlags.System)) == 0;
        }

        // Datas iguais: a até Tuning.CompareDateToleranceSeconds uma da outra (FAT e exFAT guardam de 2 em 2 segundos).
        // Com hourShift, também as que ficam a um número inteiro de horas, com a mesma folga (um pen drive FAT guarda a
        // hora local, e ela anda com o fuso e o horário de verão).
        public static bool SameDate(DateTime a, DateTime b, bool hourShift)
        {
            long diff = Math.Abs(a.Ticks - b.Ticks);
            long tol = Tuning.CompareDateToleranceSeconds * TimeSpan.TicksPerSecond;
            if (diff <= tol) return true;
            if (!hourShift) return false;
            long hours = (diff + tol) / TimeSpan.TicksPerHour;
            return hours >= 1 && hours <= Tuning.CompareHourShiftMaxHours && Math.Abs(diff - hours * TimeSpan.TicksPerHour) <= tol;
        }

        // Lista as duas pastas, casa os nomes e, com a opção, lê o conteúdo. Lança CompareException quando não há o que
        // comparar, OperationCanceledException no cancelamento e o erro da listagem quando uma das pastas não abre.
        public static CompareResult Run(ILocation leftLoc, string leftDir, ILocation rightLoc, string rightDir, CompareOptions options,
                                        CancellationToken ct, CompareProgress progress)
        {
            options = options ?? new CompareOptions();
            string why = CheckFolders(leftDir, rightDir);
            if (why != null) throw new CompareException(why);
            if (SameItem(leftLoc, leftDir, rightLoc, rightDir)) throw new CompareException(TextSameFolder);
            List<Item> left = ListAll(leftLoc, leftDir, ct), right = ListAll(rightLoc, rightDir, ct);
            ct.ThrowIfCancellationRequested();
            CompareResult result = Match(left, right, options);
            if (result.Pending.Count > 0) ReadContent(result, leftLoc, rightLoc, options, ct, progress);
            result.Count();
            return result;
        }

        // Dois caminhos diferentes que chegam à mesma pasta (junção, unidade criada com subst, unidade mapeada).
        static bool SameItem(ILocation leftLoc, string leftDir, ILocation rightLoc, string rightDir)
        {
            if (!ReferenceEquals(leftLoc, rightLoc)) return false;
            try
            {
                string a = leftLoc.FileId(leftDir), b = rightLoc.FileId(rightDir);
                return a != null && b != null && string.Equals(a, b, StringComparison.Ordinal);
            }
            catch (Exception) { return false; }   // sem identidade: a listagem diz se a pasta abre
        }

        static List<Item> ListAll(ILocation loc, string dir, CancellationToken ct)
        {
            var all = new List<Item>();
            loc.List(dir, delegate(IList<Item> chunk) { all.AddRange(chunk); }, ct);
            return all;
        }

        // Casa os nomes e decide o que dá para decidir sem ler conteúdo. Com options.Content, os pares de mesmo tamanho
        // ficam em result.Pending como NotCompared/Pending até ReadContent; quem chama conta depois (Count).
        internal static CompareResult Match(IList<Item> left, IList<Item> right, CompareOptions options)
        {
            options = options ?? new CompareOptions();
            bool showHidden = options.ShowHidden;
            var result = new CompareResult(options.Content, showHidden);
            // Nomes que, de um mesmo lado, só diferem em maiúsculas (pasta que diferencia): só casam com o nome exato do
            // outro lado. Só os itens à vista contam: um oculto escondido não torna ambíguo o nome de um visível.
            var dups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            FindDuplicates(left, showHidden, dups);
            FindDuplicates(right, showHidden, dups);
            var byName = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);   // direita, à vista, nome sem repetição
            var exact = new Dictionary<string, Item>(StringComparer.Ordinal);              // direita, à vista, nome repetido
            Dictionary<string, Item> hiddenLeft = HiddenByName(left, showHidden), hiddenRight = HiddenByName(right, showHidden);
            foreach (Item it in right)
            {
                if (it == null || !Visible(it, showHidden)) continue;
                string name = it.Name ?? "";
                if (dups.Contains(name)) exact[name] = it;
                else byName[name] = it;
            }

            var used = new HashSet<Item>();
            foreach (Item l in left)
            {
                if (l == null || !Visible(l, showHidden)) continue;
                string name = l.Name ?? "";
                Item r;
                if (dups.Contains(name))
                {
                    // o mesmo nome, letra por letra, do outro lado é o par certo; sem ele, não há como escolher
                    if (!exact.TryGetValue(name, out r))
                    {
                        result.Add(new CompareRow { Left = l, State = CompareState.NotCompared, Why = CompareWhy.DuplicateName });
                        continue;
                    }
                }
                else if (!byName.TryGetValue(name, out r))
                {
                    if (hiddenRight.TryGetValue(name, out r))
                    {
                        // o par existe mas está escondido: dizer "só aqui" seria mentira, e "igual" ninguém conferiu à vista
                        used.Add(r);
                        result.Add(new CompareRow { Left = l, Right = r, State = CompareState.NotCompared, Why = CompareWhy.HiddenPair });
                    }
                    else result.Add(new CompareRow { Left = l, State = CompareState.OnlyLeft });
                    continue;
                }
                used.Add(r);
                var row = new CompareRow { Left = l, Right = r };
                Decide(row, options);
                result.Add(row);
                if (row.Why == CompareWhy.Pending) result.Pending.Add(row);
            }
            foreach (Item r in right)
            {
                if (r == null || used.Contains(r) || !Visible(r, showHidden)) continue;
                string name = r.Name ?? "";
                Item l;
                if (dups.Contains(name))
                    result.Add(new CompareRow { Right = r, State = CompareState.NotCompared, Why = CompareWhy.DuplicateName });
                else if (hiddenLeft.TryGetValue(name, out l))
                {
                    used.Add(l);
                    result.Add(new CompareRow { Left = l, Right = r, State = CompareState.NotCompared, Why = CompareWhy.HiddenPair });
                }
                else result.Add(new CompareRow { Right = r, State = CompareState.OnlyRight });
            }
            // ocultos sem par à vista: fora da comparação
            foreach (Item l in left)
                if (l != null && !Visible(l, showHidden) && !used.Contains(l)) result.Skip(true, l);
            foreach (Item r in right)
                if (r != null && !Visible(r, showHidden) && !used.Contains(r)) result.Skip(false, r);
            result.Count();
            return result;
        }

        static void FindDuplicates(IList<Item> items, bool showHidden, HashSet<string> dups)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Item it in items)
                if (it != null && Visible(it, showHidden) && !seen.Add(it.Name ?? "")) dups.Add(it.Name ?? "");
        }

        // Os ocultos escondidos de um lado, pelo nome (o primeiro de cada nome).
        static Dictionary<string, Item> HiddenByName(IList<Item> items, bool showHidden)
        {
            var map = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            foreach (Item it in items)
                if (it != null && !Visible(it, showHidden) && !map.ContainsKey(it.Name ?? "")) map[it.Name ?? ""] = it;
            return map;
        }

        static void Decide(CompareRow row, CompareOptions o)
        {
            Item l = row.Left, r = row.Right;
            if (l.IsDir && r.IsDir) { row.State = CompareState.Folder; return; }
            if (l.IsDir != r.IsDir) { row.State = CompareState.Different; row.Why = CompareWhy.Kind; return; }
            bool sameDate = SameDate(l.ModifiedUtc, r.ModifiedUtc, o.IgnoreHourShift);
            if (l.Size != r.Size)
            {
                row.State = CompareState.Different;
                row.Why = sameDate ? CompareWhy.Size : Newer(l, r);
                return;
            }
            if (!o.Content)
            {
                row.State = sameDate ? CompareState.Same : CompareState.Different;
                row.Why = sameDate ? CompareWhy.None : Newer(l, r);
                return;
            }
            if (l.Size == 0) { row.State = CompareState.Same; return; }   // dois arquivos vazios: não há conteúdo a ler
            row.State = CompareState.NotCompared;
            // ler um arquivo que só está na nuvem faria o Windows baixá-lo inteiro
            row.Why = ((l.Flags | r.Flags) & ItemFlags.CloudOnly) != 0 ? CompareWhy.CloudOnly : CompareWhy.Pending;
        }

        static CompareWhy Newer(Item l, Item r)
        {
            return l.ModifiedUtc > r.ModifiedUtc ? CompareWhy.LeftNewer : CompareWhy.RightNewer;
        }

        // Lê os dois arquivos de cada par pendente, um depois do outro, e compara tamanho lido e resumo. O que não pôde
        // ser lido fica "não comparado", com o erro; o cancelamento sobe.
        internal static void ReadContent(CompareResult result, ILocation leftLoc, ILocation rightLoc, CompareOptions o, CancellationToken ct,
                                CompareProgress progress)
        {
            long total = 0;
            foreach (CompareRow row in result.Pending) total += Math.Max(0, row.Left.Size) + Math.Max(0, row.Right.Size);
            if (progress != null) progress.Start(result.Pending.Count, total);
            foreach (CompareRow row in result.Pending)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    long ln, rn;
                    ulong lh = HashFile(leftLoc, row.Left, ct, progress, out ln);
                    ulong rh = HashFile(rightLoc, row.Right, ct, progress, out rn);
                    // Só vale o resumo do arquivo que foi listado, lido por inteiro: se a leitura parou antes (ou passou) do
                    // tamanho listado, ou se depois dela o arquivo já tem outro tamanho ou outra data (ou sumiu), o que foi
                    // lido não é o item da linha. Nem "igual" nem "diferente": não comparado.
                    if (ln != row.Left.Size || rn != row.Right.Size || ChangedSinceListed(leftLoc, row.Left) || ChangedSinceListed(rightLoc, row.Right))
                    {
                        row.State = CompareState.NotCompared;
                        row.Why = CompareWhy.ChangedInRead;
                    }
                    else if (lh == rh && ln == rn)
                    {
                        row.State = CompareState.Same;
                        row.Why = CompareWhy.None;
                    }
                    else
                    {
                        row.State = CompareState.Different;
                        row.Why = SameDate(row.Left.ModifiedUtc, row.Right.ModifiedUtc, o.IgnoreHourShift) ? CompareWhy.Content : Newer(row.Left, row.Right);
                    }
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    row.State = CompareState.NotCompared;
                    row.Why = CompareWhy.ReadFailed;
                    row.Error = ex.Message;
                }
                if (progress != null) progress.FileDone();
            }
            result.Pending.Clear();
        }

        static bool ChangedSinceListed(ILocation loc, Item listed)
        {
            Item now = loc.Stat(listed.Path);
            return now == null || now.IsDir || FileChanged(listed, now);
        }

        // O resumo XXH64 do arquivo inteiro e quantos bytes foram lidos.
        internal static ulong HashFile(ILocation loc, Item it, CancellationToken ct, CompareProgress progress, out long length)
        {
            var hash = new XxHash64();
            long read = 0;
            Block b = BlockPool.Rent();
            try
            {
                using (IReader reader = loc.OpenRead(it.Path, it.Size, it.Size >= Tuning.CompareNoCacheBytes))
                {
                    IReader r = reader;
                    // o cancelamento chega também a uma leitura presa no dispositivo
                    using (ct.Register(delegate
                    {
                        try { r.Cancel(); }
                        catch (Exception) { }
                    }))
                    {
                        for (;;)
                        {
                            ct.ThrowIfCancellationRequested();
                            int n = r.Read(b);
                            if (n == 0) break;
                            hash.Append(b.Ptr, n);
                            read += n;
                            if (progress != null) progress.AddBytes(n);
                        }
                    }
                }
            }
            finally { BlockPool.Return(b); }
            length = read;
            return hash.Digest();
        }
    }
}
