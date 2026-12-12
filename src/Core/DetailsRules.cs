using System;
using System.Collections.Generic;
using System.Globalization;

namespace PathGrid.Core
{
    public enum DetailsTab { Conflicts, Errors, Summary }

    [Flags]
    public enum DetailsActions { None = 0, Replace = 1, Skip = 2, KeepBoth = 4, ReplaceIfNewer = 8, SelectAll = 16, Retry = 32, Dismiss = 64 }

    // Uma linha da aba Conflitos, já em texto.
    public sealed class ConflictLine
    {
        public Conflict Conflict;
        public string Name, SourceSize, SourceDate, DestSize, DestDate, Newer;
    }

    // Uma linha da aba Erros, já em texto.
    public sealed class ErrorLine
    {
        public ItemError Error;
        public string Name, Reason;
    }

    // O que a janela de detalhes de um trabalho mostra e quais botões valem. Sem interface, para os testes.
    public static class DetailsRules
    {
        public const string TextNoBin = "Este local não tem Lixeira. A substituição não poderá ser desfeita.";
        public const string TextInPass = "O trabalho está rodando. Espere ele terminar para decidir.";
        public const string TextCancelled = "O trabalho foi cancelado: os conflitos ficam como estão e os erros só podem ser ignorados.";
        public const string TextCheckingBin = "Verificando a Lixeira do destino...";
        public const string TextWholeJob = "(o trabalho)";

        public static string WindowTitle(string jobTitle)
        {
            return "Detalhes: " + (jobTitle ?? "");
        }

        // O caminho de destino relativo à pasta de destino do trabalho; fora dela (ou sem ela), o caminho inteiro.
        public static string RelativeName(string destPath, string destDir)
        {
            if (string.IsNullOrEmpty(destPath)) return "";
            if (string.IsNullOrEmpty(destDir) || !PathUtil.IsSameOrInside(destPath, destDir)) return destPath;
            string d = destDir.TrimEnd('\\');
            string rest = destPath.Length > d.Length ? destPath.Substring(d.Length).TrimStart('\\') : "";
            return rest.Length == 0 ? destPath : rest;
        }

        public static ConflictLine Line(Conflict c, string destDir)
        {
            return new ConflictLine
            {
                Conflict = c,
                Name = RelativeName(c.DestPath, destDir),
                SourceSize = SizeText(c.Source),
                SourceDate = DateText(c.Source.ModifiedUtc),
                DestSize = SizeText(c.Existing),
                DestDate = DateText(c.Existing.ModifiedUtc),
                Newer = Newer(c.Source, c.Existing)
            };
        }

        public static ErrorLine Line(ItemError e, string destDir)
        {
            string name;
            if (!string.IsNullOrEmpty(e.DestPath)) name = RelativeName(e.DestPath, destDir);
            else if (e.Source != null) name = e.Source.Path;
            else name = TextWholeJob;
            return new ErrorLine { Error = e, Name = name, Reason = e.Message ?? "" };
        }

        // A dica da linha de erro: o nome e o motivo inteiros, que as colunas cortam.
        public static string Tip(ErrorLine l)
        {
            return l.Reason.Length == 0 ? l.Name : l.Name + "\n" + l.Reason;
        }

        static string SizeText(Item it)
        {
            return it.IsDir ? "pasta" : Format.Size(it.Size);
        }

        // Hora local, como o Explorer mostra.
        public static string DateText(DateTime utc)
        {
            return utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        // A mesma comparação de "Substituir se for mais novo" (ConflictRules.Apply): a coluna diz o que o botão fará.
        static string Newer(Item source, Item existing)
        {
            if (source.ModifiedUtc > existing.ModifiedUtc) return "origem";
            if (source.ModifiedUtc < existing.ModifiedUtc) return "destino";
            return "mesma data";
        }

        public static DetailsTab FirstTab(int conflicts, int errors)
        {
            return conflicts > 0 ? DetailsTab.Conflicts : errors > 0 ? DetailsTab.Errors : DetailsTab.Summary;
        }

        public static string TabTitle(DetailsTab tab, int count)
        {
            string name = tab == DetailsTab.Conflicts ? "Conflitos" : tab == DetailsTab.Errors ? "Erros" : "Resumo";
            return tab == DetailsTab.Summary || count <= 0 ? name : name + " (" + Format.Count(count) + ")";
        }

        // Entre passadas e não cancelado: Resolve e RetryErrors valem. Pausado pode ser antes de uma passada ou dentro
        // dela; sem saber, conta como dentro.
        static bool CanDecide(JobState state)
        {
            return state == JobState.Finished || state == JobState.Queued;
        }

        static bool InPass(JobState state)
        {
            return state == JobState.Running || state == JobState.Paused || state == JobState.WaitingDevice;
        }

        // selected: conflitos selecionados; binKnown: a Lixeira de cada um deles já respondeu.
        public static DetailsActions Enabled(JobState state, int conflicts, int selected, bool binKnown, int errors)
        {
            DetailsActions a = DetailsActions.None;
            if (conflicts > 0) a |= DetailsActions.SelectAll;
            if (CanDecide(state) && conflicts > 0 && selected > 0)
            {
                a |= DetailsActions.Skip | DetailsActions.KeepBoth;
                if (binKnown) a |= DetailsActions.Replace | DetailsActions.ReplaceIfNewer;
            }
            if (errors > 0)
            {
                if (CanDecide(state)) a |= DetailsActions.Retry | DetailsActions.Dismiss;
                else if (state == JobState.Cancelled) a |= DetailsActions.Dismiss;
            }
            return a;
        }

        // A linha de aviso da janela para o estado do trabalho; null sem nada a dizer.
        public static string Note(JobState state, int conflicts, int errors)
        {
            if (InPass(state)) return TextInPass;
            if (state == JobState.Cancelled && conflicts + errors > 0) return TextCancelled;
            return null;
        }

        // Algum dos escolhidos fica onde não há Lixeira: substituir não poderá ser desfeito.
        public static bool NeedsBinWarning(IEnumerable<bool> canRecycle)
        {
            foreach (bool can in canRecycle)
                if (!can) return true;
            return false;
        }

        public static List<KeyValuePair<string, string>> Summary(JobKind kind, JobProgress p)
        {
            string done = kind == JobKind.Delete ? "Excluídos" : kind == JobKind.Move ? "Movidos" : "Copiados";
            var lines = new List<KeyValuePair<string, string>>();
            lines.Add(Pair(done, Format.Count(QueueRules.Done(kind, p))));
            if (p.Purged > 0 && (p.State == JobState.Cancelled || p.Incomplete != null)) lines.Add(Pair("Apagados de forma definitiva", Format.Count(p.Purged)));
            if (p.Incomplete != null)
                lines.Add(Pair(p.Incomplete.Count == 1 ? "Ficou incompleta" : "Ficaram incompletas", string.Join("; ", p.Incomplete)));
            foreach (string temp in p.TempsLeft) lines.Add(Pair("Temporário que ficou (pode apagar)", temp));
            lines.Add(Pair("Iguais (já estavam no destino)", Format.Count(p.Identical)));
            lines.Add(Pair("Conflitos", Format.Count(p.Conflicts)));
            lines.Add(Pair("Erros", Format.Count(p.Errors)));
            lines.Add(Pair("Atalhos de sistema pulados", Format.Count(p.SkippedLinks)));
            bool speed = p.SpeedAvg > 0 && !double.IsInfinity(p.SpeedAvg) && !double.IsNaN(p.SpeedAvg);
            lines.Add(Pair("Velocidade média", speed ? Format.Speed(p.SpeedAvg) : "—"));
            lines.Add(Pair("Tempo", p.ElapsedSeconds >= 1 ? Format.Eta(p.ElapsedSeconds).TrimStart('~') : "menos de 1 s"));
            lines.Add(Pair("Estado", StateText(p.State)));
            return lines;
        }

        static string StateText(JobState s)
        {
            switch (s)
            {
                case JobState.Finished: return "Concluído";
                case JobState.Cancelled: return "Cancelado";
                case JobState.Running: return "Em andamento";
                case JobState.Paused: return "Pausado";
                case JobState.WaitingDevice: return "Aguardando o dispositivo";
                default: return "Na fila";
            }
        }

        static KeyValuePair<string, string> Pair(string k, string v)
        {
            return new KeyValuePair<string, string>(k, v);
        }
    }

    // O diálogo de opções de copiar e mover (Shift+F5, Shift+F6).
    public static class CopyOptionsRules
    {
        public const string TextNotFull = "Informe o caminho completo da pasta de destino (ex.: D:\\Backup).";

        // Na ordem da tela.
        public static readonly ConflictPolicy[] Policies = { ConflictPolicy.AskAtEnd, ConflictPolicy.Skip, ConflictPolicy.Replace, ConflictPolicy.KeepBoth };

        public static string PolicyLabel(ConflictPolicy p)
        {
            switch (p)
            {
                case ConflictPolicy.Skip: return "Pular";
                case ConflictPolicy.Replace: return "Substituir";
                case ConflictPolicy.KeepBoth: return "Manter os dois";
                default: return "Decidir no final";
            }
        }

        // O valor gravado em conflictDefault (lido por CommandRules.ParsePolicy).
        public static string PolicySetting(ConflictPolicy p)
        {
            switch (p)
            {
                case ConflictPolicy.Skip: return "Skip";
                case ConflictPolicy.Replace: return "Replace";
                case ConflictPolicy.KeepBoth: return "KeepBoth";
                default: return "AskAtEnd";
            }
        }

        public static string VerifySetting(bool verify)
        {
            return verify ? "1" : "0";
        }

        public static string ConfirmLabel(JobKind kind)
        {
            return kind == JobKind.Move ? "Mover" : "Copiar";
        }

        public static string Title(JobKind kind)
        {
            return kind == JobKind.Move ? "Mover com opções" : "Copiar com opções";
        }

        // null: serve, e dir recebe a pasta sem espaços nem barra no fim (a raiz da unidade fica com a dela). Uma pasta
        // que ainda não existe serve: o motor a cria.
        public static string CheckDest(string text, out string dir)
        {
            dir = null;
            string s = (text ?? "").Trim();
            bool drive = s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && s[2] == '\\';
            bool unc = false;
            if (!drive && s.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int server = s.IndexOf('\\', 2);
                unc = server > 2 && server + 1 < s.Length && s[server + 1] != '\\';
            }
            if (!drive && !unc) return TextNotFull;
            string rest = s.Substring(drive ? 3 : 2);
            if (rest.IndexOfAny(new[] { '<', '>', '|', '?', '*', '"', ':' }) >= 0) return TextNotFull;
            foreach (char ch in rest)
                if (ch < 32) return TextNotFull;
            string trimmed = s.TrimEnd('\\');
            dir = drive && trimmed.Length <= 2 ? s.Substring(0, 3) : trimmed;
            return null;
        }

        // A linha de aviso do diálogo: substituir onde não há Lixeira. canRecycle null: ainda sem resposta.
        public static string Warning(ConflictPolicy policy, bool? canRecycle)
        {
            return policy == ConflictPolicy.Replace && canRecycle == false ? DetailsRules.TextNoBin : null;
        }
    }

    // As decisões tomadas na janela de detalhes de um trabalho. Cada uma vale na hora (Job.Resolve, RetryErrors,
    // DismissErrors só anotam; nada toca em dispositivo) e o trabalho volta à fila uma vez só, ao fechar (Finish).
    public sealed class JobDecisions
    {
        readonly Job _job;
        readonly CopyQueue _queue;
        bool _changed, _finished;

        public JobDecisions(Job job, CopyQueue queue)
        {
            if (job == null) throw new ArgumentNullException("job");
            if (queue == null) throw new ArgumentNullException("queue");
            _job = job;
            _queue = queue;
        }

        // Algo foi decidido ou recolocado e ainda não voltou à fila.
        public bool Changed { get { return _changed; } }

        // null: aceito. Senão, o motivo para mostrar.
        public string Resolve(IList<Conflict> items, ConflictChoice choice)
        {
            if (items == null || items.Count == 0) return null;
            return Act(delegate { _job.Resolve(items, choice); });
        }

        public string Retry()
        {
            return Act(delegate { _job.RetryErrors(); });
        }

        // Ignorar só tira os erros da lista: não há nada a recolocar.
        public string Dismiss()
        {
            if (ElevatedRetry.IsBusy(_job)) return ElevatedRetry.TextBusy;
            try { _job.DismissErrors(); }
            catch (InvalidOperationException) { return DetailsRules.TextInPass; }
            return null;
        }

        string Act(Action a)
        {
            // Cancelado, o trabalho não aceita decisões (Resolve e RetryErrors voltam sem fazer nada).
            if (_job.Snapshot().State == JobState.Cancelled) return DetailsRules.TextCancelled;
            // a cópia elevada está mexendo nos mesmos itens: decidir agora poria uma passada em cima dela
            if (ElevatedRetry.IsBusy(_job)) return ElevatedRetry.TextBusy;
            try { a(); }
            catch (InvalidOperationException) { return DetailsRules.TextInPass; }
            _changed = true;
            return null;
        }

        // Ao fechar a janela: uma vez só, e só se algo mudou.
        public void Finish()
        {
            if (_finished) return;
            _finished = true;
            if (_changed) _queue.Requeue(_job);
        }
    }
}
