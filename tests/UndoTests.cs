using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime UnTime = new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc);

        static UndoResult UnUndo(UndoStack s, CopyQueue q, bool allowPermanent)
        {
            UndoResult r = s.UndoLast(q, allowPermanent);
            T.True(r != null, "UndoLast devolve um resultado");
            T.True(r.SkippedChanged != null, "SkippedChanged nunca é null");
            T.True(r.Failed != null, "Failed nunca é null");
            return r;
        }

        static bool UnExists(ILocation loc, string path) { return loc.Stat(path) != null; }

        static void UnIdle(CopyQueue q)
        {
            T.True(q.WaitIdle(30000), "a fila esvaziou");
        }

        // ---- operações instantâneas ----
        public static void Undo_Rename_RestoresName()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(50, 1);
            m.AddFile(@"X:\d\a.txt", a, UnTime);
            var s = new UndoStack();
            Journal j = InstantOps.Rename(m, @"X:\d\a.txt", "b.txt");
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(a, m.Read(@"X:\d\a.txt")), "o nome antigo voltou");
            T.True(!UnExists(m, @"X:\d\b.txt"), "o nome novo saiu");
            T.Eq(1, r.Undone, "uma entrada desfeita");
            T.Eq(0, r.SkippedChanged.Count, "nada pulado");
            T.Eq("Desfeito: renomear b.txt", r.Message, "mensagem");
            T.Eq(0, s.Count, "o diário saiu da pilha");
            T.Eq(0, j.Count, "o diário foi esvaziado");
        }

        public static void Undo_NewFolder_RemovesEmpty_RecyclesIfHasContent()
        {
            var m = new MemLocation();
            m.AddDir(@"X:\d");
            var s = new UndoStack();
            var q = new CopyQueue();
            s.Push(InstantOps.NewFolder(m, @"X:\d", "Nova pasta"));
            UndoResult r = UnUndo(s, q, false);
            T.True(!UnExists(m, @"X:\d\Nova pasta"), "a pasta vazia saiu");
            T.Eq(0, m.RecycledCount, "pasta vazia não vai para a Lixeira");
            T.Eq(1, r.Undone, "desfeita");

            s.Push(InstantOps.NewFolder(m, @"X:\d", "Nova pasta"));
            m.AddFile(@"X:\d\Nova pasta\nota.txt", IoBytes(10, 2), UnTime);
            r = UnUndo(s, q, false);
            T.True(!UnExists(m, @"X:\d\Nova pasta"), "a pasta com conteúdo saiu");
            T.Eq(1, m.RecycledCount, "foi para a Lixeira, com o conteúdo");
            T.Eq("Desfeito: nova pasta Nova pasta", r.Message, "mensagem");
            T.True(UnExists(m, @"X:\d"), "a pasta de cima ficou");
        }

        // Copiar uma pasta vazia também dá um diário de uma pasta criada só; não é "nova pasta": o que foi posto nela
        // depois fica, e a pasta também.
        public static void Undo_CopyOfOneEmptyFolder_KeepsLaterContent()
        {
            var m = new MemLocation();
            m.AddDir(@"X:\src\vazia");
            m.AddDir(@"X:\dst");
            var s = new UndoStack();
            var q = new CopyQueue();
            Job job = JobRunToEnd(JobCopy(m, m, @"X:\dst", @"X:\src\vazia"));
            T.Eq(1, job.Journal.Count, "preparo: uma entrada");
            T.True(job.Journal.Entries[0].Kind == JournalKind.CreatedDir, "preparo: a pasta criada");
            s.Push(job.Journal);
            m.AddFile(@"X:\dst\vazia\depois.txt", IoBytes(10, 2), UnTime);
            UnUndo(s, q, false);
            T.True(UnExists(m, @"X:\dst\vazia\depois.txt"), "o que foi posto depois ficou");
            T.Eq(0, m.RecycledCount, "nada na Lixeira");
        }

        // ---- copiar ----
        public static void Undo_Copy_RecyclesOnlyCreated()
        {
            var m = new MemLocation();
            byte[] igual = IoBytes(100, 1), b = IoBytes(200, 2), c = IoBytes(300, 3);
            m.AddFile(@"X:\src\lote\a\1.bin", igual, UnTime);
            m.AddFile(@"X:\src\lote\a\2.bin", b, UnTime);
            m.AddFile(@"X:\src\lote\b\3.bin", c, UnTime);
            m.AddFile(@"Y:\dst\lote\a\1.bin", igual, UnTime);   // igual: a cópia pula
            var p = new JobProbe(m);
            Job job = JobRunToEnd(JobCopy(p, p, @"Y:\dst", @"X:\src\lote"));
            T.Eq(1, job.Snapshot().Identical, "um igual pulado");
            T.True(UnExists(m, @"Y:\dst\lote\b\3.bin") && UnExists(m, @"Y:\dst\lote\a\2.bin"), "copiados");

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(igual, m.Read(@"Y:\dst\lote\a\1.bin")), "o igual que já estava lá continua");
            T.True(!UnExists(m, @"Y:\dst\lote\a\2.bin"), "o criado saiu");
            T.True(!UnExists(m, @"Y:\dst\lote\b\3.bin"), "o criado saiu (pasta nova)");
            T.True(!UnExists(m, @"Y:\dst\lote\b"), "a pasta criada e agora vazia saiu");
            T.True(UnExists(m, @"Y:\dst\lote\a"), "a pasta que já existia ficou");
            T.Eq(2, m.RecycledCount, "os dois criados estão na Lixeira");
            T.Eq("2", string.Join(",", p.RecycleSizes), "uma chamada a Recycle com a lista inteira");
            T.Eq(3, r.Undone, "dois arquivos e uma pasta");
            T.Eq(0, r.SkippedChanged.Count, "nada pulado");
            T.Eq("Desfeito: copiar 1 item", r.Message, "mensagem");
            T.True(IoSame(b, m.Read(@"X:\src\lote\a\2.bin")) && IoSame(c, m.Read(@"X:\src\lote\b\3.bin")), "a origem não foi tocada");
        }

        public static void Undo_Copy_NoRecycle_NeedsConfirm_ThenDeletes()
        {
            var m = new MemLocation();
            m.RecycleSupported = false;
            m.AddFile(@"X:\src\a.txt", IoBytes(10, 1), UnTime);
            m.AddFile(@"X:\src\b.txt", IoBytes(20, 2), UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt", @"X:\src\b.txt"));
            var s = new UndoStack();
            var q = new CopyQueue();
            s.Push(job.Journal);
            int entries = job.Journal.Count;

            UndoResult r = UnUndo(s, q, false);
            T.True(r.NeedsPermanentConfirm, "pede confirmação");
            T.True(r.Message == null, "sem mensagem: quem chama pergunta");
            T.Eq(0, r.Undone, "nada desfeito");
            T.True(UnExists(m, @"Y:\dst\a.txt") && UnExists(m, @"Y:\dst\b.txt"), "nada apagado");
            T.Eq(1, s.Count, "o diário continua na pilha");
            T.Eq(entries, job.Journal.Count, "o diário continua inteiro");

            r = UnUndo(s, q, true);
            T.True(!r.NeedsPermanentConfirm, "não pede de novo");
            T.True(!UnExists(m, @"Y:\dst\a.txt") && !UnExists(m, @"Y:\dst\b.txt"), "apagados de vez");
            T.Eq(2, r.Undone, "dois desfeitos");
            T.Eq(0, s.Count, "saiu da pilha");
            T.True(UnExists(m, @"X:\src\a.txt") && UnExists(m, @"X:\src\b.txt"), "a origem ficou");
        }

        public static void Undo_Replace_RestoresOld()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, UnTime);
            m.AddFile(@"Y:\dst\a.txt", velho, UnTime.AddDays(-1));
            JobSpec spec = JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.True(IoSame(novo, m.Read(@"Y:\dst\a.txt")), "substituído");

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), "o antigo voltou com o conteúdo original");
            T.Eq(UnTime.AddDays(-1), m.Stat(@"Y:\dst\a.txt").ModifiedUtc, "com a data dele");
            T.Eq(1, m.RecycledCount, "o novo está na Lixeira (e o antigo saiu dela)");
            T.Eq(1, r.Undone, "uma entrada");
            T.Eq(0, r.SkippedChanged.Count, "nada pulado");
        }

        public static void Undo_Replace_NoToken_RemovesNewOnly()
        {
            var m = new MemLocation();
            m.RecycleSupported = false;
            byte[] novo = IoBytes(100, 1);
            m.AddFile(@"X:\src\a.txt", novo, UnTime);
            m.AddFile(@"Y:\dst\a.txt", IoBytes(77, 2), UnTime.AddDays(-1));
            JobSpec spec = JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            JournalEntry e = job.Journal.Entries[0];
            T.Eq(JournalKind.Replaced, e.Kind, "Replaced");
            T.True(e.RecycleToken == null, "sem token: o antigo saiu de vez");

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), true);
            T.True(!UnExists(m, @"Y:\dst\a.txt"), "o novo saiu e não há o que pôr no lugar");
            T.Eq(1, r.Undone, "uma entrada");
            T.Eq(0, r.SkippedChanged.Count, "nada pulado");
            T.True(IoSame(novo, m.Read(@"X:\src\a.txt")), "a origem ficou");
        }

        // Substituir que falhou no meio deixou o antigo na Lixeira e uma entrada Recycled no diário da cópia.
        public static void Undo_ReplaceFailed_RestoresOldFromBin()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, UnTime);
            m.AddFile(@"Y:\dst\a.txt", velho, UnTime.AddDays(-1));
            var spy = new SpyLocation(m);
            spy.BeforeCommit = () => { throw new IOException("falhou ao dar o nome final."); };
            spy.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };
            JobSpec spec = JobCopy(spy, spy, @"Y:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.True(!UnExists(m, @"Y:\dst\a.txt"), "o antigo ficou na Lixeira");
            spy.BeforeRestore = null;

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), "o antigo voltou");
            T.Eq(1, r.Undone, "uma entrada");
        }

        // ---- mover ----
        public static void Undo_MoveSameVolume_MovesBack()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(10, 1), b = IoBytes(20, 2);
            m.AddFile(@"X:\src\a.txt", a, UnTime);
            m.AddFile(@"X:\src\pasta\b.txt", b, UnTime);
            m.AddDir(@"X:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\a.txt", @"X:\src\pasta"));
            T.True(UnExists(m, @"X:\dst\pasta\b.txt") && !UnExists(m, @"X:\src\pasta"), "movidos");

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(a, m.Read(@"X:\src\a.txt")) && IoSame(b, m.Read(@"X:\src\pasta\b.txt")), "voltaram");
            T.Eq("", JobNames(m, @"X:\dst"), "o destino ficou como estava");
            T.Eq(2, r.Undone, "dois");
            T.Eq(0, m.RecycledCount, "nada foi para a Lixeira");
            T.True(r.FollowUp == null, "sem trabalho de volta");
            T.Eq("Desfeito: mover 2 itens", r.Message, "mensagem");
        }

        public static void Undo_MoveSameVolume_Replace_RestoresOld()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, UnTime);
            m.AddFile(@"X:\dst\a.txt", velho, UnTime.AddDays(-1));
            JobSpec spec = JobMove(m, m, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            JournalEntry e = job.Journal.Entries[0];
            T.True(e.Kind == JournalKind.Moved && e.RecycleToken != null, "Moved com o token do antigo");

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(novo, m.Read(@"X:\src\a.txt")), "o novo voltou para a origem");
            T.True(IoSame(velho, m.Read(@"X:\dst\a.txt")), "o antigo voltou da Lixeira");
            T.Eq(0, m.RecycledCount, "a Lixeira ficou vazia");
            T.Eq(1, r.Undone, "uma entrada");

            // Um antigo de outra vez já ocupa o nome posto de lado: este sai com número, e o desfazer o traz de volta.
            m = new MemLocation();
            byte[] sobra = IoBytes(33, 3);
            m.AddFile(@"X:\src\a.txt", novo, UnTime);
            m.AddFile(@"X:\dst\a.txt", velho, UnTime.AddDays(-1));
            m.AddFile(PathUtil.Aside(@"X:\dst\a.txt", 1), sobra, UnTime.AddDays(-2));
            spec = JobMove(m, m, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.True(job.Journal.Entries[0].RecycleToken != null, "o antigo foi para a Lixeira");
            s = new UndoStack();
            s.Push(job.Journal);
            r = UnUndo(s, new CopyQueue(), false);
            T.Eq(1, r.Undone, "desfeito");
            T.True(IoSame(velho, m.Read(@"X:\dst\a.txt")) && IoSame(novo, m.Read(@"X:\src\a.txt")), "cada um no seu lugar");
            T.True(IoSame(sobra, m.Read(PathUtil.Aside(@"X:\dst\a.txt", 1))), "a sobra de antes não foi tocada");
        }

        public static void Undo_Move_OriginalPlaceTaken_Skipped()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(10, 1), outro = IoBytes(30, 3);
            m.AddFile(@"X:\src\a.txt", a, UnTime);
            m.AddDir(@"X:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\a.txt"));
            m.AddFile(@"X:\src\a.txt", outro, UnTime.AddDays(1));   // o dono criou outro com o mesmo nome

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(a, m.Read(@"X:\dst\a.txt")), "o movido ficou onde está");
            T.True(IoSame(outro, m.Read(@"X:\src\a.txt")), "o novo da origem não foi tocado");
            T.Eq(@"X:\dst\a.txt", string.Join("|", r.SkippedChanged), "listado");
            T.Eq(0, r.Undone, "nada desfeito");
            T.Eq(0, s.Count, "o diário saiu da pilha mesmo assim");
        }

        public static void Undo_MoveCrossVolume_ReturnsFollowUpJob()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2), c = IoBytes(300, 3), velho = IoBytes(50, 4);
            m.AddFile(@"X:\src\a.txt", a, UnTime);
            m.AddFile(@"X:\src\b.txt", b, UnTime);
            m.AddFile(@"Y:\dst\b.txt", velho, UnTime.AddDays(-1));   // substituído pelo mover
            m.AddFile(@"Y:\dst\c.txt", c, UnTime);                   // já estava lá
            JobSpec spec = JobMove(m, m, @"Y:\dst", @"X:\src\a.txt", @"X:\src\b.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.True(!UnExists(m, @"X:\src\a.txt") && !UnExists(m, @"X:\src\b.txt"), "movidos");

            var s = new UndoStack();
            var q = new CopyQueue();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, q, false);
            T.True(r.FollowUp != null, "um trabalho leva os arquivos de volta");
            T.Eq(JobKind.Move, r.FollowUp.Spec.Kind, "de mover");
            T.Eq(2, r.Undone, "os dois pares contam");
            T.Eq("Desfazendo: mover 2 itens", r.Message, "mensagem");
            T.Eq(0, s.Count, "o diário saiu da pilha");
            T.True(q.Jobs.Contains(r.FollowUp), "já está na fila");
            UnIdle(q);
            T.True(IoSame(a, m.Read(@"X:\src\a.txt")) && IoSame(b, m.Read(@"X:\src\b.txt")), "de volta na origem");
            T.True(!UnExists(m, @"Y:\dst\a.txt"), "saiu do destino");
            T.True(IoSame(velho, m.Read(@"Y:\dst\b.txt")), "o antigo substituído voltou da Lixeira");
            T.True(IoSame(c, m.Read(@"Y:\dst\c.txt")), "o que já existia no destino continua lá");
            T.Eq(0, s.Count, "o trabalho de volta não entra na pilha");
        }

        // O trabalho de volta é começado por quem pediu o desfazer (os comandos o acompanham como os outros). Se ele não
        // começa (a janela está fechando), os arquivos ficam onde estão e o resultado diz que não foram desfeitos.
        public static void Undo_MoveCrossVolume_FollowUpStartedByCaller()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\src\a.txt", a, UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt"));
            var s = new UndoStack();
            var q = new CopyQueue();
            var started = new List<JobSpec>();
            s.Push(job.Journal);
            UndoResult r = s.UndoLast(delegate(JobSpec spec) { started.Add(spec); return q.Enqueue(spec); }, false);
            T.Eq(1, started.Count, "começado por quem chamou");
            T.True(r.FollowUp != null && ReferenceEquals(r.FollowUp.Spec, started[0]), "o trabalho devolvido é o que ele começou");
            UnIdle(q);
            T.True(IoSame(a, m.Read(@"X:\src\a.txt")), "de volta na origem");

            job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt"));
            s.Push(job.Journal);
            r = s.UndoLast(delegate(JobSpec spec) { return null; }, false);
            T.True(r.FollowUp == null, "nenhum trabalho");
            T.Eq(0, r.Undone, "nada desfeito");
            T.Eq("Desfeito em parte: 1 item não pôde ser desfeito (o trabalho de volta não começou). Ctrl+Z de novo tenta esse item.",
                r.Message, "mensagem");
            T.True(IoSame(a, m.Read(@"Y:\dst\a.txt")) && !UnExists(m, @"X:\src\a.txt"), "o arquivo ficou onde estava");
            T.Eq(1, s.Count, "não começou: o diário fica para tentar de novo");

            r = UnUndo(s, q, false);
            T.True(r.FollowUp != null, "na segunda vez o trabalho começa");
            UnIdle(q);
            T.True(IoSame(a, m.Read(@"X:\src\a.txt")), "de volta na origem");
            T.Eq(0, s.Count, "o diário saiu da pilha");
        }

        public static void Undo_MoveCrossVolume_RemovesFoldersTheMoveCreated()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\src\pasta\sub\a.txt", a, UnTime);
            m.AddDir(@"X:\src\pasta\vazia");
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\pasta"));
            T.True(!UnExists(m, @"X:\src\pasta"), "a pasta da origem saiu");
            T.True(UnExists(m, @"Y:\dst\pasta\sub\a.txt"), "movido");

            var s = new UndoStack();
            var q = new CopyQueue();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, q, false);
            T.True(r.FollowUp != null, "trabalho de volta");
            UnIdle(q);
            T.True(IoSame(a, m.Read(@"X:\src\pasta\sub\a.txt")), "de volta");
            T.True(m.Stat(@"X:\src\pasta\vazia") != null && m.Stat(@"X:\src\pasta\vazia").IsDir, "a pasta vazia da origem voltou");
            T.True(!UnExists(m, @"Y:\dst\pasta"), "as pastas que o mover criou saíram");
            T.True(UnExists(m, @"Y:\dst"), "a pasta de destino ficou");
            T.Eq(0, r.SkippedChanged.Count, "nada pulado");
        }

        // ---- excluir ----
        public static void Undo_Delete_RestoresFromRecycle()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(10, 1), b = IoBytes(20, 2);
            m.AddFile(@"X:\d\a.txt", a, UnTime);
            m.AddFile(@"X:\d\p\b.txt", b, UnTime);
            Job job = JobRunToEnd(JobDelete(m, false, @"X:\d\a.txt", @"X:\d\p"));
            T.True(!UnExists(m, @"X:\d\a.txt") && !UnExists(m, @"X:\d\p"), "excluídos");

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(a, m.Read(@"X:\d\a.txt")) && IoSame(b, m.Read(@"X:\d\p\b.txt")), "voltaram da Lixeira");
            T.Eq(0, m.RecycledCount, "a Lixeira ficou vazia");
            T.Eq(2, r.Undone, "dois");
            T.Eq("Desfeito: excluir 2 itens", r.Message, "mensagem");
        }

        // ---- conferência ----
        public static void Undo_ChangedItem_SkippedAndListed()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 3, 100);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobCopy(m, m, @"Y:\dst", @"X:\src\lote"));
            byte[] editado = IoBytes(150, 9);
            m.AddFile(@"Y:\dst\lote\f001.bin", editado, UnTime.AddDays(3));   // o dono mudou depois

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(editado, m.Read(@"Y:\dst\lote\f001.bin")), "o alterado ficou");
            T.True(!UnExists(m, @"Y:\dst\lote\f000.bin") && !UnExists(m, @"Y:\dst\lote\f002.bin"), "os outros saíram");
            T.Eq(1, r.SkippedChanged.Count, "um listado");
            T.Eq(@"Y:\dst\lote\f001.bin", r.SkippedChanged[0], "o caminho dele");
            T.True(UnExists(m, @"Y:\dst\lote"), "a pasta com o alterado ficou");
            T.Eq(2, r.Undone, "dois desfeitos");
            T.Eq(0, s.Count, "saiu da pilha");
        }

        public static void Undo_ChangedItem_SameSizeOtherDate_Skipped()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt"));
            byte[] editado = IoBytes(100, 2);
            m.AddFile(@"Y:\dst\a.txt", editado, UnTime.AddSeconds(Tuning.IdenticalToleranceSeconds + 1));

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(editado, m.Read(@"Y:\dst\a.txt")), "mesmo tamanho e outra data: ficou");
            T.Eq(1, r.SkippedChanged.Count, "listado");
        }

        public static void Undo_PartialJob_UndoesOnlyCompleted()
        {
            var m = new MemLocation();
            m.WriteDelayMs = 5;
            JobFlat(m, @"X:\src\lote", 30, 2000);
            m.AddDir(@"Y:\dst");
            m.AddFile(@"Y:\dst\antes.txt", IoBytes(10, 5), UnTime);
            var job = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\lote"));
            JobRunner run = JobStart(job);
            T.True(TrWaitUntil(() => job.Snapshot().FilesDone >= 3, 15000), "a cópia começou");
            job.Cancel();
            JobFinish(run);
            int copied = job.Journal.Entries.Count(e => e.Kind == JournalKind.Created);
            T.True(copied >= 3 && copied < 30, "cancelado no meio: " + copied);

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(!UnExists(m, @"Y:\dst\lote"), "o que a cópia fez saiu, e a pasta criada também");
            T.Eq(copied, m.RecycledCount, "só os copiados foram para a Lixeira");
            T.Eq(copied + 1, r.Undone, "os copiados e a pasta");
            T.True(UnExists(m, @"Y:\dst\antes.txt"), "o que já estava lá ficou");
            for (int i = 0; i < 30; i++)
                T.True(UnExists(m, @"X:\src\lote\f" + i.ToString("000") + ".bin"), "a origem ficou inteira");
        }

        // Uma passada do trabalho ainda escreve no diário: o desfazer não lê nem mexe nele até ela terminar.
        public static void Undo_JobInPass_LeftAlone()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 3, 100);
            m.AddDir(@"Y:\dst");
            var gate = new ManualResetEventSlim(false);
            m.WriteGate = gate;
            var job = new Job(JobCopy(m, m, @"Y:\dst", @"X:\src\lote"));
            JobRunner run = JobStart(job);
            try
            {
                T.True(TrWaitUntil(() => job.Journal.Count > 0, 15000), "a pasta criada já está no diário");
                var s = new UndoStack();
                s.Push(job.Journal);
                UndoResult r = UnUndo(s, new CopyQueue(), false);
                T.Eq(0, r.Undone, "nada desfeito");
                T.Eq("A última operação ainda está em andamento.", r.Message, "mensagem");
                T.Eq(1, s.Count, "o diário continua na pilha");
                T.True(UnExists(m, @"Y:\dst\lote"), "nada tocado");
                gate.Set();
                JobFinish(run);
                r = UnUndo(s, new CopyQueue(), false);
                T.Eq(4, r.Undone, "terminada a passada, desfaz tudo");
                T.True(!UnExists(m, @"Y:\dst\lote"), "saiu");
            }
            finally { gate.Set(); }
        }

        // ---- pilha e mensagens ----
        public static void Undo_Stack_KeepsLast20_PopsInOrder()
        {
            var m = new MemLocation();
            var s = new UndoStack();
            for (int i = 0; i < 25; i++)
            {
                m.AddFile(@"X:\d\f" + i + ".txt", IoBytes(10, i), UnTime);
                s.Push(InstantOps.Rename(m, @"X:\d\f" + i + ".txt", "g" + i + ".txt"));
            }
            T.Eq(Tuning.UndoMax, s.Count, "guarda só os últimos 20");
            T.Eq("renomear g24.txt", s.Peek().Title, "o mais recente em cima");
            var q = new CopyQueue();
            for (int i = 24; i >= 5; i--)
            {
                UndoResult r = UnUndo(s, q, false);
                T.Eq("Desfeito: renomear g" + i + ".txt", r.Message, "na ordem inversa");
                T.True(UnExists(m, @"X:\d\f" + i + ".txt"), "desfeito " + i);
            }
            T.Eq(0, s.Count, "vazia");
            T.True(s.Peek() == null, "Peek null");
            for (int i = 0; i < 5; i++) T.True(UnExists(m, @"X:\d\g" + i + ".txt"), "os mais antigos ficaram como estão");
        }

        public static void Undo_Message_UsesJournalTitle()
        {
            var m = new MemLocation();
            for (int i = 0; i < 3; i++) m.AddFile(@"X:\src\a" + i + ".txt", IoBytes(10, i), UnTime);
            m.AddDir(@"X:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\a0.txt", @"X:\src\a1.txt", @"X:\src\a2.txt"));
            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq("Desfeito: mover 3 itens", r.Message, "mensagem");
        }

        public static void Undo_Message_Singular()
        {
            foreach (int changed in new[] { 1, 2 })
            {
                var m = new MemLocation();
                JobFlat(m, @"X:\src\lote", 3, 100);
                m.AddDir(@"Y:\dst");
                Job job = JobRunToEnd(JobCopy(m, m, @"Y:\dst", @"X:\src\lote"));
                for (int i = 0; i < changed; i++)
                    m.AddFile(@"Y:\dst\lote\f00" + i + ".bin", IoBytes(7, i), UnTime);
                var s = new UndoStack();
                s.Push(job.Journal);
                UndoResult r = UnUndo(s, new CopyQueue(), false);
                T.Eq(changed == 1
                    ? "Desfeito em parte: 1 item foi alterado depois e ficou como está."
                    : "Desfeito em parte: 2 itens foram alterados depois e ficaram como estão.", r.Message, "mensagem " + changed);
            }
        }

        public static void Undo_Empty_Message()
        {
            var s = new UndoStack();
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq("Nada para desfazer.", r.Message, "mensagem");
            T.Eq(0, r.Undone, "nada");
            T.True(r.FollowUp == null && !r.NeedsPermanentConfirm, "nada mais");
        }

        public static void Undo_PushEmptyJournal_Ignored()
        {
            var s = new UndoStack();
            s.Push(new Journal("copiar 1 item", new MemLocation()));
            s.Push(null);
            T.Eq(0, s.Count, "vazio não entra");
            T.True(s.Peek() == null, "Peek null");
        }

        public static void Undo_PushSameJournalTwice_OneEntry()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\d\a.txt", IoBytes(10, 1), UnTime);
            m.AddFile(@"X:\d\b.txt", IoBytes(10, 2), UnTime);
            var s = new UndoStack();
            Journal j1 = InstantOps.Rename(m, @"X:\d\a.txt", "a2.txt");
            Journal j2 = InstantOps.Rename(m, @"X:\d\b.txt", "b2.txt");
            s.Push(j1);
            s.Push(j2);
            s.Push(j2);
            s.Push(j1);
            T.Eq(2, s.Count, "cada diário uma vez");
            T.True(ReferenceEquals(j2, s.Peek()), "a ordem não muda");
        }

        // ---- revisão, rodada 1 ----
        // Substituir falhou (o antigo ficou na Lixeira, Recycled), o dono repetiu e a cópia entrou (Created no mesmo
        // caminho). O lugar que o desfazer libera ao remover o novo serve para o antigo voltar.
        public static void Undo_ReplaceFailed_Retried_OriginalBack()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, UnTime);
            m.AddFile(@"Y:\dst\a.txt", velho, UnTime.AddDays(-1));
            var spy = new SpyLocation(m);
            spy.BeforeCommit = () => { throw new IOException("falhou ao dar o nome final."); };
            spy.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };
            JobSpec spec = JobCopy(spy, spy, @"Y:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.Eq(1, job.PendingErrors.Count, "falhou");
            spy.BeforeCommit = null;
            spy.BeforeRestore = null;
            job.RetryErrors();
            JobFinish(JobStart(job));
            T.True(IoSame(novo, m.Read(@"Y:\dst\a.txt")), "na segunda passada o novo entrou");
            T.Eq("Recycled,Created", string.Join(",", job.Journal.Entries.Select(e => e.Kind.ToString())), "o diário");

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), "o original voltou");
            T.Eq(0, r.SkippedChanged.Count, "nada listado");
            T.Eq(2, r.Undone, "as duas entradas");
            T.Eq(1, m.RecycledCount, "só o novo na Lixeira");
        }

        // O novo saiu, mas o antigo não voltou da Lixeira: é falha de E/S, com o motivo, não "o item mudou". O diário fica
        // com uma entrada para trazer o antigo de volta, e o próximo Ctrl+Z traz.
        public static void Undo_Replace_OldNotRestored_KeptAsRecycled_RetryBringsItBack()
        {
            var m = new MemLocation();
            byte[] velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddFile(@"Y:\dst\a.txt", velho, UnTime.AddDays(-1));
            var spy = new SpyLocation(m);
            JobSpec spec = JobCopy(spy, spy, @"Y:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            spy.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };

            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq("Desfeito em parte: 1 item não pôde ser desfeito (a versão anterior ficou na Lixeira: a Lixeira não respondeu). "
                + "Ctrl+Z de novo tenta esse item.", r.Message, "mensagem");
            T.Eq(0, r.SkippedChanged.Count, "não é alteração do dono");
            T.Eq(@"Y:\dst\a.txt", string.Join("|", r.Failed), "falhou");
            T.Eq(2, m.RecycledCount, "o novo e o antigo estão na Lixeira");
            T.Eq(1, s.Count, "fica na pilha");
            T.Eq(@"Recycled Y:\dst\a.txt", string.Join("|", job.Journal.Entries.Select(e => e.Kind + " " + e.Path)), "só trazer o antigo");

            spy.BeforeRestore = null;
            r = UnUndo(s, new CopyQueue(), false);
            T.Eq("Desfeito: o que faltou de copiar 1 item", r.Message, "na segunda vez");
            T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), "o antigo voltou");
            T.Eq(1, m.RecycledCount, "só o novo na Lixeira");
            T.Eq(0, s.Count, "a pilha ficou vazia");
        }

        // A entrada que traria o antigo de volta, com o item já fora da Lixeira (o dono esvaziou): "alterado", e o diário
        // sai da pilha.
        public static void Undo_KeptRecycled_TokenSpent_Changed()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddFile(@"Y:\dst\a.txt", IoBytes(77, 2), UnTime.AddDays(-1));
            var spy = new SpyLocation(m);
            JobSpec spec = JobCopy(spy, spy, @"Y:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            string token = job.Journal.Entries.Single().RecycleToken;
            spy.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };
            var s = new UndoStack();
            s.Push(job.Journal);
            UnUndo(s, new CopyQueue(), false);
            T.Eq(1, s.Count, "preparo: fica na pilha");

            spy.BeforeRestore = null;
            m.Restore(token, @"Y:\dst\a.txt");                                       // o dono tirou da Lixeira...
            m.DeletePermanent(@"Y:\dst\a.txt");                                       // ...e apagou
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(@"Y:\dst\a.txt", string.Join("|", r.SkippedChanged), "alterado");
            T.Eq(0, r.Failed.Count, "não é falha");
            T.Eq(0, s.Count, "saiu da pilha");
        }

        // Crítico da revisão: o diário que fica na pilha guarda as entradas de verdade. Mover entre volumes com a origem
        // que não saiu, desfazer com erro de E/S, repetir os erros do trabalho (a origem sai e a entrada vira Moved): o
        // próximo Ctrl+Z leva o arquivo de volta, nunca apaga a única cópia.
        public static void Undo_KeptJournal_SourceLeftRetried_NextUndoMovesBack()
        {
            var m = new MemLocation();
            m.RecycleSupported = false;
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\src\a.txt", a, UnTime);
            m.AddDir(@"Y:\dst");
            m.FailDelete(@"X:\src\a.txt");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt"));
            T.Eq(1, job.PendingErrors.Count, "preparo: a origem ficou");
            T.Eq("Created", string.Join(",", job.Journal.Entries.Select(e => e.Kind.ToString())), "preparo: o diário");

            var s = new UndoStack();
            var q = new CopyQueue();
            s.Push(job.Journal);
            m.FailDelete(@"Y:\dst\a.txt");
            UndoResult r = UnUndo(s, q, true);
            T.Eq(1, r.Failed.Count, "o desfazer falhou por E/S");
            T.Eq(1, s.Count, "o diário ficou");

            m.ClearFailDelete(@"X:\src\a.txt");
            m.ClearFailDelete(@"Y:\dst\a.txt");
            job.RetryErrors();
            JobFinish(JobStart(job));
            T.True(!UnExists(m, @"X:\src\a.txt"), "preparo: a origem saiu na repetição");
            T.Eq("Moved", string.Join(",", job.Journal.Entries.Select(e => e.Kind.ToString())), "a entrada no diário virou Moved");

            r = UnUndo(s, q, true);
            T.True(r.FollowUp != null, "trabalho de volta, não remoção");
            UnIdle(q);
            T.True(IoSame(a, m.Read(@"X:\src\a.txt")), "o arquivo voltou para a origem");
            T.True(!UnExists(m, @"Y:\dst\a.txt"), "e saiu do destino");
        }

        // Uma nova tentativa que não avança (as mesmas entradas falham de novo): o diário sai da pilha, a mensagem diz o
        // que ficou, e o próximo Ctrl+Z desfaz a operação anterior.
        public static void Undo_RetryWithoutProgress_JournalLeavesStack()
        {
            T.Eq("Não foi possível desfazer 1 item de novo; ele fica como está (negado). O próximo Ctrl+Z desfaz a operação anterior.",
                UndoStack.GiveUpText(1, "negado.", 0, true), "um, com anterior");
            T.Eq("Não foi possível desfazer 3 itens de novo; eles ficam como estão (negado; e mais 2 erros).",
                UndoStack.GiveUpText(3, "negado", 2, false), "vários, sem anterior");

            var m = new MemLocation();
            m.AddFile(@"X:\d\velho.txt", IoBytes(10, 1), UnTime);
            m.AddFile(@"X:\d\a.txt", IoBytes(10, 2), UnTime);
            var s = new UndoStack();
            s.Push(InstantOps.Rename(m, @"X:\d\velho.txt", "velho2.txt"));
            s.Push(InstantOps.Rename(m, @"X:\d\a.txt", "b.txt"));
            m.SetOffline(@"X:\", true);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(2, s.Count, "primeira falha: fica");
            r = UnUndo(s, new CopyQueue(), false);
            T.Eq(@"Não foi possível desfazer 1 item de novo; ele fica como está (volume fora do ar: X:\). O próximo Ctrl+Z desfaz a operação anterior.",
                r.Message, "mensagem");
            T.Eq(@"X:\d\b.txt", string.Join("|", r.Failed), "o que ficou");
            T.Eq(1, s.Count, "saiu da pilha");
            m.SetOffline(@"X:\", false);
            r = UnUndo(s, new CopyQueue(), false);
            T.Eq("Desfeito: renomear velho2.txt", r.Message, "o próximo desfaz a anterior");
            T.True(UnExists(m, @"X:\d\b.txt"), "o que ficou, ficou");
        }

        // Com mais de um motivo: o primeiro e quantos mais.
        public static void Undo_Message_SeveralReasons()
        {
            var m = new MemLocation();
            m.RecycleSupported = false;
            JobFlat(m, @"X:\src\lote", 3, 100);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobCopy(m, m, @"Y:\dst", @"X:\src\lote"));
            m.FailDelete(@"Y:\dst\lote\f001.bin");
            m.FailDelete(@"Y:\dst\lote\f002.bin");
            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), true);
            T.True(r.Message.StartsWith(@"Desfeito em parte: 2 itens não puderam ser desfeitos (falha ao apagar: Y:\dst\lote\f00")
                && r.Message.EndsWith(".bin; e mais 1 erro). Ctrl+Z de novo tenta esses itens."), "mensagem: " + r.Message);
        }

        // O trabalho de volta falha por E/S num par: no fim, ele vai para Failed com o motivo, não para os alterados.
        public static void Undo_MoveCrossVolume_FollowUpIoFailure_SettledFailed()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt"));
            var s = new UndoStack();
            UndoResult done = null;
            s.Settled += res => { done = res; };
            var q = new CopyQueue();
            s.Push(job.Journal);
            m.FailRead(@"Y:\dst\a.txt");
            UndoResult r = UnUndo(s, q, false);
            T.True(r.FollowUp != null, "trabalho de volta");
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado");
            T.Eq(@"Y:\dst\a.txt", string.Join("|", done.Failed), "falhou por E/S");
            T.Eq(0, done.SkippedChanged.Count, "não é alteração");
            T.True(done.Message.StartsWith("Desfeito em parte: 1 item não pôde ser desfeito ("), "com o motivo: " + done.Message);
        }

        // ---- revisão, rodada 2 ----
        // Trabalho de volta: o antigo de um par que voltou não sai da Lixeira por erro de E/S. Falha com o motivo, e um
        // diário com o que falta entra na pilha; o próximo Ctrl+Z traz o antigo.
        public static void Undo_MoveCrossVolume_FollowUp_OldNotBack_KeptForRetry()
        {
            var m = new MemLocation();
            byte[] b = IoBytes(200, 2), velho = IoBytes(50, 4);
            m.AddFile(@"X:\src\b.txt", b, UnTime);
            m.AddFile(@"Y:\dst\b.txt", velho, UnTime.AddDays(-1));
            var spy = new SpyLocation(m);
            JobSpec spec = JobMove(spy, spy, @"Y:\dst", @"X:\src\b.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            var s = new UndoStack();
            UndoResult done = null;
            s.Settled += res => { done = res; };
            var q = new CopyQueue();
            s.Push(job.Journal);
            spy.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };
            UndoResult r = UnUndo(s, q, false);
            T.True(r.FollowUp != null, "trabalho de volta");
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado");
            T.Eq(@"Y:\dst\b.txt", string.Join("|", done.Failed), "falhou, com o caminho do antigo");
            T.Eq(0, done.SkippedChanged.Count, "não é alteração");
            T.Eq("Desfeito em parte: 1 item não pôde ser desfeito (a versão anterior ficou na Lixeira: a Lixeira não respondeu). "
                + "Ctrl+Z de novo tenta esse item.", done.Message, "mensagem");
            T.True(IoSame(b, m.Read(@"X:\src\b.txt")), "o movido voltou");
            T.Eq(1, s.Count, "o que falta entrou na pilha");
            T.Eq("o que faltou de mover 1 item", s.Peek().Title, "com o nome do que falta");

            spy.BeforeRestore = null;
            r = UnUndo(s, q, false);
            T.Eq("Desfeito: o que faltou de mover 1 item", r.Message, "na segunda vez");
            T.True(IoSame(velho, m.Read(@"Y:\dst\b.txt")), "o antigo voltou");
            T.Eq(0, s.Count, "a pilha ficou vazia");
        }

        // Trabalho de volta, com a Lixeira já esvaziada: o par conta como desfeito, e a mensagem diz que a versão anterior
        // já não estava lá; nada entra na pilha.
        public static void Undo_MoveCrossVolume_FollowUp_OldGoneFromBin_SaysSo()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\b.txt", IoBytes(200, 2), UnTime);
            m.AddFile(@"Y:\dst\b.txt", IoBytes(50, 4), UnTime.AddDays(-1));
            JobSpec spec = JobMove(m, m, @"Y:\dst", @"X:\src\b.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            m.EmptyRecycleBin();
            var s = new UndoStack();
            UndoResult done = null;
            s.Settled += res => { done = res; };
            var q = new CopyQueue();
            s.Push(job.Journal);
            UnUndo(s, q, false);
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado");
            T.Eq(1, done.Undone, "o par voltou");
            T.Eq(0, done.Failed.Count + done.SkippedChanged.Count, "nada listado");
            T.Eq("Desfeito em parte: a versão anterior de 1 item já não estava na Lixeira.", done.Message, "mensagem");
            T.Eq(0, s.Count, "nada na pilha");
        }

        // Caminho direto, com a Lixeira já esvaziada: o novo saiu, então conta como desfeito, e a mensagem diz que a
        // versão anterior já não estava lá.
        public static void Undo_Replace_OldGoneFromBin_UndoneAndSaysSo()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddFile(@"Y:\dst\a.txt", IoBytes(77, 2), UnTime.AddDays(-1));
            JobSpec spec = JobCopy(m, m, @"Y:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            m.EmptyRecycleBin();
            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(1, r.Undone, "o novo saiu");
            T.Eq(0, r.Failed.Count + r.SkippedChanged.Count, "nada listado");
            T.Eq("Desfeito em parte: a versão anterior de 1 item já não estava na Lixeira.", r.Message, "mensagem");
            T.True(!UnExists(m, @"Y:\dst\a.txt"), "o novo não está mais lá");
            T.Eq(0, s.Count, "saiu da pilha");
        }

        // Desfazer uma exclusão para a Lixeira com a unidade desligada na hora: não é "alterado depois" (o item não saiu
        // da Lixeira); é falha, e o diário fica.
        public static void Undo_RestoreWithVolumeGone_FailedAndKept()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\d\a.txt", IoBytes(10, 1), UnTime);
            var spy = new SpyLocation(m);
            Job job = JobRunToEnd(JobDelete(spy, false, @"X:\d\a.txt"));
            spy.BeforeRestore = () =>
            {
                m.SetOffline(@"X:\", true);   // desligada depois da conferência
                throw new FileNotFoundException("O sistema não pode encontrar o caminho especificado.");
            };
            var s = new UndoStack();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(0, r.SkippedChanged.Count, "não é alteração do dono");
            T.Eq(@"X:\d\a.txt", string.Join("|", r.Failed), "falhou");
            T.Eq(1, s.Count, "fica na pilha");
            spy.BeforeRestore = null;
            m.SetOffline(@"X:\", false);
            r = UnUndo(s, new CopyQueue(), false);
            T.True(UnExists(m, @"X:\d\a.txt"), "voltou na segunda vez");
            T.Eq(0, s.Count, "a pilha ficou vazia");
        }

        // ---- revisão, rodada 3 ----
        // O que o trabalho de volta deixou entra na pilha marcado como resto de um desfazer: se a nova tentativa falha
        // igual, ele desiste na mesma vez que o caminho direto, e não volta para a pilha.
        public static void Undo_FollowUp_LeftJournal_SameFailureAgain_GivesUp()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt"));
            var s = new UndoStack();
            UndoResult done = null;
            s.Settled += res => { done = res; };
            var q = new CopyQueue();
            s.Push(job.Journal);
            m.FailRead(@"Y:\dst\a.txt");
            UnUndo(s, q, false);
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado");
            T.True(done.Message.EndsWith(". Ctrl+Z de novo tenta esse item."), "primeira vez: " + done.Message);
            T.Eq(1, s.Count, "o que falta entrou na pilha");
            T.True(s.Peek().LeftByUndo != null && s.Peek().LeftByUndo.Count == 1, "marcado como resto de um desfazer");

            done = null;
            UndoResult r = UnUndo(s, q, false);
            T.True(r.FollowUp != null, "na segunda vez o trabalho começa");
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado de novo");
            T.True(done.Message.StartsWith("Não foi possível desfazer 1 item de novo; ele fica como está (")
                && done.Message.EndsWith(")."), "desistiu: " + done.Message);
            T.Eq(@"Y:\dst\a.txt", string.Join("|", done.Failed), "o que falhou");
            T.Eq(0, s.Count, "não voltou para a pilha");
            T.True(UnExists(m, @"Y:\dst\a.txt"), "o arquivo ficou onde estava");
        }

        // Chegou outra operação enquanto o trabalho de volta rodava: o que falta entra abaixo dela, e a mensagem não
        // promete que o próximo Ctrl+Z tenta esse item.
        public static void Undo_FollowUp_LeftJournal_BelowNewer_SaysWhere()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddFile(@"X:\outro.txt", IoBytes(5, 2), UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt"));
            var s = new UndoStack();
            UndoResult done = null;
            s.Settled += res => { done = res; };
            var q = new CopyQueue();
            s.Push(job.Journal);
            m.FailRead(@"Y:\dst\a.txt");
            var newer = new Journal("copiar 1 item", m);
            newer.Add(new JournalEntry { Kind = JournalKind.Created, Path = @"X:\outro.txt", Size = 5, ModifiedUtc = UnTime });
            s.UndoLast(delegate(JobSpec spec)
            {
                s.Push(newer);   // depois que o desfazer começou
                return q.Enqueue(spec);
            }, false);
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado");
            T.Eq(2, s.Count, "o que falta e a operação nova");
            T.True(ReferenceEquals(newer, s.Peek()), "a nova continua em cima");
            T.True(done.Message.StartsWith("Desfeito em parte: 1 item não pôde ser desfeito (")
                && done.Message.EndsWith(". Ctrl+Z tenta esse item de novo depois de desfazer o que foi feito depois."), "mensagem: " + done.Message);
        }

        // Um par não voltou porque o lugar estava ocupado (fica como está) e outro falhou por E/S (fica para tentar): a
        // promessa do Ctrl+Z conta só o que ficou.
        public static void Undo_FollowUp_LeftJournal_CountsOnlyKept()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), UnTime);
            m.AddFile(@"X:\src\b.txt", IoBytes(100, 2), UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt", @"X:\src\b.txt"));
            var s = new UndoStack();
            UndoResult done = null;
            s.Settled += res => { done = res; };
            var q = new CopyQueue();
            s.Push(job.Journal);
            m.FailRead(@"Y:\dst\a.txt");
            s.UndoLast(delegate(JobSpec spec)
            {
                m.AddFile(@"X:\src\b.txt", IoBytes(9, 9), UnTime);   // ocupado depois da conferência
                return q.Enqueue(spec);
            }, false);
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado");
            T.Eq(@"Y:\dst\b.txt", string.Join("|", done.SkippedChanged), "o ocupado fica como está");
            T.Eq(@"Y:\dst\a.txt", string.Join("|", done.Failed), "o que falhou por E/S");
            T.True(done.Message.EndsWith(". Ctrl+Z de novo tenta esse item."), "só o que ficou: " + done.Message);
            T.Eq(1, s.Count, "o que falta entrou na pilha");
        }

        // A conferência viu a pasta nova vazia; na hora de remover ela tem conteúdo e não há Lixeira: sem a remoção
        // definitiva permitida, ela fica e é listada.
        public static void Undo_NewFolder_FilledAfterPlan_NoBin_Kept()
        {
            var m = new MemLocation();
            m.RecycleSupported = false;
            m.AddDir(@"X:\d");
            var p = new JobProbe(m);
            int lists = 0;
            p.BeforeList = dir => { if (++lists == 2) m.AddFile(@"X:\d\Nova pasta\nota.txt", IoBytes(10, 1), UnTime); };
            var s = new UndoStack();
            s.Push(InstantOps.NewFolder(p, @"X:\d", "Nova pasta"));
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.True(!r.NeedsPermanentConfirm, "a conferência viu a pasta vazia");
            T.Eq(2, lists, "listada na conferência e na hora de remover");
            T.True(UnExists(m, @"X:\d\Nova pasta\nota.txt"), "a pasta e o conteúdo ficaram");
            T.Eq(@"X:\d\Nova pasta", string.Join("|", r.SkippedChanged), "listada");
            T.Eq(0, r.Undone, "nada desfeito");
        }

        // O lugar de origem é ocupado depois da conferência, antes de o trabalho de volta rodar: Settled conta.
        public static void Undo_MoveCrossVolume_FromTakenLater_SettledReports()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2), outro = IoBytes(30, 3);
            m.AddFile(@"X:\src\a.txt", a, UnTime);
            m.AddFile(@"X:\src\b.txt", b, UnTime);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\a.txt", @"X:\src\b.txt"));

            var s = new UndoStack();
            var settled = new List<UndoResult>();
            s.Settled += res => { lock (settled) settled.Add(res); };
            s.Settled += res => { throw new InvalidOperationException("quem escuta falhou"); };
            var gate = new ManualResetEventSlim(false);
            m.DeviceKeyGate = gate;   // o trabalho de volta espera a classificação
            var q = new CopyQueue();
            try
            {
                s.Push(job.Journal);
                UndoResult r = UnUndo(s, q, false);
                T.True(r.FollowUp != null, "trabalho de volta");
                m.AddFile(@"X:\src\a.txt", outro, UnTime.AddDays(1));   // o dono criou outro no lugar
            }
            finally { gate.Set(); }
            UnIdle(q);
            T.True(TrWaitUntil(() => { lock (settled) return settled.Count > 0; }, 15000), "Settled avisado");
            Thread.Sleep(50);
            lock (settled)
            {
                T.Eq(1, settled.Count, "uma vez só");
                UndoResult done = settled[0];
                T.Eq(1, done.Undone, "um voltou");
                T.Eq(@"Y:\dst\a.txt", string.Join("|", done.SkippedChanged), "o que não voltou, onde ele está");
                T.Eq("Desfeito em parte: 1 item não pôde ser desfeito.", done.Message, "mensagem");
            }
            T.True(IoSame(outro, m.Read(@"X:\src\a.txt")), "o novo da origem não foi tocado");
            T.True(IoSame(a, m.Read(@"Y:\dst\a.txt")), "o movido ficou no destino");
            T.True(IoSame(b, m.Read(@"X:\src\b.txt")), "o outro voltou");
        }

        // As pastas acima de From que faltam, em qualquer profundidade, são criadas pelo trabalho de volta.
        public static void Undo_MoveCrossVolume_CreatesMissingParents()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\outro.txt", IoBytes(5, 2), UnTime);
            m.AddFile(@"Y:\f.txt", a, UnTime);
            var j = new Journal("mover 1 item", m);
            j.Add(new JournalEntry { Kind = JournalKind.Moved, From = @"X:\a\b\c\f.txt", Path = @"Y:\f.txt", Size = a.Length, ModifiedUtc = UnTime });
            var s = new UndoStack();
            UndoResult done = null;
            s.Settled += res => { done = res; };
            var q = new CopyQueue();
            s.Push(j);
            UndoResult r = UnUndo(s, q, false);
            T.True(r.FollowUp != null, "trabalho de volta");
            UnIdle(q);
            T.True(TrWaitUntil(() => done != null, 15000), "Settled avisado");
            T.True(IoSame(a, m.Read(@"X:\a\b\c\f.txt")), "voltou, com as pastas criadas");
            T.True(!UnExists(m, @"Y:\f.txt"), "saiu do destino");
            T.Eq("Desfeito: mover 1 item", done.Message, "mensagem");
            T.Eq(0, done.SkippedChanged.Count, "nada listado");
        }

        // ---- revisão, rodada 2 ----
        // Três destinos por item: desfeito; alterado pelo dono (fica, nunca é tentado de novo); falhou por erro de E/S
        // (o motivo vai na mensagem). Com falha, o diário fica na pilha só com o que falta, e o segundo desfazer passa de
        // novo pela conferência e não reaplica o que já foi desfeito.
        public static void Undo_IoFailure_KeptForRetry_ChangedLeftAlone()
        {
            var m = new MemLocation();
            m.RecycleSupported = false;
            JobFlat(m, @"X:\src\lote", 3, 100);
            m.AddDir(@"Y:\dst");
            Job job = JobRunToEnd(JobCopy(m, m, @"Y:\dst", @"X:\src\lote"));
            JournalEntry first = job.Journal.Entries.First(e => e.Path.EndsWith("f000.bin"));
            byte[] editado = IoBytes(150, 9);
            m.AddFile(@"Y:\dst\lote\f001.bin", editado, UnTime.AddDays(3));   // o dono mudou depois
            m.FailDelete(@"Y:\dst\lote\f002.bin");                            // este dá erro de E/S

            var s = new UndoStack();
            var q = new CopyQueue();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, q, true);
            T.Eq(1, r.Undone, "um desfeito");
            T.Eq(@"Y:\dst\lote\f001.bin", string.Join("|", r.SkippedChanged), "o alterado, à parte");
            T.Eq(@"Y:\dst\lote\f002.bin", string.Join("|", r.Failed), "o que falhou, à parte");
            T.Eq("Desfeito em parte: 1 item foi alterado depois e ficou como está; 1 item não pôde ser desfeito "
                + @"(falha ao apagar: Y:\dst\lote\f002.bin). Ctrl+Z de novo tenta esse item.", r.Message, "mensagem");
            T.True(!UnExists(m, @"Y:\dst\lote\f000.bin"), "o desfeito saiu");
            T.True(UnExists(m, @"Y:\dst\lote\f002.bin"), "o que falhou ficou");
            T.Eq(1, s.Count, "o diário ficou na pilha");
            T.True(ReferenceEquals(job.Journal, s.Peek()), "o mesmo diário, em cima");
            T.Eq(@"CreatedDir Y:\dst\lote|Created Y:\dst\lote\f002.bin",
                string.Join("|", job.Journal.Entries.Select(e => e.Kind + " " + e.Path)), "só o que falta, na ordem do diário");

            // Depois do primeiro desfazer o dono pôs no lugar do desfeito um arquivo igual ao que a cópia deixou: o
            // segundo desfazer não o toca, porque a entrada dele já saiu do diário.
            m.AddFile(first.Path, new byte[first.Size], first.ModifiedUtc);
            m.ClearFailDelete(@"Y:\dst\lote\f002.bin");
            r = UnUndo(s, q, true);
            T.Eq(1, r.Undone, "só o que tinha falhado");
            T.Eq(0, r.SkippedChanged.Count + r.Failed.Count, "nada mais listado");
            T.Eq("Desfeito: o que faltou de copiar 1 item", r.Message, "mensagem");
            T.True(!UnExists(m, @"Y:\dst\lote\f002.bin"), "agora saiu");
            T.True(UnExists(m, first.Path), "o desfeito antes não foi aplicado de novo");
            T.True(IoSame(editado, m.Read(@"Y:\dst\lote\f001.bin")), "o alterado pelo dono continua intocado");
            T.Eq(0, s.Count, "a pilha ficou vazia");
        }

        // A conferência não consegue ler (volume fora do ar): é falha de E/S, não alteração do dono. O segundo desfazer
        // confere de novo e desfaz.
        public static void Undo_CheckFails_Offline_KeptThenRetried()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\d\a.txt", IoBytes(10, 1), UnTime);
            var s = new UndoStack();
            s.Push(InstantOps.Rename(m, @"X:\d\a.txt", "b.txt"));
            m.SetOffline(@"X:\", true);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(0, r.Undone, "nada desfeito");
            T.Eq(0, r.SkippedChanged.Count, "não é alteração do dono");
            T.Eq(@"X:\d\b.txt", string.Join("|", r.Failed), "falhou");
            T.Eq(@"Desfeito em parte: 1 item não pôde ser desfeito (volume fora do ar: X:\). Ctrl+Z de novo tenta esse item.",
                r.Message, "mensagem");
            T.Eq(1, s.Count, "fica na pilha");
            m.SetOffline(@"X:\", false);
            r = UnUndo(s, new CopyQueue(), false);
            T.Eq("Desfeito: o que faltou de renomear b.txt", r.Message, "na segunda vez");
            T.True(UnExists(m, @"X:\d\a.txt") && !UnExists(m, @"X:\d\b.txt"), "o nome antigo voltou");
            T.Eq(0, s.Count, "a pilha ficou vazia");
        }

        // ---- disco de verdade ----
        // Copiar com substituir e desfazer: o novo vai para a Lixeira de verdade e o antigo volta dela. A Lixeira fica como
        // estava: o que o teste mandou para lá sai no fim.
        public static void Undo_RealDisk_Replace_RestoresOld()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "src"), dst = Path.Combine(d, "dst");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            File.WriteAllText(Path.Combine(src, "a.txt"), "novo, maior");
            File.WriteAllText(Path.Combine(src, "b.txt"), "só no novo");
            File.WriteAllText(Path.Combine(dst, "a.txt"), "antigo");
            FsLocation fs = FsLocation.Instance;
            try
            {
                if (!fs.CanRecycle(dst))
                {
                    Console.WriteLine("SKIP Undo_RealDisk_Replace_RestoresOld: a pasta de testes nao tem Lixeira");
                    return;
                }
                JobSpec spec = JobCopy(fs, fs, dst, Path.Combine(src, "a.txt"), Path.Combine(src, "b.txt"));
                spec.Policy = ConflictPolicy.Replace;
                Job job = JobRunToEnd(spec);
                T.Eq("novo, maior", File.ReadAllText(Path.Combine(dst, "a.txt")), "substituído");
                var s = new UndoStack();
                s.Push(job.Journal);
                UndoResult r = UnUndo(s, new CopyQueue(), false);
                T.Eq(0, r.SkippedChanged.Count, "nada pulado");
                T.Eq("antigo", File.ReadAllText(Path.Combine(dst, "a.txt")), "o antigo voltou da Lixeira");
                T.True(!File.Exists(Path.Combine(dst, "b.txt")), "o criado saiu");
                T.Eq(1, Directory.GetFileSystemEntries(dst).Length, "nada mais no destino");
            }
            finally { RecycleCleanup(d); }
        }
    }
}
