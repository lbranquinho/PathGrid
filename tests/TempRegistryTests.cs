using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // ---- temporários órfãos ----
        const string RegGuid = "0123456789abcdef0123456789abcdef";

        static string[] RegFiles(string reg)
        {
            return Directory.Exists(reg) ? Directory.GetFiles(reg, "*.lst") : new string[0];
        }

        // Um gravador aberto e largado sem Commit nem Abort, como num processo que morreu. Devolve o temporário.
        static string RegCrashedWriter(string final, int bytes)
        {
            IWriter w = FsLocation.Instance.OpenWrite(final, bytes);
            IoPut(w, IoBytes(bytes, 3));
            string temp = w.TempPath;
            w.Dispose();
            return temp;
        }

        public static void TempReg_DeadOwner_OrphanDeleted_UserFilesStay()
        {
            string reg = T.TempDir(), d = T.TempDir();
            try
            {
                TempRegistry.Enable(reg);
                string temp = RegCrashedWriter(Path.Combine(d, "filme.mkv"), 5000);
                T.True(File.Exists(temp), "a sobra está no disco");
                T.Eq(1, RegFiles(reg).Length, "uma anotação");
                // o que é do dono e fica na mesma pasta: nome antigo de temporário, um nome com a forma atual que ninguém
                // anotou, e um arquivo comum
                string oldStyle = Path.Combine(d, "foto.jpg" + Tuning.TempSuffix);
                string lookalike = Path.Combine(d, "foto.jpg.~pg-" + RegGuid + ".tmp");
                string plain = Path.Combine(d, "notas.txt");
                foreach (string f in new[] { oldStyle, lookalike, plain }) File.WriteAllText(f, "do dono");

                TempRegistry.Enable(reg);   // o processo "morreu": outro abre, com a mesma pasta de anotações
                OrphanCleanup r = TempRegistry.CleanOrphans();
                T.Eq(1, r.Deleted, "um apagado");
                T.Eq(0, r.Kept + r.Refused, "nada mais");
                T.True(!File.Exists(temp), "a sobra saiu");
                T.True(File.Exists(oldStyle) && File.Exists(lookalike) && File.Exists(plain), "os arquivos do dono ficam");
                T.Eq(0, RegFiles(reg).Length, "a anotação do processo morto saiu");
                T.Eq(0, TempRegistry.CleanOrphans().Deleted, "de novo: nada a fazer");
            }
            finally { TempRegistry.Close(); }
        }

        public static void TempReg_ReadOnlyOrphan_Deleted()
        {
            string reg = T.TempDir(), d = T.TempDir();
            try
            {
                TempRegistry.Enable(reg);
                string temp = RegCrashedWriter(Path.Combine(d, "a.bin"), 100);
                File.SetAttributes(temp, FileAttributes.ReadOnly);   // a queda veio depois de os atributos da origem serem aplicados
                TempRegistry.Enable(reg);
                T.Eq(1, TempRegistry.CleanOrphans().Deleted, "apagado mesmo somente leitura");
                T.True(!File.Exists(temp), "saiu");
            }
            finally { TempRegistry.Close(); }
        }

        public static void TempReg_LiveOwner_NothingTouched()
        {
            string reg = T.TempDir(), d = T.TempDir();
            try
            {
                TempRegistry.Enable(reg);
                // este processo, com uma cópia no meio
                IWriter w = FsLocation.Instance.OpenWrite(Path.Combine(d, "a.bin"), 100);
                IoPut(w, IoBytes(100, 1));
                OrphanCleanup r = TempRegistry.CleanOrphans();
                T.Eq(0, r.Deleted + r.Kept + r.Refused, "a anotação do próprio processo não é lida");
                T.True(File.Exists(w.TempPath), "o temporário em uso fica");
                w.Abort();
                w.Dispose();

                // outra janela viva: mantém o arquivo de anotações aberto, e o temporário dela está fechado no momento
                string other = Path.Combine(d, "b.bin.~pg-" + RegGuid + ".tmp");
                File.WriteAllBytes(other, IoBytes(10, 2));
                string lst = Path.Combine(reg, "outra.lst");
                using (var held = new FileStream(lst, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    byte[] line = new UTF8Encoding(false).GetBytes("+" + other + "\r\n");
                    held.Write(line, 0, line.Length);
                    held.Flush();
                    T.Eq(0, TempRegistry.CleanOrphans().Deleted, "com a dona viva, nada é apagado");
                    T.True(File.Exists(other), "o temporário da outra janela fica");
                }
                T.Eq(1, TempRegistry.CleanOrphans().Deleted, "a dona saiu sem limpar: agora sim");
                T.True(!File.Exists(other) && !File.Exists(lst), "temporário e anotação saíram");
            }
            finally { TempRegistry.Close(); }
        }

        public static void TempReg_FinishedCopies_LeaveNoNote()
        {
            string reg = T.TempDir(), d = T.TempDir();
            try
            {
                TempRegistry.Enable(reg);
                IoWriteFile(Path.Combine(d, "a.bin"), IoBytes(300, 1), 300, IoSource(ItemFlags.None), false);
                IWriter w = FsLocation.Instance.OpenWrite(Path.Combine(d, "b.bin"), 10);
                w.Abort();
                w.Dispose();
                T.Eq(1, RegFiles(reg).Length, "o arquivo do processo existe enquanto ele roda");
                TempRegistry.Close();
                T.Eq(0, RegFiles(reg).Length, "saída limpa: nenhuma anotação fica");
                T.Eq(1, FsListAll(d).Count, "só o arquivo copiado");
            }
            finally { TempRegistry.Close(); }
        }

        // Linhas que não são um temporário anotado por um gravador: nada é tocado.
        public static void TempReg_BadLines_NeverDeleteAnything()
        {
            string reg = T.TempDir(), d = T.TempDir();
            try
            {
                string user = Path.Combine(d, "tese.docx");
                string oldStyle = Path.Combine(d, "foto.jpg" + Tuning.TempSuffix);
                string cancelled = Path.Combine(d, "c.bin.~pg-" + RegGuid + ".tmp");   // o nome já existia: anotação desfeita
                string cut = Path.Combine(d, "d.bin.~pg-" + RegGuid + ".tmp");         // linha cortada pela queda
                string folder = Path.Combine(d, "e.~pg-" + RegGuid + ".tmp");          // uma pasta com nome de temporário
                foreach (string f in new[] { user, oldStyle, cancelled, cut }) File.WriteAllText(f, "do dono");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "dentro.txt"), "do dono");
                string text = "+" + user + "\r\n+" + oldStyle + "\r\n+" + cancelled + "\r\n-" + cancelled + "\r\n+" + folder
                    + "\r\n+relativo.~pg-" + RegGuid + ".tmp\r\n\0\0\0\0\r\n+" + cut;   // sem fim de linha
                File.WriteAllText(Path.Combine(reg, "morto.lst"), text, new UTF8Encoding(false));
                TempRegistry.Enable(reg);
                OrphanCleanup r = TempRegistry.CleanOrphans();
                T.Eq(0, r.Deleted, "nada apagado");
                T.Eq(0, r.Kept, "nada guardado");
                T.Eq(4, r.Refused, "recusadas: arquivo comum, nome antigo, pasta e caminho relativo (o lixo nem é lido)");
                foreach (string f in new[] { user, oldStyle, cancelled, cut }) T.True(File.Exists(f), "fica: " + f);
                T.True(File.Exists(Path.Combine(folder, "dentro.txt")), "a pasta fica");
                T.Eq(0, RegFiles(reg).Length, "a anotação sai");
            }
            finally { TempRegistry.Close(); }
        }

        public static void TempReg_DriveAway_NoteKeptForNextStart()
        {
            string free = null;
            var used = new HashSet<char>();
            foreach (DriveInfo di in DriveInfo.GetDrives()) used.Add(char.ToUpperInvariant(di.Name[0]));
            for (char c = 'Z'; c >= 'D' && free == null; c--) if (!used.Contains(c)) free = c + @":\";
            if (free == null) { Console.WriteLine("SKIP sem letra de unidade livre"); return; }
            string reg = T.TempDir(), d = T.TempDir();
            try
            {
                string away = free + @"fotos\a.bin.~pg-" + RegGuid + ".tmp";
                string gone = Path.Combine(d, @"saiu\b.bin.~pg-" + RegGuid + ".tmp");   // pasta apagada, unidade presente
                string lst = Path.Combine(reg, "morto.lst");
                File.WriteAllText(lst, "+" + away + "\r\n+" + gone + "\r\n", new UTF8Encoding(false));
                TempRegistry.Enable(reg);
                OrphanCleanup r = TempRegistry.CleanOrphans();
                T.Eq(0, r.Deleted, "nada apagado");
                T.Eq(1, r.Kept, "a da unidade ausente fica");
                // o que sobrou foi para um arquivo novo (o antigo nunca é truncado), com a data do antigo
                T.True(!File.Exists(lst), "o registro antigo saiu");
                T.Eq(1, RegFiles(reg).Length, "um registro");
                lst = RegFiles(reg)[0];
                T.Eq("+" + away + "\r\n", File.ReadAllText(lst), "só ela continua anotada");
                DateTime stamp = File.GetLastWriteTimeUtc(lst);
                r = TempRegistry.CleanOrphans();
                T.Eq(1, r.Kept, "de novo: continua guardada");
                T.Eq(lst, RegFiles(reg)[0], "sem mudança, o arquivo não é refeito");
                T.Eq(stamp, File.GetLastWriteTimeUtc(lst), "nem a data dele muda (é ela que conta o prazo)");
                File.SetLastWriteTimeUtc(lst, DateTime.UtcNow.AddDays(-Tuning.TempRegistryKeepDays - 1));
                r = TempRegistry.CleanOrphans();
                T.Eq(0, r.Kept, "passado o prazo, é abandonada");
                T.Eq(0, RegFiles(reg).Length, "e a anotação sai");
            }
            finally { TempRegistry.Close(); }
        }

        // O arquivo de anotações não cresce sem limite, e anotar custa pouco por arquivo copiado.
        public static void TempReg_ManyFiles_FileStaysSmall()
        {
            string reg = T.TempDir();
            try
            {
                TempRegistry.Enable(reg);
                const int n = 30000;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < n; i++)
                {
                    string temp = @"C:\uma\pasta\de\destino\com\nome\comprido\arquivo-" + i + ".bin.~pg-" + RegGuid + ".tmp";
                    TempRegistry.Opening(temp);
                    TempRegistry.Finished(temp, false);
                }
                sw.Stop();
                long size = new FileInfo(RegFiles(reg)[0]).Length;
                Console.WriteLine("  anotar " + n + " temporários: " + sw.ElapsedMilliseconds + " ms, arquivo com " + size + " bytes");
                T.True(size <= Tuning.TempRegistryMaxBytes + 1024, "o arquivo é refeito ao passar do limite: " + size);
                T.True(sw.ElapsedMilliseconds < 3000, "anotar não pesa na cópia: " + sw.ElapsedMilliseconds + " ms");
                TempRegistry.Close();
                T.Eq(0, RegFiles(reg).Length, "saída limpa");
            }
            finally { TempRegistry.Close(); }
        }

        // Acima do limite o registro passa para um arquivo novo, só com os abertos e os que ficaram; o antigo não é truncado.
        public static void TempReg_OverLimit_NewFileThenOldGoes()
        {
            string reg = T.TempDir();
            try
            {
                TempRegistry.Enable(reg);
                string open = @"C:\dst\aberto.bin.~pg-" + RegGuid + ".tmp", left = @"C:\dst\ficou.bin.~pg-" + RegGuid + ".tmp";
                TempRegistry.Opening(open);
                TempRegistry.Opening(left);
                TempRegistry.Finished(left, true);
                string first = RegFiles(reg)[0];
                string last = null;
                for (int i = 0; RegFiles(reg)[0] == first; i++)
                {
                    T.True(i < 100000, "o registro nunca foi trocado");
                    last = @"C:\uma\pasta\de\destino\com\nome\comprido\arquivo-" + i + ".bin.~pg-" + RegGuid + ".tmp";
                    TempRegistry.Opening(last);
                    T.Eq(1, RegFiles(reg).Length, "nunca dois registros à vista depois da troca, nem nenhum");
                    TempRegistry.Finished(last, false);
                }
                T.True(!File.Exists(first), "o antigo saiu");
                string now = RegFiles(reg)[0];
                // o dono mantém o arquivo aberto, deixando ler
                string text;
                using (var fs = new FileStream(now, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, new UTF8Encoding(false))) text = sr.ReadToEnd();
                var lines = new List<string>(text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries));
                lines.Sort(StringComparer.Ordinal);
                var want = new List<string> { "+" + open, "+" + left, "+" + last };
                want.Sort(StringComparer.Ordinal);
                T.Eq(string.Join("|", want), string.Join("|", lines), "só o aberto, o que ficou e o que acabou de entrar");
            }
            finally { TempRegistry.Close(); }
        }

        // Um registro grande demais não é lido nem usado para apagar nada.
        public static void TempReg_HugeFile_IgnoredAndKept()
        {
            string reg = T.TempDir(), d = T.TempDir();
            try
            {
                string temp = Path.Combine(d, "a.bin.~pg-" + RegGuid + ".tmp");
                File.WriteAllText(temp, "sobra");
                string lst = Path.Combine(reg, "enorme.lst");
                using (var fs = new FileStream(lst, FileMode.CreateNew, FileAccess.Write))
                {
                    byte[] line = new UTF8Encoding(false).GetBytes("+" + temp + "\r\n");
                    fs.Write(line, 0, line.Length);
                    fs.SetLength(Tuning.TempRegistryReadMaxBytes + 1);
                }
                TempRegistry.Enable(reg);
                OrphanCleanup r = TempRegistry.CleanOrphans();
                T.Eq(0, r.Deleted, "nada apagado");
                T.Eq(1, r.Refused, "o registro conta como recusado");
                T.True(File.Exists(temp) && File.Exists(lst), "o arquivo anotado e o registro ficam");
                // no limite exato, vale
                using (var fs = new FileStream(lst, FileMode.Open, FileAccess.Write)) fs.SetLength(Tuning.TempRegistryReadMaxBytes);
                T.Eq(1, TempRegistry.CleanOrphans().Deleted, "dentro do limite o registro é lido");
                T.True(!File.Exists(temp) && !File.Exists(lst), "sobra e registro saíram");
            }
            finally { TempRegistry.Close(); }
        }

        // ---- duas janelas gravando o mesmo destino ----

        // Outra janela termina a cópia dela no mesmo destino enquanto esta ainda grava: a troca final não apaga o arquivo dela.
        public static void Transfer_Replace_DestinationChangedMeanwhile_NothingReplaced()
        {
            byte[] mine = IoBytes(3000, 1), old = IoBytes(1000, 2), theirs = IoBytes(2000, 3);
            MemLocation m = TrMemWithOld(mine, old);
            var s = new SpyLocation(m);
            Item seen = m.Stat(TrDst);
            s.BeforeClose = () => m.AddFile(TrDst, theirs, TrModified);
            Journal j = TrJournal(s);
            T.Throws<DestinationChangedException>(() => Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, true, false, false,
                new PauseGate(), CancellationToken.None, null, j, false, null, null, null, seen), "a troca é recusada");
            T.True(IoSame(theirs, m.Read(TrDst)), "o arquivo da outra janela fica inteiro");
            T.Eq("a.bin", TrFolder(m), "sem temporário");
            T.Eq(0, s.Count("recycle"), "nada foi para a Lixeira");
            T.Eq(0, j.Count, "nada no diário");

            // o mesmo arquivo de antes continua lá: substitui normalmente
            m = TrMemWithOld(mine, old);
            s = new SpyLocation(m);
            Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, true, false, false,
                new PauseGate(), CancellationToken.None, null, null, false, null, null, null, m.Stat(TrDst));
            T.True(IoSame(mine, m.Read(TrDst)), "sem mudança no destino, a substituição acontece");
        }

        // O destino estava livre e outra janela criou o arquivo enquanto esta gravava: quem chega depois falha à vista.
        public static void Transfer_Create_DestinationAppearedMeanwhile_Refused()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "origem.bin"), dst = Path.Combine(d, "dst", "a.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            byte[] mine = IoBytes(5000, 1), theirs = IoBytes(4000, 2);
            File.WriteAllBytes(src, mine);
            FsLocation fs = FsLocation.Instance;
            T.Throws<IOException>(() => Transfer.CopyFile(fs, fs.Stat(src), fs, dst, false, false, false, new PauseGate(),
                CancellationToken.None, null, null, false, null,
                delegate(string final, string temp, string id) { if (id != null) File.WriteAllBytes(dst, theirs); }),
                "o destino apareceu: a cópia falha");
            T.True(IoSame(theirs, File.ReadAllBytes(dst)), "o arquivo da outra janela fica inteiro");
            T.Eq(1, FsListAll(Path.GetDirectoryName(dst)).Count, "sem temporário");
        }

        // No trabalho: o item vira conflito, com o arquivo que está lá agora, em vez de substituir o que ninguém viu.
        public static void Job_Replace_DestinationChangedByAnotherWindow_BecomesConflict()
        {
            byte[] mine = IoBytes(3000, 1), old = IoBytes(1000, 2), theirs = IoBytes(2000, 3);
            MemLocation m = TrMemWithOld(mine, old);
            var s = new SpyLocation(m);
            s.BeforeClose = () => m.AddFile(TrDst, theirs, TrModified.AddHours(1));
            JobSpec spec = JobCopy(s, s, TrDstDir, TrSrc);
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.Eq(0, job.PendingErrors.Count, "sem erro: " + JobErrorsText(job));
            IList<Conflict> c = job.PendingConflicts;
            T.Eq(1, c.Count, "um conflito");
            T.Eq(theirs.Length, c[0].Existing.Size, "com o arquivo que está no destino agora");
            T.True(IoSame(theirs, m.Read(TrDst)), "o arquivo da outra janela fica inteiro");
            T.Eq("a.bin", TrFolder(m), "sem temporário");
            T.Eq(0, s.Count("recycle"), "nada foi para a Lixeira");
            T.Eq(0L, job.Snapshot().Copied, "nada contado como copiado");
        }

        internal const string TwoWritersArg = "--gravar-junto";
        const int TwoWritersSize = 3 * 1024 * 1024;
        const int TwoWritersRounds = 40;

        // Grava o destino várias vezes, substituindo, com o arquivo inteiro de um byte só. Devolve quantas trocas deram
        // certo; as que falham, falham com exceção (à vista) e sem deixar temporário.
        static int TwoWritersLoop(string dst, byte fill, int rounds, out int failed)
        {
            var data = new byte[TwoWritersSize];
            for (int i = 0; i < data.Length; i++) data[i] = fill;
            int ok = 0;
            failed = 0;
            for (int r = 0; r < rounds; r++)
            {
                IWriter w = null;
                try
                {
                    w = FsLocation.Instance.OpenWrite(dst, data.Length);
                    IoPut(w, data);
                    w.Commit(IoSource(ItemFlags.None), true);
                    ok++;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                    failed++;
                    if (w != null) w.Abort();
                }
                finally { if (w != null) w.Dispose(); }
            }
            return ok;
        }

        // Inteiro de um lado ou inteiro do outro: devolve o byte, ou -1 se o arquivo está misturado ou cortado.
        static int TwoWritersWhole(byte[] data)
        {
            if (data.Length != TwoWritersSize) return -1;
            for (int i = 1; i < data.Length; i++) if (data[i] != data[0]) return -1;
            return data[0];
        }

        internal static int TwoWritersChild(string[] args)
        {
            string dst = args[1], go = args[2];
            for (int i = 0; i < 1000 && !File.Exists(go); i++) Thread.Sleep(10);
            int failed;
            int ok = TwoWritersLoop(dst, 0xBB, TwoWritersRounds, out failed);
            return ok + failed == TwoWritersRounds && ok > 0 ? 0 : 3;
        }

        // Dois processos de verdade gravando o mesmo arquivo de destino ao mesmo tempo, sem se conhecerem.
        public static void Io_TwoProcesses_SameDestination_FileAlwaysWhole()
        {
            string d = T.TempDir();
            string dst = Path.Combine(d, "a.bin"), go = Path.Combine(d, "..", Path.GetFileName(d) + ".go");
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            var psi = new ProcessStartInfo(exe, TwoWritersArg + " \"" + dst + "\" \"" + go + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            try
            {
                using (Process child = Process.Start(psi))
                {
                    int torn = 0, seenWhole = 0;
                    bool stop = false;
                    // um leitor, como o dono abrindo o arquivo no meio da disputa: nunca vê um arquivo pela metade
                    var reader = new Thread(delegate()
                    {
                        while (!stop)
                        {
                            try
                            {
                                byte[] now = File.ReadAllBytes(dst);
                                if (TwoWritersWhole(now) < 0) torn++; else seenWhole++;
                            }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    });
                    reader.Start();
                    File.WriteAllText(go, "");
                    int failed;
                    int ok = TwoWritersLoop(dst, 0xAA, TwoWritersRounds, out failed);
                    bool ended = child.WaitForExit(60000);
                    stop = true;
                    reader.Join();
                    T.True(ended, "o outro processo terminou");
                    T.Eq(0, child.ExitCode, "o outro processo gravou e não teve falha escondida");
                    Console.WriteLine("  este processo: " + ok + " trocas, " + failed + " recusadas à vista; leituras inteiras: " + seenWhole);
                    T.True(ok > 0, "este processo conseguiu gravar");
                    T.Eq(0, torn, "nenhuma leitura viu arquivo misturado ou cortado");
                    int whole = TwoWritersWhole(File.ReadAllBytes(dst));
                    T.True(whole == 0xAA || whole == 0xBB, "no fim, o arquivo é inteiro de um dos dois");
                    T.Eq(1, FsListAll(d).Count, "nenhum temporário ficou");
                }
            }
            finally
            {
                try { File.Delete(go); } catch (Exception) { }
            }
        }
    }
}
