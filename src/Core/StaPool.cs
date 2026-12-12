using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    // Um grupo pequeno de threads STA próprias, para o trabalho que pede COM do shell (miniaturas e ícones): o shell
    // espera STA, e as threads do pool do .NET são MTA. Um grupo serve o programa inteiro.
    // - Cada trabalho tem uma chave. A mesma chave não entra duas vezes: enquanto um trabalho com ela espera ou roda
    //   (mesmo que quem pediu já tenha desistido dele), TryPost recusa outro.
    // - Um trabalho que roda há mais de timeoutMs é dado como preso: a thread dele deixa de contar e outra nasce no
    //   lugar, para um arquivo que o Windows não consegue abrir não segurar os outros. A chamada presa não pode ser
    //   interrompida; quando ela volta, a conta de presas diminui.
    // - Com stuckMax presas, TryPost recusa tudo até alguma voltar: as threads nunca passam de threads + stuckMax.
    // A conta de presas é do grupo (do programa), não de quem pede: trocar de pasta ou de aba não a zera nem a herda.
    // Uma thread sem trabalho por idleMs termina. Pode ser usado de qualquer thread.
    public sealed class StaPool<K>
    {
        sealed class Job
        {
            public K Key;
            public Action Work;
            public long Start;
            public bool Running, Stuck;
        }

        readonly object _lock = new object();
        readonly int _max, _stuckMax, _timeoutMs, _idleMs;
        readonly string _name;
        readonly Func<long> _clock;
        readonly Dictionary<K, Job> _jobs;   // esperando ou rodando, presas incluídas
        readonly Queue<Job> _queue = new Queue<Job>();
        static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        int _threads;   // threads que contam (as presas não)
        int _running;   // trabalhos rodando dentro do prazo
        int _stuck;
        int _waiting;   // threads paradas à espera de trabalho

        // clock: ms que só crescem (null: o relógio do processo; os testes passam o deles).
        public StaPool(int threads, int stuckMax, int timeoutMs, int idleMs, string name, IEqualityComparer<K> comparer, Func<long> clock)
        {
            _max = Math.Max(1, threads);
            _stuckMax = Math.Max(0, stuckMax);
            _timeoutMs = Math.Max(1, timeoutMs);
            _idleMs = Math.Max(1, idleMs);
            _name = name ?? "pg-sta-grupo";
            _clock = clock ?? delegate { return Clock.ElapsedMilliseconds; };
            _jobs = new Dictionary<K, Job>(comparer ?? EqualityComparer<K>.Default);
        }

        public int Stuck { get { lock (_lock) return _stuck; } }
        public int Running { get { lock (_lock) return _running; } }
        public int Queued { get { lock (_lock) return _queue.Count; } }
        public int Threads { get { lock (_lock) return _threads; } }

        // Entrega o trabalho a uma thread do grupo. false: não entrou (a chave já está esperando ou rodando, ou há
        // presas demais); quem chama tenta de novo mais tarde.
        public bool TryPost(K key, Action work)
        {
            if (work == null) return false;
            lock (_lock)
            {
                SweepLocked();
                if (_jobs.ContainsKey(key)) return false;
                if (_stuck > 0 && _stuck >= _stuckMax) return false;
                var job = new Job { Key = key, Work = work };
                _jobs[key] = job;
                _queue.Enqueue(job);
                Feed();
                return true;
            }
        }

        // Confere os prazos: o trabalho que passou dele vira preso e outra thread pode nascer no lugar.
        public void Sweep()
        {
            lock (_lock) SweepLocked();
        }

        void SweepLocked()
        {
            long now = _clock();
            bool any = false;
            foreach (Job j in _jobs.Values)
            {
                if (!j.Running || j.Stuck || now - j.Start < _timeoutMs) continue;
                j.Stuck = true;
                _stuck++;
                _running--;
                _threads--;
                any = true;
            }
            if (any) Feed();
        }

        // Com o cadeado: acorda ou cria threads para o que espera na fila.
        void Feed()
        {
            int need = _queue.Count - _waiting;
            while (need > 0 && _threads < _max)
            {
                _threads++;
                need--;
                Spawn();
            }
            if (_waiting > 0) Monitor.PulseAll(_lock);
        }

        // A thread nasce na do lançador em fila: TryPost vem da interface, e criar thread pode demorar.
        void Spawn()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = _name };
            t.SetApartmentState(ApartmentState.STA);   // o shell pede COM em STA
            Starter.Serial.Run(delegate
            {
                try { t.Start(); }
                catch (Exception ex)
                {
                    lock (_lock) _threads--;
                    Log.Error("Grupo STA", ex);
                }
            });
        }

        void Loop()
        {
            while (true)
            {
                Job job;
                lock (_lock)
                {
                    while (_queue.Count == 0)
                    {
                        _waiting++;
                        bool signaled = Monitor.Wait(_lock, _idleMs);
                        _waiting--;
                        if (!signaled && _queue.Count == 0)
                        {
                            _threads--;
                            return;
                        }
                    }
                    job = _queue.Dequeue();
                    job.Running = true;
                    job.Start = _clock();
                    _running++;
                }
                try { job.Work(); }
                catch (Exception ex) { Log.Error("Grupo STA", ex); }
                lock (_lock)
                {
                    _jobs.Remove(job.Key);
                    if (!job.Stuck) { _running--; continue; }
                    // esta thread tinha sido dada por perdida: a presa voltou. Ela só continua se faltar thread.
                    _stuck--;
                    if (_threads >= _max) return;
                    _threads++;
                }
            }
        }
    }
}
