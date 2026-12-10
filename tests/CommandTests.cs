using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // ---- o que cada comando faz com a seleção ----

        public static void Cmd_Selection_Rules()
        {
            T.Eq("Selecione arquivos ou pastas.", CommandRules.CheckSelection("", 2), "Este Computador como painel ativo");
            T.Eq("Selecione ao menos um item.", CommandRules.CheckSelection(@"C:\a", 0), "nada selecionado");
            T.Eq(null, CommandRules.CheckSelection(@"C:\a", 1), "um item");
        }

        public static void Cmd_Transfer_Rules()
        {
            T.Eq("Selecione arquivos ou pastas.", CommandRules.CheckTransfer("", 1, @"D:\b", false), "ativo em Este Computador");
            T.Eq("Selecione ao menos um item.", CommandRules.CheckTransfer(@"C:\a", 0, @"D:\b", false), "nada selecionado");
            T.Eq("Escolha uma pasta no outro painel.", CommandRules.CheckTransfer(@"C:\a", 3, "", false), "outro em Este Computador");
            T.Eq(null, CommandRules.CheckTransfer(@"C:\a", 3, @"D:\b", false), "pode");
        }

        public static void Cmd_Transfer_OtherStillLoading()
        {
            T.Eq("O outro painel ainda está carregando.", CommandRules.CheckTransfer(@"C:\a", 3, @"D:\b", true), "destino ainda listando");
            T.Eq("Escolha uma pasta no outro painel.", CommandRules.CheckTransfer(@"C:\a", 3, "", true), "Este Computador carregando: a regra da pasta vem antes");
            T.Eq("Selecione ao menos um item.", CommandRules.CheckTransfer(@"C:\a", 0, @"D:\b", true), "sem seleção vem antes");
        }

        public static void Cmd_NewFolder_Rules()
        {
            T.Eq("Escolha uma pasta primeiro.", CommandRules.CheckNewFolder(""), "Este Computador");
            T.Eq(null, CommandRules.CheckNewFolder(@"C:\a"), "pasta");
        }

        // ---- padrões salvos ----

        public static void Cmd_Defaults_Parse()
        {
            T.Eq(ConflictPolicy.AskAtEnd, CommandRules.ParsePolicy(""), "vazio");
            T.Eq(ConflictPolicy.AskAtEnd, CommandRules.ParsePolicy(null), "nulo");
            T.Eq(ConflictPolicy.AskAtEnd, CommandRules.ParsePolicy("lixo"), "desconhecido");
            T.Eq(ConflictPolicy.Skip, CommandRules.ParsePolicy("Skip"), "Skip");
            T.Eq(ConflictPolicy.Replace, CommandRules.ParsePolicy("Replace"), "Replace");
            T.Eq(ConflictPolicy.KeepBoth, CommandRules.ParsePolicy("KeepBoth"), "KeepBoth");
            T.Eq(ConflictPolicy.AskAtEnd, CommandRules.ParsePolicy("AskAtEnd"), "AskAtEnd");
            T.Eq(ConflictPolicy.AskAtEnd, CommandRules.ParsePolicy("2"), "número não vale");
            T.True(CommandRules.ParseVerify("1"), "1 confere");
            T.True(!CommandRules.ParseVerify("0"), "0 não confere");
            T.True(!CommandRules.ParseVerify(""), "vazio não confere");
            T.True(!CommandRules.ParseVerify(null), "nulo não confere");
        }

        public static void Cmd_Defaults_ReplaceNeedsRecycleBin()
        {
            T.Eq(ConflictPolicy.AskAtEnd, CommandRules.DefaultPolicy(ConflictPolicy.Replace, false), "sem Lixeira: decide na tela");
            T.Eq(ConflictPolicy.Replace, CommandRules.DefaultPolicy(ConflictPolicy.Replace, true), "com Lixeira");
            T.Eq(ConflictPolicy.Skip, CommandRules.DefaultPolicy(ConflictPolicy.Skip, false), "pular não perde nada");
            T.Eq(ConflictPolicy.KeepBoth, CommandRules.DefaultPolicy(ConflictPolicy.KeepBoth, false), "manter os dois");
        }

        public static void Cmd_DefaultPolicy_NeedsRecycleCheck_OnlyForReplace()
        {
            T.True(CommandRules.NeedsRecycleCheck(ConflictPolicy.Replace), "Replace");
            T.True(!CommandRules.NeedsRecycleCheck(ConflictPolicy.AskAtEnd), "AskAtEnd");
            T.True(!CommandRules.NeedsRecycleCheck(ConflictPolicy.Skip), "Skip");
            T.True(!CommandRules.NeedsRecycleCheck(ConflictPolicy.KeepBoth), "KeepBoth");
        }

        // ---- textos ----

        public static void Cmd_DeleteConfirm_Text()
        {
            T.Eq("Excluir \"a.txt\" de forma definitiva? Isso não pode ser desfeito.",
                CommandRules.DeleteConfirmText(new List<string> { "a.txt" }), "um item");
            T.Eq("Excluir 3 itens de forma definitiva? Isso não pode ser desfeito.",
                CommandRules.DeleteConfirmText(new List<string> { "a", "b", "c" }), "três");
            var many = new List<string>();
            for (int i = 0; i < 1900; i++) many.Add("x" + i);
            T.Eq("Excluir 1.900 itens de forma definitiva? Isso não pode ser desfeito.", CommandRules.DeleteConfirmText(many), "milhar pt-BR");
        }

        public static void Cmd_InstantResult_Move()
        {
            T.Eq("Movidos 3 itens.", CommandRules.InstantResult(JobKind.Move, false, 3, 0, 0), "três");
            T.Eq("Movido 1 item.", CommandRules.InstantResult(JobKind.Move, false, 1, 0, 0), "um");
            T.Eq("Movidos 2 itens; 1 com erro. Veja a fila.", CommandRules.InstantResult(JobKind.Move, false, 3, 0, 1), "com erro");
            T.Eq("Movido 1 item; 2 em conflito. Veja a fila.", CommandRules.InstantResult(JobKind.Move, false, 3, 2, 0), "conflitos");
            T.Eq("Nenhum item movido; 1 em conflito; 2 com erro. Veja a fila.", CommandRules.InstantResult(JobKind.Move, false, 3, 1, 2), "nada movido");
        }

        public static void Cmd_InstantResult_Delete()
        {
            T.Eq("3 itens enviados para a Lixeira.", CommandRules.InstantResult(JobKind.Delete, false, 3, 0, 0), "três");
            T.Eq("1 item enviado para a Lixeira.", CommandRules.InstantResult(JobKind.Delete, false, 1, 0, 0), "um");
            T.Eq("2 itens enviados para a Lixeira; 1 com erro. Veja a fila.", CommandRules.InstantResult(JobKind.Delete, false, 3, 0, 1), "com erro");
            T.Eq("Nenhum item enviado para a Lixeira; 1 com erro. Veja a fila.", CommandRules.InstantResult(JobKind.Delete, false, 1, 0, 1), "nada");
        }

        public static void Cmd_InstantResult_Cancelled()
        {
            T.Eq("Operação cancelada.", CommandRules.InstantResult(JobKind.Move, true, 3, 0, 0), "mover cancelado não diz Movidos");
            T.Eq("Operação cancelada.", CommandRules.InstantResult(JobKind.Delete, true, 3, 0, 0), "excluir cancelado");
            T.Eq("Operação cancelada; 1 com erro. Veja a fila.", CommandRules.InstantResult(JobKind.Delete, true, 3, 0, 1), "com erro antes de cancelar");
            T.Eq("Operação cancelada; 2 em conflito. Veja a fila.", CommandRules.InstantResult(JobKind.Move, true, 3, 2, 0), "com conflito");
        }

        public static void Cmd_OpenFailed_Text()
        {
            T.Eq("Não foi possível abrir a.xyz: Nenhum aplicativo associado.",
                CommandRules.OpenFailed("a.xyz", "Nenhum aplicativo associado."), "texto");
            T.Eq("Não foi possível abrir as propriedades de a.xyz: Acesso negado.",
                CommandRules.PropertiesFailed("a.xyz", "Acesso negado."), "propriedades");
        }

        public static void Cmd_Open_PathTooLong()
        {
            string dir = @"C:\" + new string('p', 240) + @"\";   // 244 caracteres
            string at259 = dir + "nome-de-15.txtx", at260 = dir + "nome-de-16.txtxx";
            T.Eq(259, at259.Length, "conta do teste");
            T.True(!CommandRules.TooLongToOpen(at259), "259 caracteres: abre");
            T.True(CommandRules.TooLongToOpen(at260), "260 caracteres: o shell não abre");
            T.True(!CommandRules.TooLongToOpen(@"\\?\" + at259), "o prefixo de caminho longo não conta");
            T.True(!CommandRules.TooLongToOpen(@"C:\a\b.txt"), "curto");
            T.Eq("O caminho de " + "x.txt" + " passa de 259 caracteres e o Windows não o abre por aqui.",
                CommandRules.TextTooLong("x.txt"), "texto");
        }

        // ---- desfazer com operação a caminho ----

        public static void Cmd_UndoBlocked_WhileOperationRuns()
        {
            T.Eq("A última operação ainda está em andamento.", CommandRules.UndoBlocked(false, true, false), "algo que segura: não desfaz");
            T.Eq("A última operação ainda está em andamento.", CommandRules.UndoBlocked(false, false, true), "comando consultando o destino: não desfaz");
            T.Eq("Desfazendo...", CommandRules.UndoBlocked(true, false, false), "desfazer em andamento");
            T.Eq("Desfazendo...", CommandRules.UndoBlocked(true, true, true), "desfazer em andamento vem primeiro");
            T.Eq(null, CommandRules.UndoBlocked(false, false, false), "nada a caminho: desfaz");
        }

        // Uma cópia na fila, rodando ou pausada não segura o desfazer; o que termina na hora (e o trabalho de volta de um
        // desfazer, que não é marcado) segura até o fim dele ser tratado.
        public static void Cmd_OpTracker_BackgroundJobDoesNotHoldUndo()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", new byte[] { 1 }, DateTime.UtcNow);
            var t = new OpTracker();
            var copy = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            t.Track(copy);
            T.True(t.HoldsUndo, "antes de saber se é instantâneo, segura");
            t.Background(copy);
            T.True(!t.HoldsUndo && t.Any, "na fila: conta como a caminho, mas não segura o desfazer");
            copy.Pause();
            T.True(!t.HoldsUndo, "pausado: não segura");
            object rename = new object();
            t.Begin(rename);
            T.True(t.HoldsUndo, "renomear segura");
            t.End(rename);
            T.True(!t.HoldsUndo, "renomear terminou");
            var back = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            t.Track(back);   // o trabalho de volta: nunca marcado
            T.True(t.HoldsUndo, "o trabalho de volta segura");
            back.Cancel();
            t.Settled(back);
            T.True(!t.HoldsUndo, "tratado o fim dele, não segura mais");
            copy.Cancel();
            t.Settled(copy);
            T.True(!t.Any, "nada a caminho");
        }

        public static void Cmd_OpTracker_BackgroundJobRunningAgainStillDoesNotHold()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");   // já terminou, com um conflito
            var t = new OpTracker();
            t.Track(job);
            t.Background(job);
            t.Settled(job);
            bool heldAtEnd = true, anyAtEnd = false;
            JobEnd.Watch(job, delegate(Job j) { heldAtEnd = t.HoldsUndo; anyAtEnd = t.Any; });
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            JobRunAgain(job);
            T.True(anyAtEnd && !heldAtEnd, "a nova passada conta como a caminho e continua sem segurar o desfazer");
        }

        public static void Cmd_OpTracker_RenameAndFolderTokens()
        {
            var t = new OpTracker();
            T.True(!t.Any, "vazio");
            object a = new object(), b = new object();
            t.Begin(a);
            t.Begin(a);
            t.Begin(b);
            T.Eq(2, t.Count, "a mesma operação conta uma vez");
            t.End(a);
            T.True(t.Any, "b ainda corre");
            t.End(b);
            t.End(b);
            T.True(!t.Any, "terminar duas vezes não dá negativo");
        }

        public static void Cmd_OpTracker_JobPendingUntilItsEndIsHandled()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", new byte[] { 1 }, DateTime.UtcNow);
            var t = new OpTracker();
            var job = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            t.Track(job);
            T.True(t.Any, "na fila conta como a caminho");
            bool pendingAtEnd = false;
            JobEnd.Watch(job, delegate(Job j) { pendingAtEnd = t.Any; t.Settled(j); });
            JobFinish(JobStart(job));
            T.True(pendingAtEnd, "no fim, antes de o diário entrar no desfazer, ainda está a caminho");
            T.True(!t.Any, "depois de tratado o fim, não");
        }

        public static void Cmd_OpTracker_JobRunningAgainIsPendingAgain()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");   // já terminou, com um conflito
            var t = new OpTracker();
            t.Track(job);
            t.Settled(job);
            T.True(!t.Any, "terminado e tratado");
            bool pendingAtEnd = false;
            JobEnd.Watch(job, delegate(Job j) { pendingAtEnd = t.Any; });
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            JobRunAgain(job);
            T.True(pendingAtEnd, "a nova passada voltou a contar como a caminho");
            t.Settled(job);
            T.True(!t.Any, "e sai quando o novo fim é tratado");
        }

        public static void Cmd_OpTracker_SettledIgnoredWhileJobRunsAgain()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", new byte[] { 1 }, DateTime.UtcNow);
            var t = new OpTracker();
            var job = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            t.Track(job);
            t.Settled(job);
            T.True(t.Any, "um fim velho tratado com o trabalho ainda na fila não o tira");
            job.Cancel();
            t.Settled(job);
            T.True(!t.Any, "cancelado: sai");
        }

        // Um aviso de estado lê "ainda rodando" e, antes de anotar, o trabalho é cancelado e o fim é tratado em outra
        // thread: o aviso atrasado não pode pôr de volta, para sempre, um trabalho que já acabou.
        public static void Cmd_OpTracker_LateStateChangeDoesNotReviveSettledJob()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", new byte[] { 1 }, DateTime.UtcNow);
            var t = new OpTracker();
            var job = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            t.Track(job);
            Thread other = null;
            t.AfterStateRead = delegate
            {
                t.AfterStateRead = null;   // só no primeiro aviso (o do Pause)
                other = new Thread(delegate()
                {
                    job.Cancel();
                    t.Settled(job);
                });
                other.Start();
                other.Join(300);   // com o cadeado certo, a outra thread espera este aviso terminar
            };
            job.Pause();
            T.True(other != null && other.Join(5000), "a outra thread terminou");
            T.Eq(JobState.Cancelled, job.Snapshot().State, "cancelado");
            T.True(!t.Any, "o trabalho cancelado e tratado não volta a contar como a caminho");
        }

        // ---- fins tratados em ordem ----

        public static void Cmd_SerialWork_KeepsPostOrder()
        {
            var w = new SerialWork();
            var seen = new List<int>();
            for (int i = 0; i < 200; i++)
            {
                int n = i;
                w.Post(delegate { if (n % 7 == 0) System.Threading.Thread.Sleep(1); lock (seen) seen.Add(n); });
            }
            T.True(w.WaitIdle(10000), "terminou");
            T.Eq(200, seen.Count, "todos");
            for (int i = 0; i < 200; i++) if (seen[i] != i) { T.Eq(i, seen[i], "ordem"); break; }
            T.Eq(0, w.Pending, "nada pendente");
        }

        public static void Cmd_SerialWork_FailureDoesNotStopTheRest()
        {
            var w = new SerialWork();
            Exception got = null;
            w.Failed = delegate(Exception ex) { got = ex; };
            bool after = false;
            w.Post(delegate { throw new InvalidOperationException("falhou"); });
            w.Post(delegate { after = true; });
            T.True(w.WaitIdle(10000), "terminou");
            T.True(after, "o seguinte rodou");
            T.True(got is InvalidOperationException, "a falha foi relatada");
        }

        // ---- edição do nome ----

        public static void Cmd_EditSelection_StemOnly()
        {
            T.Eq(5, CommandRules.EditSelectionLength("fotos.zip", false), "sem a extensão");
            T.Eq(7, CommandRules.EditSelectionLength("a.b.c.d.txt", false), "só a última extensão sai");
            T.Eq(10, CommandRules.EditSelectionLength(".gitignore", false), "começa com ponto: tudo");
            T.Eq(6, CommandRules.EditSelectionLength("LEIAME", false), "sem extensão: tudo");
            T.Eq(9, CommandRules.EditSelectionLength("pasta.old", true), "pasta: o nome inteiro");
        }

        public static void Cmd_Rename_Unchanged()
        {
            T.True(CommandRules.IsUnchanged("a.txt", "a.txt"), "igual");
            T.True(!CommandRules.IsUnchanged("a.txt", "A.txt"), "só a caixa muda: renomeia");
            T.True(!CommandRules.IsUnchanged("a.txt", "b.txt"), "outro nome");
        }

        // ---- fim de um trabalho ----

        public static void Cmd_JobEnd_OncePerEnd_AndAgainAfterNewPass()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");   // já terminou, com um conflito
            int ends = 0;
            JobEnd.Watch(job, delegate(Job j) { T.True(j == job, "o próprio trabalho"); ends++; });
            T.Eq(1, ends, "já terminado quando começou a escutar: avisa na hora");
            job.Pause();
            job.Resume();
            T.Eq(1, ends, "mudanças sem nova passada não avisam de novo");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            JobRunAgain(job);
            T.Eq(2, ends, "a nova passada terminou: avisa de novo");
        }

        public static void Cmd_JobEnd_Cancelled()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", new byte[] { 1 }, DateTime.UtcNow);
            var job = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            int ends = 0;
            JobEnd.Watch(job, delegate(Job j) { ends++; });
            T.Eq(0, ends, "na fila: nada");
            job.Cancel();
            T.Eq(1, ends, "cancelado antes de começar");
            job.Cancel();
            T.Eq(1, ends, "cancelar de novo não avisa outra vez");
        }

        public static void Cmd_JobEnd_HandlerFailureDoesNotStopJob()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", new byte[] { 1 }, DateTime.UtcNow);
            var job = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            JobEnd.Watch(job, delegate(Job j) { throw new InvalidOperationException("falha de quem escuta"); });
            JobFinish(JobStart(job));
            T.Eq(JobState.Finished, job.Snapshot().State, "terminou");
            T.True(m.Stat(@"Y:\dst\a.txt") != null, "copiou");
        }

        // ---- área de transferência ----

        public static void Cmd_Clipboard_EffectCodes()
        {
            T.Eq(2, CommandRules.ClipboardEffect(true), "recortar grava 2, como o Explorer");
            T.Eq(5, CommandRules.ClipboardEffect(false), "copiar grava 5, como o Explorer");
            T.True(CommandRules.IsCutEffect(2), "2 é recortar");
            T.True(!CommandRules.IsCutEffect(5), "5 é copiar");
            T.True(!CommandRules.IsCutEffect(1), "1 é copiar");
            T.True(!CommandRules.IsCutEffect(0), "sem efeito: copiar");
            T.True(!CommandRules.IsCutEffect(3), "copiar ou mover: não é recorte");
            T.True(!CommandRules.IsCutEffect(7), "copiar, mover ou atalho: não é recorte");
            T.True(CommandRules.IsCutEffect(6), "mover ou atalho, sem copiar: recorte");
        }

        public static void Cmd_Paste_CutPastedOnlyOnce()
        {
            T.True(!CommandRules.CutAlreadyPasted(true, 41, null), "nenhum recorte colado ainda");
            T.True(CommandRules.CutAlreadyPasted(true, 41, 41), "o mesmo recorte de novo: nada a colar");
            T.True(!CommandRules.CutAlreadyPasted(true, 42, 41), "outro recorte (a área mudou)");
            T.True(!CommandRules.CutAlreadyPasted(false, 41, 41), "cópia com o mesmo número: cola de novo");
        }

        public static void Cmd_Paste_CutIntoOwnFolderKeepsClipboard()
        {
            var src = new List<string> { @"C:\a\x.txt", @"C:\a\y.txt" };
            T.True(!CommandRules.PasteEmptiesClipboard(true, src, @"C:\a\"), "recorte colado na própria pasta: nada move, a área fica");
            T.True(CommandRules.PasteEmptiesClipboard(true, src, @"C:\b"), "recorte colado em outra pasta: esvazia");
            T.True(!CommandRules.PasteEmptiesClipboard(false, src, @"C:\b"), "cópia nunca esvazia");
        }

        // O trabalho do colar não começou (janela fechando): a trava sai, mas o recorte fica na área.
        public static void Cmd_Paste_NotStarted_KeepsCut()
        {
            T.True(CommandRules.PasteClearsClipboard(true, true), "recorte colado e começado: esvazia");
            T.True(!CommandRules.PasteClearsClipboard(false, true), "recorte que não começou: a área fica");
            T.True(!CommandRules.PasteClearsClipboard(true, false), "cópia nunca esvazia");
        }

        // ---- fila STA da área de transferência ----

        public static void Cmd_StaQueue_RunsInOrderOnSta()
        {
            var q = new StaQueue(5000);
            var order = new List<int>();
            bool allSta = true;
            var done = new ManualResetEvent(false);
            for (int i = 0; i < 20; i++)
            {
                int n = i;
                q.Post(delegate(StaQueue.Ticket t)
                {
                    if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) allSta = false;
                    if (n % 3 == 0) Thread.Sleep(5);
                    lock (order) order.Add(n);
                    if (n == 19) done.Set();
                }, null);
            }
            T.True(done.WaitOne(5000), "terminou");
            T.True(allSta, "thread STA");
            for (int i = 0; i < 20; i++) T.Eq(i, order[i], "na ordem em que foram postadas");
        }

        public static void Cmd_StaQueue_TimeoutAbandonsStuckWorkAndGoesOn()
        {
            var q = new StaQueue(150);
            var release = new ManualResetEvent(false);
            var timedOut = new ManualResetEvent(false);
            var nextRan = new ManualResetEvent(false);
            var stuckEnded = new ManualResetEvent(false);
            bool stuckCompleted = true, timedOutTwice = false;
            int timeouts = 0;
            q.Post(delegate(StaQueue.Ticket t)
            {
                release.WaitOne(5000);   // o dono da área que não responde
                stuckCompleted = t.Complete();
                stuckEnded.Set();
            }, delegate
            {
                if (Interlocked.Increment(ref timeouts) > 1) timedOutTwice = true;
                timedOut.Set();
            });
            q.Post(delegate(StaQueue.Ticket t) { nextRan.Set(); }, null);
            T.True(timedOut.WaitOne(3000), "avisou o tempo esgotado");
            T.True(nextRan.WaitOne(3000), "o seguinte rodou sem esperar o preso");
            release.Set();
            T.True(stuckEnded.WaitOne(3000), "o preso voltou");
            T.True(!stuckCompleted, "o preso, ao voltar, já não entrega o resultado");
            T.True(!timedOutTwice, "um aviso só");
        }

        public static void Cmd_StaQueue_FinishedWorkNeverTimesOut()
        {
            // 1.000 ms: com 100, uma máquina ocupada atrasava a ação até o limite e o teste falhava sem defeito
            var q = new StaQueue(1000);
            bool completed = false, timedOut = false, expiredBefore = true;
            var done = new ManualResetEvent(false);
            q.Post(delegate(StaQueue.Ticket t) { expiredBefore = t.Expired; completed = t.Complete(); done.Set(); }, delegate { timedOut = true; });
            T.True(done.WaitOne(3000), "rodou");
            Thread.Sleep(1300);
            T.True(!expiredBefore, "dentro do tempo: não esgotado");
            T.True(completed, "entregou");
            T.True(!timedOut, "sem aviso depois de entregar");
        }

        // A ação abandonada pode olhar, sem entregar nada, se o tempo já esgotou (a área gravada tarde é desfeita).
        public static void Cmd_StaQueue_StuckWorkSeesExpired()
        {
            var q = new StaQueue(100);
            var timedOut = new ManualResetEvent(false);
            var ended = new ManualResetEvent(false);
            bool expired = false, completed = true;
            q.Post(delegate(StaQueue.Ticket t)
            {
                timedOut.WaitOne(5000);
                expired = t.Expired;
                completed = t.Complete();
                ended.Set();
            }, delegate { timedOut.Set(); });
            T.True(ended.WaitOne(5000), "voltou");
            T.True(expired, "viu o tempo esgotado");
            T.True(!completed, "e não entrega");
        }

        public static void Cmd_Paste_Rules()
        {
            T.Eq("Escolha uma pasta primeiro.", CommandRules.CheckPaste("", false), "Este Computador");
            T.Eq("Escolha uma pasta primeiro.", CommandRules.CheckPaste(null, false), "sem pasta");
            T.Eq("Esta pasta ainda está carregando.", CommandRules.CheckPaste(@"C:\a", true), "pasta ainda listando");
            T.Eq(null, CommandRules.CheckPaste(@"C:\a", false), "pode");
            T.Eq("Não há arquivos para colar.", CommandRules.TextNothingToPaste, "texto sem arquivos");
            T.Eq("A área de transferência está ocupada. Tente de novo.", CommandRules.TextClipboardBusy, "texto ocupada");
        }

        public static void Cmd_Clipboard_ResultText()
        {
            T.Eq("1 item copiado para a área de transferência.", CommandRules.ClipboardResult(false, 1), "um, copiar");
            T.Eq("1 item recortado para a área de transferência.", CommandRules.ClipboardResult(true, 1), "um, recortar");
            T.Eq("1.900 itens copiados para a área de transferência.", CommandRules.ClipboardResult(false, 1900), "vários, copiar");
            T.Eq("3 itens recortados para a área de transferência.", CommandRules.ClipboardResult(true, 3), "vários, recortar");
        }

        // ---- arrastar e soltar ----

        public static void Cmd_Drop_PathRoot()
        {
            T.Eq("C:", CommandRules.PathRoot(@"C:\a\b.txt"), "letra");
            T.Eq("C:", CommandRules.PathRoot(@"C:\"), "raiz da unidade");
            T.Eq("C:", CommandRules.PathRoot(@"C:"), "só a letra");
            T.Eq(@"\\srv\share", CommandRules.PathRoot(@"\\srv\share\a\b"), "UNC");
            T.Eq(@"\\srv\share", CommandRules.PathRoot(@"\\srv\share"), "UNC sem pasta");
            T.Eq("C:", CommandRules.PathRoot(@"\\?\C:\a"), "caminho longo com letra");
            T.Eq(@"\\srv\share", CommandRules.PathRoot(@"\\?\UNC\srv\share\a"), "caminho longo de rede");
            T.Eq("", CommandRules.PathRoot(""), "vazio");
            T.Eq("", CommandRules.PathRoot(null), "nulo");
        }

        public static void Cmd_Drop_Effect()
        {
            const int none = CommandRules.DropNone, copy = CommandRules.DropCopy, move = CommandRules.DropMove;
            T.Eq(move, CommandRules.DropEffect(false, false, @"C:\a\x.txt", @"c:\b", true, true), "mesma unidade (caixa diferente): mover");
            T.Eq(copy, CommandRules.DropEffect(false, false, @"C:\a\x.txt", @"D:\b", true, true), "unidades diferentes: copiar");
            T.Eq(move, CommandRules.DropEffect(false, false, @"\\srv\s\a\x", @"\\SRV\S\b", true, true), "mesmo compartilhamento: mover");
            T.Eq(copy, CommandRules.DropEffect(false, false, @"\\srv\s\a\x", @"\\srv\t\b", true, true), "outro compartilhamento: copiar");
            T.Eq(copy, CommandRules.DropEffect(false, false, @"Z:\a\x", @"\\srv\s\b", true, true), "letra de rede contra UNC: copiar (comparação de texto)");
            T.Eq(copy, CommandRules.DropEffect(true, false, @"C:\a\x", @"C:\b", true, true), "Ctrl copia");
            T.Eq(move, CommandRules.DropEffect(false, true, @"C:\a\x", @"D:\b", true, true), "Shift move");
            T.Eq(copy, CommandRules.DropEffect(true, true, @"C:\a\x", @"D:\b", true, true), "Ctrl e Shift: Ctrl vale");
            T.Eq(copy, CommandRules.DropEffect(false, false, @"C:\a\x", @"C:\b", true, false), "mover não oferecido: copia");
            T.Eq(move, CommandRules.DropEffect(false, false, @"C:\a\x", @"D:\b", false, true), "copiar não oferecido: move");
            T.Eq(none, CommandRules.DropEffect(false, true, @"C:\a\x", @"C:\b", true, false), "Shift sem mover oferecido: nada");
            T.Eq(none, CommandRules.DropEffect(true, false, @"C:\a\x", @"C:\b", false, true), "Ctrl sem copiar oferecido: nada");
            T.Eq(none, CommandRules.DropEffect(false, false, @"C:\a\x", @"C:\b", false, false), "nada oferecido");
            T.Eq(copy, CommandRules.DropEffect(false, false, "", @"C:\b", true, true), "origem sem raiz: copiar");
        }

        public static void Cmd_Drop_NoOpAndSelf()
        {
            var src = new List<string> { @"C:\a\x.txt", @"C:\a\pasta" };
            T.True(CommandRules.DropIsNoOp(true, src, @"C:\a"), "mover para a própria pasta: nada");
            T.True(CommandRules.DropIsNoOp(true, src, @"c:\A\"), "caixa e barra final não importam");
            T.True(!CommandRules.DropIsNoOp(false, src, @"C:\a"), "copiar para a própria pasta vira cópia (nome (2))");
            T.True(!CommandRules.DropIsNoOp(true, src, @"C:\b"), "mover para outra pasta");
            T.True(!CommandRules.DropIsNoOp(true, new List<string> { @"C:\a\x", @"C:\c\y" }, @"C:\a"), "origens de pastas diferentes: segue");
            T.True(!CommandRules.DropIsNoOp(true, new List<string>(), @"C:\a"), "lista vazia");
            T.True(CommandRules.IsDragged(src, @"c:\a\PASTA"), "a linha sob o cursor é um dos itens arrastados");
            T.True(!CommandRules.IsDragged(src, @"C:\a\outra"), "outra pasta");
            T.True(!CommandRules.IsDragged(null, @"C:\a\outra"), "sem origem conhecida");
        }

        // ---- menu de botão direito ----

        public static void Cmd_Menu_RouteToProgram()
        {
            T.Eq("delete", CommandRules.MenuRoute("delete", 2), "excluir vai para o motor (Lixeira e desfazer)");
            T.Eq("delete", CommandRules.MenuRoute("Delete", 1), "o verbo não diferencia caixa");
            T.Eq("rename", CommandRules.MenuRoute("rename", 1), "renomear: edição no lugar");
            T.Eq("cut", CommandRules.MenuRoute("cut", 3), "recortar");
            T.Eq("copy", CommandRules.MenuRoute("copy", 3), "copiar");
            T.Eq("paste", CommandRules.MenuRoute("paste", 0), "colar no fundo da pasta");
            T.Eq("paste", CommandRules.MenuRoute("paste", 1), "colar numa pasta");
            T.Eq("newfolder", CommandRules.MenuRoute("NewFolder", 0), "Novo > Pasta");
            T.Eq("open", CommandRules.MenuRoute("open", 1), "abrir um item: pasta navega no painel");
        }

        public static void Cmd_Menu_RouteToWindows()
        {
            T.Eq(null, CommandRules.MenuRoute("open", 3), "abrir vários: o Windows abre cada um");
            T.Eq(null, CommandRules.MenuRoute("properties", 1), "propriedades: a janela do Windows");
            T.Eq(null, CommandRules.MenuRoute("copyaspath", 1), "copiar como caminho não é copiar arquivos");
            T.Eq(null, CommandRules.MenuRoute("pastelink", 0), "colar atalho");
            T.Eq(null, CommandRules.MenuRoute("openas", 1), "abrir com");
            T.Eq(null, CommandRules.MenuRoute("", 1), "comando sem verbo");
            T.Eq(null, CommandRules.MenuRoute(null, 1), "comando sem verbo");
        }

        public static void Cmd_Menu_ItemsOfFirstFolder()
        {
            List<string> r = CommandRules.MenuItems(new[] { @"C:\a\x.txt", @"C:\a\y", @"C:\b\z", @"c:\A\w" });
            T.Eq(3, r.Count, "só os da pasta do primeiro");
            T.Eq(@"C:\a\x.txt", r[0], "ordem mantida");
            T.Eq(@"c:\A\w", r[2], "a caixa não importa");
            r = CommandRules.MenuItems(new[] { @"C:\", @"D:\", @"C:\Users\u\Downloads" });
            T.Eq(2, r.Count, "Este Computador: as unidades ficam juntas, o lugar fica de fora");
            T.Eq(@"D:\", r[1], "segunda unidade");
            r = CommandRules.MenuItems(new[] { @"C:\", @"\\srv\share" });
            T.Eq(1, r.Count, "compartilhamento de rede não é filho do computador");
            T.Eq(0, CommandRules.MenuItems(new string[0]).Count, "vazio");
            T.Eq(0, CommandRules.MenuItems(null).Count, "nulo");
        }

        public static void Cmd_Menu_PasteTarget()
        {
            var dir = new Item { Name = "p", Path = @"C:\a\p", Flags = ItemFlags.Directory };
            var file = new Item { Name = "f.txt", Path = @"C:\a\f.txt" };
            T.Eq(@"C:\a\p", CommandRules.MenuPasteDir(@"C:\a", new List<Item> { dir }), "colar no menu de uma pasta: dentro dela");
            T.Eq(@"C:\a", CommandRules.MenuPasteDir(@"C:\a", new List<Item>()), "fundo: a pasta do painel");
            T.Eq(@"C:\a", CommandRules.MenuPasteDir(@"C:\a", new List<Item> { file }), "arquivo: a pasta do painel");
            T.Eq(@"C:\a", CommandRules.MenuPasteDir(@"C:\a", new List<Item> { dir, file }), "vários: a pasta do painel");
            T.Eq(@"D:\", CommandRules.MenuPasteDir("", new List<Item> { new Item { Path = @"D:\", Flags = ItemFlags.Directory } }), "unidade em Este Computador");
        }
    }
}
