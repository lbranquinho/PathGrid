using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        const string DevRoot = @"aparelho:\Celular de Teste";
        const string DevStore = DevRoot + @"\Armazenamento interno";
        static readonly DateTime DevDate = new DateTime(2024, 3, 9, 14, 30, 20, DateTimeKind.Utc);

        // Um aparelho de mentira com um armazenamento; storage recebe o identificador dele.
        static DeviceLocation DevNew(out FakeDevice fake, out string storage)
        {
            fake = new FakeDevice();
            storage = fake.AddDir(null, "Armazenamento interno");
            return new DeviceLocation(fake);
        }

        static List<Item> DevList(ILocation loc, string dir)
        {
            var all = new List<Item>();
            loc.List(dir, chunk => all.AddRange(chunk), CancellationToken.None);
            return all;
        }

        static string DevNames(ILocation loc, string dir)
        {
            var names = new List<string>();
            foreach (Item it in DevList(loc, dir)) names.Add(it.Name + (it.IsDir ? "\\" : ""));
            names.Sort(StringComparer.Ordinal);
            return string.Join("|", names);
        }

        static byte[] DevRead(ILocation loc, string path)
        {
            var all = new MemoryStream();
            Block b = BlockPool.Rent();
            try
            {
                using (IReader r = loc.OpenRead(path, 0, false))
                    for (;;)
                    {
                        int n = r.Read(b);
                        if (n == 0) break;
                        var part = new byte[n];
                        Marshal.Copy(b.Ptr, part, 0, n);
                        all.Write(part, 0, n);
                    }
            }
            finally { BlockPool.Return(b); }
            return all.ToArray();
        }

        static Job DevCopy(ILocation source, ILocation dest, string destDir, ConflictPolicy policy, params string[] paths)
        {
            return JobRunToEnd(new JobSpec
            {
                Kind = JobKind.Copy, Source = source, Dest = dest, SourcePaths = new List<string>(paths), DestDir = destDir, Policy = policy
            });
        }

        static string DevErrors(Job job)
        {
            var list = new List<string>();
            foreach (ItemError e in job.PendingErrors) list.Add(e.Message);
            return string.Join(" / ", list);
        }

        // ---- caminhos e regras ----

        public static void Device_Path_FitsThePathRules()
        {
            T.True(DevicePath.Is("aparelho:"), "raiz");
            T.True(DevicePath.Is(@"APARELHO:\x"), "sem diferença de caixa");
            T.True(!DevicePath.Is(@"aparelho:x") && !DevicePath.Is(@"C:\aparelho:") && !DevicePath.Is(null), "o que não é");
            T.True(DevicePath.IsRoot(@"aparelho:\") && !DevicePath.IsRoot(DevRoot), "IsRoot");
            T.Eq(3, DevicePath.Parts(DevStore + @"\DCIM\").Length, "trechos");
            T.Eq(0, DevicePath.Parts("aparelho:").Length, "raiz sem trechos");
            T.Eq(DevStore, DevicePath.Clean(@"APARELHO:\Celular de Teste\Armazenamento interno\"), "Clean");
            // PathUtil serve como está
            T.Eq(DevRoot, PathUtil.Parent(DevStore), "pai do armazenamento");
            T.Eq("aparelho:", PathUtil.Parent(DevRoot), "pai do aparelho");
            T.Eq("", PathUtil.Parent("aparelho:"), "acima da lista de aparelhos fica Este Computador");
            T.Eq("Armazenamento interno", PathUtil.Name(DevStore), "nome");
            T.Eq(DevStore + @"\a.jpg", PathUtil.Combine(DevStore, "a.jpg"), "Combine");
            T.True(!PathUtil.IsDriveLetterPath(DevStore), "não é letra de unidade");
            T.Eq("", CommandRules.PathRoot(DevStore), "sem raiz de unidade: arrastar para lá copia");
        }

        public static void Device_SafeName_WindowsForbidden()
        {
            T.Eq("foto_1_.jpg", DevicePath.SafeName("foto:1?.jpg"), "dois-pontos e interrogação");
            T.Eq("a_b_c", DevicePath.SafeName("a/b\\c"), "barras");
            T.Eq("x_y_z_w_", DevicePath.SafeName("x*y\"z<w>").Replace("__", "_"), "asterisco, aspas e sinais");
            T.Eq("tab_.txt", DevicePath.SafeName("tab\t.txt"), "caractere de controle");
            T.Eq("fim", DevicePath.SafeName("fim. ."), "ponto e espaço no fim");
            T.Eq("_", DevicePath.SafeName(""), "vazio");
            T.Eq("_", DevicePath.SafeName("..."), "só pontos");
            T.Eq("_CON", DevicePath.SafeName("CON"), "nome de dispositivo");
            T.Eq("_nul.txt", DevicePath.SafeName("nul.txt"), "nome de dispositivo com extensão");
            string longo = DevicePath.SafeName(new string('a', 400) + ".jpeg");
            T.True(longo.Length <= 240 && longo.EndsWith(".jpeg"), "nome longo cortado com a extensão: " + longo.Length);
            T.Eq("IMG_0001.JPG", DevicePath.SafeName("IMG_0001.JPG"), "nome comum não muda");
            // o corte cairia no meio de um par substituto (um emoji): o par sai inteiro
            string par = DevicePath.SafeName(new string('a', 235) + "\uD83D\uDE00" + new string('b', 100) + ".jpg");
            T.Eq(new string('a', 235) + ".jpg", par, "não sobra meio caractere");
            string inteiro = DevicePath.SafeName(new string('a', 234) + "\uD83D\uDE00" + new string('b', 100) + ".jpg");
            T.Eq(new string('a', 234) + "\uD83D\uDE00.jpg", inteiro, "o par que cabe fica");
        }

        public static void Device_Path_RejectsDotAndEmptySegments()
        {
            foreach (string bad in new[] { DevStore + @"\..\x", DevStore + @"\.", DevRoot + @"\\DCIM", @"aparelho:\..", @"aparelho:\\x", DevStore + @"\a\..\..\b" })
            {
                string[] parts;
                T.True(!DevicePath.TryParts(bad, out parts) && parts.Length == 0, "recusado: " + bad);
                string path = bad;
                T.Throws<IOException>(() => DevicePath.Parts(path), "Parts lança: " + bad);
            }
            string[] ok;
            T.True(DevicePath.TryParts(DevStore + @"\.oculto\a..b\...x\", out ok) && ok.Length == 5, "ponto dentro do nome pode");
            T.True(DevicePath.TryParts(@"C:\a\..\b", out ok) && ok.Length == 0, "o que não é de aparelho não é assunto daqui");

            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            string dcim = fake.AddDir(storage, "DCIM");
            fake.AddFile(dcim, "a.jpg", IoBytes(10, 1), DevDate);
            int before = fake.Enumerations;
            T.Eq(null, loc.Stat(DevStore + @"\DCIM\..\DCIM\a.jpg"), "Stat: não existe");
            T.Throws<IOException>(() => DevList(loc, DevStore + @"\DCIM\.."), "listar");
            T.Throws<IOException>(() => loc.OpenRead(DevStore + @"\DCIM\.\a.jpg", 0, false), "ler");
            T.Throws<IOException>(() => loc.OpenWrite(DevStore + @"\DCIM\..\b.jpg", 1), "gravar");
            T.Throws<IOException>(() => loc.CreateDir(DevStore + @"\DCIM\..\nova"), "criar pasta");
            T.Eq(before, fake.Enumerations, "sem falar com o aparelho");
            T.Eq(1, fake.CountIn(storage), "nada criado");
            T.Eq(DeviceRules.TextBadPath, DeviceRules.CheckTransfer(false, @"C:\a.jpg", DevStore + @"\..\x"), "copiar para um caminho assim");
            T.Eq(DeviceRules.TextBadPath, DeviceRules.CheckNewFolder(DevStore + @"\.\x"), "pasta nova num caminho assim");
            T.Eq(null, loc.VolumeOf(DevStore + @"\.."), "sem volume");
        }

        public static void Device_Rules_WhatIsOffAndWhy()
        {
            T.Eq(null, DeviceRules.CheckTransfer(false, DevStore + @"\DCIM", @"C:\fotos"), "copiar do aparelho");
            T.Eq(null, DeviceRules.CheckTransfer(false, @"C:\fotos\a.jpg", DevStore + @"\DCIM"), "copiar para o aparelho");
            T.Eq(null, DeviceRules.CheckTransfer(true, @"C:\a", @"D:\b"), "mover entre discos não é assunto daqui");
            T.Eq(DeviceRules.TextNoMove, DeviceRules.CheckTransfer(true, DevStore + @"\a.jpg", @"C:\fotos"), "mover do aparelho");
            T.Eq(DeviceRules.TextNoMove, DeviceRules.CheckTransfer(true, @"C:\a.jpg", DevStore), "mover para o aparelho");
            T.Eq(DeviceRules.TextNotHere, DeviceRules.CheckTransfer(false, @"C:\a.jpg", DevRoot), "copiar para o aparelho sem armazenamento");
            T.Eq(DeviceRules.TextPickDevice, DeviceRules.CheckTransfer(false, @"C:\a.jpg", "aparelho:"), "copiar para a lista de aparelhos");
            T.Eq(DeviceRules.TextNoDelete, DeviceRules.CheckDelete(DevStore), "excluir");
            T.Eq(null, DeviceRules.CheckDelete(@"C:\x"), "excluir no disco");
            T.Eq(DeviceRules.TextNoOpen, DeviceRules.CheckOpenFile(DevStore + @"\a.jpg"), "abrir");
            T.Eq(DeviceRules.TextNoClipboard, DeviceRules.CheckClipboard(DevStore), "área de transferência");
            T.Eq(DeviceRules.TextNoProperties, DeviceRules.CheckProperties(DevStore + @"\a.jpg"), "propriedades");
            T.Eq(DeviceRules.TextNoFolderHere, DeviceRules.CheckNewFolder(DevRoot), "nova pasta fora de um armazenamento");
            T.Eq(null, DeviceRules.CheckNewFolder(DevStore), "nova pasta no armazenamento");
            T.True(!DeviceRules.CanVerify(DevStore) && DeviceRules.CanVerify(@"C:\x"), "conferência só no disco");
            T.True(ReferenceEquals(FsLocation.Instance, DeviceRules.LocationOf(@"C:\x")), "o disco responde pelo disco");
            T.True(DeviceRules.LocationOf(DevStore) is DeviceLocation, "o aparelho responde pelo aparelho");
        }

        // Disco USB (MSC) que o Windows anuncia como aparelho WPD fica fora da lista; celular e câmera ficam. Os
        // identificadores têm o formato dos de verdade, com números inventados.
        public static void Device_Rules_DiskVolumeIsNotADevice()
        {
            const string wpd = "#{6ac27878-a6fa-4155-ba85-f98f491d4f33}";
            T.True(DeviceRules.IsDiskVolume(@"\\?\swd#wpdbusenum#{11111111-2222-3333-4444-555555555555}#0000000000100000" + wpd),
                "SSD USB: volume pelo WpdBusEnum");
            T.True(DeviceRules.IsDiskVolume(@"\\?\swd#wpdbusenum#_??_usbstor#disk&ven_marca&prod_modelo&rev_1.00#0123456789abcdef&0#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}" + wpd),
                "pendrive: USBSTOR pelo WpdBusEnum");
            T.True(DeviceRules.IsDiskVolume(@"\\?\wpdbusenumroot#umb#2&12345678&0&storage#volume#_??_usbstor#disk&ven_marca&prod_modelo&rev_1.00#0123456789abcdef&0#" + wpd),
                "o enumerador antigo (WpdBusEnumRoot)");
            T.True(DeviceRules.IsDiskVolume(@"\\?\SWD#WPDBUSENUM#{11111111-2222-3333-4444-555555555555}#0000000000100000" + wpd), "sem depender de maiúsculas");
            T.True(DeviceRules.IsDiskVolume(@"swd#wpdbusenum#{11111111-2222-3333-4444-555555555555}#0000000000100000" + wpd), "sem o prefixo");

            T.True(!DeviceRules.IsDiskVolume(@"\\?\usb#vid_04e8&pid_6860&mi_00#7&1a2b3c4d&0&0000" + wpd), "celular Android (MTP)");
            T.True(!DeviceRules.IsDiskVolume(@"\\?\usb#vid_05ac&pid_12a8&mi_00#6&1a2b3c4d&1&0000" + wpd), "iPhone (PTP)");
            T.True(!DeviceRules.IsDiskVolume(@"\\?\usb#vid_04a9&pid_32b4#0123456789ab" + wpd), "câmera (PTP)");
            T.True(!DeviceRules.IsDiskVolume(@"\\?\usb#vid_1234&pid_5678#wpdbusenum" + wpd), "o nome do enumerador no meio não conta");
            T.True(!DeviceRules.IsDiskVolume("aparelho-de-teste"), "o aparelho de mentira");
            T.True(!DeviceRules.IsDiskVolume(null) && !DeviceRules.IsDiskVolume(""), "vazio");
        }

        // ---- listar ----

        public static void Device_List_DeviceStorageAndFolder()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            string dcim = fake.AddDir(storage, "DCIM");
            fake.AddFile(dcim, "IMG_0001.JPG", IoBytes(1234, 1), DevDate);
            fake.AddDir(dcim, "100APPLE");

            T.Eq("Celular de Teste\\", DevNames(loc, "aparelho:"), "a lista de aparelhos");
            T.Eq("Armazenamento interno\\", DevNames(loc, DevRoot), "o aparelho mostra os armazenamentos");
            T.Eq("DCIM\\", DevNames(loc, DevStore), "o armazenamento");
            List<Item> items = DevList(loc, DevStore + @"\DCIM");
            T.Eq(2, items.Count, "a pasta");
            Item img = items.Find(i => i.Name == "IMG_0001.JPG");
            T.Eq(1234L, img.Size, "tamanho");
            T.Eq(DevDate, img.ModifiedUtc, "data");
            T.Eq(DevStore + @"\DCIM\IMG_0001.JPG", img.Path, "caminho pelo nome");
            T.True(items.Find(i => i.Name == "100APPLE").IsDir, "pasta");

            T.True(loc.Stat("aparelho:").IsDir, "Stat da lista de aparelhos");
            T.True(loc.Stat(DevRoot).IsDir && loc.Stat(DevStore).IsDir, "Stat do aparelho e do armazenamento");
            T.Eq(1234L, loc.Stat(DevStore + @"\DCIM\IMG_0001.JPG").Size, "Stat do arquivo");
            T.Eq(null, loc.Stat(DevStore + @"\DCIM\nada.jpg"), "Stat do que não existe");
            T.Eq(null, loc.Stat(@"aparelho:\Outro"), "aparelho que não está ligado");
            T.Throws<DeviceGoneException>(() => loc.Stat(@"aparelho:\Outro\x"), "dentro de um aparelho que não está ligado");
            T.Throws<DirectoryNotFoundException>(() => DevList(loc, DevStore + @"\Sumiu"), "listar pasta que não existe");
            T.Eq(123456789L, loc.FreeSpace(DevStore + @"\DCIM"), "espaço livre do armazenamento");
            T.Eq(-1L, loc.FreeSpace(DevRoot), "sem armazenamento, desconhecido");
            // o que a fila e o trabalho perguntam, sem falar com o aparelho
            int before = fake.Enumerations;
            T.Eq(DeviceKind.Exclusive, loc.KindOf(DevStore), "um trabalho por vez");
            T.Eq(DevRoot, loc.VolumeOf(DevStore + @"\DCIM"), "volume");
            T.True(loc.DeviceKey(DevStore) != null && loc.FileId(DevStore) == null && !loc.CanRecycle(DevStore), "chave, identidade, Lixeira");
            T.Eq(DevStore + @"\DCIM", loc.RealPath(DevStore + @"\DCIM\"), "o caminho de verdade é o próprio");
            T.True(!loc.SameVolume(DevStore, DevStore), "nunca vira renomear");
            T.Eq(before, fake.Enumerations, "nenhuma consulta ao aparelho");
        }

        // Dois objetos com o mesmo nome na mesma pasta: o segundo ganha "(2)", cada nome lê o seu conteúdo, e a
        // numeração não depende da ordem em que o aparelho entrega (vale a dos identificadores).
        public static void Device_List_DuplicateNames_NumberedAndStable()
        {
            byte[] one = IoBytes(5000, 11), two = IoBytes(7000, 12), three = IoBytes(300, 13);
            string first = null;
            foreach (bool reversed in new[] { false, true })
            {
                var fake = new FakeDevice();
                string storage = fake.AddDir(null, "Armazenamento interno");
                var adds = new List<Action>
                {
                    () => fake.AddFile("id-1", storage, "IMG.JPG", one, DevDate),
                    () => fake.AddFile("id-2", storage, "img.jpg", two, DevDate),
                    () => fake.AddFile("id-3", storage, "IMG (2).JPG", three, DevDate),
                };
                if (reversed) adds.Reverse();
                foreach (Action a in adds) a();
                var loc = new DeviceLocation(fake);
                string names = DevNames(loc, DevStore);
                if (first == null) first = names;
                T.Eq(first, names, "os mesmos nomes nas duas ordens");
                T.Eq("IMG (2) (2).JPG|IMG.JPG|img (2).jpg", names, "o repetido ganha (2); o que já se chamava assim cede a vez");
                T.True(IoSame(one, DevRead(loc, DevStore + @"\IMG.JPG")), "o primeiro");
                T.True(IoSame(two, DevRead(loc, DevStore + @"\img (2).jpg")), "o repetido lê o conteúdo dele");
                T.True(IoSame(three, DevRead(loc, DevStore + @"\IMG (2) (2).JPG")), "o que já se chamava assim");
            }
        }

        public static void Device_List_ForbiddenNames_BecomeSafeAndReadable()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2), c = IoBytes(300, 3);
            fake.AddFile("id-1", storage, "foto:1?.jpg", a, DevDate);
            fake.AddFile("id-2", storage, "foto*1<.jpg", b, DevDate);   // vira o mesmo nome seguro
            fake.AddFile("id-3", storage, "aux.txt", c, DevDate);
            fake.AddDir(storage, "pasta/com|barra");
            T.Eq("_aux.txt|foto_1_ (2).jpg|foto_1_.jpg|pasta_com_barra\\", DevNames(loc, DevStore), "nomes");
            T.True(IoSame(a, DevRead(loc, DevStore + @"\foto_1_.jpg")), "o primeiro");
            T.True(IoSame(b, DevRead(loc, DevStore + @"\foto_1_ (2).jpg")), "o que colidiu depois de trocar os caracteres");
            T.True(IoSame(c, DevRead(loc, DevStore + @"\_aux.txt")), "nome de dispositivo");
            T.True(loc.Stat(DevStore + @"\pasta_com_barra").IsDir, "pasta com barra no nome");
        }

        // ---- copiar do aparelho ----

        public static void Device_Copy_FolderToDisk()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            string dcim = fake.AddDir(storage, "DCIM");
            string sub = fake.AddDir(dcim, "100APPLE");
            byte[] small = IoBytes(4321, 1), mid = IoBytes(2 * Tuning.Block + 12345, 2), big = IoBytes(Tuning.LargeFile + 777, 3);
            fake.AddFile(dcim, "pequeno.jpg", small, DevDate);
            fake.AddFile(dcim, "vazio.txt", new byte[0], DevDate);
            fake.AddFile(sub, "medio.mov", mid, DevDate.AddDays(1));
            fake.AddFile(sub, "grande.mov", big, DevDate.AddDays(2));   // passa pela thread de leitura e pela gravação sem cache
            fake.AddFile("id-a", sub, "igual.jpg", small, DevDate);
            fake.AddFile("id-b", sub, "igual.jpg", mid, DevDate);
            fake.AddFile(sub, "hora 12:30?.jpg", small, DevDate);
            fake.ReadChunk = 100000;   // não divide o bloco: o leitor tem de encher cada bloco assim mesmo

            string dest = T.TempDir();
            Job job = DevCopy(loc, FsLocation.Instance, dest, ConflictPolicy.AskAtEnd, DevStore + @"\DCIM");
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "terminou");
            T.Eq("", DevErrors(job), "sem erros");
            T.Eq(0, p.Conflicts, "sem conflitos");
            T.Eq(7L, p.Copied, "arquivos copiados");
            string d = Path.Combine(dest, "DCIM"), s = Path.Combine(d, "100APPLE");
            T.True(IoSame(small, File.ReadAllBytes(Path.Combine(d, "pequeno.jpg"))), "pequeno");
            T.Eq(0L, new FileInfo(Path.Combine(d, "vazio.txt")).Length, "arquivo de 0 bytes");
            T.True(IoSame(mid, File.ReadAllBytes(Path.Combine(s, "medio.mov"))), "médio");
            T.True(IoSame(big, File.ReadAllBytes(Path.Combine(s, "grande.mov"))), "grande");
            T.True(IoSame(small, File.ReadAllBytes(Path.Combine(s, "igual.jpg"))), "nome repetido: o primeiro");
            T.True(IoSame(mid, File.ReadAllBytes(Path.Combine(s, "igual (2).jpg"))), "nome repetido: o segundo");
            T.True(IoSame(small, File.ReadAllBytes(Path.Combine(s, "hora 12_30_.jpg"))), "nome com caractere proibido");
            T.Eq(DevDate.AddDays(1), File.GetLastWriteTimeUtc(Path.Combine(s, "medio.mov")), "a data do aparelho vai para o arquivo");
            T.Eq(7, Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Length, "nada além dos arquivos (nenhum temporário)");
            T.Eq(0, fake.OpenStreams, "todos os fluxos do aparelho fechados");
            T.Eq(0, BlockPool.Outstanding, "nenhum bloco ficou para trás");
        }

        public static void Device_Copy_ZeroByteFile()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            fake.AddFile(storage, "vazio.dat", null, DevDate);
            string dest = T.TempDir();
            Job job = DevCopy(loc, FsLocation.Instance, dest, ConflictPolicy.AskAtEnd, DevStore + @"\vazio.dat");
            T.Eq("", DevErrors(job), "sem erros");
            T.True(File.Exists(Path.Combine(dest, "vazio.dat")), "chegou");
            T.Eq(0L, new FileInfo(Path.Combine(dest, "vazio.dat")).Length, "com 0 bytes");
            T.Eq(DevDate, File.GetLastWriteTimeUtc(Path.Combine(dest, "vazio.dat")), "com a data do aparelho");
        }

        // O cabo sai no meio do segundo arquivo: o trabalho termina (não fica esperando o aparelho), cada item que
        // faltava tem o erro que diz o que houve, o que já tinha chegado fica e nenhum temporário sobra.
        public static void Device_Copy_UnpluggedMidway_ClearErrorNoTemp()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            byte[] a = IoBytes(200000, 1), b = IoBytes(3 * Tuning.Block, 2), c = IoBytes(1000, 3);
            fake.AddFile("id-1", storage, "a.bin", a, DevDate);
            fake.AddFile("id-2", storage, "b.bin", b, DevDate);
            fake.AddFile("id-3", storage, "c.bin", c, DevDate);
            fake.PullAfterBytes = a.Length + Tuning.Block + 5000;   // dentro de b, depois de um bloco inteiro já gravado

            string dest = T.TempDir();
            Stopwatch sw = Stopwatch.StartNew();
            Job job = DevCopy(loc, FsLocation.Instance, dest, ConflictPolicy.AskAtEnd,
                DevStore + @"\a.bin", DevStore + @"\b.bin", DevStore + @"\c.bin");
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "terminou sem esperar o aparelho");
            T.True(sw.ElapsedMilliseconds < Tuning.DevicePollMs, "e logo: " + sw.ElapsedMilliseconds + " ms");
            T.Eq(2, p.Errors, "os dois que faltavam viraram erro: " + DevErrors(job));
            foreach (ItemError e in job.PendingErrors)
            {
                T.Eq(DeviceRules.TextGone, e.Message, "o erro diz o que houve (" + e.Source.Name + ")");
                T.True(!e.AccessDenied, "não é acesso negado: repetir como administrador não aparece");
            }
            T.Eq("a.bin", string.Join("|", new List<string>(Directory.GetFiles(dest)).ConvertAll(Path.GetFileName)),
                "só o que chegou inteiro; nenhum temporário");
            T.True(IoSame(a, File.ReadAllBytes(Path.Combine(dest, "a.bin"))), "o que chegou está inteiro");
            T.Eq(0, p.TempsLeft.Count, "nenhum temporário registrado como sobra");
            T.Eq(0, fake.OpenStreams, "fluxos fechados");
            T.Eq(0, BlockPool.Outstanding, "nenhum bloco ficou para trás");
            // o aparelho saiu: a lista de aparelhos fica vazia e o caminho dele não existe mais
            T.Eq("", DevNames(loc, "aparelho:"), "sem aparelhos");
            T.Eq(null, loc.Stat(DevRoot), "o aparelho não existe mais");
            T.Throws<DeviceGoneException>(() => loc.Stat(DevStore), "e o que há dentro dele diz que ele saiu");
            T.Eq("aparelho:", PathUtil.NearestExisting(loc, DevStore + @"\DCIM"), "o painel volta para a lista de aparelhos");
        }

        public static void Device_Read_Cancel_EndsStuckRead()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            fake.AddFile(storage, "a.bin", IoBytes(500000, 1), DevDate);
            fake.ReadGate = new ManualResetEventSlim(false);   // o aparelho não responde
            Block b = BlockPool.Rent();
            try
            {
                using (IReader r = loc.OpenRead(DevStore + @"\a.bin", 0, false))
                {
                    var timer = new Timer(delegate { r.Cancel(); }, null, 150, Timeout.Infinite);
                    Stopwatch sw = Stopwatch.StartNew();
                    T.Throws<OperationCanceledException>(() => r.Read(b), "a leitura presa termina com o cancelamento");
                    T.True(sw.ElapsedMilliseconds < 3000, "logo: " + sw.ElapsedMilliseconds + " ms");
                    T.Throws<OperationCanceledException>(() => r.Read(b), "e as seguintes também");
                    timer.Dispose();
                }
            }
            finally { BlockPool.Return(b); }
            T.Eq(0, fake.OpenStreams, "fluxo fechado");
        }

        // ---- gravar no aparelho ----

        public static void Device_Copy_DiskToDevice()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            string music = fake.AddDir(storage, "Music");
            string src = T.TempDir();
            byte[] a = IoBytes(3 * Tuning.Block + 17, 1), b = IoBytes(999, 2);
            Directory.CreateDirectory(Path.Combine(src, "album", "disco 1"));
            File.WriteAllBytes(Path.Combine(src, "album", "a.mp3"), a);
            File.WriteAllBytes(Path.Combine(src, "album", "disco 1", "b.mp3"), b);
            File.WriteAllBytes(Path.Combine(src, "album", "vazio.txt"), new byte[0]);

            Job job = DevCopy(FsLocation.Instance, loc, DevStore + @"\Music", ConflictPolicy.AskAtEnd, Path.Combine(src, "album"));
            T.Eq("", DevErrors(job), "sem erros");
            T.Eq(JobState.Finished, job.Snapshot().State, "terminou");
            FakeDevice.Obj album = fake.FindByName(music, "album");
            T.True(album != null && album.IsDir, "a pasta nasceu no aparelho");
            T.True(IoSame(a, fake.FindByName(album.Id, "a.mp3").Data), "arquivo de vários blocos");
            T.Eq(0, fake.FindByName(album.Id, "vazio.txt").Data.Length, "arquivo de 0 bytes");
            FakeDevice.Obj disc = fake.FindByName(album.Id, "disco 1");
            T.True(IoSame(b, fake.FindByName(disc.Id, "b.mp3").Data), "arquivo na subpasta");
            T.Eq(3, fake.CountIn(album.Id), "nada a mais na pasta (nenhum temporário)");
            T.Eq(0, fake.OpenSinks, "nenhuma gravação aberta");
            T.Eq("a.mp3|disco 1\\|vazio.txt", DevNames(loc, DevStore + @"\Music\album"), "a listagem mostra o que chegou");
            T.Eq((long)a.Length, loc.Stat(DevStore + @"\Music\album\a.mp3").Size, "Stat do que acabou de ser gravado");
        }

        // Nome que já existe: manter os dois cria "nome (2)"; substituir é recusado com o motivo e o antigo fica.
        public static void Device_Copy_ToDevice_ExistingName()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            byte[] old = IoBytes(100, 1), novo = IoBytes(250, 2);
            string oldId = fake.AddFile(storage, "a.txt", old, DevDate);
            string src = T.TempDir();
            File.WriteAllBytes(Path.Combine(src, "a.txt"), novo);

            Job ask = DevCopy(FsLocation.Instance, loc, DevStore, ConflictPolicy.AskAtEnd, Path.Combine(src, "a.txt"));
            T.Eq(1, ask.Snapshot().Conflicts, "perguntar no fim: vira conflito");
            T.Eq(1, fake.CountIn(storage), "e nada foi gravado");

            Job replace = DevCopy(FsLocation.Instance, loc, DevStore, ConflictPolicy.Replace, Path.Combine(src, "a.txt"));
            T.Eq(DeviceRules.TextNoReplace, DevErrors(replace), "substituir: recusado com o motivo");
            T.True(IoSame(old, fake.Find(oldId).Data), "o antigo continua como estava");
            T.Eq(1, fake.CountIn(storage), "e a gravação recusada não deixou nada");
            T.Eq(0, fake.OpenSinks, "nenhuma gravação aberta");

            Job both = DevCopy(FsLocation.Instance, loc, DevStore, ConflictPolicy.KeepBoth, Path.Combine(src, "a.txt"));
            T.Eq("", DevErrors(both), "manter os dois: sem erros");
            T.True(IoSame(novo, fake.FindByName(storage, "a (2).txt").Data), "o novo chegou com outro nome");
            T.True(IoSame(old, fake.Find(oldId).Data), "o antigo continua");
        }

        // Aparelho que só deixa ler (iPhone): a cópia para ele termina com o motivo e sem nada para trás.
        public static void Device_Copy_ToReadOnlyDevice_ClearError()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            fake.ReadOnly = true;
            string src = T.TempDir();
            File.WriteAllBytes(Path.Combine(src, "a.txt"), IoBytes(5000, 1));
            Job job = DevCopy(FsLocation.Instance, loc, DevStore, ConflictPolicy.AskAtEnd, Path.Combine(src, "a.txt"));
            T.Eq(JobState.Finished, job.Snapshot().State, "terminou");
            T.Eq(DeviceRules.TextRefused, DevErrors(job), "o erro diz que o aparelho recusou");
            T.True(!job.PendingErrors[0].AccessDenied, "sem oferta de repetir como administrador");
            T.Eq(0, fake.CountIn(storage), "nada no aparelho");
            T.Eq(0, job.Snapshot().TempsLeft.Count, "nenhuma sobra registrada");
        }

        public static void Device_Write_SizeMismatchOrAbort_LeavesNothing()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            Block b = BlockPool.Rent();
            try
            {
                b.Count = 1000;
                IWriter w = loc.OpenWrite(DevStore + @"\x.bin", 1000);
                T.Eq(DevStore + @"\x.bin", w.TempPath, "sem temporário visível: o caminho é o final");
                w.Write(b);
                w.Abort();
                w.Dispose();
                T.Eq(0, fake.CountIn(storage), "abortada: nada no aparelho");

                IWriter m = loc.OpenWrite(DevStore + @"\y.bin", 5000);   // declarou 5000, chegaram 1000
                m.Write(b);
                m.Close(false);
                T.Throws<IOException>(() => m.Commit(new Item { Name = "y.bin", Size = 5000 }, false), "tamanho diferente do declarado");
                T.Eq(0, fake.OpenSinks, "a gravação é desfeita na hora, antes de alguém chamar Abort");
                m.Abort();
                m.Dispose();
                T.Eq(0, fake.CountIn(storage), "nada no aparelho");
                T.Eq(0, fake.OpenSinks, "nenhuma gravação aberta");
                T.Throws<IOException>(() => loc.OpenWrite(DevRoot + @"\solto.bin", 1), "fora de um armazenamento não se grava");
            }
            finally { BlockPool.Return(b); }
        }

        // Uma gravação largada sem Commit (nem Abort) não deixa objeto no aparelho, nem quando quem pediu desistiu
        // pelo prazo e a thread dos aparelhos é quem recebe a gravação aberta.
        public static void Device_Write_DroppedWithoutCommit_LeavesNothing()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            Block b = BlockPool.Rent();
            try
            {
                b.Count = 700;
                using (IWriter w = loc.OpenWrite(DevStore + @"\largado.bin", 700))
                    w.Write(b);
            }
            finally { BlockPool.Return(b); }
            T.Eq(0, fake.OpenSinks, "a gravação largada foi fechada");
            T.Eq(0, fake.CountIn(storage), "e não deixou objeto no aparelho");

            var t = new DeviceThread();
            var release = new ManualResetEventSlim(false);
            T.Throws<IOException>(() => t.Call<IDeviceSink>(delegate
            {
                release.Wait();
                return fake.Create(FakeDevice.DeviceId, storage, "tarde.bin", 10);
            }, 150, null), "o pedido de abrir a gravação passou do prazo");
            release.Set();
            for (int i = 0; i < 100 && fake.OpenSinks != 0; i++) Thread.Sleep(50);
            T.Eq(1, fake.SinksCreated, "a gravação chegou a ser aberta depois do prazo");
            T.Eq(0, fake.OpenSinks, "e a thread dos aparelhos a desfez");
            T.Eq(0, fake.CountIn(storage), "nada no aparelho");
        }

        // O driver avisa a saída do aparelho com um erro comum (IOException com o resultado de "dispositivo não
        // conectado"), não com a exceção própria: a regra é a mesma, e o que estava guardado é esquecido.
        public static void Device_Read_GoneAsIoError_SameRule()
        {
            T.True(DeviceRules.IsGone(new DeviceGoneException()), "a exceção própria");
            T.True(DeviceRules.IsGone(new IOException("x", unchecked((int)0x8007048F))), "não conectado");
            T.True(DeviceRules.IsGone(new IOException("x", unchecked((int)0x80070651))), "removido");
            T.True(DeviceRules.IsGone(new System.Runtime.InteropServices.COMException("x", unchecked((int)0x80070037))), "não existe mais");
            T.True(!DeviceRules.IsGone(new IOException(DeviceRules.TextRefused)) && !DeviceRules.IsGone(new FileNotFoundException()), "outras falhas não");
            T.True(DeviceRules.IsNotFound(new FileNotFoundException()) && !DeviceRules.IsNotFound(new DeviceGoneException()), "não encontrado é outra coisa");

            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            fake.AddFile(storage, "a.bin", IoBytes(300000, 1), DevDate);
            T.Eq("a.bin", DevNames(loc, DevStore), "listou");
            int listed = fake.Enumerations;
            T.True(loc.Stat(DevStore + @"\a.bin") != null, "consulta pela listagem guardada");
            T.Eq(listed, fake.Enumerations, "sem falar com o aparelho");

            Block b = BlockPool.Rent();
            try
            {
                using (IReader r = loc.OpenRead(DevStore + @"\a.bin", 0, false))
                {
                    fake.ReadFailure = new IOException("falha do driver", unchecked((int)0x8007048F));
                    try
                    {
                        r.Read(b);
                        T.True(false, "a leitura tinha de falhar");
                    }
                    catch (DeviceGoneException ex) { T.Eq(DeviceRules.TextGone, ex.Message, "o erro vira o do aparelho desconectado"); }
                }
            }
            finally { BlockPool.Return(b); }
            fake.ReadFailure = null;
            T.True(loc.Stat(DevStore + @"\a.bin") != null, "o aparelho continua lá para a consulta seguinte");
            T.True(fake.Enumerations > listed, "mas o que estava guardado foi esquecido: a pasta foi lida de novo");

            // num trabalho: o item termina com o erro do aparelho desconectado
            fake.ReadFailure = new IOException("falha do driver", unchecked((int)0x80070651));
            string dest = T.TempDir();
            Job job = DevCopy(loc, FsLocation.Instance, dest, ConflictPolicy.AskAtEnd, DevStore + @"\a.bin");
            T.Eq(DeviceRules.TextGone, DevErrors(job), "o erro do item");
            T.Eq(0, Directory.GetFiles(dest).Length, "nada no destino");
            T.Eq(0, fake.OpenStreams, "fluxos fechados");
        }

        // A listagem guardada envelheceu porque alguém mexeu no aparelho por fora (no próprio celular, ou outro
        // programa): o nome novo abre, e um identificador que não existe mais é resolvido de novo.
        public static void Device_StaleCache_ChangedOutside_ResolvesAgain()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            byte[] a = IoBytes(4000, 1), b = IoBytes(6000, 2);
            string id = fake.AddFile(storage, "antes.jpg", a, DevDate);
            string pasta = fake.AddDir(storage, "Fotos");
            fake.AddFile(pasta, "x.jpg", a, DevDate);
            T.Eq("Fotos\\|antes.jpg", DevNames(loc, DevStore), "listou");
            T.Eq("x.jpg", DevNames(loc, DevStore + @"\Fotos"), "listou a pasta");

            fake.Find(id).Name = "depois.jpg";   // renomeado por fora
            T.True(IoSame(a, DevRead(loc, DevStore + @"\depois.jpg")), "abre pelo nome novo");
            T.Throws<FileNotFoundException>(() => DevRead(loc, DevStore + @"\antes.jpg"), "o nome antigo não existe mais");

            // apagado e criado de novo por fora: mesmo nome, outro identificador
            fake.RemoveOutside(id);
            fake.AddFile(storage, "depois.jpg", b, DevDate);
            T.True(IoSame(b, DevRead(loc, DevStore + @"\depois.jpg")), "o identificador velho é trocado pelo novo");

            // a pasta foi trocada por outra de mesmo nome: listar, criar dentro e gravar dentro seguem funcionando
            fake.RemoveOutside(pasta);
            string nova = fake.AddDir(storage, "Fotos");
            fake.AddFile(nova, "y.jpg", b, DevDate);
            T.Eq("y.jpg", DevNames(loc, DevStore + @"\Fotos"), "a listagem vem da pasta nova");
            fake.RemoveOutside(nova);
            string outra = fake.AddDir(storage, "Fotos");
            loc.CreateDir(DevStore + @"\Fotos\dentro");
            T.True(fake.FindByName(outra, "dentro") != null, "a pasta nova nasceu dentro da que existe agora");

            // renomear e apagar com identificador velho
            string z = fake.AddFile(outra, "z.jpg", a, DevDate);
            T.Eq("dentro\\|z.jpg", DevNames(loc, DevStore + @"\Fotos"), "listou de novo");
            fake.RemoveOutside(z);
            string z2 = fake.AddFile(outra, "z.jpg", b, DevDate);
            loc.Rename(DevStore + @"\Fotos\z.jpg", DevStore + @"\Fotos\w.jpg");
            T.Eq("w.jpg", fake.Find(z2).Name, "renomeou o que existe agora");
        }

        // ---- pasta nova, renomear, apagar (o desfazer usa) ----

        public static void Device_NewFolder_Rename_Delete()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            Journal j1 = InstantOps.NewFolder(loc, DevStore, "Nova pasta");
            Journal j2 = InstantOps.NewFolder(loc, DevStore, "Nova pasta");
            T.Eq(DevStore + @"\Nova pasta", j1.Entries[0].Path, "a primeira");
            T.Eq(DevStore + @"\Nova pasta (2)", j2.Entries[0].Path, "a segunda ganha número");
            T.Eq("Nova pasta (2)\\|Nova pasta\\", DevNames(loc, DevStore), "as duas no aparelho");
            T.Throws<IOException>(() => loc.CreateDir(DevRoot + @"\Outro armazenamento"), "armazenamento não se cria");

            InstantOps.Rename(loc, DevStore + @"\Nova pasta", "Viagem");
            T.Eq("Nova pasta (2)\\|Viagem\\", DevNames(loc, DevStore), "renomeada");
            T.Throws<IOException>(() => InstantOps.Rename(loc, DevStore + @"\Viagem", "Nova pasta (2)"), "nome que já existe");
            T.Throws<IOException>(() => loc.Rename(DevStore, DevRoot + @"\Outro"), "o armazenamento não é renomeado");
            T.Throws<IOException>(() => loc.Rename(DevStore + @"\Viagem", DevStore + @"\Nova pasta (2)\Viagem"), "renomear não muda de pasta");

            string viagem = fake.FindByName(storage, "Viagem").Id;
            fake.AddFile(viagem, "a.jpg", IoBytes(10, 1), DevDate);
            string dentro = fake.AddDir(viagem, "dentro");
            fake.AddFile(dentro, "b.jpg", IoBytes(10, 2), DevDate);
            try
            {
                loc.RemoveEmptyDir(DevStore + @"\Viagem");
                T.True(false, "pasta com conteúdo não sai por RemoveEmptyDir");
            }
            catch (IOException ex) { T.Eq(unchecked((int)0x80070091), ex.HResult, "ERROR_DIR_NOT_EMPTY"); }
            var gone = new List<string>();
            loc.DeletePermanent(DevStore + @"\Viagem", null, gone.Add);
            T.Eq(4, gone.Count, "a pasta, a de dentro e os dois arquivos");
            T.Eq("Nova pasta (2)\\", DevNames(loc, DevStore), "saiu do aparelho");
            loc.RemoveEmptyDir(DevStore + @"\Nova pasta (2)");
            T.Eq(0, fake.CountIn(storage), "a vazia saiu");
            T.Throws<IOException>(() => loc.DeletePermanent(DevStore), "o armazenamento não é apagado");
            loc.DeletePermanent(DevStore + @"\nada");   // o que já não existe não é falha
        }

        // Desfazer uma cópia para o aparelho: não há Lixeira lá, então pede confirmação e só então apaga o que criou.
        public static void Device_Undo_CopyToDevice_AsksThenDeletes()
        {
            FakeDevice fake;
            string storage;
            DeviceLocation loc = DevNew(out fake, out storage);
            string keep = fake.AddFile(storage, "fica.txt", IoBytes(10, 9), DevDate);
            string src = T.TempDir();
            Directory.CreateDirectory(Path.Combine(src, "lote"));
            File.WriteAllBytes(Path.Combine(src, "lote", "a.bin"), IoBytes(5000, 1));
            File.WriteAllBytes(Path.Combine(src, "lote", "b.bin"), IoBytes(0, 2));
            Job job = DevCopy(FsLocation.Instance, loc, DevStore, ConflictPolicy.AskAtEnd, Path.Combine(src, "lote"));
            T.Eq("", DevErrors(job), "copiou");
            T.Eq(2, fake.CountIn(storage), "a pasta chegou");
            var s = new UndoStack();
            var q = new CopyQueue();
            s.Push(job.Journal);
            UndoResult r = UnUndo(s, q, false);
            T.True(r.NeedsPermanentConfirm, "sem Lixeira no aparelho: pede confirmação");
            T.Eq(2, fake.CountIn(storage), "nada apagado antes da resposta");
            r = UnUndo(s, q, true);
            UnIdle(q);
            T.Eq(0, r.Failed.Count, "sem falhas");
            T.Eq(1, fake.CountIn(storage), "o que a cópia criou saiu do aparelho");
            T.True(fake.Find(keep) != null, "o que já estava lá ficou");
            T.True(File.Exists(Path.Combine(src, "lote", "a.bin")), "a origem não foi tocada");
        }

        // ---- a thread dos aparelhos ----

        public static void Device_Thread_OneAtATime_InOrder_OffCaller()
        {
            var t = new DeviceThread();
            int caller = Thread.CurrentThread.ManagedThreadId;
            int on = t.Call(() => Thread.CurrentThread.ManagedThreadId, 5000, null);
            T.True(on != caller, "fora da thread de quem pede");
            T.Eq(on, t.Call(() => Thread.CurrentThread.ManagedThreadId, 5000, null), "sempre a mesma thread");
            T.Eq(ApartmentState.MTA, t.Call(() => Thread.CurrentThread.GetApartmentState(), 5000, null), "MTA");
            T.Eq(7, t.Call(() => t.Call(() => 7, 5000, null), 5000, null), "um pedido de dentro da própria thread roda na hora");
            T.Throws<InvalidOperationException>(() => t.Call<int>(delegate { throw new InvalidOperationException("teste"); }, 5000, null),
                "a falha do pedido chega a quem pediu");

            var seen = new List<int>();
            int inside = 0, overlap = 0;
            var threads = new List<Thread>();
            for (int i = 0; i < 6; i++)
            {
                int k = i;
                var th = new Thread(delegate()
                {
                    t.Call(delegate
                    {
                        if (Interlocked.Increment(ref inside) > 1) Interlocked.Increment(ref overlap);
                        Thread.Sleep(10);
                        lock (seen) seen.Add(k);
                        Interlocked.Decrement(ref inside);
                        return 0;
                    }, 5000, null);
                });
                threads.Add(th);
                th.Start();
                Thread.Sleep(15);   // cada um entra na fila antes do seguinte
            }
            foreach (Thread th in threads) T.True(th.Join(5000), "terminou");
            T.Eq(0, overlap, "um pedido de cada vez");
            lock (seen) T.Eq("0,1,2,3,4,5", string.Join(",", seen), "na ordem em que foram pedidos");
            var posted = new ManualResetEventSlim(false);
            t.Post(posted.Set);
            T.True(posted.Wait(5000), "Post roda sem ninguém esperar");
        }

        sealed class DevFlag : IDisposable
        {
            public readonly ManualResetEventSlim Disposed = new ManualResetEventSlim(false);
            public void Dispose() { Disposed.Set(); }
        }

        public static void Device_Thread_TimeoutAndCancel_AbandonTheRequest()
        {
            var t = new DeviceThread();
            var release = new ManualResetEventSlim(false);
            var flag = new DevFlag();
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                t.Call<IDisposable>(delegate { release.Wait(); return flag; }, 200, null);
                T.True(false, "o pedido sem resposta tinha de virar erro");
            }
            catch (IOException ex) { T.Eq(DeviceRules.TextNoAnswer, ex.Message, "o erro diz o que houve"); }
            T.True(sw.ElapsedMilliseconds < 2000, "no prazo: " + sw.ElapsedMilliseconds + " ms");

            // um pedido que ainda está na fila e é cancelado nem chega a rodar
            int ran = 0;
            bool cancel = false;
            var timer = new Timer(delegate { cancel = true; }, null, 100, Timeout.Infinite);
            sw.Restart();
            T.Throws<OperationCanceledException>(() => t.Call(delegate { ran++; return 0; }, 30000, () => cancel), "cancelado enquanto esperava");
            T.True(sw.ElapsedMilliseconds < 2000, "logo: " + sw.ElapsedMilliseconds + " ms");
            timer.Dispose();

            release.Set();   // o aparelho soltou o pedido abandonado
            T.True(flag.Disposed.Wait(5000), "o que o pedido abandonado abriu é fechado pela thread");
            T.Eq(5, t.Call(() => 5, 5000, null), "e a fila segue");
            T.Eq(0, ran, "o cancelado não rodou");
        }

        // ---- WPD de verdade, até onde dá sem aparelho ----

        public static void Device_Wpd_StructSizesMatchTheHeaders()
        {
            T.Eq(24, Marshal.SizeOf(typeof(PropVariant)), "PROPVARIANT em 64 bits");
            T.Eq(20, Marshal.SizeOf(typeof(PropertyKey)), "PROPERTYKEY");
            T.Eq(8, (int)Marshal.OffsetOf(typeof(PropVariant), "Date"), "o valor começa no byte 8");
        }

        // O gerenciador de aparelhos do Windows responde pelas interfaces declaradas à mão. Sem celular ligado a lista
        // vem vazia; com um ligado, cada aparelho tem identificador.
        public static void Device_Wpd_ManagerAnswers()
        {
            var wpd = new WpdBackend();
            IList<DeviceInfo> list = wpd.Devices();
            T.True(list != null, "a lista veio");
            foreach (DeviceInfo d in list) T.True(!string.IsNullOrEmpty(d.Id), "aparelho com identificador");
            IList<DeviceInfo> again = wpd.Devices();
            T.Eq(list.Count, again.Count, "a segunda consulta responde igual");
            Console.WriteLine("  aparelhos WPD ligados agora: " + list.Count);
        }
    }
}
