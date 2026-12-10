using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace PathGrid.Core
{
    // A fila dos trabalhos. Cada trabalho começa na hora, a menos que um dispositivo dele esteja ocupado: um dispositivo
    // Exclusive (celular, pendrive, disco mecânico, rede) aceita um trabalho por vez; um Shared (SSD), até Tuning.SharedLimit.
    // Quem decide e avisa Changed é a thread da própria fila. Os dispositivos de cada trabalho novo são consultados numa
    // thread só dele, para que um dispositivo que não responde não segure os outros trabalhos.
    public sealed class CopyQueue
    {
        public static readonly CopyQueue Instance = new CopyQueue();

        sealed class Device
        {
            public string Key, Root;
            public DeviceKind Kind;
        }

        sealed class Entry
        {
            public Job Job;
            public Action OnStateChanged;
            public bool Resolved, Instant;   // dispositivos e IsInstant já calculados (de novo a cada Requeue)
            public bool Resolving;           // a consulta está em andamento numa thread só dela
            public long ResolveSinceMs;      // quando a consulta começou, no relógio da fila
            public int Lookup;               // sobe a cada Requeue: o resultado de uma consulta mais antiga não vale
            public List<Device> Devices;     // na ordem dos caminhos
            public bool Waiting;             // esperando para começar
            public bool Running;             // iniciado, e Run() ainda não voltou: ocupa os dispositivos
            public bool Force;               // StartNow: começa sem olhar a regra
            public bool RequeueAfterRun;     // Requeue chegou com Run() ainda por voltar: vale quando ele voltar
        }

        // Tudo abaixo, sob _lock. O cadeado nunca fica preso durante uma consulta a dispositivo nem durante um aviso.
        readonly object _lock = new object();
        readonly List<Entry> _entries = new List<Entry>();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly Stopwatch _clock = Stopwatch.StartNew();
        Thread _thread;
        bool _changed;   // há mudança ainda não avisada em Changed

        public CopyQueue() { }

        // Disparado na thread da fila, sem nenhum cadeado da fila preso. Enquanto um aviso roda, a fila não decide nada:
        // quem escuta volta logo, nunca chama WaitIdle e, numa janela, passa para a thread dela com BeginInvoke, nunca
        // com Invoke.
        public event Action Changed;

        // Na thread da interface: não toca em dispositivo e não espera.
        public Job Enqueue(JobSpec spec)
        {
            UiTrace.Begin("new Job");
            Job job;
            try { job = new Job(spec); }
            finally { UiTrace.End(); }
            var e = new Entry { Job = job, Waiting = true };
            e.OnStateChanged = Touch;
            job.StateChanged += e.OnStateChanged;
            UiTrace.Begin("cadeado da fila");
            lock (_lock)
            {
                UiTrace.End();
                _entries.Add(e);
                if (_thread == null)
                {
                    _thread = new Thread(Loop);
                    _thread.IsBackground = true;
                    _thread.Name = "pg-fila";
                    _thread.Start();
                }
            }
            Touch();
            return job;
        }

        public IList<Job> Jobs
        {
            get
            {
                lock (_lock)
                {
                    var jobs = new List<Job>(_entries.Count);
                    foreach (Entry e in _entries) jobs.Add(e.Job);
                    return jobs;
                }
            }
        }

        public void MoveUp(Job j) { Move(j, -1); }
        public void MoveDown(Job j) { Move(j, +1); }

        void Move(Job j, int step)
        {
            lock (_lock)
            {
                int i = IndexOf(j), k = i + step;
                if (i < 0 || k < 0 || k >= _entries.Count) return;
                Entry e = _entries[i];
                _entries[i] = _entries[k];
                _entries[k] = e;
            }
            Touch();
        }

        public void StartNow(Job j)
        {
            lock (_lock)
            {
                Entry e = Find(j);
                if (e == null || !e.Waiting) return;
                e.Force = true;
            }
            Touch();
        }

        // Volta a esperar e é decidido como um novo, no mesmo lugar da lista. Só vale para o trabalho que tem uma passada a
        // fazer (Queued, ou Paused antes dela); os outros são ignorados. Com o Run() anterior ainda por voltar (a janela
        // viu Finished, decidiu e recolocou nesse meio-tempo), o pedido fica guardado e vale quando ele voltar.
        public void Requeue(Job j)
        {
            lock (_lock)
            {
                Entry e = Find(j);
                if (e == null) return;
                JobState s = j.Snapshot().State;
                if (s != JobState.Queued && s != JobState.Paused) return;
                if (e.Running)
                {
                    e.RequeueAfterRun = true;
                    return;
                }
                Rearm(e);
            }
            Touch();
        }

        // Sob _lock.
        static void Rearm(Entry e)
        {
            e.Waiting = true;
            e.Force = false;
            // Os dispositivos podem ter mudado desde a primeira vez: a consulta é feita de novo.
            e.Resolved = false;
            e.Resolving = false;
            e.Instant = false;
            e.Devices = null;
            e.Lookup++;
        }

        public void Dismiss(Job j)
        {
            Entry e;
            lock (_lock)
            {
                e = Find(j);
                if (e == null || e.Running) return;
                JobState s = j.Snapshot().State;
                // Terminado à espera de outra passada (Requeue) ainda tem trabalho a fazer.
                if (s != JobState.Cancelled && (s != JobState.Finished || e.Waiting)) return;
                _entries.Remove(e);
            }
            j.StateChanged -= e.OnStateChanged;
            Touch();
        }

        // Também conta o trabalho cujo Run() ainda não voltou (um cancelado apagando os temporários): ele ainda mexe no disco.
        public bool HasActive
        {
            get
            {
                lock (_lock)
                {
                    foreach (Entry e in _entries)
                    {
                        JobState s = e.Job.Snapshot().State;
                        if (e.Running || WaitingToStart(e, s)) return true;
                        if (s == JobState.Running || s == JobState.Paused || s == JobState.WaitingDevice) return true;
                    }
                    return false;
                }
            }
        }

        // O mesmo que HasActive, para um trabalho: ainda vai começar, está numa passada, ou Run() ainda não voltou.
        public bool IsActive(Job j)
        {
            lock (_lock)
            {
                Entry e = Find(j);
                if (e == null) return false;
                JobState s = j.Snapshot().State;
                return e.Running || WaitingToStart(e, s) || s == JobState.Running || s == JobState.Paused || s == JobState.WaitingDevice;
            }
        }

        public string BlockedOn(Job j)
        {
            lock (_lock)
            {
                Entry e = Find(j);
                if (e == null || !e.Waiting || !e.Resolved || e.Instant) return null;
                if (j.Snapshot().State == JobState.Cancelled) return null;
                Dictionary<string, int> load = Load();
                foreach (Device d in e.Devices)
                    if (!IsFree(d, load)) return d.Root;
                return null;
            }
        }

        // Um trabalho pausado ou à espera do dispositivo não impede a volta: ninguém sabe quando ele segue.
        public bool WaitIdle(int ms)
        {
            Stopwatch clock = Stopwatch.StartNew();
            lock (_lock)
            {
                for (;;)
                {
                    if (IsIdle()) return true;
                    int left = ms < 0 ? Timeout.Infinite : (int)Math.Max(0, ms - clock.ElapsedMilliseconds);
                    if (left == 0) return false;
                    Monitor.Wait(_lock, left);
                }
            }
        }

        // ---- internos ----
        bool IsIdle()
        {
            foreach (Entry e in _entries)
            {
                JobState s = e.Job.Snapshot().State;
                if (WaitingToStart(e, s)) return false;
                if (e.Running && s != JobState.Paused && s != JobState.WaitingDevice) return false;
            }
            return true;
        }

        // Pausado antes de começar não espera vaga: só a pede quando for retomado.
        static bool WaitingToStart(Entry e, JobState s)
        {
            return e.Waiting && s != JobState.Cancelled && s != JobState.Paused;
        }

        int IndexOf(Job j)
        {
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Job == j) return i;
            return -1;
        }

        Entry Find(Job j)
        {
            int i = IndexOf(j);
            return i < 0 ? null : _entries[i];
        }

        // Quantos trabalhos ocupam cada dispositivo agora.
        Dictionary<string, int> Load()
        {
            var load = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry e in _entries)
                if (e.Running && !e.Instant) Occupy(e, load);
            return load;
        }

        static void Occupy(Entry e, Dictionary<string, int> load)
        {
            foreach (Device d in e.Devices)
            {
                int n;
                load.TryGetValue(d.Key, out n);
                load[d.Key] = n + 1;
            }
        }

        static bool IsFree(Device d, Dictionary<string, int> load)
        {
            int n;
            load.TryGetValue(d.Key, out n);
            return d.Kind == DeviceKind.Exclusive ? n == 0 : n < Tuning.SharedLimit;
        }

        // Houve uma mudança: a fila decide de novo e avisa. Rápido, de qualquer thread.
        void Touch()
        {
            lock (_lock)
            {
                _changed = true;
                Monitor.PulseAll(_lock);
            }
            _wake.Set();
        }

        void Loop()
        {
            int wait = Timeout.Infinite;
            for (;;)
            {
                _wake.WaitOne(wait);
                try { wait = Pass(); }
                catch (Exception) { wait = Timeout.Infinite; }   // a fila não pode parar; a próxima mudança decide de novo
            }
        }

        // Percorre a lista na ordem e inicia todo trabalho que pode começar; depois avisa, se algo mudou. Não consulta
        // dispositivo: um trabalho ainda sem classificação ganha uma thread que consulta por ele. Enquanto essa consulta
        // está dentro de Tuning.QueueResolveGraceMs, os de trás não passam à frente dele; depois, seguem sem esperá-lo.
        // Devolve em quantos ms a fila deve olhar de novo sem que nada mude (Timeout.Infinite: só com uma mudança).
        int Pass()
        {
            var unresolved = new List<KeyValuePair<Entry, int>>();
            lock (_lock)
            {
                long since = _clock.ElapsedMilliseconds;
                foreach (Entry e in _entries)
                {
                    if (!e.Waiting || e.Resolved || e.Resolving || e.Job.Snapshot().State == JobState.Cancelled) continue;
                    e.Resolving = true;
                    e.ResolveSinceMs = since;
                    unresolved.Add(new KeyValuePair<Entry, int>(e, e.Lookup));
                }
            }
            foreach (KeyValuePair<Entry, int> u in unresolved) StartResolve(u.Key, u.Value);

            var start = new List<Entry>();
            bool raise;
            int wait = Timeout.Infinite;
            lock (_lock)
            {
                raise = _changed;
                _changed = false;
                long now = _clock.ElapsedMilliseconds;
                bool held = false;   // um da frente ainda está sendo classificado, dentro do prazo
                Dictionary<string, int> load = Load();
                foreach (Entry e in _entries)
                {
                    if (!e.Waiting) continue;
                    JobState s = e.Job.Snapshot().State;
                    if (s == JobState.Cancelled)
                    {
                        // Cancelado na espera: nunca começa.
                        e.Waiting = false;
                        e.Force = false;
                        continue;
                    }
                    if (!e.Resolved)
                    {
                        long left = e.ResolveSinceMs + Tuning.QueueResolveGraceMs - now;
                        if (e.Resolving && s != JobState.Paused && left > 0)
                        {
                            held = true;
                            if (wait == Timeout.Infinite || left < wait) wait = (int)left;
                        }
                        continue;
                    }
                    if (s == JobState.Paused) continue;
                    if (!e.Instant && !e.Force)
                    {
                        if (held) continue;
                        bool free = true;
                        foreach (Device d in e.Devices)
                            if (!IsFree(d, load)) free = false;
                        if (!free) continue;
                    }
                    e.Waiting = false;
                    e.Force = false;
                    e.Running = true;
                    if (!e.Instant) Occupy(e, load);   // os seguintes desta mesma passada já veem a vaga ocupada
                    start.Add(e);
                }
            }
            foreach (Entry e in start) Launch(e);
            if (raise || start.Count > 0) RaiseChanged();
            return wait;
        }

        void Launch(Entry e)
        {
            var t = new Thread(delegate() { RunJob(e); }, Tuning.JobStackBytes);   // excluir de vez desce a árvore
            t.IsBackground = true;
            t.Name = "pg-trabalho";
            try { t.Start(); }
            catch (Exception)
            {
                // Sem thread, o trabalho volta a esperar e a vaga não fica presa. A fila não acorda por isso: tenta de novo
                // só na próxima mudança, sem girar em volta de uma falha que pode durar.
                lock (_lock)
                {
                    e.Running = false;
                    e.Waiting = true;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        void StartResolve(Entry e, int lookup)
        {
            var t = new Thread(delegate() { Resolve(e, lookup); });
            t.IsBackground = true;
            t.Name = "pg-dispositivo";
            try { t.Start(); }
            catch (Exception)
            {
                // Como em Launch: fica sem classificação até a próxima mudança.
                lock (_lock)
                {
                    if (e.Lookup == lookup) e.Resolving = false;
                }
            }
        }

        // A vaga só é solta quando Run() volta: um cancelado anuncia Cancelled antes de parar e apagar os temporários.
        void RunJob(Entry e)
        {
            try { e.Job.Run(); }
            catch (Exception) { }   // Run() não lança; se lançar, a fila segue
            finally
            {
                lock (_lock)
                {
                    // Nenhum outro trabalho copiando: os blocos guardados voltam ao sistema, em vez de ocupar memória até a
                    // próxima cópia. Sob o cadeado e antes de soltar a vaga, para que ninguém veja a fila ociosa antes disso.
                    bool othersRunning = false;
                    foreach (Entry x in _entries)
                        if (x != e && x.Running) othersRunning = true;
                    if (!othersRunning) BlockPool.Trim();
                    e.Running = false;
                    if (e.RequeueAfterRun)
                    {
                        e.RequeueAfterRun = false;
                        Rearm(e);
                    }
                }
                Touch();
            }
        }

        // Os dispositivos de cada caminho do trabalho, cada um uma vez, e se ele é instantâneo. Numa thread só deste
        // trabalho: a consulta pode demorar o quanto o dispositivo quiser. Se o trabalho foi cancelado ou saiu da lista
        // nesse meio-tempo, o resultado é guardado e não serve para nada. Uma falha que ninguém previa não é consultada de
        // novo: o trabalho fica com o lado seguro, um trabalho por vez em cada raiz dos seus caminhos.
        void Resolve(Entry e, int lookup)
        {
            JobSpec spec = e.Job.Spec;
            bool instant = false;
            List<Device> devices;
            try
            {
                try { instant = InstantOps.IsInstant(spec); }
                catch (Exception) { instant = false; }
                devices = instant ? new List<Device>() : Devices(spec);
            }
            catch (Exception)
            {
                instant = false;
                devices = ByRoot(spec);
            }
            lock (_lock)
            {
                if (e.Lookup != lookup) return;   // recolocado no meio da consulta: vale a consulta nova
                e.Instant = instant;
                e.Devices = devices;
                e.Resolved = true;
                e.Resolving = false;
            }
            Touch();
        }

        static List<Device> Devices(JobSpec spec)
        {
            var devices = new List<Device>();
            // Vale só para esta consulta: entre trabalhos, uma letra pode ter sido montada de novo em outro disco.
            var srcSeen = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            var dstSeen = ReferenceEquals(spec.Source, spec.Dest) ? srcSeen : new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            if (spec.Pairs != null)
            {
                foreach (KeyValuePair<string, string> pair in spec.Pairs)
                {
                    AddDevice(devices, spec.Source, FolderOf(pair.Key), srcSeen);
                    AddDevice(devices, spec.Dest, FolderOf(pair.Value), dstSeen);
                }
            }
            else
            {
                foreach (string path in spec.SourcePaths) AddDevice(devices, spec.Source, FolderOf(path), srcSeen);
                // o destino é a própria pasta onde tudo é gravado (pode ser ela mesma um volume montado)
                if (spec.Kind != JobKind.Delete) AddDevice(devices, spec.Dest, spec.DestDir, dstSeen);
            }
            return devices;
        }

        // O que o trabalho lê ou grava de um item está no volume da pasta dele: uma pasta selecionada que é um volume
        // montado é um link de pasta, que a cópia entrega como pulado e nunca percorre. Uma raiz ("E:\") é ela mesma.
        static string FolderOf(string path)
        {
            string parent = PathUtil.Parent(path ?? "");
            return parent != "" ? parent : (path ?? "");
        }

        // Sem perguntar nada a dispositivo: cada raiz dos caminhos como um exclusivo. Nunca lança.
        static List<Device> ByRoot(JobSpec spec)
        {
            var devices = new List<Device>();
            try
            {
                if (spec.Pairs != null)
                {
                    foreach (KeyValuePair<string, string> pair in spec.Pairs)
                    {
                        AddRoot(devices, pair.Key);
                        AddRoot(devices, pair.Value);
                    }
                }
                else
                {
                    if (spec.SourcePaths != null) foreach (string path in spec.SourcePaths) AddRoot(devices, path);
                    if (spec.Kind != JobKind.Delete) AddRoot(devices, spec.DestDir);
                }
            }
            catch (Exception) { }   // o que já entrou vale
            if (devices.Count == 0) AddRoot(devices, null);
            return devices;
        }

        static void AddRoot(List<Device> devices, string path)
        {
            string root = RootOf(path);
            string key = "raiz:" + root;
            foreach (Device d in devices)
                if (string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase)) return;
            devices.Add(new Device { Key = key, Root = root, Kind = DeviceKind.Exclusive });
        }

        static void AddDevice(List<Device> devices, ILocation loc, string path, Dictionary<string, Device> seen)
        {
            // Por pasta: milhares de itens da mesma pasta custam uma consulta de volume. Por volume: pastas do mesmo
            // volume custam uma consulta ao dispositivo. As duas respostas são da pasta, então a ordem da seleção não
            // muda nada.
            Device found;
            if (!seen.TryGetValue("p|" + (path ?? ""), out found))
            {
                string volume;
                try { volume = loc.VolumeOf(path); }
                catch (Exception) { volume = null; }
                if (volume == null || !seen.TryGetValue("v|" + volume, out found))
                {
                    found = Resolve(loc, path, volume);
                    if (volume != null) seen["v|" + volume] = found;
                }
                seen["p|" + (path ?? "")] = found;
            }
            foreach (Device d in devices)
                if (string.Equals(d.Key, found.Key, StringComparison.OrdinalIgnoreCase)) return;
            devices.Add(new Device { Key = found.Key, Root = found.Root, Kind = found.Kind });
        }

        static Device Resolve(ILocation loc, string path, string volume)
        {
            string key;
            DeviceKind kind;
            try
            {
                key = loc.DeviceKey(path);
                kind = loc.KindOf(path);
            }
            catch (Exception)
            {
                key = null;
                kind = DeviceKind.Exclusive;
            }
            string root = RootOf(path);
            // Dispositivo que não se deixa classificar: um trabalho por vez nele, que é o lado seguro.
            if (key == null)
            {
                key = "raiz:" + root;
                kind = DeviceKind.Exclusive;
            }
            // Volume montado numa pasta: "espera" mostra a pasta, que é o que a pessoa reconhece.
            string shown = volume != null && volume.Length > root.Length && PathUtil.IsSameOrInside(volume, root) ? volume : root;
            return new Device { Key = key, Root = shown, Kind = kind };
        }

        // "X:\" ou "\\servidor\pasta\".
        static string RootOf(string path)
        {
            string root = path ?? "";
            for (string p = root; p != ""; p = PathUtil.Parent(p)) root = p;
            return root.EndsWith("\\") || root == "" ? root : root + "\\";
        }

        void RaiseChanged()
        {
            Action handlers = Changed;
            if (handlers == null) return;
            foreach (Action handler in handlers.GetInvocationList())
            {
                // Uma falha de quem escuta não pode parar a fila.
                try { handler(); }
                catch (Exception) { }
            }
        }
    }
}
