using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PathGrid.Core
{
    public enum RenameCase { Keep, Lower, Upper, Words, First }
    public enum RenameNumber { None, Start, End }

    // As regras do diálogo "Renomear em lote". Ordem em que valem sobre cada nome: localizar e substituir, maiúsculas,
    // prefixo e sufixo, numeração. A extensão fica de fora, a não ser com IncludeExtension.
    public sealed class RenameOptions
    {
        public string Find = "", Replace = "";
        public bool UseRegex, MatchCase;
        public string Prefix = "", Suffix = "";
        public RenameNumber Number;
        public int NumberStart = 1, NumberStep = 1, NumberDigits = 1;
        public RenameCase Case;
        public bool IncludeExtension;
    }

    public enum RenameRowState { Unchanged, Ok, Conflict }

    public sealed class RenameRow
    {
        public string Old, New;
        public RenameRowState State;
        public string Problem;   // Conflict: o motivo
    }

    // A prévia: uma linha por item, na ordem recebida. Error: as regras não puderam ser aplicadas (expressão regular
    // inválida ou lenta demais) e nenhuma linha muda.
    public sealed class RenamePlan
    {
        public readonly List<RenameRow> Rows = new List<RenameRow>();
        public int Changes, Conflicts;
        public string Error;

        public bool CanApply { get { return Error == null && Conflicts == 0 && Changes > 0; } }

        // Os pares nome antigo, nome novo das linhas que mudam, na ordem da prévia.
        public List<KeyValuePair<string, string>> Pairs()
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (RenameRow r in Rows)
                if (r.State == RenameRowState.Ok) list.Add(new KeyValuePair<string, string>(r.Old, r.New));
            return list;
        }
    }

    // A renomeação parou no meio. A mensagem já diz o que aconteceu com o que tinha sido feito. Left: o diário do que
    // não pôde voltar ao nome anterior (null quando tudo voltou), para o desfazer tentar depois.
    public sealed class BatchRenameException : Exception
    {
        public readonly Journal Left;
        public BatchRenameException(string message, Journal left) : base(message) { Left = left; }
    }

    public static class BatchRename
    {
        public const string TextTitle = "Renomear em lote";
        public const string TextNeedFolder = "Renomear em lote vale para itens de uma mesma pasta.";
        public const string TextSameName = "nome repetido";
        public const string TextExists = "já existe na pasta";
        public const string TextEmpty = "nome vazio";
        public const string TextReserved = "nome reservado do Windows";
        public const string TextEnding = "termina com ponto ou espaço";
        public const string TextTooLong = "nome longo demais";
        public const string TextBadChar = "caractere proibido: ";
        public const string TextBadRegex = "Expressão regular inválida: ";
        public const string TextSlowRegex = "A expressão regular demora demais nestes nomes.";
        public const string TextNothingChanged = "Nada foi alterado.";
        const int NameMax = 255;

        static readonly char[] InvalidChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

        // ------------------------------------------------------------ prévia

        // names e isDir: os itens selecionados, na ordem da lista na tela (é a ordem da numeração). others: os outros
        // nomes da pasta, fora do lote (pode ser null).
        public static RenamePlan Build(IList<string> names, IList<bool> isDir, RenameOptions o, IEnumerable<string> others)
        {
            if (names == null) throw new ArgumentNullException("names");
            if (o == null) throw new ArgumentNullException("o");
            var plan = new RenamePlan();
            Regex find = null;
            if (!string.IsNullOrEmpty(o.Find))
            {
                try
                {
                    RegexOptions ro = RegexOptions.CultureInvariant | (o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
                    find = new Regex(o.UseRegex ? o.Find : Regex.Escape(o.Find), ro, TimeSpan.FromMilliseconds(Tuning.RenameRegexTimeoutMs));
                }
                catch (ArgumentException ex) { plan.Error = TextBadRegex + ex.Message; }
            }
            // sem expressão regular, o texto de troca vale como está escrito ("$1" não é um grupo)
            string replace = o.UseRegex ? (o.Replace ?? "") : (o.Replace ?? "").Replace("$", "$$");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < names.Count; i++)
            {
                string old = names[i] ?? "";
                string now = old;
                if (plan.Error == null)
                {
                    try { now = NewName(old, isDir != null && i < isDir.Count && isDir[i], i, o, find, replace); }
                    catch (RegexMatchTimeoutException) { plan.Error = TextSlowRegex; }
                    catch (ArgumentException ex) { plan.Error = TextBadRegex + ex.Message; }   // grupo que não existe na troca
                    if (plan.Error == null && find != null && o.UseRegex && clock.ElapsedMilliseconds > Tuning.RenameRegexBudgetMs)
                        plan.Error = TextSlowRegex;
                }
                plan.Rows.Add(new RenameRow { Old = old, New = now });
            }
            if (plan.Error != null)
            {
                foreach (RenameRow r in plan.Rows) r.New = r.Old;
                return plan;
            }

            // quantas linhas terminam com cada nome (as que não mudam também ocupam o seu)
            var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (RenameRow r in plan.Rows)
            {
                int n;
                count.TryGetValue(r.New, out n);
                count[r.New] = n + 1;
            }
            var outside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (others != null)
                foreach (string name in others)
                    if (name != null) outside.Add(name);
            // um nome do lote não é "outro item da pasta", mesmo que venha na lista
            foreach (RenameRow r in plan.Rows) outside.Remove(r.Old);
            foreach (RenameRow r in plan.Rows)
            {
                if (string.Equals(r.Old, r.New, StringComparison.Ordinal)) continue;
                string problem = NameProblem(r.New);
                if (problem == null && count[r.New] > 1) problem = TextSameName;
                if (problem == null && outside.Contains(r.New)) problem = TextExists;
                r.Problem = problem;
                r.State = problem == null ? RenameRowState.Ok : RenameRowState.Conflict;
                if (problem == null) plan.Changes++;
                else plan.Conflicts++;
            }
            return plan;
        }

        static string NewName(string old, bool isDir, int index, RenameOptions o, Regex find, string replace)
        {
            string stem = old, ext = "";
            if (!isDir && !o.IncludeExtension) PathUtil.SplitExt(old, out stem, out ext);
            if (find != null) stem = find.Replace(stem, replace);
            stem = ApplyCase(stem, o.Case);
            stem = (o.Prefix ?? "") + stem + (o.Suffix ?? "");
            if (o.Number != RenameNumber.None)
            {
                string number = NumberText((long)o.NumberStart + (long)o.NumberStep * index, o.NumberDigits);
                stem = o.Number == RenameNumber.Start ? number + stem : stem + number;
            }
            return stem + ext;
        }

        internal static string NumberText(long value, int digits)
        {
            string text = Math.Abs(value).ToString(System.Globalization.CultureInfo.InvariantCulture);
            digits = Math.Max(1, Math.Min(Tuning.RenameDigitsMax, digits));
            if (text.Length < digits) text = new string('0', digits - text.Length) + text;
            return value < 0 ? "-" + text : text;
        }

        internal static string ApplyCase(string s, RenameCase c)
        {
            switch (c)
            {
                case RenameCase.Lower: return s.ToLowerInvariant();
                case RenameCase.Upper: return s.ToUpperInvariant();
                case RenameCase.Words:
                case RenameCase.First:
                    {
                        var sb = new StringBuilder(s.Length);
                        bool start = true;   // a próxima letra abre uma palavra (ou o nome)
                        foreach (char ch in s)
                        {
                            if (!char.IsLetterOrDigit(ch))
                            {
                                sb.Append(ch);
                                if (c == RenameCase.Words && ch != '\'' && ch != '’') start = true;
                                continue;
                            }
                            sb.Append(start ? char.ToUpperInvariant(ch) : char.ToLowerInvariant(ch));
                            start = false;
                        }
                        return sb.ToString();
                    }
                default: return s;
            }
        }

        // null: o nome serve para o Windows.
        public static string NameProblem(string name)
        {
            if (string.IsNullOrEmpty(name)) return TextEmpty;
            foreach (char ch in name)
            {
                if (ch < ' ') return TextBadChar + "controle";
                if (Array.IndexOf(InvalidChars, ch) >= 0) return TextBadChar + ch;
            }
            if (name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal)) return TextEnding;
            if (InstantOps.IsDeviceName(name)) return TextReserved;
            if (name.Length > NameMax) return TextTooLong;
            return null;
        }

        // "12 itens serão renomeados", com o que fica igual e os conflitos.
        public static string Summary(RenamePlan plan)
        {
            if (plan.Error != null) return plan.Error;
            int same = plan.Rows.Count - plan.Changes - plan.Conflicts;
            var parts = new List<string>();
            if (plan.Conflicts == 1) parts.Add("1 conflito");
            else if (plan.Conflicts > 1) parts.Add(Format.Count(plan.Conflicts) + " conflitos");
            parts.Add(plan.Changes == 1 ? "1 item será renomeado" : Format.Count(plan.Changes) + " itens serão renomeados");
            if (same == 1) parts.Add("1 fica como está");
            else if (same > 1) parts.Add(Format.Count(same) + " ficam como estão");
            return string.Join("; ", parts) + ".";
        }

        public static string DoneText(int count)
        {
            return count == 1 ? "1 item renomeado." : Format.Count(count) + " itens renomeados.";
        }

        public static string JournalTitle(int count)
        {
            return count == 1 ? "renomear 1 item" : "renomear " + Format.Count(count) + " itens";
        }

        // ------------------------------------------------------------ aplicar

        sealed class Pending
        {
            public string Old, Current, Target;   // nomes; Current muda quando o item passa por um nome intermediário
            public long Size;
            public DateTime ModifiedUtc;          // default: pasta (sem impressão digital)
        }

        // Renomeia tudo de uma vez, na pasta folder: pares nome antigo, nome novo. Faz E/S: nunca na thread da interface.
        // Confere antes de mexer (nome válido, nome repetido, item que sumiu, lugar ocupado por quem não é do lote). As
        // trocas entre itens do lote (a vira b e b vira a) passam por um nome intermediário. Devolve o diário com cada
        // passo dado, na ordem. Se um passo falha, para, devolve o que já tinha feito ao nome anterior e lança
        // BatchRenameException; ArgumentException ou IOException quando a conferência recusa, antes de qualquer mudança.
        public static Journal Apply(ILocation loc, string folder, IList<KeyValuePair<string, string>> renames)
        {
            if (loc == null) throw new ArgumentNullException("loc");
            if (renames == null) throw new ArgumentNullException("renames");
            var items = new List<Pending>();
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in renames)
            {
                if (string.IsNullOrEmpty(pair.Key)) throw new ArgumentException("Nome inválido.");
                if (string.Equals(pair.Key, pair.Value, StringComparison.Ordinal)) continue;
                string problem = NameProblem(pair.Value);
                if (problem != null) throw new ArgumentException("Nome inválido (\"" + pair.Value + "\"): " + problem + ".");
                if (!sources.Add(pair.Key)) throw new ArgumentException("O item \"" + pair.Key + "\" aparece duas vezes.");
                if (!targets.Add(pair.Value)) throw new IOException("Dois itens ficariam com o nome \"" + pair.Value + "\".");
                items.Add(new Pending { Old = pair.Key, Current = pair.Key, Target = pair.Value });
            }
            var journal = new Journal(JournalTitle(items.Count), loc);
            if (items.Count == 0) return journal;
            foreach (Pending p in items)
            {
                Item it = loc.Stat(PathUtil.Combine(folder, p.Old));
                if (it == null) throw new IOException("O item \"" + p.Old + "\" não está mais na pasta. " + TextNothingChanged);
                if (!it.IsDir)
                {
                    p.Size = it.Size;
                    p.ModifiedUtc = it.ModifiedUtc;
                }
            }
            foreach (Pending p in items)
            {
                // ocupado por um item do lote: ele sai do lugar antes (ou é o próprio, trocando a caixa das letras)
                if (sources.Contains(p.Target)) continue;
                if (loc.Stat(PathUtil.Combine(folder, p.Target)) != null)
                    throw new IOException("Já existe um item com o nome \"" + p.Target + "\". " + TextNothingChanged);
            }

            // Quem espera o nome que outro item do lote ainda ocupa. Vai direto quem tem o lugar livre; quando só sobram
            // ciclos, um item de cada ciclo passa por um nome intermediário e libera o resto.
            var holder = new Dictionary<string, Pending>(StringComparer.OrdinalIgnoreCase);   // nome ocupado agora -> quem ocupa
            foreach (Pending p in items) holder[p.Current] = p;
            var waiting = new Dictionary<string, Pending>(StringComparer.OrdinalIgnoreCase);  // nome ocupado -> quem o espera
            var ready = new Stack<Pending>();
            for (int i = items.Count - 1; i >= 0; i--)
            {
                Pending p = items[i];
                Pending there;
                if (holder.TryGetValue(p.Target, out there) && !ReferenceEquals(there, p)) waiting[p.Target] = p;
                else ready.Push(p);
            }
            var done = new List<JournalEntry>();
            Pending failedAt = null;
            string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
            int temps = 0;
            try
            {
                int next = 0;
                while (true)
                {
                    while (ready.Count > 0)
                    {
                        Pending p = ready.Pop();
                        failedAt = p;
                        string freed = p.Current;
                        Step(loc, folder, p, p.Target, done);
                        holder.Remove(freed);
                        p.Target = null;   // pronto
                        Pending w;
                        if (waiting.TryGetValue(freed, out w))
                        {
                            waiting.Remove(freed);
                            ready.Push(w);
                        }
                    }
                    // o que sobrou espera em roda. Seguindo de um deles quem ocupa o nome que cada um quer, o primeiro
                    // que se repete está numa roda: é ele que sai do caminho
                    while (next < items.Count && items[next].Target == null) next++;
                    Pending stuck = next < items.Count ? items[next] : null;
                    if (stuck != null)
                    {
                        var seen = new HashSet<Pending>();
                        while (seen.Add(stuck)) stuck = holder[stuck.Target];
                    }
                    if (stuck == null) break;
                    failedAt = stuck;
                    string was = stuck.Current;
                    string temp = TempName(loc, folder, stuck.Old, tag, ++temps);
                    Step(loc, folder, stuck, temp, done);
                    holder.Remove(was);
                    Pending waiter;
                    if (waiting.TryGetValue(was, out waiter))
                    {
                        waiting.Remove(was);
                        ready.Push(waiter);
                    }
                }
            }
            catch (Exception ex)
            {
                throw Stopped(loc, failedAt, ex, done);
            }
            foreach (JournalEntry e in done) journal.Add(e);
            return journal;
        }

        static void Step(ILocation loc, string folder, Pending p, string newName, List<JournalEntry> done)
        {
            string from = PathUtil.Combine(folder, p.Current), to = PathUtil.Combine(folder, newName);
            loc.Rename(from, to);
            done.Add(new JournalEntry { Kind = JournalKind.Renamed, From = from, Path = to, Size = p.Size, ModifiedUtc = p.ModifiedUtc });
            p.Current = newName;
        }

        // Um nome que não existe na pasta, com o nome antigo dentro (se o programa parar no meio, dá para reconhecer).
        static string TempName(ILocation loc, string folder, string old, string tag, int n)
        {
            for (int k = 0; ; k++)
            {
                string suffix = Tuning.RenameTempMark + tag + "-" + n + (k == 0 ? "" : "-" + k);
                string name = old + suffix;
                if (name.Length > NameMax) name = suffix.TrimStart('.');
                if (loc.Stat(PathUtil.Combine(folder, name)) == null) return name;
            }
        }

        // O item ainda é o que o passo deixou? Pasta (sem impressão digital): basta existir. Arquivo: mesmo tamanho e data.
        static bool StillAsLeft(Item it, JournalEntry e)
        {
            if (it == null) return false;
            if (e.ModifiedUtc == default(DateTime)) return true;
            if (it.IsDir || it.Size != e.Size) return false;
            return Math.Abs((it.ModifiedUtc - e.ModifiedUtc).TotalSeconds) <= Tuning.IdenticalToleranceSeconds;
        }

        // Volta o que já foi feito, do último para o primeiro, e monta a explicação. Para na primeira volta que falhar:
        // as anteriores dependem dela, e ficam num diário para o desfazer.
        static BatchRenameException Stopped(ILocation loc, Pending at, Exception cause, List<JournalEntry> done)
        {
            string what = at == null ? "os itens" : "\"" + at.Old + "\"";
            string why = (cause.Message ?? "").Trim();
            // o erro do sistema repete o caminho entre parênteses no fim; o nome do item já foi dito
            int paren = why.LastIndexOf(" (", StringComparison.Ordinal);
            if (at != null && paren > 0 && why.EndsWith(")", StringComparison.Ordinal) && why.IndexOf(at.Old, paren, StringComparison.OrdinalIgnoreCase) >= 0)
                why = why.Substring(0, paren);
            string text = "Não foi possível renomear " + what + ": " + why.TrimEnd('.') + ". ";
            int left = done.Count;
            string backError = null;
            while (left > 0)
            {
                JournalEntry e = done[left - 1];
                try
                {
                    // como o desfazer confere: só volta o item que ainda é o que o lote renomeou
                    if (!StillAsLeft(loc.Stat(e.Path), e))
                    {
                        backError = "\"" + PathUtil.Name(e.Path) + "\" foi alterado nesse meio-tempo";
                        break;
                    }
                    loc.Rename(e.Path, e.From);
                }
                catch (Exception ex)
                {
                    backError = ex.Message;
                    break;
                }
                left--;
            }
            if (left == 0)
            {
                text += done.Count == 0 ? TextNothingChanged : "A renomeação parou e o que já tinha sido renomeado voltou ao nome anterior.";
                return new BatchRenameException(text, null);
            }
            var journal = new Journal("renomear em lote (interrompido)", loc);
            for (int i = 0; i < left; i++) journal.Add(done[i]);
            text += "A renomeação parou, e parte do que já tinha sido renomeado não voltou ao nome anterior (" +
                (backError ?? "").Trim().TrimEnd('.') + "). Ctrl+Z tenta de novo.";
            return new BatchRenameException(text, journal);
        }
    }
}
