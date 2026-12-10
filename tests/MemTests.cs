using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static void MemPut(IWriter w, byte[] data)
        {
            Block b = BlockPool.Rent();
            try
            {
                Marshal.Copy(data, 0, b.Ptr, data.Length);
                b.Count = data.Length;
                w.Write(b);
            }
            finally { BlockPool.Return(b); }
        }

        public static void Mem_WriteCommit_RoundTrip_TempVisible()
        {
            var m = new MemLocation(); m.AddDir(@"X:\d");
            var data = new byte[] { 1, 2, 3, 4, 5 };
            var when = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            IWriter w = m.OpenWrite(@"X:\d\f.bin", 5);
            T.Eq(@"X:\d\f.bin" + Tuning.TempSuffix, w.TempPath, "TempPath");
            MemPut(w, data);
            w.Close(false);
            T.True(m.Stat(w.TempPath) != null, "temporário visível");
            T.True(m.Stat(@"X:\d\f.bin") == null, "final ainda não existe");
            w.Commit(new Item { ModifiedUtc = when, CreatedUtc = when, Flags = ItemFlags.ReadOnly | ItemFlags.Directory }, false);
            T.True(m.Stat(w.TempPath) == null, "temporário sumiu");
            Item it = m.Stat(@"X:\d\f.bin");
            T.Eq(5L, it.Size, "tamanho"); T.Eq(when, it.ModifiedUtc, "data");
            T.Eq(ItemFlags.ReadOnly, it.Flags, "só ReadOnly/Hidden vêm da origem");
            T.True(m.Read(@"X:\d\f.bin").Length == 5 && m.Read(@"X:\d\f.bin")[4] == 5, "conteúdo");
            T.Eq(1, m.WriteCount, "WriteCount");
            w.Dispose();
        }

        public static void Mem_Commit_ExistingWithoutReplace_KeepsTempUntilAbort()
        {
            var m = new MemLocation(); m.AddFile(@"X:\f", new byte[] { 9 }, DateTime.UtcNow);
            IWriter w = m.OpenWrite(@"X:\f", 1);
            MemPut(w, new byte[] { 1 }); w.Close(false);
            T.Throws<IOException>(() => w.Commit(new Item(), false), "destino existe");
            T.True(m.Stat(w.TempPath) != null, "temporário fica");
            w.Abort();
            T.True(m.Stat(w.TempPath) == null, "Abort apaga");
            T.Eq((byte)9, m.Read(@"X:\f")[0], "original intacto");
        }

        public static void Mem_Close_CountsFlushedCloses()
        {
            var m = new MemLocation(); m.AddDir(@"X:\d");
            IWriter a = m.OpenWrite(@"X:\d\a", 1);
            MemPut(a, new byte[] { 1 });
            a.Close(false);
            T.Eq(0, m.FlushedCloses, "fechar sem flush não conta");
            a.Close(true);
            T.Eq(0, m.FlushedCloses, "já estava fechado");
            a.Commit(new Item(), false);

            IWriter b = m.OpenWrite(@"X:\d\b", 1);
            MemPut(b, new byte[] { 2 });
            b.Close(true);
            T.Eq(1, m.FlushedCloses, "fechar com flush conta");
            b.Commit(new Item(), false);
            T.Eq(1, m.FlushedCloses, "Commit não conta de novo");

            IWriter c = m.OpenWrite(@"X:\d\c", 1);
            c.Commit(new Item(), false);   // sem Close antes: fecha sem flush
            IWriter e = m.OpenWrite(@"X:\d\e", 1);
            e.Abort();
            T.Eq(1, m.FlushedCloses, "Commit e Abort diretos fecham sem flush");
            T.Eq((byte)2, m.Read(@"X:\d\b")[0], "conteúdo");
        }

        public static void Mem_Capacity_Overflow_DiskFullHResult()
        {
            var m = new MemLocation(); m.AddDir(@"X:\"); m.SetCapacity(@"X:\", 10);
            IWriter w = m.OpenWrite(@"X:\f", 8);
            MemPut(w, new byte[8]);
            T.Eq(2L, m.FreeSpace(@"X:\"), "espaço livre");
            try { MemPut(w, new byte[8]); T.True(false, "devia lançar"); }
            catch (IOException ex) { T.Eq(unchecked((int)0x80070070), ex.HResult, "HResult disco cheio"); }
            m.FreeSpaceUnknown = true;
            T.Eq(-1L, m.FreeSpace(@"X:\"), "desconhecido");
            w.Abort();
        }

        public static void Mem_Offline_ThrowsOnEveryOperation()
        {
            var m = new MemLocation(); m.AddFile(@"X:\f", new byte[1], DateTime.UtcNow);
            m.SetOffline(@"X:\", true);
            T.True(!m.IsOnline(@"X:\f"), "IsOnline");
            T.Throws<IOException>(() => m.Stat(@"X:\f"), "Stat");
            T.Throws<IOException>(() => m.OpenRead(@"X:\f", 1, false), "OpenRead");
            T.Throws<IOException>(() => m.OpenWrite(@"X:\g", 1), "OpenWrite");
            T.Throws<IOException>(() => m.DeletePermanent(@"X:\f"), "Delete");
            m.SetOffline(@"X:\", false);
            T.True(m.Stat(@"X:\f") != null, "volta");
        }

        public static void Mem_RecycleRestore_RoundTrip()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\d\a.txt", new byte[] { 7 }, DateTime.UtcNow); m.AddFile(@"X:\b.txt", new byte[] { 8 }, DateTime.UtcNow);
            IList<string> tokens = m.Recycle(new List<string> { @"X:\d", @"X:\b.txt" });
            T.Eq(2, tokens.Count, "um token por item"); T.Eq(2, m.RecycledCount, "na área interna");
            T.True(m.Stat(@"X:\d\a.txt") == null && m.Stat(@"X:\d") == null, "saiu");
            m.AddFile(@"X:\b.txt", new byte[0], DateTime.UtcNow);
            T.Throws<IOException>(() => m.Restore(tokens[1], @"X:\b.txt"), "ocupado");
            m.Restore(tokens[0], @"X:\d");
            T.Eq((byte)7, m.Read(@"X:\d\a.txt")[0], "subárvore voltou");
            T.Eq(1, m.RecycledCount, "sobrou um");
        }

        public static void Mem_RenameFolder_MovesSubtreeAndRefusesExisting()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\a\b\f.txt", new byte[] { 1 }, DateTime.UtcNow); m.AddDir(@"X:\z");
            m.Rename(@"X:\a", @"X:\z\a2");
            T.True(m.Stat(@"X:\a") == null, "origem sumiu");
            T.Eq((byte)1, m.Read(@"X:\z\a2\b\f.txt")[0], "subárvore moveu");
            T.Throws<IOException>(() => m.Rename(@"X:\z\a2", @"X:\Z"), "destino existe");
        }

        public static void Mem_List_ChunksAndCancel()
        {
            var m = new MemLocation();
            for (int i = 0; i < Tuning.ListChunk * 2 + 5; i++) m.AddFile(@"X:\d\f" + i, new byte[0], DateTime.UtcNow);
            var sizes = new List<int>();
            m.List(@"X:\d", c => sizes.Add(c.Count), CancellationToken.None);
            T.Eq(3, sizes.Count, "três pedaços"); T.Eq(Tuning.ListChunk, sizes[0], "primeiro cheio"); T.Eq(5, sizes[2], "resto");
            var cts = new CancellationTokenSource();
            int n = 0;
            T.Throws<OperationCanceledException>(() => m.List(@"X:\d", c => { n++; cts.Cancel(); }, cts.Token), "cancela");
            T.Eq(1, n, "parou depois do pedaço");
        }

        static MemLocation MemWithLink()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\top\own.txt", new byte[] { 1 }, DateTime.UtcNow);
            m.AddDir(@"X:\top\link");
            m.AddFile(@"X:\top\link\target.txt", new byte[] { 2 }, DateTime.UtcNow);
            m.SetFlags(@"X:\top\link", ItemFlags.DirLink);
            return m;
        }

        public static void Mem_SetFlags_VisibleInStatAndList_ListWalksLink()
        {
            var m = MemWithLink();
            T.Eq(ItemFlags.Directory | ItemFlags.DirLink, m.Stat(@"X:\top\link").Flags, "Stat");
            ItemFlags seen = ItemFlags.None;
            m.List(@"X:\top", c => { foreach (Item i in c) if (i.Name == "link") seen = i.Flags; }, CancellationToken.None);
            T.Eq(ItemFlags.Directory | ItemFlags.DirLink, seen, "List");
            int n = 0;
            m.List(@"X:\top\link", c => n += c.Count, CancellationToken.None);
            T.Eq(1, n, "List atravessa o link");
        }

        public static void Mem_DirLink_IsLeafForDeleteRecycleRename()
        {
            var m = MemWithLink();
            m.DeletePermanent(@"X:\top");
            T.True(m.Stat(@"X:\top\own.txt") == null && m.Stat(@"X:\top\link") == null, "pasta e link saíram");
            T.Eq((byte)2, m.Read(@"X:\top\link\target.txt")[0], "alvo do link intacto (delete)");

            m = MemWithLink();
            IList<string> t = m.Recycle(new List<string> { @"X:\top" });
            T.Eq(1, m.RecycledCount, "reciclado");
            T.Eq((byte)2, m.Read(@"X:\top\link\target.txt")[0], "alvo do link intacto (recycle)");
            m.Restore(t[0], @"X:\top");
            T.True(m.Stat(@"X:\top\link") != null && m.Stat(@"X:\top\own.txt") != null, "restaurou");

            m = MemWithLink();
            m.Rename(@"X:\top", @"X:\moved");
            T.True(m.Stat(@"X:\moved\own.txt") != null && m.Stat(@"X:\moved\link") != null, "moveu pasta e link");
            T.Eq((byte)2, m.Read(@"X:\top\link\target.txt")[0], "alvo do link ficou (rename)");
        }

        public static void Mem_CloudReads_CountsOpenReadOfCloudOnly()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\c.bin", new byte[] { 1 }, DateTime.UtcNow); m.AddFile(@"X:\n.bin", new byte[] { 1 }, DateTime.UtcNow);
            m.SetFlags(@"X:\c.bin", ItemFlags.CloudOnly);
            m.OpenRead(@"X:\n.bin", 1, false).Dispose();
            T.Eq(0, m.CloudReads, "arquivo comum não conta");
            m.OpenRead(@"X:\c.bin", 1, false).Dispose();
            T.Eq(1, m.CloudReads, "CloudOnly conta");
        }

        public static void Mem_OpenWrite_SameFinalPathWhileOpen_ThrowsThenWorksAfterEnd()
        {
            var m = new MemLocation(); m.AddDir(@"X:\d");
            IWriter a = m.OpenWrite(@"X:\d\f", 1);
            T.Throws<IOException>(() => m.OpenWrite(@"X:\d\f", 1), "segundo gravador");
            a.Abort();
            IWriter b = m.OpenWrite(@"X:\d\f", 1);
            MemPut(b, new byte[] { 3 });
            b.Commit(new Item(), false);
            IWriter c = m.OpenWrite(@"X:\d\f", 1);   // temporário já foi para o nome final
            c.Abort();
            T.Eq((byte)3, m.Read(@"X:\d\f")[0], "conteúdo do segundo");
        }

        // Com o dispositivo fora do ar a identidade é desconhecida, como em FsLocation: null, sem exceção.
        public static void Mem_FileId_Offline_ReturnsNull()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\d\a.txt", new byte[] { 1 }, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            string id = m.FileId(@"X:\d\a.txt");
            T.True(id != null, "no ar: tem identidade");
            T.Eq(@"X:\d\a.txt", m.RealPath(@"X:\d\a.txt"), "no ar: tem caminho de verdade");
            m.SetOffline(@"X:\", true);
            T.True(m.FileId(@"X:\d\a.txt") == null, "fora do ar: null");
            T.True(m.FileId(@"X:\d") == null, "fora do ar, pasta: null");
            T.True(m.RealPath(@"X:\d\a.txt") == null, "fora do ar: caminho de verdade null");
            m.SetOffline(@"X:\", false);
            T.Eq(id, m.FileId(@"X:\d\a.txt"), "de volta: a mesma identidade");
            T.True(m.FileId(@"X:\d\nada.txt") == null && m.RealPath(@"X:\d\nada.txt") == null, "o que não existe: null");
        }
    }
}
