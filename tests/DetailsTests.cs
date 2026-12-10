using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime DtOld = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        static readonly DateTime DtNew = new DateTime(2025, 6, 7, 8, 9, 10, DateTimeKind.Utc);

        static Item DtFile(string path, long size, DateTime modified)
        {
            return new Item { Name = PathUtil.Name(path), Path = path, Size = size, ModifiedUtc = modified };
        }

        static Conflict DtConflict(string dest, long srcSize, DateTime srcTime, long dstSize, DateTime dstTime)
        {
            return new Conflict
            {
                Source = DtFile(@"X:\src\" + PathUtil.Name(dest), srcSize, srcTime),
                Existing = DtFile(dest, dstSize, dstTime),
                DestPath = dest
            };
        }

        // ---- linhas da aba Conflitos ----

        public static void Details_ConflictLine_Texts()
        {
            Conflict c = DtConflict(@"Y:\dst\sub\a.txt", 2048, DtNew, 10, DtOld);
            ConflictLine l = DetailsRules.Line(c, @"Y:\dst");
            T.True(l.Conflict == c, "o próprio conflito");
            T.Eq(@"sub\a.txt", l.Name, "relativo à pasta de destino do trabalho");
            T.Eq("2,0 KB", l.SourceSize, "tamanho da origem em pt-BR");
            T.Eq("10 B", l.DestSize, "tamanho do existente");
            T.Eq(DetailsRules.DateText(DtNew), l.SourceDate, "data da origem");
            T.Eq(DetailsRules.DateText(DtOld), l.DestDate, "data do existente");
            T.Eq("origem", l.Newer, "a origem é mais nova");
        }

        public static void Details_ConflictLine_NewerAndFolders()
        {
            T.Eq("destino", DetailsRules.Line(DtConflict(@"Y:\dst\a.txt", 1, DtOld, 1, DtNew), @"Y:\dst").Newer, "o existente é mais novo");
            T.Eq("mesma data", DetailsRules.Line(DtConflict(@"Y:\dst\a.txt", 1, DtOld, 2, DtOld), @"Y:\dst").Newer, "mesma data");
            Conflict c = DtConflict(@"Y:\dst\a", 1, DtNew, 0, DtOld);
            c.Existing.Flags = ItemFlags.Directory;
            T.Eq("pasta", DetailsRules.Line(c, @"Y:\dst").DestSize, "pasta no lugar do arquivo: sem tamanho");
        }

        public static void Details_RelativeName()
        {
            T.Eq(@"a.txt", DetailsRules.RelativeName(@"Y:\dst\a.txt", @"Y:\dst\"), "barra no fim da pasta");
            T.Eq(@"a.txt", DetailsRules.RelativeName(@"Y:\dst\a.txt", @"y:\DST"), "sem diferença de caixa");
            T.Eq(@"a.txt", DetailsRules.RelativeName(@"D:\a.txt", @"D:\"), "raiz da unidade");
            T.Eq(@"Z:\outro\a.txt", DetailsRules.RelativeName(@"Z:\outro\a.txt", @"Y:\dst"), "fora da pasta: o caminho inteiro");
            T.Eq(@"Y:\dstx\a.txt", DetailsRules.RelativeName(@"Y:\dstx\a.txt", @"Y:\dst"), "pasta de nome parecido não conta");
            T.Eq(@"Y:\dst\a.txt", DetailsRules.RelativeName(@"Y:\dst\a.txt", null), "sem pasta de destino (pares): o caminho inteiro");
        }

        public static void Details_DateText_LocalPtBr()
        {
            var local = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local);
            T.Eq("04/03/2026 05:06", DetailsRules.DateText(local.ToUniversalTime()), "hora local, dia/mês/ano");
        }

        // ---- linhas da aba Erros ----

        public static void Details_ErrorLine()
        {
            var e = new ItemError { Source = DtFile(@"X:\src\b.txt", 1, DtOld), DestPath = @"Y:\dst\p\b.txt", Message = "Acesso negado." };
            ErrorLine l = DetailsRules.Line(e, @"Y:\dst");
            T.True(l.Error == e, "o próprio erro");
            T.Eq(@"p\b.txt", l.Name, "relativo ao destino");
            T.Eq("Acesso negado.", l.Reason, "motivo");
            var del = new ItemError { Source = DtFile(@"X:\src\c.txt", 1, DtOld), Message = "Este local não tem Lixeira." };
            T.Eq(@"X:\src\c.txt", DetailsRules.Line(del, null).Name, "excluir: o caminho da origem");
            var inner = new ItemError { Message = "Erro interno: x" };
            T.Eq(DetailsRules.TextWholeJob, DetailsRules.Line(inner, @"Y:\dst").Name, "erro sem item");
            T.Eq("", DetailsRules.Line(new ItemError { Source = DtFile(@"X:\a", 1, DtOld) }, null).Reason, "sem mensagem: vazio");
        }

        // A dica da linha mostra inteiro o motivo que a coluna corta.
        public static void Details_ErrorTip_WholeReason()
        {
            string longo = "Não foi possível ler o arquivo porque " + new string('x', 300) + " fim.";
            var e = new ItemError { Source = DtFile(@"X:\src\b.txt", 1, DtOld), DestPath = @"Y:\dst\b.txt", Message = longo };
            T.Eq("b.txt\n" + longo, DetailsRules.Tip(DetailsRules.Line(e, @"Y:\dst")), "nome e motivo inteiros");
            T.Eq(@"X:\a", DetailsRules.Tip(DetailsRules.Line(new ItemError { Source = DtFile(@"X:\a", 1, DtOld) }, null)), "sem motivo: só o nome");
        }

        // ---- abas ----

        public static void Details_FirstTabAndTitles()
        {
            T.Eq(DetailsTab.Conflicts, DetailsRules.FirstTab(2, 1), "conflitos primeiro");
            T.Eq(DetailsTab.Errors, DetailsRules.FirstTab(0, 1), "sem conflitos: erros");
            T.Eq(DetailsTab.Summary, DetailsRules.FirstTab(0, 0), "nada pendente: resumo");
            T.Eq("Conflitos (2)", DetailsRules.TabTitle(DetailsTab.Conflicts, 2), "com a contagem");
            T.Eq("Erros (1.234)", DetailsRules.TabTitle(DetailsTab.Errors, 1234), "contagem em pt-BR");
            T.Eq("Conflitos", DetailsRules.TabTitle(DetailsTab.Conflicts, 0), "zero: sem número");
            T.Eq("Resumo", DetailsRules.TabTitle(DetailsTab.Summary, 5), "resumo não conta");
            T.Eq("Detalhes: a.txt → x\\y", DetailsRules.WindowTitle("a.txt → x\\y"), "título da janela");
        }

        // ---- botões ----

        public static void Details_Enabled_BySelectionAndBin()
        {
            DetailsActions none = DetailsRules.Enabled(JobState.Finished, 3, 0, true, 0);
            T.Eq(DetailsActions.SelectAll, none, "sem seleção: só selecionar todos");
            DetailsActions waiting = DetailsRules.Enabled(JobState.Finished, 3, 2, false, 0);
            T.Eq(DetailsActions.SelectAll | DetailsActions.Skip | DetailsActions.KeepBoth, waiting, "Lixeira ainda sem resposta: substituir espera");
            DetailsActions all = DetailsRules.Enabled(JobState.Finished, 3, 2, true, 0);
            T.Eq(DetailsActions.SelectAll | DetailsActions.Skip | DetailsActions.KeepBoth | DetailsActions.Replace | DetailsActions.ReplaceIfNewer, all, "tudo");
            T.Eq(DetailsActions.None, DetailsRules.Enabled(JobState.Finished, 0, 0, true, 0), "nada pendente: nada");
            T.Eq(DetailsActions.Retry | DetailsActions.Dismiss, DetailsRules.Enabled(JobState.Finished, 0, 0, true, 2), "erros: tentar e ignorar");
        }

        public static void Details_Enabled_ByState()
        {
            DetailsActions decide = DetailsActions.Skip | DetailsActions.KeepBoth | DetailsActions.Replace | DetailsActions.ReplaceIfNewer;
            T.Eq(DetailsActions.SelectAll | decide | DetailsActions.Retry | DetailsActions.Dismiss,
                DetailsRules.Enabled(JobState.Queued, 1, 1, true, 1), "decidido e ainda não recolocado: decide mais");
            foreach (JobState s in new[] { JobState.Running, JobState.Paused, JobState.WaitingDevice })
                T.Eq(DetailsActions.SelectAll, DetailsRules.Enabled(s, 1, 1, true, 1), "numa passada (" + s + "): nada age");
            T.Eq(DetailsActions.SelectAll | DetailsActions.Dismiss, DetailsRules.Enabled(JobState.Cancelled, 1, 1, true, 1),
                "cancelado: decidir não vale mais; ignorar os erros vale");
        }

        public static void Details_Note()
        {
            T.Eq(null, DetailsRules.Note(JobState.Finished, 1, 1), "terminado: nada a avisar");
            T.Eq(null, DetailsRules.Note(JobState.Queued, 1, 0), "entre passadas: nada a avisar");
            foreach (JobState s in new[] { JobState.Running, JobState.Paused, JobState.WaitingDevice })
                T.Eq(DetailsRules.TextInPass, DetailsRules.Note(s, 0, 0), "numa passada: " + s);
            T.Eq(DetailsRules.TextCancelled, DetailsRules.Note(JobState.Cancelled, 1, 0), "cancelado com pendência");
            T.Eq(null, DetailsRules.Note(JobState.Cancelled, 0, 0), "cancelado sem pendência");
        }

        public static void Details_NeedsBinWarning()
        {
            T.True(!DetailsRules.NeedsBinWarning(new[] { true, true }), "todos com Lixeira");
            T.True(DetailsRules.NeedsBinWarning(new[] { true, false }), "um sem Lixeira basta");
            T.True(!DetailsRules.NeedsBinWarning(new bool[0]), "nenhum");
        }

        // ---- resumo ----

        static string DtLines(List<KeyValuePair<string, string>> lines)
        {
            return string.Join("\n", lines.Select(l => l.Key + ": " + l.Value));
        }

        public static void Details_Summary_Copy()
        {
            var p = new JobProgress
            {
                State = JobState.Finished, Copied = 1900, Identical = 120, Conflicts = 2, Errors = 1, SkippedLinks = 3,
                SpeedAvg = 34 * 1024 * 1024, ElapsedSeconds = 240, EtaSeconds = -1
            };
            T.Eq("Copiados: 1.900\nIguais (já estavam no destino): 120\nConflitos: 2\nErros: 1\nAtalhos de sistema pulados: 3\n" +
                 "Velocidade média: 34 MB/s\nTempo: 4 min\nEstado: Concluído", DtLines(DetailsRules.Summary(JobKind.Copy, p)), "copiar");
        }

        public static void Details_Summary_MoveCancelledNoSpeed()
        {
            var p = new JobProgress { State = JobState.Cancelled, FilesDone = 5, Copied = 0, EtaSeconds = -1, ElapsedSeconds = 0.2 };
            string text = DtLines(DetailsRules.Summary(JobKind.Move, p));
            T.True(text.StartsWith("Movidos: 5\n"), "mover no mesmo volume conta pelos tratados: " + text);
            T.True(text.Contains("Velocidade média: —\n"), "sem velocidade: traço");
            T.True(text.Contains("Tempo: menos de 1 s\n"), "tempo curto");
            T.True(text.EndsWith("Estado: Cancelado"), "estado");
            T.Eq("Estado: Em andamento", DtLines(DetailsRules.Summary(JobKind.Copy, new JobProgress { State = JobState.Running })).Split('\n').Last(), "rodando");
            T.Eq("Excluídos", DetailsRules.Summary(JobKind.Delete, p)[0].Key, "excluir");
        }

        // ---- opções de cópia ----

        public static void Options_CheckDest()
        {
            string dir;
            T.Eq(null, CopyOptionsRules.CheckDest(@"D:\Backup", out dir), "caminho completo");
            T.Eq(@"D:\Backup", dir, "como veio");
            T.Eq(null, CopyOptionsRules.CheckDest(@"  D:\Backup\  ", out dir), "espaços e barra no fim");
            T.Eq(@"D:\Backup", dir, "sem espaços nem barra no fim");
            T.Eq(null, CopyOptionsRules.CheckDest(@"d:\", out dir), "raiz da unidade");
            T.Eq(@"d:\", dir, "a raiz fica com a barra");
            T.Eq(null, CopyOptionsRules.CheckDest(@"\\srv\share\x", out dir), "rede");
            T.Eq(@"\\srv\share\x", dir, "rede como veio");
            foreach (string bad in new[] { "", "   ", "Backup", @"\Backup", "D:Backup", @"\\srv", @"\\srv\", @"D:\a<b", @"D:\a|b", @"D:\a?b", @"D:\a*b", "D:\\a\"b", @"D:\a:b" })
                T.Eq(CopyOptionsRules.TextNotFull, CopyOptionsRules.CheckDest(bad, out dir), "recusado: [" + bad + "]");
            T.Eq(CopyOptionsRules.TextNotFull, CopyOptionsRules.CheckDest(null, out dir), "nulo");
        }

        public static void Options_PolicyTexts()
        {
            T.Eq(4, CopyOptionsRules.Policies.Length, "quatro escolhas");
            T.Eq("Decidir no final|Pular|Substituir|Manter os dois",
                string.Join("|", CopyOptionsRules.Policies.Select(p => CopyOptionsRules.PolicyLabel(p))), "na ordem da tela");
            foreach (ConflictPolicy p in CopyOptionsRules.Policies)
                T.Eq(p, CommandRules.ParsePolicy(CopyOptionsRules.PolicySetting(p)), "grava e lê de volta: " + p);
            T.True(CommandRules.ParseVerify(CopyOptionsRules.VerifySetting(true)), "conferir: sim");
            T.True(!CommandRules.ParseVerify(CopyOptionsRules.VerifySetting(false)), "conferir: não");
            T.Eq("Copiar", CopyOptionsRules.ConfirmLabel(JobKind.Copy), "botão de copiar");
            T.Eq("Mover", CopyOptionsRules.ConfirmLabel(JobKind.Move), "botão de mover");
        }

        public static void Options_Warning()
        {
            T.Eq(DetailsRules.TextNoBin, CopyOptionsRules.Warning(ConflictPolicy.Replace, false), "substituir sem Lixeira");
            T.Eq(null, CopyOptionsRules.Warning(ConflictPolicy.Replace, true), "com Lixeira");
            T.Eq(null, CopyOptionsRules.Warning(ConflictPolicy.Replace, null), "ainda sem resposta");
            T.Eq(null, CopyOptionsRules.Warning(ConflictPolicy.Skip, false), "pular não apaga nada");
        }

        // ---- decisões tomadas na janela ----

        public static void Decisions_Resolve_RequeuedOnceAtFinish()
        {
            MemLocation m = QuMem();
            m.WriteGate.Set();
            var q = new CopyQueue();
            byte[] novo;
            Job j = QuWithConflict(q, m, out novo);
            var d = new JobDecisions(j, q);
            T.True(!d.Changed, "nada decidido ainda");
            T.Eq(null, d.Resolve(j.PendingConflicts, ConflictChoice.Replace), "aceito");
            T.True(d.Changed, "decidido");
            T.Eq(0, j.PendingConflicts.Count, "saiu da lista");
            T.True(q.WaitIdle(30000), "sem Requeue, nada roda");
            T.True(!IoSame(novo, m.Read(@"C:\dst\a.txt")), "o existente segue lá enquanto a janela está aberta");
            d.Finish();
            QuDrain(q, m);
            QuFinished(j, "rodou de novo");
            T.True(IoSame(novo, m.Read(@"C:\dst\a.txt")), "substituído depois de fechar");
            d.Finish();
            T.True(q.WaitIdle(30000), "fechar de novo não recoloca");
            T.Eq(1, j.Journal.Count, "uma passada só substituiu");
        }

        public static void Decisions_NothingDecided_NoRequeue()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            byte[] novo;
            Job j = QuWithConflict(q, m, out novo);
            var d = new JobDecisions(j, q);
            T.Eq(null, d.Resolve(new List<Conflict>(), ConflictChoice.Replace), "lista vazia: nada");
            T.True(!d.Changed, "nada mudou");
            d.Finish();
            T.True(q.WaitIdle(30000), "nada a rodar");
            T.Eq(JobState.Finished, QuState(j), "segue terminado");
            T.Eq(1, j.PendingConflicts.Count, "o conflito continua");
        }

        public static void Decisions_InPass_Refused()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            m.AddFile(@"X:\src\z.txt", IoBytes(300, 1), QuTime);
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"X:\src\z.txt" }, DestDir = @"C:\dst" });
            QuUntil(() => QuState(j) == JobState.Running, "rodando, preso na gravação");
            var d = new JobDecisions(j, q);
            T.Eq(DetailsRules.TextInPass, d.Dismiss(), "ignorar no meio da passada");
            T.Eq(DetailsRules.TextInPass, d.Retry(), "tentar de novo no meio da passada");
            T.True(!d.Changed, "nada mudou");
            QuDrain(q, m);
            QuFinished(j, "a passada terminou");
        }

        public static void Decisions_Cancelled_ResolveRefused_DismissAccepted()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            job.Cancel();
            T.Eq(JobState.Cancelled, job.Snapshot().State, "cancelado entre passadas");
            T.Eq(1, job.PendingConflicts.Count, "o decidido voltou a ser conflito");
            var d = new JobDecisions(job, new CopyQueue());
            T.Eq(DetailsRules.TextCancelled, d.Resolve(job.PendingConflicts, ConflictChoice.Skip), "cancelado não decide mais");
            T.Eq(DetailsRules.TextCancelled, d.Retry(), "nem tenta de novo");
            T.True(!d.Changed, "nada a recolocar");
            T.Eq(1, job.PendingConflicts.Count, "o conflito continua na lista");
            T.Eq(null, d.Dismiss(), "ignorar os erros vale");
        }
    }
}
