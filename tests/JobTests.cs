using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PathGrid.Tests
{
    // Envolve outro provedor para falhar ou medir em pontos que o MemLocation não alcança.
    sealed class JobProbe : ILocation, IIdentityDelete
    {
        readonly ILocation _in;
        int _freeCalls, _largeOpen, _maxLargeOpen;

        public Action<string> BeforeList;          // recebe a pasta; pode lançar
        public Action<string, int> AfterChunk;     // pasta e número do bloco que acabou de ser entregue (1, 2, ...); pode lançar
        public Action<string> BeforeOpenWrite;     // recebe o caminho final; pode lançar
        public Func<string, bool> OnlineHook;      // no lugar do IsOnline de verdade
        public Action<string> BeforeStat;          // recebe o caminho; pode lançar
        public Action<string, string> BeforeRename;   // recebe os dois caminhos; pode lançar
        public Func<string, string, bool> SameVolumeHook;   // no lugar do SameVolume de verdade
        public Action<string> BeforeDelete;        // recebe o caminho de cada DeletePermanent; pode lançar
        public Action<string, int> AfterDeleteItem;   // excluir item por item: o item apagado e quantos já foram nesta chamada
        public Action<string> BeforeRemoveEmptyDir;   // recebe o caminho de cada RemoveEmptyDir; pode lançar
        public Action<int> AfterRecycle;           // recebe quantas chamadas a Recycle já voltaram
        public Func<string, bool> FileIdUnknown;   // true: FileId deste caminho responde null, como com o dispositivo fora do ar
        // Recebe os caminhos de cada Recycle; pode lançar, ou devolver o resultado no lugar da Lixeira de verdade (null: segue).
        public Func<IList<string>, IList<string>> BeforeRecycle;
        public readonly List<int> RecycleSizes = new List<int>();   // quantos caminhos em cada chamada a Recycle

        public JobProbe(ILocation inner) { _in = inner; }

        public int FreeSpaceCalls { get { return Volatile.Read(ref _freeCalls); } }

        // Pico de gravadores abertos ao mesmo tempo para arquivos de Tuning.SmallFile ou mais.
        public int MaxLargeWriters { get { lock (this) return _maxLargeOpen; } }

        public void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct)
        {
            Action<string> before = BeforeList;
            if (before != null) before(dir);
            int k = 0;
            _in.List(dir, delegate(IList<Item> chunk)
            {
                onChunk(chunk);
                Action<string, int> after = AfterChunk;
                if (after != null) after(dir, ++k);
            }, ct);
        }

        public Item Stat(string path)
        {
            Action<string> before = BeforeStat;
            if (before != null) before(path);
            return _in.Stat(path);
        }

        public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false)
        {
            IReader r = _in.OpenRead(path, sizeHint, noCache, readAhead);
            return SourceIdentityUnknown ? new NoIdReader(r) : r;
        }

        // Um leitor que não sabe dizer qual arquivo abriu.
        sealed class NoIdReader : IReader
        {
            readonly IReader _r;
            public NoIdReader(IReader r) { _r = r; }
            public int Read(Block b) { return _r.Read(b); }
            public void Cancel() { _r.Cancel(); }
            public void Dispose() { _r.Dispose(); }
        }

        public IWriter OpenWrite(string finalPath, long sizeHint)
        {
            Action<string> before = BeforeOpenWrite;
            if (before != null) before(finalPath);
            IWriter w = _in.OpenWrite(finalPath, sizeHint);
            if (sizeHint < Tuning.SmallFile) return w;
            lock (this)
            {
                _largeOpen++;
                if (_largeOpen > _maxLargeOpen) _maxLargeOpen = _largeOpen;
            }
            return new LargeWriter(this, w);
        }

        public void CreateDir(string path) { _in.CreateDir(path); }

        public void Rename(string path, string newPath)
        {
            Action<string, string> before = BeforeRename;
            if (before != null) before(path, newPath);
            _in.Rename(path, newPath);
        }


        public void DeletePermanent(string path)
        {
            Action<string> before = BeforeDelete;
            if (before != null) before(path);
            _in.DeletePermanent(path);
        }

        public void DeletePermanent(string path, Action checkpoint, Action<string> deleted)
        {
            Action<string> before = BeforeDelete;
            if (before != null) before(path);
            int n = 0;
            _in.DeletePermanent(path, checkpoint, delegate(string item)
            {
                if (deleted != null) deleted(item);
                Action<string, int> after = AfterDeleteItem;
                if (after != null) after(item, ++n);
            });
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

        public bool SourceIdentityUnknown;   // true: o leitor não informa a identidade do arquivo, como certos compartilhamentos de rede

        public bool DeleteIfSame(string path, string id, long size)
        {
            Action<string> before = BeforeDelete;
            if (before != null) before(path);
            return Inner(_in).DeleteIfSame(path, id, size);
        }

        public void RemoveEmptyDir(string path)
        {
            Action<string> before = BeforeRemoveEmptyDir;
            if (before != null) before(path);
            _in.RemoveEmptyDir(path);
        }

        public string FileId(string path)
        {
            Func<string, bool> unknown = FileIdUnknown;
            return unknown != null && unknown(path) ? null : _in.FileId(path);
        }

        public string RealPath(string path) { return _in.RealPath(path); }
        public bool CanRecycle(string path) { return _in.CanRecycle(path); }

        public IList<string> Recycle(IList<string> paths)
        {
            Func<IList<string>, IList<string>> before = BeforeRecycle;
            IList<string> instead = before != null ? before(paths) : null;
            if (instead != null) return instead;
            IList<string> tokens = _in.Recycle(paths);
            int calls;
            lock (RecycleSizes)
            {
                RecycleSizes.Add(paths.Count);
                calls = RecycleSizes.Count;
            }
            Action<int> after = AfterRecycle;
            if (after != null) after(calls);
            return tokens;
        }

        public void Restore(string token, string originalPath) { _in.Restore(token, originalPath); }

        public long FreeSpace(string path)
        {
            Interlocked.Increment(ref _freeCalls);
            return _in.FreeSpace(path);
        }


        public bool SameVolume(string a, string b)
        {
            Func<string, string, bool> hook = SameVolumeHook;
            return hook != null ? hook(a, b) : _in.SameVolume(a, b);
        }

        public string VolumeOf(string path) { return _in.VolumeOf(path); }
        public string DeviceKey(string path) { return _in.DeviceKey(path); }
        public DeviceKind KindOf(string path) { return _in.KindOf(path); }

        public bool IsOnline(string path)
        {
            Func<string, bool> hook = OnlineHook;
            return hook != null ? hook(path) : _in.IsOnline(path);
        }

        sealed class LargeWriter : IWriter
        {
            readonly JobProbe _p; readonly IWriter _w;
            bool _open = true;
            public LargeWriter(JobProbe p, IWriter w) { _p = p; _w = w; }

            public string TempPath { get { return _w.TempPath; } }
            public void Write(Block b) { _w.Write(b); }
            public void Close(bool flush) { _w.Close(flush); }
            public void Commit(Item source, bool replaceExisting) { _w.Commit(source, replaceExisting); }
            public void Abort() { _w.Abort(); }

            public void Dispose()
            {
                _w.Dispose();
                lock (_p)
                {
                    if (!_open) return;
                    _open = false;
                    _p._largeOpen--;
                }
            }
        }
    }

    public static partial class Cases
    {
        const string JobDst = @"Y:\dst";
        const string JobAlbumSrc = @"X:\fotos\album";
        const string JobAlbumDst = @"Y:\dst\album";
        const string JobTextDeviceGone = "Dispositivo desconectado. Aguardando voltar.";
        const string JobTextDiskFull = "Disco de destino cheio.";
        const string JobTextNoSpace = "Não há espaço suficiente no destino.";
        const string JobTextTooBig = "Não cabe no espaço livre do destino.";
        static readonly DateTime JobTime = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);

        static JobSpec JobCopy(ILocation source, ILocation dest, string destDir, params string[] sources)
        {
            return new JobSpec { Kind = JobKind.Copy, Source = source, Dest = dest, DestDir = destDir, SourcePaths = new List<string>(sources) };
        }

        // 40 arquivos em 3 níveis: 10 na raiz, 10 em a, 10 em a\fundo e 10 em b. Devolve o conteúdo por caminho relativo.
        static Dictionary<string, byte[]> JobAlbum(MemLocation m, string root)
        {
            var files = new Dictionary<string, byte[]>();
            string[] dirs = { "", @"a\", @"a\fundo\", @"b\" };
            for (int i = 0; i < 40; i++)
            {
                string rel = dirs[i / 10] + "f" + i.ToString("00") + ".bin";
                byte[] data = IoBytes(100 + i * 37, 500 + i);
                files[rel] = data;
                m.AddFile(root + "\\" + rel, data, JobTime.AddMinutes(i));
            }
            return files;
        }

        // "quantos" arquivos de "size" bytes em dir, com nomes em ordem: f000.bin, f001.bin, ...
        static void JobFlat(MemLocation m, string dir, int quantos, int size)
        {
            for (int i = 0; i < quantos; i++)
                m.AddFile(dir + "\\f" + i.ToString("000") + ".bin", IoBytes(size, 900 + i), JobTime.AddSeconds(i));
        }

        // Tudo o que há abaixo de dir, por caminho relativo e em ordem (pastas terminam em "\"), separado por "|".
        static string JobNames(ILocation loc, string dir)
        {
            var names = new List<string>();
            JobCollect(loc, dir, "", names);
            names.Sort(StringComparer.Ordinal);
            return string.Join("|", names);
        }

        static void JobCollect(ILocation loc, string dir, string rel, List<string> names)
        {
            var items = new List<Item>();
            loc.List(dir, delegate(IList<Item> chunk) { items.AddRange(chunk); }, CancellationToken.None);
            foreach (Item it in items)
            {
                if (!it.IsDir) { names.Add(rel + it.Name); continue; }
                names.Add(rel + it.Name + "\\");
                JobCollect(loc, it.Path, rel + it.Name + "\\", names);
            }
        }

        static void JobAssertNoTemp(ILocation loc, string dir)
        {
            string names = JobNames(loc, dir);
            T.True(names.IndexOf(Tuning.TempSuffix, StringComparison.OrdinalIgnoreCase) < 0, "nenhum temporário: " + names);
        }

        static void JobAssertCopied(MemLocation m, Dictionary<string, byte[]> files, string srcRoot, string dstRoot)
        {
            foreach (KeyValuePair<string, byte[]> f in files)
            {
                string dst = dstRoot + "\\" + f.Key;
                T.True(m.Stat(dst) != null, "chegou ao destino: " + f.Key);
                T.True(IoSame(f.Value, m.Read(dst)), "conteúdo de " + f.Key);
                T.Eq(m.Stat(srcRoot + "\\" + f.Key).ModifiedUtc, m.Stat(dst).ModifiedUtc, "data de " + f.Key);
            }
        }

        sealed class JobRunner { public Job Job; public Thread Thread; public Exception Error; }

        // Run() em outra thread, para o teste observar o trabalho enquanto ele roda.
        static JobRunner JobStart(Job job)
        {
            var r = new JobRunner { Job = job };
            r.Thread = new Thread(delegate()
            {
                try { job.Run(); }
                catch (Exception ex) { r.Error = ex; }
            });
            r.Thread.IsBackground = true;
            r.Thread.Start();
            return r;
        }

        // Espera Run() voltar. Um trabalho que não termina vira falha do teste em vez de travar a suíte.
        static void JobFinish(JobRunner r)
        {
            T.True(r.Thread.Join(30000), "Run() voltou (estado " + r.Job.Snapshot().State + ")");
            T.True(r.Error == null, "Run() não lança: " + r.Error);
        }

        static Job JobRunToEnd(JobSpec spec)
        {
            var job = new Job(spec);
            JobFinish(JobStart(job));
            return job;
        }

        // Espera o estado; desiste na hora se Run() voltar sem passar por ele.
        static void JobAwait(JobRunner r, JobState state, string msg)
        {
            TrWaitUntil(() => r.Job.Snapshot().State == state || !r.Thread.IsAlive, 15000);
            JobState now = r.Job.Snapshot().State;
            T.True(now == state, msg + ": esperado " + state + ", está " + now + (r.Error != null ? " (" + r.Error.Message + ")" : ""));
        }

        // Anota o estado a cada aviso de StateChanged.
        static List<JobState> JobStates(Job job)
        {
            var states = new List<JobState>();
            job.StateChanged += delegate { lock (states) states.Add(job.Snapshot().State); };
            return states;
        }

        static string JobStateText(List<JobState> states)
        {
            lock (states) return string.Join(",", states);
        }

        // ---- cópia de uma árvore ----
        public static void Job_Copy_Tree_AllFilesAndDirs()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, JobAlbumSrc));
            T.Eq(JobState.Queued, job.Snapshot().State, "Queued antes do primeiro Run");
            JobFinish(JobStart(job));

            long bytes = files.Values.Sum(d => (long)d.Length);
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.True(!p.Counting, "contagem terminada");
            T.Eq(40, p.FilesTotal, "FilesTotal");
            T.Eq(40, p.FilesDone, "FilesDone");
            T.Eq(40, p.Copied, "Copied");
            T.Eq(bytes, p.BytesTotal, "BytesTotal");
            T.Eq(bytes, p.BytesDone, "BytesDone");
            T.Eq(0, p.Identical + p.Conflicts + p.Errors + p.SkippedLinks, "nada igual, em conflito, com erro ou pulado");
            T.True(p.Warning == null, "sem aviso");
            T.Eq(JobNames(m, JobAlbumSrc), JobNames(m, JobAlbumDst), "mesmos arquivos e pastas, sem temporário");
            JobAssertCopied(m, files, JobAlbumSrc, JobAlbumDst);
            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count, "listas pendentes vazias");

            // Sem trabalho recolocado, um novo Run não faz nada.
            job.Run();
            T.Eq(JobState.Finished, job.Snapshot().State, "continua Finished");
            T.Eq(40, m.WriteCount, "nada gravado de novo");
        }

        public static void Job_Copy_StartsBeforeCountFinishes()
        {
            var m = new MemLocation();
            m.AddFile(JobAlbumSrc + @"\primeiro.bin", IoBytes(1000, 1), JobTime);
            for (int d = 0; d < 3; d++) JobFlat(m, JobAlbumSrc + @"\p" + d, 5, 500);
            m.AddDir(JobDst);
            m.ListDelayMs = 150;   // cada pasta demora a listar: a contagem leva 4 listagens
            var job = new Job(JobCopy(m, m, JobDst, JobAlbumSrc));
            JobRunner r = JobStart(job);
            TrWaitUntil(() => m.Stat(JobAlbumDst + @"\primeiro.bin") != null || !r.Thread.IsAlive, 15000);
            JobProgress p = job.Snapshot();
            T.True(m.Stat(JobAlbumDst + @"\primeiro.bin") != null, "o primeiro arquivo chegou ao destino");
            T.True(p.Counting, "e a contagem ainda não terminou");
            T.Eq(JobState.Running, p.State, "Running");
            T.Eq(-1.0, p.EtaSeconds, "sem previsão durante a contagem");
            JobFinish(r);

            p = job.Snapshot();
            T.True(!p.Counting, "contagem terminada no fim");
            T.Eq(16, p.FilesTotal, "FilesTotal");
            T.Eq(16, p.Copied, "todos copiados");
        }

        public static void Job_Copy_Rerun_AllIdentical_NothingWritten()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobDst);
            JobRunToEnd(JobCopy(m, m, JobDst, JobAlbumSrc));
            int writes = m.WriteCount;

            Job again = JobRunToEnd(JobCopy(m, m, JobDst, JobAlbumSrc));
            JobProgress p = again.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(40, p.Identical, "Identical");
            T.Eq(0, p.Copied, "Copied");
            T.Eq(40, p.FilesDone, "os iguais contam como tratados");
            T.Eq(p.BytesTotal, p.BytesDone, "a barra chega ao fim");
            T.Eq(writes, m.WriteCount, "nenhuma gravação no destino");
            T.Eq(0, again.Journal.Count, "diário vazio");
            T.Eq(0, p.Conflicts + p.Errors, "sem conflitos nem erros");
            JobAssertCopied(m, files, JobAlbumSrc, JobAlbumDst);
        }

        // ---- conflitos ----
        public static void Job_Copy_AskAtEnd_DifferentBecomesConflict()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            byte[] old = IoBytes(77, 3);
            m.AddFile(JobAlbumDst + @"\a\f13.bin", old, TrOldModified);
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, JobAlbumSrc));   // Policy padrão: AskAtEnd

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "Finished mesmo com conflito pendente");
            T.Eq(39, p.Copied, "os outros 39 copiados");
            T.Eq(1, p.Conflicts, "Conflicts");
            T.Eq(40, p.FilesDone, "o conflito conta como tratado");
            T.Eq(0, p.Errors, "conflito não é erro");
            IList<Conflict> pending = job.PendingConflicts;
            T.Eq(1, pending.Count, "PendingConflicts");
            T.Eq(JobAlbumSrc + @"\a\f13.bin", pending[0].Source.Path, "origem do conflito");
            T.Eq(JobAlbumDst + @"\a\f13.bin", pending[0].DestPath, "destino do conflito");
            T.Eq(77, pending[0].Existing.Size, "o existente, como estava");
            T.True(IoSame(old, m.Read(JobAlbumDst + @"\a\f13.bin")), "o existente intacto");
            T.Eq(TrOldModified, m.Stat(JobAlbumDst + @"\a\f13.bin").ModifiedUtc, "com a data dele");
            files.Remove(@"a\f13.bin");
            JobAssertCopied(m, files, JobAlbumSrc, JobAlbumDst);

            pending.Clear();
            T.Eq(1, job.PendingConflicts.Count, "PendingConflicts devolve uma cópia");
        }

        public static void Job_Copy_PolicyKeepBoth_NamesWithCounter()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(300, 1), old = IoBytes(200, 2);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"Y:\dst\a.txt", old, TrOldModified);
            JobSpec spec = JobCopy(m, m, JobDst, @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.KeepBoth;
            Job job = JobRunToEnd(spec);

            T.Eq("a (2).txt|a.txt", JobNames(m, JobDst), "o novo ganhou o nome com contador");
            T.True(IoSame(novo, m.Read(@"Y:\dst\a (2).txt")), "conteúdo do novo");
            T.True(IoSame(old, m.Read(@"Y:\dst\a.txt")), "o existente intacto");
            T.Eq(1, job.Snapshot().Copied, "Copied");
            T.Eq(0, job.Snapshot().Conflicts + job.Snapshot().Errors, "sem pendências");
            T.Eq(1, job.Journal.Count, "uma entrada");
            T.Eq(JournalKind.Created, job.Journal.Entries[0].Kind, "Created");
            T.Eq(@"Y:\dst\a (2).txt", job.Journal.Entries[0].Path, "com o nome que ficou");

            // De novo: o contador segue para o próximo nome livre.
            JobRunToEnd(spec);
            T.Eq("a (2).txt|a (3).txt|a.txt", JobNames(m, JobDst), "próximo nome livre");
        }

        public static void Job_Copy_PolicySkip_LeavesExisting()
        {
            var m = new MemLocation();
            byte[] old = IoBytes(200, 2);
            m.AddFile(@"X:\src\a.txt", IoBytes(300, 1), JobTime);
            m.AddFile(@"X:\src\b.txt", IoBytes(50, 4), JobTime);
            m.AddFile(@"Y:\dst\a.txt", old, TrOldModified);
            JobSpec spec = JobCopy(m, m, JobDst, @"X:\src\a.txt", @"X:\src\b.txt");
            spec.Policy = ConflictPolicy.Skip;
            Job job = JobRunToEnd(spec);

            JobProgress p = job.Snapshot();
            T.True(IoSame(old, m.Read(@"Y:\dst\a.txt")), "o existente intacto");
            T.Eq("a.txt|b.txt", JobNames(m, JobDst), "só o que faltava chegou");
            T.Eq(1, p.Copied, "Copied");
            T.Eq(2, p.FilesDone, "o pulado conta como tratado");
            T.Eq(0, p.Conflicts + p.Errors + p.Identical, "pular não é conflito, erro nem igual");
            T.Eq(1, job.Journal.Count, "só o copiado entra no diário");
        }

        public static void Job_Copy_PolicyReplace_OldGoesToBin()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(300, 1);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"Y:\dst\a.txt", IoBytes(200, 2), TrOldModified);
            JobSpec spec = JobCopy(m, m, JobDst, @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);

            T.True(IoSame(novo, m.Read(@"Y:\dst\a.txt")), "substituído pelo novo");
            T.Eq("a.txt", JobNames(m, JobDst), "sem temporário");
            T.Eq(1, job.Journal.Count, "uma entrada");
            T.Eq(JournalKind.Replaced, job.Journal.Entries[0].Kind, "Replaced");
            T.True(job.Journal.Entries[0].RecycleToken != null, "com o token do antigo");
            T.Eq(1, m.RecycledCount, "o antigo está na Lixeira");
            T.Eq(1, job.Snapshot().Copied, "Copied");
        }

        // Arquivo contra pasta é erro do item, nunca conflito; erro numa pasta cobre tudo o que está abaixo dela.
        public static void Job_Copy_FileVersusFolder_IsErrorNotConflict()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\p\nome", IoBytes(10, 1), JobTime);
            m.AddFile(@"X:\src\p\ok.txt", IoBytes(20, 2), JobTime);
            m.AddFile(@"X:\src\p\pasta\um.txt", IoBytes(30, 3), JobTime);
            m.AddFile(@"X:\src\p\pasta\dentro\dois.txt", IoBytes(40, 4), JobTime);
            m.AddFile(@"X:\src\p\pasta\dentro\mais\tres.txt", IoBytes(50, 5), JobTime);
            byte[] guardado = IoBytes(5, 6), noLugar = IoBytes(6, 7);
            m.AddFile(@"Y:\dst\p\nome\guardado.txt", guardado, TrOldModified);   // pasta onde a origem tem um arquivo
            m.AddFile(@"Y:\dst\p\pasta", noLugar, TrOldModified);                // arquivo onde a origem tem uma pasta
            JobSpec spec = JobCopy(m, m, JobDst, @"X:\src\p");
            spec.Policy = ConflictPolicy.Replace;   // nem "substituir" troca um tipo pelo outro
            Job job = JobRunToEnd(spec);

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(0, job.PendingConflicts.Count, "não é conflito");
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(2, errors.Count, "um erro por item, nenhum pelos filhos da pasta");
            ItemError file = errors.First(e => !e.Source.IsDir), dir = errors.First(e => e.Source.IsDir);
            T.Eq("Já existe uma pasta com o nome deste arquivo.", file.Message, "mensagem do arquivo");
            T.Eq(@"X:\src\p\nome", file.Source.Path, "origem do arquivo");
            T.Eq(@"Y:\dst\p\nome", file.DestPath, "destino do arquivo");
            T.Eq("Já existe um arquivo com o nome desta pasta.", dir.Message, "mensagem da pasta");
            T.Eq(@"X:\src\p\pasta", dir.Source.Path, "origem da pasta");
            T.Eq(@"Y:\dst\p\pasta", dir.DestPath, "destino da pasta");
            T.Eq(@"nome\|nome\guardado.txt|ok.txt|pasta", JobNames(m, @"Y:\dst\p"), "nada abaixo da pasta com erro foi copiado");
            T.True(IoSame(guardado, m.Read(@"Y:\dst\p\nome\guardado.txt")), "a pasta do destino intacta");
            T.True(IoSame(noLugar, m.Read(@"Y:\dst\p\pasta")), "o arquivo do destino intacto");
            T.Eq(0, m.RecycledCount, "nada foi para a Lixeira");
            T.Eq(1, p.Copied, "o outro arquivo foi copiado");
            T.Eq(5, p.FilesTotal, "FilesTotal");
            T.Eq(5, p.FilesDone, "os arquivos abaixo da pasta com erro contam como tratados");
            T.Eq(p.BytesTotal, p.BytesDone, "a barra chega ao fim");
        }

        // ---- erros ----
        public static void Job_Copy_ErrorOnOneFile_ContinuesOthers()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobDst);
            m.FailRead(JobAlbumSrc + @"\b\f33.bin");
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, JobAlbumSrc));

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "Finished mesmo com erro pendente");
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "PendingErrors");
            T.Eq(1, p.Errors, "Errors");
            T.True(!string.IsNullOrEmpty(errors[0].Message), "Message não vazia");
            T.Eq(JobAlbumSrc + @"\b\f33.bin", errors[0].Source.Path, "origem do erro");
            T.Eq(JobAlbumDst + @"\b\f33.bin", errors[0].DestPath, "destino do erro");
            T.True(!errors[0].AccessDenied, "não é acesso negado");
            T.Eq(39, p.Copied, "os outros copiados");
            T.Eq(40, p.FilesDone, "o erro conta como tratado");
            T.Eq(p.BytesTotal, p.BytesDone, "a barra chega ao fim");
            T.True(m.Stat(JobAlbumDst + @"\b\f33.bin") == null, "o arquivo com erro não ficou no destino");
            JobAssertNoTemp(m, JobDst);
            files.Remove(@"b\f33.bin");
            JobAssertCopied(m, files, JobAlbumSrc, JobAlbumDst);

            errors.Clear();
            T.Eq(1, job.PendingErrors.Count, "PendingErrors devolve uma cópia");
        }

        public static void Job_Copy_VerifyFails_IsItemError()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 4, 3000);
            m.AddDir(JobDst);
            m.CorruptWrite(@"Y:\dst\lote\f002.bin");
            JobSpec spec = JobCopy(m, m, JobDst, @"X:\src\lote");
            spec.Verify = true;
            Job job = JobRunToEnd(spec);

            T.Eq(1, job.PendingErrors.Count, "um erro");
            T.Eq("A cópia não confere com a origem.", job.PendingErrors[0].Message, "mensagem da conferência");
            T.Eq(@"X:\src\lote\f002.bin", job.PendingErrors[0].Source.Path, "no arquivo corrompido");
            T.Eq("f000.bin|f001.bin|f003.bin", JobNames(m, @"Y:\dst\lote"), "o que não conferiu não ficou; os outros sim");
            T.Eq(3, job.Snapshot().Copied, "Copied");
            T.Eq(4, m.FlushedCloses, "com conferência, toda cópia descarrega antes de reler");
        }

        public static void Job_Copy_SourceRootGone_IsError()
        {
            var m = new MemLocation();
            byte[] data = IoBytes(100, 1);
            m.AddFile(@"X:\src\existe.txt", data, JobTime);
            m.AddDir(JobDst);
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\sumiu.txt", @"X:\src\existe.txt"));

            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "um erro");
            T.Eq("O item de origem não existe mais.", errors[0].Message, "mensagem");
            T.Eq(@"X:\src\sumiu.txt", errors[0].Source.Path, "caminho da origem");
            T.Eq("sumiu.txt", errors[0].Source.Name, "nome da origem");
            T.Eq(@"Y:\dst\sumiu.txt", errors[0].DestPath, "destino");
            T.True(IoSame(data, m.Read(@"Y:\dst\existe.txt")), "o outro item foi copiado");
            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(1, job.Snapshot().FilesTotal, "só o que existe entra na conta");
        }

        public static void Job_Copy_FolderCannotBeListed_OneErrorScanGoesOn()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            src.BeforeList = dir => { if (dir == JobAlbumSrc + @"\a") throw new UnauthorizedAccessException("Acesso negado."); };
            Job job = JobRunToEnd(JobCopy(src, m, JobDst, JobAlbumSrc));

            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "um erro, da pasta");
            T.Eq(JobAlbumSrc + @"\a", errors[0].Source.Path, "a pasta que não listou");
            T.True(errors[0].Source.IsDir, "é uma pasta");
            T.Eq(JobAlbumDst + @"\a", errors[0].DestPath, "destino da pasta");
            T.Eq("Acesso negado.", errors[0].Message, "mensagem");
            T.True(errors[0].AccessDenied, "AccessDenied");
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(20, p.FilesTotal, "só o que foi listado entra na conta");
            T.Eq(20, p.Copied, "a raiz e a pasta b foram copiadas");
            foreach (string rel in files.Keys.Where(k => k.StartsWith(@"a\")).ToList()) files.Remove(rel);
            JobAssertCopied(m, files, JobAlbumSrc, JobAlbumDst);
        }

        public static void Job_Copy_DirLink_Skipped()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\p\a.txt", IoBytes(10, 1), JobTime);
            m.AddFile(@"X:\src\p\sub\b.txt", IoBytes(20, 2), JobTime);
            m.AddFile(@"X:\src\p\atalho\alvo.txt", IoBytes(30, 3), JobTime);
            m.AddFile(@"X:\src\p\atalho\mais\outro.txt", IoBytes(40, 4), JobTime);
            m.SetFlags(@"X:\src\p\atalho", ItemFlags.DirLink);
            m.AddDir(JobDst);
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\p"));

            JobProgress p = job.Snapshot();
            T.Eq(1, p.SkippedLinks, "SkippedLinks");
            T.Eq(@"a.txt|sub\|sub\b.txt", JobNames(m, @"Y:\dst\p"), "nem o link nem o que há dentro dele foi copiado");
            T.Eq(2, p.FilesTotal, "o que está atrás do link não entra na conta");
            T.Eq(2, p.Copied, "Copied");
            T.Eq(0, p.Errors, "link pulado não é erro");
            T.Eq(JobState.Finished, p.State, "State");
        }

        public static void Job_Copy_EmptyDirAndZeroByteFile_Created()
        {
            var m = new MemLocation();
            m.AddDir(@"X:\src\p\vazia");
            m.AddFile(@"X:\src\p\zero.txt", new byte[0], JobTime);
            m.AddDir(JobDst);
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\p"));

            T.Eq(@"vazia\|zero.txt", JobNames(m, @"Y:\dst\p"), "pasta vazia e arquivo de zero bytes criados");
            T.True(m.Stat(@"Y:\dst\p\vazia").IsDir, "a pasta vazia é uma pasta");
            T.Eq(0, m.Stat(@"Y:\dst\p\zero.txt").Size, "tamanho zero");
            T.Eq(JobTime, m.Stat(@"Y:\dst\p\zero.txt").ModifiedUtc, "com a data da origem");
            JobProgress p = job.Snapshot();
            T.Eq(1, p.FilesTotal, "só arquivos contam");
            T.Eq(1, p.Copied, "Copied");
            T.Eq(0, p.BytesTotal, "BytesTotal");
            T.Eq(JobState.Finished, p.State, "State");
        }

        // ---- cópia para a própria pasta e para dentro de si mesma ----
        public static void Job_Copy_IntoSameFolder_KeepsBoth()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), x = IoBytes(200, 2), y = IoBytes(300, 3);
            m.AddFile(@"X:\d\a.txt", a, JobTime);
            m.AddFile(@"X:\d\sub\x.txt", x, JobTime);
            m.AddFile(@"X:\d\sub\in\y.txt", y, JobTime);
            Job job = JobRunToEnd(JobCopy(m, m, @"X:\d", @"X:\d\a.txt", @"X:\d\sub"));

            T.Eq(@"a (2).txt|a.txt|sub (2)\|sub (2)\in\|sub (2)\in\y.txt|sub (2)\x.txt|sub\|sub\in\|sub\in\y.txt|sub\x.txt",
                JobNames(m, @"X:\d"), "cada item ganhou uma cópia com contador, ao lado do original");
            T.True(IoSame(a, m.Read(@"X:\d\a (2).txt")), "cópia do arquivo");
            T.True(IoSame(x, m.Read(@"X:\d\sub (2)\x.txt")), "cópia do arquivo da pasta");
            T.True(IoSame(y, m.Read(@"X:\d\sub (2)\in\y.txt")), "cópia do arquivo da subpasta");
            T.True(IoSame(a, m.Read(@"X:\d\a.txt")) && IoSame(x, m.Read(@"X:\d\sub\x.txt")), "originais intactos");
            JobProgress p = job.Snapshot();
            T.Eq(3, p.Copied, "Copied");
            T.Eq(0, p.Errors + p.Conflicts + p.Identical, "sem pendências; o próprio arquivo não conta como igual");
            T.Eq(JobState.Finished, p.State, "State");
        }

        public static void Job_Copy_IntoOwnSubfolder_IsErrorNoRecursion()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\a\f.txt", IoBytes(100, 1), JobTime);
            m.AddFile(@"X:\a\b\g.txt", IoBytes(100, 2), JobTime);
            byte[] solto = IoBytes(50, 3);
            m.AddFile(@"X:\solto.txt", solto, JobTime);
            string before = JobNames(m, @"X:\a");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Job job = JobRunToEnd(JobCopy(m, m, @"X:\a\b", @"X:\a", @"X:\solto.txt"));
            T.True(sw.ElapsedMilliseconds < 2000, "termina em menos de 2 s: " + sw.ElapsedMilliseconds + " ms");

            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "PendingErrors");
            T.Eq("O destino fica dentro da origem.", errors[0].Message, "mensagem");
            T.Eq(@"X:\a", errors[0].Source.Path, "a pasta de origem");
            T.Eq(@"X:\a\b\a", errors[0].DestPath, "o destino recusado");
            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.True(IoSame(solto, m.Read(@"X:\a\b\solto.txt")), "o outro item foi copiado");
            T.Eq(before.Replace("b\\g.txt", "b\\g.txt|b\\solto.txt"), JobNames(m, @"X:\a"), "nada da pasta foi copiado para dentro dela");
            T.Eq(1, job.Snapshot().FilesTotal, "a pasta recusada nem foi percorrida");

            // A própria pasta como destino também é "dentro".
            job = JobRunToEnd(JobCopy(m, m, @"X:\a", @"X:\a"));
            T.Eq(1, job.PendingErrors.Count, "destino igual à pasta de origem");
            T.Eq("O destino fica dentro da origem.", job.PendingErrors[0].Message, "mesma mensagem");
            T.True(m.Stat(@"X:\a\a") == null, "nada foi criado");
        }

        // ---- espaço ----
        public static void Job_Copy_DiskFullDuringWrite_PausesOnce()
        {
            var m = new MemLocation();
            m.FreeSpaceUnknown = true;
            m.SetKind(@"Y:\", DeviceKind.Exclusive);   // um arquivo por vez: o estouro cai sempre no 5º
            JobFlat(m, @"X:\src\lote", 8, 10000);
            m.AddDir(JobDst);
            m.SetCapacity(@"Y:\", 45000);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            List<JobState> states = JobStates(job);
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.Paused, "o trabalho pausa sozinho");

            JobProgress p = job.Snapshot();
            T.Eq(JobTextDiskFull, p.Warning, "Warning");
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "um erro só: os arquivos seguintes esperam");
            T.Eq(JobTextDiskFull, errors[0].Message, "mensagem do erro");
            T.Eq(@"X:\src\lote\f004.bin", errors[0].Source.Path, "no 5º arquivo");
            T.Eq(4, p.Copied, "os 4 primeiros copiados");
            T.Eq(5, p.FilesDone, "FilesDone");
            T.Eq("f000.bin|f001.bin|f002.bin|f003.bin", JobNames(m, @"Y:\dst\lote"), "sem temporário");
            Thread.Sleep(50);
            T.True(r.Thread.IsAlive, "Run() fica esperando na pausa");

            // O disco continua cheio: os arquivos seguintes viram erros comuns, sem pausar de novo.
            job.Resume();
            JobFinish(r);
            p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "termina sem pausar de novo");
            T.True(p.Warning == null, "Resume limpa o aviso");
            T.Eq(4, job.PendingErrors.Count, "um erro por arquivo que não coube");
            T.True(job.PendingErrors.All(e => e.Message == JobTextDiskFull), "todos de disco cheio");
            T.Eq("Running,Paused,Running,Finished", JobStateText(states), "pausou uma vez só");
            JobAssertNoTemp(m, JobDst);
        }

        // Os dois códigos de disco cheio pausam, e a falha embrulhada pela cópia é reconhecida pelo que leva dentro.
        public static void Job_Copy_DiskFull_OtherCodeAndWrappedFailure()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 3, 1000);
            m.AddDir(JobDst);
            var dst = new JobProbe(m);
            dst.BeforeOpenWrite = path =>
            {
                if (path.EndsWith("f001.bin")) throw new IOException("sem espaço no identificador", unchecked((int)0x80070027));
            };
            var job = new Job(JobCopy(m, dst, JobDst, @"X:\src\lote"));
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.Paused, "0x80070027 também pausa");
            T.Eq(JobTextDiskFull, job.Snapshot().Warning, "Warning");
            T.Eq(JobTextDiskFull, job.PendingErrors[0].Message, "mensagem trocada pela do programa");
            job.Resume();
            JobFinish(r);
            T.Eq(1, job.PendingErrors.Count, "só aquele arquivo");

            m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 3, 1000);
            m.AddDir(JobDst);
            dst = new JobProbe(m);
            dst.BeforeOpenWrite = path =>
            {
                if (path.EndsWith("f000.bin"))
                    throw new IOException("Falhou. O arquivo antigo está na Lixeira.", new IOException("disco cheio", unchecked((int)0x80070070)));
                if (path.EndsWith("f001.bin"))
                    throw new IOException("Recusado. O arquivo antigo está na Lixeira.", new UnauthorizedAccessException("Acesso negado."));
            };
            job = new Job(JobCopy(m, dst, JobDst, @"X:\src\lote"));
            r = JobStart(job);
            JobAwait(r, JobState.Paused, "disco cheio por dentro da falha também pausa");
            T.Eq("Falhou. O arquivo antigo está na Lixeira.", job.PendingErrors[0].Message, "a mensagem embrulhada vai como veio");
            job.Resume();
            JobFinish(r);
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(2, errors.Count, "dois erros");
            T.True(!errors[0].AccessDenied, "disco cheio não é acesso negado");
            T.Eq("Recusado. O arquivo antigo está na Lixeira.", errors[1].Message, "mensagem como veio");
            T.True(errors[1].AccessDenied, "acesso negado reconhecido por dentro da falha");
            T.Eq("f002.bin", JobNames(m, @"Y:\dst\lote"), "o terceiro foi copiado");
        }

        public static void Job_Copy_FileLargerThanFree_IsItemError()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\lote\grande.bin", new byte[10 * 1024 * 1024], JobTime);
            JobFlat(m, @"X:\src\lote", 5, 1000);
            m.AddDir(JobDst);
            m.SetCapacity(@"Y:\", 5 * 1024 * 1024);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            JobRunner r = JobStart(job);
            // A contagem pode terminar antes de o arquivo grande ser recusado; aí o trabalho pausa com o aviso de espaço.
            TrWaitUntil(() => job.Snapshot().State == JobState.Paused || !r.Thread.IsAlive, 15000);
            if (job.Snapshot().State == JobState.Paused)
            {
                T.Eq(JobTextNoSpace, job.Snapshot().Warning, "aviso da pausa");
                job.Resume();
            }
            JobFinish(r);

            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "erro só no grande");
            T.Eq(JobTextTooBig, errors[0].Message, "mensagem");
            T.Eq("grande.bin", errors[0].Source.Name, "no arquivo grande");
            T.Eq("f000.bin|f001.bin|f002.bin|f003.bin|f004.bin", JobNames(m, @"Y:\dst\lote"), "os pequenos copiados; nada do grande");
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(5, p.Copied, "Copied");
            T.Eq(6, p.FilesDone, "FilesDone");
            T.Eq(5, m.WriteCount, "o grande nem começou a ser gravado");
        }

        public static void Job_Copy_NotEnoughSpace_AfterCount_Pauses()
        {
            var m = new MemLocation();
            m.SetKind(@"Y:\", DeviceKind.Exclusive);
            m.WriteDelayMs = 10;   // a contagem termina bem antes de a cópia chegar ao fim
            JobFlat(m, @"X:\src\lote", 10, 10000);
            m.AddDir(JobDst);
            m.SetCapacity(@"Y:\", 55000);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.Paused, "pausa ao fim da contagem");
            JobProgress p = job.Snapshot();
            T.Eq(JobTextNoSpace, p.Warning, "Warning");
            T.True(!p.Counting, "a contagem terminou");
            T.Eq(10, p.FilesTotal, "FilesTotal exato");
            T.Eq(0, p.Errors, "a pausa não é erro");

            // Continuar vale: o que cabe é copiado e cada arquivo que não cabe vira erro dele.
            job.Resume();
            T.True(job.Snapshot().Warning == null, "Resume limpa o aviso");
            JobFinish(r);
            p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(5, p.Copied, "couberam 5");
            T.Eq(5, job.PendingErrors.Count, "5 não couberam");
            T.True(job.PendingErrors.All(e => e.Message == JobTextTooBig), "erro de espaço em cada um");
            T.Eq(10, p.FilesDone, "FilesDone");
            JobAssertNoTemp(m, JobDst);
        }

        // Repetir uma cópia grande com o disco quase cheio: o que já está lá (ou seria pulado) não entra na conta do espaço.
        public static void Job_Copy_NotEnoughSpace_IgnoresFilesNotWritten()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 10, 10000);
            m.AddDir(JobDst);
            JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\lote"));
            m.SetCapacity(@"Y:\", 100000 + 5000);   // sobram 5 KB livres, menos que o total da origem
            T.Eq(5000, m.FreeSpace(@"Y:\"), "espaço livre do cenário");

            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            List<JobState> states = JobStates(job);
            JobFinish(JobStart(job));
            T.Eq("Running,Finished", JobStateText(states), "não pausa: todos são iguais");
            T.Eq(10, job.Snapshot().Identical, "Identical");
            T.True(job.Snapshot().Warning == null, "sem aviso");

            // Com "pular", um arquivo diferente também não seria gravado.
            m.AddFile(@"X:\src\lote\f003.bin", IoBytes(20000, 5), JobTime.AddDays(1));
            JobSpec spec = JobCopy(m, m, JobDst, @"X:\src\lote");
            spec.Policy = ConflictPolicy.Skip;
            job = new Job(spec);
            states = JobStates(job);
            JobFinish(JobStart(job));
            T.Eq("Running,Finished", JobStateText(states), "não pausa: o diferente seria pulado");
            T.Eq(9, job.Snapshot().Identical, "os outros 9 iguais");
            T.Eq(10000, m.Stat(@"Y:\dst\lote\f003.bin").Size, "o existente ficou");
        }

        public static void Job_Copy_FreeSpace_NotAskedForEveryFile()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 50, 1000);
            m.AddDir(JobDst);
            m.SetCapacity(@"Y:\", 10 * 1024 * 1024);
            var dst = new JobProbe(m);
            Job job = JobRunToEnd(JobCopy(m, dst, JobDst, @"X:\src\lote"));
            T.Eq(50, job.Snapshot().Copied, "Copied");
            T.True(dst.FreeSpaceCalls >= 1 && dst.FreeSpaceCalls <= 2,
                "espaço livre consultado no começo e ao fim da contagem, não por arquivo: " + dst.FreeSpaceCalls + " consultas");
        }

        // ---- dispositivo que some ----
        public static void Job_Copy_DeviceGoesOffline_WaitsThenResumes()
        {
            var m = new MemLocation();
            m.SetKind(@"Y:\", DeviceKind.Exclusive);
            m.WriteDelayMs = 5;
            JobFlat(m, @"X:\src\lote", 30, 2000);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            List<JobState> states = JobStates(job);
            JobRunner r = JobStart(job);
            T.True(TrWaitUntil(() => job.Snapshot().FilesDone >= 5, 15000), "a cópia começou");
            m.SetOffline(@"Y:\", true);
            JobAwait(r, JobState.WaitingDevice, "espera o dispositivo");
            T.Eq(JobTextDeviceGone, job.Snapshot().Warning, "Warning");
            T.Eq(0, job.PendingErrors.Count, "a queda não vira erro");
            long done = job.Snapshot().FilesDone;
            T.True(done < 30, "parou no meio");

            m.SetOffline(@"Y:\", false);
            JobFinish(r);
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "termina quando o dispositivo volta");
            T.True(p.Warning == null, "aviso limpo");
            T.Eq(30, p.Copied, "tudo copiado");
            T.Eq(30, p.FilesDone, "FilesDone");
            T.Eq(p.BytesTotal, p.BytesDone, "nenhum byte contado duas vezes");
            T.Eq(0, job.PendingErrors.Count, "sem erros");
            T.Eq(JobNames(m, @"X:\src\lote"), JobNames(m, @"Y:\dst\lote"), "destino completo, sem temporário");
            for (int i = 0; i < 30; i++)
            {
                string name = "\\f" + i.ToString("000") + ".bin";
                T.True(IoSame(m.Read(@"X:\src\lote" + name), m.Read(@"Y:\dst\lote" + name)), "conteúdo de " + name);
            }
            T.Eq("Running,WaitingDevice,Running,Finished", JobStateText(states), "estados");
        }

        // A origem cai no meio da listagem de uma pasta grande: a listagem é refeita sem entregar nenhum item duas vezes.
        public static void Job_Copy_SourceOfflineDuringListing_NoDuplicates()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\muitos", 600, 64);   // mais de um bloco de listagem
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            int fell = 0;
            src.AfterChunk = (dir, k) =>
            {
                if (k != 1 || Interlocked.Exchange(ref fell, 1) != 0) return;
                m.SetOffline(@"X:\", true);
                throw new IOException("cabo solto");
            };
            var job = new Job(JobCopy(src, m, JobDst, @"X:\src\muitos"));
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.WaitingDevice, "espera a origem voltar");
            T.Eq(JobTextDeviceGone, job.Snapshot().Warning, "Warning");
            m.SetOffline(@"X:\", false);
            JobFinish(r);

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(600, p.FilesTotal, "cada arquivo contado uma vez");
            T.Eq(600, p.FilesDone, "FilesDone");
            T.Eq(600, p.Copied, "Copied");
            T.Eq(600, m.WriteCount, "cada arquivo gravado uma vez");
            T.Eq(600L * 64, p.BytesDone, "BytesDone");
            T.Eq(0, job.PendingErrors.Count, "a queda não vira erro");
            T.Eq(JobNames(m, @"X:\src\muitos"), JobNames(m, @"Y:\dst\muitos"), "destino completo");
        }

        public static void Job_Cancel_WhileWaitingDevice_Returns()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 5, 1000);
            m.AddDir(JobDst);
            m.SetOffline(@"Y:\", true);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.WaitingDevice, "espera o destino");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            job.Cancel();
            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled assim que Cancel() volta");
            JobFinish(r);
            T.True(sw.ElapsedMilliseconds < Tuning.DevicePollMs, "Run() volta sem esperar a próxima consulta: " + sw.ElapsedMilliseconds + " ms");
            T.Eq(JobState.Cancelled, job.Snapshot().State, "continua Cancelled");
            T.Eq(0, job.PendingErrors.Count, "cancelar não vira erro");
            T.Eq(0, m.WriteCount, "nada gravado");
        }

        // ---- pausa, cancelamento, estado ----
        public static void Job_Pause_Holds_Resume_Continues()
        {
            var m = new MemLocation();
            m.SetKind(@"Y:\", DeviceKind.Exclusive);
            m.WriteDelayMs = 5;
            JobFlat(m, @"X:\src\lote", 30, 2000);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            List<JobState> states = JobStates(job);
            JobRunner r = JobStart(job);
            T.True(TrWaitUntil(() => job.Snapshot().FilesDone >= 3, 15000), "a cópia começou");
            job.Pause();
            T.Eq(JobState.Paused, job.Snapshot().State, "Paused assim que Pause() volta");
            Thread.Sleep(100);   // o arquivo que estava no meio termina
            JobProgress a = job.Snapshot();
            Thread.Sleep(150);
            JobProgress b = job.Snapshot();
            T.Eq(a.FilesDone, b.FilesDone, "nenhum arquivo anda durante a pausa");
            T.Eq(a.BytesDone, b.BytesDone, "nenhum byte anda durante a pausa");
            T.Eq(a.ElapsedSeconds, b.ElapsedSeconds, "o tempo não conta a pausa");
            T.True(b.FilesDone < 30, "pausou no meio");
            T.True(r.Thread.IsAlive, "Run() fica esperando");

            job.Resume();
            JobFinish(r);
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(30, p.Copied, "tudo copiado");
            T.True(p.ElapsedSeconds > 0, "ElapsedSeconds");
            T.Eq("Running,Paused,Running,Finished", JobStateText(states), "um aviso por mudança de estado");
        }

        public static void Job_Pause_BeforeRun_HoldsUntilResume()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 5, 1000);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            job.Pause();
            T.Eq(JobState.Paused, job.Snapshot().State, "pausado na fila");
            job.Resume();
            T.Eq(JobState.Queued, job.Snapshot().State, "de volta à fila");

            job.Pause();
            JobRunner r = JobStart(job);
            Thread.Sleep(150);
            T.Eq(JobState.Paused, job.Snapshot().State, "Run() não tira da pausa");
            T.True(r.Thread.IsAlive, "Run() espera");
            T.True(m.Stat(@"Y:\dst\lote") == null && m.WriteCount == 0, "nada foi tocado no destino");
            job.Resume();
            JobFinish(r);
            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(5, job.Snapshot().Copied, "tudo copiado");
        }

        public static void Job_Copy_Cancel_KeepsFinishedRemovesTemp()
        {
            var m = new MemLocation();
            int size = 2 * Tuning.Block + 100;   // 3 blocos por arquivo: o cancelamento pega um deles no meio
            JobFlat(m, @"X:\src\lote", 10, size);
            m.AddDir(JobDst);
            m.WriteDelayMs = 15;
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            List<JobState> states = JobStates(job);
            JobRunner r = JobStart(job);
            T.True(TrWaitUntil(() => job.Snapshot().FilesDone >= 2 && JobNames(m, JobDst).Contains(Tuning.TempSuffix), 15000),
                "dois arquivos prontos e um no meio");
            job.Cancel();
            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled assim que Cancel() volta");
            JobFinish(r);

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Cancelled, p.State, "State");
            T.True(p.Copied >= 2 && p.Copied < 10, "cancelou no meio: " + p.Copied + " copiados");
            T.Eq(p.Copied, p.FilesDone, "o arquivo interrompido não conta como tratado");
            T.Eq(p.Copied * size, p.BytesDone, "nem os bytes dele");
            T.Eq(0, job.PendingErrors.Count, "cancelar não vira erro");
            JobAssertNoTemp(m, JobDst);
            IList<JournalEntry> entries = job.Journal.Entries;
            T.Eq(p.Copied + 1, entries.Count, "a pasta criada e um arquivo por cópia terminada");
            foreach (JournalEntry e in entries.Where(x => x.Kind == JournalKind.Created))
                T.True(IoSame(m.Read(@"X:\src\lote\" + PathUtil.Name(e.Path)), m.Read(e.Path)), "o que terminou ficou inteiro: " + e.Path);
            T.Eq("Running,Cancelled", JobStateText(states), "estados");

            job.Run();
            T.Eq(p.Copied, job.Snapshot().Copied, "Run() depois de cancelar não faz nada");
        }

        public static void Job_Cancel_BeforeRun_RunReturnsAtOnce()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 5, 1000);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            List<JobState> states = JobStates(job);
            job.Cancel();
            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled sem ter rodado");
            JobFinish(JobStart(job));
            T.Eq(JobState.Cancelled, job.Snapshot().State, "continua Cancelled");
            T.True(m.Stat(@"Y:\dst\lote") == null && m.WriteCount == 0, "nada foi tocado");
            T.Eq("Cancelled", JobStateText(states), "um aviso só");

            // Terminado não há o que cancelar: o trabalho continua Finished, com as pendências dele.
            Job done = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\lote"));
            done.Cancel();
            done.Pause();
            T.Eq(JobState.Finished, done.Snapshot().State, "Finished não vira Cancelled nem Paused");
        }

        // Uma exceção inesperada encerra a passada como erro interno; Run() não lança e nenhum temporário fica.
        public static void Job_Run_UnexpectedFailure_IsInternalError_NoTemp()
        {
            var m = new MemLocation();
            for (int i = 1; i <= 8; i++) m.AddFile(@"X:\src\lote\a" + i + ".bin", IoBytes(10000, i), JobTime);
            m.FailRead(@"X:\src\lote\a4.bin");
            m.AddDir(JobDst);
            m.WriteDelayMs = 200;   // a1, a2 e a3 ainda estão no meio da gravação quando o a4 falha
            var src = new JobProbe(m);
            src.OnlineHook = path => { throw new InvalidOperationException("sonda quebrada"); };
            var job = new Job(JobCopy(src, m, JobDst, @"X:\src\lote"));
            JobFinish(JobStart(job));

            T.Eq(JobState.Finished, job.Snapshot().State, "Finished");
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "um erro");
            T.True(errors[0].Source == null, "sem item: é erro da passada");
            T.Eq("Erro interno: sonda quebrada", errors[0].Message, "mensagem");
            T.True(m.MaxConcurrentWrites > 1, "havia outros arquivos em andamento");
            T.Eq("", JobNames(m, @"Y:\dst\lote"), "nenhum temporário e nenhum arquivo pela metade");
            T.Eq(0, m.WriteCount, "os arquivos em andamento foram abandonados");
        }

        public static void Job_StateChanged_HandlerThrows_DoesNotBreakRun()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 5, 1000);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            int calls = 0;
            job.StateChanged += delegate { Interlocked.Increment(ref calls); throw new InvalidOperationException("ouvinte quebrado"); };
            job.StateChanged += delegate { Interlocked.Increment(ref calls); };
            JobFinish(JobStart(job));
            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(5, job.Snapshot().Copied, "tudo copiado");
            T.Eq(0, job.PendingErrors.Count, "a falha de quem escuta não vira erro da cópia");
            T.Eq(4, calls, "os dois ouvintes foram chamados em Running e em Finished");
        }

        // ---- diário e pasta de destino ----
        public static void Job_Copy_Journal_ListsCreatedDirsAndFiles()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\album\raiz.txt", IoBytes(10, 1), JobTime);
            m.AddFile(@"X:\src\album\a\um.txt", IoBytes(20, 2), JobTime);
            m.AddFile(@"X:\src\album\b\dois.txt", IoBytes(30, 3), JobTime);
            m.AddDir(@"Y:\dst\album\a");   // já existem: album e album\a
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\album"));

            IList<JournalEntry> entries = job.Journal.Entries;
            var dirs = entries.Where(e => e.Kind == JournalKind.CreatedDir).Select(e => e.Path).ToList();
            var created = entries.Where(e => e.Kind == JournalKind.Created).Select(e => e.Path).OrderBy(x => x, StringComparer.Ordinal).ToList();
            T.Eq(@"Y:\dst\album\b", string.Join("|", dirs), "CreatedDir só para a pasta que não existia");
            T.Eq(@"Y:\dst\album\a\um.txt|Y:\dst\album\b\dois.txt|Y:\dst\album\raiz.txt", string.Join("|", created), "Created para cada arquivo");
            T.Eq(4, entries.Count, "nada além disso");
            int dirAt = entries.ToList().FindIndex(e => e.Path == @"Y:\dst\album\b");
            int fileAt = entries.ToList().FindIndex(e => e.Path == @"Y:\dst\album\b\dois.txt");
            T.True(dirAt < fileAt, "a pasta entra antes do que foi copiado para dentro dela");
            JournalEntry f = entries.First(e => e.Path == @"Y:\dst\album\raiz.txt");
            T.Eq(10, f.Size, "tamanho no diário");
            T.Eq(JobTime, f.ModifiedUtc, "data no diário");
            T.True(object.ReferenceEquals(m, job.Journal.Location), "o diário aponta para o destino");
        }

        public static void Job_Copy_DestDirMissing_CreatedWithParents()
        {
            var m = new MemLocation();
            byte[] data = IoBytes(100, 1);
            m.AddFile(@"X:\src\a.txt", data, JobTime);
            m.AddDir(@"Y:\");
            Job job = JobRunToEnd(JobCopy(m, m, @"Y:\novo\sub\dst", @"X:\src\a.txt"));

            T.True(IoSame(data, m.Read(@"Y:\novo\sub\dst\a.txt")), "copiado para a pasta nova");
            IList<JournalEntry> entries = job.Journal.Entries;
            T.Eq(@"CreatedDir Y:\novo|CreatedDir Y:\novo\sub|CreatedDir Y:\novo\sub\dst|Created Y:\novo\sub\dst\a.txt",
                string.Join("|", entries.Select(e => e.Kind + " " + e.Path)), "pastas criadas de cima para baixo, depois o arquivo");
            T.Eq(0, job.PendingErrors.Count, "sem erros");
        }

        // ---- paralelismo ----
        public static void Job_Copy_SmallFilesShared_RunInParallel()
        {
            var m = new MemLocation();   // origem e destino Shared, que é o padrão do MemLocation
            JobFlat(m, @"X:\src\lote", 200, 10 * 1024);
            m.AddDir(JobDst);
            m.WriteDelayMs = 5;
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\lote"));

            T.True(m.MaxConcurrentWrites > 1, "gravações em paralelo: pico de " + m.MaxConcurrentWrites);
            T.True(m.MaxConcurrentWrites <= Tuning.SmallParallel, "no máximo Tuning.SmallParallel: pico de " + m.MaxConcurrentWrites);
            JobProgress p = job.Snapshot();
            T.Eq(200, p.Copied, "Copied");
            T.Eq(200, p.FilesDone, "FilesDone");
            T.Eq(200L * 10 * 1024, p.BytesDone, "BytesDone");
            T.Eq(201, job.Journal.Count, "a pasta e uma entrada por arquivo");
            T.Eq(JobNames(m, @"X:\src\lote"), JobNames(m, @"Y:\dst\lote"), "destino completo, sem temporário");
            for (int i = 0; i < 200; i++)
            {
                string name = "\\f" + i.ToString("000") + ".bin";
                T.True(IoSame(m.Read(@"X:\src\lote" + name), m.Read(@"Y:\dst\lote" + name)), "conteúdo de " + name);
            }
        }

        public static void Job_Copy_SmallFilesExclusive_OneAtATime()
        {
            var m = new MemLocation();
            m.SetKind(@"Y:\", DeviceKind.Exclusive);
            JobFlat(m, @"X:\src\lote", 40, 10 * 1024);
            m.AddDir(JobDst);
            m.WriteDelayMs = 2;
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\lote"));
            T.Eq(1, m.MaxConcurrentWrites, "destino Exclusive: um arquivo por vez");
            T.Eq(40, job.Snapshot().Copied, "Copied");

            m = new MemLocation();
            m.SetKind(@"X:\", DeviceKind.Exclusive);
            JobFlat(m, @"X:\src\lote", 40, 10 * 1024);
            m.AddDir(JobDst);
            m.WriteDelayMs = 2;
            job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\lote"));
            T.Eq(1, m.MaxConcurrentWrites, "origem Exclusive: um arquivo por vez");
            T.Eq(40, job.Snapshot().Copied, "Copied");
        }

        // Um arquivo de Tuning.SmallFile ou mais nunca roda junto com outro do mesmo porte, mesmo entre discos Shared.
        public static void Job_Copy_LargeFiles_OneAtATime_EvenWhenShared()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 4, Tuning.SmallFile);   // exatamente no limite: já contam como grandes
            m.AddDir(JobDst);
            m.WriteDelayMs = 5;
            JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\lote"));
            T.Eq(1, m.MaxConcurrentWrites, "só arquivos no limite: um por vez");

            m = new MemLocation();
            for (int i = 0; i < 40; i++)
                m.AddFile(@"X:\src\lote\f" + i.ToString("000") + ".bin", IoBytes(i % 8 == 3 ? Tuning.SmallFile + 10 : Tuning.SmallFile - 1, i), JobTime);
            m.AddDir(JobDst);
            m.WriteDelayMs = 5;
            var dst = new JobProbe(m);
            Job job = JobRunToEnd(JobCopy(m, dst, JobDst, @"X:\src\lote"));
            T.Eq(40, job.Snapshot().Copied, "Copied");
            T.Eq(1, dst.MaxLargeWriters, "um arquivo grande por vez");
            T.True(m.MaxConcurrentWrites > 1, "os pequenos (um byte abaixo do limite) rodam em paralelo: pico de " + m.MaxConcurrentWrites);
            T.True(m.MaxConcurrentWrites <= Tuning.SmallParallel, "nunca mais que Tuning.SmallParallel em andamento: pico de " + m.MaxConcurrentWrites);
        }

        // Ler à frente só quando a origem é SSD (Shared); o destino não decide. Disco mecânico, pendrive: um pedido por vez.
        public static void Job_Copy_ReadAhead_FollowsSourceKind()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\g.bin", IoBytes(Tuning.LargeFile + 5, 1), JobTime);
            m.AddDir(JobDst);
            m.SetKind(@"Y:\", DeviceKind.Exclusive);
            JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\g.bin"));
            T.True(m.ReadAheadAsked(@"X:\src\g.bin"), "origem SSD, destino exclusivo: lê à frente");

            m = new MemLocation();
            m.AddFile(@"X:\src\g.bin", IoBytes(Tuning.LargeFile + 5, 1), JobTime);
            m.AddDir(JobDst);
            m.SetKind(@"X:\", DeviceKind.Exclusive);
            JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\g.bin"));
            T.Eq(0, m.ReadAheadCount, "origem exclusiva: nunca lê à frente");
            T.Eq(Tuning.LargeFile + 5, m.Read(@"Y:\dst\g.bin").Length, "copiado");
        }

        // ---- progresso ----
        public static void Job_Snapshot_TotalsGrowWhileCounting_ThenExact()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\r", 2, 1000);
            for (int d = 0; d < 4; d++) JobFlat(m, @"X:\src\r\s" + d, 3, 2000);
            m.AddDir(JobDst);
            m.ListDelayMs = 80;
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\r"));
            T.True(!job.Snapshot().Counting && job.Snapshot().FilesTotal == 0, "antes do Run não há contagem");
            JobRunner r = JobStart(job);
            var totals = new List<long>();
            while (r.Thread.IsAlive)
            {
                JobProgress s = job.Snapshot();
                if (s.Counting)
                {
                    T.True(s.FilesDone <= s.FilesTotal && s.BytesDone <= s.BytesTotal, "o feito nunca passa do total conhecido");
                    T.Eq(-1.0, s.EtaSeconds, "sem previsão durante a contagem");
                    if (totals.Count == 0 || totals[totals.Count - 1] != s.FilesTotal) totals.Add(s.FilesTotal);
                }
                Thread.Sleep(2);
            }
            JobFinish(r);

            T.True(totals.Count >= 3, "o total cresceu enquanto contava: " + string.Join(",", totals));
            for (int i = 1; i < totals.Count; i++) T.True(totals[i] > totals[i - 1], "o total só cresce: " + string.Join(",", totals));
            JobProgress p = job.Snapshot();
            T.True(!p.Counting, "contagem terminada");
            T.Eq(14, p.FilesTotal, "FilesTotal exato");
            T.Eq(2 * 1000 + 12 * 2000, p.BytesTotal, "BytesTotal exato");
            T.Eq(14, p.FilesDone, "FilesDone");
            T.Eq(p.BytesTotal, p.BytesDone, "BytesDone");
        }

        public static void Job_Snapshot_SpeedEtaAndElapsed()
        {
            var m = new MemLocation();
            m.SetKind(@"Y:\", DeviceKind.Exclusive);
            m.WriteDelayMs = 5;
            JobFlat(m, @"X:\src\lote", 40, 100 * 1024);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            JobRunner r = JobStart(job);
            JobProgress mid = null;
            TrWaitUntil(() =>
            {
                JobProgress s = job.Snapshot();
                if (s.State == JobState.Running && !s.Counting && s.SpeedNow > 0 && s.FilesDone < 40) mid = s;
                return mid != null || !r.Thread.IsAlive;
            }, 15000);
            JobFinish(r);

            T.True(mid != null, "um retrato no meio da cópia, com velocidade");
            T.Eq((mid.BytesTotal - mid.BytesDone) / mid.SpeedNow, mid.EtaSeconds, "previsão = o que falta dividido pela velocidade de agora");
            T.True(mid.CurrentName != null && mid.CurrentName.EndsWith(".bin"), "CurrentName: " + mid.CurrentName);
            JobProgress p = job.Snapshot();
            long bytes = 40L * 100 * 1024;
            T.True(p.ElapsedSeconds > 0, "ElapsedSeconds");
            T.True(Math.Abs(p.SpeedAvg * p.ElapsedSeconds - bytes) < 1, "SpeedAvg = bytes transferidos sobre o tempo rodando");
            T.True(p.CurrentName == null, "terminado, nenhum arquivo em andamento");
        }

        // ---- título ----
        public static void Job_Title_And_JournalTitle()
        {
            var m = new MemLocation();
            m.SetOffline(@"X:\", true);   // criar o trabalho não toca em nenhum dispositivo
            m.SetOffline(@"C:\", true);
            JobSpec spec = JobCopy(m, m, @"C:\OneDrive\Fotos\iPhone16", @"X:\DCIM\202601_a", @"X:\DCIM\202601_b", @"X:\DCIM\202601_c");
            var job = new Job(spec);
            T.Eq(@"202601_a +2 → Fotos\iPhone16", job.Title, "Title");
            T.Eq("copiar 3 itens", job.Journal.Title, "Journal.Title");
            T.True(object.ReferenceEquals(spec, job.Spec), "Spec");
            T.True(object.ReferenceEquals(m, job.Journal.Location), "o diário aponta para o destino");
            T.Eq(0, job.Journal.Count, "diário vazio");

            job = new Job(JobCopy(m, m, @"C:\OneDrive\Fotos\iPhone16", @"X:\DCIM\202601_a"));
            T.Eq(@"202601_a → Fotos\iPhone16", job.Title, "Title com um item");
            T.Eq("copiar 1 item", job.Journal.Title, "Journal.Title com um item");

            T.Eq(@"202601_a → C:\Fotos", new Job(JobCopy(m, m, @"C:\Fotos", @"X:\DCIM\202601_a")).Title, "destino logo abaixo da raiz");
            T.Eq(@"202601_a → C:\", new Job(JobCopy(m, m, @"C:\", @"X:\DCIM\202601_a")).Title, "destino na raiz");
        }

        public static void Job_Ctor_RejectsIncompleteSpec()
        {
            var m = new MemLocation();
            T.Throws<ArgumentNullException>(() => new Job(null), "sem JobSpec");
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Copy, Dest = m, DestDir = JobDst, SourcePaths = new List<string>() }),
                "copiar sem origem");
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Move, Source = m, DestDir = JobDst, SourcePaths = new List<string>() }),
                "mover sem destino");
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Move, Source = m, Dest = m, SourcePaths = new List<string>() }),
                "mover sem pasta de destino");
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, DestDir = JobDst }), "copiar sem caminhos");
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Delete, Source = m }), "excluir sem caminhos");
            T.Throws<ArgumentException>(() => new Job(new JobSpec { Kind = JobKind.Delete, SourcePaths = new List<string>() }), "excluir sem origem");
            JobSpec pairs = JobDelete(m, false, @"X:\a");
            pairs.Pairs = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(@"X:\a", @"Y:\b") };
            T.Throws<ArgumentException>(() => new Job(pairs), "excluir não aceita pares");

            // Excluir dispensa o destino; pares dispensam SourcePaths e DestDir.
            T.Eq(JobState.Queued, new Job(JobDelete(m, false, @"X:\a")).Snapshot().State, "excluir sem Dest nem DestDir");
            T.Eq(JobState.Queued, new Job(JobPairs(JobKind.Move, m, m, @"X:\a", @"Y:\b")).Snapshot().State, "pares sem SourcePaths nem DestDir");
        }

        // ---- mover, excluir e pares ----
        static JobSpec JobMove(ILocation source, ILocation dest, string destDir, params string[] sources)
        {
            JobSpec spec = JobCopy(source, dest, destDir, sources);
            spec.Kind = JobKind.Move;
            return spec;
        }

        static JobSpec JobDelete(ILocation source, bool permanent, params string[] sources)
        {
            return new JobSpec { Kind = JobKind.Delete, Source = source, SourcePaths = new List<string>(sources), Permanent = permanent };
        }

        // fromTo: origem, destino, origem, destino, ...
        static JobSpec JobPairs(JobKind kind, ILocation source, ILocation dest, params string[] fromTo)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < fromTo.Length; i += 2) pairs.Add(new KeyValuePair<string, string>(fromTo[i], fromTo[i + 1]));
            return new JobSpec { Kind = kind, Source = source, Dest = dest, Pairs = pairs };
        }

        // "Tipo [origem>]caminho" de cada entrada, na ordem do diário.
        static string JobJournalText(Job job)
        {
            return string.Join("|", job.Journal.Entries.Select(e => e.Kind + " " + (e.From == null ? "" : e.From + ">") + e.Path));
        }

        static string JobSortedJournalText(Job job)
        {
            return string.Join("|", job.Journal.Entries.Select(e => e.Kind + " " + (e.From == null ? "" : e.From + ">") + e.Path)
                .OrderBy(x => x, StringComparer.Ordinal));
        }

        static string JobErrorsText(Job job)
        {
            return string.Join("|", job.PendingErrors.Select(e => (e.Source == null ? "" : e.Source.Path) + ": " + e.Message));
        }

        // Entrada de quem só renomeou, criou pasta ou mandou para a Lixeira: sem tamanho e sem data.
        static void JobAssertNoSizeNoDate(JournalEntry e)
        {
            T.Eq(0, e.Size, "sem tamanho: " + e.Path);
            T.Eq(default(DateTime), e.ModifiedUtc, "sem data: " + e.Path);
        }

        public static void Move_SameVolume_RenamesNoCopy()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2), c = IoBytes(300, 3);
            m.AddFile(@"X:\src\a.txt", a, JobTime);
            m.AddFile(@"X:\src\pasta\b.txt", b, JobTime);
            m.AddFile(@"X:\src\pasta\sub\c.txt", c, JobTime);
            m.AddDir(@"X:\dst");
            var job = new Job(JobMove(m, m, @"X:\dst", @"X:\src\a.txt", @"X:\src\pasta"));
            List<JobState> states = JobStates(job);
            JobFinish(JobStart(job));

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq("Running,Finished", JobStateText(states), "estados");
            T.Eq(0, m.WriteCount, "nenhuma gravação: só renomeou");
            T.Eq("", JobNames(m, @"X:\src"), "a origem saiu");
            T.Eq(@"a.txt|pasta\|pasta\b.txt|pasta\sub\|pasta\sub\c.txt", JobNames(m, @"X:\dst"), "tudo no destino");
            T.True(IoSame(a, m.Read(@"X:\dst\a.txt")) && IoSame(b, m.Read(@"X:\dst\pasta\b.txt")) && IoSame(c, m.Read(@"X:\dst\pasta\sub\c.txt")),
                "conteúdo intacto");
            T.Eq(@"Moved X:\src\a.txt>X:\dst\a.txt|Moved X:\src\pasta>X:\dst\pasta", JobJournalText(job), "uma entrada Moved por item de topo");
            foreach (JournalEntry e in job.Journal.Entries)
            {
                JobAssertNoSizeNoDate(e);
                T.True(e.RecycleToken == null, "sem token: " + e.Path);
            }
            T.True(!p.Counting, "sem contagem");
            T.Eq(2, p.FilesTotal, "FilesTotal é o número de raízes");
            T.Eq(2, p.FilesDone, "FilesDone");
            T.Eq(0, p.Errors + p.Conflicts, "sem erros nem conflitos");
            T.True(p.CurrentName == null, "nenhum item em andamento");

            // A pasta de destino que não existe é criada, e isso vai para o diário.
            m.AddFile(@"X:\src\z.txt", a, JobTime);
            job = JobRunToEnd(JobMove(m, m, @"X:\novo\fundo", @"X:\src\z.txt"));
            T.Eq(@"CreatedDir X:\novo|CreatedDir X:\novo\fundo|Moved X:\src\z.txt>X:\novo\fundo\z.txt", JobJournalText(job), "pastas criadas e o item");
            T.True(IoSame(a, m.Read(@"X:\novo\fundo\z.txt")), "chegou");
            T.Eq(0, m.WriteCount, "ainda nenhuma gravação");
        }

        public static void Move_SameVolume_ExistingDifferent_Conflict()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            Job job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\a.txt"));   // Policy padrão: AskAtEnd

            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            IList<Conflict> pending = job.PendingConflicts;
            T.Eq(1, pending.Count, "PendingConflicts");
            T.Eq(@"X:\src\a.txt", pending[0].Source.Path, "origem do conflito");
            T.Eq(@"X:\dst\a.txt", pending[0].DestPath, "destino do conflito");
            T.Eq(77, pending[0].Existing.Size, "o existente");
            T.True(IoSame(novo, m.Read(@"X:\src\a.txt")), "a origem fica");
            T.True(IoSame(velho, m.Read(@"X:\dst\a.txt")), "o existente fica");
            T.Eq(0, job.Journal.Count, "diário vazio");
            T.Eq(0, job.PendingErrors.Count, "conflito não é erro");
            T.Eq(1, job.Snapshot().FilesDone, "o conflito conta como tratado");

            // "Pular": a origem fica, sem conflito.
            JobSpec spec = JobMove(m, m, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Skip;
            job = JobRunToEnd(spec);
            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count + job.Journal.Count, "pulado: nada pendente, nada no diário");
            T.True(IoSame(novo, m.Read(@"X:\src\a.txt")) && IoSame(velho, m.Read(@"X:\dst\a.txt")), "os dois como estavam");

            // "Manter os dois": a origem chega com outro nome.
            spec = JobMove(m, m, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.KeepBoth;
            job = JobRunToEnd(spec);
            T.Eq(@"Moved X:\src\a.txt>X:\dst\a (2).txt", JobJournalText(job), "Moved com o nome novo");
            T.True(m.Stat(@"X:\src\a.txt") == null, "a origem saiu");
            T.True(IoSame(novo, m.Read(@"X:\dst\a (2).txt")) && IoSame(velho, m.Read(@"X:\dst\a.txt")), "os dois no destino");
            T.Eq(0, m.WriteCount + m.RecycledCount, "nada gravado, nada na Lixeira");
        }

        // O destino já tem a pasta: os filhos são movidos para dentro dela, um nível por vez.
        public static void Move_SameVolume_ExistingFolder_MergesChildren()
        {
            var m = new MemLocation();
            byte[] um = IoBytes(10, 1), dois = IoBytes(20, 2), tres = IoBytes(30, 3), la = IoBytes(40, 4), fundoLa = IoBytes(50, 5);
            m.AddFile(@"X:\src\a\um.txt", um, JobTime);
            m.AddFile(@"X:\src\a\nova\dois.txt", dois, JobTime);
            m.AddFile(@"X:\src\a\fundo\tres.txt", tres, JobTime);
            m.AddDir(@"X:\src\a\vazia");
            m.AddFile(@"X:\dst\a\la.txt", la, TrOldModified);
            m.AddFile(@"X:\dst\a\fundo\outro.txt", fundoLa, TrOldModified);
            m.AddDir(@"X:\dst\a\vazia");
            Job job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\a"));

            T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, "sem erros nem conflitos: " + JobErrorsText(job));
            T.Eq("", JobNames(m, @"X:\src"), "a pasta de origem sumiu, com as subpastas mescladas");
            T.Eq(@"a\|a\fundo\|a\fundo\outro.txt|a\fundo\tres.txt|a\la.txt|a\nova\|a\nova\dois.txt|a\um.txt|a\vazia\", JobNames(m, @"X:\dst"),
                "os filhos entraram na pasta que já existia");
            T.True(IoSame(la, m.Read(@"X:\dst\a\la.txt")) && IoSame(fundoLa, m.Read(@"X:\dst\a\fundo\outro.txt")), "o que já estava lá continua");
            T.True(IoSame(um, m.Read(@"X:\dst\a\um.txt")) && IoSame(dois, m.Read(@"X:\dst\a\nova\dois.txt")) && IoSame(tres, m.Read(@"X:\dst\a\fundo\tres.txt")),
                "os movidos chegaram inteiros");
            T.Eq(@"Moved X:\src\a\fundo\tres.txt>X:\dst\a\fundo\tres.txt|Moved X:\src\a\nova>X:\dst\a\nova|Moved X:\src\a\um.txt>X:\dst\a\um.txt"
                + @"|RemovedDir X:\src\a|RemovedDir X:\src\a\fundo|RemovedDir X:\src\a\vazia",
                JobSortedJournalText(job), "Moved para cada item renomeado e RemovedDir para cada pasta da origem esvaziada e removida");
            T.Eq(0, m.WriteCount, "nenhuma gravação");
            T.Eq(1, job.Snapshot().FilesTotal, "FilesTotal é o número de raízes");
            T.Eq(1, job.Snapshot().FilesDone, "FilesDone");

            // Um filho em conflito fica, e por isso a pasta de origem também fica.
            m.AddFile(@"X:\src\a\la.txt", IoBytes(41, 6), JobTime);
            m.AddFile(@"X:\src\a\mais.txt", um, JobTime);
            job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\a"));
            T.Eq(1, job.PendingConflicts.Count, "o filho que já existe diferente é conflito");
            T.Eq(@"a\|a\la.txt", JobNames(m, @"X:\src"), "a origem do conflito fica, dentro da pasta dela");
            T.True(IoSame(la, m.Read(@"X:\dst\a\la.txt")), "o existente intacto");
            T.True(m.Stat(@"X:\dst\a\mais.txt") != null, "o outro filho foi movido");
        }

        public static void Move_SameVolume_IntoSameFolder_NoOp()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
            m.AddFile(@"X:\src\a.txt", a, JobTime);
            m.AddFile(@"X:\src\pasta\b.txt", b, JobTime);
            Job job = JobRunToEnd(JobMove(m, m, @"X:\src", @"X:\src\a.txt", @"X:\src\pasta"));

            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(0, job.Journal.Count, "diário vazio");
            T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, "nada pendente");
            T.Eq(@"a.txt|pasta\|pasta\b.txt", JobNames(m, @"X:\src"), "nada mudou");
            T.True(IoSame(a, m.Read(@"X:\src\a.txt")) && IoSame(b, m.Read(@"X:\src\pasta\b.txt")), "conteúdo intacto");
            T.Eq(0, m.WriteCount + m.RecycledCount, "nada gravado, nada na Lixeira");
            T.Eq(2, job.Snapshot().FilesDone, "os dois contam como tratados");

            // Mesmo que o provedor não reconheça o volume: a origem nunca é copiada para o lado e apagada.
            var probe = new JobProbe(m);
            probe.SameVolumeHook = (x, y) => false;
            job = JobRunToEnd(JobMove(probe, probe, @"X:\src", @"X:\src\a.txt", @"X:\src\pasta"));
            T.Eq(@"a.txt|pasta\|pasta\b.txt", JobNames(m, @"X:\src"), "nada mudou");
            T.Eq(0, job.Journal.Count + job.PendingErrors.Count + m.WriteCount, "diário vazio, sem erros, nada gravado");
        }

        public static void Move_SameVolume_IntoOwnSubfolder_IsError()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\p\a.txt", IoBytes(10, 1), JobTime);
            m.AddDir(@"X:\src\p\dentro");
            Job job = JobRunToEnd(JobMove(m, m, @"X:\src\p\dentro", @"X:\src\p"));
            T.Eq(@"X:\src\p: O destino fica dentro da origem.", JobErrorsText(job), "erro");
            T.Eq(@"p\|p\a.txt|p\dentro\", JobNames(m, @"X:\src"), "nada mudou");
            T.Eq(0, job.Journal.Count, "diário vazio");

            job = JobRunToEnd(JobMove(m, m, @"X:\src\p", @"X:\src\p"));
            T.Eq(@"X:\src\p: O destino fica dentro da origem.", JobErrorsText(job), "a pasta para dentro dela mesma");
            T.Eq(@"p\|p\a.txt|p\dentro\", JobNames(m, @"X:\src"), "nada mudou de novo");
        }

        public static void Move_SameVolume_FileVersusFolder_IsError()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\nome", IoBytes(10, 1), JobTime);
            m.AddFile(@"X:\src\pasta\um.txt", IoBytes(30, 3), JobTime);
            m.AddFile(@"X:\dst\nome\guardado.txt", IoBytes(5, 6), TrOldModified);
            m.AddFile(@"X:\dst\pasta", IoBytes(6, 7), TrOldModified);
            JobSpec spec = JobMove(m, m, @"X:\dst", @"X:\src\nome", @"X:\src\pasta");
            spec.Policy = ConflictPolicy.Replace;   // nem "substituir" troca um tipo pelo outro
            Job job = JobRunToEnd(spec);
            T.Eq(@"X:\src\nome: Já existe uma pasta com o nome deste arquivo.|X:\src\pasta: Já existe um arquivo com o nome desta pasta.",
                JobErrorsText(job), "erros");
            T.Eq(0, job.PendingConflicts.Count + job.Journal.Count + m.RecycledCount, "não é conflito, nada no diário nem na Lixeira");
            T.Eq(@"nome|pasta\|pasta\um.txt", JobNames(m, @"X:\src"), "a origem fica");
            T.Eq(@"nome\|nome\guardado.txt|pasta", JobNames(m, @"X:\dst"), "o destino fica");
        }

        // Um link de pasta na origem nunca é mesclado: mesclar tiraria os arquivos de dentro do alvo dele.
        public static void Move_SameVolume_DirLinkOverExistingFolder_Skipped()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\elo\alvo.txt", IoBytes(30, 3), JobTime);
            m.SetFlags(@"X:\src\elo", ItemFlags.DirLink);
            m.AddFile(@"X:\dst\elo\la.txt", IoBytes(5, 1), TrOldModified);
            Job job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\elo"));
            T.Eq(1, job.Snapshot().SkippedLinks, "SkippedLinks");
            T.Eq(0, job.PendingErrors.Count + job.Journal.Count, "sem erro, nada no diário");
            T.Eq(@"elo\|elo\alvo.txt", JobNames(m, @"X:\src"), "o link e o alvo dele intactos");
            T.Eq(@"elo\|elo\la.txt", JobNames(m, @"X:\dst"), "o destino intacto");

            // Sem nada no caminho, o link em si é renomeado, como qualquer item.
            m.DeletePermanent(@"X:\dst\elo");
            job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\elo"));
            T.Eq(@"Moved X:\src\elo>X:\dst\elo", JobJournalText(job), "o link foi movido");
            T.True((m.Stat(@"X:\dst\elo").Flags & ItemFlags.DirLink) != 0, "continua sendo link");
        }

        // O antigo é posto de lado na própria pasta, a origem entra, e só então o antigo vai para a Lixeira: ele nunca
        // deixa de estar na pasta enquanto a origem não entrou.
        public static void Move_SameVolume_Replace_OldGoesToBin_TokenInMovedEntry()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            string aside = @"X:\dst\a.txt" + Tuning.AsideSuffix;
            var probe = new JobProbe(m);
            var steps = new List<string>();
            probe.BeforeRename = (from, to) => steps.Add("renomear " + from + ">" + to);
            probe.BeforeRecycle = paths => { steps.Add("lixeira " + string.Join(",", paths)); return null; };
            JobSpec spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);

            T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"renomear X:\dst\a.txt>" + aside + @"|renomear X:\src\a.txt>X:\dst\a.txt|lixeira " + aside, string.Join("|", steps),
                "a ordem: o antigo de lado, a origem no lugar, o antigo para a Lixeira");
            T.Eq(@"Moved X:\src\a.txt>X:\dst\a.txt", JobJournalText(job), "diário");
            JournalEntry e = job.Journal.Entries[0];
            T.True(!string.IsNullOrEmpty(e.RecycleToken), "a entrada Moved leva o token do antigo");
            JobAssertNoSizeNoDate(e);
            T.True(m.Stat(@"X:\src\a.txt") == null, "a origem saiu");
            T.Eq("a.txt", JobNames(m, @"X:\dst"), "só o novo, nenhum temporário");
            T.True(IoSame(novo, m.Read(@"X:\dst\a.txt")), "o novo está no destino");
            T.Eq(1, m.RecycledCount, "o antigo está na Lixeira");
            T.Eq(0, m.WriteCount, "nenhuma gravação");
            m.DeletePermanent(@"X:\dst\a.txt");
            m.Restore(e.RecycleToken, @"X:\dst\a.txt");
            T.True(IoSame(velho, m.Read(@"X:\dst\a.txt")), "o token devolve o antigo, com o nome de verdade");

            // A Lixeira não leva o antigo: a origem já entrou; o antigo fica ao lado e o item diz onde.
            m.AddFile(@"X:\src\b.txt", novo, JobTime);
            m.AddFile(@"X:\dst\b.txt", velho, TrOldModified);
            m.KeepOnRecycle(@"X:\dst\b.txt" + Tuning.AsideSuffix);
            spec = JobMove(m, m, @"X:\dst", @"X:\src\b.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(@"X:\src\b.txt: Movido, mas o arquivo antigo ficou ao lado com o nome b.txt" + Tuning.AsideSuffix
                + ". Não foi possível enviar para a Lixeira.", JobErrorsText(job), "erro do item");
            T.Eq(@"Moved X:\src\b.txt>X:\dst\b.txt", JobJournalText(job), "diário");
            T.True(job.Journal.Entries[0].RecycleToken == null, "sem token: o antigo não foi para a Lixeira");
            T.True(m.Stat(@"X:\src\b.txt") == null && IoSame(novo, m.Read(@"X:\dst\b.txt")), "a origem entrou");
            T.True(IoSame(velho, m.Read(@"X:\dst\b.txt" + Tuning.AsideSuffix)), "o antigo está inteiro, com o nome provisório");

            // A Lixeira lança: o mesmo.
            m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            probe = new JobProbe(m);
            probe.BeforeRecycle = paths => { throw new IOException("a Lixeira não respondeu"); };
            spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(@"X:\src\a.txt: Movido, mas o arquivo antigo ficou ao lado com o nome a.txt" + Tuning.AsideSuffix
                + ". a Lixeira não respondeu", JobErrorsText(job), "erro do item");
            T.Eq(@"Moved X:\src\a.txt>X:\dst\a.txt", JobJournalText(job), "diário");
            T.True(job.Journal.Entries[0].RecycleToken == null, "sem token");
            T.True(IoSame(novo, m.Read(@"X:\dst\a.txt")) && IoSame(velho, m.Read(aside)), "o novo no lugar e o antigo ao lado");

            // A Lixeira apaga de vez (o usuário aceitou o aviso do Windows): sem token e sem erro.
            m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            probe = new JobProbe(m);
            MemLocation mem = m;
            probe.BeforeRecycle = paths =>
            {
                foreach (string p in paths) mem.DeletePermanent(p);
                return new List<string>(new string[paths.Count]);
            };
            spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"Moved X:\src\a.txt>X:\dst\a.txt", JobJournalText(job), "diário");
            T.True(job.Journal.Entries[0].RecycleToken == null, "sem token");
            T.Eq("a.txt", JobNames(m, @"X:\dst"), "só o novo");

            // Sem Lixeira: o antigo sai de lado, o novo entra e só então o antigo é apagado.
            m = new MemLocation();
            m.RecycleSupported = false;
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            spec = JobMove(m, m, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"Moved X:\src\a.txt>X:\dst\a.txt", JobJournalText(job), "diário");
            T.True(job.Journal.Entries[0].RecycleToken == null, "sem token");
            T.Eq("a.txt", JobNames(m, @"X:\dst"), "só o novo, nenhum temporário");
            T.True(IoSame(novo, m.Read(@"X:\dst\a.txt")), "o novo está no destino");
            T.Eq("", JobNames(m, @"X:\src"), "a origem saiu");

            // Sem Lixeira e a origem não entra: o antigo volta para o lugar.
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            probe = new JobProbe(m);
            probe.BeforeRename = (from, to) => { if (from == @"X:\src\a.txt") throw new IOException("em uso"); };
            spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(@"X:\src\a.txt: em uso", JobErrorsText(job), "erro do item");
            T.Eq("a.txt", JobNames(m, @"X:\dst"), "o antigo voltou, nenhum temporário");
            T.True(IoSame(velho, m.Read(@"X:\dst\a.txt")) && IoSame(novo, m.Read(@"X:\src\a.txt")), "os dois como estavam");
            T.Eq(0, job.Journal.Count, "diário vazio");
        }

        // Com a Lixeira, se a origem não entra no lugar, o antigo volta para o nome dele sem nunca ter ido para a Lixeira.
        public static void Move_SameVolume_Replace_RenameFails_OldRestored()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            var probe = new JobProbe(m);
            probe.BeforeRename = (from, to) => { if (from == @"X:\src\a.txt") throw new UnauthorizedAccessException("acesso negado"); };
            JobSpec spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "um erro");
            T.Eq("acesso negado", errors[0].Message, "mensagem");
            T.True(errors[0].AccessDenied, "AccessDenied");
            T.True(IoSame(velho, m.Read(@"X:\dst\a.txt")) && IoSame(novo, m.Read(@"X:\src\a.txt")), "os dois como estavam");
            T.Eq("a.txt", JobNames(m, @"X:\dst"), "nenhum temporário");
            T.Eq(0, probe.RecycleSizes.Count, "a Lixeira nem foi chamada");
            T.Eq(0, m.RecycledCount, "nada na Lixeira");
            T.Eq(0, job.Journal.Count, "diário vazio");

            // Nem a volta dá certo: o antigo continua na pasta, com o nome provisório, e a mensagem diz qual é.
            m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            string aside = @"X:\dst\a.txt" + Tuning.AsideSuffix;
            probe = new JobProbe(m);
            probe.BeforeRename = (from, to) => { if (from == @"X:\src\a.txt" || from == aside) throw new IOException("em uso"); };
            spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(@"X:\src\a.txt: em uso O arquivo antigo ficou com o nome a.txt" + Tuning.AsideSuffix + ".", JobErrorsText(job), "erro do item");
            T.True(IoSame(velho, m.Read(aside)) && IoSame(novo, m.Read(@"X:\src\a.txt")), "nenhum dos dois se perdeu");
            T.Eq(0, probe.RecycleSizes.Count + m.RecycledCount, "nada na Lixeira");
            T.Eq(0, job.Journal.Count, "diário vazio");
        }

        // O antigo que ficou de lado (a Lixeira não o levou) não pode ter o nome que uma cópia abre como temporário: uma
        // cópia posterior do mesmo nome, com substituir, não toca nele.
        public static void Move_SameVolume_Replace_AsideLeft_LaterCopyKeepsIt()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2), terceiro = IoBytes(55, 3);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            var probe = new JobProbe(m);
            probe.BeforeRecycle = paths =>
            {
                var refused = new List<string>();
                foreach (string p in paths) refused.Add(RecycleBin.NotDeleted);
                return refused;
            };
            JobSpec spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.Eq(1, job.PendingErrors.Count, "o item avisa onde o antigo ficou: " + JobErrorsText(job));
            string aside = null;
            foreach (string name in JobNames(m, @"X:\dst").Split('|')) if (name != "a.txt") aside = @"X:\dst\" + name;
            T.True(aside != null && IoSame(velho, m.Read(aside)), "o antigo está ao lado, inteiro");

            // Outra cópia de a.txt para a mesma pasta, substituindo.
            m.AddFile(@"X:\src2\a.txt", terceiro, JobTime);
            spec = JobCopy(m, m, @"X:\dst", @"X:\src2\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, "a cópia terminou: " + JobErrorsText(job));
            T.True(IoSame(terceiro, m.Read(@"X:\dst\a.txt")), "a cópia entrou");
            T.True(m.Stat(aside) != null && IoSame(velho, m.Read(aside)), "o antigo de lado continua inteiro");
            T.True(!aside.EndsWith(Tuning.TempSuffix, StringComparison.OrdinalIgnoreCase), "não tem o nome do temporário: " + aside);
            T.True(aside != PathUtil.ShortTemp(@"X:\dst\a.txt"), "nem o nome curto do temporário");
        }

        public static void Move_SameVolume_RenameNotSameDevice_FallsBackToCopy()
        {
            var m = new MemLocation();
            byte[] b = IoBytes(200, 2), c = IoBytes(300, 3);
            m.AddFile(@"X:\src\pasta\b.txt", b, JobTime);
            m.AddFile(@"X:\src\pasta\sub\c.txt", c, JobTime);
            m.AddDir(@"X:\dst");
            m.RenameNotSameDevice(1);   // uma junção no caminho: parecia o mesmo volume e não era
            Job job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\pasta"));

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(2, m.WriteCount, "os arquivos foram copiados");
            T.Eq("", JobNames(m, @"X:\src"), "a origem saiu, com as pastas");
            T.True(IoSame(b, m.Read(@"X:\dst\pasta\b.txt")) && IoSame(c, m.Read(@"X:\dst\pasta\sub\c.txt")), "destino completo");
            T.Eq(@"CreatedDir X:\dst\pasta|CreatedDir X:\dst\pasta\sub|Moved X:\src\pasta\b.txt>X:\dst\pasta\b.txt|Moved X:\src\pasta\sub\c.txt>X:\dst\pasta\sub\c.txt"
                + @"|RemovedDir X:\src\pasta|RemovedDir X:\src\pasta\sub",
                JobSortedJournalText(job), "diário do método de cópia");
            T.Eq(2, p.FilesTotal, "FilesTotal passa a ser o da contagem");
            T.Eq(2, p.FilesDone, "FilesDone");
            T.Eq(2, m.FlushedCloses, "cópia durável");

            // A falha num filho de uma mescla: só ele vai pela cópia, e a pasta de origem some no fim.
            m = new MemLocation();
            m.AddFile(@"X:\src\a\um.txt", b, JobTime);
            m.AddFile(@"X:\dst\a\la.txt", c, TrOldModified);
            m.RenameNotSameDevice(1);
            job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\a"));
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"Moved X:\src\a\um.txt>X:\dst\a\um.txt|RemovedDir X:\src\a", JobJournalText(job), "diário");
            T.Eq(b.Length, job.Journal.Entries[0].Size, "entrada de cópia: com tamanho");
            T.Eq("", JobNames(m, @"X:\src"), "a pasta de origem sumiu");
            T.Eq(@"a\|a\la.txt|a\um.txt", JobNames(m, @"X:\dst"), "destino");
        }

        public static void Move_CrossVolume_CopiesThenDeletesSource()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobAlbumSrc + @"\vazia");
            m.AddFile(@"X:\fotos\fica.txt", IoBytes(5, 1), JobTime);
            m.AddDir(JobDst);
            var job = new Job(JobMove(m, m, JobDst, JobAlbumSrc));
            JobFinish(JobStart(job));

            long bytes = files.Values.Sum(d => (long)d.Length);
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, "sem erros nem conflitos: " + JobErrorsText(job));
            T.Eq("fica.txt", JobNames(m, @"X:\fotos"), "a origem sumiu, com as pastas; o que não era dela fica");
            T.Eq(40, p.FilesTotal, "FilesTotal");
            T.Eq(40, p.FilesDone, "FilesDone");
            T.Eq(40, p.Copied, "Copied");
            T.Eq(bytes, p.BytesDone, "BytesDone");
            foreach (KeyValuePair<string, byte[]> f in files)
                T.True(IoSame(f.Value, m.Read(JobAlbumDst + "\\" + f.Key)), "conteúdo de " + f.Key);
            T.True(m.Stat(JobAlbumDst + @"\vazia") != null, "a pasta vazia também foi");
            JobAssertNoTemp(m, JobDst);
            T.Eq(40, m.FlushedCloses, "todo arquivo é descarregado no disco antes de a origem sumir");

            IList<JournalEntry> entries = job.Journal.Entries;
            T.Eq(40, entries.Count(e => e.Kind == JournalKind.Moved), "uma entrada Moved por arquivo");
            T.Eq(5, entries.Count(e => e.Kind == JournalKind.CreatedDir), "as pastas criadas");
            T.Eq(5, entries.Count(e => e.Kind == JournalKind.RemovedDir), "as pastas da origem removidas");
            T.Eq(50, entries.Count, "nenhuma entrada Created ou Replaced");
            JournalEntry one = entries.First(e => e.Path == JobAlbumDst + @"\a\f13.bin");
            T.Eq(JobAlbumSrc + @"\a\f13.bin", one.From, "From");
            T.Eq(files[@"a\f13.bin"].Length, one.Size, "tamanho como a cópia gravou");
            T.Eq(JobTime.AddMinutes(13), one.ModifiedUtc, "data como a cópia gravou");
            T.Eq("mover 1 item", job.Journal.Title, "Journal.Title");
        }

        public static void Move_CrossVolume_VerifyFails_SourceKept()
        {
            var m = new MemLocation();
            byte[] ok = IoBytes(5000, 1), ruim = IoBytes(6000, 2);
            m.AddFile(@"X:\src\p\ok.bin", ok, JobTime);
            m.AddFile(@"X:\src\p\ruim.bin", ruim, JobTime);
            m.AddDir(JobDst);
            m.CorruptWrite(@"Y:\dst\p\ruim.bin");
            JobSpec spec = JobMove(m, m, JobDst, @"X:\src\p");
            spec.Verify = true;
            Job job = JobRunToEnd(spec);

            T.Eq(1, job.PendingErrors.Count, "PendingErrors");
            T.Eq(@"X:\src\p\ruim.bin", job.PendingErrors[0].Source.Path, "o erro é do arquivo que não conferiu");
            T.True(IoSame(ruim, m.Read(@"X:\src\p\ruim.bin")), "a origem dele fica intacta");
            T.Eq("ruim.bin", JobNames(m, @"X:\src\p"), "o outro foi movido; a pasta fica porque não esvaziou");
            T.Eq("ok.bin", JobNames(m, @"Y:\dst\p"), "no destino só o que conferiu, sem temporário");
            T.True(IoSame(ok, m.Read(@"Y:\dst\p\ok.bin")), "conteúdo do que foi movido");
            T.Eq(@"CreatedDir Y:\dst\p|Moved X:\src\p\ok.bin>Y:\dst\p\ok.bin", JobSortedJournalText(job), "diário");
        }

        public static void Move_CrossVolume_ErrorOnOne_ThatSourceKept_OthersMoved()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobDst);
            m.FailRead(JobAlbumSrc + @"\b\f33.bin");
            Job job = JobRunToEnd(JobMove(m, m, JobDst, JobAlbumSrc));

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(1, job.PendingErrors.Count, "PendingErrors");
            T.Eq(JobAlbumSrc + @"\b\f33.bin", job.PendingErrors[0].Source.Path, "origem do erro");
            T.Eq(39, p.Copied, "os outros foram movidos");
            T.Eq(@"b\|b\f33.bin", JobNames(m, JobAlbumSrc), "na origem fica só o arquivo com erro, e as pastas acima dele");
            T.True(IoSame(files[@"b\f33.bin"], m.Read(JobAlbumSrc + @"\b\f33.bin")), "intacto");
            T.True(m.Stat(JobAlbumDst + @"\b\f33.bin") == null, "e ele não está no destino");
            files.Remove(@"b\f33.bin");
            foreach (KeyValuePair<string, byte[]> f in files)
                T.True(IoSame(f.Value, m.Read(JobAlbumDst + "\\" + f.Key)), "conteúdo de " + f.Key);
            T.Eq(39, job.Journal.Entries.Count(e => e.Kind == JournalKind.Moved), "39 entradas Moved");
            JobAssertNoTemp(m, JobDst);
        }

        public static void Move_CrossVolume_RemovesEmptiedSourceDirs_KeepsNonEmpty()
        {
            var m = new MemLocation();
            byte[] d = IoBytes(100, 1);
            m.AddFile(@"X:\src\r\raiz.txt", d, JobTime);
            m.AddFile(@"X:\src\r\some\um.txt", d, JobTime);
            m.AddFile(@"X:\src\r\some\fundo\dois.txt", d, JobTime);
            m.AddDir(@"X:\src\r\vazia\mais\ainda");
            m.AddFile(@"X:\src\r\fica\dentro\erro.txt", d, JobTime);
            m.AddFile(@"X:\src\r\fica\dentro\vai.txt", d, JobTime);
            m.AddFile(@"X:\src\r\fica\limpa\tres.txt", d, JobTime);
            m.AddFile(@"X:\src\r\comlink\elo\alvo.txt", d, JobTime);
            m.SetFlags(@"X:\src\r\comlink\elo", ItemFlags.DirLink);
            m.AddFile(@"X:\src\r\conflito\igual.txt", d, JobTime);
            m.AddFile(@"Y:\dst\r\conflito\igual.txt", d, JobTime);   // igual: ao mover é conflito, e a origem fica
            m.AddFile(@"X:\src\r\barrada\x.txt", d, JobTime);
            m.AddFile(@"Y:\dst\r\barrada", d, TrOldModified);         // arquivo com o nome da pasta: a pasta não é transferida
            m.AddDir(@"X:\src\r\barradavazia");
            m.AddFile(@"Y:\dst\r\barradavazia", d, TrOldModified);    // idem, e a pasta de origem está vazia: mesmo assim fica
            m.FailRead(@"X:\src\r\fica\dentro\erro.txt");
            Job job = JobRunToEnd(JobMove(m, m, JobDst, @"X:\src\r"));

            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(@"barrada\|barrada\x.txt|barradavazia\|comlink\|comlink\elo\|comlink\elo\alvo.txt|conflito\|conflito\igual.txt|fica\|fica\dentro\|fica\dentro\erro.txt",
                JobNames(m, @"X:\src\r"), "somem só as pastas que esvaziaram; quem guarda alguma coisa fica, com as pastas acima");
            T.Eq(1, job.Snapshot().SkippedLinks, "o link foi pulado");
            T.Eq(1, job.PendingConflicts.Count, "um conflito");
            T.Eq(3, job.PendingErrors.Count, "o arquivo ilegível e as duas pastas barradas: " + JobErrorsText(job));
            T.True(m.Stat(@"Y:\dst\r\vazia\mais\ainda") != null, "as pastas vazias chegaram ao destino");
            T.True(m.Stat(@"Y:\dst\r\fica\dentro\vai.txt") != null && m.Stat(@"Y:\dst\r\fica\limpa\tres.txt") != null, "os arquivos movidos chegaram");

            // Uma raiz que é um arquivo: a pasta onde ela estava não é tocada, mesmo ficando vazia.
            m.AddFile(@"X:\solta\so.txt", d, JobTime);
            job = JobRunToEnd(JobMove(m, m, JobDst, @"X:\solta\so.txt"));
            T.True(m.Stat(@"X:\solta") != null, "a pasta acima da raiz fica");
            T.Eq("", JobNames(m, @"X:\solta"), "vazia");
        }

        // O arquivo somente leitura da origem é apagado depois de copiado (Review Focus 4), e a cópia leva o atributo.
        public static void Move_CrossVolume_ReadOnlySource_Deleted()
        {
            var m = new MemLocation();
            byte[] d = IoBytes(100, 1);
            m.AddFile(@"X:\src\ro.txt", d, JobTime);
            m.SetFlags(@"X:\src\ro.txt", ItemFlags.ReadOnly);
            m.AddDir(JobDst);
            Job job = JobRunToEnd(JobMove(m, m, JobDst, @"X:\src\ro.txt"));
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.True(m.Stat(@"X:\src\ro.txt") == null, "a origem saiu");
            T.True((m.Stat(@"Y:\dst\ro.txt").Flags & ItemFlags.ReadOnly) != 0, "o destino é somente leitura");

            // No disco de verdade. Dois provedores diferentes: o trabalho trata como volumes diferentes e copia.
            string a = T.TempDir(), b = T.TempDir();
            string root = Path.Combine(a, "pasta");
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            string f1 = Path.Combine(root, "um.bin"), f2 = Path.Combine(root, @"sub\dois.bin");
            byte[] d1 = IoBytes(5000, 1), d2 = IoBytes(70000, 2);
            File.WriteAllBytes(f1, d1);
            File.WriteAllBytes(f2, d2);
            File.SetAttributes(f1, FileAttributes.ReadOnly);
            File.SetAttributes(f2, FileAttributes.ReadOnly | FileAttributes.Hidden);
            File.SetAttributes(Path.Combine(root, "sub"), FileAttributes.Directory | FileAttributes.ReadOnly);
            string g1 = Path.Combine(b, @"pasta\um.bin"), g2 = Path.Combine(b, @"pasta\sub\dois.bin");
            try
            {
                JobSpec spec = JobMove(FsLocation.Instance, new JobProbe(FsLocation.Instance), b, root);
                spec.Verify = true;
                job = JobRunToEnd(spec);
                T.Eq(0, job.PendingErrors.Count, "sem erros no disco: " + JobErrorsText(job));
                T.True(!Directory.Exists(root), "a origem saiu, com os somente leitura e as pastas");
                T.True(IoSame(d1, File.ReadAllBytes(g1)) && IoSame(d2, File.ReadAllBytes(g2)), "destino completo");
                T.True((File.GetAttributes(g1) & FileAttributes.ReadOnly) != 0, "um.bin continua somente leitura");
                T.True((File.GetAttributes(g2) & (FileAttributes.ReadOnly | FileAttributes.Hidden)) == (FileAttributes.ReadOnly | FileAttributes.Hidden),
                    "dois.bin continua somente leitura e oculto");
                T.Eq(2, job.Journal.Entries.Count(e => e.Kind == JournalKind.Moved), "duas entradas Moved");
            }
            finally
            {
                // Sem o atributo, para a limpeza das pastas temporárias conseguir apagar.
                foreach (string f in new[] { f1, f2, g1, g2 })
                    if (File.Exists(f)) File.SetAttributes(f, FileAttributes.Normal);
                string sub = Path.Combine(root, "sub");
                if (Directory.Exists(sub)) File.SetAttributes(sub, FileAttributes.Directory);
            }
        }

        // Mover nunca pula por suposição: o arquivo "igual" no destino é conflito, e a origem fica.
        public static void Move_IdenticalExisting_IsConflict_SourceKept()
        {
            var m = new MemLocation();
            byte[] d = IoBytes(100, 1);
            m.AddFile(@"X:\src\a.txt", d, JobTime);
            m.AddFile(@"Y:\dst\a.txt", d, JobTime);     // entre volumes
            m.AddFile(@"X:\outra\a.txt", d, JobTime);   // no mesmo volume
            Job cross = JobRunToEnd(JobMove(m, m, JobDst, @"X:\src\a.txt"));
            T.Eq(1, cross.PendingConflicts.Count, "entre volumes: conflito");
            T.Eq(0, cross.Snapshot().Identical, "não conta como igual");
            T.True(m.Stat(@"X:\src\a.txt") != null, "a origem fica");
            T.Eq(0, cross.Journal.Count + m.WriteCount, "nada gravado, diário vazio");

            Job same = JobRunToEnd(JobMove(m, m, @"X:\outra", @"X:\src\a.txt"));
            T.Eq(1, same.PendingConflicts.Count, "mesmo volume: conflito");
            T.True(m.Stat(@"X:\src\a.txt") != null, "a origem fica");
            T.Eq(0, same.Journal.Count, "diário vazio");
            T.Eq(0, same.PendingErrors.Count + cross.PendingErrors.Count, "sem erros");
        }

        public static void Move_CrossVolume_Replace_OldGoesToBin_TokenInMovedEntry()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"Y:\dst\a.txt", velho, TrOldModified);
            JobSpec spec = JobMove(m, m, JobDst, @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"Moved X:\src\a.txt>Y:\dst\a.txt", JobJournalText(job), "uma entrada Moved, no lugar de Replaced");
            JournalEntry e = job.Journal.Entries[0];
            T.True(!string.IsNullOrEmpty(e.RecycleToken), "com o token do antigo");
            T.Eq(100, e.Size, "tamanho");
            T.True(m.Stat(@"X:\src\a.txt") == null, "a origem saiu");
            T.True(IoSame(novo, m.Read(@"Y:\dst\a.txt")), "o novo no destino");
            T.Eq(1, m.RecycledCount, "o antigo na Lixeira");
        }

        // Copiou e não conseguiu apagar a origem: na prática foi uma cópia, e é isso que o diário diz.
        public static void Move_CrossVolume_DeleteSourceFails_BecomesCopyWithError()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
            m.AddFile(@"X:\src\p\a.txt", a, JobTime);
            m.AddFile(@"X:\src\p\b.txt", b, JobTime);
            m.AddDir(JobDst);
            m.FailDelete(@"X:\src\p\b.txt");
            Job job = JobRunToEnd(JobMove(m, m, JobDst, @"X:\src\p"));

            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(@"X:\src\p\b.txt: Copiado, mas não foi possível apagar a origem: falha ao apagar: X:\src\p\b.txt", JobErrorsText(job), "erro do item");
            T.Eq(@"Y:\dst\p\b.txt", job.PendingErrors[0].DestPath, "destino do erro");
            T.True(IoSame(b, m.Read(@"X:\src\p\b.txt")) && IoSame(b, m.Read(@"Y:\dst\p\b.txt")), "o arquivo está nos dois lados");
            T.Eq(@"Created Y:\dst\p\b.txt|CreatedDir Y:\dst\p|Moved X:\src\p\a.txt>Y:\dst\p\a.txt", JobSortedJournalText(job),
                "a entrada da própria cópia para o que ficou; Moved para o outro");
            T.Eq("b.txt", JobNames(m, @"X:\src\p"), "a pasta de origem fica: não esvaziou");
            T.Eq(2, job.Snapshot().Copied, "os dois foram transferidos");
        }

        public static void Move_CrossVolume_Cancel_InFlightSourceKept()
        {
            var m = new MemLocation();
            int size = 2 * Tuning.Block + 100;   // 3 blocos por arquivo: o cancelamento pega um deles no meio
            JobFlat(m, @"X:\src\lote", 10, size);
            var original = new Dictionary<string, byte[]>();
            for (int i = 0; i < 10; i++)
            {
                string name = "f" + i.ToString("000") + ".bin";
                original[name] = m.Read(@"X:\src\lote\" + name);
            }
            m.AddDir(JobDst);
            m.WriteDelayMs = 15;
            var job = new Job(JobMove(m, m, JobDst, @"X:\src\lote"));
            List<JobState> states = JobStates(job);
            JobRunner r = JobStart(job);
            T.True(TrWaitUntil(() => job.Snapshot().FilesDone >= 2 && JobNames(m, JobDst).Contains(Tuning.TempSuffix), 15000),
                "dois arquivos prontos e um no meio");
            job.Cancel();
            JobFinish(r);

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Cancelled, p.State, "State");
            T.Eq("Running,Cancelled", JobStateText(states), "estados");
            T.True(p.Copied >= 2 && p.Copied < 10, "cancelou no meio: " + p.Copied + " movidos");
            JobAssertNoTemp(m, JobDst);
            int moved = 0, kept = 0;
            foreach (KeyValuePair<string, byte[]> f in original)
            {
                bool atSource = m.Stat(@"X:\src\lote\" + f.Key) != null, atDest = m.Stat(@"Y:\dst\lote\" + f.Key) != null;
                T.True(atSource != atDest, "cada arquivo está de um lado só: " + f.Key);
                T.True(IoSame(f.Value, m.Read((atSource ? @"X:\src\lote\" : @"Y:\dst\lote\") + f.Key)), "e inteiro: " + f.Key);
                if (atSource) kept++; else moved++;
            }
            T.Eq(p.Copied, moved, "os que terminaram ficam movidos");
            T.True(kept >= 1, "o que estava no meio continua na origem");
            T.Eq(moved, job.Journal.Entries.Count(e => e.Kind == JournalKind.Moved), "uma entrada Moved por arquivo movido");
            T.Eq(0, job.Journal.Entries.Count(e => e.Kind == JournalKind.Created), "nenhuma entrada de cópia");
            T.Eq(0, job.PendingErrors.Count, "cancelar não vira erro");
        }

        // ---- origem e destino são o mesmo item, por outro caminho ----
        const string JobTextSameFile = "Origem e destino são o mesmo arquivo.";
        static readonly ConflictPolicy[] JobPolicies = { ConflictPolicy.AskAtEnd, ConflictPolicy.Skip, ConflictPolicy.Replace, ConflictPolicy.KeepBoth };

        // S:\ é outro nome de X:\src, em outra letra (como uma unidade criada com subst): o trabalho vê volumes diferentes
        // e vai pela cópia. X:\elo é outro nome de X:\src no mesmo volume (como uma junção): vai pelo renomear.
        static MemLocation JobAliased(out byte[] a, out byte[] b)
        {
            var m = new MemLocation();
            a = IoBytes(100, 1);
            b = IoBytes(200, 2);
            m.AddFile(@"X:\src\a.txt", a, JobTime);
            m.AddFile(@"X:\src\pasta\b.txt", b, JobTime);
            m.AddFile(@"X:\src\pasta\sub\c.txt", b, JobTime);
            m.Alias(@"S:\", @"X:\src");
            m.Alias(@"X:\elo", @"X:\src");
            return m;
        }

        static void JobAssertAliasedUntouched(MemLocation m, byte[] a, byte[] b, string msg)
        {
            T.Eq(@"a.txt|pasta\|pasta\b.txt|pasta\sub\|pasta\sub\c.txt", JobNames(m, @"X:\src"), msg + ": tudo onde estava, sem temporário");
            T.True(IoSame(a, m.Read(@"X:\src\a.txt")) && IoSame(b, m.Read(@"X:\src\pasta\b.txt")) && IoSame(b, m.Read(@"X:\src\pasta\sub\c.txt")),
                msg + ": conteúdo intacto");
            T.Eq(0, m.WriteCount + m.RecycledCount, msg + ": nada gravado, nada na Lixeira");
        }

        // Mover para o próprio arquivo por outro caminho: com "substituir", a cópia trocaria a origem pela cópia e depois
        // apagaria a origem. É erro do item antes de qualquer regra de conflito, e nenhum dos dois caminhos é tocado.
        public static void Move_DestIsSourceByAnotherPath_IsError_NothingTouched()
        {
            foreach (string destDir in new[] { @"S:\", @"X:\elo" })
            {
                foreach (ConflictPolicy policy in JobPolicies)
                {
                    string msg = destDir + " " + policy;
                    byte[] a, b;
                    MemLocation m = JobAliased(out a, out b);
                    T.Eq(m.FileId(@"X:\src\a.txt"), m.FileId(PathUtil.Combine(destDir, "a.txt")), msg + ": o cenário tem dois caminhos para o mesmo arquivo");
                    JobSpec spec = JobMove(m, m, destDir, @"X:\src\a.txt", @"X:\src\pasta");
                    spec.Policy = policy;
                    Job job = JobRunToEnd(spec);

                    T.Eq(JobState.Finished, job.Snapshot().State, msg + ": State");
                    T.Eq(@"X:\src\a.txt: " + JobTextSameFile + @"|X:\src\pasta: " + JobTextSameFile,
                        string.Join("|", JobErrorsText(job).Split('|').OrderBy(x => x, StringComparer.Ordinal)),
                        msg + ": um erro por item; o da pasta cobre o que há dentro dela");
                    T.Eq(0, job.PendingConflicts.Count, msg + ": não é conflito");
                    T.Eq(0, job.Journal.Count, msg + ": diário vazio");
                    T.Eq(0, job.Snapshot().Copied, msg + ": nada transferido");
                    JobAssertAliasedUntouched(m, a, b, msg);
                }
            }
        }

        // Copiar para o próprio arquivo por outro caminho: conta como igual e é pulado.
        public static void Copy_DestIsSourceByAnotherPath_CountsAsIdentical()
        {
            foreach (ConflictPolicy policy in JobPolicies)
            {
                string msg = policy.ToString();
                byte[] a, b;
                MemLocation m = JobAliased(out a, out b);
                JobSpec spec = JobCopy(m, m, @"S:\", @"X:\src\a.txt", @"X:\src\pasta");
                spec.Policy = policy;
                Job job = JobRunToEnd(spec);

                JobProgress p = job.Snapshot();
                T.Eq(JobState.Finished, p.State, msg + ": State");
                T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, msg + ": sem erros nem conflitos: " + JobErrorsText(job));
                T.Eq(3, p.Identical, msg + ": os três arquivos contam como iguais");
                T.Eq(0, p.Copied, msg + ": nada copiado");
                T.Eq(3, p.FilesDone, msg + ": FilesDone");
                T.Eq(0, job.Journal.Count, msg + ": diário vazio");
                JobAssertAliasedUntouched(m, a, b, msg);
            }

            // O arquivo de verdade diferente, com data e tamanho iguais, não é "o mesmo": segue a regra de sempre.
            var other = new MemLocation();
            other.AddFile(@"X:\src\a.txt", IoBytes(100, 1), JobTime);
            other.AddFile(@"Y:\dst\a.txt", IoBytes(100, 9), JobTime.AddDays(1));
            T.True(other.FileId(@"X:\src\a.txt") != other.FileId(@"Y:\dst\a.txt"), "arquivos diferentes, identidades diferentes");
            T.True(other.FileId(@"X:\src\nada.txt") == null, "o que não existe não tem identidade");
            JobSpec replace = JobMove(other, other, JobDst, @"X:\src\a.txt");
            replace.Policy = ConflictPolicy.Replace;
            Job moved = JobRunToEnd(replace);
            T.Eq(0, moved.PendingErrors.Count, "mover sobre outro arquivo continua valendo: " + JobErrorsText(moved));
            T.True(other.Stat(@"X:\src\a.txt") == null && IoSame(IoBytes(100, 1), other.Read(@"Y:\dst\a.txt")), "movido e substituído");
        }

        // ---- pastas esvaziadas ----
        // Outro programa cria um arquivo na pasta de origem depois que os arquivos dela foram movidos: a pasta fica, com
        // o arquivo, e isso não é erro. A remoção nunca é a recursiva.
        // Mover entre volumes num lugar que não informa a identidade do arquivo: a origem não é apagada pelo caminho (um
        // substituto poderia estar ali). Fica intacta, o mover vale como cópia com erro, e tentar de novo não a apaga.
        public static void Move_CrossVolume_SourceIdentityUnknown_SourceStaysAsCopyWithError()
        {
            var m = new MemLocation();
            byte[] d = IoBytes(100, 1);
            m.AddFile(@"X:\src\a.txt", d, JobTime);
            m.AddFile(@"X:\src\p\b.txt", d, JobTime);
            m.AddDir(@"Y:\dst");
            var src = new JobProbe(m) { SourceIdentityUnknown = true };
            var deleted = new List<string>();
            src.BeforeDelete = deleted.Add;
            Job job = JobRunToEnd(JobMove(src, m, @"Y:\dst", @"X:\src\a.txt", @"X:\src\p"));

            T.True(IoSame(d, m.Read(@"X:\src\a.txt")) && IoSame(d, m.Read(@"X:\src\p\b.txt")), "as origens ficaram intactas");
            T.True(IoSame(d, m.Read(@"Y:\dst\a.txt")) && IoSame(d, m.Read(@"Y:\dst\p\b.txt")), "as cópias chegaram");
            T.Eq(0, deleted.Count, "nenhuma exclusão foi tentada na origem: " + string.Join("|", deleted));
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(2, errors.Count, "um erro por arquivo");
            foreach (ItemError e in errors)
                T.True(e.Message.StartsWith("Copiado, mas não foi possível apagar a origem: ") && e.Message.Contains("não informa a identidade"), "diz por quê: " + e.Message);
            foreach (JournalEntry e in job.Journal.Entries)
                T.True(e.Kind != JournalKind.Moved, "no diário é cópia, não mover: " + e.Kind + " " + e.Path);

            job.RetryErrors();
            JobFinish(JobStart(job));
            T.True(m.Stat(@"X:\src\a.txt") != null && m.Stat(@"X:\src\p\b.txt") != null, "tentar de novo também não apaga");
            T.Eq(2, job.PendingErrors.Count, "os erros continuam");
        }

        public static void Move_FileAppearsInEmptiedSourceFolder_FolderAndFileStay()
        {
            var m = new MemLocation();
            byte[] d = IoBytes(100, 1), novo = IoBytes(55, 7);
            m.AddFile(@"X:\src\p\a.txt", d, JobTime);
            m.AddFile(@"X:\src\p\sub\b.txt", d, JobTime);
            m.AddFile(@"X:\src\p\outra\c.txt", d, JobTime);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            var deleted = new List<string>();
            var removed = new List<string>();
            // Bem na hora em que o trabalho vai tirar a pasta "sub", já sem os arquivos dela.
            Action<string> intruder = path =>
            {
                if (path == @"X:\src\p\sub" && m.Stat(@"X:\src\p\sub\novo.txt") == null) m.AddFile(@"X:\src\p\sub\novo.txt", novo, JobTime);
            };
            src.BeforeDelete = path => { lock (deleted) deleted.Add(path); intruder(path); };
            src.BeforeRemoveEmptyDir = path => { lock (removed) removed.Add(path); intruder(path); };
            Job job = JobRunToEnd(JobMove(src, m, JobDst, @"X:\src\p"));

            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(0, job.PendingErrors.Count, "a pasta que não esvaziou não é erro: " + JobErrorsText(job));
            T.Eq(@"p\|p\sub\|p\sub\novo.txt", JobNames(m, @"X:\src"), "a pasta e o arquivo novo ficam, com a pasta acima; a outra saiu");
            T.True(IoSame(novo, m.Read(@"X:\src\p\sub\novo.txt")), "o arquivo novo intacto");
            T.Eq(@"a.txt|outra\|outra\c.txt|sub\|sub\b.txt", JobNames(m, @"Y:\dst\p"), "os arquivos da origem foram movidos");
            deleted.Sort(StringComparer.Ordinal);
            T.Eq(@"X:\src\p\a.txt|X:\src\p\outra\c.txt|X:\src\p\sub\b.txt", string.Join("|", deleted), "o apagar recursivo só foi chamado para arquivos");
            T.Eq(@"X:\src\p\sub|X:\src\p\outra|X:\src\p", string.Join("|", removed), "as pastas saem pela remoção sem recursão, a mais funda primeiro");

            // O mesmo ao mesclar no mesmo volume.
            m = new MemLocation();
            m.AddFile(@"X:\src\a\um.txt", d, JobTime);
            m.AddFile(@"X:\dst\a\la.txt", d, TrOldModified);
            var both = new JobProbe(m);
            deleted.Clear();
            Action<string> intruder2 = path =>
            {
                if (path == @"X:\src\a" && m.Stat(@"X:\src\a\novo.txt") == null) m.AddFile(@"X:\src\a\novo.txt", novo, JobTime);
            };
            both.BeforeDelete = path => { lock (deleted) deleted.Add(path); intruder2(path); };
            both.BeforeRemoveEmptyDir = intruder2;
            job = JobRunToEnd(JobMove(both, both, @"X:\dst", @"X:\src\a"));
            T.Eq(0, job.PendingErrors.Count, "mescla: sem erro: " + JobErrorsText(job));
            T.Eq(@"a\|a\novo.txt", JobNames(m, @"X:\src"), "mescla: a pasta e o arquivo novo ficam");
            T.True(IoSame(novo, m.Read(@"X:\src\a\novo.txt")), "mescla: o arquivo novo intacto");
            T.Eq(@"a\|a\la.txt|a\um.txt", JobNames(m, @"X:\dst"), "mescla: o filho foi movido");
            T.Eq(0, deleted.Count, "mescla: nenhum apagar recursivo");
        }

        // ---- o mesmo item por outro caminho, no disco de verdade ----
        static int JobRunTool(string exe, string args)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    if (!p.WaitForExit(15000)) return -1;
                    return p.ExitCode;
                }
            }
            catch (Exception) { return -1; }
        }

        // Cria uma unidade com subst para dir, numa letra livre. Devolve "L:\" ou null se não deu.
        static string JobTrySubst(string dir)
        {
            string[] used = Environment.GetLogicalDrives();
            int tries = 0;
            for (char c = 'Z'; c >= 'G' && tries < 3; c--)
            {
                string root = c + @":\";
                if (Array.IndexOf(used, root) >= 0 || Directory.Exists(root)) continue;
                tries++;
                if (JobRunTool("subst.exe", c + ": \"" + dir + "\"") == 0 && Directory.Exists(root)) return root;
            }
            return null;
        }

        // Uma junção é outro caminho para a mesma pasta, e não pede administrador. Com um provedor só, o trabalho renomeia;
        // com dois, copia: os dois caminhos de mover têm de recusar.
        public static void Job_RealDisk_DestIsSourceThroughJunction_NothingTouched()
        {
            string d = T.TempDir();
            string real = Path.Combine(d, "real"), link = Path.Combine(d, "elo");
            Directory.CreateDirectory(Path.Combine(real, "pasta"));
            string fa = Path.Combine(real, "a.txt"), fb = Path.Combine(real, @"pasta\b.txt");
            File.WriteAllText(fa, "conteúdo de a");
            File.WriteAllText(fb, "conteúdo de b");
            MakeJunction(link, real);
            FsLocation fs = FsLocation.Instance;
            try
            {
                foreach (ILocation dest in new ILocation[] { fs, new JobProbe(fs) })
                {
                    string msg = ReferenceEquals(dest, fs) ? "renomear" : "copiar e apagar";
                    JobSpec spec = JobMove(fs, dest, link, fa, Path.Combine(real, "pasta"));
                    spec.Policy = ConflictPolicy.Replace;
                    Job job = JobRunToEnd(spec);
                    T.Eq(2, job.PendingErrors.Count, msg + ": um erro por item: " + JobErrorsText(job));
                    T.True(job.PendingErrors.All(e => e.Message == JobTextSameFile), msg + ": mensagem: " + JobErrorsText(job));
                    T.Eq("conteúdo de a", File.ReadAllText(fa), msg + ": o arquivo intacto");
                    T.Eq("conteúdo de b", File.ReadAllText(fb), msg + ": o arquivo da pasta intacto");
                    T.Eq(3, Directory.GetFileSystemEntries(real, "*", SearchOption.AllDirectories).Length, msg + ": nada a mais, nada a menos");
                    T.Eq(0, job.Journal.Count, msg + ": diário vazio");
                }

                JobSpec copy = JobCopy(fs, fs, link, fa, Path.Combine(real, "pasta"));
                copy.Policy = ConflictPolicy.Replace;
                Job copied = JobRunToEnd(copy);
                T.Eq(0, copied.PendingErrors.Count, "copiar: sem erros: " + JobErrorsText(copied));
                T.Eq(2, copied.Snapshot().Identical, "copiar: os dois contam como iguais");
                T.Eq(0, copied.Snapshot().Copied + copied.Journal.Count, "copiar: nada copiado, diário vazio");
                T.Eq("conteúdo de a", File.ReadAllText(fa), "copiar: o arquivo intacto");
            }
            finally
            {
                RecycleCleanup(d);
                if (Directory.Exists(link)) Directory.Delete(link);   // só a junção
            }
        }

        // O caso que perdia dados: uma unidade criada com subst para a própria pasta da origem.
        public static void Job_RealDisk_DestIsSourceThroughSubstDrive_NothingTouched()
        {
            string d = T.TempDir();
            Directory.CreateDirectory(Path.Combine(d, "pasta"));
            string fa = Path.Combine(d, "a.txt"), fb = Path.Combine(d, @"pasta\b.txt");
            File.WriteAllText(fa, "conteúdo de a");
            File.WriteAllText(fb, "conteúdo de b");
            string drive = JobTrySubst(d);
            if (drive == null)
            {
                Console.WriteLine("SKIP Job_RealDisk_DestIsSourceThroughSubstDrive_NothingTouched: subst recusado (nao foi possivel criar a unidade)");
                return;
            }
            FsLocation fs = FsLocation.Instance;
            try
            {
                T.True(fs.FileId(fa) != null && fs.FileId(fa) == fs.FileId(drive + "a.txt"), "a mesma identidade pelos dois caminhos");
                JobSpec spec = JobMove(fs, fs, drive, fa, Path.Combine(d, "pasta"));
                spec.Policy = ConflictPolicy.Replace;
                Job job = JobRunToEnd(spec);
                T.Eq(2, job.PendingErrors.Count, "um erro por item: " + JobErrorsText(job));
                T.True(job.PendingErrors.All(e => e.Message == JobTextSameFile), "mensagem: " + JobErrorsText(job));
                T.Eq("conteúdo de a", File.ReadAllText(fa), "o arquivo intacto");
                T.Eq("conteúdo de b", File.ReadAllText(fb), "o arquivo da pasta intacto");
                T.Eq(3, Directory.GetFileSystemEntries(d, "*", SearchOption.AllDirectories).Length, "nada a mais, nada a menos");
                T.Eq(0, job.Journal.Count, "diário vazio");

                JobSpec copy = JobCopy(fs, fs, drive, fa);
                copy.Policy = ConflictPolicy.Replace;
                Job copied = JobRunToEnd(copy);
                T.Eq(1, copied.Snapshot().Identical, "copiar: conta como igual");
                T.Eq(0, copied.Snapshot().Copied + copied.PendingErrors.Count, "copiar: nada copiado, sem erros");
            }
            finally
            {
                JobRunTool("subst.exe", drive.Substring(0, 2) + " /D");
                RecycleCleanup(d);
            }
        }

        // ---- excluir ----
        public static void Delete_Recycle_JournalHasTokens()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
            m.AddFile(@"X:\lixo\a.txt", a, JobTime);
            m.AddFile(@"X:\lixo\pasta\b.txt", b, JobTime);
            m.AddFile(@"X:\lixo\pasta\sub\c.txt", b, JobTime);
            m.AddFile(@"X:\lixo\fica.txt", a, JobTime);
            var job = new Job(JobDelete(m, false, @"X:\lixo\a.txt", @"X:\lixo\pasta"));   // sem Dest nem DestDir
            T.Eq("a.txt +1", job.Title, "Title: só o lado esquerdo");
            T.Eq("excluir 2 itens", job.Journal.Title, "Journal.Title");
            T.True(object.ReferenceEquals(m, job.Journal.Location), "o diário aponta para a origem");
            List<JobState> states = JobStates(job);
            JobFinish(JobStart(job));

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq("Running,Finished", JobStateText(states), "estados");
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq("fica.txt", JobNames(m, @"X:\lixo"), "só o que não foi pedido continua");
            T.Eq(@"Recycled X:\lixo\a.txt|Recycled X:\lixo\pasta", JobJournalText(job), "uma entrada Recycled por item de topo");
            IList<JournalEntry> entries = job.Journal.Entries;
            T.True(!string.IsNullOrEmpty(entries[0].RecycleToken) && !string.IsNullOrEmpty(entries[1].RecycleToken), "com tokens");
            T.True(entries[0].RecycleToken != entries[1].RecycleToken, "um token por item");
            foreach (JournalEntry e in entries) JobAssertNoSizeNoDate(e);
            T.Eq(2, m.RecycledCount, "os dois estão na Lixeira");
            T.True(!p.Counting, "sem contagem");
            T.Eq(2, p.FilesTotal, "FilesTotal é o número de raízes");
            T.Eq(2, p.FilesDone, "FilesDone");

            foreach (JournalEntry e in entries) m.Restore(e.RecycleToken, e.Path);
            T.Eq(@"a.txt|fica.txt|pasta\|pasta\b.txt|pasta\sub\|pasta\sub\c.txt", JobNames(m, @"X:\lixo"), "os tokens devolvem tudo");

            T.Eq("excluir 1 item", new Job(JobDelete(m, false, @"X:\lixo\a.txt")).Journal.Title, "Journal.Title com um item");
            T.Eq("a.txt", new Job(JobDelete(m, false, @"X:\lixo\a.txt")).Title, "Title com um item");
        }

        public static void Delete_Permanent_NoJournal()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\lixo\a.txt", a, JobTime);
            m.AddFile(@"X:\lixo\pasta\b.txt", a, JobTime);
            m.AddFile(@"X:\lixo\preso.txt", a, JobTime);
            m.AddFile(@"X:\lixo\fica.txt", a, JobTime);
            m.FailDelete(@"X:\lixo\preso.txt");
            Job job = JobRunToEnd(JobDelete(m, true, @"X:\lixo\a.txt", @"X:\lixo\preso.txt", @"X:\lixo\pasta"));

            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(0, job.Journal.Count, "excluir de vez não tem diário");
            T.Eq(0, m.RecycledCount, "nada na Lixeira");
            T.Eq(@"fica.txt|preso.txt", JobNames(m, @"X:\lixo"), "apagou o que pôde; o que não foi pedido fica");
            T.Eq(@"X:\lixo\preso.txt: falha ao apagar: X:\lixo\preso.txt", JobErrorsText(job), "a falha é erro do item, e os outros seguem");
            T.Eq(3, job.Snapshot().FilesTotal, "FilesTotal");
            T.Eq(3, job.Snapshot().FilesDone, "FilesDone");
        }

        public static void Delete_NoRecycleSupport_NotPermanent_IsError()
        {
            var m = new MemLocation();
            m.RecycleSupported = false;
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\lixo\a.txt", a, JobTime);
            m.AddFile(@"X:\lixo\pasta\b.txt", a, JobTime);
            Job job = JobRunToEnd(JobDelete(m, false, @"X:\lixo\a.txt", @"X:\lixo\pasta"));

            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            IList<ItemError> errors = job.PendingErrors;
            T.Eq(2, errors.Count, "um erro por item");
            T.True(errors.All(e => e.Message == "Este local não tem Lixeira."), "mensagem: " + JobErrorsText(job));
            T.Eq(@"X:\lixo\a.txt", errors[0].Source.Path, "origem do erro");
            T.Eq(@"a.txt|pasta\|pasta\b.txt", JobNames(m, @"X:\lixo"), "nada foi apagado");
            T.Eq(0, job.Journal.Count, "diário vazio");
            T.Eq(2, job.Snapshot().FilesDone, "os dois contam como tratados");
        }

        public static void Delete_Recycle_NotDeletedResult_IsError()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\lixo\a.txt", a, JobTime);
            m.AddFile(@"X:\lixo\emuso.txt", a, JobTime);
            m.AddFile(@"X:\lixo\c.txt", a, JobTime);
            m.KeepOnRecycle(@"X:\lixo\emuso.txt");
            Job job = JobRunToEnd(JobDelete(m, false, @"X:\lixo\a.txt", @"X:\lixo\emuso.txt", @"X:\lixo\c.txt"));

            T.Eq(@"X:\lixo\emuso.txt: Não foi possível enviar para a Lixeira.", JobErrorsText(job), "erro do item que ficou");
            T.Eq("emuso.txt", JobNames(m, @"X:\lixo"), "ele continua no disco; os outros foram");
            T.Eq(@"Recycled X:\lixo\a.txt|Recycled X:\lixo\c.txt", JobJournalText(job), "diário só com o que foi para a Lixeira");
            T.Eq(JobState.Finished, job.Snapshot().State, "State");
        }

        // A Lixeira recusa a lista toda se um caminho não existe, se há repetidos ou se um está dentro de outro.
        public static void Delete_Recycle_DropsGoneDuplicatesAndNested()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1);
            m.AddFile(@"X:\lixo\a.txt", a, JobTime);
            m.AddFile(@"X:\lixo\pasta\b.txt", a, JobTime);
            m.AddFile(@"X:\lixo\pasta\sub\c.txt", a, JobTime);
            m.AddFile(@"X:\lixo\pastagem.txt", a, JobTime);   // começa com o nome da pasta, mas não está dentro dela
            var probe = new JobProbe(m);
            Job job = JobRunToEnd(JobDelete(probe, false, @"X:\lixo\pasta\sub\c.txt", @"X:\lixo\a.txt", @"X:\lixo\sumiu.txt", @"X:\LIXO\A.TXT",
                @"X:\lixo\pasta", @"X:\lixo\pasta\b.txt", @"X:\lixo\pastagem.txt", @"X:\lixo\pasta\"));

            T.Eq(@"X:\lixo\sumiu.txt: O item de origem não existe mais.", JobErrorsText(job), "só o que não existe é erro");
            T.Eq(@"Recycled X:\lixo\a.txt|Recycled X:\lixo\pasta|Recycled X:\lixo\pastagem.txt", JobJournalText(job), "uma entrada por item de fato enviado");
            T.Eq("3", string.Join(",", probe.RecycleSizes), "uma chamada, com três caminhos");
            T.Eq("", JobNames(m, @"X:\lixo"), "tudo o que foi pedido saiu");
            T.Eq(3, m.RecycledCount, "três itens na Lixeira");
            T.Eq(8, job.Snapshot().FilesTotal, "FilesTotal");
            T.Eq(8, job.Snapshot().FilesDone, "FilesDone");
        }

        public static void Delete_Recycle_InBatches_CancelBetweenBatches()
        {
            var m = new MemLocation();
            int n = 2 * Tuning.RecycleBatch + 50;
            var paths = new string[n];
            for (int i = 0; i < n; i++)
            {
                paths[i] = @"X:\lixo\f" + i.ToString("000") + ".txt";
                m.AddFile(paths[i], IoBytes(10, i), JobTime);
            }
            var probe = new JobProbe(m);
            Job job = JobRunToEnd(JobDelete(probe, false, paths));
            T.Eq(Tuning.RecycleBatch + "," + Tuning.RecycleBatch + ",50", string.Join(",", probe.RecycleSizes), "lotes de Tuning.RecycleBatch");
            T.Eq(n, job.Journal.Count, "uma entrada por item");
            T.Eq("", JobNames(m, @"X:\lixo"), "tudo saiu");
            T.Eq(n, job.Snapshot().FilesDone, "FilesDone");

            // Cancelar vale entre um lote e outro: o lote que já foi fica no diário, o resto continua no disco.
            for (int i = 0; i < n; i++) m.AddFile(paths[i], IoBytes(10, i), JobTime);
            probe = new JobProbe(m);
            job = new Job(JobDelete(probe, false, paths));
            probe.AfterRecycle = calls => { if (calls == 1) job.Cancel(); };
            JobFinish(JobStart(job));
            T.Eq(JobState.Cancelled, job.Snapshot().State, "State");
            T.Eq(Tuning.RecycleBatch.ToString(), string.Join(",", probe.RecycleSizes), "só o primeiro lote");
            T.Eq(Tuning.RecycleBatch, job.Journal.Count, "as entradas do lote enviado");
            T.Eq(n - Tuning.RecycleBatch, JobNames(m, @"X:\lixo").Split('|').Length, "o resto continua no disco");
            T.Eq(0, job.PendingErrors.Count, "cancelar não vira erro");
        }

        // X:\lixo\a.txt, X:\lixo\fotos com 300 arquivos (f000..f299) e uma subpasta com 2, e X:\lixo\depois.txt.
        static MemLocation JobPurgeTree()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\lixo\a.txt", IoBytes(10, 1), JobTime);
            for (int i = 0; i < 300; i++) m.AddFile(@"X:\lixo\fotos\f" + i.ToString("000") + ".jpg", IoBytes(10, i), JobTime);
            m.AddFile(@"X:\lixo\fotos\sub\x.jpg", IoBytes(10, 1), JobTime);
            m.AddFile(@"X:\lixo\fotos\sub\y.jpg", IoBytes(10, 2), JobTime);
            m.AddFile(@"X:\lixo\depois.txt", IoBytes(10, 3), JobTime);
            return m;
        }

        // Excluir de vez uma pasta grande: o cancelamento vale entre um item e outro de dentro dela. O que já saiu não
        // volta; o fim diz quantos itens foram apagados e qual pasta ficou incompleta, e nada além do que aconteceu.
        public static void Delete_Permanent_CancelInsideFolder_StopsAndSaysWhatWasDeleted()
        {
            MemLocation m = JobPurgeTree();
            var probe = new JobProbe(m);
            var job = new Job(JobDelete(probe, true, @"X:\lixo\a.txt", @"X:\lixo\fotos", @"X:\lixo\depois.txt"));
            probe.AfterDeleteItem = (path, k) => { if (path.StartsWith(@"X:\lixo\fotos\", StringComparison.OrdinalIgnoreCase) && k == 100) job.Cancel(); };
            JobFinish(JobStart(job));

            JobProgress p = job.Snapshot();
            T.Eq(JobState.Cancelled, p.State, "State");
            T.Eq(101L, p.Purged, "a.txt e 100 arquivos de fotos apagados de vez");
            T.Eq(@"X:\lixo\fotos", string.Join("|", p.Incomplete), "a pasta que ficou incompleta");
            string left = JobNames(m, @"X:\lixo");
            T.True(!left.Contains("a.txt") && left.Contains("depois.txt"), "a raiz de antes saiu, a de depois ficou: " + left);
            T.Eq(1 + 200 + 1 + 2 + 1, left.Split('|').Length, "fotos ficou com 200 arquivos, a subpasta e o que há nela; depois.txt intacto");
            T.True(!left.Contains("f099") && left.Contains("f100"), "parou exatamente depois do 100º");
            T.Eq(1L, p.FilesDone, "só a raiz terminada conta como excluída");
            T.Eq(0, job.PendingErrors.Count, "cancelar não vira erro");
            T.Eq(0, job.Journal.Count, "excluir de vez não tem diário");
            T.Eq("Cancelado: 101 itens já foram apagados de forma definitiva; fotos ficou incompleta",
                QueueRules.Row(JobKind.Delete, job.Title, p, null, true, true).Head, "o texto da fila");
        }

        // Cancelado entre uma raiz e outra: nenhuma pasta ficou incompleta, e o texto conta só o que saiu.
        public static void Delete_Permanent_CancelBetweenRoots_NothingIncomplete()
        {
            MemLocation m = JobPurgeTree();
            var probe = new JobProbe(m);
            var job = new Job(JobDelete(probe, true, @"X:\lixo\a.txt", @"X:\lixo\fotos", @"X:\lixo\depois.txt"));
            probe.AfterDeleteItem = (path, k) => { if (path == @"X:\lixo\a.txt") job.Cancel(); };
            JobFinish(JobStart(job));
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Cancelled, p.State, "State");
            T.Eq(1L, p.Purged, "só a.txt");
            T.True(p.Incomplete == null, "nenhuma pasta incompleta");
            T.Eq(305, JobNames(m, @"X:\lixo").Split('|').Length, "fotos inteira e depois.txt ficaram");
            T.Eq("Cancelado: 1 item já foi apagado de forma definitiva",
                QueueRules.Row(JobKind.Delete, job.Title, p, null, true, true).Head, "o texto da fila");
        }

        // Falhou no meio da pasta (não cancelado): o fim também diz o que já saiu de vez e qual pasta ficou incompleta.
        public static void Delete_Permanent_FailsInsideFolder_SaysIncomplete()
        {
            MemLocation m = JobPurgeTree();
            m.FailDelete(@"X:\lixo\fotos\f150.jpg");
            Job job = JobRunToEnd(JobDelete(m, true, @"X:\lixo\fotos"));
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(1, p.Errors, "um erro");
            T.Eq(150L, p.Purged, "f000 a f149 saíram");
            T.Eq(@"X:\lixo\fotos", string.Join("|", p.Incomplete), "a pasta incompleta");
            string info = QueueRules.Row(JobKind.Delete, job.Title, p, null, true, true).Info;
            T.True(info.StartsWith("150 itens já foram apagados de forma definitiva; fotos ficou incompleta · "), "o texto da fila: " + info);
        }

        // Várias raízes param no meio: todas ficam listadas, e o texto nomeia as primeiras e conta o resto.
        public static void Delete_Permanent_SeveralIncomplete_NamesThem()
        {
            MemLocation m = JobPurgeTree();
            for (int i = 0; i < 3; i++) m.AddFile(@"X:\lixo\docs\d" + i + ".txt", IoBytes(10, i), JobTime);
            m.FailDelete(@"X:\lixo\fotos\f150.jpg");
            m.FailDelete(@"X:\lixo\docs\d1.txt");
            Job job = JobRunToEnd(JobDelete(m, true, @"X:\lixo\fotos", @"X:\lixo\docs"));
            JobProgress p = job.Snapshot();
            T.Eq(@"X:\lixo\fotos|X:\lixo\docs", string.Join("|", p.Incomplete), "as duas");
            T.Eq(151L, p.Purged, "150 de fotos e 1 de docs");
            string info = QueueRules.Row(JobKind.Delete, job.Title, p, null, true, true).Info;
            T.True(info.StartsWith("151 itens já foram apagados de forma definitiva; fotos e docs ficaram incompletas · "), "fila: " + info);
            T.Eq("2 itens já foram apagados de forma definitiva; a, b e mais 2 pastas ficaram incompletas",
                QueueRules.PurgedText(2, new[] { @"X:\a", @"X:\b", @"X:\c", @"X:\d" }), "quatro");
            T.Eq("1 item já foi apagado de forma definitiva; a, b e mais 1 pasta ficaram incompletas",
                QueueRules.PurgedText(1, new[] { @"X:\a", @"X:\b", @"X:\c" }), "três");

            m.ClearFailDelete(@"X:\lixo\docs\d1.txt");
            job.RetryErrors();
            JobFinish(JobStart(job));
            T.Eq(@"X:\lixo\fotos", string.Join("|", job.Snapshot().Incomplete), "docs terminou na nova tentativa e saiu da lista");
        }

        // A pausa também vale dentro da pasta: nada mais sai enquanto pausado, e ao continuar vai até o fim.
        public static void Delete_Permanent_PauseInsideFolder_HoldsThenFinishes()
        {
            MemLocation m = JobPurgeTree();
            var probe = new JobProbe(m);
            int deleted = 0;
            var job = new Job(JobDelete(probe, true, @"X:\lixo\fotos"));
            probe.AfterDeleteItem = (path, k) =>
            {
                Interlocked.Increment(ref deleted);
                if (k == 50) job.Pause();
            };
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.Paused, "pausado no meio da pasta");
            Thread.Sleep(150);
            T.Eq(50, Volatile.Read(ref deleted), "nada saiu durante a pausa");
            job.Resume();
            JobFinish(r);
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(300L + 2 + 1 + 1, p.Purged, "300 arquivos, 2 da subpasta, a subpasta e a pasta");
            T.True(p.Incomplete == null, "nada incompleto");
            T.Eq("a.txt|depois.txt", JobNames(m, @"X:\lixo"), "a pasta saiu inteira");
        }

        // No disco de verdade: uma árvore pequena, cancelada no meio.
        public static void Delete_Permanent_RealDisk_CancelInsideFolder()
        {
            string d = T.TempDir();
            string tree = Path.Combine(d, "arvore");
            Directory.CreateDirectory(Path.Combine(tree, "sub"));
            for (int i = 0; i < 20; i++) File.WriteAllText(Path.Combine(tree, "f" + i.ToString("00") + ".txt"), "x" + i);
            for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(tree, "sub", "s" + i + ".txt"), "s" + i);
            var probe = new JobProbe(FsLocation.Instance);
            var job = new Job(JobDelete(probe, true, tree));
            probe.AfterDeleteItem = (path, k) => { if (k == 10) job.Cancel(); };
            JobFinish(JobStart(job));
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Cancelled, p.State, "State");
            T.Eq(10L, p.Purged, "10 itens apagados");
            T.Eq(tree, string.Join("|", p.Incomplete), "a pasta incompleta");
            T.True(Directory.Exists(tree), "a pasta continua no disco");
            T.Eq(15, Directory.GetFiles(tree, "*", SearchOption.AllDirectories).Length, "o resto continua: 10 de cima e 5 da subpasta");
            T.Eq(0, job.PendingErrors.Count, "sem erros");
        }

        // ---- operações instantâneas ----
        public static void Instant_Rename_Journal_And_ExistingThrows()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
            m.AddFile(@"X:\d\a.txt", a, JobTime);
            m.AddFile(@"X:\d\b.txt", b, JobTime);
            Journal j = InstantOps.Rename(m, @"X:\d\a.txt", "novo.txt");
            T.Eq("renomear novo.txt", j.Title, "Title");
            T.True(object.ReferenceEquals(m, j.Location), "Location");
            IList<JournalEntry> entries = j.Entries;
            T.Eq(1, entries.Count, "uma entrada");
            T.Eq(JournalKind.Renamed, entries[0].Kind, "Kind");
            T.Eq(@"X:\d\a.txt", entries[0].From, "From");
            T.Eq(@"X:\d\novo.txt", entries[0].Path, "Path");
            JobAssertNoSizeNoDate(entries[0]);
            T.Eq(@"b.txt|novo.txt", JobNames(m, @"X:\d"), "renomeado");
            T.True(IoSame(a, m.Read(@"X:\d\novo.txt")), "conteúdo intacto");

            try
            {
                InstantOps.Rename(m, @"X:\d\novo.txt", "b.txt");
                T.True(false, "nome que já existe deveria lançar");
            }
            catch (IOException ex) { T.Eq("Já existe um item com esse nome.", ex.Message, "mensagem"); }
            T.True(IoSame(a, m.Read(@"X:\d\novo.txt")) && IoSame(b, m.Read(@"X:\d\b.txt")), "os dois como estavam");
            T.Throws<IOException>(() => InstantOps.Rename(m, @"X:\d\novo.txt", "B.TXT"), "outro item, só com outra caixa");

            // O mesmo item com outra caixa de letras pode.
            j = InstantOps.Rename(m, @"X:\d\b.txt", "B.TXT");
            T.Eq("B.TXT", m.Stat(@"X:\d\b.txt").Name, "só a caixa mudou");
            T.Eq(@"X:\d\B.TXT", j.Entries[0].Path, "Path");
            T.True(IoSame(b, m.Read(@"X:\d\B.TXT")), "conteúdo intacto");

            foreach (string bad in new[] { "", @"a\b", "a/b", "a:b", "a*b", "a?b", "a\"b", "a<b", "a>b", "a|b",
                ".", "..", "a.", "a.txt.", "a ", "a.txt ", " ", "CON", "prn", "Aux", "NUL", "COM1", "com9", "LPT1", "lpt9",
                "nul.txt", "COM1.tar.gz", "LPT3.", "con .txt" })
            {
                string name = bad;
                try
                {
                    InstantOps.Rename(m, @"X:\d\novo.txt", name);
                    T.True(false, "nome inválido deveria lançar: <" + name + ">");
                }
                catch (ArgumentException ex) { T.True(ex.Message.StartsWith("Nome inválido."), "mensagem para <" + name + ">: " + ex.Message); }
                try
                {
                    InstantOps.NewFolder(m, @"X:\d", name);
                    T.True(false, "nome de pasta inválido deveria lançar: <" + name + ">");
                }
                catch (ArgumentException ex) { T.True(ex.Message.StartsWith("Nome inválido."), "pasta <" + name + ">: " + ex.Message); }
            }
            T.Eq(@"B.TXT|novo.txt", JobNames(m, @"X:\d"), "nada mudou com os nomes inválidos");

            // Parecidos com os proibidos, mas válidos.
            string current = @"X:\d\novo.txt";
            foreach (string good in new[] { "COM0", "COM10", "LPT0.txt", "console.txt", "nulo", ".gitignore", "a.b", "con1", "..a" })
            {
                InstantOps.Rename(m, current, good);
                current = @"X:\d\" + good;
                T.True(m.Stat(current) != null, "nome válido: <" + good + ">");
            }
        }

        public static void Instant_NewFolder_ExistingGetsCounter()
        {
            var m = new MemLocation();
            m.AddDir(@"X:\d");
            Journal j = InstantOps.NewFolder(m, @"X:\d", "Nova pasta");
            T.Eq("nova pasta Nova pasta", j.Title, "Title");
            T.True(object.ReferenceEquals(m, j.Location), "Location");
            T.Eq(1, j.Count, "uma entrada");
            T.Eq(JournalKind.CreatedDir, j.Entries[0].Kind, "Kind");
            T.Eq(@"X:\d\Nova pasta", j.Entries[0].Path, "Path");
            JobAssertNoSizeNoDate(j.Entries[0]);
            T.True(m.Stat(@"X:\d\Nova pasta").IsDir, "criada");

            j = InstantOps.NewFolder(m, @"X:\d", "Nova pasta");
            T.Eq("nova pasta Nova pasta (2)", j.Title, "Title com o nome final");
            T.Eq(@"X:\d\Nova pasta (2)", j.Entries[0].Path, "Path com o nome final");
            j = InstantOps.NewFolder(m, @"X:\d", "Nova pasta");
            T.Eq(@"X:\d\Nova pasta (3)", j.Entries[0].Path, "e o seguinte");
            m.AddFile(@"X:\d\ocupado", IoBytes(1, 1), JobTime);
            j = InstantOps.NewFolder(m, @"X:\d", "ocupado");
            T.Eq(@"X:\d\ocupado (2)", j.Entries[0].Path, "um arquivo com o nome também conta");
            T.Eq(@"Nova pasta (2)\|Nova pasta (3)\|Nova pasta\|ocupado|ocupado (2)\", JobNames(m, @"X:\d"), "pastas");

            T.Throws<ArgumentException>(() => InstantOps.NewFolder(m, @"X:\d", ""), "nome vazio");
            T.Throws<ArgumentException>(() => InstantOps.NewFolder(m, @"X:\d", @"a\b"), "nome com barra");
            T.Throws<ArgumentException>(() => InstantOps.NewFolder(m, @"X:\d", "a?"), "nome com interrogação");
        }

        public static void Instant_IsInstant_Rules()
        {
            var m = new MemLocation();
            m.SetOffline(@"X:\", true);   // a pergunta não toca em nenhum dispositivo
            T.True(InstantOps.IsInstant(JobMove(m, m, @"X:\dst", @"X:\a", @"X:\b\c")), "mover dentro do mesmo volume");
            T.True(!InstantOps.IsInstant(JobMove(m, m, @"X:\dst", @"X:\a", @"Y:\b")), "uma origem em outro volume");
            T.True(!InstantOps.IsInstant(JobMove(m, m, @"Y:\dst", @"X:\a")), "destino em outro volume");
            T.True(!InstantOps.IsInstant(JobMove(m, new JobProbe(m), @"X:\dst", @"X:\a")), "provedores diferentes não são o mesmo volume");
            T.True(!InstantOps.IsInstant(JobCopy(m, m, @"X:\dst", @"X:\a")), "copiar nunca");
            T.True(!InstantOps.IsInstant(JobPairs(JobKind.Move, m, m, @"X:\a", @"X:\dst\a")), "com pares nunca");

            var paths = new string[Tuning.InstantDeleteMax];
            for (int i = 0; i < paths.Length; i++) paths[i] = @"X:\f" + i;
            T.True(InstantOps.IsInstant(JobDelete(m, false, paths)), "excluir para a Lixeira até Tuning.InstantDeleteMax itens");
            T.True(!InstantOps.IsInstant(JobDelete(m, true, paths)), "excluir de vez nunca");
            var more = new List<string>(paths);
            more.Add(@"X:\mais");
            T.True(!InstantOps.IsInstant(JobDelete(m, false, more.ToArray())), "um item acima do limite");
        }

        // ---- pares ----
        public static void Job_Pairs_TransfersExactPaths()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
            m.AddFile(@"X:\o\a.txt", a, JobTime);
            m.AddFile(@"X:\o\b.txt", b, JobTime);
            m.AddDir(@"Y:\");
            // SourcePaths e DestDir ficam null: com pares, não valem.
            var job = new Job(JobPairs(JobKind.Copy, m, m, @"X:\o\a.txt", @"Y:\p\q\um.txt", @"X:\o\b.txt", @"Y:\r\dois.txt"));
            T.Eq("copiar 2 itens", job.Journal.Title, "Journal.Title");
            T.Eq(@"a.txt +1 → p\q", job.Title, "Title: a pasta do primeiro par");
            JobFinish(JobStart(job));
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"p\|p\q\|p\q\um.txt|r\|r\dois.txt", JobNames(m, @"Y:\"), "cada um no caminho exato, com as pastas-pai criadas");
            T.True(IoSame(a, m.Read(@"Y:\p\q\um.txt")) && IoSame(b, m.Read(@"Y:\r\dois.txt")), "conteúdo");
            T.Eq(@"a.txt|b.txt", JobNames(m, @"X:\o"), "copiar deixa a origem");
            T.Eq(@"Created Y:\p\q\um.txt|Created Y:\r\dois.txt|CreatedDir Y:\p|CreatedDir Y:\p\q|CreatedDir Y:\r", JobSortedJournalText(job), "diário");
            T.Eq(2, job.Snapshot().FilesTotal, "FilesTotal");

            // Mover entre volumes: a origem some, mas a pasta que a guardava não é removida.
            job = JobRunToEnd(JobPairs(JobKind.Move, m, m, @"X:\o\a.txt", @"Y:\s\a2.txt", @"X:\o\b.txt", @"Y:\p\q\um.txt"));
            T.Eq(1, job.PendingConflicts.Count, "o par cujo destino existe diferente é conflito");
            T.Eq(@"Y:\p\q\um.txt", job.PendingConflicts[0].DestPath, "destino do conflito");
            T.Eq("b.txt", JobNames(m, @"X:\o"), "a origem movida sumiu; a do conflito fica");
            T.True(IoSame(a, m.Read(@"Y:\s\a2.txt")), "chegou ao caminho exato");
            T.Eq(@"CreatedDir Y:\s|Moved X:\o\a.txt>Y:\s\a2.txt", JobSortedJournalText(job), "diário");
            job = JobRunToEnd(JobPairs(JobKind.Move, m, m, @"X:\o\b.txt", @"Y:\s\b2.txt"));
            T.True(m.Stat(@"X:\o") != null && JobNames(m, @"X:\o") == "", "com pares, a pasta de origem vazia fica");

            // Mover no mesmo volume: renomeia para o caminho exato.
            m.AddFile(@"X:\o\c.txt", a, JobTime);
            int writes = m.WriteCount;
            job = JobRunToEnd(JobPairs(JobKind.Move, m, m, @"X:\o\c.txt", @"X:\t\u\c3.txt"));
            T.Eq(@"CreatedDir X:\t|CreatedDir X:\t\u|Moved X:\o\c.txt>X:\t\u\c3.txt", JobJournalText(job), "diário do renomear");
            T.Eq(writes, m.WriteCount, "sem gravação");
            T.True(IoSame(a, m.Read(@"X:\t\u\c3.txt")), "chegou");

            // Uma pasta como origem de um par é erro, nos três caminhos, e nada é tocado.
            m.AddFile(@"X:\o\pasta\x.txt", a, JobTime);
            foreach (JobSpec spec in new[] {
                JobPairs(JobKind.Copy, m, m, @"X:\o\pasta", @"Y:\z\pasta"),
                JobPairs(JobKind.Move, m, m, @"X:\o\pasta", @"Y:\z\pasta"),
                JobPairs(JobKind.Move, m, m, @"X:\o\pasta", @"X:\z\pasta") })
            {
                job = JobRunToEnd(spec);
                T.Eq(@"X:\o\pasta: Par inválido.", JobErrorsText(job), "erro do par");
                T.Eq(JobState.Finished, job.Snapshot().State, "State");
                T.Eq(0, job.Snapshot().Copied, "nada transferido");
            }
            T.Eq(@"pasta\|pasta\x.txt", JobNames(m, @"X:\o"), "a pasta fica onde estava");
            T.True(m.Stat(@"Y:\z\pasta") == null && m.Stat(@"X:\z\pasta") == null, "e nada chegou ao destino");
        }

        // ---- títulos ----
        public static void Job_Title_MoveAndDelete()
        {
            var m = new MemLocation();
            m.SetOffline(@"X:\", true);   // criar o trabalho não toca em nenhum dispositivo
            m.SetOffline(@"C:\", true);
            var job = new Job(JobMove(m, m, @"C:\OneDrive\Fotos\iPhone16", @"X:\DCIM\a", @"X:\DCIM\b", @"X:\DCIM\c"));
            T.Eq(@"a +2 → Fotos\iPhone16", job.Title, "Title de mover");
            T.Eq("mover 3 itens", job.Journal.Title, "Journal.Title de mover");
            T.True(object.ReferenceEquals(m, job.Journal.Location), "o diário de mover aponta para o destino");
            T.Eq("mover 1 item", new Job(JobMove(m, m, @"C:\Fotos", @"X:\DCIM\a")).Journal.Title, "mover um item");

            var paths = new string[1900];
            for (int i = 0; i < paths.Length; i++) paths[i] = @"X:\DCIM\f" + i;
            job = new Job(JobDelete(m, false, paths));
            T.Eq("f0 +1.899", job.Title, "Title de excluir: só o lado esquerdo");
            T.Eq("excluir 1.900 itens", job.Journal.Title, "Journal.Title de excluir");
        }

        // ---- trazido da revisão da Tarefa 9 ----
        public static void Job_SpeedMeter_ClearedWhenJobLeavesRunning()
        {
            var meter = new SpeedMeter();
            meter.Add(1000000, 5000);
            T.True(meter.PerSecond(5050, 0) > 0, "com bytes na janela há velocidade");
            meter.Clear();
            T.Eq(0.0, meter.PerSecond(5050, 0), "janela limpa");
            meter.Add(500, 5060);
            T.True(meter.PerSecond(5070, 0) > 0, "e volta a medir");

            // No trabalho: logo depois de retomar, a velocidade não traz os bytes de antes da pausa.
            var m = new MemLocation();
            m.SetKind(@"Y:\", DeviceKind.Exclusive);
            m.WriteDelayMs = 100;
            JobFlat(m, @"X:\src\lote", 12, 50 * 1024);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\lote"));
            JobRunner r = JobStart(job);
            T.True(TrWaitUntil(() => job.Snapshot().FilesDone >= 3, 15000), "a cópia começou");
            T.True(job.Snapshot().SpeedNow > 0, "há velocidade antes da pausa");
            job.Pause();
            Thread.Sleep(250);   // o arquivo que estava no meio termina
            double atResume = -1;
            job.StateChanged += delegate { if (atResume < 0 && job.Snapshot().State == JobState.Running) atResume = job.Snapshot().SpeedNow; };
            job.Resume();
            m.WriteDelayMs = 0;
            JobFinish(r);
            T.Eq(0.0, atResume, "ao retomar, a janela da velocidade está vazia");
            T.Eq(12, job.Snapshot().Copied, "tudo copiado");
        }

        // Na conta do espaço ao fim da contagem, um arquivo que não pôde ser consultado conta como gravação; não é erro interno.
        public static void Job_Copy_SpaceCheck_StatFails_CountsAsWrite()
        {
            var m = new MemLocation();
            JobFlat(m, @"X:\src\lote", 10, 10000);
            m.AddDir(JobDst);
            JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\lote"));
            m.SetCapacity(@"Y:\", 100000 + 5000);   // sobram 5 KB: sem saber que são iguais, não cabe

            var dst = new JobProbe(m);
            dst.BeforeStat = path =>
            {
                // A conta do espaço roda na thread da contagem; as consultas da cópia, mais lentas, dão tempo de ela acontecer.
                if (Thread.CurrentThread.Name == "pg-contagem") throw new InvalidOperationException("consulta quebrada");
                Thread.Sleep(30);
            };
            var job = new Job(JobCopy(m, dst, JobDst, @"X:\src\lote"));
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.Paused, "pausa: os arquivos contam como gravação");
            T.Eq(JobTextNoSpace, job.Snapshot().Warning, "Warning");
            job.Resume();
            JobFinish(r);
            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(0, job.PendingErrors.Count, "sem erro interno: " + JobErrorsText(job));
            T.Eq(10, job.Snapshot().Identical, "e a cópia em si continua vendo os iguais");
        }

        // A raiz de uma unidade como origem: no destino, a pasta leva só a letra.
        public static void Job_Copy_DriveRootSource_NamedByLetter()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
            m.AddFile(@"X:\a.txt", a, JobTime);
            m.AddFile(@"X:\sub\b.txt", b, JobTime);
            m.AddDir(JobDst);
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\"));
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"X\|X\a.txt|X\sub\|X\sub\b.txt", JobNames(m, JobDst), "a unidade vira a pasta X");
            T.True(IoSame(a, m.Read(@"Y:\dst\X\a.txt")) && IoSame(b, m.Read(@"Y:\dst\X\sub\b.txt")), "conteúdo");

            // Mover a unidade inteira: o conteúdo vai, as pastas esvaziadas saem, e ninguém tenta apagar a raiz.
            var src = new JobProbe(m);
            var deleted = new List<string>();
            src.BeforeRemoveEmptyDir = path => { lock (deleted) deleted.Add(path); };
            job = JobRunToEnd(JobMove(src, m, @"Y:\outro", @"X:\"));
            T.Eq(0, job.PendingErrors.Count, "sem erros ao mover: " + JobErrorsText(job));
            T.Eq(@"X\|X\a.txt|X\sub\|X\sub\b.txt", JobNames(m, @"Y:\outro"), "tudo no destino");
            T.Eq("", JobNames(m, @"X:\"), "a unidade ficou vazia");
            T.True(!deleted.Contains(@"X:\"), "a raiz não é apagada: " + string.Join(",", deleted));
            T.True(deleted.Contains(@"X:\sub"), "a pasta esvaziada é");
        }

        // ---- mover e excluir no disco de verdade ----
        public static void Job_RealDisk_MoveSameVolume_ThenDeleteToBin()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "src"), dst = Path.Combine(d, "dst");
            Directory.CreateDirectory(Path.Combine(src, @"pasta\nova"));
            Directory.CreateDirectory(Path.Combine(dst, "pasta"));
            File.WriteAllText(Path.Combine(src, "a.txt"), "aaa");
            File.WriteAllText(Path.Combine(src, @"pasta\b.txt"), "bbb");
            File.WriteAllText(Path.Combine(src, @"pasta\nova\c.txt"), "ccc");
            File.WriteAllText(Path.Combine(src, @"pasta\igual.txt"), "da origem");
            File.WriteAllText(Path.Combine(dst, @"pasta\velho.txt"), "velho");
            File.WriteAllText(Path.Combine(dst, @"pasta\igual.txt"), "do destino");
            FsLocation fs = FsLocation.Instance;
            T.True(InstantOps.IsInstant(JobMove(fs, fs, dst, Path.Combine(src, "a.txt"), Path.Combine(src, "pasta"))), "mesmo volume: instantâneo");
            Job job = JobRunToEnd(JobMove(fs, fs, dst, Path.Combine(src, "a.txt"), Path.Combine(src, "pasta")));

            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(1, job.PendingConflicts.Count, "o arquivo que já existe diferente é conflito");
            T.Eq("aaa", File.ReadAllText(Path.Combine(dst, "a.txt")), "a.txt movido");
            T.Eq("bbb", File.ReadAllText(Path.Combine(dst, @"pasta\b.txt")), "b.txt mesclado");
            T.Eq("ccc", File.ReadAllText(Path.Combine(dst, @"pasta\nova\c.txt")), "a subpasta nova foi inteira");
            T.Eq("velho", File.ReadAllText(Path.Combine(dst, @"pasta\velho.txt")), "o que já estava lá continua");
            T.Eq("do destino", File.ReadAllText(Path.Combine(dst, @"pasta\igual.txt")), "o existente do conflito intacto");
            T.Eq("da origem", File.ReadAllText(Path.Combine(src, @"pasta\igual.txt")), "a origem do conflito intacta");
            T.Eq(2, Directory.GetFileSystemEntries(src, "*", SearchOption.AllDirectories).Length, "na origem só a pasta e o arquivo em conflito");
            T.Eq(3, job.Journal.Entries.Count(e => e.Kind == JournalKind.Moved), "três entradas Moved");

            // Excluir para a Lixeira de verdade, e devolver tudo com os tokens do diário: a Lixeira fica como estava.
            string fa = Path.Combine(dst, "a.txt"), fp = Path.Combine(dst, "pasta");
            try
            {
                job = JobRunToEnd(JobDelete(fs, false, fa, fp));
                T.Eq(0, job.PendingErrors.Count, "sem erros ao excluir: " + JobErrorsText(job));
                T.True(!File.Exists(fa) && !Directory.Exists(fp), "os dois saíram");
                IList<JournalEntry> entries = job.Journal.Entries;
                T.Eq(2, entries.Count, "duas entradas");
                foreach (JournalEntry e in entries)
                {
                    T.Eq(JournalKind.Recycled, e.Kind, "Recycled");
                    RecycleAssertToken(e.RecycleToken, e.Path, PathUtil.Name(e.Path));
                    fs.Restore(e.RecycleToken, e.Path);
                }
                T.Eq("aaa", File.ReadAllText(fa), "a.txt de volta");
                T.Eq("ccc", File.ReadAllText(Path.Combine(fp, @"nova\c.txt")), "a pasta de volta, inteira");

                // Excluir de vez: sem Lixeira e sem diário.
                job = JobRunToEnd(JobDelete(fs, true, fa, fp));
                T.Eq(0, job.PendingErrors.Count + job.Journal.Count, "sem erros e sem diário");
                T.True(!File.Exists(fa) && !Directory.Exists(fp), "apagados");
            }
            finally { RecycleCleanup(d); }
        }

        // ---- disco de verdade ----
        public static void Job_RealDisk_Tree_WithVerify()
        {
            string a = T.TempDir(), b = T.TempDir();
            string root = Path.Combine(a, "árvore");
            int[] sizes = { 0, 1, 100, 4095, 4096, 4097, 20000, 65536, 100000, 300000 };
            var files = new Dictionary<string, byte[]>();
            for (int i = 0; i < 300; i++)
            {
                int size = sizes[i % sizes.Length];
                if (i == 7) size = Tuning.LargeFile + 12345;   // um acima de Tuning.LargeFile: leitura e gravação sem cache
                if (i == 8) size = Tuning.SmallFile;
                if (i == 9) size = Tuning.SmallFile + 1;
                string rel = (i % 3 == 0 ? "" : @"d" + (i % 5) + (i % 3 == 2 ? @"\fundo\" : @"\")) + "f" + i.ToString("000") + ".bin";
                byte[] data = IoBytes(size, 7000 + i);
                string path = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, data);
                File.SetLastWriteTimeUtc(path, IoModified.AddSeconds(i));
                files[rel] = data;
            }
            Directory.CreateDirectory(Path.Combine(root, "vazia"));
            FsLocation fs = FsLocation.Instance;
            JobSpec spec = JobCopy(fs, fs, b, root);
            spec.Verify = true;
            Job job = JobRunToEnd(spec);

            long bytes = files.Values.Sum(d => (long)d.Length);
            JobProgress p = job.Snapshot();
            T.Eq(JobState.Finished, p.State, "State");
            T.Eq(0, job.PendingErrors.Count, "sem erros" + (job.PendingErrors.Count > 0 ? ": " + job.PendingErrors[0].Message : ""));
            T.Eq(0, p.Conflicts + p.Identical + p.SkippedLinks, "sem conflitos, iguais ou links");
            T.Eq(300, p.FilesTotal, "FilesTotal");
            T.Eq(300, p.FilesDone, "FilesDone");
            T.Eq(300, p.Copied, "Copied");
            T.Eq(bytes, p.BytesTotal, "BytesTotal");
            T.Eq(bytes, p.BytesDone, "BytesDone");
            string copy = Path.Combine(b, "árvore");
            foreach (KeyValuePair<string, byte[]> f in files)
            {
                string dst = Path.Combine(copy, f.Key);
                T.True(IoSame(f.Value, File.ReadAllBytes(dst)), "conteúdo de " + f.Key);
                T.Eq(File.GetLastWriteTimeUtc(Path.Combine(root, f.Key)), File.GetLastWriteTimeUtc(dst), "data de " + f.Key);
            }
            T.True(Directory.Exists(Path.Combine(copy, "vazia")), "pasta vazia criada");
            T.Eq(0, Directory.GetFiles(b, "*" + Tuning.TempSuffix, SearchOption.AllDirectories).Length, "nenhum temporário");
            T.Eq(300, Directory.GetFiles(copy, "*", SearchOption.AllDirectories).Length, "nenhum arquivo a mais");
            IList<JournalEntry> entries = job.Journal.Entries;
            T.Eq(300, entries.Count(e => e.Kind == JournalKind.Created), "uma entrada Created por arquivo");
            T.Eq(Directory.GetDirectories(copy, "*", SearchOption.AllDirectories).Length + 1, entries.Count(e => e.Kind == JournalKind.CreatedDir),
                "uma entrada CreatedDir por pasta criada");

            // Repetir a cópia no disco de verdade: as datas gravadas batem, então tudo é igual e nada é regravado.
            Job again = JobRunToEnd(spec);
            T.Eq(300, again.Snapshot().Identical, "na segunda vez, todos iguais");
            T.Eq(0, again.Snapshot().Copied, "nada copiado de novo");
            T.Eq(0, again.Journal.Count, "diário vazio");
        }

        // ---- correções da revisão, rodada 1 ----
        const string JobTextInside = "O destino fica dentro da origem.";

        // Entre outras raízes, a pasta que contém o destino por outro caminho (S:\ é outro nome de X:\proj) é recusada
        // quando o Scanner a encontra: erro "dentro da origem", nada dela gravado no destino, e as outras raízes copiadas.
        public static void Job_DestInsideFolderByAlias_AmongOtherRoots_OnlyThatRootRefused()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(120, 2);
            m.AddFile(@"X:\a.txt", a, JobTime);
            m.AddFile(@"X:\proj\p.txt", IoBytes(90, 3), JobTime);
            m.AddFile(@"X:\z.txt", b, JobTime);
            m.AddDir(@"X:\proj\saida");
            m.Alias(@"S:\", @"X:\proj");
            Job job = JobRunToEnd(JobCopy(m, m, @"S:\saida", @"X:\a.txt", @"X:\proj", @"X:\z.txt"));
            T.Eq(JobState.Finished, job.Snapshot().State, "State");
            T.Eq(@"X:\proj: " + JobTextInside, JobErrorsText(job), "um erro, só da pasta que contém o destino");
            T.Eq("a.txt|z.txt", JobNames(m, @"X:\proj\saida"), "as outras raízes foram copiadas, nada da pasta recusada");
            T.True(IoSame(a, m.Read(@"X:\proj\saida\a.txt")) && IoSame(b, m.Read(@"X:\proj\saida\z.txt")), "conteúdo copiado");
            T.Eq(2, job.Snapshot().Copied, "dois copiados");
        }

        // S:\ é outro nome de X:\src\pasta em outra letra (o trabalho vai pela cópia); X:\elo é outro nome de
        // X:\src\pasta\sub no mesmo volume (vai pelo renomear). Pelo texto, nenhum dos dois fica dentro de X:\src.
        // Sem a recusa, a cópia percorreria as pastas que ela mesma vai criando, um nível dentro do outro.
        public static void Job_DestInsideSourceByAnotherPath_IsError_NothingTouched()
        {
            foreach (bool move in new[] { true, false })
            {
                foreach (string destDir in new[] { @"S:\", @"S:\sub", @"S:\nova\funda", @"X:\elo", @"X:\elo\nova" })
                {
                    foreach (ConflictPolicy policy in JobPolicies)
                    {
                        string msg = (move ? "mover" : "copiar") + " para " + destDir + " " + policy;
                        var m = new MemLocation();
                        byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
                        m.AddFile(@"X:\src\a.txt", a, JobTime);
                        m.AddFile(@"X:\src\pasta\b.txt", b, JobTime);
                        m.AddFile(@"X:\src\pasta\sub\c.txt", b, JobTime);
                        m.Alias(@"S:\", @"X:\src\pasta");
                        m.Alias(@"X:\elo", @"X:\src\pasta\sub");
                        JobSpec spec = move ? JobMove(m, m, destDir, @"X:\src") : JobCopy(m, m, destDir, @"X:\src");
                        spec.Policy = policy;
                        Job job = JobRunToEnd(spec);

                        T.Eq(JobState.Finished, job.Snapshot().State, msg + ": State");
                        T.Eq(@"X:\src: " + JobTextInside, JobErrorsText(job), msg + ": um erro");
                        T.Eq(0, job.PendingConflicts.Count + job.Journal.Count, msg + ": sem conflito, diário vazio");
                        T.Eq(0, job.Snapshot().Copied, msg + ": nada transferido");
                        JobAssertAliasedUntouched(m, a, b, msg);
                    }
                }
            }

            // Não confunde com o destino ao lado: mover uma pasta para a pasta que a contém, por outro caminho, não é "dentro".
            var n = new MemLocation();
            n.AddFile(@"X:\src\pasta\sub\c.txt", IoBytes(10, 1), JobTime);
            n.AddFile(@"X:\outra\d.txt", IoBytes(10, 2), JobTime);
            n.Alias(@"S:\", @"X:\src\pasta");
            Job ok = JobRunToEnd(JobMove(n, n, @"S:\", @"X:\outra"));
            T.Eq(0, ok.PendingErrors.Count, "pasta de fora para dentro de outra: sem erros: " + JobErrorsText(ok));
            T.Eq(@"outra\|outra\d.txt|sub\|sub\c.txt", JobNames(n, @"X:\src\pasta"), "chegou");
        }

        // No disco de verdade, com uma junção (não pede administrador): pelo renomear (um provedor só) e pela cópia.
        // Disco de verdade: a pasta de destino ainda não existe (é criada pela cópia), e a origem que sumiu diz que sumiu.
        public static void Job_RealDisk_CopyFolder_DestDirMissing_AndSourceGone()
        {
            string d = T.TempDir();
            string pasta = Path.Combine(d, "src", "pasta");
            Directory.CreateDirectory(pasta);
            File.WriteAllText(Path.Combine(pasta, "x.txt"), "x");
            FsLocation fs = FsLocation.Instance;
            try
            {
                Job job = JobRunToEnd(JobCopy(fs, fs, Path.Combine(d, "novo", "sub"), pasta));
                T.Eq(0, job.PendingErrors.Count, "sem erros");
                T.True(File.Exists(Path.Combine(d, "novo", "sub", "pasta", "x.txt")), "copiado para a pasta criada");

                job = JobRunToEnd(JobCopy(fs, fs, Path.Combine(d, "novo"), Path.Combine(d, "src", "sumiu")));
                T.Eq(1, job.PendingErrors.Count, "um erro");
                T.Eq(Scanner.GoneMessage, job.PendingErrors[0].Message, "a mensagem é a da origem que sumiu");
            }
            finally { fs.DeletePermanent(d); }
        }

        public static void Job_RealDisk_DestInsideSourceThroughJunction_NothingTouched()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "src"), pasta = Path.Combine(src, "pasta"), link = Path.Combine(d, "elo");
            Directory.CreateDirectory(pasta);
            string fa = Path.Combine(src, "a.txt"), fb = Path.Combine(pasta, "b.txt");
            File.WriteAllText(fa, "conteúdo de a");
            File.WriteAllText(fb, "conteúdo de b");
            MakeJunction(link, pasta);
            FsLocation fs = FsLocation.Instance;
            try
            {
                T.Eq(pasta.ToUpperInvariant(), (fs.RealPath(link) ?? "").ToUpperInvariant(), "o caminho de verdade da junção");
                foreach (ILocation dest in new ILocation[] { fs, new JobProbe(fs) })
                {
                    foreach (bool move in new[] { true, false })
                    {
                        foreach (string destDir in new[] { link, Path.Combine(link, "nova") })
                        {
                            string msg = (move ? "mover" : "copiar") + (ReferenceEquals(dest, fs) ? "" : " (outro provedor)") + " para " + destDir;
                            JobSpec spec = move ? JobMove(fs, dest, destDir, src) : JobCopy(fs, dest, destDir, src);
                            spec.Policy = ConflictPolicy.Replace;
                            Job job = JobRunToEnd(spec);
                            T.Eq(1, job.PendingErrors.Count, msg + ": um erro: " + JobErrorsText(job));
                            T.Eq(JobTextInside, job.PendingErrors[0].Message, msg + ": mensagem");
                            T.Eq("conteúdo de a", File.ReadAllText(fa), msg + ": o arquivo intacto");
                            T.Eq("conteúdo de b", File.ReadAllText(fb), msg + ": o arquivo da pasta intacto");
                            T.Eq(3, Directory.GetFileSystemEntries(src, "*", SearchOption.AllDirectories).Length, msg + ": nada a mais, nada a menos");
                            T.Eq(0, job.Journal.Count, msg + ": diário vazio");
                        }
                    }
                }
            }
            finally
            {
                RecycleCleanup(d);
                if (Directory.Exists(link)) Directory.Delete(link);   // só a junção
            }
        }

        // Uma unidade criada com subst para uma pasta de dentro da origem: o destino "L:\" não tem pasta acima dele.
        public static void Job_RealDisk_DestInsideSourceThroughSubstDrive_NothingTouched()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "src"), pasta = Path.Combine(src, "pasta");
            Directory.CreateDirectory(pasta);
            string fa = Path.Combine(src, "a.txt"), fb = Path.Combine(pasta, "b.txt");
            File.WriteAllText(fa, "conteúdo de a");
            File.WriteAllText(fb, "conteúdo de b");
            string drive = JobTrySubst(pasta);
            if (drive == null)
            {
                Console.WriteLine("SKIP Job_RealDisk_DestInsideSourceThroughSubstDrive_NothingTouched: subst recusado (nao foi possivel criar a unidade)");
                return;
            }
            FsLocation fs = FsLocation.Instance;
            try
            {
                T.Eq(pasta.ToUpperInvariant(), (fs.RealPath(drive) ?? "").ToUpperInvariant(), "o caminho de verdade da unidade");
                foreach (bool move in new[] { true, false })
                {
                    foreach (string destDir in new[] { drive, drive + "nova" })
                    {
                        string msg = (move ? "mover" : "copiar") + " para " + destDir;
                        JobSpec spec = move ? JobMove(fs, fs, destDir, src) : JobCopy(fs, fs, destDir, src);
                        spec.Policy = ConflictPolicy.Replace;
                        Job job = JobRunToEnd(spec);
                        T.Eq(1, job.PendingErrors.Count, msg + ": um erro: " + JobErrorsText(job));
                        T.Eq(JobTextInside, job.PendingErrors[0].Message, msg + ": mensagem");
                        T.Eq("conteúdo de a", File.ReadAllText(fa), msg + ": o arquivo intacto");
                        T.Eq("conteúdo de b", File.ReadAllText(fb), msg + ": o arquivo da pasta intacto");
                        T.Eq(3, Directory.GetFileSystemEntries(src, "*", SearchOption.AllDirectories).Length, msg + ": nada a mais, nada a menos");
                        T.Eq(0, job.Journal.Count, msg + ": diário vazio");
                    }
                }
            }
            finally
            {
                JobRunTool("subst.exe", drive.Substring(0, 2) + " /D");
                RecycleCleanup(d);
            }
        }

        // Substituir no mesmo volume com a Lixeira de verdade: o token do antigo (que foi para lá com o nome provisório)
        // devolve o arquivo com o nome de verdade. A Lixeira fica como estava.
        public static void Job_RealDisk_MoveSameVolume_Replace_TokenRestoresOldName()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "src"), dst = Path.Combine(d, "dst");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            string from = Path.Combine(src, "a.txt"), to = Path.Combine(dst, "a.txt");
            File.WriteAllText(from, "novo, maior");
            File.WriteAllText(to, "antigo");
            FsLocation fs = FsLocation.Instance;
            try
            {
                if (!fs.CanRecycle(to))
                {
                    Console.WriteLine("SKIP Job_RealDisk_MoveSameVolume_Replace_TokenRestoresOldName: a pasta de testes nao tem Lixeira");
                    return;
                }
                JobSpec spec = JobMove(fs, fs, dst, from);
                spec.Policy = ConflictPolicy.Replace;
                Job job = JobRunToEnd(spec);
                T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, "sem erros: " + JobErrorsText(job));
                T.Eq(1, job.Journal.Count, "uma entrada");
                JournalEntry e = job.Journal.Entries[0];
                T.Eq(JournalKind.Moved, e.Kind, "Moved");
                T.True(!string.IsNullOrEmpty(e.RecycleToken), "com o token do antigo");
                T.True(!File.Exists(from), "a origem saiu");
                T.Eq("novo, maior", File.ReadAllText(to), "o novo está no destino");
                T.Eq(1, Directory.GetFileSystemEntries(dst).Length, "nenhum temporário no destino");

                // O que o desfazer faz: o novo volta para a origem e o antigo sai da Lixeira para o nome dele.
                fs.Rename(to, from);
                fs.Restore(e.RecycleToken, to);
                T.Eq("antigo", File.ReadAllText(to), "o antigo de volta, com o nome de verdade");
                T.True(!File.Exists(e.RecycleToken), "a Lixeira ficou sem ele");
            }
            finally { RecycleCleanup(d); }
        }

        // O novo não entra e o antigo não volta da Lixeira: o antigo é a única coisa que mudou, e o diário diz onde ele está.
        public static void Job_Replace_OldLeftInBin_JournalHasRecycledEntry()
        {
            foreach (bool move in new[] { false, true })
            {
                string msg = move ? "mover" : "copiar";
                var m = new MemLocation();
                byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
                m.AddFile(@"X:\src\a.txt", novo, JobTime);
                m.AddFile(@"Y:\dst\a.txt", velho, TrOldModified);
                var s = new SpyLocation(m);
                s.BeforeCommit = () => { throw new IOException("falhou ao dar o nome final."); };
                s.BeforeRestore = () => { throw new IOException("a Lixeira não respondeu"); };
                JobSpec spec = move ? JobMove(s, s, @"Y:\dst", @"X:\src\a.txt") : JobCopy(s, s, @"Y:\dst", @"X:\src\a.txt");
                spec.Policy = ConflictPolicy.Replace;
                Job job = JobRunToEnd(spec);

                T.Eq(@"X:\src\a.txt: falhou ao dar o nome final. O arquivo antigo está na Lixeira.", JobErrorsText(job), msg + ": erro do item");
                T.Eq(@"Recycled Y:\dst\a.txt", JobJournalText(job), msg + ": o diário guarda o antigo");
                JournalEntry e = job.Journal.Entries[0];
                T.True(!string.IsNullOrEmpty(e.RecycleToken), msg + ": com o token");
                JobAssertNoSizeNoDate(e);
                T.True(IoSame(novo, m.Read(@"X:\src\a.txt")), msg + ": a origem ficou");
                T.Eq("", JobNames(m, @"Y:\dst"), msg + ": o destino ficou sem o arquivo e sem temporário");
                s.BeforeRestore = null;
                m.Restore(e.RecycleToken, e.Path);
                T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), msg + ": o token do diário devolve o antigo");
            }
        }

        // Mover uma lista com itens repetidos e com itens de dentro de outra pasta da lista: vão com a pasta, como no excluir.
        public static void Move_RepeatedAndNestedRoots_GoWithTheOuterOne()
        {
            foreach (string destDir in new[] { @"X:\dst", @"Y:\dst" })
            {
                var m = new MemLocation();
                byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
                m.AddFile(@"X:\src\a.txt", a, JobTime);
                m.AddFile(@"X:\src\pasta\b.txt", b, JobTime);
                m.AddFile(@"X:\src\pasta\sub\c.txt", b, JobTime);
                m.CreateDir(destDir);
                Job job = JobRunToEnd(JobMove(m, m, destDir, @"X:\src\pasta\b.txt", @"X:\src\pasta", @"X:\src\a.txt", @"X:\src\pasta\sub",
                    @"X:\src\PASTA\", @"X:\src\a.txt", @"X:\src\pasta\sub\c.txt"));

                T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, destDir + ": sem erros: " + JobErrorsText(job));
                T.Eq(@"a.txt|pasta\|pasta\b.txt|pasta\sub\|pasta\sub\c.txt", JobNames(m, destDir), destDir + ": tudo chegou, cada um no seu lugar");
                T.Eq("", JobNames(m, @"X:\src"), destDir + ": a origem ficou vazia");
                T.True(IoSame(a, m.Read(PathUtil.Combine(destDir, "a.txt"))) && IoSame(b, m.Read(PathUtil.Combine(destDir, @"pasta\b.txt"))),
                    destDir + ": conteúdo");
                JobProgress p = job.Snapshot();
                T.Eq(p.FilesTotal, p.FilesDone, destDir + ": tudo contado como feito");
                T.Eq(0, job.Journal.Entries.Count(e => e.Kind == JournalKind.Moved && e.Path.EndsWith(@"dst\b.txt")), destDir + ": b.txt não foi solto no destino");
            }
        }

        // As pastas da origem removidas, na ordem em que saíram.
        static string JobRemovedDirs(Job job)
        {
            return string.Join("|", job.Journal.Entries.Where(e => e.Kind == JournalKind.RemovedDir).Select(e => e.Path));
        }

        // Cada pasta da origem que o mover removeu ganha uma entrada, para o desfazer recriar as vazias; a que ficou, não.
        public static void Move_RemovedSourceFolders_InJournal()
        {
            // Entre volumes: v e v\w saem (a de dentro antes); p\fica segura a si mesma e a p.
            var m = new MemLocation();
            byte[] b = IoBytes(50, 1);
            m.AddFile(@"X:\src\p\q\b.txt", b, JobTime);
            m.AddFile(@"X:\src\p\fica\c.txt", b, JobTime);
            m.AddFile(@"X:\src\v\w\d.txt", b, JobTime);
            m.CreateDir(@"X:\src\v\vazia");
            m.FailDelete(@"X:\src\p\fica\c.txt");
            Job job = JobRunToEnd(JobMove(m, m, @"Y:\dst", @"X:\src\p", @"X:\src\v"));
            T.Eq(1, job.PendingErrors.Count, "só o erro do arquivo que não saiu: " + JobErrorsText(job));
            T.Eq(@"p\|p\fica\|p\fica\c.txt", JobNames(m, @"X:\src"), "o que ficou na origem");
            var removed = new List<string>(JobRemovedDirs(job).Split('|'));
            T.Eq(@"X:\src\p\q|X:\src\v|X:\src\v\vazia|X:\src\v\w", string.Join("|", removed.OrderBy(x => x, StringComparer.Ordinal)),
                "uma entrada por pasta removida, nenhuma para as que ficaram");
            T.True(removed.IndexOf(@"X:\src\v\w") < removed.IndexOf(@"X:\src\v") && removed.IndexOf(@"X:\src\v\vazia") < removed.IndexOf(@"X:\src\v"),
                "na ordem em que saíram: a de dentro antes: " + JobRemovedDirs(job));
            foreach (JournalEntry e in job.Journal.Entries)
                if (e.Kind == JournalKind.RemovedDir)
                {
                    T.True(e.From == null && e.RecycleToken == null, "só o caminho: " + e.Path);
                    JobAssertNoSizeNoDate(e);
                }

            // No mesmo volume, mesclando: as pastas esvaziadas saem, a de dentro antes.
            m = new MemLocation();
            m.AddFile(@"X:\src\p\a.txt", b, JobTime);
            m.AddFile(@"X:\src\p\q\b.txt", b, JobTime);
            m.AddFile(@"X:\dst\p\q\outro.txt", b, JobTime);
            job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\p"));
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"X:\src\p\q|X:\src\p", JobRemovedDirs(job), "mesclar: as duas pastas, a de dentro antes");
            T.Eq(@"Moved X:\src\p\a.txt>X:\dst\p\a.txt|Moved X:\src\p\q\b.txt>X:\dst\p\q\b.txt|RemovedDir X:\src\p|RemovedDir X:\src\p\q",
                JobSortedJournalText(job), "diário");
            T.Eq("", JobNames(m, @"X:\src"), "a origem ficou vazia");

            // Um conflito segura a pasta: sem entrada para ela.
            m = new MemLocation();
            m.AddFile(@"X:\src\p\a.txt", b, JobTime);
            m.AddFile(@"X:\src\p\q\b.txt", b, JobTime);
            m.AddFile(@"X:\dst\p\a.txt", IoBytes(60, 2), TrOldModified);
            m.CreateDir(@"X:\dst\p\q");
            job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\p"));
            T.Eq(1, job.PendingConflicts.Count, "um conflito");
            T.Eq(@"X:\src\p\q", JobRemovedDirs(job), "só a pasta que saiu");
            T.Eq(@"p\|p\a.txt", JobNames(m, @"X:\src"), "a pasta com o conflito ficou");

            // Uma pasta movida inteira, renomeando, não é "removida": a entrada dela é Moved.
            m = new MemLocation();
            m.AddFile(@"X:\src\p\a.txt", b, JobTime);
            m.CreateDir(@"X:\dst");
            job = JobRunToEnd(JobMove(m, m, @"X:\dst", @"X:\src\p"));
            T.Eq(@"Moved X:\src\p>X:\dst\p", JobJournalText(job), "só Moved");
        }

        // ---- correções da revisão, rodada 2 ----
        // O destino tem Lixeira, mas o caminho do nome provisório (8 caracteres a mais) passa do que ela aceita: o antigo
        // ganha um nome curto na mesma pasta e vai para a Lixeira assim. Nunca é apagado de vez.
        public static void Move_SameVolume_Replace_LongDestPath_OldStillGoesToBin()
        {
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            string name = new string('n', 255 - @"X:\dst\".Length - 4) + ".txt";
            string from = @"X:\src\" + name, to = @"X:\dst\" + name;
            string aside = to + Tuning.AsideSuffix, shorter = PathUtil.ShortAside(to, 1);
            T.Eq(255, to.Length, "preparo: o destino cabe na Lixeira");
            T.True(aside.Length > 259 && shorter.Length < 259, "preparo: o provisório não cabe, o curto cabe");

            var m = new MemLocation();
            m.RecycleMaxPath = 259;
            m.AddFile(from, novo, JobTime);
            m.AddFile(to, velho, TrOldModified);
            var probe = new JobProbe(m);
            var steps = new List<string>();
            var deleted = new List<string>();
            probe.BeforeRename = (a, b) => steps.Add("renomear " + PathUtil.Name(a) + ">" + PathUtil.Name(b));
            probe.BeforeRecycle = paths => { steps.Add("lixeira " + PathUtil.Name(paths[0])); return null; };
            probe.BeforeDelete = p => deleted.Add(p);
            JobSpec spec = JobMove(probe, probe, @"X:\dst", from);
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(0, deleted.Count, "nada apagado de vez");
            T.Eq("renomear " + name + ">" + PathUtil.Name(aside) + "|renomear " + name + ">" + name + "|renomear " + PathUtil.Name(aside) + ">"
                + PathUtil.Name(shorter) + "|lixeira " + PathUtil.Name(shorter), string.Join("|", steps), "a ordem");
            T.Eq(1, m.RecycledCount, "o antigo está na Lixeira");
            T.Eq(1, job.Journal.Count, "uma entrada");
            JournalEntry e = job.Journal.Entries[0];
            T.True(e.Kind == JournalKind.Moved && !string.IsNullOrEmpty(e.RecycleToken), "Moved com o token do antigo");
            T.Eq(name, JobNames(m, @"X:\dst"), "só o novo no destino");
            T.True(IoSame(novo, m.Read(to)), "o novo está no destino");
            m.DeletePermanent(to);
            m.Restore(e.RecycleToken, to);
            T.True(IoSame(velho, m.Read(to)), "o token devolve o antigo com o nome de verdade");

            // O nome curto não pôde ser dado: o antigo fica com o provisório longo, e o item diz qual é.
            m = new MemLocation();
            m.RecycleMaxPath = 259;
            m.AddFile(from, novo, JobTime);
            m.AddFile(to, velho, TrOldModified);
            probe = new JobProbe(m);
            deleted.Clear();
            probe.BeforeDelete = p => deleted.Add(p);
            probe.BeforeRename = (a, b) => { if (b == shorter) throw new IOException("em uso"); };
            spec = JobMove(probe, probe, @"X:\dst", from);
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(from + ": Movido, mas o arquivo antigo ficou ao lado com o nome " + PathUtil.Name(aside) + ". em uso", JobErrorsText(job), "erro do item");
            T.True(IoSame(velho, m.Read(aside)) && IoSame(novo, m.Read(to)), "o antigo está inteiro ao lado, o novo no lugar");
            T.Eq(0, deleted.Count + m.RecycledCount, "nada apagado de vez, nada na Lixeira");
            T.True(job.Journal.Entries[0].RecycleToken == null, "sem token");

            // A Lixeira não leva o arquivo de nome curto: ele fica com esse nome, e o item diz qual é.
            m = new MemLocation();
            m.RecycleMaxPath = 259;
            m.AddFile(from, novo, JobTime);
            m.AddFile(to, velho, TrOldModified);
            m.KeepOnRecycle(shorter);
            probe = new JobProbe(m);
            deleted.Clear();
            probe.BeforeDelete = p => deleted.Add(p);
            spec = JobMove(probe, probe, @"X:\dst", from);
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(from + ": Movido, mas o arquivo antigo ficou ao lado com o nome " + PathUtil.Name(shorter) + ". Não foi possível enviar para a Lixeira.",
                JobErrorsText(job), "erro do item");
            T.True(IoSame(velho, m.Read(shorter)) && IoSame(novo, m.Read(to)), "o antigo está inteiro com o nome curto");
            T.Eq(0, deleted.Count + m.RecycledCount, "nada apagado de vez, nada na Lixeira");

            // Nem o nome curto cabe na Lixeira: o antigo fica ao lado, sem nenhuma troca de nome a mais.
            m = new MemLocation();
            m.RecycleMaxPath = @"X:\dst\a.txt".Length;
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            probe = new JobProbe(m);
            deleted.Clear();
            probe.BeforeDelete = p => deleted.Add(p);
            spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            job = JobRunToEnd(spec);
            T.Eq(@"X:\src\a.txt: Movido, mas o arquivo antigo ficou ao lado com o nome a.txt" + Tuning.AsideSuffix + ". Não foi possível enviar para a Lixeira.",
                JobErrorsText(job), "erro do item");
            T.True(IoSame(velho, m.Read(@"X:\dst\a.txt" + Tuning.AsideSuffix)) && IoSame(novo, m.Read(@"X:\dst\a.txt")), "o antigo ao lado, o novo no lugar");
            T.Eq(0, deleted.Count + m.RecycledCount + probe.RecycleSizes.Count, "nada apagado de vez, a Lixeira nem foi chamada");
        }

        // Substituir como padrão numa pasta com Lixeira, mas o caminho deste arquivo não cabe nela: o antigo seria apagado
        // de vez sem o aviso que a pasta sem Lixeira dá. O item vira conflito e o antigo fica inteiro.
        public static void Job_PresetReplace_FileTooLongForBin_BecomesConflict()
        {
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            foreach (bool move in new[] { false, true })
            {
                string what = move ? "mover: " : "copiar: ";
                var m = new MemLocation();
                m.RecycleMaxPath = @"X:\dst\a.txt".Length - 1;   // a pasta cabe na Lixeira, o arquivo não
                m.AddFile(@"X:\src\a.txt", novo, JobTime);
                m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
                var probe = new JobProbe(m);
                var deleted = new List<string>();
                probe.BeforeDelete = p => deleted.Add(p);
                JobSpec spec = move ? JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt") : JobCopy(probe, probe, @"X:\dst", @"X:\src\a.txt");
                spec.Policy = ConflictPolicy.Replace;
                Job job = JobRunToEnd(spec);
                T.Eq(1, job.Snapshot().Conflicts, what + "um conflito");
                T.Eq(0, deleted.Count + m.RecycledCount, what + "nada apagado nem na Lixeira");
                T.True(IoSame(velho, m.Read(@"X:\dst\a.txt")), what + "o antigo está inteiro");
                T.True(IoSame(novo, m.Read(@"X:\src\a.txt")), what + "a origem continua");

                // Sem Lixeira nenhuma na pasta, Substituir foi aceito sabendo disso: substitui.
                m = new MemLocation();
                m.RecycleSupported = false;
                m.AddFile(@"X:\src\a.txt", novo, JobTime);
                m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
                spec = move ? JobMove(m, m, @"X:\dst", @"X:\src\a.txt") : JobCopy(m, m, @"X:\dst", @"X:\src\a.txt");
                spec.Policy = ConflictPolicy.Replace;
                job = JobRunToEnd(spec);
                T.Eq(0, job.Snapshot().Conflicts, what + "sem Lixeira na pasta: nenhum conflito");
                T.True(IoSame(novo, m.Read(@"X:\dst\a.txt")), what + "substituído");
            }
        }

        // F6 com milhares de itens da mesma pasta: a pergunta "mesmo volume?" (lenta no Windows: GetVolumePathName anda o
        // caminho todo) é feita uma vez pela pasta, não por item. Um link de pasta pode ser outro volume: ele é perguntado
        // por si.
        public static void Move_SameVolume_AskedOncePerFolder()
        {
            var m = new MemLocation();
            var paths = new List<string>();
            for (int i = 0; i < 500; i++)
            {
                string p = @"X:\src\f" + i + ".txt";
                m.AddFile(p, IoBytes(10, i), JobTime);
                paths.Add(p);
            }
            m.AddDir(@"X:\src\sub");
            paths.Add(@"X:\src\sub");
            m.AddDir(@"X:\src\cartao");
            m.SetFlags(@"X:\src\cartao", ItemFlags.DirLink);
            paths.Add(@"X:\src\cartao");
            m.AddDir(@"X:\dst");
            var probe = new JobProbe(m);
            var asked = new List<string>();
            probe.SameVolumeHook = (a, b) => { lock (asked) asked.Add(a); return m.SameVolume(a, b); };
            JobSpec spec = JobMove(probe, probe, @"X:\dst", paths.ToArray());
            T.True(InstantOps.IsInstant(spec), "instantâneo");
            T.Eq(@"X:\src|X:\src\cartao", string.Join("|", asked), "IsInstant: a pasta uma vez e o link por si");
            asked.Clear();
            Job job = JobRunToEnd(spec);
            T.Eq(0, job.PendingErrors.Count, "sem erros: " + JobErrorsText(job));
            T.Eq(@"X:\src|X:\src\cartao", string.Join("|", asked), "mover: a pasta uma vez e o link por si");

            // O link de outro volume não é renomeado: IsInstant diz não.
            probe.SameVolumeHook = (a, b) => !a.EndsWith("cartao") && m.SameVolume(a, b);
            T.True(!InstantOps.IsInstant(JobMove(probe, probe, @"X:\dst", @"X:\dst\f1.txt", @"X:\dst\cartao")), "com o link de outro volume: não");
        }

        // O mesmo no disco e na Lixeira de verdade, com o destino a 255 caracteres. A Lixeira fica como estava.
        public static void Job_RealDisk_MoveSameVolume_Replace_LongDestPath_TokenRestoresOldName()
        {
            string d = T.TempDir();
            string src = Path.Combine(d, "s"), dst = Path.Combine(d, "dst");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(dst);
            string name = new string('n', 255 - dst.Length - 1 - 4) + ".txt";
            string from = Path.Combine(src, name), to = Path.Combine(dst, name);
            T.Eq(255, to.Length, "preparo");
            File.WriteAllText(from, "novo, maior");
            File.WriteAllText(to, "antigo");
            FsLocation fs = FsLocation.Instance;
            try
            {
                if (!fs.CanRecycle(to))
                {
                    Console.WriteLine("SKIP Job_RealDisk_MoveSameVolume_Replace_LongDestPath_TokenRestoresOldName: a pasta de testes nao tem Lixeira");
                    return;
                }
                T.True(!fs.CanRecycle(to + Tuning.AsideSuffix), "preparo: o caminho do provisório não cabe na Lixeira");
                JobSpec spec = JobMove(fs, fs, dst, from);
                spec.Policy = ConflictPolicy.Replace;
                Job job = JobRunToEnd(spec);
                T.Eq(0, job.PendingErrors.Count + job.PendingConflicts.Count, "sem erros: " + JobErrorsText(job));
                T.Eq(1, job.Journal.Count, "uma entrada");
                JournalEntry e = job.Journal.Entries[0];
                T.True(!string.IsNullOrEmpty(e.RecycleToken), "com o token do antigo: ele não foi apagado de vez");
                T.True(File.Exists(e.RecycleToken), "o antigo está na Lixeira");
                T.Eq("novo, maior", File.ReadAllText(to), "o novo está no destino");
                T.Eq(1, Directory.GetFileSystemEntries(dst).Length, "nenhum temporário no destino");

                fs.Rename(to, from);
                fs.Restore(e.RecycleToken, to);
                T.Eq("antigo", File.ReadAllText(to), "o antigo de volta, com o nome de verdade");
                T.True(!File.Exists(e.RecycleToken), "a Lixeira ficou sem ele");
            }
            finally { RecycleCleanup(d); }
        }

        // A origem não entra, o antigo não volta para o nome dele, e o trabalho é cancelado enquanto espera o dispositivo:
        // o aviso de onde o antigo ficou não se perde com o cancelamento.
        public static void Move_SameVolume_Replace_CancelWhileWaiting_KeepsMessageAboutAside()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(100, 1), velho = IoBytes(77, 2);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);
            m.AddFile(@"X:\dst\a.txt", velho, TrOldModified);
            string aside = @"X:\dst\a.txt" + Tuning.AsideSuffix;
            var probe = new JobProbe(m);
            bool gone = false;
            probe.BeforeRename = (from, to) =>
            {
                if (from != @"X:\src\a.txt" && from != aside) return;
                Volatile.Write(ref gone, true);
                throw new IOException("O dispositivo não está pronto.");
            };
            probe.OnlineHook = path => !Volatile.Read(ref gone);
            JobSpec spec = JobMove(probe, probe, @"X:\dst", @"X:\src\a.txt");
            spec.Policy = ConflictPolicy.Replace;
            var job = new Job(spec);
            JobRunner r = JobStart(job);
            JobAwait(r, JobState.WaitingDevice, "espera o dispositivo");
            job.Cancel();
            JobFinish(r);
            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled");
            T.Eq(@"X:\src\a.txt: O dispositivo não está pronto. O arquivo antigo ficou com o nome a.txt" + Tuning.AsideSuffix + ".",
                JobErrorsText(job), "o erro do item fica, com o nome do arquivo posto de lado");
            T.True(IoSame(velho, m.Read(aside)) && IoSame(novo, m.Read(@"X:\src\a.txt")), "nenhum dos dois se perdeu");
            T.Eq(0, job.Journal.Count, "diário vazio");
        }

        // Uma identidade que não veio (dispositivo fora do ar naquele instante) não fica guardada: a raiz seguinte pergunta
        // de novo, e o destino dentro da origem é recusado.
        public static void Job_DestInsideSource_UnknownIdentity_NotCached()
        {
            foreach (bool move in new[] { false, true })
            {
                string msg = move ? "mover" : "copiar";
                var m = new MemLocation();
                byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
                m.AddFile(@"X:\src\a.txt", a, JobTime);
                m.AddFile(@"X:\src\pasta\b.txt", b, JobTime);
                m.AddFile(@"X:\outra\d.txt", b, JobTime);
                m.Alias(@"S:\", @"X:\src\pasta");
                var probe = new JobProbe(m);
                int asked = 0;
                probe.FileIdUnknown = path => path == @"S:\" && Interlocked.Increment(ref asked) == 1;
                JobSpec spec = move ? JobMove(probe, probe, @"S:\", @"X:\outra", @"X:\src") : JobCopy(probe, probe, @"S:\", @"X:\outra", @"X:\src");
                Job job = JobRunToEnd(spec);
                T.True(asked >= 2, msg + ": a identidade do destino foi pedida de novo para a segunda raiz");
                T.Eq(@"X:\src: " + JobTextInside, JobErrorsText(job), msg + ": a raiz que contém o destino é recusada");
                T.Eq(@"a.txt|pasta\|pasta\b.txt|pasta\outra\|pasta\outra\d.txt", JobNames(m, @"X:\src"), msg + ": só a outra raiz chegou");
            }
        }

        // ---- decidir os conflitos no fim e repetir os erros ----
        const string JobTextFolderInTheWay = "Já existe uma pasta com o nome deste arquivo.";
        const string JobTextGone = "O item de origem não existe mais.";

        // Um conflito por nome: na origem (X:\src) o arquivo novo, no destino (Y:\dst) um antigo e diferente. Devolve o
        // trabalho já terminado, com os conflitos pendentes.
        static Job JobConflicts(MemLocation m, JobKind kind, params string[] names)
        {
            var paths = new List<string>();
            for (int i = 0; i < names.Length; i++)
            {
                m.AddFile(@"X:\src\" + names[i], IoBytes(300 + i, 10 + i), JobTime);
                m.AddFile(@"Y:\dst\" + names[i], IoBytes(200 + i, 20 + i), TrOldModified);
                paths.Add(@"X:\src\" + names[i]);
            }
            JobSpec spec = JobCopy(m, m, JobDst, paths.ToArray());
            spec.Kind = kind;
            Job job = JobRunToEnd(spec);
            T.Eq(names.Length, job.PendingConflicts.Count, "os conflitos da primeira passada");
            return job;
        }

        static void JobRunAgain(Job job)
        {
            JobFinish(JobStart(job));
            T.Eq(JobState.Finished, job.Snapshot().State, "a nova passada terminou");
        }

        public static void Resolve_Replace_OverwritesAndJournalsReplaced()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");
            byte[] novo = m.Read(@"X:\src\a.txt");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            T.Eq(0, job.PendingConflicts.Count, "o conflito saiu da lista");
            T.Eq(JobState.Queued, job.Snapshot().State, "com trabalho recolocado, volta a Queued");
            JobRunAgain(job);

            T.True(IoSame(novo, m.Read(@"Y:\dst\a.txt")), "substituído pelo novo");
            T.Eq("a.txt", JobNames(m, JobDst), "sem temporário");
            T.Eq(@"Replaced Y:\dst\a.txt", JobJournalText(job), "Replaced no diário");
            T.True(job.Journal.Entries[0].RecycleToken != null, "com o token do antigo");
            T.Eq(1, m.RecycledCount, "o antigo está na Lixeira");
            JobProgress p = job.Snapshot();
            T.Eq(1, p.Copied, "Copied");
            T.Eq(0, p.Conflicts + p.Errors, "nada pendente");
        }

        public static void Resolve_Skip_LeavesExisting_NoJournal()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");
            byte[] velho = m.Read(@"Y:\dst\a.txt");
            int writes = m.WriteCount;
            job.Resolve(job.PendingConflicts, ConflictChoice.Skip);
            JobRunAgain(job);

            T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), "o existente intacto");
            T.Eq(TrOldModified, m.Stat(@"Y:\dst\a.txt").ModifiedUtc, "com a data dele");
            T.Eq(0, job.Journal.Count, "diário vazio");
            T.Eq(writes, m.WriteCount, "nada gravado");
            JobProgress p = job.Snapshot();
            T.Eq(0, p.Copied + p.Identical + p.Conflicts + p.Errors, "pular não copia, não é igual, nem conflito, nem erro");
        }

        public static void Resolve_KeepBoth_CreatesCounterName()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");
            byte[] novo = m.Read(@"X:\src\a.txt"), velho = m.Read(@"Y:\dst\a.txt");
            job.Resolve(job.PendingConflicts, ConflictChoice.KeepBoth);
            JobRunAgain(job);

            T.Eq("a (2).txt|a.txt", JobNames(m, JobDst), "o novo ganhou o nome com contador");
            T.True(IoSame(novo, m.Read(@"Y:\dst\a (2).txt")), "conteúdo do novo");
            T.True(IoSame(velho, m.Read(@"Y:\dst\a.txt")), "o existente intacto");
            T.Eq(@"Created Y:\dst\a (2).txt", JobJournalText(job), "Created com o nome que ficou");
            T.Eq(0, m.RecycledCount, "nada na Lixeira");
        }

        public static void Resolve_ReplaceIfNewer_OnlyNewerReplaced()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(300, 1), velho = IoBytes(200, 2), antigaNaOrigem = IoBytes(310, 3), recenteNoDestino = IoBytes(210, 4);
            m.AddFile(@"X:\src\a.txt", novo, JobTime);                   // a origem é mais nova
            m.AddFile(@"Y:\dst\a.txt", velho, TrOldModified);
            m.AddFile(@"X:\src\b.txt", antigaNaOrigem, TrOldModified);   // o destino é mais novo
            m.AddFile(@"Y:\dst\b.txt", recenteNoDestino, JobTime);
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\a.txt", @"X:\src\b.txt"));
            T.Eq(2, job.PendingConflicts.Count, "dois conflitos");
            job.Resolve(job.PendingConflicts, ConflictChoice.ReplaceIfNewer);
            JobRunAgain(job);

            T.True(IoSame(novo, m.Read(@"Y:\dst\a.txt")), "o mais novo substituiu");
            T.True(IoSame(recenteNoDestino, m.Read(@"Y:\dst\b.txt")), "o do destino, mais novo, ficou");
            T.Eq(@"Replaced Y:\dst\a.txt", JobJournalText(job), "só um substituído");
            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count, "nada pendente");
            T.Eq(1, m.RecycledCount, "só um antigo na Lixeira");
        }

        public static void Resolve_Subset_OthersStayPending()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt", "b.txt", "c.txt");
            byte[] novoB = m.Read(@"X:\src\b.txt"), velhoA = m.Read(@"Y:\dst\a.txt"), velhoC = m.Read(@"Y:\dst\c.txt");
            job.Resolve(job.PendingConflicts.Where(c => c.Source.Name == "b.txt").ToList(), ConflictChoice.Replace);
            T.Eq("a.txt|c.txt", string.Join("|", job.PendingConflicts.Select(c => c.Source.Name)), "os outros continuam na lista");
            JobRunAgain(job);

            T.True(IoSame(novoB, m.Read(@"Y:\dst\b.txt")), "o escolhido foi substituído");
            T.True(IoSame(velhoA, m.Read(@"Y:\dst\a.txt")) && IoSame(velhoC, m.Read(@"Y:\dst\c.txt")), "os outros intactos");
            T.Eq("a.txt|c.txt", string.Join("|", job.PendingConflicts.Select(c => c.Source.Name)), "e continuam pendentes depois");
            T.Eq(@"Replaced Y:\dst\b.txt", JobJournalText(job), "só o escolhido no diário");
        }

        // Entre volumes e no mesmo volume: o arquivo em conflito dentro de uma pasta movida. Depois de decidido, a origem
        // dele sai e as pastas que ele segurava também.
        public static void Resolve_Move_Replace_ThenSourceDeleted()
        {
            var m = new MemLocation();
            byte[] novo = IoBytes(300, 1), outro = IoBytes(100, 2);
            m.AddFile(@"X:\src\p\sub\a.txt", novo, JobTime);
            m.AddFile(@"X:\src\p\b.txt", outro, JobTime);
            m.AddFile(@"Y:\dst\p\sub\a.txt", IoBytes(200, 3), TrOldModified);
            Job job = JobRunToEnd(JobMove(m, m, JobDst, @"X:\src\p"));
            T.Eq(1, job.PendingConflicts.Count, "entre volumes: um conflito");
            T.Eq(@"sub\|sub\a.txt", JobNames(m, @"X:\src\p"), "entre volumes: o arquivo em conflito segura as pastas");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            JobRunAgain(job);

            T.True(IoSame(novo, m.Read(@"Y:\dst\p\sub\a.txt")), "entre volumes: substituído");
            T.True(m.Stat(@"X:\src\p") == null, "entre volumes: a origem saiu, com as pastas que esvaziaram");
            T.True(m.Stat(@"X:\src") != null, "entre volumes: a pasta acima da raiz fica");
            JournalEntry moved = job.Journal.Entries.First(e => e.Path == @"Y:\dst\p\sub\a.txt");
            T.Eq(JournalKind.Moved, moved.Kind, "entre volumes: Moved");
            T.Eq(@"X:\src\p\sub\a.txt", moved.From, "entre volumes: From");
            T.True(moved.RecycleToken != null, "entre volumes: com o token do antigo");
            T.Eq(2, job.Journal.Entries.Count(e => e.Kind == JournalKind.RemovedDir), "entre volumes: as duas pastas removidas no diário");
            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count, "entre volumes: nada pendente: " + JobErrorsText(job));
            JobAssertNoTemp(m, JobDst);

            // No mesmo volume a pasta de destino já existe: os filhos são renomeados um a um, e o conflito fica para o fim.
            var s = new MemLocation();
            s.AddFile(@"X:\s2\q\a.txt", novo, JobTime);
            s.AddFile(@"X:\d2\q\a.txt", IoBytes(200, 3), TrOldModified);
            job = JobRunToEnd(JobMove(s, s, @"X:\d2", @"X:\s2\q"));
            T.Eq(1, job.PendingConflicts.Count, "no mesmo volume: um conflito");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            JobRunAgain(job);
            T.True(IoSame(novo, s.Read(@"X:\d2\q\a.txt")), "no mesmo volume: substituído");
            T.True(s.Stat(@"X:\s2\q") == null, "no mesmo volume: a pasta da origem saiu");
            T.Eq(0, s.WriteCount, "no mesmo volume: só renomeou");
            T.Eq(1, s.RecycledCount, "no mesmo volume: o antigo está na Lixeira");
            moved = job.Journal.Entries.First(e => e.Kind == JournalKind.Moved);
            T.True(moved.RecycleToken != null, "no mesmo volume: Moved com o token do antigo");
            T.Eq("a.txt", JobNames(s, @"X:\d2\q"), "no mesmo volume: sem nada posto de lado");
        }

        public static void Resolve_ExistingBecameFolder_Replace_IsError()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");
            m.DeletePermanent(@"Y:\dst\a.txt");
            byte[] dentro = IoBytes(50, 9);
            m.AddFile(@"Y:\dst\a.txt\dentro.txt", dentro, JobTime);   // o existente virou pasta depois do conflito
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            JobRunAgain(job);

            IList<ItemError> errors = job.PendingErrors;
            T.Eq(1, errors.Count, "um erro");
            T.Eq(JobTextFolderInTheWay, errors[0].Message, "mensagem");
            T.Eq(@"X:\src\a.txt", errors[0].Source.Path, "origem");
            T.Eq(@"Y:\dst\a.txt", errors[0].DestPath, "destino");
            T.Eq(0, job.PendingConflicts.Count, "não volta a ser conflito");
            T.True(IoSame(dentro, m.Read(@"Y:\dst\a.txt\dentro.txt")), "a pasta intacta");
            T.Eq(0, m.RecycledCount + job.Journal.Count, "nada na Lixeira, nada no diário");
        }

        public static void Resolve_DestinationGone_CopiesPlainly()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt", "b.txt");
            byte[] novoA = m.Read(@"X:\src\a.txt");
            m.DeletePermanent(@"Y:\dst\a.txt");   // o existente sumiu
            m.DeletePermanent(@"X:\src\b.txt");   // a origem sumiu
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            JobRunAgain(job);

            T.True(IoSame(novoA, m.Read(@"Y:\dst\a.txt")), "o arquivo chegou");
            T.Eq(@"Created Y:\dst\a.txt", JobJournalText(job), "uma cópia simples: Created, não Replaced");
            T.Eq(0, m.RecycledCount, "nada na Lixeira");
            T.Eq(@"X:\src\b.txt: " + JobTextGone, JobErrorsText(job), "a origem que sumiu vira erro");
            T.True(m.Stat(@"Y:\dst\b.txt") != null, "o existente do item sem origem fica");
        }

        // ---- revisão, rodada 1 ----

        // Uma pasta cuja listagem falha depois de entregar o primeiro bloco: os filhos dele já foram tratados (um em
        // conflito, um com erro, um copiado) e a pasta também tem erro. Devolve o trabalho terminado e conta as gravações
        // por caminho no destino.
        static Job JobFolderFailsAfterChunk(MemLocation m, Dictionary<string, int> writes, out byte[] novoE)
        {
            novoE = IoBytes(120, 5);
            m.AddFile(@"X:\src\pasta\c.txt", IoBytes(300, 1), JobTime);
            m.AddFile(@"X:\src\pasta\e.txt", novoE, JobTime);
            m.AddFile(@"X:\src\pasta\ok.txt", IoBytes(90, 3), JobTime);
            m.AddFile(@"Y:\dst\pasta\c.txt", IoBytes(200, 2), TrOldModified);
            m.FailRead(@"X:\src\pasta\e.txt");
            var src = new JobProbe(m);
            var dst = new JobProbe(m);
            bool failing = true;
            src.AfterChunk = (dir, k) => { if (Volatile.Read(ref failing) && dir == @"X:\src\pasta") throw new IOException("A listagem falhou."); };
            dst.BeforeOpenWrite = path => { lock (writes) { int n; writes.TryGetValue(path, out n); writes[path] = n + 1; } };
            Job job = JobRunToEnd(JobCopy(src, dst, JobDst, @"X:\src\pasta"));
            T.Eq("c.txt", string.Join("|", job.PendingConflicts.Select(c => c.Source.Name)), "primeira passada: o conflito");
            T.Eq(2, job.PendingErrors.Count, "primeira passada: o erro do arquivo e o da pasta: " + JobErrorsText(job));
            Volatile.Write(ref failing, false);
            m.ClearFailRead(@"X:\src\pasta\e.txt");
            lock (writes) writes.Clear();
            return job;
        }

        public static void RetryErrors_FolderFailedAfterChunk_EachItemOnce()
        {
            var m = new MemLocation();
            var writes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            byte[] novoE;
            Job job = JobFolderFailsAfterChunk(m, writes, out novoE);
            job.RetryErrors();
            T.Eq(0, job.PendingConflicts.Count, "o conflito de dentro da pasta sai: a pasta percorrida de novo o encontra");
            JobRunAgain(job);

            T.Eq("c.txt", string.Join("|", job.PendingConflicts.Select(c => c.Source.Name)), "o conflito aparece uma vez");
            T.Eq(0, job.PendingErrors.Count, "nada com erro: " + JobErrorsText(job));
            T.True(IoSame(novoE, m.Read(@"Y:\dst\pasta\e.txt")), "o arquivo com erro chegou");
            lock (writes)
            {
                T.Eq(1, writes.ContainsKey(@"Y:\dst\pasta\e.txt") ? writes[@"Y:\dst\pasta\e.txt"] : 0, "gravado uma vez");
                T.Eq(1, writes.Count, "nada mais gravado");
            }
            JobProgress p = job.Snapshot();
            T.Eq(3, p.FilesTotal, "FilesTotal conta cada arquivo uma vez");
            T.Eq(3, p.FilesDone, "FilesDone conta cada arquivo uma vez");
            T.Eq(1, p.Conflicts, "Conflicts");
            T.Eq(1, p.Identical, "o que já tinha chegado é igual");
        }

        // A decisão de um item dentro da pasta recolocada vale quando a pasta percorrida de novo o encontra.
        public static void RetryErrors_FolderFailedAfterChunk_DecisionInsideApplied()
        {
            var m = new MemLocation();
            var writes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            byte[] novoE;
            Job job = JobFolderFailsAfterChunk(m, writes, out novoE);
            byte[] novoC = m.Read(@"X:\src\pasta\c.txt");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            job.RetryErrors();
            JobRunAgain(job);

            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count, "nada pendente: " + JobErrorsText(job));
            T.True(IoSame(novoC, m.Read(@"Y:\dst\pasta\c.txt")), "o decidido foi substituído");
            lock (writes)
            {
                T.Eq(1, writes[@"Y:\dst\pasta\c.txt"], "uma vez");
                T.Eq(1, writes[@"Y:\dst\pasta\e.txt"], "uma vez");
                T.Eq(2, writes.Count, "nada mais gravado");
            }
            T.Eq(3, job.Snapshot().FilesTotal, "FilesTotal conta cada arquivo uma vez");
        }

        // Decisões em mais de uma chamada, a última valendo para o mesmo item, e erros recolocados: uma passada faz tudo.
        public static void Resolve_Accumulates_WithRetry_OnePassAppliesAll()
        {
            var m = new MemLocation();
            byte[] novoA = IoBytes(300, 1), velhoB = IoBytes(210, 4), e = IoBytes(100, 5);
            m.AddFile(@"X:\src\a.txt", novoA, JobTime);
            m.AddFile(@"Y:\dst\a.txt", IoBytes(200, 2), TrOldModified);
            m.AddFile(@"X:\src\b.txt", IoBytes(310, 3), JobTime);
            m.AddFile(@"Y:\dst\b.txt", velhoB, TrOldModified);
            m.AddFile(@"X:\src\e.txt", e, JobTime);
            m.FailRead(@"X:\src\e.txt");
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\a.txt", @"X:\src\b.txt", @"X:\src\e.txt"));
            Conflict ca = job.PendingConflicts.Single(c => c.Source.Name == "a.txt");
            Conflict cb = job.PendingConflicts.Single(c => c.Source.Name == "b.txt");
            T.Eq(1, job.PendingErrors.Count, "um erro");

            job.Resolve(new List<Conflict> { cb }, ConflictChoice.Replace);
            T.Eq(JobState.Queued, job.Snapshot().State, "Queued");
            job.Resolve(new List<Conflict> { ca }, ConflictChoice.Replace);   // aceito com o trabalho Queued
            job.Resolve(new List<Conflict> { cb }, ConflictChoice.Skip);      // a decisão nova troca a anterior
            m.ClearFailRead(@"X:\src\e.txt");
            job.RetryErrors();
            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count, "tudo recolocado");
            List<JobState> states = JobStates(job);
            JobRunAgain(job);

            T.Eq("Running,Finished", JobStateText(states), "uma passada só");
            T.True(IoSame(novoA, m.Read(@"Y:\dst\a.txt")), "a: substituído");
            T.True(IoSame(velhoB, m.Read(@"Y:\dst\b.txt")), "b: pulado, vale a última decisão");
            T.True(IoSame(e, m.Read(@"Y:\dst\e.txt")), "e: o erro repetido copiou");
            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count, "nada pendente");
            T.Eq(@"Created Y:\dst\e.txt|Replaced Y:\dst\a.txt", JobSortedJournalText(job), "diário");
        }

        // O destino mudou depois do conflito: substituir não vale para um arquivo que o dono não viu. Volta a ser conflito,
        // com o existente de agora. Manter os dois não depende dele.
        public static void Resolve_DestinationChanged_ReplaceBecomesConflictAgain()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt", "b.txt");
            byte[] outroA = IoBytes(250, 7), outroB = IoBytes(260, 8), novoB = m.Read(@"X:\src\b.txt");
            job.Resolve(job.PendingConflicts.Where(c => c.Source.Name == "a.txt").ToList(), ConflictChoice.Replace);
            job.Resolve(job.PendingConflicts.Where(c => c.Source.Name == "b.txt").ToList(), ConflictChoice.KeepBoth);
            m.AddFile(@"Y:\dst\a.txt", outroA, JobTime);   // outro tamanho e outra data
            m.AddFile(@"Y:\dst\b.txt", outroB, JobTime);
            JobRunAgain(job);

            T.True(IoSame(outroA, m.Read(@"Y:\dst\a.txt")), "a: o arquivo novo do destino ficou");
            T.Eq("a.txt", string.Join("|", job.PendingConflicts.Select(c => c.Source.Name)), "a volta a ser conflito");
            T.Eq(250L, job.PendingConflicts[0].Existing.Size, "com o existente de agora");
            T.Eq(JobTime, job.PendingConflicts[0].Existing.ModifiedUtc, "com a data de agora");
            T.True(IoSame(outroB, m.Read(@"Y:\dst\b.txt")) && IoSame(novoB, m.Read(@"Y:\dst\b (2).txt")), "b: manter os dois aplicado");
            T.Eq(0, m.RecycledCount, "nada na Lixeira");
        }

        // Cancelado entre Resolve/RetryErrors e Run: o recolocado volta para as listas como estava.
        public static void Resolve_CancelBeforeRun_PutsBackConflictsAndErrors()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(300, 1), JobTime);
            m.AddFile(@"Y:\dst\a.txt", IoBytes(200, 2), TrOldModified);
            m.AddFile(@"X:\src\e.txt", IoBytes(100, 5), JobTime);
            m.FailRead(@"X:\src\e.txt");
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\a.txt", @"X:\src\e.txt"));
            Conflict c = job.PendingConflicts[0];
            ItemError err = job.PendingErrors[0];
            int writes = m.WriteCount;
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            job.RetryErrors();
            job.Cancel();
            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled");
            T.True(job.PendingConflicts.Count == 1 && ReferenceEquals(c, job.PendingConflicts[0]), "o conflito voltou como estava");
            T.True(job.PendingErrors.Count == 1 && ReferenceEquals(err, job.PendingErrors[0]), "o erro voltou como estava");
            job.Run();
            T.Eq(writes, m.WriteCount, "nada gravado");
        }

        // Cancelada a passada antes de tratar os decididos: eles voltam a ser conflitos, com os dados de antes.
        public static void Resolve_CancelDuringPass_UntreatedBackAsConflicts()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt", "b.txt");
            var before = new List<Conflict>(job.PendingConflicts);
            byte[] velhoA = m.Read(@"Y:\dst\a.txt"), velhoB = m.Read(@"Y:\dst\b.txt");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            m.WriteGate = new ManualResetEventSlim(false);
            JobRunner r = JobStart(job);
            try
            {
                JobAwait(r, JobState.Running, "rodando");
                job.Cancel();
            }
            finally { m.WriteGate.Set(); }
            JobFinish(r);

            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled");
            T.True(IoSame(velhoA, m.Read(@"Y:\dst\a.txt")) && IoSame(velhoB, m.Read(@"Y:\dst\b.txt")), "nada substituído");
            T.Eq(2, job.PendingConflicts.Count, "os dois voltaram");
            T.True(before.All(c => job.PendingConflicts.Contains(c)), "os mesmos conflitos, com os dados de antes");
            JobAssertNoTemp(m, JobDst);
        }

        // Mover, cancelado entre RetryErrors e Run: a origem que faltava apagar volta a ser o mesmo erro.
        public static void RetryErrors_SourceLeft_CancelBeforeRun_PutsBack()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), JobTime);
            m.AddDir(JobDst);
            m.FailDelete(@"X:\src\a.txt");
            JobSpec spec = JobCopy(m, m, JobDst, @"X:\src\a.txt");
            spec.Kind = JobKind.Move;
            Job job = JobRunToEnd(spec);
            T.Eq(1, job.PendingErrors.Count, "a origem não saiu");
            ItemError err = job.PendingErrors[0];
            job.RetryErrors();
            job.Cancel();
            T.True(job.PendingErrors.Count == 1 && ReferenceEquals(err, job.PendingErrors[0]), "o erro voltou como estava");
        }

        // Um Run() começado logo depois do aviso de Finished, antes de o Run() anterior voltar: o anterior não descarta o
        // cancelamento do novo, e Cancel ainda para a passada nova.
        public static void Run_StartedRightAfterFinished_KeepsItsCancellation()
        {
            var m = new MemLocation();
            int big = 2 * Tuning.SmallFile;
            m.AddFile(@"X:\src\a.bin", IoBytes(big, 1), JobTime);
            m.AddFile(@"Y:\dst\a.bin", IoBytes(big + 1, 2), TrOldModified);
            m.AddFile(@"X:\src\b.bin", IoBytes(big, 3), JobTime);
            m.AddFile(@"Y:\dst\b.bin", IoBytes(big + 1, 4), TrOldModified);
            byte[] velhoB = m.Read(@"Y:\dst\b.bin");
            var dst = new JobProbe(m);
            var writing = new ManualResetEventSlim(false);
            dst.BeforeOpenWrite = path => writing.Set();
            var job = new Job(JobCopy(m, dst, JobDst, @"X:\src\a.bin", @"X:\src\b.bin"));
            JobRunner second = null;
            int once = 0;
            job.StateChanged += delegate
            {
                if (job.Snapshot().State != JobState.Finished || Interlocked.Exchange(ref once, 1) != 0) return;
                // Na thread do primeiro Run(), antes de ele voltar.
                m.WriteGate = new ManualResetEventSlim(false);
                job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
                second = JobStart(job);
                writing.Wait(15000);
            };
            job.Run();
            T.True(second != null && writing.IsSet, "a segunda passada começou a gravar antes de o primeiro Run() voltar");
            job.Cancel();
            m.WriteGate.Set();
            JobFinish(second);

            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled");
            T.Eq(0, job.PendingErrors.Count, "sem erro interno: " + JobErrorsText(job));
            T.True(IoSame(velhoB, m.Read(@"Y:\dst\b.bin")), "a passada parou: o segundo não foi substituído");
            JobAssertNoTemp(m, JobDst);
        }

        // ---- revisão, rodada 2 ----

        // Cancelado entre RetryErrors e Run com uma pasta recolocada: o que ela levou de dentro dela (o conflito e o erro
        // do arquivo) volta junto com o erro dela.
        public static void RetryErrors_Folder_CancelBeforeRun_PutsBackWhatItTook()
        {
            var m = new MemLocation();
            var writes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            byte[] novoE;
            Job job = JobFolderFailsAfterChunk(m, writes, out novoE);
            Conflict c = job.PendingConflicts[0];
            var errors = new List<ItemError>(job.PendingErrors);
            job.RetryErrors();
            T.Eq(0, job.PendingConflicts.Count + job.PendingErrors.Count, "tudo recolocado");
            job.Cancel();

            T.True(job.PendingConflicts.Count == 1 && ReferenceEquals(c, job.PendingConflicts[0]), "o conflito de dentro da pasta voltou");
            T.Eq(2, job.PendingErrors.Count, "os dois erros voltaram: " + JobErrorsText(job));
            T.True(errors.All(err => job.PendingErrors.Contains(err)), "os mesmos erros");
        }

        // Mover no mesmo volume, decidido "manter os dois": o renomear cai para a cópia (outro dispositivo por baixo) e a
        // passada é cancelada na cópia. O item não foi tratado: volta a ser o mesmo conflito.
        public static void Resolve_RenameFallsToCopy_CancelledThere_BackAsConflict()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(300, 1), JobTime);
            m.AddFile(@"X:\dst\a.txt", IoBytes(200, 2), TrOldModified);
            var p = new JobProbe(m);
            JobSpec spec = JobCopy(p, p, @"X:\dst", @"X:\src\a.txt");
            spec.Kind = JobKind.Move;
            Job job = JobRunToEnd(spec);
            Conflict c = job.PendingConflicts.Single();
            job.Resolve(job.PendingConflicts, ConflictChoice.KeepBoth);
            m.RenameNotSameDevice(1);
            p.BeforeOpenWrite = path => job.Cancel();
            JobRunAgainCancelled(job);

            T.True(job.PendingConflicts.Count == 1 && ReferenceEquals(c, job.PendingConflicts[0]), "o mesmo conflito voltou");
            T.True(m.Stat(@"X:\src\a.txt") != null, "a origem ficou");
            T.Eq("a.txt", JobNames(m, @"X:\dst"), "nada novo no destino");
        }

        static void JobRunAgainCancelled(Job job)
        {
            JobFinish(JobStart(job));
            T.Eq(JobState.Cancelled, job.Snapshot().State, "a passada foi cancelada");
        }

        // Uma falha interna também encerra a passada antes da hora: os decididos que ela não tratou voltam a ser conflitos.
        public static void Resolve_InternalFailure_UntreatedBackAsConflicts()
        {
            var m = new MemLocation();
            int big = 2 * Tuning.SmallFile;
            m.AddFile(@"X:\src\a.bin", IoBytes(big, 1), JobTime);
            m.AddFile(@"Y:\dst\a.bin", IoBytes(big + 1, 2), TrOldModified);
            m.AddFile(@"X:\src\b.bin", IoBytes(big, 3), JobTime);
            m.AddFile(@"Y:\dst\b.bin", IoBytes(big + 1, 4), TrOldModified);
            var src = new JobProbe(m);
            Job job = JobRunToEnd(JobCopy(src, m, JobDst, @"X:\src\a.bin", @"X:\src\b.bin"));
            var before = new List<Conflict>(job.PendingConflicts);
            T.Eq(2, before.Count, "dois conflitos");
            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            m.FailRead(@"X:\src\a.bin");
            src.OnlineHook = path => { throw new InvalidOperationException("sonda quebrada"); };
            JobRunAgain(job);

            T.Eq(": Erro interno: sonda quebrada", JobErrorsText(job), "a falha interna");
            T.Eq(2, job.PendingConflicts.Count, "os dois voltaram");
            T.True(before.All(c => job.PendingConflicts.Contains(c)), "os mesmos conflitos");
        }

        // Cancelada a passada antes de chegar às raízes recolocadas por RetryErrors: elas voltam a ser os mesmos erros.
        public static void RetryErrors_CancelDuringPass_UntreatedBackAsErrors()
        {
            var m = new MemLocation();
            int big = 2 * Tuning.SmallFile;
            m.AddFile(@"X:\src\a.bin", IoBytes(big, 1), JobTime);
            m.AddFile(@"X:\src\b.bin", IoBytes(big, 2), JobTime);
            m.AddDir(JobDst);
            m.FailRead(@"X:\src\a.bin");
            m.FailRead(@"X:\src\b.bin");
            var dst = new JobProbe(m);
            Job job = JobRunToEnd(JobCopy(m, dst, JobDst, @"X:\src\a.bin", @"X:\src\b.bin"));
            var errors = new List<ItemError>(job.PendingErrors);
            T.Eq(2, errors.Count, "dois erros");
            m.ClearFailRead(@"X:\src\a.bin");
            m.ClearFailRead(@"X:\src\b.bin");
            job.RetryErrors();
            dst.BeforeOpenWrite = path => job.Cancel();   // cancelado na primeira gravação
            JobRunAgainCancelled(job);

            T.Eq(2, job.PendingErrors.Count, "os dois voltaram: " + JobErrorsText(job));
            T.True(errors.All(err => job.PendingErrors.Contains(err)), "os mesmos erros");
            T.Eq("", JobNames(m, JobDst), "nada chegou");
        }

        // Mover, a origem que faltava apagar mudou: ela volta a ser movida do começo, e a passada é cancelada antes. Volta
        // a ser o mesmo erro.
        public static void RetryErrors_SourceLeftMovedAgain_CancelledBefore_BackAsError()
        {
            var m = new MemLocation();
            int big = 2 * Tuning.SmallFile;
            m.AddFile(@"X:\src\a.bin", IoBytes(big, 1), JobTime);
            m.AddDir(JobDst);
            m.FailDelete(@"X:\src\a.bin");
            var src = new JobProbe(m);
            JobSpec spec = JobCopy(src, m, JobDst, @"X:\src\a.bin");
            spec.Kind = JobKind.Move;
            Job job = JobRunToEnd(spec);
            ItemError err = job.PendingErrors.Single();
            m.AddFile(@"X:\src\a.bin", IoBytes(big, 9), JobTime.AddMinutes(1));   // a origem mudou
            job.RetryErrors();
            // A primeira consulta é a de RemoveSources, que vê a origem mudada; na segunda, a da raiz recriada, cancela.
            int stats = 0;
            src.BeforeStat = path => { if (path == @"X:\src\a.bin" && Interlocked.Increment(ref stats) == 2) job.Cancel(); };
            JobRunAgainCancelled(job);

            T.True(job.PendingErrors.Count == 1 && ReferenceEquals(err, job.PendingErrors[0]), "o mesmo erro voltou: " + JobErrorsText(job));
        }

        // Pular decidido, e o destino sumiu depois: o dono escolheu não levar o item. Copiar e mover no mesmo volume.
        public static void Resolve_Skip_DestinationGone_StillSkipped()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");
            job.Resolve(job.PendingConflicts, ConflictChoice.Skip);
            m.DeletePermanent(@"Y:\dst\a.txt");
            JobRunAgain(job);
            T.True(m.Stat(@"Y:\dst\a.txt") == null, "copiar: nada copiado");
            T.Eq(0, job.Journal.Count, "copiar: diário vazio");

            m.AddFile(@"X:\mv\a.txt", IoBytes(300, 1), JobTime);
            m.AddFile(@"X:\dst\a.txt", IoBytes(200, 2), TrOldModified);
            JobSpec spec = JobCopy(m, m, @"X:\dst", @"X:\mv\a.txt");
            spec.Kind = JobKind.Move;
            Job move = JobRunToEnd(spec);
            move.Resolve(move.PendingConflicts, ConflictChoice.Skip);
            m.DeletePermanent(@"X:\dst\a.txt");
            JobRunAgain(move);
            T.True(m.Stat(@"X:\mv\a.txt") != null, "mover: a origem ficou");
            T.True(m.Stat(@"X:\dst\a.txt") == null, "mover: nada no destino");
            T.Eq(0, move.Journal.Count + move.PendingConflicts.Count + move.PendingErrors.Count, "mover: nada feito, nada pendente");
        }

        // ---- revisão, rodada 3 ----

        // Cancelada no meio da pasta recolocada: o erro dela e o que ela levou voltam, cada um uma vez, mesmo o que a
        // passada já tinha encontrado de novo.
        public static void RetryErrors_Folder_CancelledMidway_PutsBackEachOnce()
        {
            var m = new MemLocation();
            var writes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            byte[] novoE;
            Job job = JobFolderFailsAfterChunk(m, writes, out novoE);
            Conflict c = job.PendingConflicts[0];
            var errors = new List<ItemError>(job.PendingErrors);
            job.RetryErrors();
            m.WriteGate = new ManualResetEventSlim(false);
            JobRunner r = JobStart(job);
            try
            {
                // c.txt (o conflito) já foi encontrado de novo; e.txt está gravando, ok.txt ainda não foi tratado.
                TrWaitUntil(() => { lock (writes) return writes.ContainsKey(@"Y:\dst\pasta\e.txt"); }, 15000);
                job.Cancel();
            }
            finally { m.WriteGate.Set(); }
            JobFinish(r);

            T.Eq(JobState.Cancelled, job.Snapshot().State, "Cancelled");
            T.Eq("c.txt", string.Join("|", job.PendingConflicts.Select(x => x.Source.Name)), "o conflito, uma vez");
            T.True(SameConflict(c, job.PendingConflicts[0]), "o mesmo item (o encontrado de novo fica, com os dados de agora)");
            T.Eq(2, job.PendingErrors.Count, "o erro da pasta e o do arquivo, uma vez cada: " + JobErrorsText(job));
            T.True(errors.All(err => job.PendingErrors.Contains(err)), "os mesmos erros");
            JobAssertNoTemp(m, @"Y:\dst\pasta");
        }

        static bool SameConflict(Conflict a, Conflict b)
        {
            return a.Source.Path == b.Source.Path && a.DestPath == b.DestPath;
        }

        // Mover no mesmo volume, pasta recolocada que agora mescla: um filho cai para a cópia e a passada é cancelada nela.
        // A pasta não foi tratada até o fim: o erro dela volta.
        public static void RetryErrors_MergedFolder_ChildCancelledInCopy_FolderErrorBack()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\pasta\a.txt", IoBytes(300, 1), JobTime);
            m.AddDir(@"X:\dst");
            var p = new JobProbe(m);
            bool failing = true;
            p.BeforeRename = (from, to) => { if (Volatile.Read(ref failing) && from == @"X:\src\pasta") throw new IOException("Em uso."); };
            JobSpec spec = JobCopy(p, p, @"X:\dst", @"X:\src\pasta");
            spec.Kind = JobKind.Move;
            Job job = JobRunToEnd(spec);
            ItemError err = job.PendingErrors.Single();
            T.True(err.Source.IsDir, "o erro é da pasta");
            Volatile.Write(ref failing, false);
            m.AddDir(@"X:\dst\pasta");      // agora a pasta mescla
            m.RenameNotSameDevice(1);        // e o filho vai pela cópia
            job.RetryErrors();
            p.BeforeOpenWrite = path => job.Cancel();
            JobRunAgainCancelled(job);

            T.True(job.PendingErrors.Count == 1 && ReferenceEquals(err, job.PendingErrors[0]), "o erro da pasta voltou: " + JobErrorsText(job));
            T.True(m.Stat(@"X:\src\pasta\a.txt") != null, "o filho ficou na origem");
        }

        // Excluir pela Lixeira: o lote é recusado e cada item vai sozinho; cancelado depois do primeiro, só o que não foi
        // volta a ser erro.
        public static void RetryErrors_RecycleOneByOne_CancelledBetween_SentNotBack()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), JobTime);
            m.AddFile(@"X:\src\b.txt", IoBytes(100, 2), JobTime);
            var src = new JobProbe(m);
            src.BeforeRecycle = paths => paths.Select(x => "").ToList();   // nada sai
            Job job = JobRunToEnd(JobDelete(src, false, @"X:\src\a.txt", @"X:\src\b.txt"));
            T.Eq(2, job.PendingErrors.Count, "os dois ficaram");
            ItemError errB = job.PendingErrors.Single(x => x.Source.Name == "b.txt");
            job.RetryErrors();
            src.BeforeRecycle = delegate(IList<string> paths)
            {
                if (paths.Count > 1) throw new IOException("Lote recusado.");
                if (paths[0] == @"X:\src\a.txt") job.Cancel();
                return null;
            };
            JobRunAgainCancelled(job);

            T.True(m.Stat(@"X:\src\a.txt") == null, "a foi para a Lixeira");
            T.True(job.PendingErrors.Count == 1 && ReferenceEquals(errB, job.PendingErrors[0]), "só b voltou: " + JobErrorsText(job));
        }

        public static void Resolve_WhileRunning_Throws()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(300, 1), JobTime);
            m.AddDir(JobDst);
            var job = new Job(JobCopy(m, m, JobDst, @"X:\src\a.txt"));
            var none = new List<Conflict>();
            // Fora de uma passada valem sempre, também antes do primeiro Run: não há nada pendente e nada muda.
            job.Resolve(none, ConflictChoice.Replace);
            job.RetryErrors();
            job.DismissErrors();
            T.Eq(JobState.Queued, job.Snapshot().State, "antes do primeiro Run: segue Queued");
            m.WriteGate = new ManualResetEventSlim(false);
            JobRunner r = JobStart(job);
            try
            {
                JobAwait(r, JobState.Running, "rodando");
                T.Throws<InvalidOperationException>(() => job.Resolve(none, ConflictChoice.Replace), "Resolve durante a passada");
                T.Throws<InvalidOperationException>(() => job.RetryErrors(), "RetryErrors durante a passada");
                T.Throws<InvalidOperationException>(() => job.DismissErrors(), "DismissErrors durante a passada");
            }
            finally { m.WriteGate.Set(); }
            JobFinish(r);
            job.Resolve(none, ConflictChoice.Replace);
            job.RetryErrors();
            job.DismissErrors();
            T.Eq(JobState.Finished, job.Snapshot().State, "terminado: as três valem e nada muda");
        }

        public static void Resolve_NothingPending_StateStaysFinished()
        {
            var m = new MemLocation();
            Job job = JobConflicts(m, JobKind.Copy, "a.txt");
            List<JobState> states = JobStates(job);
            int writes = m.WriteCount;
            Conflict stranger = new Conflict { Source = m.Stat(@"X:\src\a.txt"), Existing = m.Stat(@"Y:\dst\a.txt"), DestPath = @"Y:\dst\a.txt" };
            job.Resolve(new List<Conflict> { stranger }, ConflictChoice.Replace);   // não está na lista: ignorado
            job.Resolve(new List<Conflict>(), ConflictChoice.Replace);
            job.RetryErrors();   // sem erros
            T.Eq(JobState.Finished, job.Snapshot().State, "continua Finished");
            T.Eq("", JobStateText(states), "nenhum aviso de StateChanged");
            T.Eq(1, job.PendingConflicts.Count, "o conflito continua");
            job.Run();
            T.Eq(writes, m.WriteCount, "Run sem trabalho recolocado não faz nada");
            T.Eq(1, job.PendingConflicts.Count, "e o conflito continua lá");

            // Cancelado: nada é recolocado e a lista fica como está.
            var c = new MemLocation();
            c.AddFile(@"X:\src\a.txt", IoBytes(300, 1), JobTime);
            c.AddFile(@"Y:\dst\a.txt", IoBytes(200, 2), TrOldModified);
            var cancelled = new Job(JobCopy(c, c, JobDst, @"X:\src\a.txt"));
            cancelled.Cancel();
            cancelled.RetryErrors();
            cancelled.Resolve(cancelled.PendingConflicts, ConflictChoice.Replace);
            T.Eq(JobState.Cancelled, cancelled.Snapshot().State, "cancelado continua cancelado");
        }

        // O sinal interno de "terminado" sai junto com o trabalho recolocado: o Run seguinte faz uma passada de verdade, e o
        // progresso dela conta só o que foi recolocado. Copiados e tempo somam a vida toda do trabalho.
        public static void Resolve_ClearsDone_NextRunIsRealPass()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            byte[] velho = IoBytes(77, 3);
            m.AddFile(JobAlbumDst + @"\a\f13.bin", velho, TrOldModified);
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, JobAlbumSrc));
            JobProgress first = job.Snapshot();
            T.Eq(40, first.FilesTotal, "primeira passada: FilesTotal");
            T.Eq(39, first.Copied, "primeira passada: Copied");
            List<JobState> states = JobStates(job);

            job.Resolve(job.PendingConflicts, ConflictChoice.Replace);
            T.Eq("Queued", JobStateText(states), "Finished → Queued avisado");
            job.Run();   // na própria thread: volta só no fim da passada
            T.Eq("Queued,Running,Finished", JobStateText(states), "uma passada de verdade");
            T.True(IoSame(files[@"a\f13.bin"], m.Read(JobAlbumDst + @"\a\f13.bin")), "o conflito foi substituído");

            JobProgress p = job.Snapshot();
            long size = files[@"a\f13.bin"].Length;
            T.Eq(1, p.FilesTotal, "FilesTotal só do recolocado");
            T.Eq(1, p.FilesDone, "FilesDone só do recolocado");
            T.Eq(size, p.BytesTotal, "BytesTotal só do recolocado");
            T.Eq(size, p.BytesDone, "BytesDone só do recolocado");
            T.Eq(40, p.Copied, "Copied soma as duas passadas");
            T.True(p.ElapsedSeconds >= first.ElapsedSeconds, "o tempo soma");
            T.Eq(40, job.Journal.Entries.Count(e => e.Kind == JournalKind.Created || e.Kind == JournalKind.Replaced), "o mesmo diário recebe a passada nova");
        }

        public static void RetryErrors_AfterCauseFixed_Copies()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(300, 1), b = IoBytes(100, 2);
            m.AddFile(@"X:\src\a.txt", a, JobTime);
            m.AddFile(@"X:\src\b.txt", b, JobTime);
            m.AddDir(JobDst);
            m.FailRead(@"X:\src\a.txt");
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\a.txt", @"X:\src\b.txt"));
            T.Eq(1, job.PendingErrors.Count, "um erro na primeira passada");
            m.ClearFailRead(@"X:\src\a.txt");
            job.RetryErrors();
            T.Eq(0, job.PendingErrors.Count, "o erro saiu da lista");
            T.Eq(JobState.Queued, job.Snapshot().State, "Queued");
            JobRunAgain(job);

            T.Eq(0, job.PendingErrors.Count, "PendingErrors vazio");
            T.True(IoSame(a, m.Read(@"Y:\dst\a.txt")), "o arquivo chegou");
            T.Eq(2, job.Snapshot().Copied, "Copied");
            T.Eq(@"Created Y:\dst\a.txt|Created Y:\dst\b.txt", JobSortedJournalText(job), "o diário tem os dois");
        }

        public static void RetryErrors_StillFailing_StaysInErrors()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(300, 1), JobTime);
            m.AddDir(JobDst);
            m.FailRead(@"X:\src\a.txt");
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\a.txt"));
            string before = JobErrorsText(job);
            job.RetryErrors();
            JobRunAgain(job);

            T.Eq(before, JobErrorsText(job), "o mesmo erro, uma vez só");
            T.Eq(@"Y:\dst\a.txt", job.PendingErrors[0].DestPath, "o mesmo destino");
            T.True(m.Stat(@"Y:\dst\a.txt") == null, "nada chegou");
            JobAssertNoTemp(m, JobDst);
        }

        public static void RetryErrors_FolderError_RescansSubtree()
        {
            var m = new MemLocation();
            Dictionary<string, byte[]> files = JobAlbum(m, JobAlbumSrc);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            bool denied = true;
            src.BeforeList = dir => { if (Volatile.Read(ref denied) && dir == JobAlbumSrc + @"\a") throw new UnauthorizedAccessException("Acesso negado."); };
            Job job = JobRunToEnd(JobCopy(src, m, JobDst, JobAlbumSrc));
            T.Eq(1, job.PendingErrors.Count, "o erro da pasta");
            Volatile.Write(ref denied, false);
            job.RetryErrors();
            JobRunAgain(job);

            T.Eq(0, job.PendingErrors.Count, "nada pendente: " + JobErrorsText(job));
            JobAssertCopied(m, files, JobAlbumSrc, JobAlbumDst);
            JobProgress p = job.Snapshot();
            T.Eq(20, p.FilesTotal, "a passada nova contou só a pasta (a e a\\fundo)");
            T.Eq(40, p.Copied, "Copied soma as duas passadas");
            T.Eq(0, p.Identical, "a pasta foi percorrida, não a raiz inteira");
        }

        public static void DismissErrors_EmptiesList_NothingCopied()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(300, 1), JobTime);
            m.AddFile(@"X:\src\b.txt", IoBytes(100, 2), JobTime);
            m.AddFile(@"Y:\dst\b.txt", IoBytes(90, 3), TrOldModified);
            m.FailRead(@"X:\src\a.txt");
            Job job = JobRunToEnd(JobCopy(m, m, JobDst, @"X:\src\a.txt", @"X:\src\b.txt"));
            T.Eq(1, job.PendingErrors.Count, "um erro");
            m.ClearFailRead(@"X:\src\a.txt");
            List<JobState> states = JobStates(job);
            int writes = m.WriteCount;
            job.DismissErrors();
            T.Eq(0, job.PendingErrors.Count, "lista vazia");
            T.Eq(1, job.PendingConflicts.Count, "os conflitos não mudam");
            T.Eq(JobState.Finished, job.Snapshot().State, "continua Finished");
            T.Eq("", JobStateText(states), "nenhum aviso");
            job.Run();
            T.Eq(writes, m.WriteCount, "nada gravado");
            T.True(m.Stat(@"Y:\dst\a.txt") == null, "nada copiado");
        }

        // Cópia completa, origem que não saiu: a nova passada só apaga a origem, e a entrada da cópia vira Moved.
        public static void RetryErrors_SourceLeft_RemovesSourceOnly()
        {
            var m = new MemLocation();
            byte[] a = IoBytes(100, 1), b = IoBytes(200, 2);
            m.AddFile(@"X:\src\p\a.txt", a, JobTime);
            m.AddFile(@"X:\src\p\b.txt", b, JobTime);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            bool locked = true;
            src.BeforeDelete = path => { if (Volatile.Read(ref locked) && path == @"X:\src\p\b.txt") throw new IOException("em uso"); };
            Job job = JobRunToEnd(JobMove(src, m, JobDst, @"X:\src\p"));
            T.Eq(@"X:\src\p\b.txt: Copiado, mas não foi possível apagar a origem: em uso", JobErrorsText(job), "o erro da primeira passada");
            Volatile.Write(ref locked, false);
            int writes = m.WriteCount;
            job.RetryErrors();
            JobRunAgain(job);

            T.Eq(0, job.PendingErrors.Count, "nada pendente: " + JobErrorsText(job));
            T.Eq(writes, m.WriteCount, "nada copiado de novo");
            T.True(m.Stat(@"X:\src\p") == null, "a origem saiu, e a pasta que esvaziou também");
            T.True(IoSame(b, m.Read(@"Y:\dst\p\b.txt")), "a cópia continua lá");
            T.Eq(@"CreatedDir Y:\dst\p|Moved X:\src\p\a.txt>Y:\dst\p\a.txt|Moved X:\src\p\b.txt>Y:\dst\p\b.txt|RemovedDir X:\src\p",
                JobSortedJournalText(job), "a entrada da cópia virou Moved");
            JournalEntry moved = job.Journal.Entries.First(e => e.Path == @"Y:\dst\p\b.txt");
            T.Eq(b.Length, moved.Size, "com o tamanho da cópia");
            T.Eq(JobTime, moved.ModifiedUtc, "e a data da cópia");
        }

        // A origem mudou depois da cópia: não é apagada. O item é tratado de novo como na primeira passada.
        public static void RetryErrors_SourceLeft_SourceChanged_NotDeleted()
        {
            var m = new MemLocation();
            byte[] b = IoBytes(200, 2), editado = IoBytes(250, 5);
            m.AddFile(@"X:\src\p\b.txt", b, JobTime);
            m.AddDir(JobDst);
            var src = new JobProbe(m);
            bool locked = true;
            src.BeforeDelete = path => { if (Volatile.Read(ref locked)) throw new IOException("em uso"); };
            Job job = JobRunToEnd(JobMove(src, m, JobDst, @"X:\src\p"));
            T.Eq(1, job.PendingErrors.Count, "o erro da primeira passada");
            Volatile.Write(ref locked, false);
            m.AddFile(@"X:\src\p\b.txt", editado, JobTime.AddHours(1));   // alguém editou a origem
            job.RetryErrors();
            JobRunAgain(job);

            T.True(IoSame(editado, m.Read(@"X:\src\p\b.txt")), "a origem editada ficou");
            T.True(IoSame(b, m.Read(@"Y:\dst\p\b.txt")), "a cópia antiga ficou");
            T.Eq(1, job.PendingConflicts.Count, "vira conflito, como na primeira passada");
            T.Eq(0, job.PendingErrors.Count, "sem erro");
            T.Eq(@"Created Y:\dst\p\b.txt|CreatedDir Y:\dst\p", JobSortedJournalText(job), "a entrada da cópia continua Created");
        }

        // O aviso de que o arquivo antigo ficou ao lado, com o nome provisório, não é um item a repetir: o mover já foi
        // feito. Ele continua na lista para a pessoa ver onde o antigo está, e nada é recolocado por ele.
        public static void RetryErrors_NoticeAboutOldFile_StaysInList()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\b.txt", IoBytes(300, 1), JobTime);
            m.AddFile(@"X:\dst\b.txt", IoBytes(200, 2), TrOldModified);
            m.KeepOnRecycle(@"X:\dst\b.txt" + Tuning.AsideSuffix);
            JobSpec spec = JobMove(m, m, @"X:\dst", @"X:\src\b.txt");
            spec.Policy = ConflictPolicy.Replace;
            Job job = JobRunToEnd(spec);
            string notice = JobErrorsText(job);
            T.True(notice.Contains("ficou ao lado"), "o aviso da primeira passada: " + notice);
            List<JobState> states = JobStates(job);
            job.RetryErrors();
            T.Eq(notice, JobErrorsText(job), "o aviso continua na lista");
            T.Eq(JobState.Finished, job.Snapshot().State, "nada recolocado: continua Finished");
            T.Eq("", JobStateText(states), "nenhum aviso de StateChanged");
            job.DismissErrors();
            T.Eq(0, job.PendingErrors.Count, "DismissErrors tira o aviso");
        }

        public static void RetryErrors_Delete_RecyclesAgain()
        {
            var m = new MemLocation();
            m.AddFile(@"X:\src\a.txt", IoBytes(100, 1), JobTime);
            m.AddFile(@"X:\src\b.txt", IoBytes(100, 2), JobTime);
            var src = new JobProbe(m);
            bool keep = true;
            src.BeforeRecycle = paths => Volatile.Read(ref keep) && paths.Count == 1 && paths[0] == @"X:\src\a.txt" ? new List<string> { "" } : null;
            Job job = JobRunToEnd(JobDelete(src, false, @"X:\src\a.txt"));
            T.Eq(1, job.PendingErrors.Count, "não foi para a Lixeira");
            T.True(m.Stat(@"X:\src\a.txt") != null, "continua lá");
            Volatile.Write(ref keep, false);
            job.RetryErrors();
            JobRunAgain(job);

            T.Eq(0, job.PendingErrors.Count, "nada pendente: " + JobErrorsText(job));
            T.True(m.Stat(@"X:\src\a.txt") == null, "foi para a Lixeira");
            T.True(m.Stat(@"X:\src\b.txt") != null, "o outro não foi tocado");
            T.Eq(@"Recycled X:\src\a.txt", JobJournalText(job), "Recycled no diário");
        }
    }
}
