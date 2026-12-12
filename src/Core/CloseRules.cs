using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    public enum OpKind { Copy, Move, Recycle, DeletePermanent, Undo, Rename, NewFolder, Elevated }

    // Uma operação que ainda mexe no disco na hora de fechar a janela.
    public sealed class RunningOp
    {
        public OpKind Kind;
        public string Title;          // o título do trabalho, do que está sendo desfeito, ou o nome do item
        public bool Cancelled;        // já cancelado: terminando (apagando o temporário, devolvendo o arquivo posto de lado)
        public string Current;        // o item em andamento, quando se sabe
        public IList<string> Writing = new string[0];   // copiar e mover: caminhos finais com temporário aberto agora
        public IDictionary<string, string> WritingTemps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public IList<string> TempsLeft = new string[0]; // temporários que o dispositivo não deixou apagar (caminho do temporário)
        public long Purged;           // excluir de vez: itens já apagados
        public bool Replacing;        // mover substituindo: o antigo pode estar posto de lado como <nome>.~pg.old
    }

    // O que impede ou pesa no fechamento, lido de uma vez.
    public sealed class CloseState
    {
        public readonly List<RunningOp> Running = new List<RunningOp>();
        public int Undecided;   // trabalhos terminados com conflitos ou erros sem decisão
        public int Recording;   // fins de operação ainda por registrar (diário do desfazer, registro)

        // Enquanto for true, o processo não sai sem o dono escolher sair assim mesmo.
        public bool Busy { get { return Running.Count > 0 || Recording > 0; } }
    }

    public enum CloseStep { Close, Wait, AskStuck }

    // Fechar a janela com trabalho em andamento: o que bloqueia, os textos e o que fica para trás se o dono insistir. Sem
    // disco e sem interface; a janela só lê o estado, mostra e espera.
    public static class CloseRules
    {
        public const string Title = "Fechar";
        public const string TextCancelAndExit = "Cancelar cópias e sair";
        public const string TextKeepWorking = "Continuar copiando";
        public const string TextCancelOpsAndExit = "Cancelar e sair";
        public const string TextKeepGoing = "Continuar";
        public const string TextExit = "Sair";
        public const string TextBack = "Voltar";
        public const string TextKeepWaiting = "Continuar esperando";
        public const string TextLeaveAnyway = "Sair assim mesmo";
        public const string ShutdownReason = "Terminando de cancelar cópias";
        public const string ShutdownReasonOps = "Terminando de cancelar operações";
        public const string TextCheckFailed = "Não foi possível conferir o que ainda está em andamento (o detalhe foi para o registro). "
            + "Sair agora pode interromper uma cópia, um mover ou uma exclusão no meio.";

        // Ativo na fila: o que conta como em andamento. Terminado com pendências conta à parte (Undecided).
        public static RunningOp FromJob(Job j)
        {
            if (j == null) throw new ArgumentNullException("j");
            JobSpec spec = j.Spec;
            JobProgress p = j.Snapshot();
            OpKind kind = spec.Kind == JobKind.Copy ? OpKind.Copy : spec.Kind == JobKind.Move ? OpKind.Move
                : spec.Permanent ? OpKind.DeletePermanent : OpKind.Recycle;
            IDictionary<string, string> writingTemps = j.WritingSnapshot;
            var writing = new List<string>(writingTemps.Keys);
            return new RunningOp
            {
                Kind = kind, Title = j.Title, Cancelled = p.State == JobState.Cancelled,
                Current = p.Incomplete != null ? p.Incomplete[0] : p.CurrentName, Writing = writing, WritingTemps = writingTemps, TempsLeft = p.TempsLeft,
                Purged = p.Purged, Replacing = kind == OpKind.Move && (spec.Policy == ConflictPolicy.Replace || j.HasReplaceDecision)
            };
        }

        // Tudo o que pesa no fechamento, lido de uma vez. A fila; undoTitle: o desfazer mexendo no disco agora (null:
        // nenhum); quick: renomear e nova pasta em andamento; recording: fins ainda por registrar; settling: trabalhos de
        // volta de um desfazer cujo fim (devolver os antigos da Lixeira, remover pastas) ainda não foi tratado.
        public static CloseState Inventory(CopyQueue q, string undoTitle, IEnumerable<RunningOp> quick, int recording, IEnumerable<Job> settling)
        {
            var s = new CloseState();
            foreach (Job j in q.Jobs)
            {
                if (q.IsActive(j)) s.Running.Add(FromJob(j));
                else if (IsUndecided(j.Snapshot())) s.Undecided++;
            }
            if (undoTitle != null) s.Running.Add(UndoOp(undoTitle));
            if (quick != null) s.Running.AddRange(quick);
            if (settling != null)
                foreach (Job j in settling)
                    if (!q.IsActive(j))   // ativo, já está na lista como o mover que é
                        s.Running.Add(new RunningOp { Kind = OpKind.Undo, Title = j.Title, Current = TextSettling });
            s.Recording = recording;
            return s;
        }

        const string TextSettling = "devolvendo o que o desfazer tirou do lugar";

        // Fechar pergunta de novo a cada falha de conferir: passado o limite seguido, o dono decide (sair assim mesmo ou
        // voltar), em vez de uma janela que nunca fecha.
        public static bool GiveUpChecking(int failuresInARow) { return failuresInARow >= Tuning.CloseCheckFailuresMax; }

        // Terminado e parado com algo para o dono decidir: sair descarta isso, sem apagar nada.
        public static bool IsUndecided(JobProgress p)
        {
            return p != null && p.State == JobState.Finished && (p.Conflicts > 0 || p.Errors > 0);
        }

        public static RunningOp UndoOp(string title) { return new RunningOp { Kind = OpKind.Undo, Title = title ?? "" }; }
        public static RunningOp RenameOp(string name) { return new RunningOp { Kind = OpKind.Rename, Title = name ?? "" }; }
        public static RunningOp NewFolderOp(string folder) { return new RunningOp { Kind = OpKind.NewFolder, Title = folder ?? "" }; }

        public static string Describe(RunningOp op)
        {
            string what;
            switch (op.Kind)
            {
                case OpKind.Copy: what = "Cópia: "; break;
                case OpKind.Move: what = "Mover: "; break;
                case OpKind.Recycle: what = "Exclusão para a Lixeira: "; break;
                case OpKind.DeletePermanent: what = "Exclusão definitiva: "; break;
                case OpKind.Undo: what = "Desfazer: "; break;
                case OpKind.Rename: what = "Renomear: "; break;
                case OpKind.Elevated: what = "Repetição como administrador: "; break;
                default: what = "Nova pasta em "; break;
            }
            return what + op.Title + (op.Cancelled ? " (cancelando)" : "");
        }

        // ---- a primeira pergunta ----

        // null: nada a perguntar, a janela fecha.
        public static string AskText(CloseState s)
        {
            if (s.Busy)
            {
                List<string> lines = Lines(s);
                string text = Count(lines.Count, "operação em andamento", "operações em andamento") + ":\n"
                    + List(lines) + "\n\nCancelar e sair? O que está no meio é cancelado; o que já terminou fica. "
                    + "A janela fecha sozinha quando tudo tiver parado.";
                long purged = -1;
                foreach (RunningOp op in s.Running)
                    if (op.Kind == OpKind.DeletePermanent) purged = Math.Max(purged, 0) + op.Purged;
                if (purged >= 0)
                    text += "\n\nNa exclusão definitiva, o que já foi apagado não volta"
                        + (purged > 0 ? " (" + (purged == 1 ? "1 item já apagado" : Format.Count(purged) + " itens já apagados") + ")" : "") + ".";
                if (s.Undecided > 0) text += "\n\n" + UndecidedText(s.Undecided);
                return text;
            }
            if (s.Undecided > 0) return UndecidedText(s.Undecided);
            return null;
        }

        public static string AskOk(CloseState s) { return !s.Busy ? TextExit : OnlyCopies(s) ? TextCancelAndExit : TextCancelOpsAndExit; }
        public static string AskCancel(CloseState s) { return !s.Busy ? TextBack : OnlyCopies(s) ? TextKeepWorking : TextKeepGoing; }

        // O motivo na tela de encerramento do Windows.
        public static string ShutdownReasonFor(CloseState s) { return OnlyCopies(s) ? ShutdownReason : ShutdownReasonOps; }

        // Só cópias e movimentos: os textos podem falar em cópias; com outra coisa no meio, em operações.
        static bool OnlyCopies(CloseState s)
        {
            if (s.Running.Count == 0) return false;
            foreach (RunningOp op in s.Running)
                if (op.Kind != OpKind.Copy && op.Kind != OpKind.Move) return false;
            return true;
        }

        static string UndecidedText(int n)
        {
            return (n == 1 ? "1 trabalho terminou com conflitos ou erros sem decisão" : Format.Count(n) + " trabalhos terminaram com conflitos ou erros sem decisão")
                + ". Ao sair, essas pendências são descartadas; nenhum arquivo é apagado ou alterado por isso.";
        }

        // ---- a espera ----

        public static CloseStep Next(CloseState s, long waitedMs)
        {
            if (!s.Busy) return CloseStep.Close;
            return waitedMs >= Tuning.CloseWaitMs ? CloseStep.AskStuck : CloseStep.Wait;
        }

        // A linha de estado enquanto a janela espera para fechar.
        public static string FinishingStatus(CloseState s)
        {
            List<string> lines = Lines(s);
            return "Fechando: esperando " + (lines.Count == 1 ? "1 operação terminar: " : Format.Count(lines.Count) + " operações terminarem: ")
                + string.Join("; ", lines);
        }

        // Passou o prazo: o que ainda roda e o que fica para trás se o dono sair assim mesmo.
        public static string StuckText(CloseState s, long waitedMs)
        {
            string text = "Ainda não terminou depois de " + Format.Count(waitedMs / 1000) + " s:\n" + List(Lines(s));
            var left = new List<string>();
            foreach (RunningOp op in s.Running) left.AddRange(LeftBehind(op));
            if (s.Recording > 0) left.Add("o fim de " + (s.Recording == 1 ? "1 operação" : Format.Count(s.Recording) + " operações") + " pode faltar no registro e no desfazer");
            if (left.Count > 0) text += "\n\nSe sair agora:\n" + List(left);
            return text + "\n\nUm dispositivo pode estar sem responder. Esperar mais é o seguro.";
        }

        // O que fica no disco, em palavras, se o processo sair com a operação no meio.
        public static IList<string> LeftBehind(RunningOp op)
        {
            // primeiro o que fica pela metade: o limite da lista não pode tirá-lo; depois cada temporário, uma vez só
            var lines = new List<string>();
            string current = string.IsNullOrEmpty(op.Current) ? op.Title : op.Current;
            switch (op.Kind)
            {
                case OpKind.Copy:
                    lines.Add("a cópia " + op.Title + " fica pela metade: o que já foi copiado fica no destino");
                    break;
                case OpKind.Move:
                    lines.Add("o mover " + op.Title + " fica pela metade: o que já foi movido fica no destino e o resto continua na origem");
                    if (op.Replacing) lines.Add("um arquivo que estava sendo substituído pode ficar ao lado como <nome>.~pg.old");
                    break;
                case OpKind.Recycle:
                    lines.Add("a exclusão de " + current + " fica pela metade: o que já foi para a Lixeira fica lá");
                    break;
                case OpKind.DeletePermanent:
                    lines.Add("a exclusão de " + current + " ficará pela metade: o que já foi apagado não volta");
                    break;
                case OpKind.Undo:
                    lines.Add("o desfazer de " + op.Title + " fica pela metade, e o que faltou não poderá mais ser desfeito");
                    break;
                case OpKind.Rename:
                    lines.Add("a renomeação para " + op.Title + " pode ou não ter acontecido");
                    break;
                case OpKind.Elevated:
                    lines.Add("a repetição como administrador de " + op.Title + " continua sozinha até terminar ou cancelar, e os erros dela ficam sem conferir");
                    break;
                default:
                    lines.Add("a pasta nova em " + op.Title + " pode ou não ter sido criada");
                    break;
            }
            var writing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string final in op.Writing) writing.Add(TempFor(op, final));
            foreach (string temp in Temps(op))
                lines.Add("o temporário " + PathUtil.Name(temp) + (writing.Contains(temp) ? " fica em " : " já ficou em ") + PathUtil.Parent(temp)
                    + (writing.Contains(temp) ? "" : " (o dispositivo não deixou apagá-lo)"));
            return lines;
        }

        // Os temporários de uma operação, com o caminho inteiro e sem repetir: os abertos agora e os que já ficaram.
        static List<string> Temps(RunningOp op)
        {
            var temps = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string final in op.Writing)
            {
                string temp = TempFor(op, final);
                if (seen.Add(temp)) temps.Add(temp);
            }
            foreach (string temp in op.TempsLeft) if (seen.Add(temp)) temps.Add(temp);
            return temps;
        }

        static string TempFor(RunningOp op, string final)
        {
            string temp;
            return op.WritingTemps != null && op.WritingTemps.TryGetValue(final, out temp) ? temp : PathUtil.TempFor(final);
        }

        // Para o registro, ao sair assim mesmo: cada operação e cada temporário, com o caminho inteiro.
        public static IList<string> AbandonLog(CloseState s)
        {
            var lines = new List<string>();
            foreach (RunningOp op in s.Running)
            {
                lines.Add("saiu com a operação no meio: " + Describe(op) + (string.IsNullOrEmpty(op.Current) ? "" : " | item: " + op.Current));
                foreach (string temp in Temps(op)) lines.Add("temporário deixado: " + temp);
            }
            if (s.Recording > 0) lines.Add("saiu com " + Format.Count(s.Recording) + " fim(ns) de operação por registrar");
            if (s.Undecided > 0) lines.Add("pendências descartadas: " + Format.Count(s.Undecided) + " trabalho(s) com conflitos ou erros sem decisão");
            return lines;
        }

        // O Windows pede para encerrar a sessão: só o que ainda mexe no disco segura (com o motivo na tela do Windows);
        // pendências não seguram, ninguém está lá para decidir.
        public static bool HoldsSessionEnd(CloseState s) { return s.Busy; }

        // O Windows encerrou mesmo assim (o dono escolheu na tela dele, ou foi forçado): o mesmo registro, dizendo quem
        // decidiu.
        public static IList<string> SessionEndLog(CloseState s)
        {
            var lines = new List<string>();
            foreach (string line in AbandonLog(s)) lines.Add("o Windows encerrou a sessão: " + line);
            return lines;
        }

        // Os temporários abertos agora, com o caminho inteiro.
        public static IList<string> TempsLeft(CloseState s)
        {
            var temps = new List<string>();
            foreach (RunningOp op in s.Running)
                temps.AddRange(Temps(op));
            return temps;
        }

        // ---- apoio ----

        static List<string> Lines(CloseState s)
        {
            var lines = new List<string>();
            foreach (RunningOp op in s.Running) lines.Add(Describe(op));
            if (lines.Count == 0 && s.Recording > 0) lines.Add("registrando o fim de uma operação");
            return lines;
        }

        // Uma linha por item, até Tuning.CloseListMax; o resto vira "e mais N".
        static string List(IList<string> lines)
        {
            var shown = new List<string>();
            for (int i = 0; i < lines.Count && i < Tuning.CloseListMax; i++) shown.Add("• " + lines[i]);
            if (lines.Count > Tuning.CloseListMax) shown.Add("• e mais " + Format.Count(lines.Count - Tuning.CloseListMax));
            return string.Join("\n", shown);
        }

        static string Count(int n, string one, string many)
        {
            return n == 1 ? "Há 1 " + one : "Há " + Format.Count(n) + " " + many;
        }
    }
}
