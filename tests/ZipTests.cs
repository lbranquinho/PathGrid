using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime ZpTime = new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc);

        // ---- apoio ----

        // Um ZIP feito pelo próprio .NET, entrada por entrada. data null: uma pasta ("nome/").
        static string ZpMake(string dir, string name, params KeyValuePair<string, byte[]>[] entries)
        {
            string path = Path.Combine(dir, name);
            using (var fs = new FileStream(path, FileMode.CreateNew))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
                foreach (KeyValuePair<string, byte[]> e in entries)
                {
                    ZipArchiveEntry ze = z.CreateEntry(e.Key, CompressionLevel.NoCompression);
                    ze.LastWriteTime = new DateTimeOffset(ZpTime.ToLocalTime());
                    if (e.Value == null) continue;
                    using (Stream s = ze.Open()) s.Write(e.Value, 0, e.Value.Length);
                }
            return path;
        }

        static KeyValuePair<string, byte[]> ZpE(string name, byte[] data)
        {
            return new KeyValuePair<string, byte[]>(name, data);
        }

        // O que há num ZIP: nome da entrada → dados (null numa pasta).
        static Dictionary<string, byte[]> ZpRead(byte[] zip)
        {
            var found = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            using (var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    if (e.FullName.EndsWith("/")) { found.Add(e.FullName, null); continue; }
                    using (Stream s = e.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        found.Add(e.FullName, ms.ToArray());
                    }
                }
            return found;
        }

        static JobSpec ZpCompress(ILocation src, ILocation dst, string destDir, string zipName, params string[] paths)
        {
            return new JobSpec
            {
                Kind = JobKind.Copy, Source = src, Dest = dst, SourcePaths = new List<string>(paths), DestDir = destDir,
                ZipName = zipName, Verb = ZipRules.VerbCompress
            };
        }

        static JobSpec ZpExtract(ZipLocation z, ILocation dst, string destDir, ConflictPolicy policy)
        {
            return new JobSpec
            {
                Kind = JobKind.Copy, Source = z, Dest = dst, SourcePaths = z.TopLevel, DestDir = destDir, Policy = policy,
                Label = PathUtil.Name(z.ZipPath), Verb = ZipRules.VerbExtract
            };
        }

        // Troca bytes no registro do diretório central da entrada index (0 = a primeira), a partir de field.
        static void ZpPatchCentral(string zipPath, int index, int field, byte[] value, bool or)
        {
            byte[] b = File.ReadAllBytes(zipPath);
            int end = b.Length - 22;
            T.True(b[end] == 0x50 && b[end + 1] == 0x4B && b[end + 2] == 5 && b[end + 3] == 6, "fim do diretório no lugar esperado");
            int at = BitConverter.ToInt32(b, end + 16);
            for (int i = 0; i < index; i++)
                at += 46 + BitConverter.ToUInt16(b, at + 28) + BitConverter.ToUInt16(b, at + 30) + BitConverter.ToUInt16(b, at + 32);
            T.True(b[at] == 0x50 && b[at + 1] == 0x4B && b[at + 2] == 1 && b[at + 3] == 2, "registro central no lugar esperado");
            for (int i = 0; i < value.Length; i++) b[at + field + i] = or ? (byte)(b[at + field + i] | value[i]) : value[i];
            File.WriteAllBytes(zipPath, b);
        }

        static string ZpRefusal(string zipPath)
        {
            try { ZipLocation.Open(zipPath); }
            catch (ZipRefusedException ex) { return ex.Message; }
            return null;
        }

        // ---- regras ----

        public static void Zip_Rules_ArchiveName()
        {
            T.Eq("relatório.zip", ZipRules.ArchiveName("relatório.docx", false, 1, @"C:\dados"), "um arquivo: sem a extensão");
            T.Eq("fotos.2024.zip", ZipRules.ArchiveName("fotos.2024", true, 1, @"C:\dados"), "uma pasta: o nome inteiro");
            T.Eq(".gitignore.zip", ZipRules.ArchiveName(".gitignore", false, 1, @"C:\dados"), "nome que começa com ponto fica inteiro");
            T.Eq("dados.zip", ZipRules.ArchiveName("a.txt", false, 3, @"C:\dados"), "vários: o nome da pasta aberta");
            T.Eq("dados.zip", ZipRules.ArchiveName("a.txt", false, 3, @"C:\dados\"), "com a barra no fim");
            T.Eq("Arquivos.zip", ZipRules.ArchiveName("a.txt", false, 2, @"D:\"), "vários na raiz de uma unidade");
            T.True(ZipRules.IsZipName("a.ZIP") && ZipRules.IsZipName("b.zip"), ".zip sem diferenciar maiúsculas");
            T.True(!ZipRules.IsZipName(".zip") && !ZipRules.IsZipName("a.zipx") && !ZipRules.IsZipName(null), "o que não é .zip");
        }

        public static void Zip_Rules_FolderName()
        {
            T.Eq("fotos", ZipRules.FolderName("fotos.zip"), "sem a extensão");
            T.Eq("a.b", ZipRules.FolderName("a.b.ZIP"), "só a última extensão sai");
            T.Eq("a", ZipRules.FolderName("a .zip"), "sem espaço no fim, que o Windows cortaria");
            T.Eq("Extraído", ZipRules.FolderName("nul.zip"), "nome de dispositivo não vira pasta");
        }

        public static void Zip_Rules_EntryName_AcceptsOrdinaryNames()
        {
            foreach (string ok in new[] { "a.txt", "pasta/b.txt", "pasta/", "ação/ç ã.txt", "a/b/c/d.bin", @"pasta\b.txt", "..a", "a..b/c", ".oculto" })
                T.True(ZipRules.CheckEntryName(ok) == null, "aceito: " + ok + " -> " + ZipRules.CheckEntryName(ok));
        }

        public static void Zip_Rules_EntryName_RefusesUnsafe()
        {
            var cases = new Dictionary<string, string>
            {
                { "../fora.txt", "\"..\"" }, { "a/../../fora.txt", "\"..\"" }, { @"..\fora.txt", "\"..\"" }, { "a/..", "\"..\"" },
                { "/etc/passwd", "absoluto" }, { @"\Windows\x.dll", "absoluto" },
                { "C:/x.txt", "letra de unidade" }, { "c:x.txt", "letra de unidade" }, { @"D:\x.txt", "letra de unidade" },
                { "//servidor/pasta/x", "rede" }, { @"\\servidor\pasta\x", "rede" }, { @"\\?\C:\x", "rede" },
                { "a.txt:fluxo", "fluxo alternativo" }, { "pasta/b:c.txt", "fluxo alternativo" },
                { "a?b.txt", "não aceita" }, { "a*", "não aceita" }, { "a<b", "não aceita" }, { "x/a|b", "não aceita" }, { "a\"b", "não aceita" },
                { "fim.", "não aceita" }, { "fim /x", "não aceita" }, { "NUL", "não aceita" }, { "pasta/com1.txt", "não aceita" },
                { "a//b", "não aceita" }, { "./a", "não aceita" }, { "a\tb", "não aceita" }, { "", "não tem nome" }, { "/", "absoluto" }
            };
            foreach (KeyValuePair<string, string> c in cases)
            {
                string why = ZipRules.CheckEntryName(c.Key);
                T.True(why != null, "recusado: " + c.Key);
                T.True(why.Contains(c.Value), "motivo de " + c.Key + ": " + why);
                T.True(why.StartsWith("ZIP recusado"), "diz que o ZIP foi recusado: " + why);
            }
        }

        public static void Zip_Rules_ExpansionLimit()
        {
            long gb = 1L << 30;
            T.True(ZipRules.ExpansionRefusal(1000, Tuning.ZipExpandFreeBytes) == null, "até o piso, qualquer proporção passa");
            T.True(ZipRules.ExpansionRefusal(100L << 20, 5 * gb) == null, "5 GB de um ZIP de 100 MB: 51 vezes, passa");
            T.True(ZipRules.ExpansionRefusal(gb, 100 * gb) == null, "exatamente o limite passa");
            T.True(ZipRules.ExpansionRefusal(gb, 100 * gb + 1) != null, "um byte além do limite já é recusado");
            T.True(ZipRules.ExpansionRefusal(gb, 101 * gb - 1) != null, "quase 101 vezes: a divisão não arredonda a favor");
            T.True(ZipRules.ExpansionRefusal(long.MaxValue / 100 + 1, long.MaxValue) == null, "números enormes: a conta não estoura");
            T.True(ZipRules.ExpansionRefusal(long.MaxValue / 100, long.MaxValue) != null, "números enormes, um byte a menos de ZIP");
            string why = ZipRules.ExpansionRefusal(10L << 20, 2 * gb);
            T.True(why != null && why.Contains("10") && why.Contains("encher o disco"), "2 GB de um ZIP de 10 MB: recusado com os números: " + why);
            T.True(ZipRules.ExpansionRefusal(0, 2 * gb) != null, "ZIP vazio declarando 2 GB");
            T.True(ZipRules.ExpansionRefusal(gb, -1) != null, "soma que estourou");
        }

        public static void Zip_Rules_EntriesLimit()
        {
            T.True(ZipRules.EntriesRefusal(0) == null, "nenhuma entrada");
            T.True(ZipRules.EntriesRefusal(Tuning.ZipMaxEntries) == null, "exatamente o limite passa");
            string why = ZipRules.EntriesRefusal(Tuning.ZipMaxEntries + 1L);
            T.True(why != null && why.Contains("500.001") && why.Contains("500.000"), "acima do limite, com os números: " + why);
            T.True(ZipRules.EntriesRefusal(-1) != null, "contagem que não cabe em 63 bits");
        }

        public static void Zip_Rules_LegacyCodePage()
        {
            T.Eq(437, ZipRules.LegacyCodePage(0), "cultura sem página OEM (0)");
            T.Eq(437, ZipRules.LegacyCodePage(1), "cultura sem página OEM (1)");
            T.Eq(850, ZipRules.LegacyCodePage(850), "a página OEM da cultura fica");
            T.Eq(932, ZipRules.LegacyCodePage(932), "a página OEM da cultura fica");
        }

        public static void Zip_Rules_JoinRefusals()
        {
            T.Eq("Só uma.", ZipRules.JoinRefusals(new[] { "Só uma." }), "uma recusa");
            T.Eq("a.zip: motivo um; b.zip: motivo dois.", ZipRules.JoinRefusals(new[] { "a.zip: motivo um.", "b.zip: motivo dois." }), "duas recusas");
        }

        // Um fim de diretório ZIP64 montado à mão que declara mais entradas que o limite: recusado pela contagem, sem
        // nenhum registro central no arquivo.
        public static void Zip_Refuses_TooManyEntries()
        {
            string dir = T.TempDir();
            var b = new byte[56 + 20 + 22];
            Array.Copy(new byte[] { 0x50, 0x4B, 6, 6 }, 0, b, 0, 4);
            Array.Copy(BitConverter.GetBytes(44L), 0, b, 4, 8);
            Array.Copy(BitConverter.GetBytes(600000L), 0, b, 24, 8);
            Array.Copy(BitConverter.GetBytes(600000L), 0, b, 32, 8);
            Array.Copy(BitConverter.GetBytes(0L), 0, b, 48, 8);
            Array.Copy(new byte[] { 0x50, 0x4B, 6, 7 }, 0, b, 56, 4);
            Array.Copy(BitConverter.GetBytes(0L), 0, b, 56 + 8, 8);
            Array.Copy(BitConverter.GetBytes(1), 0, b, 56 + 16, 4);
            Array.Copy(new byte[] { 0x50, 0x4B, 5, 6 }, 0, b, 76, 4);
            for (int i = 76 + 8; i < 76 + 20; i++) b[i] = 0xFF;
            string zip = Path.Combine(dir, "muitas.zip");
            File.WriteAllBytes(zip, b);
            string why = ZpRefusal(zip);
            T.True(why != null && why.Contains("600.000"), "recusado pela contagem declarada: " + why);
        }

        // Um registro central a mais do que o fim do diretório declara: o ZIP não é válido.
        public static void Zip_Refuses_MoreRecordsThanDeclared()
        {
            string dir = T.TempDir();
            string zip = ZpMake(dir, "a.zip", ZpE("a.txt", new byte[] { 1 }), ZpE("b.txt", new byte[] { 2 }));
            byte[] b = File.ReadAllBytes(zip);
            int end = b.Length - 22;
            b[end + 8] = 1;
            b[end + 10] = 1;
            File.WriteAllBytes(zip, b);
            T.Eq(ZipRules.TextCorrupt, ZpRefusal(zip), "contagem menor que os registros");
        }

        // A assinatura do fim do diretório dentro do comentário do ZIP não engana a leitura.
        public static void Zip_Comment_WithEndSignature()
        {
            string dir = T.TempDir();
            string zip = ZpMake(dir, "a.zip", ZpE("a.txt", new byte[] { 1, 2, 3 }), ZpE("b.txt", new byte[] { 4 }));
            byte[] b = File.ReadAllBytes(zip);
            int end = b.Length - 22;

            // comentário com um fim de diretório falso que declara 1 entrada e não termina no fim do arquivo
            var fake = new byte[26];
            Array.Copy(b, end, fake, 0, 22);
            fake[8] = 1;
            fake[10] = 1;
            fake[22] = (byte)'f'; fake[23] = (byte)'i'; fake[24] = (byte)'m'; fake[25] = (byte)'!';
            var with = new byte[b.Length + fake.Length];
            Array.Copy(b, with, b.Length);
            Array.Copy(fake, 0, with, b.Length, fake.Length);
            with[end + 20] = (byte)fake.Length;
            List<ZipDirectory.Info> infos = ZipDirectory.Read(new MemoryStream(with));
            T.Eq(2, infos.Count, "leu o fim verdadeiro, não o do comentário");

            // o mesmo comentário, agora igual ao fim verdadeiro (o que o ZipArchive do .NET também aceita): o ZIP abre
            Array.Copy(b, end + 8, with, b.Length + 8, 4);
            string zip2 = Path.Combine(dir, "b.zip");
            File.WriteAllBytes(zip2, with);
            ZipLocation z = ZipLocation.Open(zip2);
            T.Eq(2L, z.FileCount, "ZIP com a assinatura no comentário continua abrindo");
        }

        public static void Zip_Rules_KeepQuestion()
        {
            T.Eq("A extração foi cancelada, e 1 arquivo já tinha saído do ZIP. Manter o que já foi extraído?", ZipRules.KeepQuestion(1, 0), "um");
            T.Eq("A extração foi cancelada, e 3 arquivos e 1 pasta já tinham saído do ZIP. Manter o que já foi extraído?", ZipRules.KeepQuestion(3, 1), "vários");
        }

        public static void Zip_Rules_EntryTime_ClampsToZipRange()
        {
            T.Eq(1980, ZipRules.EntryTime(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Year, "antes de 1980");
            T.Eq(1980, ZipRules.EntryTime(default(DateTime)).Year, "sem data");
            T.Eq(2107, ZipRules.EntryTime(new DateTime(2300, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Year, "depois de 2107");
            T.Eq(ZpTime, ZipRules.EntryTime(ZpTime).UtcDateTime, "uma data comum volta igual");
        }

        // ---- compactar ----

        public static void Zip_Compress_Tree_RoundTrip()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "origem"), outDir = Path.Combine(d, "saída");
            Directory.CreateDirectory(Path.Combine(src, "pasta", "funda"));
            Directory.CreateDirectory(Path.Combine(src, "pasta", "vazia"));
            Directory.CreateDirectory(outDir);
            byte[] big = IoBytes(3 * 1024 * 1024 + 123, 7), small = Encoding.UTF8.GetBytes("olá, mundo");
            File.WriteAllBytes(Path.Combine(src, "pasta", "grande.bin"), big);
            File.WriteAllBytes(Path.Combine(src, "pasta", "funda", "ação ç.txt"), small);
            File.WriteAllBytes(Path.Combine(src, "pasta", "zero.dat"), new byte[0]);
            File.WriteAllBytes(Path.Combine(src, "solto.txt"), small);
            File.SetLastWriteTimeUtc(Path.Combine(src, "solto.txt"), ZpTime);
            int blocks = BlockPool.Outstanding;

            Job job = JobRunToEnd(ZpCompress(FsLocation.Instance, FsLocation.Instance, outDir, "pacote.zip",
                Path.Combine(src, "pasta"), Path.Combine(src, "solto.txt")));

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(0, p.Errors + p.Conflicts, "sem erros: " + string.Join("; ", job.PendingErrors.Select(x => x.Message)));
            T.Eq(4, p.Copied, "arquivos que entraram");
            T.Eq(4, p.FilesDone, "FilesDone");
            T.Eq((long)big.Length + 2 * small.Length, p.BytesDone, "BytesDone");
            T.Eq("pasta +1 → pacote.zip", job.Title, "título");
            T.Eq("pacote.zip", string.Join("|", Directory.GetFileSystemEntries(outDir).Select(Path.GetFileName)), "só o ZIP na pasta, sem temporário");
            T.Eq(blocks, BlockPool.Outstanding, "nenhum bloco ficou alugado");

            Dictionary<string, byte[]> z = ZpRead(File.ReadAllBytes(Path.Combine(outDir, "pacote.zip")));
            T.Eq("pasta/|pasta/funda/|pasta/funda/ação ç.txt|pasta/grande.bin|pasta/vazia/|pasta/zero.dat|solto.txt",
                string.Join("|", z.Keys.OrderBy(k => k, StringComparer.Ordinal)), "entradas");
            T.True(IoSame(big, z["pasta/grande.bin"]), "conteúdo do arquivo de vários blocos");
            T.True(IoSame(small, z["pasta/funda/ação ç.txt"]), "conteúdo do arquivo com acento");
            T.Eq(0, z["pasta/zero.dat"].Length, "arquivo de 0 bytes");
            using (ZipArchive za = ZipFile.OpenRead(Path.Combine(outDir, "pacote.zip")))
                T.Eq(ZpTime, za.GetEntry("solto.txt").LastWriteTime.UtcDateTime, "a data do arquivo vai para o ZIP");

            IList<JournalEntry> journal = job.Journal.Entries;
            T.Eq(1, journal.Count, "uma entrada no diário");
            T.Eq(JournalKind.Created, journal[0].Kind, "Created");
            T.Eq(Path.Combine(outDir, "pacote.zip"), journal[0].Path, "o ZIP");
            T.Eq(new FileInfo(Path.Combine(outDir, "pacote.zip")).Length, journal[0].Size, "com o tamanho dele");
            T.Eq("compactar 2 itens", job.Journal.Title, "título do diário");
        }

        public static void Zip_Compress_NameTaken_MakesNumberedZip()
        {
            string d = T.TempDir();
            File.WriteAllText(Path.Combine(d, "a.txt"), "novo");
            File.WriteAllText(Path.Combine(d, "a.zip"), "não sou um zip");
            File.WriteAllText(Path.Combine(d, "a (2).zip"), "nem eu");
            Job job = JobRunToEnd(ZpCompress(FsLocation.Instance, FsLocation.Instance, d, "a.zip", Path.Combine(d, "a.txt")));
            T.Eq(0, job.Snapshot().Errors, "sem erros");
            T.Eq("não sou um zip", File.ReadAllText(Path.Combine(d, "a.zip")), "o que já existia fica intocado");
            T.Eq("nem eu", File.ReadAllText(Path.Combine(d, "a (2).zip")), "o segundo também");
            T.Eq("a.txt", string.Join("|", ZpRead(File.ReadAllBytes(Path.Combine(d, "a (3).zip"))).Keys), "o ZIP nasceu como a (3).zip");
            T.Eq(Path.Combine(d, "a (3).zip"), job.Journal.Entries[0].Path, "e é ele que o desfazer conhece");
        }

        public static void Zip_Compress_SameRootNames_BothKept()
        {
            var m = new MemLocation();
            m.AddFile(@"C:\a\x.txt", IoBytes(10, 1), JobTime);
            m.AddFile(@"C:\b\x.txt", IoBytes(20, 2), JobTime);
            m.AddDir(@"C:\out");
            Job job = JobRunToEnd(ZpCompress(m, m, @"C:\out", "x.zip", @"C:\a\x.txt", @"C:\b\x.txt"));
            T.Eq(0, job.Snapshot().Errors, "sem erros");
            Dictionary<string, byte[]> z = ZpRead(m.Read(@"C:\out\x.zip"));
            T.Eq("x (2).txt|x.txt", string.Join("|", z.Keys.OrderBy(k => k, StringComparer.Ordinal)), "as duas entradas");
            T.Eq(20, z["x (2).txt"].Length, "a segunda é a de b");
        }

        public static void Zip_Compress_IntoFolderBeingZipped_SkipsItsOwnTemp()
        {
            string d = T.TempDir();
            File.WriteAllText(Path.Combine(d, "a.txt"), "dentro");
            Job job = JobRunToEnd(ZpCompress(FsLocation.Instance, FsLocation.Instance, d, "tudo.zip", d));
            T.Eq(0, job.Snapshot().Errors, "sem erros: " + string.Join("; ", job.PendingErrors.Select(x => x.Message)));
            string root = PathUtil.Name(d);
            T.Eq(root + "/|" + root + "/a.txt", string.Join("|", ZpRead(File.ReadAllBytes(Path.Combine(d, "tudo.zip"))).Keys.OrderBy(k => k, StringComparer.Ordinal)),
                "o temporário do próprio ZIP não entrou nele");
        }

        public static void Zip_Compress_Cancel_LeavesNothing()
        {
            string d = T.TempDir();
            var m = new MemLocation();
            for (int i = 0; i < 40; i++) m.AddFile(@"C:\src\f" + i.ToString("00") + ".bin", IoBytes(200 * 1024, i), JobTime);
            var src = new JobProbe(m);
            Job job = null;
            src.AfterChunk = delegate { job.Cancel(); };   // a pasta acabou de ser listada: o ZIP já está aberto
            int blocks = BlockPool.Outstanding;
            job = new Job(ZpCompress(src, FsLocation.Instance, d, "src.zip", @"C:\src"));
            JobFinish(JobStart(job));
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Cancelled, p.State, "Cancelled");
            T.Eq(0, p.Errors, "cancelar não é erro");
            T.Eq(0, Directory.GetFileSystemEntries(d).Length, "nem ZIP nem temporário: " + string.Join("|", Directory.GetFileSystemEntries(d)));
            T.Eq(0, job.Journal.Count, "nada no diário");
            T.Eq(0, p.TempsLeft.Count, "nenhum temporário avisado");
            T.Eq(0, job.Writing.Count, "nada sendo gravado");
            T.Eq(blocks, BlockPool.Outstanding, "nenhum bloco ficou alugado");
        }

        public static void Zip_Compress_ReadFailsMidFile_NoZipAndNotice()
        {
            string d = T.TempDir();
            var m = new MemLocation();
            m.AddFile(@"C:\src\a.bin", IoBytes(5000, 1), JobTime);
            m.AddFile(@"C:\src\b.bin", IoBytes(5000, 2), JobTime);
            m.FailRead(@"C:\src\b.bin");
            Job job = JobRunToEnd(ZpCompress(m, FsLocation.Instance, d, "src.zip", @"C:\src"));
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "terminou (com erro)");
            T.Eq(1, p.Errors, "um erro");
            ItemError err = job.PendingErrors[0];
            T.True(err.Message.StartsWith(ZipRules.TextZipNotMade) && err.Message.Contains("b.bin"), "diz que o ZIP não foi criado e por qual arquivo: " + err.Message);
            T.Eq(Path.Combine(d, "src.zip"), err.DestPath, "o erro é do ZIP");
            T.Eq(0, Directory.GetFileSystemEntries(d).Length, "nada ficou no disco");
            T.Eq(0, job.Journal.Count, "nada no diário");

            job.RetryErrors();
            T.Eq(1, job.PendingErrors.Count, "é um aviso: tentar de novo não o tira da lista");
            T.Eq(JobState.Finished, job.Snapshot().State, "nem recoloca o trabalho");
            T.Eq(0, ElevatedRetry.Pick(job.PendingErrors).Count, "nem é oferecido ao administrador");
        }

        public static void Zip_Compress_FileInUse_LeftOutWithNotice()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "s"), outDir = Path.Combine(d, "o");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(src, "livre.txt"), "livre");
            File.WriteAllText(Path.Combine(src, "preso.txt"), "preso");
            Job job;
            using (new FileStream(Path.Combine(src, "preso.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                job = JobRunToEnd(ZpCompress(FsLocation.Instance, FsLocation.Instance, outDir, "s.zip", src));
            JobProgress p = job.Snapshot();
            T.Eq(1, p.Errors, "um erro");
            T.True(job.PendingErrors[0].Message.StartsWith(ZipRules.TextNotInZip), "diz que não entrou: " + job.PendingErrors[0].Message);
            T.Eq(Path.Combine(src, "preso.txt"), job.PendingErrors[0].Source.Path, "o arquivo preso");
            T.Eq(2, p.FilesDone, "os dois contam como tratados");
            T.Eq("s/|s/livre.txt", string.Join("|", ZpRead(File.ReadAllBytes(Path.Combine(outDir, "s.zip"))).Keys.OrderBy(k => k, StringComparer.Ordinal)),
                "o ZIP saiu com o resto");
        }

        public static void Zip_Compress_NothingReadable_NoZip()
        {
            string d = T.TempDir();
            Job job = JobRunToEnd(ZpCompress(FsLocation.Instance, FsLocation.Instance, d, "x.zip", Path.Combine(d, "não existe.txt")));
            T.Eq(2, job.Snapshot().Errors, "o item que sumiu e o ZIP que não saiu");
            T.True(job.PendingErrors.Any(e => e.Message == ZipRules.TextNothingToZip), "diz que o ZIP não foi criado");
            T.Eq(0, Directory.GetFileSystemEntries(d).Length, "nada ficou no disco");
        }

        public static void Zip_Compress_Undo_RemovesZip()
        {
            var m = new MemLocation();
            m.AddFile(@"C:\src\a.bin", IoBytes(5000, 1), JobTime);
            m.AddDir(@"C:\out");
            Job job = JobRunToEnd(ZpCompress(m, m, @"C:\out", "a.zip", @"C:\src\a.bin"));
            T.True(m.Stat(@"C:\out\a.zip") != null, "o ZIP existe");
            var s = new UndoStack();
            s.Push(job.Journal);
            var q = new CopyQueue();
            UndoResult r = UnUndo(s, q, false);
            UnIdle(q);
            T.Eq(1, r.Undone, "um item desfeito: " + r.Message);
            T.True(m.Stat(@"C:\out\a.zip") == null, "o ZIP saiu");
            T.True(m.Stat(@"C:\src\a.bin") != null, "a origem fica");
        }

        public static void Zip_Compress_ThroughQueue_Finishes()
        {
            string d = T.TempDir();
            File.WriteAllText(Path.Combine(d, "a.txt"), "fila");
            var q = new CopyQueue();
            JobSpec spec = ZpCompress(FsLocation.Instance, FsLocation.Instance, d, "a.zip", Path.Combine(d, "a.txt"));
            T.True(!InstantOps.IsInstant(spec), "compactar nunca é instantâneo");
            Job job = q.Enqueue(spec);
            T.True(q.WaitIdle(30000), "a fila esvaziou");
            T.Eq(JobState.Finished, job.Snapshot().State, "Finished");
            T.True(File.Exists(Path.Combine(d, "a.zip")), "o ZIP existe");
        }

        public static void Zip_Ctor_RejectsZipThatIsNotACopy()
        {
            var m = new MemLocation();
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Move, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\a" }, DestDir = @"C:\o", ZipName = "a.zip" }), "mover");
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\a" }, DestDir = @"C:\o", ZipName = "" }), "sem nome");
        }

        // ---- extrair ----

        public static void Zip_Location_ListsAndStats()
        {
            string d = T.TempDir();
            string zip = ZpMake(d, "z.zip", ZpE("a.txt", IoBytes(10, 1)), ZpE("p/q/b.txt", IoBytes(20, 2)), ZpE("vazia/", null), ZpE("p/c.txt", new byte[0]));
            ZipLocation z = ZipLocation.Open(zip);
            T.Eq(3, z.FileCount, "arquivos");
            T.Eq(30, z.TotalBytes, "bytes declarados");
            T.Eq(zip + @"\a.txt|" + zip + @"\p|" + zip + @"\vazia", string.Join("|", z.TopLevel), "primeiro nível, na ordem do ZIP");
            T.Eq(@"a.txt|p\|p\c.txt|p\q\|p\q\b.txt|vazia\", JobNames(z, zip), "a árvore, com as pastas que o ZIP não declarou");
            T.True(z.Stat(zip).IsDir, "a raiz é uma pasta");
            T.True(z.Stat(zip + @"\p\q").IsDir, "pasta de dentro");
            Item b = z.Stat(zip + @"\P\Q\B.TXT");
            T.True(b != null && !b.IsDir && b.Size == 20, "arquivo, sem diferenciar maiúsculas");
            T.Eq(ZpTime, b.ModifiedUtc, "a data da entrada");
            T.True(z.Stat(zip + @"\nada.txt") == null && z.Stat(d) == null && z.Stat(zip + "x") == null, "o que não é do ZIP não existe");
            T.Throws<DirectoryNotFoundException>(() => z.List(zip + @"\a.txt", delegate { }, CancellationToken.None), "listar um arquivo");
            T.Throws<IOException>(() => z.OpenWrite(zip + @"\novo.txt", 0), "não grava");
            using (new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }   // Open não deixa o arquivo preso
        }

        public static void Zip_Extract_Tree_RoundTrip()
        {
            string d = T.TempDir();
            byte[] big = IoBytes(2 * 1024 * 1024 + 77, 3), small = Encoding.UTF8.GetBytes("olá");
            string zip = ZpMake(d, "pacote.zip", ZpE("ação/ç ã.txt", small), ZpE("ação/funda/grande.bin", big), ZpE("zero.dat", new byte[0]), ZpE("vazia/", null));
            string outDir = Path.Combine(d, "pacote");
            ZipLocation z = ZipLocation.Open(zip);
            int blocks = BlockPool.Outstanding;
            Job job = JobRunToEnd(ZpExtract(z, FsLocation.Instance, outDir, ConflictPolicy.AskAtEnd));
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(0, p.Errors + p.Conflicts, "sem erros: " + string.Join("; ", job.PendingErrors.Select(x => x.Message)));
            T.Eq(3, p.Copied, "arquivos extraídos");
            T.Eq(@"ação\|ação\funda\|ação\funda\grande.bin|ação\ç ã.txt|vazia\|zero.dat", JobNames(FsLocation.Instance, outDir), "a árvore, sem temporário");
            T.True(IoSame(big, File.ReadAllBytes(Path.Combine(outDir, "ação", "funda", "grande.bin"))), "conteúdo do arquivo grande");
            T.True(IoSame(small, File.ReadAllBytes(Path.Combine(outDir, "ação", "ç ã.txt"))), "conteúdo do arquivo com acento");
            T.Eq(0L, new FileInfo(Path.Combine(outDir, "zero.dat")).Length, "arquivo de 0 bytes");
            T.Eq(ZpTime, File.GetLastWriteTimeUtc(Path.Combine(outDir, "zero.dat")), "a data do ZIP vai para o arquivo");
            T.Eq("pacote.zip → " + PathUtil.Name(d) + @"\pacote", job.Title, "título");
            T.Eq("extrair 3 itens", job.Journal.Title, "título do diário");
            T.Eq(blocks, BlockPool.Outstanding, "nenhum bloco ficou alugado");
            using (new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }   // o ZIP foi fechado no fim da passada
        }

        public static void Zip_Extract_ManySmallFiles_AllCorrect()
        {
            string d = T.TempDir();
            var entries = new List<KeyValuePair<string, byte[]>>();
            for (int i = 0; i < 300; i++) entries.Add(ZpE("p" + (i % 7) + "/f" + i + ".bin", IoBytes(100 + i * 13, i)));
            string zip = ZpMake(d, "muitos.zip", entries.ToArray());
            var m = new MemLocation();
            m.AddDir(@"C:\out");
            m.SetKind(@"C:\", DeviceKind.Shared);   // com o ZIP num SSD, os pequenos saem em paralelo
            ZipLocation z = ZipLocation.Open(zip);
            Job job = JobRunToEnd(ZpExtract(z, m, @"C:\out", ConflictPolicy.AskAtEnd));
            T.Eq(0, job.Snapshot().Errors, "sem erros: " + string.Join("; ", job.PendingErrors.Select(x => x.Message)));
            T.Eq(300, job.Snapshot().Copied, "todos extraídos");
            foreach (KeyValuePair<string, byte[]> e in entries)
                T.True(IoSame(e.Value, m.Read(@"C:\out\" + e.Key.Replace('/', '\\'))), "conteúdo de " + e.Key);
            using (new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }

        public static void Zip_Extract_Conflict_AskedLikeACopy()
        {
            string d = T.TempDir();
            byte[] novo = IoBytes(500, 1), velho = IoBytes(300, 2), outro = IoBytes(50, 3);
            string zip = ZpMake(d, "z.zip", ZpE("a.txt", novo), ZpE("b.txt", outro));
            var m = new MemLocation();
            m.AddFile(@"C:\out\a.txt", velho, JobTime);
            ZipLocation z = ZipLocation.Open(zip);
            var job = new Job(ZpExtract(z, m, @"C:\out", ConflictPolicy.AskAtEnd));
            JobFinish(JobStart(job));
            T.Eq(1, job.Snapshot().Conflicts, "um conflito, como numa cópia");
            Conflict c = job.PendingConflicts[0];
            T.Eq(@"C:\out\a.txt", c.DestPath, "o destino em conflito");
            T.Eq(500L, c.Source.Size, "o item do ZIP, com o tamanho dele");
            T.True(IoSame(velho, m.Read(@"C:\out\a.txt")), "o existente fica até a decisão");
            T.True(IoSame(outro, m.Read(@"C:\out\b.txt")), "o que não tinha conflito saiu");

            job.Resolve(job.PendingConflicts, ConflictChoice.KeepBoth);
            JobFinish(JobStart(job));
            T.Eq(0, job.Snapshot().Conflicts + job.Snapshot().Errors, "resolvido: " + string.Join("; ", job.PendingErrors.Select(x => x.Message)));
            T.True(IoSame(velho, m.Read(@"C:\out\a.txt")), "manter os dois: o antigo fica");
            T.True(IoSame(novo, m.Read(@"C:\out\a (2).txt")), "e o do ZIP entra ao lado (o ZIP foi reaberto na segunda passada)");
        }

        public static void Zip_Extract_ReplacePolicy_ReplacesAndUndoRestores()
        {
            string d = T.TempDir();
            byte[] novo = IoBytes(500, 1), velho = IoBytes(300, 2);
            string zip = ZpMake(d, "z.zip", ZpE("a.txt", novo));
            var m = new MemLocation();
            m.AddFile(@"C:\out\a.txt", velho, JobTime);
            Job job = JobRunToEnd(ZpExtract(ZipLocation.Open(zip), m, @"C:\out", ConflictPolicy.Replace));
            T.True(IoSame(novo, m.Read(@"C:\out\a.txt")), "substituído");
            var s = new UndoStack();
            s.Push(job.Journal);
            var q = new CopyQueue();
            UnUndo(s, q, false);
            UnIdle(q);
            T.True(IoSame(velho, m.Read(@"C:\out\a.txt")), "desfazer devolve o antigo");
        }

        public static void Zip_Extract_ZipSlip_RefusedBeforeAnything()
        {
            string d = T.TempDir();
            string[] bad = { "../fora.txt", "ok/../../fora.txt", @"..\fora.txt", "/abs.txt", "C:/x.txt", "c:x.txt", "//srv/p/x.txt", "a.txt:fluxo", "a?.txt", "CON" };
            for (int i = 0; i < bad.Length; i++)
            {
                string zip = ZpMake(d, "ruim" + i + ".zip", ZpE("bom.txt", IoBytes(10, 1)), ZpE(bad[i], IoBytes(10, 2)));
                string why = ZpRefusal(zip);
                T.True(why != null, "recusado: " + bad[i]);
                T.True(why.StartsWith("ZIP recusado, nada foi extraído"), "mensagem de " + bad[i] + ": " + why);
            }
            T.Eq(bad.Length, Directory.GetFileSystemEntries(d).Length, "nada foi criado ao lado dos ZIPs");
            T.True(!File.Exists(Path.Combine(Path.GetDirectoryName(d), "fora.txt")), "nada escapou para a pasta de cima");
        }

        public static void Zip_Extract_DuplicateNames_Refused()
        {
            string d = T.TempDir();
            string why = ZpRefusal(ZpMake(d, "dup.zip", ZpE("A.txt", IoBytes(10, 1)), ZpE("a.txt", IoBytes(10, 2))));
            T.True(why != null && why.Contains("mais de uma vez"), "mesmo nome com outra caixa: " + why);
            why = ZpRefusal(ZpMake(d, "dup2.zip", ZpE("a", IoBytes(10, 1)), ZpE("a/b.txt", IoBytes(10, 2))));
            T.True(why != null && why.Contains("mais de uma vez"), "arquivo e pasta com o mesmo nome: " + why);
        }

        public static void Zip_Extract_Bomb_RefusedByDeclaredSize()
        {
            string d = T.TempDir();
            string zip = ZpMake(d, "bomba.zip", ZpE("a.bin", new byte[1000]), ZpE("b.bin", new byte[1000]));
            ZpPatchCentral(zip, 1, 24, BitConverter.GetBytes(0xF0000000u), false);   // b.bin passa a declarar 3,75 GB
            string why = ZpRefusal(zip);
            T.True(why != null && why.Contains("encher o disco") && why.Contains("GB"), "recusado com os números: " + why);
        }

        public static void Zip_Extract_MoreDataThanDeclared_StopsAndLeavesNoFile()
        {
            string d = T.TempDir();
            string zip = ZpMake(d, "mente.zip", ZpE("a.bin", IoBytes(5000, 1)), ZpE("ok.bin", IoBytes(100, 2)));
            ZpPatchCentral(zip, 0, 24, BitConverter.GetBytes(10u), false);   // declara 10 bytes e traz 5000
            string outDir = Path.Combine(d, "o");
            ZipLocation z = ZipLocation.Open(zip);
            T.Eq(110, z.TotalBytes, "o limite de expansão viu o declarado");
            Job job = JobRunToEnd(ZpExtract(z, FsLocation.Instance, outDir, ConflictPolicy.AskAtEnd));
            T.Eq(1, job.Snapshot().Errors, "um erro");
            T.Eq(ZipRules.TextEntryTooBig, job.PendingErrors[0].Message, "o motivo");
            T.Eq("ok.bin", JobNames(FsLocation.Instance, outDir), "o arquivo que mentiu não ficou, nem o temporário dele");
        }

        public static void Zip_Extract_Password_Refused()
        {
            string d = T.TempDir();
            string zip = ZpMake(d, "senha.zip", ZpE("a.bin", IoBytes(100, 1)));
            ZpPatchCentral(zip, 0, 8, new byte[] { 1 }, true);   // a marca de entrada cifrada
            T.Eq(ZipRules.TextPassword, ZpRefusal(zip), "protegido por senha");
        }

        public static void Zip_Extract_NotAZip_ClearError()
        {
            string d = T.TempDir();
            string lixo = Path.Combine(d, "lixo.zip"), vazio = Path.Combine(d, "vazio.zip");
            File.WriteAllBytes(lixo, IoBytes(5000, 9));
            File.WriteAllBytes(vazio, new byte[0]);
            T.Eq(ZipRules.TextCorrupt, ZpRefusal(lixo), "bytes quaisquer");
            T.Eq(ZipRules.TextCorrupt, ZpRefusal(vazio), "arquivo vazio");
            string zip = ZpMake(d, "cortado.zip", ZpE("a.bin", IoBytes(3000, 1)));
            byte[] all = File.ReadAllBytes(zip);
            File.WriteAllBytes(zip, all.Take(all.Length - 40).ToArray());
            T.Eq(ZipRules.TextCorrupt, ZpRefusal(zip), "ZIP cortado no fim");
            T.Throws<FileNotFoundException>(() => ZipLocation.Open(Path.Combine(d, "não existe.zip")), "arquivo que não existe não é ZIP recusado");
        }

        public static void Zip_Extract_CorruptData_ErrorAndNoFile()
        {
            string d = T.TempDir();
            string zip = ZpMake(d, "estragado.zip", ZpE("a.bin", IoBytes(4000, 1)), ZpE("ok.bin", IoBytes(100, 2)));
            byte[] all = File.ReadAllBytes(zip);
            all[30 + "a.bin".Length + 2000] ^= 0x55;   // um byte no meio dos dados da primeira entrada
            File.WriteAllBytes(zip, all);
            string outDir = Path.Combine(d, "o");
            Job job = JobRunToEnd(ZpExtract(ZipLocation.Open(zip), FsLocation.Instance, outDir, ConflictPolicy.AskAtEnd));
            T.Eq(1, job.Snapshot().Errors, "um erro");
            T.Eq(ZipRules.TextEntryCorrupt, job.PendingErrors[0].Message, "o motivo");
            T.Eq("ok.bin", JobNames(FsLocation.Instance, outDir), "o arquivo estragado não ficou, nem o temporário dele");
        }

        public static void Zip_Extract_ZipChangedAfterOpen_Error()
        {
            string d = T.TempDir();
            string zip = ZpMake(d, "z.zip", ZpE("a.bin", IoBytes(100, 1)));
            ZipLocation z = ZipLocation.Open(zip);
            File.Delete(zip);
            ZpMake(d, "z.zip", ZpE("a.bin", IoBytes(100, 1)), ZpE("b.bin", IoBytes(100, 2)));
            var m = new MemLocation();
            m.AddDir(@"C:\out");
            Job job = JobRunToEnd(ZpExtract(z, m, @"C:\out", ConflictPolicy.AskAtEnd));
            T.Eq(1, job.Snapshot().Errors, "um erro");
            T.Eq(ZipRules.TextChanged, job.PendingErrors[0].Message, "o motivo");
            T.True(m.Stat(@"C:\out\a.bin") == null, "nada saiu de um ZIP que não é mais o conferido");
        }

        public static void Zip_Extract_Cancel_KeepsWhatCameOut_UndoRemovesIt()
        {
            string d = T.TempDir();
            var entries = new List<KeyValuePair<string, byte[]>>();
            for (int i = 0; i < 6; i++) entries.Add(ZpE("p/f" + i + ".bin", IoBytes(1000, i)));
            string zip = ZpMake(d, "z.zip", entries.ToArray());
            var m = new MemLocation();
            m.AddDir(@"C:\out");
            m.SetKind(@"C:\", DeviceKind.Exclusive);   // um arquivo por vez: o cancelamento chega num ponto certo
            var dst = new JobProbe(m);
            Job job = null;
            int opened = 0;
            dst.BeforeOpenWrite = delegate { if (++opened == 3) job.Cancel(); };
            job = new Job(ZpExtract(ZipLocation.Open(zip), dst, @"C:\out", ConflictPolicy.AskAtEnd));
            JobFinish(JobStart(job));
            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled");
            T.Eq(@"p\|p\f0.bin|p\f1.bin", JobNames(m, @"C:\out"), "os dois que já tinham saído ficam, sem temporário");
            T.Eq(3, job.Journal.Count, "a pasta e os dois arquivos no diário");
            using (new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }   // cancelado também fecha o ZIP

            var s = new UndoStack();
            s.Push(job.Journal);
            var q = new CopyQueue();
            UnUndo(s, q, false);
            UnIdle(q);
            T.Eq("", JobNames(m, @"C:\out"), "remover o que já saiu: o desfazer do próprio diário limpa tudo");
        }

        public static void Zip_Extract_AccessDenied_NotOfferedToAdmin()
        {
            string d = T.TempDir();
            string zip = ZpMake(d, "z.zip", ZpE("a.bin", IoBytes(100, 1)));
            var m = new MemLocation();
            m.AddDir(@"C:\out");
            var dst = new JobProbe(m);
            dst.BeforeOpenWrite = delegate { throw new UnauthorizedAccessException("negado"); };
            Job job = JobRunToEnd(ZpExtract(ZipLocation.Open(zip), dst, @"C:\out", ConflictPolicy.AskAtEnd));
            T.Eq(1, job.Snapshot().Errors, "um erro");
            T.True(!job.PendingErrors[0].AccessDenied, "a cópia elevada não sabe ler de dentro de um ZIP: o erro não é marcado para ela");
            T.Eq(0, ElevatedRetry.Pick(job.PendingErrors).Count, "nada a repetir como administrador");
        }

        // Mais de 65.535 entradas: o diretório central vem no formato ZIP64, que o leitor próprio também precisa entender.
        public static void Zip_Directory_Zip64_ManyEntries()
        {
            string d = T.TempDir();
            string zip = Path.Combine(d, "muitas.zip");
            const int n = 66000;
            using (var fs = new FileStream(zip, FileMode.CreateNew))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Create))
                for (int i = 0; i < n; i++) za.CreateEntry("f" + i);
            ZipLocation z = ZipLocation.Open(zip);
            T.Eq(n, z.FileCount, "todas as entradas");
            T.Eq(0, z.TotalBytes, "todas vazias");
            T.True(z.Stat(zip + @"\f65999") != null, "a última");
        }

        // Um ZIP feito aqui é lido por quem não é este programa (o ZipFile do .NET), e o contrário.
        public static void Zip_Interop_WithDotNetZipFile()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "src"), viaNet = Path.Combine(d, "net"), back = Path.Combine(d, "volta");
            Directory.CreateDirectory(Path.Combine(src, "sub"));
            byte[] a = IoBytes(70000, 1), b = Encoding.UTF8.GetBytes("ç");
            File.WriteAllBytes(Path.Combine(src, "a.bin"), a);
            File.WriteAllBytes(Path.Combine(src, "sub", "é.txt"), b);
            JobRunToEnd(ZpCompress(FsLocation.Instance, FsLocation.Instance, d, "meu.zip", src));
            ZipFile.ExtractToDirectory(Path.Combine(d, "meu.zip"), viaNet);
            T.True(IoSame(a, File.ReadAllBytes(Path.Combine(viaNet, "src", "a.bin"))), "o .NET lê o ZIP daqui");
            T.True(IoSame(b, File.ReadAllBytes(Path.Combine(viaNet, "src", "sub", "é.txt"))), "com o nome acentuado");

            ZipFile.CreateFromDirectory(src, Path.Combine(d, "dele.zip"), CompressionLevel.Optimal, true);
            Job job = JobRunToEnd(ZpExtract(ZipLocation.Open(Path.Combine(d, "dele.zip")), FsLocation.Instance, back, ConflictPolicy.AskAtEnd));
            T.Eq(0, job.Snapshot().Errors, "sem erros: " + string.Join("; ", job.PendingErrors.Select(x => x.Message)));
            T.True(IoSame(a, File.ReadAllBytes(Path.Combine(back, "src", "a.bin"))), "e aqui se lê o ZIP do .NET (compactado de verdade)");
            T.True(IoSame(b, File.ReadAllBytes(Path.Combine(back, "src", "sub", "é.txt"))), "com o nome acentuado");
        }
    }
}
