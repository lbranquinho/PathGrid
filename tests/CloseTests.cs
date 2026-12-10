using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PathGrid.Tests
{
    // Fechar a janela com trabalho em andamento: o que segura o fechamento, os textos e o que fica para trás.
    public static partial class Cases
    {
        // O gravador de disco reserva um nome temporário aleatório na pasta do destino.
        public static void Close_TempFor_MatchesDiskWriter()
        {
            string dir = T.TempDir();
            foreach (string name in new[] { "a.bin", new string('n', 250) + ".bin" })
            {
                string final = Path.Combine(dir, name);
                using (IWriter w = FsLocation.Instance.OpenWrite(final, 10))
                {
                    T.True(PathUtil.IsTempName(PathUtil.Name(w.TempPath)), "nome de temporário reconhecido");
                    T.Eq(dir, PathUtil.Parent(w.TempPath), "temporário de " + name.Length + " caracteres na mesma pasta");
                    w.Abort();
                }
            }
        }

        public static void Close_IsTempName_OnlyOwnTemporaries()
        {
            T.True(!PathUtil.IsTempName("foto.jpg.~pg.tmp"), "sufixo antigo pode ser arquivo legítimo");
            T.True(!PathUtil.IsTempName("~pg0A1B2C3D.tmp"), "nome curto antigo pode ser arquivo legítimo");
            T.True(PathUtil.IsTempName("foto.jpg.~pg-0123456789abcdef0123456789abcdef.tmp"), "sufixo GUID");
            T.True(PathUtil.IsTempName("~pg-0123456789abcdef0123456789abcdef.tmp"), "nome curto com GUID");
            T.True(!PathUtil.IsTempName(".~pg.tmp"), "só o sufixo");
            T.True(!PathUtil.IsTempName("foto.tmp"), "outro .tmp");
            T.True(!PathUtil.IsTempName("~pgXYZ12345.tmp"), "nome curto com letras que não são hexadecimais");
            T.True(!PathUtil.IsTempName("foto.jpg.~pg.old"), "posto de lado não é temporário");
            T.True(!PathUtil.IsTempName(null), "nulo");
        }

        // Uma cópia cancelada presa num dispositivo que não responde (a gravação ignora o cancelamento): o fechamento
        // espera, e depois do prazo pergunta, dizendo o temporário e a pasta. Quando o dispositivo responde, a cópia apaga
        // o temporário, nada mais segura o fechamento e a janela fecha.
        public static void Close_StuckCopy_HoldsCloseAndNamesTheTemporary()
        {
            MemLocation m = QuMem();
            m.AddFile(@"C:\src\a.bin", IoBytes(1000, 3), QuTime);
            m.AddDir(@"C:\dst");
            var q = new CopyQueue();
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\src\a.bin" }, DestDir = @"C:\dst" });
            QuUntil(() => j.Writing.Count == 1, "a gravação começou e está presa");
            j.Cancel();
            T.Eq(JobState.Cancelled, QuState(j), "cancelado");
            T.True(q.IsActive(j), "cancelado, mas Run() ainda não voltou: conta como ativo");
            T.True(j.Snapshot().Stopping, "a linha da fila diz que ainda está cancelando");
            T.True(!q.WaitIdle(200), "a fila não fica ociosa com a gravação presa");

            var s = new CloseState();
            s.Running.Add(CloseRules.FromJob(j));
            T.True(s.Busy, "segura o fechamento");
            T.Eq(CloseStep.Wait, CloseRules.Next(s, Tuning.CloseWaitMs - 1), "dentro do prazo: espera");
            T.Eq(CloseStep.AskStuck, CloseRules.Next(s, Tuning.CloseWaitMs), "passado o prazo: pergunta, não fecha");
            T.Eq("Fechando: esperando 1 operação terminar: Cópia: a.bin → C:\\dst (cancelando)", CloseRules.FinishingStatus(s), "linha de estado");
            T.Eq("Ainda não terminou depois de 10 s:\n"
                + "• Cópia: a.bin → C:\\dst (cancelando)\n\n"
                + "Se sair agora:\n"
                + "• a cópia a.bin → C:\\dst fica pela metade: o que já foi copiado fica no destino\n"
                + "• o temporário a.bin.~pg.tmp fica em C:\\dst\n\n"
                + "Um dispositivo pode estar sem responder. Esperar mais é o seguro.", CloseRules.StuckText(s, 10400), "a pergunta do prazo");
            T.Eq(@"C:\dst\a.bin.~pg.tmp", string.Join("|", CloseRules.TempsLeft(s)), "o temporário, com o caminho inteiro");
            IList<string> log = CloseRules.AbandonLog(s);
            T.Eq("saiu com a operação no meio: Cópia: a.bin → C:\\dst (cancelando) | item: a.bin|temporário deixado: C:\\dst\\a.bin.~pg.tmp",
                string.Join("|", log), "o registro ao sair assim mesmo");
            T.True(m.Stat(@"C:\dst\a.bin.~pg.tmp") != null, "o temporário está no disco enquanto a gravação está presa");

            m.WriteGate.Set();   // o dispositivo responde
            T.True(q.WaitIdle(QuTimeout), "a passada cancelada terminou");
            T.True(!q.IsActive(j), "nada mais ativo");
            T.Eq(0, j.Writing.Count, "nenhum temporário aberto");
            T.True(m.Stat(@"C:\dst\a.bin.~pg.tmp") == null, "o temporário foi apagado");
            T.True(m.Stat(@"C:\dst\a.bin") == null, "nenhum arquivo pela metade com o nome final");
            var after = new CloseState();
            if (q.IsActive(j)) after.Running.Add(CloseRules.FromJob(j));
            T.Eq(CloseStep.Close, CloseRules.Next(after, Tuning.CloseWaitMs * 2), "a janela fecha sozinha");
        }

        // A primeira pergunta lista o que está em andamento e as pendências; sem nada, não pergunta.
        public static void Close_Ask_ListsRunningAndUndecided()
        {
            var s = new CloseState();
            T.True(CloseRules.AskText(s) == null, "nada em andamento: fecha sem perguntar");

            s.Undecided = 2;
            T.True(!s.Busy, "pendência não segura o processo");
            T.Eq("2 trabalhos terminaram com conflitos ou erros sem decisão. Ao sair, essas pendências são descartadas; "
                + "nenhum arquivo é apagado ou alterado por isso.", CloseRules.AskText(s), "só pendências");
            T.Eq(CloseRules.TextExit, CloseRules.AskOk(s), "botão de sair");
            T.Eq(CloseRules.TextBack, CloseRules.AskCancel(s), "botão de voltar");

            s.Undecided = 1;
            s.Running.Add(new RunningOp { Kind = OpKind.Copy, Title = "fotos +2 → D:\\Backup" });
            s.Running.Add(CloseRules.UndoOp("copiar 3 itens"));
            T.Eq("Há 2 operações em andamento:\n"
                + "• Cópia: fotos +2 → D:\\Backup\n"
                + "• Desfazer: copiar 3 itens\n\n"
                + "Cancelar e sair? O que está no meio é cancelado; o que já terminou fica. A janela fecha sozinha quando tudo tiver parado.\n\n"
                + "1 trabalho terminou com conflitos ou erros sem decisão. Ao sair, essas pendências são descartadas; "
                + "nenhum arquivo é apagado ou alterado por isso.", CloseRules.AskText(s), "em andamento e pendências numa pergunta só");
            T.Eq("Cancelar e sair", CloseRules.AskOk(s), "com um desfazer no meio, o botão não fala em cópias");
            T.Eq("Continuar", CloseRules.AskCancel(s), "botão de continuar");
            T.Eq("Fechando: esperando 2 operações terminarem: Cópia: fotos +2 → D:\\Backup; Desfazer: copiar 3 itens",
                CloseRules.FinishingStatus(s), "linha de estado no plural");
        }

        // O que fica para trás de cada tipo de operação, e o registro de quem saiu assim mesmo.
        public static void Close_LeftBehind_EachKind()
        {
            var s = new CloseState();
            s.Running.Add(new RunningOp { Kind = OpKind.DeletePermanent, Title = "lixo", Current = @"X:\lixo\fotos", Cancelled = true });
            s.Running.Add(new RunningOp { Kind = OpKind.Recycle, Title = "a.txt +1" });
            s.Running.Add(new RunningOp { Kind = OpKind.Move, Title = "b → E:\\c", Writing = new List<string> { @"E:\c\b\x.iso" } });
            s.Running.Add(CloseRules.UndoOp("mover 1 item"));
            s.Running.Add(CloseRules.RenameOp("novo.txt"));
            s.Running.Add(CloseRules.NewFolderOp(@"C:\pasta"));
            s.Recording = 1;
            T.Eq("Ainda não terminou depois de 12 s:\n"
                + "• Exclusão definitiva: lixo (cancelando)\n"
                + "• Exclusão para a Lixeira: a.txt +1\n"
                + "• Mover: b → E:\\c\n"
                + "• Desfazer: mover 1 item\n"
                + "• Renomear: novo.txt\n"
                + "• e mais 1\n\n"
                + "Se sair agora:\n"
                + "• a exclusão de X:\\lixo\\fotos ficará pela metade: o que já foi apagado não volta\n"
                + "• a exclusão de a.txt +1 fica pela metade: o que já foi para a Lixeira fica lá\n"
                + "• o mover b → E:\\c fica pela metade: o que já foi movido fica no destino e o resto continua na origem\n"
                + "• o temporário x.iso.~pg.tmp fica em E:\\c\\b\n"
                + "• o desfazer de mover 1 item fica pela metade, e o que faltou não poderá mais ser desfeito\n"
                + "• e mais 3\n\n"
                + "Um dispositivo pode estar sem responder. Esperar mais é o seguro.", CloseRules.StuckText(s, 12999), "cada tipo, com o limite da lista");
            IList<string> left = CloseRules.LeftBehind(s.Running[4]);
            T.Eq("a renomeação para novo.txt pode ou não ter acontecido", left[0], "renomear");
            T.Eq("a pasta nova em C:\\pasta pode ou não ter sido criada", CloseRules.LeftBehind(s.Running[5])[0], "nova pasta");
            s.Undecided = 1;
            IList<string> log = CloseRules.AbandonLog(s);
            T.Eq("saiu com a operação no meio: Exclusão definitiva: lixo (cancelando) | item: X:\\lixo\\fotos", log[0], "excluir de vez no registro");
            T.Eq("temporário deixado: E:\\c\\b\\x.iso.~pg.tmp", log[3], "temporário do mover no registro");
            T.Eq("saiu com 1 fim(ns) de operação por registrar", log[log.Count - 2], "fim por registrar");
            T.Eq("pendências descartadas: 1 trabalho(s) com conflitos ou erros sem decisão", log[log.Count - 1], "pendências");
        }

        // Só um fim por registrar (o diário entrando no desfazer) também segura, e a pergunta diz o quê.
        public static void Close_RecordingOnly_IsBusy()
        {
            var s = new CloseState { Recording = 1 };
            T.True(s.Busy, "segura");
            T.Eq(CloseStep.Wait, CloseRules.Next(s, 0), "espera");
            T.True(CloseRules.AskText(s).StartsWith("Há 1 operação em andamento:\n• registrando o fim de uma operação\n\n", StringComparison.Ordinal), "diz o quê");
        }

        // Encerramento do Windows: segura só com algo mexendo no disco; o motivo em português; o registro diz quem decidiu.
        public static void Close_SessionEnd_HoldsOnlyWhileBusy()
        {
            var s = new CloseState { Undecided = 1 };
            T.True(!CloseRules.HoldsSessionEnd(s), "pendência não segura o Windows");
            T.Eq(0, CloseRules.SessionEndLog(new CloseState()).Count, "nada a registrar");
            s.Running.Add(new RunningOp { Kind = OpKind.Copy, Title = "a.bin → C:\\dst", Cancelled = true, Writing = new List<string> { @"C:\dst\a.bin" } });
            T.True(CloseRules.HoldsSessionEnd(s), "cópia em andamento segura");
            T.Eq("Terminando de cancelar cópias", CloseRules.ShutdownReason, "motivo mostrado pelo Windows");
            T.Eq("o Windows encerrou a sessão: saiu com a operação no meio: Cópia: a.bin → C:\\dst (cancelando)"
                + "|o Windows encerrou a sessão: temporário deixado: C:\\dst\\a.bin.~pg.tmp"
                + "|o Windows encerrou a sessão: pendências descartadas: 1 trabalho(s) com conflitos ou erros sem decisão",
                string.Join("|", CloseRules.SessionEndLog(s)), "registro do encerramento");
        }

        // Um trabalho terminado com conflito não está ativo: conta como pendência, não segura o processo.
        public static void Close_FinishedWithConflict_IsUndecidedNotActive()
        {
            MemLocation m = QuMem();
            m.WriteGate.Set();
            var q = new CopyQueue();
            byte[] novo;
            Job j = QuWithConflict(q, m, out novo);
            T.True(q.WaitIdle(QuTimeout), "a passada voltou");
            T.True(!q.IsActive(j), "não está ativo");
            T.True(CloseRules.IsUndecided(j.Snapshot()), "é pendência");
            j.Cancel();
            T.Eq(JobState.Finished, QuState(j), "cancelar ao fechar não mexe no terminado");
            T.True(CloseRules.IsUndecided(j.Snapshot()), "continua pendência");
        }

        // ---- o inventário, um caso por tipo de trabalho ----

        static CloseState CloInv(CopyQueue q) { return CloseRules.Inventory(q, null, null, 0, null); }

        public static void Close_Inventory_PausedJob()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job j = q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst"));
            try
            {
                QuUntil(() => QuState(j) == JobState.Running, "começou");
                j.Pause();
                QuUntil(() => QuState(j) == JobState.Paused, "pausou");
                CloseState s = CloInv(q);
                T.True(s.Busy, "pausado segura o fechamento");
                T.Eq(OpKind.Copy, s.Running[0].Kind, "como cópia");
                j.Resume();
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            T.True(!CloInv(q).Busy, "terminou: não segura");
        }

        public static void Close_Inventory_WaitingDevice()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job j = q.Enqueue(QuCopy(m, @"C:\a", @"F:\dst"));
            try
            {
                QuUntil(() => j.Writing.Count > 0, "a gravação começou");
                m.SetOffline(@"F:\", true);
                m.WriteGate.Set();
                QuUntil(() => QuState(j) == JobState.WaitingDevice, "esperando o dispositivo");
                T.True(CloInv(q).Busy, "esperando o dispositivo segura o fechamento");
            }
            finally
            {
                m.WriteGate.Set();
                m.SetOffline(@"F:\", false);
            }
            QuUntil(() => QuState(j) == JobState.Finished, "o dispositivo voltou e a cópia terminou");
            QuDrain(q, m);
            T.True(!CloInv(q).Busy, "terminou: não segura");
        }

        // Uma passada nova depois de Resolve ou de RetryErrors conta como em andamento; terminada com pendência, não.
        public static void Close_Inventory_RerunAfterResolveAndRetry()
        {
            MemLocation m = QuMem();
            m.WriteGate.Set();
            var q = new CopyQueue();
            byte[] novo;
            Job j = QuWithConflict(q, m, out novo);
            T.True(q.WaitIdle(QuTimeout), "a primeira passada voltou");
            CloseState s = CloInv(q);
            T.True(!s.Busy && s.Undecided == 1, "terminado com conflito: pendência, não segura");
            m.WriteGate.Reset();
            j.Resolve(j.PendingConflicts, ConflictChoice.Replace);
            q.Requeue(j);
            QuUntil(() => j.Writing.Count > 0, "a passada nova grava");
            s = CloInv(q);
            T.True(s.Busy && s.Undecided == 0, "a passada nova segura, e não é pendência");
            QuDrain(q, m);
            T.True(!CloInv(q).Busy, "terminou");

            m.AddFile(@"X:\src\b.txt", IoBytes(100, 5), QuTime);
            m.FailRead(@"X:\src\b.txt");
            Job k = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"X:\src\b.txt" }, DestDir = @"C:\dst" });
            QuUntil(() => QuState(k) == JobState.Finished && !q.IsActive(k), "terminou com erro");
            T.Eq(1, CloInv(q).Undecided, "erro: pendência");
            m.ClearFailRead(@"X:\src\b.txt");
            m.WriteGate.Reset();
            k.RetryErrors();
            q.Requeue(k);
            QuUntil(() => k.Writing.Count > 0, "a nova tentativa grava");
            T.True(CloInv(q).Busy, "a nova tentativa segura");
            QuDrain(q, m);
            T.True(!CloInv(q).Busy, "terminou");
        }

        // O desfazer rodando, renomear e nova pasta (fora da fila) e o registro do fim entram como valores.
        public static void Close_Inventory_OutsideTheQueue()
        {
            var q = new CopyQueue();
            T.True(!CloInv(q).Busy, "nada");
            CloseState s = CloseRules.Inventory(q, "copiar 3 itens", new[] { CloseRules.RenameOp("b.txt"), CloseRules.NewFolderOp(@"C:\x") }, 1, null);
            T.True(s.Busy, "segura");
            T.Eq("Desfazer: copiar 3 itens|Renomear: b.txt|Nova pasta em C:\\x", string.Join("|", s.Running.ConvertAll(CloseRules.Describe)), "cada um");
            T.Eq(1, s.Recording, "o fim por registrar");
            T.True(CloseRules.Inventory(q, "", null, 0, null).Busy, "desfazer sem título também segura");
        }

        // O trabalho de volta de um desfazer cancelado ao fechar: depois que a passada volta, o fim dele (devolver da
        // Lixeira, remover pastas) ainda mexe no disco, e segura o fechamento até terminar.
        public static void Close_Inventory_UndoFollowUpSettling()
        {
            var m = new MemLocation();
            m.WriteGate = new ManualResetEventSlim(true);
            m.AddFile(@"X:\src\a.bin", IoBytes(1000, 1), QuTime);
            m.AddDir(@"Y:\dst");
            Job move = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.bin"));
            var stack = new UndoStack();
            var q = new CopyQueue();
            var inHandler = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            stack.Settled += delegate { inHandler.Set(); release.Wait(QuTimeout); };
            stack.Push(move.Journal);
            m.WriteGate.Reset();
            UndoResult r = stack.UndoLast(q, false);
            Job back = r.FollowUp;
            T.True(back != null, "trabalho de volta");
            try
            {
                QuUntil(() => back.Writing.Count > 0, "o trabalho de volta grava");
                T.Eq(1, stack.Settling.Count, "o fim ainda não foi tratado");
                back.Cancel();
                m.WriteGate.Set();
                T.True(inHandler.Wait(QuTimeout), "o fim está sendo tratado");
                T.True(q.WaitIdle(QuTimeout), "a passada já voltou: a fila está ociosa");
                CloseState s = CloseRules.Inventory(q, null, null, 0, stack.Settling);
                T.True(s.Busy, "o fim do trabalho de volta segura o fechamento");
                T.Eq(OpKind.Undo, s.Running[0].Kind, "como desfazer");
                T.Eq("devolvendo o que o desfazer tirou do lugar", s.Running[0].Current, "o que está fazendo");
            }
            finally
            {
                m.WriteGate.Set();
                release.Set();
            }
            QuUntil(() => stack.Settling.Count == 0, "o fim foi tratado");
            T.True(!CloseRules.Inventory(q, null, null, 0, stack.Settling).Busy, "nada mais segura");
        }

        // ---- temporário num dispositivo que sumiu ----

        // A gravação falha e nem o Abort apaga o temporário: o trabalho guarda o caminho; o registro e o fechamento dizem
        // onde ele ficou. pulled: a unidade sumiu (o apagar pelo caminho diz "não encontrado"); senão, erro do dispositivo.
        static Job CloTempLeft(MemLocation m, CopyQueue q, bool pulled)
        {
            m.AddFile(@"C:\src\a.bin", IoBytes(1000, 3), QuTime);
            m.AddDir(@"F:\dst");
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\src\a.bin" }, DestDir = @"F:\dst" });
            QuUntil(() => j.Writing.Count == 1, "a gravação começou");
            if (pulled) m.SetGone(@"F:\", true);
            else m.SetOffline(@"F:\", true);
            m.WriteGate.Set();
            QuUntil(() => QuState(j) == JobState.WaitingDevice, "esperando o dispositivo");
            T.Eq(CloTemp, string.Join("|", j.TempsLeft), "o temporário que não saiu");
            CloseState s = CloseRules.Inventory(q, null, null, 0, null);
            T.Eq("temporário deixado: " + CloTemp, CloseRules.AbandonLog(s)[1], "no registro ao sair assim mesmo");
            IList<string> left = CloseRules.LeftBehind(s.Running[0]);
            T.Eq("a cópia a.bin → F:\\dst fica pela metade: o que já foi copiado fica no destino|"
                + "o temporário a.bin.~pg.tmp já ficou em F:\\dst (o dispositivo não deixou apagá-lo)", string.Join("|", left), "na pergunta do prazo, uma vez");
            return j;
        }

        const string CloTemp = @"F:\dst\a.bin.~pg.tmp";

        // Pen drive puxado no meio: a linha da fila e os detalhes avisam, também depois de cancelado. Uma cópia que depois
        // grava o mesmo destino grava por cima dele.
        public static void Close_PulledDrive_TempLeftIsRecorded()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job j;
            try
            {
                j = CloTempLeft(m, q, true);
                j.Cancel();
                T.True(q.WaitIdle(QuTimeout), "o cancelamento terminou");
            }
            finally { m.SetGone(@"F:\", false); m.WriteGate.Set(); }
            T.True(m.Stat(CloTemp) != null, "o temporário está no pen drive quando ele volta");
            JobProgress p = j.Snapshot();
            T.Eq(CloTemp, string.Join("|", p.TempsLeft), "continua avisado depois de cancelado");
            QueueRow row = QueueRules.Row(JobKind.Copy, j.Title, p, null, true, true);
            T.True(row.Info.StartsWith("Ficou um arquivo temporário em " + CloTemp + "; pode apagá-lo.", StringComparison.Ordinal), "a linha da fila avisa: " + row.Info);
            T.True(row.InfoWarn && !row.Compact, "em destaque");
            T.True(!QueueRules.Clearable(p), "não some sozinha");
            bool inDetails = false;
            foreach (KeyValuePair<string, string> kv in DetailsRules.Summary(JobKind.Copy, p)) if (kv.Value == CloTemp) inDetails = true;
            T.True(inDetails, "nos detalhes");

            Job again = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\src\a.bin" }, DestDir = @"F:\dst" });
            QuDrain(q, m);
            QuFinished(again, "de novo");
            T.True(m.Stat(CloTemp) == null, "o temporário virou o arquivo");
        }

        // Erro do dispositivo: o temporário fica; quando o dispositivo volta, a mesma cópia tenta de novo, grava por cima
        // dele e o aviso sai.
        public static void Close_DeadDevice_TempLeftIsRecorded()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job j;
            try { j = CloTempLeft(m, q, false); }
            finally { m.SetOffline(@"F:\", false); m.WriteGate.Set(); }
            QuUntil(() => QuState(j) == JobState.Finished, "o dispositivo voltou e a cópia terminou");
            QuDrain(q, m);
            QuFinished(j, "terminou");
            T.Eq(0, j.TempsLeft.Count, "a nova tentativa tirou o aviso");
            T.True(m.Stat(CloTemp) == null && m.Stat(@"F:\dst\a.bin") != null, "o temporário virou o arquivo");
        }

        // Com nome de temporário novo a cada gravação (o gravador de disco): a nova tentativa do mesmo trabalho apaga a
        // sobra que ele deixou, em vez de juntar uma por tentativa.
        public static void Close_DeadDevice_UniqueTemp_RetryRemovesLeftover()
        {
            MemLocation m = QuMem();
            m.UniqueTemps = true;
            var q = new CopyQueue();
            m.AddFile(@"C:\src\a.bin", IoBytes(1000, 3), QuTime);
            m.AddDir(@"F:\dst");
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\src\a.bin" }, DestDir = @"F:\dst" });
            string left;
            try
            {
                QuUntil(() => j.Writing.Count == 1, "a gravação começou");
                m.SetOffline(@"F:\", true);
                m.WriteGate.Set();
                QuUntil(() => QuState(j) == JobState.WaitingDevice, "esperando o dispositivo");
                T.Eq(1, j.TempsLeft.Count, "um temporário ficou");
                left = j.TempsLeft[0];
                T.True(PathUtil.IsTempName(PathUtil.Name(left)), "com o nome novo: " + left);
            }
            finally { m.SetOffline(@"F:\", false); m.WriteGate.Set(); }
            QuUntil(() => QuState(j) == JobState.Finished, "o dispositivo voltou e a cópia terminou");
            QuDrain(q, m);
            QuFinished(j, "terminou");
            T.Eq(0, j.TempsLeft.Count, "a nova tentativa tirou o aviso");
            T.True(m.Stat(left) == null, "a sobra da primeira tentativa foi apagada");
            T.True(m.Stat(@"F:\dst\a.bin") != null, "o arquivo chegou");
            int inDst = 0;
            m.List(@"F:\dst", delegate(IList<Item> chunk) { inDst += chunk.Count; }, System.Threading.CancellationToken.None);
            T.Eq(1, inDst, "só o arquivo final na pasta");
        }

        // O nome da sobra não basta: se naquele nome há agora outro arquivo, a nova tentativa não o apaga, e o aviso fica.
        public static void Close_DeadDevice_LeftoverNameTakenByAnotherFile_NotDeleted()
        {
            MemLocation m = QuMem();
            m.UniqueTemps = true;
            var q = new CopyQueue();
            m.AddFile(@"C:\src\a.bin", IoBytes(1000, 3), QuTime);
            m.AddDir(@"F:\dst");
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\src\a.bin" }, DestDir = @"F:\dst" });
            string left;
            byte[] other = IoBytes(50, 9);
            try
            {
                QuUntil(() => j.Writing.Count == 1, "a gravação começou");
                m.SetOffline(@"F:\", true);
                m.WriteGate.Set();
                QuUntil(() => QuState(j) == JobState.WaitingDevice, "esperando o dispositivo");
                left = j.TempsLeft[0];
                m.AddFile(left, other, QuTime);   // outro arquivo passa a ocupar o nome da sobra
            }
            finally { m.SetOffline(@"F:\", false); m.WriteGate.Set(); }
            QuUntil(() => QuState(j) == JobState.Finished, "o dispositivo voltou e a cópia terminou");
            QuDrain(q, m);
            QuFinished(j, "terminou");
            T.True(m.Stat(@"F:\dst\a.bin") != null, "o arquivo chegou");
            T.True(IoSame(other, m.Read(left)), "o arquivo que tomou o nome da sobra não foi apagado");
            T.Eq(left, string.Join("|", j.TempsLeft), "o aviso continua");
        }

        // Mover entre discos: se depois de lida a origem foi trocada por outro arquivo, o substituto não é apagado.
        public static void Close_MoveAcrossDisks_SourceReplacedMeanwhile_SubstituteStays()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            byte[] original = IoBytes(1000, 3), substitute = IoBytes(1000, 4);
            m.AddFile(@"C:\src\a.bin", original, QuTime);
            m.AddDir(@"F:\dst");
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Move, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\src\a.bin" }, DestDir = @"F:\dst" });
            try
            {
                QuUntil(() => j.Writing.Count == 1, "a origem já foi aberta e a gravação começou");
                m.AddFile(@"C:\src\a.bin", substitute, QuTime);   // mesmo nome, tamanho e data; outro arquivo
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            T.Eq(JobState.Finished, QuState(j), "terminou");
            T.True(IoSame(substitute, m.Read(@"C:\src\a.bin")), "o substituto continua na origem");
            T.True(m.Stat(@"F:\dst\a.bin") != null, "a cópia do que foi lido chegou");
            IList<ItemError> errors = j.PendingErrors;
            T.Eq(1, errors.Count, "um erro: a origem ficou");
            T.True(errors[0].Message.Contains("outro arquivo"), "diz por quê: " + errors[0].Message);
        }

        // A regra do gravador de disco: "não encontrado" só é "apagado" quando não houve handle a tentar.
        public static void Close_NotFoundAfterHandleFailure_IsNotDeleted()
        {
            T.True(FsWriter.NotFoundMeansDeleted(false, Native.ERROR_FILE_NOT_FOUND), "sem handle: já tinha saído");
            T.True(FsWriter.NotFoundMeansDeleted(false, Native.ERROR_PATH_NOT_FOUND), "sem handle: já tinha saído");
            T.True(!FsWriter.NotFoundMeansDeleted(true, Native.ERROR_PATH_NOT_FOUND), "o handle falhou: a unidade sumiu");
            T.True(!FsWriter.NotFoundMeansDeleted(true, Native.ERROR_FILE_NOT_FOUND), "o handle falhou");
            T.True(!FsWriter.NotFoundMeansDeleted(false, 5), "acesso negado é erro");
        }

        // Substituir escolhido depois, nos detalhes, também avisa do <nome>.~pg.old.
        public static void Close_ReplaceDecidedLater_MentionsAside()
        {
            MemLocation m = QuMem();
            m.WriteGate.Set();
            m.AddFile(@"X:\src\a.txt", IoBytes(300, 1), QuTime);
            m.AddFile(@"C:\dst\a.txt", IoBytes(200, 2), QuTime.AddDays(-1));
            var q = new CopyQueue();
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Move, Source = m, Dest = m, SourcePaths = new List<string> { @"X:\src\a.txt" }, DestDir = @"C:\dst" });
            QuUntil(() => QuState(j) == JobState.Finished && !q.IsActive(j), "terminou com conflito");
            T.True(!CloseRules.FromJob(j).Replacing, "sem decisão: sem .~pg.old");
            j.Resolve(j.PendingConflicts, ConflictChoice.ReplaceIfNewer);
            T.True(j.HasReplaceDecision, "a decisão substitui");
            T.True(CloseRules.LeftBehind(CloseRules.FromJob(j)).Contains("um arquivo que estava sendo substituído pode ficar ao lado como <nome>.~pg.old"), "avisa");
            q.Requeue(j);
            QuDrain(q, m);
        }

        // ---- textos por tipo, falhas seguidas, linha "Cancelando…" ----

        public static void Close_Wording_ByKind()
        {
            var s = new CloseState();
            s.Running.Add(new RunningOp { Kind = OpKind.Copy, Title = "a" });
            s.Running.Add(new RunningOp { Kind = OpKind.Move, Title = "b", Replacing = true });
            T.Eq("Cancelar cópias e sair", CloseRules.AskOk(s), "só cópias");
            T.Eq("Continuar copiando", CloseRules.AskCancel(s), "só cópias");
            T.Eq("Terminando de cancelar cópias", CloseRules.ShutdownReasonFor(s), "motivo, só cópias");
            T.True(CloseRules.LeftBehind(s.Running[1]).Contains("um arquivo que estava sendo substituído pode ficar ao lado como <nome>.~pg.old"), "mover substituindo");
            T.True(!CloseRules.LeftBehind(new RunningOp { Kind = OpKind.Move, Title = "c" }).Contains("um arquivo que estava sendo substituído pode ficar ao lado como <nome>.~pg.old"), "sem substituir, sem .~pg.old");

            var d = new CloseState();
            d.Running.Add(new RunningOp { Kind = OpKind.DeletePermanent, Title = "lixo", Purged = 12 });
            T.Eq("Cancelar e sair", CloseRules.AskOk(d), "exclusão: sem falar em cópias");
            T.Eq("Continuar", CloseRules.AskCancel(d), "exclusão");
            T.Eq("Terminando de cancelar operações", CloseRules.ShutdownReasonFor(d), "motivo, exclusão");
            T.True(CloseRules.AskText(d).EndsWith("\n\nNa exclusão definitiva, o que já foi apagado não volta (12 itens já apagados).", StringComparison.Ordinal), "quantos já foram apagados");
            d.Running[0].Purged = 0;
            T.True(CloseRules.AskText(d).EndsWith("\n\nNa exclusão definitiva, o que já foi apagado não volta.", StringComparison.Ordinal), "sem contagem");
            var u = new CloseState();
            u.Running.Add(CloseRules.UndoOp("x"));
            T.Eq("Terminando de cancelar operações", CloseRules.ShutdownReasonFor(u), "motivo, desfazer");
        }

        public static void Close_CheckFailures_OwnerDecidesAfterLimit()
        {
            T.True(!CloseRules.GiveUpChecking(0), "nenhuma falha");
            T.True(!CloseRules.GiveUpChecking(Tuning.CloseCheckFailuresMax - 1), "abaixo do limite: tenta de novo");
            T.True(CloseRules.GiveUpChecking(Tuning.CloseCheckFailuresMax), "no limite: o dono decide");
        }

        public static void Close_QueueRow_StillCancelling()
        {
            var p = new JobProgress { State = JobState.Cancelled, Stopping = true };
            QueueRow row = QueueRules.Row(JobKind.Copy, "a.bin → C:\\dst", p, null, true, true);
            T.Eq("Cancelando…", row.Head, "diz que ainda está cancelando");
            T.Eq(RowButtons.None, row.Buttons, "sem X nem Detalhes enquanto termina");
            T.True(!QueueRules.Clearable(p), "não sai com Limpar concluídos");
            p.Stopping = false;
            T.True(QueueRules.Row(JobKind.Copy, "a", p, null, true, true).Head.StartsWith("Cancelado", StringComparison.Ordinal), "terminado: Cancelado");
        }
    }
}
