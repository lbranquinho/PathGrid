using PathGrid.Core;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime IoModified = new DateTime(2021, 5, 6, 7, 8, 10, DateTimeKind.Utc);
        static readonly DateTime IoCreated = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        static Item IoSource(ItemFlags flags)
        {
            return new Item { ModifiedUtc = IoModified, CreatedUtc = IoCreated, Flags = flags };
        }

        static byte[] IoBytes(int n, int seed)
        {
            var data = new byte[n];
            new Random(seed).NextBytes(data);
            return data;
        }

        static bool IoSame(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // Grava data em pedaços de até "piece" bytes (um Write por pedaço).
        static void IoPut(IWriter w, byte[] data, int piece)
        {
            Block b = BlockPool.Rent();
            try
            {
                for (int off = 0; off < data.Length; off += piece)
                {
                    int n = Math.Min(piece, data.Length - off);
                    Marshal.Copy(data, off, b.Ptr, n);
                    b.Count = n;
                    w.Write(b);
                }
            }
            finally { BlockPool.Return(b); }
        }

        static void IoPut(IWriter w, byte[] data) { IoPut(w, data, Tuning.Block); }

        // Lê até o fim pelo leitor do FsLocation, conferindo o contrato de Read: bloco cheio, exceto o último.
        static byte[] IoReadAll(string path, long sizeHint, bool noCache)
        {
            return IoReadAll(path, sizeHint, noCache, false, Tuning.Block);
        }

        // capacity: tamanho do bloco que o leitor recebe (até Tuning.Block).
        static byte[] IoReadAll(string path, long sizeHint, bool noCache, bool readAhead, int capacity)
        {
            var all = new MemoryStream();
            Block real = BlockPool.Rent();
            Block b = capacity == real.Capacity ? real : new Block { Ptr = real.Ptr, Capacity = capacity };
            try
            {
                using (IReader r = FsLocation.Instance.OpenRead(path, sizeHint, noCache, readAhead))
                {
                    var chunk = new byte[b.Capacity];
                    bool sawShort = false;
                    int n;
                    while ((n = r.Read(b)) > 0)
                    {
                        T.True(!sawShort, "só o último bloco vem incompleto");
                        T.Eq(n, b.Count, "Read devolve b.Count");
                        if (n < b.Capacity) sawShort = true;
                        Marshal.Copy(b.Ptr, chunk, 0, n);
                        all.Write(chunk, 0, n);
                    }
                    T.Eq(0, b.Count, "Count zerado no fim");
                    T.Eq(0, r.Read(b), "depois do fim continua devolvendo 0");
                }
            }
            finally { BlockPool.Return(real); }
            return all.ToArray();
        }

        static void IoWriteFile(string final, byte[] data, long sizeHint, Item source, bool replaceExisting)
        {
            using (IWriter w = FsLocation.Instance.OpenWrite(final, sizeHint))
            {
                IoPut(w, data);
                w.Commit(source, replaceExisting);
            }
        }

        // Link simbólico de arquivo; false quando o Windows recusa (sem privilégio nem Modo de Desenvolvedor).
        static bool IoTryFileSymlink(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink \"" + link + "\" \"" + target + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode == 0;
            }
        }

        // ---- xxHash64 ----
        public static void XxHash_KnownVectors()
        {
            T.Eq(0xEF46DB3751D8E999UL, XxHash64.Of(new byte[0]), "vazio");
            T.Eq(0x44BC2CF5AD770999UL, XxHash64.Of(Encoding.ASCII.GetBytes("abc")), "abc");
            T.Eq(0xFBCEA83C8A378BF1UL, XxHash64.Of(Encoding.ASCII.GetBytes("Nobody inspects the spammish repetition")), "39 bytes");

            // Vetores do teste de sanidade do xxhsum: cobrem a cauda de 8, de 4 e de 1 byte e o laço de 32 bytes.
            var sanity = new byte[101];
            uint gen = 2654435761;
            for (int i = 0; i < sanity.Length; i++)
            {
                sanity[i] = (byte)(gen >> 24);
                gen = unchecked(gen * gen);
            }
            var one = new byte[1]; Array.Copy(sanity, one, 1);
            var fourteen = new byte[14]; Array.Copy(sanity, fourteen, 14);
            T.Eq(0x4FCE394CC88952D8UL, XxHash64.Of(one), "sanidade, 1 byte");
            T.Eq(0xCFFA8DB881BC3A3DUL, XxHash64.Of(fourteen), "sanidade, 14 bytes");
            T.Eq(0x0EAB543384F878ADUL, XxHash64.Of(sanity), "sanidade, 101 bytes");
        }

        public static void XxHash_ChunkedEqualsWhole()
        {
            byte[] data = IoBytes(3 * 1024 * 1024, 20261209);
            ulong whole = XxHash64.Of(data);
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                IntPtr start = pin.AddrOfPinnedObject();
                foreach (int piece in new int[] { 1024 * 1024, 7, 65521 })
                {
                    var h = new XxHash64();
                    for (int off = 0; off < data.Length; off += piece)
                        h.Append(start + off, Math.Min(piece, data.Length - off));
                    T.Eq(whole, h.Digest(), "pedaços de " + piece);
                    T.Eq(whole, h.Digest(), "Digest não altera o estado (" + piece + ")");
                }
            }
            finally { pin.Free(); }

            // um byte trocado em qualquer ponto muda o resumo (é isso que a conferência da cópia detecta)
            foreach (int at in new int[] { 0, data.Length / 2, data.Length - 1 })
            {
                data[at] ^= 0x01;
                T.True(XxHash64.Of(data) != whole, "byte trocado na posição " + at);
                data[at] ^= 0x01;
            }
        }

        // ---- gravar e ler ----
        public static void Io_RoundTrip_AllSizes()
        {
            string d = T.TempDir();
            int[] sizes = { 0, 1, 4095, 4096, 4097, Tuning.Block, Tuning.LargeFile + 1 };
            foreach (int size in sizes)
            {
                byte[] data = IoBytes(size, size + 1);
                // sizeHint só escolhe o modo de abertura: a dica certa e a dica do modo oposto têm de dar o mesmo arquivo
                long opposite = size >= Tuning.LargeFile ? 0 : Tuning.LargeFile;
                foreach (long hint in new long[] { size, opposite })
                {
                    string tag = size + " bytes, dica " + hint;
                    string f = Path.Combine(d, "f" + size + "_" + hint + ".bin");
                    IoWriteFile(f, data, hint, IoSource(ItemFlags.None), false);
                    T.Eq((long)size, FsLocation.Instance.Stat(f).Size, "Stat().Size, " + tag);
                    T.True(IoSame(data, File.ReadAllBytes(f)), "bytes no disco, " + tag);
                    T.True(IoSame(data, IoReadAll(f, hint, false)), "lido de volta, " + tag);
                    T.True(IoSame(data, IoReadAll(f, hint, true)), "lido de volta sem cache, " + tag);
                }
            }
        }

        public static void Io_TempInvisibleUntilCommit()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.bin");
            using (IWriter w = FsLocation.Instance.OpenWrite(f, 5))
            {
                T.True(PathUtil.IsTempName(PathUtil.Name(w.TempPath)), "nome temporário exclusivo reconhecido");
                T.Eq(d, PathUtil.Parent(w.TempPath), "temporário na mesma pasta");
                IoPut(w, new byte[] { 1, 2, 3, 4, 5 });
                w.Close(false);
                T.True(FsLocation.Instance.Stat(f) == null, "final ainda não existe");
                T.True(FsLocation.Instance.Stat(w.TempPath) != null, "temporário existe");
                w.Commit(IoSource(ItemFlags.None), false);
                T.True(FsLocation.Instance.Stat(f) != null, "final existe");
                T.True(FsLocation.Instance.Stat(w.TempPath) == null, "temporário sumiu");
                T.Eq(1, FsListAll(d).Count, "só o arquivo final na pasta");
            }
        }

        // O motor relê o temporário para conferir: depois de Close ele tem de abrir por OpenRead, já no tamanho exato.
        public static void Io_AfterClose_TempReadable()
        {
            string d = T.TempDir();
            byte[] data = IoBytes(4097, 7);
            foreach (long hint in new long[] { 4097, Tuning.LargeFile })
            {
                foreach (bool flush in new bool[] { false, true })
                {
                    string tag = "dica " + hint + ", flush " + flush;
                    string f = Path.Combine(d, "v" + hint + "_" + flush + ".bin");
                    using (IWriter w = FsLocation.Instance.OpenWrite(f, hint))
                    {
                        IoPut(w, data);
                        w.Close(flush);
                        T.True(IoSame(data, IoReadAll(w.TempPath, hint, true)), "temporário relido sem cache, " + tag);
                        T.True(IoSame(data, IoReadAll(w.TempPath, hint, false)), "temporário relido, " + tag);
                        w.Close(true);   // fechar de novo não é erro
                        w.Commit(IoSource(ItemFlags.None), false);
                    }
                    T.True(IoSame(data, File.ReadAllBytes(f)), "final, " + tag);
                }
            }
        }

        public static void Io_Abort_RemovesTemp()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.bin");
            byte[] data = IoBytes(5000, 3);

            foreach (long hint in new long[] { 5000, Tuning.LargeFile })
            {
                IWriter w = FsLocation.Instance.OpenWrite(f, hint);
                IoPut(w, data);
                T.True(FsLocation.Instance.Stat(w.TempPath) != null, "temporário existe durante a gravação");
                w.Abort();
                T.True(FsLocation.Instance.Stat(w.TempPath) == null, "Abort apaga, dica " + hint);
                T.True(FsLocation.Instance.Stat(f) == null, "final não aparece");
                w.Abort();   // de novo: nada acontece
                w.Dispose();

                w = FsLocation.Instance.OpenWrite(f, hint);
                IoPut(w, data);
                w.Close(true);
                w.Abort();
                T.True(FsLocation.Instance.Stat(w.TempPath) == null, "Abort depois de Close, dica " + hint);
                w.Dispose();
            }

            // Dispose sem Commit nem Abort só fecha; Abort depois ainda apaga
            IWriter x = FsLocation.Instance.OpenWrite(f, 5000);
            IoPut(x, data);
            x.Dispose();
            T.True(FsLocation.Instance.Stat(x.TempPath) != null, "Dispose só fecha");
            x.Abort();
            T.True(FsLocation.Instance.Stat(x.TempPath) == null, "Abort depois de Dispose");

            // temporário que já sumiu: sem erro
            x = FsLocation.Instance.OpenWrite(f, 5000);
            x.Dispose();
            File.Delete(x.TempPath);
            x.Abort();

            // Abort depois de Commit não toca no arquivo final nem no temporário de um gravador seguinte do mesmo destino
            x = FsLocation.Instance.OpenWrite(f, 5000);
            IoPut(x, data);
            x.Commit(IoSource(ItemFlags.None), false);
            byte[] newer = IoBytes(300, 4);
            using (IWriter next = FsLocation.Instance.OpenWrite(f, 300))
            {
                IoPut(next, newer);
                x.Abort();
                T.True(IoSame(data, File.ReadAllBytes(f)), "final intacto depois de Abort tardio");
                T.True(FsLocation.Instance.Stat(next.TempPath) != null, "temporário do gravador seguinte intacto");
                next.Commit(IoSource(ItemFlags.None), true);
            }
            x.Dispose();
            T.True(IoSame(newer, File.ReadAllBytes(f)), "o gravador seguinte substituiu");
            T.Eq(1, FsListAll(d).Count, "nenhum temporário na pasta");
        }

        public static void Io_Commit_AppliesTimesAndAttributes()
        {
            string d = T.TempDir();
            try
            {
                byte[] data = IoBytes(70000, 11);
                string f = Path.Combine(d, "com-atributos.bin");
                IoWriteFile(f, data, data.Length, IoSource(ItemFlags.ReadOnly | ItemFlags.Hidden), false);
                Item it = FsLocation.Instance.Stat(f);
                T.Eq(IoModified, it.ModifiedUtc, "modificação");
                T.Eq(IoCreated, it.CreatedUtc, "criação");
                T.Eq(ItemFlags.ReadOnly | ItemFlags.Hidden, it.Flags, "somente leitura e oculto");
                T.True(IoSame(data, File.ReadAllBytes(f)), "conteúdo");
                // a listagem (que o painel e a regra de "igual" usam) mostra os mesmos dados
                Item listed = FsFind(FsListAll(d), "com-atributos.bin");
                T.Eq(IoModified, listed.ModifiedUtc, "modificação na listagem");
                T.Eq((long)data.Length, listed.Size, "tamanho na listagem");

                // só somente leitura e oculto vêm da origem
                string g = Path.Combine(d, "so-leitura.bin");
                IoWriteFile(g, data, Tuning.LargeFile, IoSource(ItemFlags.ReadOnly | ItemFlags.System | ItemFlags.Directory), false);
                it = FsLocation.Instance.Stat(g);
                T.Eq(ItemFlags.ReadOnly, it.Flags, "System e Directory não são copiados");
                T.Eq(IoModified, it.ModifiedUtc, "modificação, sem cache");
                T.Eq(IoCreated, it.CreatedUtc, "criação, sem cache");

                // origem sem datas válidas (Item vazio) e sem origem: grava do mesmo jeito, com as datas de agora
                string h = Path.Combine(d, "sem-datas.bin");
                IoWriteFile(h, data, data.Length, new Item(), false);
                it = FsLocation.Instance.Stat(h);
                T.Eq(ItemFlags.None, it.Flags, "sem marcas");
                T.True(it.ModifiedUtc > DateTime.UtcNow.AddMinutes(-5), "data de agora");
                IoWriteFile(Path.Combine(d, "sem-origem.bin"), data, data.Length, null, false);
                T.Eq((long)data.Length, FsLocation.Instance.Stat(Path.Combine(d, "sem-origem.bin")).Size, "sem origem");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        // O NTFS dá a um nome recém-criado a data de criação do arquivo de mesmo nome que saiu da pasta instantes antes.
        // A data de criação do arquivo gravado tem de ser a da origem mesmo assim.
        public static void Io_Commit_NameJustVacated_KeepsSourceCreationDate()
        {
            string d = T.TempDir();
            try
            {
                DateTime oldCreated = new DateTime(2010, 10, 10, 0, 0, 0, DateTimeKind.Utc);
                byte[] data = IoBytes(5000, 31);

                // o antigo é apagado logo antes do Commit
                string f = Path.Combine(d, "apagado.bin");
                File.WriteAllText(f, "antigo");
                File.SetCreationTimeUtc(f, oldCreated);
                using (IWriter w = FsLocation.Instance.OpenWrite(f, data.Length))
                {
                    IoPut(w, data);
                    File.Delete(f);
                    w.Commit(IoSource(ItemFlags.None), false);
                }
                Item it = FsLocation.Instance.Stat(f);
                T.Eq(IoCreated, it.CreatedUtc, "criação da origem, com o antigo apagado");
                T.Eq(IoModified, it.ModifiedUtc, "modificação da origem, com o antigo apagado");
                T.True(IoSame(data, File.ReadAllBytes(f)), "conteúdo");

                // o antigo é renomeado para outro lugar (é o que mandar para a Lixeira faz); origem somente leitura e oculta
                string g = Path.Combine(d, "renomeado.bin"), away = Path.Combine(d, "saiu.bin");
                File.WriteAllText(g, "antigo");
                File.SetCreationTimeUtc(g, oldCreated);
                using (IWriter w = FsLocation.Instance.OpenWrite(g, data.Length))
                {
                    IoPut(w, data);
                    File.Move(g, away);
                    w.Commit(IoSource(ItemFlags.ReadOnly | ItemFlags.Hidden), false);
                }
                it = FsLocation.Instance.Stat(g);
                T.Eq(IoCreated, it.CreatedUtc, "criação da origem, com o antigo renomeado");
                T.Eq(IoModified, it.ModifiedUtc, "modificação da origem, com o antigo renomeado");
                T.Eq(ItemFlags.ReadOnly | ItemFlags.Hidden, it.Flags, "atributos da origem continuam");
                T.Eq(oldCreated, FsLocation.Instance.Stat(away).CreatedUtc, "o antigo continua com a data dele");
                T.Eq(3, FsListAll(d).Count, "sem temporário");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        public static void Io_Commit_ExistingWithoutReplace_Throws()
        {
            string d = T.TempDir();
            try
            {
                string f = Path.Combine(d, "a.txt");
                File.WriteAllText(f, "velho");
                File.SetAttributes(f, FileAttributes.ReadOnly);
                IWriter w = FsLocation.Instance.OpenWrite(f, 4);
                IoPut(w, Encoding.ASCII.GetBytes("novo"));
                w.Close(false);
                // origem somente leitura e oculta: o temporário já recebeu os atributos quando a troca de nome falha
                T.Throws<IOException>(() => w.Commit(IoSource(ItemFlags.ReadOnly | ItemFlags.Hidden), false), "destino existe");
                T.Eq("velho", File.ReadAllText(f), "existente intacto");
                T.Eq(FileAttributes.ReadOnly, File.GetAttributes(f) & (FileAttributes.ReadOnly | FileAttributes.Hidden), "atributos do existente intactos");
                T.True(FsLocation.Instance.Stat(w.TempPath) != null, "temporário continua lá");
                w.Abort();
                T.True(FsLocation.Instance.Stat(w.TempPath) == null, "Abort apaga o temporário");
                T.Eq("velho", File.ReadAllText(f), "existente intacto depois do Abort");
                w.Dispose();
                T.Eq(1, FsListAll(d).Count, "só o existente na pasta");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        public static void Io_Commit_ReplacesReadOnlyExisting()
        {
            string d = T.TempDir();
            try
            {
                string f = Path.Combine(d, "a.txt");
                File.WriteAllText(f, "velho, bem mais comprido que o novo");
                IoWriteFile(f, Encoding.ASCII.GetBytes("novo"), 4, IoSource(ItemFlags.None), true);
                T.Eq("novo", File.ReadAllText(f), "substitui um arquivo comum");

                File.WriteAllText(f, "velho de novo");
                File.SetAttributes(f, FileAttributes.ReadOnly | FileAttributes.Hidden);
                IoWriteFile(f, Encoding.ASCII.GetBytes("novissimo"), 9, IoSource(ItemFlags.None), true);
                T.Eq("novissimo", File.ReadAllText(f), "substitui um somente leitura");
                Item it = FsLocation.Instance.Stat(f);
                T.Eq(ItemFlags.None, it.Flags, "atributos vêm da origem, não do antigo");
                T.Eq(IoModified, it.ModifiedUtc, "data da origem");
                T.Eq(1, FsListAll(d).Count, "sem temporário");

                // destino inexistente com replaceExisting: grava normalmente
                string g = Path.Combine(d, "b.txt");
                IoWriteFile(g, Encoding.ASCII.GetBytes("x"), 1, IoSource(ItemFlags.None), true);
                T.Eq("x", File.ReadAllText(g), "sem existente");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        // A substituição falha (o existente está aberto em outro programa): ele continua inteiro e somente leitura, e o temporário fica para o Abort.
        public static void Io_Commit_ReplaceFails_ExistingIntact()
        {
            string d = T.TempDir();
            try
            {
                string f = Path.Combine(d, "a.txt");
                File.WriteAllText(f, "velho");
                File.SetAttributes(f, FileAttributes.ReadOnly);
                IWriter w = FsLocation.Instance.OpenWrite(f, 4);
                IoPut(w, Encoding.ASCII.GetBytes("novo"));
                using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    T.Throws<Exception>(() => w.Commit(IoSource(ItemFlags.None), true), "existente em uso");
                }
                T.Eq("velho", File.ReadAllText(f), "existente intacto");
                T.True((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0, "existente continua somente leitura");
                T.True(FsLocation.Instance.Stat(w.TempPath) != null, "temporário continua lá");

                // com o existente solto, o mesmo gravador confirma
                w.Commit(IoSource(ItemFlags.None), true);
                w.Dispose();
                T.Eq("novo", File.ReadAllText(f), "substituído na segunda tentativa");
                T.Eq(1, FsListAll(d).Count, "sem temporário");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        public static void Io_Commit_NeverReplacesFolder()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "nome");
            Directory.CreateDirectory(f);
            File.WriteAllText(Path.Combine(f, "dentro.txt"), "x");
            foreach (bool replace in new bool[] { true, false })
            {
                IWriter w = FsLocation.Instance.OpenWrite(f, 1);
                IoPut(w, new byte[] { 1 });
                T.Throws<IOException>(() => w.Commit(IoSource(ItemFlags.None), replace), "pasta com o nome, replace " + replace);
                T.True(FsLocation.Instance.Stat(f).IsDir, "continua pasta");
                T.Eq("x", File.ReadAllText(Path.Combine(f, "dentro.txt")), "conteúdo da pasta intacto");
                w.Abort();
                w.Dispose();
            }
            T.Eq(1, FsListAll(d).Count, "sem temporário");
        }

        public static void Io_ZeroByteFile_Created()
        {
            string d = T.TempDir();
            string a = Path.Combine(d, "vazio.txt"), b = Path.Combine(d, "vazio-sem-cache.txt"), c = Path.Combine(d, "vazio-com-close.txt");
            IoWriteFile(a, new byte[0], 0, IoSource(ItemFlags.None), false);
            IoWriteFile(b, new byte[0], Tuning.LargeFile, IoSource(ItemFlags.None), false);
            using (IWriter w = FsLocation.Instance.OpenWrite(c, 0))
            {
                w.Close(true);
                w.Commit(IoSource(ItemFlags.None), false);
            }
            foreach (string f in new string[] { a, b, c })
            {
                Item it = FsLocation.Instance.Stat(f);
                T.True(it != null, "criado: " + f);
                T.Eq(0L, it.Size, "zero bytes: " + f);
                T.Eq(IoModified, it.ModifiedUtc, "data da origem: " + f);
                T.Eq(0, IoReadAll(f, 0, false).Length, "lê vazio: " + f);
            }
        }

        public static void Io_LongFinalName_UsesShortTemp()
        {
            string d = T.TempDir();
            try
            {
                byte[] data = IoBytes(3000, 5);
                // Nome final longo: o temporário aleatório usa a forma curta na mesma pasta.
                string f = Path.Combine(d, new string('n', 246) + ".bin");
                using (IWriter w = FsLocation.Instance.OpenWrite(f, data.Length))
                {
                    string temp = PathUtil.Name(w.TempPath);
                    T.Eq(d, PathUtil.Parent(w.TempPath), "mesma pasta");
                    T.Eq(40, temp.Length, "~pg- + GUID + .tmp");
                    T.True(PathUtil.IsTempName(temp), "formato aleatório do nome curto: " + temp);
                    IoPut(w, data);
                    w.Close(false);
                    T.True(FsLocation.Instance.Stat(w.TempPath) != null, "temporário curto existe");
                    w.Commit(IoSource(ItemFlags.None), false);
                    T.True(FsLocation.Instance.Stat(w.TempPath) == null, "temporário curto sumiu");
                }
                T.True(IoSame(data, IoReadAll(f, data.Length, false)), "conteúdo no nome de 250 caracteres");

                // cada gravação recebe um nome exclusivo, sem colisão com sobra anterior
                string t1, t2;
                using (IWriter w = FsLocation.Instance.OpenWrite(f, 1)) { t1 = w.TempPath; w.Abort(); }
                using (IWriter w = FsLocation.Instance.OpenWrite(Path.Combine(d, new string('N', 246) + ".BIN"), 1)) { t2 = w.TempPath; w.Abort(); }
                T.True(!string.Equals(t1, t2, StringComparison.OrdinalIgnoreCase), "temporários aleatórios distintos");

                // Os dois formatos de temporário respeitam o limite de 255 caracteres por nome.
                string ok = Path.Combine(d, new string('k', 243) + ".bin");
                using (IWriter w = FsLocation.Instance.OpenWrite(ok, data.Length))
                {
                    T.True(PathUtil.Name(w.TempPath).Length <= 255, "temporário dentro do limite do Windows");
                    IoPut(w, data);
                    w.Commit(IoSource(ItemFlags.None), false);
                }
                T.Eq((long)data.Length, FsLocation.Instance.Stat(ok).Size, "gravou com temporário de 255 caracteres");
                string over = Path.Combine(d, new string('o', 244) + ".bin");
                using (IWriter w = FsLocation.Instance.OpenWrite(over, data.Length))
                {
                    T.Eq(40, PathUtil.Name(w.TempPath).Length, "nome curto com GUID");
                    IoPut(w, data);
                    w.Commit(IoSource(ItemFlags.None), false);
                }
                T.Eq((long)data.Length, FsLocation.Instance.Stat(over).Size, "gravou com nome de 248 caracteres");
                T.Eq(3, FsListAll(d).Count, "sem temporário");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        public static void Io_UnicodeAndTrailingDotName_RoundTrip()
        {
            string d = T.TempDir();
            try
            {
                byte[] data = IoBytes(1234, 9);
                foreach (string name in new string[] { "relatório 日本語.txt", "termina com ponto.", "termina com espaço " })
                {
                    string f = d + "\\" + name;
                    IoWriteFile(f, data, data.Length, IoSource(ItemFlags.None), false);
                    T.True(FsFind(FsListAll(d), name) != null, "nome exato na pasta: [" + name + "]");
                    T.True(IoSame(data, IoReadAll(f, data.Length, false)), "conteúdo: [" + name + "]");
                }
                T.Eq(3, FsListAll(d).Count, "sem temporário");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        public static void Io_OpenWrite_SecondWriterSameTarget_Throws()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.bin");
            IWriter a = FsLocation.Instance.OpenWrite(f, 1);
            IoPut(a, new byte[] { 1 });
            T.Throws<IOException>(() => FsLocation.Instance.OpenWrite(f, 1), "segundo gravador durante a gravação");
            // enquanto o gravador existe, ninguém de fora grava no temporário nem o apaga
            T.Throws<IOException>(() => new FileStream(a.TempPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete).Dispose(), "gravar no temporário por fora");
            T.Throws<IOException>(() => File.Delete(a.TempPath), "apagar o temporário por fora");
            a.Close(false);
            T.Throws<IOException>(() => FsLocation.Instance.OpenWrite(f, 1), "segundo gravador antes do Commit");
            a.Commit(IoSource(ItemFlags.None), false);
            a.Dispose();
            IWriter b = FsLocation.Instance.OpenWrite(f, 1);   // o primeiro terminou: agora abre
            b.Abort();
            b.Dispose();
            T.Eq((byte)1, File.ReadAllBytes(f)[0], "conteúdo do primeiro");
        }

        public static void Io_OpenWrite_MissingFolder_Throws()
        {
            string d = T.TempDir();
            T.Throws<DirectoryNotFoundException>(() => FsLocation.Instance.OpenWrite(Path.Combine(d, @"nao\existe.bin"), 1), "pasta inexistente");
        }

        // Sobra com o nome antigo: a cópia usa um nome exclusivo sem alterar o conteúdo já existente.
        public static void Io_StaleTemp_Preserved()
        {
            string d = T.TempDir();
            try
            {
                string f = Path.Combine(d, "a.bin");
                string stale = f + Tuning.TempSuffix;
                File.WriteAllBytes(stale, IoBytes(9000, 1));
                byte[] data = IoBytes(100, 2);
                IoWriteFile(f, data, data.Length, IoSource(ItemFlags.None), false);
                T.True(IoSame(data, File.ReadAllBytes(f)), "sem restos do temporário velho");
                T.True(IoSame(IoBytes(9000, 1), File.ReadAllBytes(stale)), "o temporário preexistente não é truncado");

                string g = Path.Combine(d, "b.bin");
                stale = g + Tuning.TempSuffix;
                File.WriteAllBytes(stale, IoBytes(9000, 1));
                File.SetAttributes(stale, FileAttributes.ReadOnly | FileAttributes.Hidden);
                IoWriteFile(g, data, data.Length, IoSource(ItemFlags.None), false);
                T.True(IoSame(data, File.ReadAllBytes(g)), "temporário velho oculto e somente leitura");
                T.True(IoSame(IoBytes(9000, 1), File.ReadAllBytes(stale)), "o temporário oculto preexistente é preservado");
                T.True((File.GetAttributes(stale) & (FileAttributes.ReadOnly | FileAttributes.Hidden)) == (FileAttributes.ReadOnly | FileAttributes.Hidden), "atributos do temporário velho são preservados");
                T.Eq(ItemFlags.None, FsLocation.Instance.Stat(g).Flags, "atributos do velho não passam para o novo");
                T.Eq(4, FsListAll(d).Count, "temporários antigos permanecem junto dos arquivos novos");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        // Bloco incompleto no meio: com E/S comum é aceito; sem cache só pode ser o último, e o gravador recusa o seguinte.
        public static void Io_Write_UnalignedBlocks()
        {
            string d = T.TempDir();
            byte[] data = IoBytes(50000, 13);
            string f = Path.Combine(d, "comum.bin");
            using (IWriter w = FsLocation.Instance.OpenWrite(f, data.Length))
            {
                IoPut(w, data, 4097);
                w.Commit(IoSource(ItemFlags.None), false);
            }
            T.True(IoSame(data, File.ReadAllBytes(f)), "E/S comum com blocos de 4.097 bytes");

            string g = Path.Combine(d, "sem-cache.bin");
            using (IWriter w = FsLocation.Instance.OpenWrite(g, Tuning.LargeFile))
            {
                IoPut(w, data, 8192);   // 6 blocos alinhados e um último de 848 bytes
                w.Commit(IoSource(ItemFlags.None), false);
            }
            T.True(IoSame(data, File.ReadAllBytes(g)), "sem cache com blocos de 8.192 bytes");

            // logo abaixo do limite ainda é E/S comum: dois blocos incompletos seguidos passam
            string k = Path.Combine(d, "abaixo-do-limite.bin");
            using (IWriter w = FsLocation.Instance.OpenWrite(k, Tuning.LargeFile - 1))
            {
                IoPut(w, data, 100);
                w.Commit(IoSource(ItemFlags.None), false);
            }
            T.True(IoSame(data, File.ReadAllBytes(k)), "E/S comum logo abaixo do limite");

            string h = Path.Combine(d, "recusado.bin");
            IWriter x = FsLocation.Instance.OpenWrite(h, Tuning.LargeFile);
            Block b = BlockPool.Rent();
            try
            {
                b.Count = 100;
                x.Write(b);
                T.Throws<IOException>(() => x.Write(b), "bloco depois de um bloco não alinhado, sem cache");
                T.Throws<IOException>(() => x.Commit(IoSource(ItemFlags.None), false), "gravador que falhou não confirma");
                T.True(FsLocation.Instance.Stat(h) == null, "nome final não aparece");
                x.Abort();
                T.True(FsLocation.Instance.Stat(x.TempPath) == null, "temporário apagado");
            }
            finally { BlockPool.Return(b); x.Dispose(); }
        }

        public static void Io_Write_AfterClose_Throws()
        {
            string d = T.TempDir();
            IWriter w = FsLocation.Instance.OpenWrite(Path.Combine(d, "a.bin"), 1);
            Block b = BlockPool.Rent();
            try
            {
                b.Count = 1;
                w.Write(b);
                w.Close(false);
                T.Throws<ObjectDisposedException>(() => w.Write(b), "Write depois de Close");
                w.Commit(IoSource(ItemFlags.None), false);
                T.Throws<ObjectDisposedException>(() => w.Commit(IoSource(ItemFlags.None), true), "Commit duas vezes");
                T.Eq(1L, FsLocation.Instance.Stat(Path.Combine(d, "a.bin")).Size, "arquivo gravado uma vez");
            }
            finally { BlockPool.Return(b); w.Dispose(); }
        }

        // O motor reconhece disco cheio pelo HResult da IOException.
        public static void Io_DiskFull_MapsToHResult()
        {
            var full = Native.Error(112, "x") as IOException;
            T.True(full != null, "ERROR_DISK_FULL é IOException");
            T.Eq(unchecked((int)0x80070070), full.HResult, "ERROR_DISK_FULL");
            var handleFull = Native.Error(39, "x") as IOException;
            T.True(handleFull != null, "ERROR_HANDLE_DISK_FULL é IOException");
            T.Eq(unchecked((int)0x80070027), handleFull.HResult, "ERROR_HANDLE_DISK_FULL");
        }

        // ---- leitor ----
        public static void Io_OpenRead_LockedFile_Throws()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "preso.bin");
            File.WriteAllBytes(f, new byte[] { 1, 2, 3 });
            using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                T.Throws<IOException>(() => FsLocation.Instance.OpenRead(f, 3, false), "arquivo preso");
                T.Throws<IOException>(() => FsLocation.Instance.OpenRead(f, 3, true), "arquivo preso, sem cache");
            }
            T.Eq(3, IoReadAll(f, 3, false).Length, "solto, abre");
        }

        // Aberto por outro programa para gravar, mas deixando ler (um log, por exemplo): copia mesmo assim, como o CopyFile.
        public static void Io_OpenRead_FileBeingWritten_StillReads()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "log.txt");
            using (var other = new FileStream(f, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
            {
                other.Write(new byte[] { 10, 20, 30 }, 0, 3);
                other.Flush();
                byte[] got = IoReadAll(f, 3, false);
                T.True(IoSame(new byte[] { 10, 20, 30 }, got), "lê o arquivo aberto para gravação");
            }
        }

        public static void Io_OpenRead_MissingFile_Throws()
        {
            string d = T.TempDir();
            T.Throws<FileNotFoundException>(() => FsLocation.Instance.OpenRead(Path.Combine(d, "nada.bin"), 0, false), "arquivo inexistente");
            T.Throws<UnauthorizedAccessException>(() => FsLocation.Instance.OpenRead(d, 0, false), "pasta não é arquivo");
        }

        public static void Io_OpenRead_NoCache_SmallUnaligned()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "p.bin");
            byte[] data = IoBytes(4097, 17);
            File.WriteAllBytes(f, data);
            T.True(IoSame(data, IoReadAll(f, 4097, true)), "4.097 bytes sem cache");
            T.True(IoSame(data, IoReadAll(f, 0, true)), "4.097 bytes sem cache, dica 0");
        }

        // Sem cache o Windows só aceita leituras em múltiplos do setor: um bloco de 100 bytes mostra em que modo o arquivo foi aberto.
        static bool IoReadsOddBlock(string path, long sizeHint, bool noCache)
        {
            Block real = BlockPool.Rent();
            try
            {
                var odd = new Block { Ptr = real.Ptr, Capacity = 100 };
                using (IReader r = FsLocation.Instance.OpenRead(path, sizeHint, noCache))
                {
                    try { return r.Read(odd) == 100; }
                    catch (IOException) { return false; }
                }
            }
            finally { BlockPool.Return(real); }
        }

        public static void Io_OpenRead_NoCacheModeFollowsHintAndFlag()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "m.bin");
            File.WriteAllBytes(f, IoBytes(8192, 23));
            T.True(IoReadsOddBlock(f, 0, false), "arquivo pequeno: E/S comum");
            T.True(IoReadsOddBlock(f, Tuning.LargeFile - 1, false), "abaixo do limite: E/S comum");
            T.True(!IoReadsOddBlock(f, Tuning.LargeFile, false), "a partir do limite: sem cache");
            T.True(!IoReadsOddBlock(f, 0, true), "noCache: sem cache mesmo em arquivo pequeno");
        }

        // ---- leitura à frente (arquivo grande vindo de SSD) ----
        static bool IoReadsAhead(string path, long sizeHint, bool noCache, bool readAhead)
        {
            using (var r = (FsReader)FsLocation.Instance.OpenRead(path, sizeHint, noCache, readAhead)) return r.ReadsAhead;
        }

        public static void Io_ReadAhead_OnlyForLargeCopyReadsWhenAsked()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "m.bin");
            File.WriteAllBytes(f, IoBytes(8192, 24));
            T.True(IoReadsAhead(f, Tuning.LargeFile, false, true), "arquivo grande, pedido: lê à frente");
            T.True(!IoReadsAhead(f, Tuning.LargeFile - 1, false, true), "abaixo do limite: não");
            T.True(!IoReadsAhead(f, Tuning.LargeFile, true, true), "conferência (noCache): não");
            T.True(!IoReadsAhead(f, Tuning.LargeFile, false, false), "sem pedido (origem que não é SSD): não");
        }

        // Os mesmos bytes, com o mesmo contrato de Read, em tamanhos nas bordas do bloco, do setor e da janela à frente,
        // com o bloco do pool e com um bloco pequeno que pega um pedaço de cada leitura.
        public static void Io_ReadAhead_SameBytes_AnySize()
        {
            string d = T.TempDir();
            int b = Tuning.Block, k = Tuning.ReadAheadRequests;
            int[] sizes = { 0, 1, 4096, 4097, b - 4096, b, b + 1, k * b, (k + 3) * b + 777 };
            for (int i = 0; i < sizes.Length; i++)
            {
                string f = Path.Combine(d, "a" + i + ".bin");
                byte[] data = IoBytes(sizes[i], 40 + i);
                File.WriteAllBytes(f, data);
                T.True(IoSame(data, IoReadAll(f, Tuning.LargeFile, false, true, Tuning.Block)), sizes[i] + " bytes, bloco do pool");
                T.True(IoSame(data, IoReadAll(f, Tuning.LargeFile, false, true, 100 * 1024 + 4)), sizes[i] + " bytes, bloco de 100 KB + 4");
            }
        }

        // Uma leitura presa no dispositivo (aqui um pipe sem dados, que segura o ReadFile como um pen drive ou uma rede que
        // parou de responder) é solta pelo Cancel de outra thread, nos dois modos: a síncrona e a dos pedidos à frente.
        // A leitura termina em OperationCanceledException, a seguinte também, e o Dispose solta os buffers.
        public static void Io_Reader_Cancel_ReleasesReadStuckInDevice()
        {
            IoStuckReadCancels(false);
            IoStuckReadCancels(true);
        }

        static void IoStuckReadCancels(bool ahead)
        {
            string mode = ahead ? "à frente" : "síncrona";
            string name = "pg-teste-" + Guid.NewGuid().ToString("N");
            int live = FsReader.AheadBuffersLive;
            using (var server = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte))
            {
                FsReader r = FsReader.Open(@"\\?\pipe\" + name, ahead, ahead);
                T.Eq(ahead, r.ReadsAhead, mode + ": modo");
                Block b = BlockPool.Rent();
                try
                {
                    Exception seen = null;
                    var done = new ManualResetEventSlim(false);
                    var t = new Thread(delegate()
                    {
                        try { r.Read(b); }
                        catch (Exception ex) { seen = ex; }
                        done.Set();
                    });
                    t.IsBackground = true;
                    t.Start();
                    T.True(!done.Wait(300), mode + ": sem dados, a leitura fica presa");
                    r.Cancel();
                    T.True(done.Wait(3000), mode + ": Cancel solta a leitura presa");
                    T.True(seen is OperationCanceledException, mode + ": cancelada, obtido " + (seen == null ? "nada" : seen.GetType().Name + ": " + seen.Message));
                    T.True(IoReadFails(r, b) is OperationCanceledException, mode + ": a leitura seguinte também");
                    r.Dispose();
                    r.Cancel();   // depois do Dispose não faz nada
                }
                finally { BlockPool.Return(b); }
            }
            T.Eq(live, FsReader.AheadBuffersLive, mode + ": buffers soltos");
        }

        // No máximo ReadAheadRequests pedidos de Tuning.Block à frente; parar no meio solta os buffers e o arquivo.
        public static void Io_ReadAhead_StopMidFile_ReleasesBuffersAndFile()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "g.bin");
            File.WriteAllBytes(f, IoBytes(2 * Tuning.ReadAheadRequests * Tuning.Block + 5, 25));
            int live = FsReader.AheadBuffersLive;
            Block b = BlockPool.Rent();
            try
            {
                using (IReader r = FsLocation.Instance.OpenRead(f, Tuning.LargeFile, false, true))
                {
                    T.Eq(Tuning.Block, r.Read(b), "primeiro bloco");
                    T.Eq(live + Tuning.ReadAheadRequests, FsReader.AheadBuffersLive, "buffers à frente durante a leitura");
                }
            }
            finally { BlockPool.Return(b); }
            T.Eq(live, FsReader.AheadBuffersLive, "buffers soltos no Dispose");
            File.Delete(f);
            T.True(!File.Exists(f), "o arquivo ficou livre");
        }

        static Exception IoReadFails(IReader r, Block b)
        {
            try { r.Read(b); }
            catch (Exception ex) { return ex; }
            return null;
        }

        // O arquivo cresce depois de os pedidos à frente terem encontrado o fim: é erro, nunca um arquivo cortado. E a
        // falha fica: a leitura seguinte não pode parecer fim de arquivo.
        public static void Io_ReadAhead_FileGrows_IsErrorAndStaysError()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "cresce.bin");
            int live = FsReader.AheadBuffersLive;
            Block b = BlockPool.Rent();
            try
            {
                using (var w = new FileStream(f, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
                {
                    byte[] first = IoBytes(3 * 1024 * 1024, 26);
                    w.Write(first, 0, first.Length);
                    w.Flush(true);
                    using (IReader r = FsLocation.Instance.OpenRead(f, Tuning.LargeFile, false, true))
                    {
                        T.True(((FsReader)r).ReadsAhead, "lê à frente");
                        byte[] more = IoBytes(10 * 1024 * 1024, 27);
                        w.Write(more, 0, more.Length);
                        w.Flush(true);
                        Exception ex = null;
                        for (int i = 0; i < 20 && ex == null; i++)
                        {
                            ex = IoReadFails(r, b);
                            T.True(ex != null || b.Count > 0, "nunca um fim de arquivo antes do erro");
                        }
                        T.True(ex is IOException, "arquivo que cresceu: IOException");
                        T.True(IoReadFails(r, b) is IOException, "a leitura seguinte falha de novo");
                    }
                }
            }
            finally { BlockPool.Return(b); }
            T.Eq(live, FsReader.AheadBuffersLive, "buffers soltos");
        }

        // Um pedido do meio falha (trecho trancado por outro handle) com os seguintes já em andamento: tudo o que vem antes
        // é entregue, o erro sobe, continua subindo, e buffers e arquivo ficam livres.
        public static void Io_ReadAhead_ErrorMidFile_DeliversBeforeThenFails()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "trancado.bin");
            byte[] data = IoBytes(10 * Tuning.Block, 28);
            File.WriteAllBytes(f, data);
            int live = FsReader.AheadBuffersLive;
            Block b = BlockPool.Rent();
            try
            {
                using (var holder = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    holder.Lock(2L * Tuning.Block, Tuning.Block);
                    var got = new MemoryStream();
                    using (IReader r = FsLocation.Instance.OpenRead(f, Tuning.LargeFile, false, true))
                    {
                        T.True(((FsReader)r).ReadsAhead, "lê à frente");
                        T.Eq(Tuning.Block, r.Read(b), "1º bloco");
                        got.Write(IoCopyOut(b), 0, b.Count);
                        T.Eq(Tuning.Block, r.Read(b), "2º bloco");
                        got.Write(IoCopyOut(b), 0, b.Count);
                        T.True(IoReadFails(r, b) is IOException, "o 3º bloco falha");
                        T.True(IoReadFails(r, b) is IOException, "e continua falhando");
                        T.Eq(Tuning.ReadAheadRequests + live, FsReader.AheadBuffersLive, "buffers ainda do leitor");
                    }
                    T.Eq(live, FsReader.AheadBuffersLive, "buffers soltos");
                    byte[] before = new byte[2 * Tuning.Block];
                    Array.Copy(data, before, before.Length);
                    T.True(IoSame(before, got.ToArray()), "o que veio antes do erro está certo");
                    holder.Unlock(2L * Tuning.Block, Tuning.Block);
                }
            }
            finally { BlockPool.Return(b); }
            File.Delete(f);
            T.True(!File.Exists(f), "o arquivo ficou livre");
        }

        static byte[] IoCopyOut(Block b)
        {
            var a = new byte[b.Count];
            Marshal.Copy(b.Ptr, a, 0, b.Count);
            return a;
        }

        // ---- pool de blocos ----
        public static void Block_Trim_ReleasesOnlyPooledBlocks()
        {
            Block held = BlockPool.Rent();
            BlockPool.Return(BlockPool.Rent());
            T.True(BlockPool.Pooled > 0, "há bloco guardado");
            int outstanding = BlockPool.Outstanding;
            BlockPool.Trim();
            T.Eq(0, BlockPool.Pooled, "nenhum bloco guardado depois de Trim");
            T.Eq(outstanding, BlockPool.Outstanding, "o alugado continua alugado");
            Marshal.WriteByte(held.Ptr, held.Capacity - 1, 7);
            T.Eq((byte)7, Marshal.ReadByte(held.Ptr, held.Capacity - 1), "o alugado continua utilizável");
            BlockPool.Return(held);
            T.Eq(1, BlockPool.Pooled, "devolvido, volta a ser guardado");
        }

        public static void Io_FileSymlink_ReadsTargetContent()
        {
            string d = T.TempDir();
            string target = Path.Combine(d, "alvo.bin"), link = Path.Combine(d, "link.bin");
            byte[] data = IoBytes(3 * 1024 * 1024, 19);
            File.WriteAllBytes(target, data);
            if (!IoTryFileSymlink(link, target))
            {
                Console.WriteLine("SKIP Io_FileSymlink_ReadsTargetContent: mklink recusado (sem privilegio para criar link simbolico)");
                return;
            }
            T.Eq(0L, FsLocation.Instance.Stat(link).Size, "o link em si tem tamanho 0");
            T.True(IoSame(data, IoReadAll(link, 0, false)), "lê os 3 MB do alvo com sizeHint 0");
        }
    }
}
