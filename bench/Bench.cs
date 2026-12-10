using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using PathGrid.Core;

namespace PathGrid.Bench
{
    // Medidor das metas M1, M3 e M4. Monta os conjuntos de arquivos numa pasta de origem nova, copia cada conjunto com o
    // motor do PathGrid (sem interface), com o robocopy /J (só os grandes) e com o motor do Explorer (IFileOperation),
    // três rodadas por concorrente em ordem rotativa, com o destino limpo antes de cada rodada. No fim apaga só as pastas
    // que ele mesmo criou, mesmo quando uma medida falha.
    //   PathGridBench.exe <pastaOrigem> <pastaDestino> [grande|pequenos|todos]
    // Código de saída: 0 tudo medido; 1 alguma rodada falhou ou não conferiu; 2 recusou começar.
    static class Bench
    {
        const long GB = 1024L * 1024 * 1024;
        const long MinFree = 12 * GB;
        const int LargeCount = 4;
        const long LargeSize = GB;
        const int SmallDirs = 100, SmallPerDir = 100, SmallSize = 100 * 1024;
        const int Runs = 3;
        const int SettleMs = 5000;   // depois de limpar o destino: o Windows termina de gravar o que ficou pendente
        const string NE = "PathGrid", Robo = "robocopy /J", Explorer = "Explorer (IFileOperation)";

        static readonly CultureInfo Br = new CultureInfo("pt-BR");
        static volatile bool _stop;

        sealed class Run
        {
            public string Contender;
            public double Seconds;
            public double FirstByteSeconds = -1;   // só o PathGrid
            public long PrivateBytes, WorkingSet;  // só o PathGrid: o processo do medidor logo depois da cópia
            public string Failure;                 // null: rodada válida
        }

        static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (args.Length < 2 || args.Length > 3)
            {
                Console.Error.WriteLine("uso: PathGridBench.exe <pastaOrigem> <pastaDestino> [grande|pequenos|todos]");
                return 2;
            }
            string mode = args.Length == 3 ? args[2].ToLowerInvariant() : "todos";
            if (mode != "grande" && mode != "pequenos" && mode != "todos")
            {
                Console.Error.WriteLine("conjunto desconhecido: " + args[2]);
                return 2;
            }
            string src, dst;
            try
            {
                src = Path.GetFullPath(args[0]).TrimEnd('\\');
                dst = Path.GetFullPath(args[1]).TrimEnd('\\');
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("caminho inválido: " + ex.Message);
                return 2;
            }
            string refuse = Refuse(src, dst);
            if (refuse != null)
            {
                Console.Error.WriteLine("recusado: " + refuse);
                return 2;
            }

            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                // Ctrl+C: termina a rodada atual e apaga as pastas antes de sair.
                e.Cancel = true;
                _stop = true;
            };

            var created = new List<string>();   // na ordem de criação; apagadas na ordem inversa
            bool ok = true;
            try
            {
                Create(Path.GetDirectoryName(src), created);
                Create(src, created);
                Create(Path.GetDirectoryName(dst), created);
                Create(dst, created);
                PrintMachine(src, dst);
                if (mode == "grande" || mode == "todos") ok &= Measure("grande", src, dst, true);
                if (!_stop && (mode == "pequenos" || mode == "todos")) ok &= Measure("pequenos", src, dst, false);
                if (_stop)
                {
                    Console.WriteLine("Interrompido.");
                    ok = false;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("falha: " + ex);
                ok = false;
            }
            finally
            {
                Cleanup(created);
            }
            return ok ? 0 : 1;
        }

        // ---- segurança dos dados ----
        static string Refuse(string src, string dst)
        {
            if (!Path.IsPathRooted(src) || !Path.IsPathRooted(dst) || src.StartsWith(@"\\") || dst.StartsWith(@"\\"))
                return "use pastas em unidades locais (X:\\...).";
            if (Path.GetDirectoryName(src) == null || Path.GetDirectoryName(dst) == null)
                return "a origem e o destino não podem ser a raiz de uma unidade.";
            if (Inside(src, dst) || Inside(dst, src)) return "uma pasta não pode ficar dentro da outra.";
            if (Directory.Exists(src) || File.Exists(src)) return src + " já existe.";
            if (Directory.Exists(dst) || File.Exists(dst)) return dst + " já existe.";
            foreach (string p in new[] { src, dst })
            {
                var drive = new DriveInfo(Path.GetPathRoot(p));
                if (!drive.IsReady) return "a unidade " + drive.Name + " não está pronta.";
                if (drive.AvailableFreeSpace < MinFree)
                    return "a unidade " + drive.Name + " tem " + Gb(drive.AvailableFreeSpace) + " livres; são precisos 12 GB.";
            }
            return null;
        }

        static bool Inside(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
                || a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static void Create(string dir, List<string> created)
        {
            if (Directory.Exists(dir)) return;
            Directory.CreateDirectory(dir);
            created.Add(dir);
        }

        // Só as pastas criadas aqui. A origem e o destino saem com tudo o que há dentro (só o medidor escreve nelas); as
        // pastas acima deles, só se ficaram vazias.
        static void Cleanup(List<string> created)
        {
            for (int i = created.Count - 1; i >= 0; i--)
            {
                string dir = created[i];
                bool parent = false;
                foreach (string other in created)
                    if (other != dir && Inside(other, dir)) parent = true;
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    if (parent)
                    {
                        if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir, false);
                        else Console.Error.WriteLine("ficou (não está vazia): " + dir);
                    }
                    else DeleteTree(dir);
                }
                catch (Exception ex) { Console.Error.WriteLine("não foi possível apagar " + dir + ": " + ex.Message); }
            }
        }

        // O antivírus às vezes segura um arquivo recém-copiado por um instante: tenta de novo algumas vezes.
        static void DeleteTree(string dir)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    return;
                }
                catch (IOException)
                {
                    if (attempt >= 10) throw;
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt >= 10) throw;
                }
                Thread.Sleep(500);
            }
        }

        // ---- conjuntos ----
        static void MakeSet(string name, string dir, bool large)
        {
            Stopwatch clock = Stopwatch.StartNew();
            var rng = new XorShift((ulong)(large ? 0x9E3779B97F4A7C15 : 0xD1B54A32D192ED03));
            Directory.CreateDirectory(dir);
            var buffer = new byte[1024 * 1024];
            if (large)
            {
                for (int i = 0; i < LargeCount; i++)
                {
                    using (var fs = new FileStream(Path.Combine(dir, "grande" + i + ".bin"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                    {
                        for (long left = LargeSize; left > 0; left -= buffer.Length)
                        {
                            rng.Fill(buffer, buffer.Length);
                            fs.Write(buffer, 0, (int)Math.Min(left, buffer.Length));
                        }
                    }
                }
            }
            else
            {
                for (int d = 0; d < SmallDirs; d++)
                {
                    string sub = Path.Combine(dir, "d" + d.ToString("000"));
                    Directory.CreateDirectory(sub);
                    for (int f = 0; f < SmallPerDir; f++)
                    {
                        rng.Fill(buffer, SmallSize);
                        using (var fs = new FileStream(Path.Combine(sub, "f" + f.ToString("000") + ".bin"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096))
                            fs.Write(buffer, 0, SmallSize);
                    }
                }
            }
            Console.WriteLine("Conjunto " + name + " criado em " + Sec(clock.Elapsed.TotalSeconds) + " s.");
        }

        sealed class XorShift
        {
            ulong _s;
            public XorShift(ulong seed) { _s = seed; }

            public unsafe void Fill(byte[] buffer, int count)
            {
                fixed (byte* p = buffer)
                {
                    ulong* q = (ulong*)p;
                    int n = (count + 7) / 8;
                    ulong s = _s;
                    for (int i = 0; i < n; i++)
                    {
                        s ^= s << 13;
                        s ^= s >> 7;
                        s ^= s << 17;
                        q[i] = s;
                    }
                    _s = s;
                }
            }
        }

        // Caminho relativo → tamanho, de todos os arquivos abaixo de dir.
        static Dictionary<string, long> Inventory(string dir)
        {
            var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(dir)) return files;
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                files[f.Substring(dir.Length)] = new FileInfo(f).Length;
            return files;
        }

        // null: o destino é igual à origem em nomes e tamanhos.
        static string Compare(Dictionary<string, long> source, string destDir)
        {
            Dictionary<string, long> dest = Inventory(destDir);
            long bytes = 0;
            foreach (long n in dest.Values) bytes += n;
            long expected = 0;
            foreach (long n in source.Values) expected += n;
            if (dest.Count != source.Count || bytes != expected)
                return "destino com " + dest.Count + " arquivos e " + bytes + " bytes; origem " + source.Count + " e " + expected;
            foreach (KeyValuePair<string, long> f in source)
            {
                long n;
                if (!dest.TryGetValue(f.Key, out n) || n != f.Value) return "arquivo diferente ou ausente: " + f.Key;
            }
            return null;
        }

        // ---- medição ----
        static bool Measure(string name, string src, string dst, bool large)
        {
            string from = Path.Combine(src, name), to = Path.Combine(dst, name);
            Console.WriteLine();
            MakeSet(name, from, large);
            Dictionary<string, long> source = Inventory(from);
            long bytes = 0;
            foreach (long n in source.Values) bytes += n;
            Thread.Sleep(SettleMs);

            if (large && !_stop)
            {
                // Conferência do conteúdo pelo caminho de leitura dos arquivos grandes, fora das rodadas cronometradas.
                Run check = new Run { Contender = NE };
                try
                {
                    RunEngine(from, dst, check, true);
                    if (check.Failure == null) check.Failure = Compare(source, to);
                }
                catch (Exception ex) { check.Failure = ex.GetType().Name + ": " + ex.Message; }
                DeleteTree(to);
                if (check.Failure != null)
                {
                    Console.WriteLine("  conferência do conteúdo (PathGrid com Verify, fora das rodadas): FALHOU: " + check.Failure);
                    DeleteTree(from);
                    return false;
                }
                Console.WriteLine("  conferência do conteúdo (PathGrid com Verify, fora das rodadas): feita, sem erros, em "
                    + Sec(check.Seconds) + " s");
                Thread.Sleep(SettleMs);
            }

            var contenders = large ? new[] { NE, Robo, Explorer } : new[] { NE, Explorer };
            var runs = new List<Run>();
            for (int r = 0; r < Runs && !_stop; r++)
            {
                for (int k = 0; k < contenders.Length && !_stop; k++)
                {
                    string who = contenders[(k + r) % contenders.Length];
                    DeleteTree(to);
                    Thread.Sleep(SettleMs);
                    Run run = new Run { Contender = who };
                    try
                    {
                        if (who == NE) RunEngine(from, dst, run);
                        else if (who == Robo) RunRobocopy(from, to, run);
                        else RunExplorer(from, dst, run);
                        if (run.Failure == null) run.Failure = Compare(source, to);
                    }
                    catch (Exception ex) { run.Failure = ex.GetType().Name + ": " + ex.Message; }
                    runs.Add(run);
                    Console.WriteLine("  rodada " + (r + 1) + ", " + who + ": " + Sec(run.Seconds) + " s"
                        + (run.FirstByteSeconds >= 0 ? ", primeiro byte em " + Ms(run.FirstByteSeconds) + " ms" : "")
                        + (run.Failure != null ? "  INVÁLIDA: " + run.Failure : ""));
                }
            }
            DeleteTree(to);
            DeleteTree(from);
            return PrintTable(name, source.Count, bytes, contenders, runs);
        }

        static void RunEngine(string from, string dstDir, Run run)
        {
            RunEngine(from, dstDir, run, false);
        }

        // verify: o motor relê cada arquivo gravado e compara o resumo com o dos dados lidos da origem.
        static void RunEngine(string from, string dstDir, Run run, bool verify)
        {
            CopyQueue queue = CopyQueue.Instance;
            var spec = new JobSpec
            {
                Kind = JobKind.Copy,
                Source = FsLocation.Instance,
                Dest = FsLocation.Instance,
                SourcePaths = new List<string> { from },
                DestDir = dstDir,
                Policy = ConflictPolicy.AskAtEnd,
                Verify = verify
            };
            Stopwatch clock = Stopwatch.StartNew();
            Job job = queue.Enqueue(spec);
            // M1: o primeiro byte gravado. Consulta sem dormir, para não somar a resolução do relógio do Windows.
            for (;;)
            {
                JobProgress p = job.Snapshot();
                if (p.BytesDone > 0)
                {
                    run.FirstByteSeconds = clock.Elapsed.TotalSeconds;
                    break;
                }
                if (p.State == JobState.Finished || p.State == JobState.Cancelled) break;
                if (clock.Elapsed.TotalSeconds > 60) break;
                Thread.Yield();
            }
            queue.WaitIdle(-1);
            run.Seconds = clock.Elapsed.TotalSeconds;
            JobProgress end = job.Snapshot();
            if (end.State != JobState.Finished) run.Failure = "estado " + end.State;
            else if (end.Errors > 0 || end.Conflicts > 0) run.Failure = end.Errors + " erros, " + end.Conflicts + " conflitos";
            queue.Dismiss(job);
            // A fila ociosa já devolveu os blocos de cópia ao sistema: isto é o que o processo segura depois do trabalho.
            using (Process me = Process.GetCurrentProcess())
            {
                run.PrivateBytes = me.PrivateMemorySize64;
                run.WorkingSet = me.WorkingSet64;
            }
        }

        static void RunRobocopy(string from, string to, Run run)
        {
            var psi = new ProcessStartInfo("robocopy.exe", "\"" + from + "\" \"" + to + "\" /E /J /NFL /NDL /NP")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            Stopwatch clock = Stopwatch.StartNew();
            using (Process p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                run.Seconds = clock.Elapsed.TotalSeconds;
                if (p.ExitCode >= 8) run.Failure = "robocopy saiu com " + p.ExitCode + ": " + output.Trim();
            }
        }

        // O motor de cópia do Explorer, sem janela, numa thread STA. Copia a pasta do conjunto para dentro do destino.
        static void RunExplorer(string from, string dstDir, Run run)
        {
            Exception failure = null;
            var t = new Thread(delegate()
            {
                IFileOperation op = null;
                IShellItem item = null, folder = null;
                try
                {
                    Guid iid = typeof(IShellItem).GUID;
                    int hr = SHCreateItemFromParsingName(from, IntPtr.Zero, ref iid, out item);
                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                    hr = SHCreateItemFromParsingName(dstDir, IntPtr.Zero, ref iid, out folder);
                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                    Stopwatch clock = Stopwatch.StartNew();
                    op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09")));
                    op.SetOperationFlags(FOF_NO_UI);
                    op.CopyItem(item, folder, null, IntPtr.Zero);
                    op.PerformOperations();
                    run.Seconds = clock.Elapsed.TotalSeconds;
                    if (op.GetAnyOperationsAborted()) run.Failure = "o Explorer informou operação interrompida";
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    if (op != null) Marshal.ReleaseComObject(op);
                    if (item != null) Marshal.ReleaseComObject(item);
                    if (folder != null) Marshal.ReleaseComObject(folder);
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (failure != null) throw failure;
        }

        // ---- saída ----
        static bool PrintTable(string name, int files, long bytes, string[] contenders, List<Run> runs)
        {
            Console.WriteLine();
            Console.WriteLine("Conjunto " + name + ": " + files.ToString("N0", Br) + " arquivos, " + bytes.ToString("N0", Br)
                + " bytes. MB/s com 1 MB = 1.048.576 bytes.");
            Console.WriteLine(string.Format("{0,-27}{1,10}{2,10}{3,10}{4,13}{5,11}", "Concorrente", "Rodada 1", "Rodada 2", "Rodada 3", "Mediana (s)", "MB/s"));
            bool ok = true;
            foreach (string who in contenders)
            {
                var times = new List<double>();
                var cells = new List<string>();
                foreach (Run run in runs)
                {
                    if (run.Contender != who) continue;
                    if (run.Failure != null)
                    {
                        cells.Add("inválida");
                        ok = false;
                    }
                    else
                    {
                        cells.Add(Sec(run.Seconds));
                        times.Add(run.Seconds);
                    }
                }
                while (cells.Count < Runs) cells.Add("-");
                double median = Median(times);
                string medianText = median > 0 ? Sec(median) : "-";
                string speed = median > 0 ? (bytes / median / (1024 * 1024)).ToString("N0", Br) : "-";
                Console.WriteLine(string.Format("{0,-27}{1,10}{2,10}{3,10}{4,13}{5,11}", who, cells[0], cells[1], cells[2], medianText, speed));
            }
            var first = new List<double>();
            long privateMax = 0, workingMax = 0;
            foreach (Run run in runs)
            {
                if (run.Contender != NE || run.Failure != null) continue;
                if (run.FirstByteSeconds >= 0) first.Add(run.FirstByteSeconds);
                privateMax = Math.Max(privateMax, run.PrivateBytes);
                workingMax = Math.Max(workingMax, run.WorkingSet);
            }
            if (privateMax > 0)
                Console.WriteLine("Memória do processo do medidor depois do PathGrid (maior das rodadas): privada "
                    + Mb(privateMax) + ", conjunto de trabalho " + Mb(workingMax) + ". Blocos de cópia: "
                    + Mb(Tuning.Block) + " cada, encadeamento de " + Tuning.PipelineBlocks + ".");
            if (first.Count > 0)
            {
                var text = new List<string>();
                foreach (double s in first) text.Add(Ms(s));
                Console.WriteLine("M1 (Enqueue até o primeiro byte, PathGrid): " + string.Join(" / ", text) + " ms; mediana "
                    + Ms(Median(first)) + " ms");
            }
            return ok;
        }

        static double Median(List<double> values)
        {
            if (values.Count == 0) return 0;
            var v = new List<double>(values);
            v.Sort();
            int m = v.Count / 2;
            return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2;
        }

        static string Sec(double s) { return s.ToString("0.00", Br); }
        static string Ms(double s) { return (s * 1000).ToString("0.0", Br); }
        static string Gb(long b) { return (b / (double)GB).ToString("0.0", Br) + " GB"; }
        static string Mb(long b) { return (b / (1024.0 * 1024)).ToString("0.0", Br) + " MB"; }

        static void PrintMachine(string src, string dst)
        {
            // Sem manifesto, Environment.OSVersion informa 6.2 em qualquer Windows recente: a versão fica de fora.
            Console.WriteLine("PathGrid bench, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", Br) + ", " + Environment.ProcessorCount
                + " processadores lógicos");
            Console.WriteLine("Origem: " + src + "  Destino: " + dst);
            Console.WriteLine("Rodadas por concorrente: " + Runs + ", em ordem rotativa; destino apagado e " + (SettleMs / 1000)
                + " s de espera antes de cada uma.");
        }

        // ---- motor do Explorer (COM) ----
        const uint FOF_NO_UI = 0x0614;   // FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr bindContext, ref Guid riid,
                                                      [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdnName, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        // Na ordem da vtable de shobjidl.h; só SetOperationFlags, CopyItem, PerformOperations e GetAnyOperationsAborted são usados.
        [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOperation
        {
            uint Advise(IntPtr sink);
            void Unadvise(uint cookie);
            void SetOperationFlags(uint flags);
            void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
            void SetProgressDialog(IntPtr dialog);
            void SetProperties(IntPtr properties);
            void SetOwnerWindow(IntPtr hwnd);
            void ApplyPropertiesToItem(IShellItem item);
            void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
            void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
            void RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
            void MoveItem(IShellItem item, IShellItem destFolder, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
            void MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destFolder);
            void CopyItem(IShellItem item, IShellItem destFolder, [MarshalAs(UnmanagedType.LPWStr)] string copyName, IntPtr sink);
            void CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destFolder);
            void DeleteItem(IShellItem item, IntPtr sink);
            void DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
            uint NewItem(IShellItem destFolder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
                         [MarshalAs(UnmanagedType.LPWStr)] string template, IntPtr sink);
            void PerformOperations();
            [return: MarshalAs(UnmanagedType.Bool)]
            bool GetAnyOperationsAborted();
        }
    }
}
