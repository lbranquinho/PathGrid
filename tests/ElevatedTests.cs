using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // "Repetir como administrador" sem elevar nada: o lançador de teste roda o pedido aqui mesmo, num local em memória
        // onde o acesso não é negado, ou recusa como o UAC recusado (Win32Exception 1223).
        static ElevatedRetry.Launcher ElInProcess(ILocation source, ILocation dest)
        {
            return delegate(string exe, string file, string sha) { T.True(ElevatedWork.RunFile(file, sha, source, dest), "o resultado foi gravado"); };
        }

        static string[] ElLeftovers(string dir) { return Directory.GetFiles(dir, "PathGrid-admin-*"); }

        // Uma cópia de dois arquivos em que um falha com acesso negado ao gravar.
        static Job ElDeniedCopy(MemLocation m, out byte[] a, out byte[] b)
        {
            a = IoBytes(300, 1); b = IoBytes(500, 2);
            m.AddFile(@"X:\src\a.txt", a, JobTime);
            m.AddFile(@"X:\src\b.txt", b, JobTime);
            m.AddDir(JobDst);
            var dst = new JobProbe(m);
            dst.BeforeOpenWrite = path => { if (path == @"Y:\dst\b.txt") throw new UnauthorizedAccessException("Acesso negado."); };
            Job job = JobRunToEnd(JobCopy(m, dst, JobDst, @"X:\src\a.txt", @"X:\src\b.txt"));
            T.Eq(1, job.PendingErrors.Count, "um erro");
            T.True(job.PendingErrors[0].AccessDenied, "de acesso negado");
            return job;
        }

        public static void Elevated_Request_RoundTrip()
        {
            var r = new ElevatedRequest { Policy = ConflictPolicy.KeepBoth, Verify = true };
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Copy, Source = @"C:\a\ação ""x"" ü.txt", Dest = @"D:\b\ação.txt" });
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Move, Source = @"\\srv\share\p", Dest = @"D:\p" });
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Recycle, Source = @"C:\lixo" });
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Delete, Source = @"C:\de vez" });
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.RemoveDir, Source = @"C:\vazia" });
            r.Items.Add(new ElevatedItem
            {
                Op = ElevatedItem.RemoveSource, Source = @"C:\o.bin", Dest = @"D:\o.bin",
                Size = long.MaxValue - 1, DestSize = 9007199254740993L, ModifiedTicks = JobTime.Ticks + 1, DestModifiedTicks = JobTime.Ticks + 3
            });
            ElevatedRequest back = ElevatedRequest.FromJson(r.ToJson());
            T.Eq(ConflictPolicy.KeepBoth, back.Policy, "a regra de conflito");
            T.True(back.Verify, "conferir");
            T.Eq(r.Items.Count, back.Items.Count, "os itens");
            for (int i = 0; i < r.Items.Count; i++)
            {
                ElevatedItem x = r.Items[i], y = back.Items[i];
                T.Eq(x.Op + "|" + x.Source + "|" + x.Dest + "|" + x.Size + "|" + x.DestSize + "|" + x.ModifiedTicks + "|" + x.DestModifiedTicks,
                    y.Op + "|" + y.Source + "|" + y.Dest + "|" + y.Size + "|" + y.DestSize + "|" + y.ModifiedTicks + "|" + y.DestModifiedTicks, "item " + i);
            }
            T.Eq(r.ToJson(), back.ToJson(), "gravar de novo dá o mesmo texto");
        }

        public static void Elevated_Request_BadText_Refused()
        {
            T.Throws<FormatException>(() => ElevatedRequest.FromJson(null), "nada");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("isto não é JSON"), "lixo");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("[1,2]"), "não é um objeto");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"Qualquer\",\"items\":[]}"), "regra desconhecida");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"Skip\",\"items\":[{\"op\":\"format\",\"source\":\"C:\\\\\"}]}"), "operação desconhecida");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"Skip\",\"items\":[{\"op\":\"copy\",\"source\":\"C:\\\\a\"}]}"), "copiar sem destino");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"Skip\",\"items\":[{\"op\":\"delete\"}]}"), "sem origem");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"Skip\",\"items\":[{\"op\":\"removeSource\",\"source\":\"a\",\"dest\":\"b\",\"size\":\"x\"}]}"), "número inválido");
            T.Eq(0, ElevatedRequest.FromJson("{\"policy\":\"Skip\"}").Items.Count, "sem itens é um pedido vazio");
        }

        public static void Elevated_Result_RoundTrip()
        {
            var r = new ElevatedResult();
            var ok = new ElevatedOutcome { Ok = true };
            ok.Journal.Add(new JournalEntry { Kind = JournalKind.Moved, Path = @"D:\b\ç.txt", From = @"C:\a\ç.txt", Size = 5000000000L, ModifiedUtc = JobTime });
            ok.Journal.Add(new JournalEntry { Kind = JournalKind.Recycled, Path = @"D:\b\velho.txt", RecycleToken = "tok\\1", Size = 1, ModifiedUtc = JobTime.AddTicks(7) });
            r.Items.Add(ok);
            r.Items.Add(new ElevatedOutcome { Message = "Acesso negado, \"mesmo\" assim.", AccessDenied = true });
            ElevatedResult back = ElevatedResult.FromJson(r.ToJson());
            T.True(back.Failure == null, "sem falha geral");
            T.Eq(2, back.Items.Count, "dois resultados");
            T.True(back.Items[0].Ok && back.Items[0].Message == null && !back.Items[0].AccessDenied, "o primeiro deu certo");
            T.Eq(2, back.Items[0].Journal.Count, "com o diário");
            JournalEntry e = back.Items[0].Journal[0], f = back.Items[0].Journal[1];
            T.Eq(@"Moved|D:\b\ç.txt|C:\a\ç.txt||5000000000|" + JobTime.Ticks, e.Kind + "|" + e.Path + "|" + e.From + "|" + e.RecycleToken + "|" + e.Size + "|" + e.ModifiedUtc.Ticks, "a entrada Moved");
            T.Eq(DateTimeKind.Utc, e.ModifiedUtc.Kind, "a data é UTC");
            T.Eq(@"Recycled|D:\b\velho.txt||tok\1|1|" + (JobTime.Ticks + 7), f.Kind + "|" + f.Path + "|" + f.From + "|" + f.RecycleToken + "|" + f.Size + "|" + f.ModifiedUtc.Ticks, "a entrada Recycled");
            T.True(!back.Items[1].Ok && back.Items[1].AccessDenied, "o segundo não");
            T.Eq("Acesso negado, \"mesmo\" assim.", back.Items[1].Message, "com o motivo");
            T.Eq("falhou tudo", ElevatedResult.FromJson(new ElevatedResult { Failure = "falhou tudo" }.ToJson()).Failure, "a falha geral");
            T.Throws<FormatException>(() => ElevatedResult.FromJson("{\"items\":[{\"ok\":true,\"journal\":[{\"kind\":\"Inventado\"}]}]}"), "diário desconhecido");
        }

        public static void Elevated_PickAndBuild_OnlyAccessDenied_OpPerKind()
        {
            var denied = new ItemError { Source = new Item { Name = "a", Path = @"C:\a" }, DestPath = @"D:\a", AccessDenied = true };
            var other = new ItemError { Source = new Item { Name = "b", Path = @"C:\b" }, DestPath = @"D:\b" };
            var notice = new ItemError { Source = new Item { Name = "c", Path = @"C:\c" }, AccessDenied = true, Retry = ErrorRetry.Notice };
            var inner = new ItemError { Message = "erro interno", AccessDenied = true };
            var dir = new ItemError { Source = new Item { Name = "d", Path = @"C:\d" }, AccessDenied = true, Retry = ErrorRetry.EmptyDir };
            var left = new ItemError
            {
                Source = new Item { Name = "e", Path = @"C:\e", Size = 10, ModifiedUtc = JobTime }, DestPath = @"D:\e", AccessDenied = true, Retry = ErrorRetry.SourceLeft,
                Copy = new JournalEntry { Kind = JournalKind.Created, Path = @"D:\e (2)", Size = 10, ModifiedUtc = JobTime.AddSeconds(1) }
            };
            var all = new List<ItemError> { denied, other, notice, inner, dir, left };
            List<ItemError> picked = ElevatedRetry.Pick(all);
            T.True(picked.Count == 3 && picked[0] == denied && picked[1] == dir && picked[2] == left, "só acesso negado, de um item, que repetir resolve");
            T.Eq(0, ElevatedRetry.Pick(null).Count, "sem lista, nada");

            T.True(ElevatedRetry.CanOffer(JobState.Finished, all, false), "terminado com erro de acesso negado: oferece");
            T.True(!ElevatedRetry.CanOffer(JobState.Running, all, false), "rodando não");
            T.True(!ElevatedRetry.CanOffer(JobState.Cancelled, all, false), "cancelado não");
            T.True(!ElevatedRetry.CanOffer(JobState.Finished, all, true), "com outra repetição em andamento não");
            T.True(!ElevatedRetry.CanOffer(JobState.Finished, new List<ItemError> { other, notice, inner }, false), "sem acesso negado não");

            var move = new JobSpec { Kind = JobKind.Move, Policy = ConflictPolicy.Replace, Verify = true };
            ElevatedRequest r = ElevatedRetry.Build(move, picked);
            T.True(r.Policy == ConflictPolicy.Replace && r.Verify, "as opções do trabalho vão junto");
            T.Eq(@"move|C:\a|D:\a", r.Items[0].Op + "|" + r.Items[0].Source + "|" + r.Items[0].Dest, "mover");
            T.Eq(@"removeDir|C:\d", r.Items[1].Op + "|" + r.Items[1].Source, "a pasta que esvaziou");
            T.Eq(@"removeSource|C:\e|D:\e (2)|10|10|" + JobTime.Ticks + "|" + JobTime.AddSeconds(1).Ticks,
                r.Items[2].Op + "|" + r.Items[2].Source + "|" + r.Items[2].Dest + "|" + r.Items[2].Size + "|" + r.Items[2].DestSize + "|" + r.Items[2].ModifiedTicks + "|" + r.Items[2].DestModifiedTicks,
                "só apagar a origem, com a cópia como foi gravada");
            var one = new List<ItemError> { denied };
            T.Eq("copy", ElevatedRetry.Build(new JobSpec { Kind = JobKind.Copy }, one).Items[0].Op, "copiar");
            T.Eq("recycle", ElevatedRetry.Build(new JobSpec { Kind = JobKind.Delete }, one).Items[0].Op, "Lixeira");
            T.Eq("delete", ElevatedRetry.Build(new JobSpec { Kind = JobKind.Delete, Permanent = true }, one).Items[0].Op, "de vez");
        }

        // O dono recusa no UAC: volta ao estado de erro, com a mensagem certa, e nada muda.
        public static void Elevated_UacRefused_ErrorsStay_RightMessage()
        {
            var m = new MemLocation();
            byte[] a, b;
            Job job = ElDeniedCopy(m, out a, out b);
            ItemError err = job.PendingErrors[0];
            string dir = Path.GetTempPath();
            int asked = 0;
            string file = null;
            T.True(ElevatedRetry.TryBegin(job), "começa");
            T.True(ElevatedRetry.IsBusy(job) && !ElevatedRetry.TryBegin(job), "uma repetição de cada vez por trabalho");
            T.Eq(1, ElevatedRetry.RunningOps().Count(o => o.Title == job.Title && o.Kind == OpKind.Elevated), "conta para fechar a janela");
            string said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", dir, delegate(string exe, string f, string sha)
            {
                asked++;
                file = f;
                T.True(File.Exists(f), "o pedido estava gravado quando o Windows perguntou");
                T.Eq(ElevatedWork.Sha256(File.ReadAllBytes(f)), sha, "com o resumo do arquivo");
                throw new Win32Exception(1223);
            });
            T.Eq(ElevatedRetry.TextRefused, said, "a mensagem da recusa");
            T.Eq(1, asked, "perguntou uma vez");
            T.True(job.PendingErrors.Count == 1 && job.PendingErrors[0] == err, "o erro continua na lista, o mesmo");
            T.True(err.AccessDenied && err.Message == "Acesso negado.", "sem mudar");
            T.Eq(JobState.Finished, job.Snapshot().State, "o trabalho continua terminado com pendências");
            T.True(m.Stat(@"Y:\dst\b.txt") == null, "nada foi copiado");
            T.True(!ElevatedRetry.IsBusy(job), "livre para tentar de novo");
            T.True(!File.Exists(file) && ElLeftovers(dir).Length == 0, "o arquivo do pedido foi apagado");
            T.True(ElevatedRetry.CanOffer(job.Snapshot().State, job.PendingErrors, ElevatedRetry.IsBusy(job)), "o botão volta a valer");
        }

        public static void Elevated_LaunchFails_OtherReason_SaysWhy()
        {
            var m = new MemLocation();
            byte[] a, b;
            Job job = ElDeniedCopy(m, out a, out b);
            string dir = Path.GetTempPath();
            T.True(ElevatedRetry.TryBegin(job), "começa");
            string said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", dir, delegate { throw new Win32Exception(2); });
            T.True(said.StartsWith(ElevatedRetry.TextLaunchFailed, StringComparison.Ordinal) && said.Length > ElevatedRetry.TextLaunchFailed.Length, "o motivo do Windows: " + said);
            T.Eq(1, job.PendingErrors.Count, "o erro continua");
            T.True(!ElevatedRetry.IsBusy(job) && ElLeftovers(dir).Length == 0, "nada sobra");

            T.True(ElevatedRetry.TryBegin(job), "de novo");
            said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", dir, delegate { });   // saiu sem gravar o resultado
            T.Eq(ElevatedRetry.TextNoResult, said, "sem resultado");
            T.Eq(1, job.PendingErrors.Count, "o erro continua");
            T.True(ElLeftovers(dir).Length == 0, "nada sobra");
        }

        public static void Elevated_Copy_Done_ErrorLeaves_JournalGrows()
        {
            var m = new MemLocation();
            byte[] a, b;
            Job job = ElDeniedCopy(m, out a, out b);
            string dir = Path.GetTempPath();
            int before = job.Journal.Count;
            T.True(ElevatedRetry.TryBegin(job), "começa");
            string said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", dir, ElInProcess(m, m));
            T.Eq(ElevatedRetry.TextDone, said, "feito");
            T.Eq(0, job.PendingErrors.Count, "o erro saiu da lista");
            T.True(IoSame(b, m.Read(@"Y:\dst\b.txt")), "o arquivo foi copiado inteiro");
            T.True(IoSame(a, m.Read(@"Y:\dst\a.txt")), "o outro continua lá");
            T.Eq(before + 1, job.Journal.Count, "o que a cópia elevada fez entrou no diário");
            T.True(job.Journal.Entries.Any(e => e.Kind == JournalKind.Created && e.Path == @"Y:\dst\b.txt"), "como arquivo criado");
            T.True(!ElevatedRetry.IsBusy(job) && ElLeftovers(dir).Length == 0, "nada sobra");
        }

        // Uma pasta que não listou: o par exato vale para pasta também, e ela vai inteira.
        public static void Elevated_Folder_CopiedWhole()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            src.BeforeList = d => { if (d == JobAlbumSrc + @"\a") throw new UnauthorizedAccessException("Acesso negado."); };
            Job job = JobRunToEnd(JobCopy(src, m, JobDst, JobAlbumSrc));
            T.Eq(1, job.PendingErrors.Count, "um erro, da pasta");
            T.True(ElevatedRetry.TryBegin(job), "começa");
            T.Eq(ElevatedRetry.TextDone, ElevatedRetry.Run(job, @"C:\PathGrid.exe", Path.GetTempPath(), ElInProcess(m, m)), "feito");
            T.Eq(0, job.PendingErrors.Count, "sem erros");
            JobAssertCopied(m, files, JobAlbumSrc, JobAlbumDst);
        }

        public static void Elevated_StillDenied_ErrorStaysWithNewReason()
        {
            var m = new MemLocation();
            byte[] a, b;
            Job job = ElDeniedCopy(m, out a, out b);
            var still = new JobProbe(m);
            still.BeforeOpenWrite = path => { throw new UnauthorizedAccessException("Negado até para o administrador."); };
            T.True(ElevatedRetry.TryBegin(job), "começa");
            string said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", Path.GetTempPath(), ElInProcess(m, still));
            T.True(said.StartsWith("1 item continua com erro, mesmo como administrador: ", StringComparison.Ordinal), said);
            T.Eq(1, job.PendingErrors.Count, "o erro continua");
            T.Eq("Negado até para o administrador.", job.PendingErrors[0].Message, "com o motivo novo");
            T.True(job.PendingErrors[0].AccessDenied, "ainda acesso negado");
            T.True(m.Stat(@"Y:\dst\b.txt") == null, "nada no destino");
        }

        public static void Elevated_TamperedRequest_NothingDone()
        {
            var m = new MemLocation();
            byte[] a, b;
            Job job = ElDeniedCopy(m, out a, out b);
            T.True(ElevatedRetry.TryBegin(job), "começa");
            string said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", Path.GetTempPath(), delegate(string exe, string file, string sha)
            {
                // alguém trocou o pedido entre a pergunta do UAC e a leitura
                var other = new ElevatedRequest();
                other.Items.Add(new ElevatedItem { Op = ElevatedItem.Delete, Source = @"X:\src\a.txt" });
                File.WriteAllText(file, other.ToJson(), new UTF8Encoding(false));
                ElevatedWork.RunFile(file, sha, m, m);
            });
            T.Eq(ElevatedWork.TextTampered, said, "recusado");
            T.True(m.Stat(@"X:\src\a.txt") != null, "nada foi apagado");
            T.Eq(1, job.PendingErrors.Count, "o erro continua");
        }

        // Mover: a cópia está no destino e só a origem não saiu. A cópia elevada só apaga a origem, e a entrada vira Moved.
        public static void Elevated_SourceLeft_RemovesSourceOnly_JournalSaysMoved()
        {
            var m = new MemLocation();
            byte[] b = IoBytes(200, 2);
            m.AddFile(@"X:\src\b.txt", b, JobTime);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            src.BeforeDelete = path => { throw new UnauthorizedAccessException("Acesso negado."); };
            Job job = JobRunToEnd(JobMove(src, m, JobDst, @"X:\src\b.txt"));
            T.Eq(1, job.PendingErrors.Count, "um erro: " + JobErrorsText(job));
            T.True(job.PendingErrors[0].AccessDenied && job.PendingErrors[0].Retry == ErrorRetry.SourceLeft, "a origem ficou, por acesso negado");
            int writes = m.WriteCount;
            T.True(ElevatedRetry.TryBegin(job), "começa");
            T.Eq(ElevatedRetry.TextDone, ElevatedRetry.Run(job, @"C:\PathGrid.exe", Path.GetTempPath(), ElInProcess(m, m)), "feito");
            T.Eq(0, job.PendingErrors.Count, "sem erros");
            T.Eq(writes, m.WriteCount, "nada copiado de novo");
            T.True(m.Stat(@"X:\src\b.txt") == null, "a origem saiu");
            T.True(IoSame(b, m.Read(@"Y:\dst\b.txt")), "a cópia continua lá");
            T.Eq(@"Moved X:\src\b.txt>Y:\dst\b.txt", JobSortedJournalText(job), "a entrada da cópia virou Moved");
        }

        public static void Elevated_SourceLeft_SourceChanged_NotDeleted()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\b.txt", IoBytes(200, 2), JobTime);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            src.BeforeDelete = path => { throw new UnauthorizedAccessException("Acesso negado."); };
            Job job = JobRunToEnd(JobMove(src, m, JobDst, @"X:\src\b.txt"));
            byte[] novo = IoBytes(321, 9);
            m.AddFile(@"X:\src\b.txt", novo, JobTime.AddHours(1));   // mudou depois da cópia
            T.True(ElevatedRetry.TryBegin(job), "começa");
            string said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", Path.GetTempPath(), ElInProcess(m, m));
            T.True(said.EndsWith(ElevatedWork.TextChanged, StringComparison.Ordinal), said);
            T.True(IoSame(novo, m.Read(@"X:\src\b.txt")), "a origem nova não foi apagada");
            T.Eq(1, job.PendingErrors.Count, "o erro continua");
            T.Eq(ElevatedWork.TextChanged, job.PendingErrors[0].Message, "com o motivo");
            T.True(!job.PendingErrors[0].AccessDenied, "e não é mais acesso negado: Tentar de novo resolve");
        }

        public static void Elevated_Delete_Recycle_And_Permanent()
        {
            foreach (bool permanent in new[] { false, true })
            {
                var m = new MemLocation();
                m.AddFile(@"X:\src\a.txt", IoBytes(10, 1), JobTime);
                var src = new JobProbe(m);
                src.BeforeDelete = path => { throw new UnauthorizedAccessException("Acesso negado."); };
                src.BeforeRecycle = paths => { throw new UnauthorizedAccessException("Acesso negado."); };
                Job job = JobRunToEnd(JobDelete(src, permanent, @"X:\src\a.txt"));
                T.True(job.PendingErrors.Count == 1 && job.PendingErrors[0].AccessDenied, "um erro de acesso negado: " + JobErrorsText(job));
                T.True(ElevatedRetry.TryBegin(job), "começa");
                T.Eq(ElevatedRetry.TextDone, ElevatedRetry.Run(job, @"C:\PathGrid.exe", Path.GetTempPath(), ElInProcess(m, m)), "feito");
                T.Eq(0, job.PendingErrors.Count, "sem erros");
                T.True(m.Stat(@"X:\src\a.txt") == null, "o item saiu");
                T.Eq(permanent ? 0 : 1, m.RecycledCount, permanent ? "de vez: nada na Lixeira" : "foi para a Lixeira");
                if (!permanent) T.True(job.Journal.Entries.Any(e => e.Kind == JournalKind.Recycled), "e o desfazer sabe disso");
            }
        }

        public static void Elevated_CancelFile_StopsBeforeNextItem()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(10, 1), JobTime);
            m.AddFile(@"X:\src\b.txt", IoBytes(10, 2), JobTime);
            m.AddDir(JobDst);
            var r = new ElevatedRequest();
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Copy, Source = @"X:\src\a.txt", Dest = @"Y:\dst\a.txt" });
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Copy, Source = @"X:\src\b.txt", Dest = @"Y:\dst\b.txt" });
            int asked = 0;
            // o pedido de cancelar chega depois do primeiro item
            ElevatedResult res = ElevatedWork.Run(r, m, m, delegate { return m.Stat(@"Y:\dst\a.txt") != null && ++asked > 0; });
            T.Eq(2, res.Items.Count, "um resultado por item");
            T.True(res.Items[0].Ok, "o primeiro foi feito");
            T.True(!res.Items[1].Ok && res.Items[1].Message == ElevatedWork.TextCancelled, "o segundo não começou");
            T.True(m.Stat(@"Y:\dst\b.txt") == null, "nada dele no destino");

            // e pelo arquivo: quem pede é a janela, por ElevatedRetry.CancelAll
            string dir = Path.GetTempPath();
            byte[] a, b;
            var m2 = new MemLocation();
            Job job = ElDeniedCopy(m2, out a, out b);
            T.True(ElevatedRetry.TryBegin(job), "começa");
            string said = ElevatedRetry.Run(job, @"C:\PathGrid.exe", dir, delegate(string exe, string file, string sha)
            {
                ElevatedRetry.CancelAll();
                T.True(File.Exists(file + ElevatedWork.CancelSuffix), "o pedido de cancelar foi gravado ao lado");
                ElevatedWork.RunFile(file, sha, m2, m2);
            });
            T.True(said.EndsWith(ElevatedWork.TextCancelled, StringComparison.Ordinal), said);
            T.True(m2.Stat(@"Y:\dst\b.txt") == null, "nada foi copiado");
            T.Eq(1, job.PendingErrors.Count, "o erro continua");
            T.True(ElLeftovers(dir).Length == 0, "nada sobra");
        }

        // Com um item no destino, a cópia elevada não decide sozinha: segue a regra do trabalho.
        public static void Elevated_Conflict_AskAtEnd_LeftForTheOwner()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(50, 1), velho = IoBytes(60, 2);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"Y:\dst\a.txt", velho, JobTime.AddDays(-1));
            var r = new ElevatedRequest { Policy = ConflictPolicy.AskAtEnd };
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Copy, Source = @"X:\src\a.txt", Dest = @"Y:\dst\a.txt" });
            ElevatedResult res = ElevatedWork.Run(r, m, m, null);
            T.True(!res.Items[0].Ok && res.Items[0].Message == ElevatedWork.TextConflict, "fica para o dono decidir");
            T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), "o existente não foi tocado");
        }

        // O processo elevado grava ao lado do pedido: só aceita o arquivo que o programa cria, na pasta temporária.
        public static void Elevated_RequestFile_WrongPlaceOrName_RefusedNothingWritten()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(10, 1), JobTime);
            m.AddDir(JobDst);
            var r = new ElevatedRequest();
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Copy, Source = @"X:\src\a.txt", Dest = @"Y:\dst\a.txt" });
            byte[] raw = new UTF8Encoding(false).GetBytes(r.ToJson());
            string sha = ElevatedWork.Sha256(raw), good = "PathGrid-admin-" + Guid.NewGuid().ToString("N") + ".json";
            string other = T.TempDir();
            var bad = new List<string>
            {
                Path.Combine(other, good),                                                   // pasta errada (ainda que dentro da temporária)
                Path.Combine(Path.GetTempPath(), "pedido-" + Guid.NewGuid().ToString("N") + ".json"),            // nome errado
                Path.Combine(Path.GetTempPath(), "PathGrid-admin-" + Guid.NewGuid().ToString("N").ToUpperInvariant() + ".json"),   // não é o que o programa gera
                Path.Combine(Path.GetTempPath(), "PathGrid-admin-" + Guid.NewGuid().ToString("N") + ".json.txt"),
                Path.Combine(Path.GetTempPath(), "PathGrid-admin-" + Guid.NewGuid().ToString("N").Substring(1) + ".json")
            };
            try
            {
                foreach (string f in bad)
                {
                    File.WriteAllBytes(f, raw);
                    T.Eq(ElevatedWork.TextTampered, ElevatedWork.CheckRequestFile(f), "recusado: " + Path.GetFileName(f));
                    T.True(!ElevatedWork.RunFile(f, sha, m, m), "não roda: " + Path.GetFileName(f));
                    T.True(!File.Exists(f + ElevatedWork.ResultSuffix) && !File.Exists(f + ElevatedWork.ResultSuffix + ".tmp"), "nada gravado ao lado");
                }
                T.Eq(ElevatedWork.TextTampered, ElevatedWork.CheckRequestFile(null), "sem caminho");
                T.Eq(ElevatedWork.TextTampered, ElevatedWork.CheckRequestFile(Path.Combine(Path.GetTempPath(), good)), "um arquivo que não existe");
                T.True(m.Stat(@"Y:\dst\a.txt") == null, "nada foi copiado");

                // o mesmo pedido, no lugar e com o nome certos, roda
                string ok = Path.Combine(Path.GetTempPath(), good);
                bad.Add(ok);
                File.WriteAllBytes(ok, raw);
                T.True(ElevatedWork.CheckRequestFile(ok) == null, "o arquivo do programa serve");
                T.True(ElevatedWork.RunFile(ok, sha, m, m), "e roda");
                T.True(ElevatedResult.FromJson(File.ReadAllText(ok + ElevatedWork.ResultSuffix)).Items[0].Ok, "com o resultado ao lado");
            }
            finally
            {
                foreach (string f in bad)
                    foreach (string x in new[] { f, f + ElevatedWork.ResultSuffix, f + ElevatedWork.ResultSuffix + ".tmp" })
                        try { File.Delete(x); } catch (Exception) { }
            }
        }

        // Um .result ou .result.tmp que já esteja lá foi plantado: a cópia elevada não grava por cima nem apaga, e não roda.
        public static void Elevated_ResultFilePlanted_RefusedNotOverwritten()
        {
            foreach (string suffix in new[] { ElevatedWork.ResultSuffix + ".tmp", ElevatedWork.ResultSuffix })
            {
                var m = new MemLocation();
                m.AddFile(@"X:\src\a.txt", IoBytes(10, 1), JobTime);
                m.AddDir(JobDst);
                var r = new ElevatedRequest();
                r.Items.Add(new ElevatedItem { Op = ElevatedItem.Copy, Source = @"X:\src\a.txt", Dest = @"Y:\dst\a.txt" });
                byte[] raw = new UTF8Encoding(false).GetBytes(r.ToJson());
                string file = Path.Combine(Path.GetTempPath(), "PathGrid-admin-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    File.WriteAllBytes(file, raw);
                    File.WriteAllText(file + suffix, "plantado");
                    T.True(!ElevatedWork.RunFile(file, ElevatedWork.Sha256(raw), m, m), "não roda com " + suffix + " já existindo");
                    T.Eq("plantado", File.ReadAllText(file + suffix), "o arquivo plantado não foi tocado");
                    T.True(m.Stat(@"Y:\dst\a.txt") == null, "nada foi copiado");
                    string otherSuffix = suffix == ElevatedWork.ResultSuffix ? ElevatedWork.ResultSuffix + ".tmp" : ElevatedWork.ResultSuffix;
                    T.True(!File.Exists(file + otherSuffix), "nada mais foi gravado");
                }
                finally
                {
                    foreach (string x in new[] { file, file + ElevatedWork.ResultSuffix, file + ElevatedWork.ResultSuffix + ".tmp" })
                        try { File.Delete(x); } catch (Exception) { }
                }
            }
        }

        public static void Elevated_Request_UndefinedValuesAndLimits_Refused()
        {
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"7\",\"items\":[]}"), "regra de conflito por número fora da enumeração");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"-1\",\"items\":[]}"), "número negativo");
            T.Eq(ConflictPolicy.Replace, ElevatedRequest.FromJson("{\"policy\":\"Replace\",\"items\":[]}").Policy, "o nome vale");
            T.Throws<FormatException>(() => ElevatedResult.FromJson("{\"items\":[{\"ok\":true,\"journal\":[{\"kind\":\"99\"}]}]}"), "entrada de diário por número fora da enumeração");

            string longPath = @"C:\" + new string('a', Tuning.ElevatedPathMax);
            var r = new ElevatedRequest();
            r.Items.Add(new ElevatedItem { Op = ElevatedItem.Delete, Source = longPath });
            T.Throws<FormatException>(() => ElevatedRequest.FromJson(r.ToJson()), "origem longa demais");
            r.Items[0] = new ElevatedItem { Op = ElevatedItem.Copy, Source = @"C:\a", Dest = longPath };
            T.Throws<FormatException>(() => ElevatedRequest.FromJson(r.ToJson()), "destino longo demais");
            r.Items[0] = new ElevatedItem { Op = ElevatedItem.Copy, Source = @"C:\a", Dest = longPath.Substring(0, Tuning.ElevatedPathMax) };
            T.Eq(1, ElevatedRequest.FromJson(r.ToJson()).Items.Count, "no limite ainda vale");

            var sb = new StringBuilder("{\"policy\":\"Skip\",\"items\":[");
            for (int i = 0; i <= Tuning.ElevatedItemsMax; i++) sb.Append(i == 0 ? "" : ",").Append("{\"op\":\"delete\",\"source\":\"a\"}");
            sb.Append("]}");
            T.True(sb.Length <= Tuning.ElevatedJsonMaxBytes, "o texto cabe; são os itens que passam");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson(sb.ToString()), "itens demais");
            T.Throws<FormatException>(() => ElevatedRequest.FromJson("{\"policy\":\"Skip\",\"items\":[]" + new string(' ', Tuning.ElevatedJsonMaxBytes) + "}"), "texto grande demais");

            // e pelo arquivo: grande demais não chega a ser lido como pedido
            string file = Path.Combine(Path.GetTempPath(), "PathGrid-admin-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                byte[] big = new byte[Tuning.ElevatedJsonMaxBytes + 1];
                for (int i = 0; i < big.Length; i++) big[i] = (byte)' ';
                File.WriteAllBytes(file, big);
                var m = new MemLocation();
                T.True(ElevatedWork.RunFile(file, ElevatedWork.Sha256(big), m, m), "o resultado diz o motivo");
                string failure = ElevatedResult.FromJson(File.ReadAllText(file + ElevatedWork.ResultSuffix)).Failure;
                T.True(failure != null && failure.StartsWith(ElevatedWork.TextUnreadable, StringComparison.Ordinal), "recusado: " + failure);
            }
            finally
            {
                foreach (string x in new[] { file, file + ElevatedWork.ResultSuffix })
                    try { File.Delete(x); } catch (Exception) { }
            }
        }

        public static void CloseRules_ElevatedOp_DescribedAndCounted()
        {
            var op = new RunningOp { Kind = OpKind.Elevated, Title = "Copiar 2 itens" };
            T.Eq("Repetição como administrador: Copiar 2 itens", CloseRules.Describe(op), "na lista do que roda");
            T.True(CloseRules.LeftBehind(op)[0].Contains("repetição como administrador"), "e no que fica para trás");
        }
    }
}
