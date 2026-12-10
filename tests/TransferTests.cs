using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace PathGrid.Tests
{
    // Envolve outro provedor e anota, na ordem, o que a cópia fez com leitores e gravadores.
    // Os ganchos rodam logo antes da chamada de verdade e podem lançar, para um teste falhar num ponto exato.
    sealed class SpyLocation : ILocation, IIdentityDelete
    {
        readonly ILocation _in;
        readonly object _lock = new object();
        readonly List<string> _log = new List<string>();
        readonly Dictionary<string, int> _readCalls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> _reads = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, HashSet<int>> _readThreads = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<int> _writeThreads = new HashSet<int>();
        int _sourceReads, _writeCalls, _writes, _maxAhead;

        public Action<string, int> BeforeRead;                   // caminho e número da leitura naquele caminho (1, 2, ...)
        public Action<int> BeforeWrite;                          // número da gravação (1, 2, ...)
        public Action BeforeClose;
        public Action BeforeCommit;
        public Action BeforeRestore;
        public Action BeforeDelete;   // antes de cada DeletePermanent com checkpoint, na thread de quem apaga
        public Func<IList<string>, IList<string>> RecycleHook;   // no lugar do Recycle de verdade
        public Func<string, Item, Item> StatHook;                // caminho e resultado de verdade; devolve o que quem chamou vai ver
        // A leitura de número HoldRead (da origem, não do temporário) fica presa, como num pen drive que parou de responder,
        // até alguém chamar Cancel no leitor (ou HoldLimitMs passar, para o teste nunca travar a bateria).
        public int HoldRead;
        public int HoldLimitMs = 10000;

        public SpyLocation(ILocation inner) { _in = inner; }

        // ---- o que foi anotado ----
        public int Count(string prefix)
        {
            lock (_lock)
            {
                int n = 0;
                foreach (string e in _log) if (e.StartsWith(prefix, StringComparison.Ordinal)) n++;
                return n;
            }
        }

        public int IndexOf(string prefix)
        {
            lock (_lock) return _log.FindIndex(e => e.StartsWith(prefix, StringComparison.Ordinal));
        }

        public string Dump() { lock (_lock) return string.Join(" | ", _log); }

        // Leituras que trouxeram dados, por caminho.
        public int Reads(string path)
        {
            lock (_lock)
            {
                int n;
                return _reads.TryGetValue(path, out n) ? n : 0;
            }
        }

        public HashSet<int> ReadThreads(string path)
        {
            lock (_lock)
            {
                HashSet<int> set;
                return _readThreads.TryGetValue(path, out set) ? new HashSet<int>(set) : new HashSet<int>();
            }
        }

        public HashSet<int> WriteThreads { get { lock (_lock) return new HashSet<int>(_writeThreads); } }

        // O máximo que a leitura da origem esteve à frente da gravação, em blocos.
        public int MaxAhead { get { lock (_lock) return _maxAhead; } }

        // O que o último Recycle devolveu.
        public IList<string> RecycleTokens;

        void Note(string e) { lock (_lock) _log.Add(e); }

        // ---- ILocation ----
        public void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct) { _in.List(dir, onChunk, ct); }

        public Item Stat(string path)
        {
            Item it = _in.Stat(path);
            Func<string, Item, Item> hook = StatHook;
            return hook != null ? hook(path, it) : it;
        }

        public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false)
        {
            IReader r = _in.OpenRead(path, sizeHint, noCache, readAhead);
            Note("openread " + path + " hint=" + sizeHint + " noCache=" + noCache);
            return new SpyReader(this, r, path);
        }

        public IWriter OpenWrite(string finalPath, long sizeHint)
        {
            IWriter w = _in.OpenWrite(finalPath, sizeHint);
            Note("openwrite " + finalPath + " hint=" + sizeHint);
            return new SpyWriter(this, w);
        }

        public void CreateDir(string path) { _in.CreateDir(path); }
        public void Rename(string path, string newPath) { _in.Rename(path, newPath); }
        public void DeletePermanent(string path) { _in.DeletePermanent(path); }
        public void DeletePermanent(string path, Action checkpoint, Action<string> deleted)
        {
            Action hook = BeforeDelete;
            if (hook != null) hook();
            _in.DeletePermanent(path, checkpoint, deleted);
        }

        // IIdentityDelete: repassa ao provedor de dentro, com os mesmos ganchos da exclusão comum.
        static IIdentityDelete Inner(ILocation l)
        {
            var same = l as IIdentityDelete;
            if (same == null) throw new NotSupportedException("o provedor de dentro não apaga conferindo");
            return same;
        }

        public string DeletePlace(string dir) { return Inner(_in).DeletePlace(dir); }

        public void DeletePermanent(string path, string place, Action checkpoint, Action<string> deleted)
        {
            if (place != null && Inner(_in).DeletePlace(PathUtil.Parent(path)) != place)
                throw new IOException("O caminho passou a levar a outro lugar; nada foi apagado ali.");
            DeletePermanent(path, checkpoint, deleted);
        }

        public bool DeleteIfSame(string path, string id, long size) { return Inner(_in).DeleteIfSame(path, id, size); }

        public void RemoveEmptyDir(string path) { _in.RemoveEmptyDir(path); }
        public string FileId(string path) { return _in.FileId(path); }
        public string RealPath(string path) { return _in.RealPath(path); }
        public bool CanRecycle(string path) { return _in.CanRecycle(path); }

        public IList<string> Recycle(IList<string> paths)
        {
            Note("recycle " + string.Join(",", paths));
            Func<IList<string>, IList<string>> hook = RecycleHook;
            RecycleTokens = hook != null ? hook(paths) : _in.Recycle(paths);
            return RecycleTokens;
        }

        public void Restore(string token, string originalPath)
        {
            Note("restore " + originalPath);
            Action hook = BeforeRestore;
            if (hook != null) hook();
            _in.Restore(token, originalPath);
        }

        public long FreeSpace(string path) { return _in.FreeSpace(path); }
        public bool SameVolume(string a, string b) { return _in.SameVolume(a, b); }
        public string VolumeOf(string path) { return _in.VolumeOf(path); }
        public string DeviceKey(string path) { return _in.DeviceKey(path); }
        public DeviceKind KindOf(string path) { return _in.KindOf(path); }
        public bool IsOnline(string path) { return _in.IsOnline(path); }

        sealed class SpyReader : IReader, IIdentified
        {
            public string Id { get { var who = _r as IIdentified; return who == null ? null : who.Id; } }
            readonly SpyLocation _s; readonly IReader _r; readonly string _path;
            readonly ManualResetEventSlim _cancelled = new ManualResetEventSlim(false);
            volatile bool _disposed;
            public SpyReader(SpyLocation s, IReader r, string path) { _s = s; _r = r; _path = path; }

            public void Cancel()
            {
                _s.Note("cancelread " + _path);
                _r.Cancel();
                _cancelled.Set();
            }

            // Presa até o Cancel; ao soltar, anota se o bloco desta leitura já estava de volta no pool (não pode).
            void Hold(Block b)
            {
                _s.Note("readheld " + _path);
                bool released = _cancelled.Wait(_s.HoldLimitMs);
                _s.Note("readreleased " + (released ? "cancel" : "timeout") + " inpool=" + b.InPool + " " + _path);
            }

            public int Read(Block b)
            {
                if (_disposed) _s.Note("VIOLATION leitura depois de Dispose: " + _path);
                int k;
                lock (_s._lock)
                {
                    _s._readCalls.TryGetValue(_path, out k);
                    _s._readCalls[_path] = ++k;
                    HashSet<int> threads;
                    if (!_s._readThreads.TryGetValue(_path, out threads)) _s._readThreads[_path] = threads = new HashSet<int>();
                    threads.Add(Thread.CurrentThread.ManagedThreadId);
                }
                Action<string, int> hook = _s.BeforeRead;
                if (hook != null) hook(_path, k);
                if (k == _s.HoldRead && !_path.EndsWith(Tuning.TempSuffix, StringComparison.OrdinalIgnoreCase)) Hold(b);
                int n = _r.Read(b);
                if (n > 0)
                {
                    lock (_s._lock)
                    {
                        int done;
                        _s._reads.TryGetValue(_path, out done);
                        _s._reads[_path] = done + 1;
                        if (!_path.EndsWith(Tuning.TempSuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            _s._sourceReads++;
                            if (_s._sourceReads - _s._writes > _s._maxAhead) _s._maxAhead = _s._sourceReads - _s._writes;
                        }
                    }
                }
                return n;
            }

            public void Dispose()
            {
                _disposed = true;
                _s.Note("disposeread " + _path);
                _r.Dispose();
            }
        }

        sealed class SpyWriter : IWriter
        {
            readonly SpyLocation _s; readonly IWriter _w;
            public SpyWriter(SpyLocation s, IWriter w) { _s = s; _w = w; }

            public string TempPath { get { return _w.TempPath; } }

            public void Write(Block b)
            {
                int k;
                lock (_s._lock)
                {
                    k = ++_s._writeCalls;
                    _s._writeThreads.Add(Thread.CurrentThread.ManagedThreadId);
                }
                Action<int> hook = _s.BeforeWrite;
                if (hook != null) hook(k);
                _w.Write(b);
                lock (_s._lock) _s._writes++;
            }

            public void Close(bool flush)
            {
                _s.Note("close " + flush);
                Action hook = _s.BeforeClose;
                if (hook != null) hook();
                _w.Close(flush);
            }

            public void Commit(Item source, bool replaceExisting)
            {
                try
                {
                    Action hook = _s.BeforeCommit;
                    if (hook != null) hook();
                    _w.Commit(source, replaceExisting);
                }
                catch
                {
                    _s.Note("commitfail " + replaceExisting);
                    throw;
                }
                _s.Note("commit " + replaceExisting);
            }

            public void Abort()
            {
                _s.Note("abort");
                _w.Abort();
            }

            public void Dispose()
            {
                _s.Note("disposewrite");
                _w.Dispose();
            }
        }
    }

    public static partial class Cases
    {
        const string TrSrc = @"X:\src\a.bin";
        const string TrDstDir = @"Y:\dst";
        const string TrDst = @"Y:\dst\a.bin";
        const int TrDiskFull = unchecked((int)0x80070070);
        static readonly DateTime TrModified = new DateTime(2023, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        static readonly DateTime TrOldModified = new DateTime(2018, 8, 9, 10, 11, 12, DateTimeKind.Utc);

        // Origem com data em X:\src\a.bin e a pasta de destino Y:\dst vazia.
        static MemLocation TrMem(byte[] data)
        {
            var m = new MemLocation();
            m.AddFile(TrSrc, data, TrModified);
            m.AddDir(TrDstDir);
            return m;
        }

        // O mesmo, com um arquivo antigo já no destino.
        static MemLocation TrMemWithOld(byte[] data, byte[] old)
        {
            MemLocation m = TrMem(data);
            m.AddFile(TrDst, old, TrOldModified);
            return m;
        }

        // Nomes em Y:\dst, em ordem e separados por vírgula: mostra de uma vez o arquivo final e qualquer temporário esquecido.
        static string TrFolder(MemLocation m)
        {
            var names = new List<string>();
            m.List(TrDstDir, delegate(IList<Item> chunk) { foreach (Item i in chunk) names.Add(i.Name); }, CancellationToken.None);
            names.Sort(StringComparer.Ordinal);
            return string.Join(",", names);
        }

        static Journal TrJournal(ILocation loc) { return new Journal("copiar 1 item", loc); }

        // Copia TrSrc para TrDst sem pausa, cancelamento nem aviso de progresso.
        static long TrCopy(ILocation loc, bool replaceExisting, bool verify, Journal journal)
        {
            return Transfer.CopyFile(loc, loc.Stat(TrSrc), loc, TrDst, replaceExisting, verify, false,
                new PauseGate(), CancellationToken.None, null, journal);
        }

        // Roda uma cópia que tem de falhar com TEx e confere que nenhum bloco ficou fora do pool.
        static TEx TrFails<TEx>(Action copy, string msg) where TEx : Exception
        {
            int rented = BlockPool.Outstanding;
            TEx caught = null;
            try { copy(); }
            catch (TEx ex) { caught = ex; }
            catch (Exception ex)
            {
                throw new Exception(msg + " - esperado " + typeof(TEx).Name + " obtido " + ex.GetType().Name + ": " + ex.Message);
            }
            if (caught == null) throw new Exception(msg + " - esperado " + typeof(TEx).Name + " mas nada foi lancado");
            T.Eq(rented, BlockPool.Outstanding, msg + ": blocos devolvidos ao pool");
            return caught;
        }

        // Toda saída de CopyFile encerra o gravador com exatamente um Commit ou um Abort e só depois o solta; todo leitor aberto é solto.
        static void TrAssertEnded(SpyLocation s, bool committed)
        {
            string log = s.Dump();
            T.Eq(committed ? 1 : 0, s.Count("commit "), "Commit concluído: " + log);
            T.Eq(committed ? 0 : 1, s.Count("abort"), "Abort: " + log);
            T.Eq(1, s.Count("disposewrite"), "gravador solto uma vez: " + log);
            T.True(s.IndexOf("disposewrite") > s.IndexOf(committed ? "commit " : "abort"), "gravador solto depois de encerrado: " + log);
            T.Eq(s.Count("openread "), s.Count("disposeread "), "todo leitor solto: " + log);
            T.Eq(0, s.Count("VIOLATION"), "nada usado depois de solto: " + log);
        }

        // O destino está exatamente como antes da cópia que falhou.
        static void TrAssertOldIntact(MemLocation m, byte[] old)
        {
            T.Eq("a.bin", TrFolder(m), "só o arquivo antigo, sem temporário");
            T.True(IoSame(old, m.Read(TrDst)), "bytes do arquivo antigo");
            T.Eq(TrOldModified, m.Stat(TrDst).ModifiedUtc, "data do arquivo antigo");
            T.Eq(0, m.RecycledCount, "nada na Lixeira");
        }

        sealed class TrRun { public Thread Thread; public long Result = -1; public Exception Error; }

        static TrRun TrStart(Func<long> copy)
        {
            var run = new TrRun();
            run.Thread = new Thread(delegate()
            {
                try { run.Result = copy(); }
                catch (Exception ex) { run.Error = ex; }
            });
            run.Thread.IsBackground = true;
            run.Thread.Start();
            return run;
        }

        static bool TrWaitUntil(Func<bool> cond, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(1);
            }
            return true;
        }

        // Espera a thread leitora ler tudo o que a fila deixa e parar esperando vaga, durante a 2ª gravação:
        // 1 bloco gravado, 1 na mão de quem grava, Tuning.PipelineBlocks na fila e 1 na mão do leitor.
        static bool TrWaitQueueFull(SpyLocation s)
        {
            bool full = TrWaitUntil(() => s.Reads(TrSrc) >= Tuning.PipelineBlocks + 3, 5000);
            Thread.Sleep(20);
            return full;
        }

        // ---- BlockPool ----
        public static void BlockPool_DoubleReturn_Throws()
        {
            Block b = BlockPool.Rent();
            BlockPool.Return(b);
            T.Throws<InvalidOperationException>(() => BlockPool.Return(b), "segunda devolução do mesmo bloco");

            // O bloco ficou uma vez só no pool: dois aluguéis seguidos nunca recebem o mesmo buffer.
            Block x = BlockPool.Rent(), y = BlockPool.Rent();
            T.True(!object.ReferenceEquals(x, y) && x.Ptr != y.Ptr, "um buffer não vai para dois donos");
            BlockPool.Return(x);
            BlockPool.Return(y);

            // Alugar de novo e devolver de novo continua valendo.
            Block again = BlockPool.Rent();
            BlockPool.Return(again);
            BlockPool.Return(null);   // nulo continua sendo ignorado
        }

        // ---- Journal ----
        public static void Journal_Entries_IsSnapshot_ClearEmpties()
        {
            var m = new MemLocation();
            var j = new Journal("copiar 3 itens", m);
            T.Eq("copiar 3 itens", j.Title, "Title");
            T.True(object.ReferenceEquals(m, j.Location), "Location");
            T.Eq(0, j.Count, "começa vazio");

            var first = new JournalEntry { Kind = JournalKind.Created, Path = @"X:\a" };
            j.Add(first);
            IList<JournalEntry> snapshot = j.Entries;
            j.Add(new JournalEntry { Kind = JournalKind.Moved, Path = @"X:\b", From = @"X:\c" });
            T.Eq(1, snapshot.Count, "Entries é uma cópia do momento");
            T.Eq(2, j.Count, "Count");
            snapshot.Clear();
            T.Eq(2, j.Count, "mexer na cópia não mexe no diário");
            T.True(object.ReferenceEquals(first, j.Entries[0]), "na ordem de entrada");
            T.Eq(JournalKind.Moved, j.Entries[1].Kind, "segunda entrada");
            T.Throws<ArgumentNullException>(() => j.Add(null), "entrada nula não entra");
            T.Eq(2, j.Count, "e não muda o diário");

            j.Clear();
            T.Eq(0, j.Count, "Clear esvazia");
            T.Eq(0, j.Entries.Count, "Entries vazio depois do Clear");
        }

        public static void Journal_Add_FromManyThreads_KeepsEveryEntry()
        {
            var j = new Journal("copiar 1 item", new MemLocation());
            const int threads = 8, each = 2000;
            int failures = 0;
            var all = new List<Thread>();
            for (int i = 0; i < threads; i++)
            {
                var t = new Thread(delegate()
                {
                    try
                    {
                        for (int k = 0; k < each; k++)
                        {
                            j.Add(new JournalEntry { Kind = JournalKind.Created });
                            if (k % 100 == 0 && j.Entries.Count == 0) Interlocked.Increment(ref failures);
                        }
                    }
                    catch (Exception) { Interlocked.Increment(ref failures); }
                });
                all.Add(t);
                t.Start();
            }
            foreach (Thread t in all) t.Join();
            T.Eq(0, failures, "nenhuma thread falhou");
            T.Eq(threads * each, j.Count, "todas as entradas");
        }

        // ---- PauseGate ----
        public static void PauseGate_Wait_OpenReturns_PausedBlocks_CancelThrows()
        {
            var gate = new PauseGate();
            T.True(!gate.IsPaused, "começa aberto");
            gate.Wait(CancellationToken.None);
            var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            gate.Wait(cancelled.Token);   // sem pausa volta na hora; quem confere o cancelamento é a cópia

            gate.Pause();
            T.True(gate.IsPaused, "IsPaused");
            var passed = new ManualResetEventSlim(false);
            var waiter = new Thread(delegate() { gate.Wait(CancellationToken.None); passed.Set(); });
            waiter.IsBackground = true;
            waiter.Start();
            T.True(!passed.Wait(200), "segura enquanto pausado");
            gate.Resume();
            T.True(passed.Wait(5000), "Resume libera");
            T.True(!gate.IsPaused, "aberto de novo");

            gate.Pause();
            var cts = new CancellationTokenSource();
            Exception seen = null;
            var second = new Thread(delegate()
            {
                try { gate.Wait(cts.Token); }
                catch (Exception ex) { seen = ex; }
            });
            second.IsBackground = true;
            second.Start();
            Thread.Sleep(100);
            T.True(second.IsAlive, "esperando na pausa");
            cts.Cancel();
            T.True(second.Join(5000), "cancelar libera a espera");
            T.True(seen is OperationCanceledException, "cancelado durante a espera lança OperationCanceledException");
            T.Throws<OperationCanceledException>(() => gate.Wait(cts.Token), "pausado e já cancelado");
        }

        // ---- Transfer.CopyFile: cópia simples ----
        public static void Transfer_Copy_BytesEqual_JournalCreated()
        {
            byte[] data = IoBytes(5 * 1024 * 1024, 81);
            MemLocation m = TrMem(data);
            Journal j = TrJournal(m);
            int rented = BlockPool.Outstanding;
            long n = TrCopy(m, false, false, j);
            T.Eq(data.Length, n, "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
            T.Eq("a.bin", TrFolder(m), "só o arquivo final, sem temporário");
            T.Eq(rented, BlockPool.Outstanding, "blocos devolvidos ao pool");

            T.Eq(1, j.Count, "uma entrada");
            JournalEntry e = j.Entries[0];
            Item d = m.Stat(TrDst);
            T.Eq(JournalKind.Created, e.Kind, "Created");
            T.Eq(TrDst, e.Path, "Path");
            T.Eq(d.Size, e.Size, "Size do destino");
            T.Eq(d.ModifiedUtc, e.ModifiedUtc, "ModifiedUtc do destino");
            T.True(e.RecycleToken == null && e.From == null, "sem token nem origem");
        }

        public static void Transfer_Copy_PreservesTimes()
        {
            MemLocation m = TrMem(IoBytes(1234, 82));
            Item item = m.Stat(TrSrc);
            item.CreatedUtc = TrOldModified;   // criação diferente da modificação
            item.Flags = ItemFlags.Hidden;
            Transfer.CopyFile(m, item, m, TrDst, false, false, false, new PauseGate(), CancellationToken.None, null, null);
            Item d = m.Stat(TrDst);
            T.Eq(TrModified, d.ModifiedUtc, "data de modificação da origem");
            T.Eq(TrOldModified, d.CreatedUtc, "data de criação da origem");
            T.Eq(ItemFlags.Hidden, d.Flags, "atributos da origem");
        }

        public static void Transfer_OnBytes_SumsToSize()
        {
            byte[] data = IoBytes(3 * Tuning.Block + 123, 83);
            MemLocation m = TrMem(data);
            var calls = new List<int>();
            long n = Transfer.CopyFile(m, m.Stat(TrSrc), m, TrDst, false, false, false, new PauseGate(), CancellationToken.None,
                calls.Add, null);
            long sum = 0;
            foreach (int c in calls) sum += c;
            T.Eq(data.Length, sum, "soma dos avisos");
            T.Eq(data.Length, n, "valor devolvido");
            T.Eq(4, calls.Count, "um aviso por bloco gravado");
            T.Eq(123, calls[3], "o último bloco vem incompleto");
        }

        public static void Transfer_ZeroByteFile_Created()
        {
            MemLocation m = TrMem(new byte[0]);
            Journal j = TrJournal(m);
            int calls = 0;
            long n = Transfer.CopyFile(m, m.Stat(TrSrc), m, TrDst, false, true, false, new PauseGate(), CancellationToken.None,
                c => calls++, j);
            T.Eq(0, n, "zero bytes");
            T.Eq(0, calls, "nenhum aviso");
            T.Eq("a.bin", TrFolder(m), "arquivo vazio criado");
            T.Eq(0, m.Stat(TrDst).Size, "tamanho zero");
            T.Eq(1, j.Count, "uma entrada");
            T.Eq(0, j.Entries[0].Size, "Size zero no diário");
        }

        // Link simbólico de arquivo informa tamanho 0: a cópia vai até o leitor dizer que acabou.
        public static void Transfer_SizeHintWrong_CopiesWhatReaderGives()
        {
            byte[] data = IoBytes(3 * Tuning.Block + 5, 93);
            MemLocation m = TrMem(data);
            Item item = m.Stat(TrSrc);
            item.Size = 0;
            Journal j = TrJournal(m);
            long sum = 0;
            long n = Transfer.CopyFile(m, item, m, TrDst, false, true, false, new PauseGate(), CancellationToken.None,
                c => sum += c, j);
            T.Eq(data.Length, n, "devolve o que copiou de fato");
            T.Eq(data.Length, sum, "avisos somam o que copiou de fato");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
            T.Eq(data.Length, j.Entries[0].Size, "Size do diário é o do destino");
        }

        public static void Transfer_Close_FlushOnlyWithVerifyOrDurable()
        {
            MemLocation m = TrMem(IoBytes(1000, 90));
            TrCopy(m, false, false, null);
            T.Eq(0, m.FlushedCloses, "cópia comum não descarrega por arquivo");
            Transfer.CopyFile(m, m.Stat(TrSrc), m, @"Y:\dst\b.bin", false, false, true, new PauseGate(), CancellationToken.None, null, null);
            T.Eq(1, m.FlushedCloses, "durable descarrega");
            T.Eq("a.bin,b.bin", TrFolder(m), "os dois copiados");
        }

        // Um destino que arredonda a data (FAT guarda de 2 em 2 segundos): o diário guarda o que o destino informa,
        // porque é com essa mesma consulta que o desfazer compara depois.
        public static void Transfer_Journal_UsesWhatDestinationStatReports()
        {
            MemLocation m = TrMem(IoBytes(1000, 91));
            var s = new SpyLocation(m);
            DateTime rounded = TrModified.AddSeconds(-1);
            s.StatHook = (path, it) =>
            {
                if (it != null && path == TrDst) it.ModifiedUtc = rounded;
                return it;
            };
            Journal j = TrJournal(s);
            TrCopy(s, false, false, j);
            T.Eq(rounded, j.Entries[0].ModifiedUtc, "data informada pelo destino");
            T.Eq(1000, j.Entries[0].Size, "tamanho informado pelo destino");
        }

        // Depois do Commit o arquivo já está no destino: uma consulta que falha não transforma a cópia feita em erro.
        public static void Transfer_StatFailsAfterCommit_CopyStillSucceeds()
        {
            byte[] data = IoBytes(1000, 92);
            MemLocation m = TrMem(data);
            var s = new SpyLocation(m);
            s.StatHook = (path, it) =>
            {
                if (path == TrDst && s.Count("commit ") > 0) throw new IOException("unidade fora do ar");
                return it;
            };
            Item item = s.Stat(TrSrc);
            Journal j = TrJournal(s);
            long n = Transfer.CopyFile(s, item, s, TrDst, false, false, false, new PauseGate(), CancellationToken.None, null, j);
            T.Eq(data.Length, n, "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
            T.Eq(1, j.Count, "a entrada existe mesmo assim");
            T.Eq(JournalKind.Created, j.Entries[0].Kind, "Created");
            T.Eq(data.Length, j.Entries[0].Size, "tamanho copiado");
            T.Eq(item.ModifiedUtc, j.Entries[0].ModifiedUtc, "data da origem");
            TrAssertEnded(s, true);
        }

        // ---- Transfer.CopyFile: uma thread ou duas ----
        public static void Transfer_SmallFile_RunsOnCallerThread()
        {
            byte[] data = IoBytes(3 * Tuning.Block + 777, 14);   // abaixo de Tuning.LargeFile, mais de um bloco
            MemLocation m = TrMem(data);
            var s = new SpyLocation(m);
            int me = Thread.CurrentThread.ManagedThreadId;
            T.Eq(data.Length, TrCopy(s, false, true, null), "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
            HashSet<int> writes = s.WriteThreads, reads = s.ReadThreads(TrSrc), rereads = s.ReadThreads(TrDst + Tuning.TempSuffix);
            T.True(writes.Count == 1 && writes.Contains(me), "toda gravação na thread chamadora");
            T.True(reads.Count == 1 && reads.Contains(me), "toda leitura na thread chamadora: nenhuma thread por arquivo pequeno");
            T.True(rereads.Count == 1 && rereads.Contains(me), "a conferência também");
            TrAssertEnded(s, true);
        }

        public static void Transfer_Threshold_LargeFileSizeStartsReaderThread()
        {
            MemLocation m = TrMem(IoBytes(1000, 94));
            int me = Thread.CurrentThread.ManagedThreadId;

            var below = new SpyLocation(m);
            Item small = below.Stat(TrSrc);
            small.Size = Tuning.LargeFile - 1;
            Transfer.CopyFile(below, small, below, TrDst, false, false, false, new PauseGate(), CancellationToken.None, null, null);
            HashSet<int> reads = below.ReadThreads(TrSrc);
            T.True(reads.Count == 1 && reads.Contains(me), "abaixo de LargeFile lê na thread chamadora");

            var at = new SpyLocation(m);
            Item large = at.Stat(TrSrc);
            large.Size = Tuning.LargeFile;
            Transfer.CopyFile(at, large, at, @"Y:\dst\b.bin", false, false, false, new PauseGate(), CancellationToken.None, null, null);
            reads = at.ReadThreads(TrSrc);
            T.True(reads.Count == 1 && !reads.Contains(me), "a partir de LargeFile lê em outra thread");
            T.True(at.WriteThreads.Count == 1 && at.WriteThreads.Contains(me), "e grava na thread chamadora");
            T.True(IoSame(m.Read(TrSrc), m.Read(@"Y:\dst\b.bin")), "destino idêntico");
            TrAssertEnded(at, true);
        }

        public static void Transfer_LargeFile_ReaderThread_BoundedQueue()
        {
            byte[] data = IoBytes(Tuning.LargeFile + 12345, 15);
            MemLocation m = TrMem(data);
            var s = new SpyLocation(m);
            s.BeforeWrite = k => Thread.Sleep(3);   // gravação mais lenta que a leitura: a fila enche
            int me = Thread.CurrentThread.ManagedThreadId;
            Journal j = TrJournal(s);
            int rented = BlockPool.Outstanding;
            long sum = 0;
            long n = Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, false, true, false, new PauseGate(), CancellationToken.None,
                c => sum += c, j);
            T.Eq(data.Length, n, "bytes copiados");
            T.Eq(data.Length, sum, "avisos somam o tamanho");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
            T.Eq(rented, BlockPool.Outstanding, "blocos devolvidos ao pool");
            T.Eq(1, j.Count, "uma entrada");

            HashSet<int> reads = s.ReadThreads(TrSrc);
            T.True(reads.Count == 1 && !reads.Contains(me), "uma thread só para ler a origem");
            T.True(s.WriteThreads.Count == 1 && s.WriteThreads.Contains(me), "gravação na thread chamadora");
            // No máximo: os blocos da fila, um na mão do leitor e um na mão de quem grava.
            T.True(s.MaxAhead <= Tuning.PipelineBlocks + 2, "leitura adiantada limitada pela fila: " + s.MaxAhead);
            TrAssertEnded(s, true);
        }

        public static void Transfer_LargeFile_WriteFails_StopsReaderAndCleans()
        {
            MemLocation m = TrMem(IoBytes(Tuning.LargeFile + 12345, 16));
            var s = new SpyLocation(m);
            bool full = false;
            s.BeforeWrite = k =>
            {
                if (k != 2) return;
                full = TrWaitQueueFull(s);
                throw new IOException("disco cheio", TrDiskFull);
            };
            Journal j = TrJournal(s);
            IOException ex = TrFails<IOException>(() => TrCopy(s, false, false, j), "falha de gravação");
            T.True(full, "a fila estava cheia, com o leitor esperando vaga");
            T.Eq("disco cheio", ex.Message, "a exceção original");
            T.Eq(TrDiskFull, ex.HResult, "HResult da exceção original");
            T.Eq(Tuning.PipelineBlocks + 3, s.Reads(TrSrc), "o leitor não leu mais nada depois da falha");
            T.Eq("", TrFolder(m), "sem destino nem temporário");
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        public static void Transfer_LargeFile_Cancel_StopsReaderAndCleans()
        {
            MemLocation m = TrMem(IoBytes(Tuning.LargeFile + 12345, 17));
            var s = new SpyLocation(m);
            var cts = new CancellationTokenSource();
            bool full = false;
            s.BeforeWrite = k =>
            {
                if (k != 2) return;
                full = TrWaitQueueFull(s);
                cts.Cancel();
            };
            Journal j = TrJournal(s);
            TrFails<OperationCanceledException>(() => Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, false, false, false,
                new PauseGate(), cts.Token, null, j), "cancelado");
            T.True(full, "a fila estava cheia, com o leitor esperando vaga");
            T.Eq(Tuning.PipelineBlocks + 3, s.Reads(TrSrc), "o leitor não leu mais nada depois do cancelamento");
            T.Eq("", TrFolder(m), "sem destino nem temporário");
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        public static void Transfer_LargeFile_ReadFails_PropagatesAndCleans()
        {
            MemLocation m = TrMem(IoBytes(Tuning.LargeFile + 12345, 18));
            var s = new SpyLocation(m);
            s.BeforeRead = (path, k) =>
            {
                if (path == TrSrc && k == 3) throw new IOException("falha de leitura no meio", TrDiskFull);
            };
            Journal j = TrJournal(s);
            IOException ex = TrFails<IOException>(() => TrCopy(s, false, true, j), "falha de leitura");
            T.Eq("falha de leitura no meio", ex.Message, "a exceção da thread leitora chega a quem chamou");
            T.Eq(TrDiskFull, ex.HResult, "com o HResult dela");
            T.Eq("", TrFolder(m), "sem destino nem temporário");
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // ---- leitura presa no dispositivo (pen drive ou rede que parou de responder) ----
        // Roda a cópia com a leitura número holdRead presa; stop (cancelar ou fazer a gravação falhar) é chamado com o
        // leitor já preso. A cópia tem de terminar logo, com TEx, e a ordem tem de ser: cancelar a leitura, soltá-la, e só
        // então soltar o leitor; o bloco da leitura presa nunca volta ao pool antes de ela ser solta.
        static TEx TrHeldReadEnds<TEx>(int size, int holdRead, Action<SpyLocation, CancellationTokenSource> arm, string msg) where TEx : Exception
        {
            MemLocation m = TrMem(IoBytes(size, 19));
            var s = new SpyLocation(m);
            s.HoldRead = holdRead;
            var cts = new CancellationTokenSource();
            arm(s, cts);
            Journal j = TrJournal(s);
            int rented = BlockPool.Outstanding;
            TrRun run = TrStart(() => Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, false, false, false, new PauseGate(), cts.Token, null, j));
            T.True(run.Thread.Join(3000), msg + ": termina sem esperar o dispositivo responder: " + s.Dump());
            T.True(run.Error is TEx, msg + ": " + typeof(TEx).Name + ", obtido " + (run.Error == null ? "nada" : run.Error.GetType().Name + ": " + run.Error.Message));
            string log = s.Dump();
            T.Eq(1, s.Count("readheld "), msg + ": o leitor ficou preso: " + log);
            T.Eq(1, s.Count("readreleased cancel inpool=False"), msg + ": solto pelo Cancel, com o bloco fora do pool: " + log);
            T.True(s.IndexOf("cancelread ") >= 0 && s.IndexOf("cancelread ") < s.IndexOf("readreleased "), msg + ": cancela antes de soltar: " + log);
            T.True(s.IndexOf("readreleased ") < s.IndexOf("disposeread "), msg + ": solta o leitor depois da leitura: " + log);
            T.Eq(rented, BlockPool.Outstanding, msg + ": blocos devolvidos ao pool");
            T.Eq("", TrFolder(m), msg + ": sem destino nem temporário");
            T.Eq(0, j.Count, msg + ": diário vazio");
            TrAssertEnded(s, false);
            return (TEx)run.Error;
        }

        public static void Transfer_LargeFile_Cancel_ReaderStuckInRead_EndsAndCleans()
        {
            TrHeldReadEnds<OperationCanceledException>(Tuning.LargeFile + 12345, 3, (s, cts) =>
            {
                s.BeforeWrite = k => { if (k == 1) TrWaitUntil(() => s.Count("readheld ") == 1, 5000); };
                s.BeforeRead = (path, k) => { if (path == TrSrc && k == 3) ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(50); cts.Cancel(); }); };
            }, "cancelado com o leitor preso");
        }

        public static void Transfer_LargeFile_WriteFails_ReaderStuckInRead_EndsAndCleans()
        {
            IOException ex = TrHeldReadEnds<IOException>(Tuning.LargeFile + 12345, 3, (s, cts) =>
            {
                s.BeforeWrite = k =>
                {
                    if (k != 1) return;
                    TrWaitUntil(() => s.Count("readheld ") == 1, 5000);
                    throw new IOException("disco cheio", TrDiskFull);
                };
            }, "gravação falhou com o leitor preso");
            T.Eq("disco cheio", ex.Message, "a falha da gravação é a que sobe");
        }

        // Arquivo pequeno: a leitura roda na thread de quem chamou, e o cancelamento tem de chegar até ela.
        public static void Transfer_SmallFile_Cancel_ReaderStuckInRead_EndsAndCleans()
        {
            TrHeldReadEnds<OperationCanceledException>(3 * Tuning.Block + 7, 2, (s, cts) =>
            {
                s.BeforeRead = (path, k) => { if (path == TrSrc && k == 2) ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(50); cts.Cancel(); }); };
            }, "arquivo pequeno cancelado com a leitura presa");
        }

        // ---- Transfer.CopyFile: conferência ----
        public static void Transfer_Verify_Ok_Commits()
        {
            byte[] data = IoBytes(2 * Tuning.Block + 4321, 85);
            MemLocation m = TrMem(data);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            T.Eq(data.Length, TrCopy(s, false, true, j), "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
            T.Eq("a.bin", TrFolder(m), "só o arquivo final");
            T.Eq(1, j.Count, "uma entrada");
            T.Eq(JournalKind.Created, j.Entries[0].Kind, "Created");
            T.Eq(1, m.FlushedCloses, "com conferência o gravador fecha com descarga");

            // Gravou e descarregou, releu o temporário sem cache, soltou esse leitor e só então deu o nome final.
            string temp = TrDst + Tuning.TempSuffix;
            int close = s.IndexOf("close True");
            int open = s.IndexOf("openread " + temp + " hint=" + data.Length + " noCache=True");
            int drop = s.IndexOf("disposeread " + temp);
            int commit = s.IndexOf("commit False");
            T.True(close >= 0 && close < open && open < drop && drop < commit, "ordem da conferência: " + s.Dump());
            TrAssertEnded(s, true);
        }

        public static void Transfer_Verify_Corruption_ThrowsAndCleans()
        {
            MemLocation m = TrMem(IoBytes(2 * Tuning.Block + 99, 84));
            m.CorruptWrite(TrDst);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            VerifyException ex = TrFails<VerifyException>(() => TrCopy(s, false, true, j), "conferência");
            IOException asIo = ex;   // VerifyException é uma IOException: quem trata erro de E/S trata este também
            T.Eq("A cópia não confere com a origem.", asIo.Message, "mensagem");
            T.True(m.Stat(TrDst) == null, "destino não foi criado");
            T.Eq("", TrFolder(m), "nenhum temporário");
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // ---- Transfer.CopyFile: pausa e cancelamento ----
        public static void Transfer_Cancel_RemovesTemp()
        {
            MemLocation m = TrMem(IoBytes(5 * Tuning.Block, 86));
            var s = new SpyLocation(m);
            var cts = new CancellationTokenSource();
            Journal j = TrJournal(s);
            int calls = 0;
            TrFails<OperationCanceledException>(() => Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, false, false, false,
                new PauseGate(), cts.Token, n => { if (++calls == 2) cts.Cancel(); }, j), "cancelado no 2º bloco");
            T.Eq(2, calls, "parou no limite do bloco");
            T.True(m.Stat(TrDst) == null, "sem destino");
            T.Eq("", TrFolder(m), "sem temporário");
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        public static void Transfer_Pause_Holds_ThenResumes()
        {
            byte[] data = IoBytes(5 * Tuning.Block, 88);
            MemLocation m = TrMem(data);
            var gate = new PauseGate();
            Journal j = TrJournal(m);
            long seen = 0;
            TrRun run = TrStart(() => Transfer.CopyFile(m, m.Stat(TrSrc), m, TrDst, false, false, false, gate, CancellationToken.None,
                n => { if (Interlocked.Add(ref seen, n) == n) gate.Pause(); }, j));   // pausa depois do 1º bloco
            T.True(TrWaitUntil(() => gate.IsPaused || !run.Thread.IsAlive, 5000) && gate.IsPaused, "pausou depois do 1º bloco");
            Thread.Sleep(300);
            T.Eq(Tuning.Block, Interlocked.Read(ref seen), "onBytes não avançou durante a pausa");
            T.True(run.Thread.IsAlive, "a cópia espera, não termina");
            T.True(m.Stat(TrDst) == null, "destino ainda não existe");

            gate.Resume();
            T.True(run.Thread.Join(10000), "Resume conclui");
            T.True(run.Error == null, "sem erro: " + run.Error);
            T.Eq(data.Length, run.Result, "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
            T.Eq(1, j.Count, "uma entrada");
        }

        // A partir de Tuning.LargeFile a thread leitora também para na pausa, em vez de ler adiante até encher a fila.
        public static void Transfer_Pause_LargeFile_ReaderHoldsToo()
        {
            byte[] data = IoBytes(6 * Tuning.Block, 89);
            MemLocation m = TrMem(data);
            var s = new SpyLocation(m);
            var gate = new PauseGate();
            var paused = new ManualResetEventSlim(false);
            // A 2ª leitura só acontece com a pausa já pedida: daí em diante, quem segura o leitor é a pausa.
            s.BeforeRead = (path, k) => { if (k == 2) paused.Wait(5000); };
            Item item = s.Stat(TrSrc);
            item.Size = Tuning.LargeFile;   // o tamanho informado escolhe o caminho com thread leitora
            long seen = 0;
            TrRun run = TrStart(() => Transfer.CopyFile(s, item, s, TrDst, false, false, false, gate, CancellationToken.None,
                n => { if (Interlocked.Add(ref seen, n) == n) { gate.Pause(); paused.Set(); } }, null));
            T.True(TrWaitUntil(() => paused.IsSet || !run.Thread.IsAlive, 5000) && paused.IsSet, "pausou depois do 1º bloco");
            Thread.Sleep(300);
            T.True(s.Reads(TrSrc) <= 2, "o leitor parou na pausa: " + s.Reads(TrSrc) + " leituras");
            T.True(!s.ReadThreads(TrSrc).Contains(Thread.CurrentThread.ManagedThreadId) && s.ReadThreads(TrSrc).Count == 1, "leitura em thread própria");
            T.Eq(Tuning.Block, Interlocked.Read(ref seen), "onBytes não avançou durante a pausa");

            gate.Resume();
            T.True(run.Thread.Join(10000), "Resume conclui");
            T.True(run.Error == null, "sem erro: " + run.Error);
            T.Eq(data.Length, run.Result, "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "destino idêntico");
        }

        public static void Transfer_Cancel_WhilePaused_Aborts()
        {
            MemLocation m = TrMem(IoBytes(5 * Tuning.Block, 87));
            var s = new SpyLocation(m);
            var gate = new PauseGate();
            var cts = new CancellationTokenSource();
            int rented = BlockPool.Outstanding;
            TrRun run = TrStart(() => Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, false, false, false, gate, cts.Token,
                n => gate.Pause(), null));
            T.True(TrWaitUntil(() => gate.IsPaused || !run.Thread.IsAlive, 5000) && gate.IsPaused, "pausou");
            Thread.Sleep(50);
            T.True(run.Thread.IsAlive, "esperando na pausa");
            cts.Cancel();
            T.True(run.Thread.Join(10000), "cancelar tira a cópia da pausa");
            T.True(run.Error is OperationCanceledException, "OperationCanceledException: " + run.Error);
            T.Eq("", TrFolder(m), "sem destino nem temporário");
            T.Eq(rented, BlockPool.Outstanding, "blocos devolvidos ao pool");
            TrAssertEnded(s, false);
        }

        // Cancelar enquanto o gravador fecha (a descarga de um arquivo grande demora): o destino ainda não foi tocado
        // e fica como estava.
        public static void Transfer_Cancel_DuringClose_OldFileUntouched()
        {
            byte[] old = IoBytes(1000, 24);
            MemLocation m = TrMemWithOld(IoBytes(3000, 25), old);
            var s = new SpyLocation(m);
            var cts = new CancellationTokenSource();
            s.BeforeClose = () => cts.Cancel();
            Journal j = TrJournal(s);
            TrFails<OperationCanceledException>(() => Transfer.CopyFile(s, s.Stat(TrSrc), s, TrDst, true, false, true,
                new PauseGate(), cts.Token, null, j), "cancelado no fechamento");
            T.Eq(0, s.Count("recycle"), "o antigo não foi tocado");
            TrAssertOldIntact(m, old);
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // ---- Transfer.CopyFile: erros ----
        public static void Transfer_ReadError_PropagatesAndCleans()
        {
            MemLocation m = TrMem(IoBytes(2 * Tuning.Block, 96));
            m.FailRead(TrSrc);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            TrFails<IOException>(() => TrCopy(s, false, false, j), "falha de leitura");
            T.True(m.Stat(TrDst) == null, "sem destino");
            T.Eq("", TrFolder(m), "sem temporário");
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        public static void Transfer_WriteError_DiskFull_KeepsHResultAndCleans()
        {
            MemLocation m = TrMem(IoBytes(3 * Tuning.Block, 95));
            m.SetCapacity(@"Y:\", 2 * Tuning.Block + 10);   // a 3ª gravação não cabe
            Journal j = TrJournal(m);
            IOException ex = TrFails<IOException>(() => TrCopy(m, false, false, j), "disco cheio");
            T.Eq(TrDiskFull, ex.HResult, "o HResult de disco cheio chega a quem chamou");
            T.Eq("", TrFolder(m), "sem destino nem temporário");
            T.Eq(0, j.Count, "diário vazio");
        }

        public static void Transfer_OpenFails_NothingLeftBehind()
        {
            // origem que não abre: nem chega a criar temporário
            MemLocation m = TrMem(IoBytes(100, 97));
            var s = new SpyLocation(m);
            var missing = new Item { Name = "nao-existe.bin", Path = @"X:\src\nao-existe.bin", Size = 100, ModifiedUtc = TrModified };
            TrFails<FileNotFoundException>(() => Transfer.CopyFile(s, missing, s, TrDst, false, false, false,
                new PauseGate(), CancellationToken.None, null, null), "origem ausente");
            T.Eq(0, s.Count("openwrite"), "gravador nem foi aberto");
            T.Eq("", TrFolder(m), "pasta de destino intacta");

            // destino que não abre porque outro gravador é o dono do temporário: o leitor é solto e o temporário do outro fica
            IWriter other = m.OpenWrite(TrDst, 100);
            TrFails<IOException>(() => TrCopy(s, false, false, null), "temporário em uso");
            T.Eq(s.Count("openread "), s.Count("disposeread "), "leitor solto");
            T.Eq(0, s.Count("abort"), "nenhum gravador para abortar");
            T.True(m.Stat(other.TempPath) != null, "o temporário do outro gravador continua lá");
            other.Abort();
            other.Dispose();
        }

        public static void Transfer_NoReplace_DestinationExists_ThrowsAndKeepsOld()
        {
            byte[] old = IoBytes(700, 3);
            MemLocation m = TrMemWithOld(IoBytes(3000, 4), old);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            TrFails<IOException>(() => TrCopy(s, false, true, j), "destino existe e não é para substituir");
            T.Eq(1, s.Count("commitfail False"), "o Commit recusou: " + s.Dump());
            T.Eq(0, s.Count("recycle"), "sem pedido de substituir, nada vai para a Lixeira");
            TrAssertOldIntact(m, old);
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // ---- Transfer.CopyFile: substituir ----
        public static void Transfer_Replace_WithRecycle_JournalHasToken()
        {
            byte[] old = IoBytes(1000, 1), data = IoBytes(3000, 2);
            MemLocation m = TrMemWithOld(data, old);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            T.Eq(data.Length, TrCopy(s, true, false, j), "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "o novo está no lugar");
            T.Eq("a.bin", TrFolder(m), "sem temporário");

            T.Eq(1, j.Count, "uma entrada");
            JournalEntry e = j.Entries[0];
            T.Eq(JournalKind.Replaced, e.Kind, "Replaced");
            T.Eq(TrDst, e.Path, "Path");
            T.Eq(data.Length, e.Size, "Size do novo");
            T.Eq(TrModified, e.ModifiedUtc, "ModifiedUtc do novo");
            T.True(e.RecycleToken != null, "token da Lixeira");
            T.Eq(1, m.RecycledCount, "o antigo está na Lixeira");
            int recycle = s.IndexOf("recycle " + TrDst);
            T.True(recycle >= 0 && recycle < s.IndexOf("commit False"), "Lixeira antes de um Commit que não substitui: " + s.Dump());
            TrAssertEnded(s, true);

            m.DeletePermanent(TrDst);
            m.Restore(e.RecycleToken, TrDst);
            T.True(IoSame(old, m.Read(TrDst)), "o token devolve o arquivo antigo");
        }

        public static void Transfer_Replace_NoRecycle_TokenNull()
        {
            byte[] data = IoBytes(3000, 6);
            MemLocation m = TrMemWithOld(data, IoBytes(1000, 5));
            m.RecycleSupported = false;
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            T.Eq(data.Length, TrCopy(s, true, false, j), "bytes copiados");
            T.True(IoSame(data, m.Read(TrDst)), "o novo está no lugar");
            T.Eq("a.bin", TrFolder(m), "sem temporário");
            T.Eq(1, j.Count, "uma entrada");
            T.Eq(JournalKind.Replaced, j.Entries[0].Kind, "Replaced");
            T.True(j.Entries[0].RecycleToken == null, "sem Lixeira, sem token");
            T.Eq(data.Length, j.Entries[0].Size, "Size do novo");
            T.Eq(0, s.Count("recycle"), "onde não há Lixeira, Recycle nem é chamado");
            T.Eq(1, s.Count("commit True"), "quem substitui é o Commit: " + s.Dump());
            TrAssertEnded(s, true);
        }

        public static void Transfer_Replace_NothingThere_IsCreated()
        {
            byte[] data = IoBytes(500, 7);
            MemLocation m = TrMem(data);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            TrCopy(s, true, false, j);
            T.True(IoSame(data, m.Read(TrDst)), "copiado");
            T.Eq(JournalKind.Created, j.Entries[0].Kind, "nada foi substituído: Created");
            T.True(j.Entries[0].RecycleToken == null, "sem token");
            T.Eq(0, s.Count("recycle"), "nada para a Lixeira");
            T.Eq(1, s.Count("commit False"), "Commit que não substitui: " + s.Dump());
        }

        // O antigo sumiu sem ir para a Lixeira (o usuário aceitou o aviso do Windows): a cópia segue, sem token.
        public static void Transfer_Replace_GoneWithoutBin_TokenNull()
        {
            byte[] data = IoBytes(3000, 9);
            MemLocation m = TrMemWithOld(data, IoBytes(1000, 8));
            var s = new SpyLocation(m);
            s.RecycleHook = paths =>
            {
                m.DeletePermanent(paths[0]);
                return new List<string> { null };
            };
            Journal j = TrJournal(s);
            TrCopy(s, true, false, j);
            T.True(IoSame(data, m.Read(TrDst)), "o novo está no lugar");
            T.Eq(JournalKind.Replaced, j.Entries[0].Kind, "Replaced");
            T.True(j.Entries[0].RecycleToken == null, "sem token");
            T.Eq(1, s.Count("commit False"), "Commit que não substitui: " + s.Dump());
            TrAssertEnded(s, true);
        }

        public static void Transfer_Replace_RecycleRefused_FailsAndKeepsOld()
        {
            byte[] old = IoBytes(1000, 10);
            MemLocation m = TrMemWithOld(IoBytes(3000, 11), old);
            var s = new SpyLocation(m);
            s.RecycleHook = paths => new List<string> { RecycleBin.NotDeleted };   // o antigo não saiu do lugar
            Journal j = TrJournal(s);
            IOException ex = TrFails<IOException>(() => TrCopy(s, true, false, j), "a Lixeira recusou");
            T.Eq("Não foi possível enviar o arquivo antigo para a Lixeira.", ex.Message, "mensagem");
            T.Eq(0, s.Count("commit"), "nem tentou dar o nome final: " + s.Dump());
            TrAssertOldIntact(m, old);
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // O antigo já foi para a Lixeira e o Commit falha: ele volta para o lugar, para o destino ficar como estava.
        public static void Transfer_Replace_CommitFails_OldFileRestored()
        {
            byte[] old = IoBytes(1000, 12);
            MemLocation m = TrMemWithOld(IoBytes(3000, 13), old);
            var s = new SpyLocation(m);
            s.BeforeCommit = () => { throw new UnauthorizedAccessException("acesso negado ao dar o nome final"); };
            Journal j = TrJournal(s);
            UnauthorizedAccessException ex = TrFails<UnauthorizedAccessException>(() => TrCopy(s, true, true, j), "Commit falhou");
            T.Eq("acesso negado ao dar o nome final", ex.Message, "a exceção original");
            T.Eq(1, s.Count("recycle "), "o antigo chegou a ir para a Lixeira: " + s.Dump());
            TrAssertOldIntact(m, old);
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // O Commit falha com o antigo já na Lixeira e nem devolvê-lo dá certo: a falha sobe dizendo onde ele ficou.
        public static void Transfer_Replace_CommitAndRestoreFail_MessageSaysOldIsInBin()
        {
            // acesso negado continua sendo UnauthorizedAccessException
            byte[] old = IoBytes(1000, 26);
            MemLocation m = TrMemWithOld(IoBytes(3000, 27), old);
            var s = new SpyLocation(m);
            var denied = new UnauthorizedAccessException(@"Acesso negado. (Y:\dst\a.bin)");
            s.BeforeCommit = () => { throw denied; };
            s.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };
            Journal j = TrJournal(s);
            UnauthorizedAccessException ex = TrFails<UnauthorizedAccessException>(() => TrCopy(s, true, false, j), "Commit e Restore falharam");
            T.Eq(@"Acesso negado. (Y:\dst\a.bin) O arquivo antigo está na Lixeira.", ex.Message, "mensagem");
            T.True(object.ReferenceEquals(denied, ex.InnerException), "a falha do Commit vai por dentro");
            T.Eq(1, s.Count("restore "), "tentou devolver o antigo: " + s.Dump());
            T.Eq("", TrFolder(m), "sem temporário; o antigo saiu do lugar");
            T.Eq(1, m.RecycledCount, "o antigo está mesmo na Lixeira");
            // A única entrada é a do antigo, para o desfazer conseguir trazê-lo de volta.
            T.Eq(1, j.Count, "uma entrada no diário");
            T.Eq(JournalKind.Recycled, j.Entries[0].Kind, "Recycled");
            T.Eq(TrDst, j.Entries[0].Path, "Path: o lugar de onde o antigo saiu");
            T.Eq(s.RecycleTokens[0], j.Entries[0].RecycleToken, "o token do antigo");
            TrAssertEnded(s, false);
            m.Restore(j.Entries[0].RecycleToken, TrDst);
            T.True(IoSame(old, m.Read(TrDst)), "e sai de lá inteiro");

            // qualquer outra falha sobe como IOException
            m = TrMemWithOld(IoBytes(3000, 28), old);
            s = new SpyLocation(m);
            var notReady = new FileNotFoundException("O dispositivo não está pronto.");
            s.BeforeCommit = () => { throw notReady; };
            s.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };
            IOException io = TrFails<IOException>(() => TrCopy(s, true, false, null), "Commit e Restore falharam");
            T.Eq(typeof(IOException), io.GetType(), "IOException");
            T.Eq("O dispositivo não está pronto. O arquivo antigo está na Lixeira.", io.Message, "mensagem");
            T.True(object.ReferenceEquals(notReady, io.InnerException), "a falha do Commit vai por dentro");
            T.Eq(1, m.RecycledCount, "o antigo está na Lixeira");
            TrAssertEnded(s, false);
        }

        public static void Transfer_Replace_FailedCopy_OldFileUntouched()
        {
            byte[] old = IoBytes(1000, 19);
            MemLocation m = TrMemWithOld(IoBytes(2 * Tuning.Block, 20), old);
            m.FailRead(TrSrc);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            TrFails<IOException>(() => TrCopy(s, true, false, j), "falha de leitura");
            T.Eq(0, s.Count("recycle"), "o antigo não foi tocado");
            TrAssertOldIntact(m, old);
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        public static void Transfer_Replace_VerifyFails_OldFileUntouched()
        {
            byte[] old = IoBytes(1000, 21);
            MemLocation m = TrMemWithOld(IoBytes(Tuning.Block + 50, 22), old);
            m.CorruptWrite(TrDst);
            var s = new SpyLocation(m);
            Journal j = TrJournal(s);
            TrFails<VerifyException>(() => TrCopy(s, true, true, j), "conferência");
            T.Eq(0, s.Count("recycle"), "o antigo só é tocado depois da conferência");
            TrAssertOldIntact(m, old);
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // Uma pasta no lugar do destino nunca é substituída nem vai para a Lixeira, mesmo com "substituir".
        public static void Transfer_Replace_DestinationIsFolder_NeverRecycled()
        {
            MemLocation m = TrMem(IoBytes(2000, 23));
            var s = new SpyLocation(m);
            // a pasta aparece durante a cópia, depois de o gravador abrir
            s.BeforeWrite = k => { if (k == 1) m.AddFile(TrDst + @"\dentro.txt", new byte[] { 7 }, TrOldModified); };
            Journal j = TrJournal(s);
            TrFails<IOException>(() => TrCopy(s, true, false, j), "pasta no destino");
            T.Eq(0, s.Count("recycle"), "a pasta não foi para a Lixeira");
            T.Eq(0, m.RecycledCount, "Lixeira vazia");
            T.True(m.Stat(TrDst).IsDir, "a pasta continua lá");
            T.Eq((byte)7, m.Read(TrDst + @"\dentro.txt")[0], "com o conteúdo dela");
            T.Eq("a.bin", TrFolder(m), "sem temporário");
            T.Eq(0, j.Count, "diário vazio");
            TrAssertEnded(s, false);
        }

        // ---- Transfer.CopyFile: disco de verdade ----
        public static void Transfer_RealDisk_LargeFile()
        {
            string a = T.TempDir(), b = T.TempDir();
            string src = Path.Combine(a, "grande.bin"), dst = Path.Combine(b, "grande.bin");
            byte[] data = IoBytes(Tuning.LargeFile + 12345, 8);
            File.WriteAllBytes(src, data);
            File.SetLastWriteTimeUtc(src, IoModified);
            FsLocation fs = FsLocation.Instance;
            Item item = fs.Stat(src);
            Journal j = TrJournal(fs);
            int rented = BlockPool.Outstanding;
            long sum = 0;
            // O nome do temporário chega antes de o arquivo existir, e de novo com a identidade depois de criado.
            var announced = new List<string>();
            string sourceId = null;
            long n = Transfer.CopyFile(fs, item, fs, dst, false, true, false, new PauseGate(), CancellationToken.None, c => sum += c, j, false, null,
                delegate(string final, string temp, string id)
                {
                    announced.Add((id == null ? "antes" : "depois") + (File.Exists(temp) ? ":existe" : ":não existe")
                        + (PathUtil.IsTempName(PathUtil.Name(temp)) && final == dst ? "" : ":nome errado"));
                },
                delegate(string id) { sourceId = id; });
            T.Eq("antes:não existe|depois:existe", string.Join("|", announced), "avisos do temporário");
            T.Eq(fs.FileId(src), sourceId, "a identidade do arquivo lido");
            T.Eq(data.Length, n, "bytes copiados");
            T.Eq(data.Length, sum, "avisos somam o tamanho");
            T.True(IoSame(data, File.ReadAllBytes(dst)), "conteúdo idêntico");
            T.Eq(1, Directory.GetFileSystemEntries(b).Length, "só o arquivo final, sem temporário");
            T.Eq(rented, BlockPool.Outstanding, "blocos devolvidos ao pool");

            Item d = fs.Stat(dst);
            T.Eq(IoModified, d.ModifiedUtc, "data de modificação da origem");
            T.Eq(item.CreatedUtc, d.CreatedUtc, "data de criação da origem");
            T.Eq(1, j.Count, "uma entrada");
            JournalEntry e = j.Entries[0];
            T.Eq(JournalKind.Created, e.Kind, "Created");
            T.Eq(dst, e.Path, "Path");
            T.Eq(d.Size, e.Size, "Size do destino");
            T.Eq(d.ModifiedUtc, e.ModifiedUtc, "ModifiedUtc do destino");
        }

        public static void Transfer_RealDisk_Cancel_LeavesFolderEmpty()
        {
            string a = T.TempDir(), b = T.TempDir();
            string src = Path.Combine(a, "grande.bin"), dst = Path.Combine(b, "grande.bin");
            File.WriteAllBytes(src, IoBytes(Tuning.LargeFile + 12345, 9));
            FsLocation fs = FsLocation.Instance;
            var cts = new CancellationTokenSource();
            Journal j = TrJournal(fs);
            int calls = 0;
            TrFails<OperationCanceledException>(() => Transfer.CopyFile(fs, fs.Stat(src), fs, dst, false, true, false,
                new PauseGate(), cts.Token, n => { if (++calls == 3) cts.Cancel(); }, j), "cancelado no 3º bloco");
            T.Eq(0, Directory.GetFileSystemEntries(b).Length, "sem destino nem temporário");
            T.Eq(0, j.Count, "diário vazio");
        }

        public static void Transfer_ReadAhead_AskedOnlyForTheSourceRead()
        {
            MemLocation m = TrMem(IoBytes(Tuning.LargeFile + 5, 33));
            Transfer.CopyFile(m, m.Stat(TrSrc), m, TrDst, false, true, false, new PauseGate(), CancellationToken.None, null, null, true);
            T.True(m.ReadAheadAsked(TrSrc), "a leitura da origem pede leitura à frente");
            T.Eq(1, m.ReadAheadCount, "a releitura da conferência não pede");

            m = TrMem(IoBytes(Tuning.LargeFile + 5, 33));
            Transfer.CopyFile(m, m.Stat(TrSrc), m, TrDst, false, true, false, new PauseGate(), CancellationToken.None, null, null);
            T.Eq(0, m.ReadAheadCount, "sem pedido, ninguém lê à frente");
        }

        // Lendo à frente (origem SSD): o mesmo conteúdo, conferido, e nada fica preso no fim.
        public static void Transfer_RealDisk_ReadAhead_CopiesAndVerifies()
        {
            string a = T.TempDir(), b = T.TempDir();
            string src = Path.Combine(a, "grande.bin"), dst = Path.Combine(b, "grande.bin");
            byte[] data = IoBytes(Tuning.LargeFile + (Tuning.ReadAheadRequests + 1) * Tuning.Block + 12345, 31);
            File.WriteAllBytes(src, data);
            FsLocation fs = FsLocation.Instance;
            int live = FsReader.AheadBuffersLive, outstanding = BlockPool.Outstanding;
            Journal j = TrJournal(fs);
            long n = Transfer.CopyFile(fs, fs.Stat(src), fs, dst, false, true, false, new PauseGate(), CancellationToken.None, null, j, true);
            T.Eq((long)data.Length, n, "bytes copiados");
            T.True(IoSame(data, File.ReadAllBytes(dst)), "destino idêntico");
            T.Eq(1, Directory.GetFileSystemEntries(b).Length, "sem temporário");
            T.Eq(1, j.Count, "uma entrada no diário");
            T.Eq(live, FsReader.AheadBuffersLive, "buffers à frente soltos");
            T.Eq(outstanding, BlockPool.Outstanding, "blocos devolvidos");
        }

        public static void Transfer_RealDisk_ReadAhead_Cancel_LeavesFolderEmpty()
        {
            string a = T.TempDir(), b = T.TempDir();
            string src = Path.Combine(a, "grande.bin"), dst = Path.Combine(b, "grande.bin");
            File.WriteAllBytes(src, IoBytes(Tuning.LargeFile + 12345, 32));
            FsLocation fs = FsLocation.Instance;
            int live = FsReader.AheadBuffersLive, outstanding = BlockPool.Outstanding;
            var cts = new CancellationTokenSource();
            Journal j = TrJournal(fs);
            int calls = 0;
            TrFails<OperationCanceledException>(() => Transfer.CopyFile(fs, fs.Stat(src), fs, dst, false, true, false,
                new PauseGate(), cts.Token, n => { if (++calls == 3) cts.Cancel(); }, j, true), "cancelado no 3º bloco");
            T.Eq(0, Directory.GetFileSystemEntries(b).Length, "sem destino nem temporário");
            T.Eq(0, j.Count, "diário vazio");
            T.Eq(live, FsReader.AheadBuffersLive, "buffers à frente soltos");
            T.Eq(outstanding, BlockPool.Outstanding, "blocos devolvidos");
        }

        // Substituir pela Lixeira tira o antigo do nome instantes antes de o novo chegar, e o NTFS daria ao novo a data de
        // criação do antigo. Usa a Lixeira de verdade da unidade do %TEMP%; RecycleCleanup tira de lá o que o teste pôs.
        public static void Transfer_RealDisk_Replace_KeepsSourceCreationDate()
        {
            string a = T.TempDir(), b = T.TempDir();
            string src = Path.Combine(a, "f.txt"), dst = Path.Combine(b, "f.txt");
            File.WriteAllText(src, "conteúdo novo");
            File.SetCreationTimeUtc(src, IoCreated);
            File.SetLastWriteTimeUtc(src, IoModified);
            File.WriteAllText(dst, "antigo");
            File.SetCreationTimeUtc(dst, new DateTime(2010, 10, 10, 0, 0, 0, DateTimeKind.Utc));
            FsLocation fs = FsLocation.Instance;
            Journal j = TrJournal(fs);
            try
            {
                bool bin = fs.CanRecycle(dst);
                Transfer.CopyFile(fs, fs.Stat(src), fs, dst, true, false, false, new PauseGate(), CancellationToken.None, null, j);
                Item d = fs.Stat(dst);
                T.Eq(IoCreated, d.CreatedUtc, "data de criação da origem");
                T.Eq(IoModified, d.ModifiedUtc, "data de modificação da origem");
                T.Eq("conteúdo novo", File.ReadAllText(dst), "o novo está no lugar");
                T.Eq(JournalKind.Replaced, j.Entries[0].Kind, "Replaced");
                T.Eq(bin, j.Entries[0].RecycleToken != null, "pela Lixeira, onde ela existe");
                T.Eq(d.ModifiedUtc, j.Entries[0].ModifiedUtc, "o diário guarda a data que o destino informa");
            }
            finally { RecycleCleanup(b); }
        }

        // Usa a Lixeira de verdade da unidade do %TEMP%, quando ela existe; RecycleCleanup tira de lá o que o teste pôs.
        public static void Transfer_RealDisk_Replace_OldFileRestorable()
        {
            string a = T.TempDir(), b = T.TempDir();
            string src = Path.Combine(a, "f.txt"), dst = Path.Combine(b, "f.txt");
            File.WriteAllText(src, "conteúdo novo");
            File.WriteAllText(dst, "antigo");
            FsLocation fs = FsLocation.Instance;
            Journal j = TrJournal(fs);
            try
            {
                bool bin = fs.CanRecycle(dst);
                Transfer.CopyFile(fs, fs.Stat(src), fs, dst, true, true, false, new PauseGate(), CancellationToken.None, null, j);
                T.Eq("conteúdo novo", File.ReadAllText(dst), "o novo está no lugar");
                T.Eq(1, Directory.GetFileSystemEntries(b).Length, "sem temporário");
                T.Eq(1, j.Count, "uma entrada");
                JournalEntry e = j.Entries[0];
                T.Eq(JournalKind.Replaced, e.Kind, "Replaced");
                T.Eq(bin, e.RecycleToken != null, "token só onde há Lixeira");
                if (bin)
                {
                    File.Delete(dst);
                    fs.Restore(e.RecycleToken, dst);
                    T.Eq("antigo", File.ReadAllText(dst), "o token devolve o arquivo antigo");
                }
            }
            finally { RecycleCleanup(b); }
        }
    }
}
