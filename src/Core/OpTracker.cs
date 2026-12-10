using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    // As operações começadas pelos comandos que ainda não terminaram de vez: um trabalho conta até o fim dele ser tratado
    // (o diário entrar no desfazer), e volta a contar se rodar de novo; renomear e nova pasta contam por uma ficha até o
    // diário entrar. De qualquer thread.
    // Segura o desfazer (HoldsUndo) o que termina logo e cujo diário vai entrar em seguida: as fichas e os trabalhos não
    // marcados com Background (os instantâneos, o trabalho de volta de um desfazer, e qualquer um enquanto ainda não se
    // sabe se é instantâneo). Uma cópia da fila, marcada, não segura: pode levar horas, e o diário dela não pode ser
    // desfeito no meio de uma passada (Journal.BeginUndo).
    public sealed class OpTracker
    {
        readonly object _sync = new object();
        readonly HashSet<object> _ops = new HashSet<object>();
        // fraca: um trabalho tratado e descartado não fica preso aqui
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<Job, object> _background =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Job, object>();

        // O trabalho é da fila de verdade (não instantâneo): conta como a caminho, mas não segura o desfazer, nesta
        // passada nem nas seguintes.
        public void Background(Job job)
        {
            if (job == null) return;
            lock (_sync)
            {
                object mark;
                if (!_background.TryGetValue(job, out mark)) _background.Add(job, _sync);
            }
        }

        public bool HoldsUndo
        {
            get
            {
                lock (_sync)
                {
                    foreach (object op in _ops)
                    {
                        Job j = op as Job;
                        object mark;
                        if (j == null || !_background.TryGetValue(j, out mark)) return true;
                    }
                    return false;
                }
            }
        }

        public void Begin(object op)
        {
            if (op == null) return;
            lock (_sync) _ops.Add(op);
        }

        public void End(object op)
        {
            if (op == null) return;
            lock (_sync) _ops.Remove(op);
        }

        public bool Any { get { lock (_sync) return _ops.Count > 0; } }

        public int Count { get { lock (_sync) return _ops.Count; } }

        // O trabalho conta desde já e de novo a cada passada que começa (resolver conflitos, tentar de novo).
        public void Track(Job job)
        {
            if (job == null) return;
            Begin(job);
            job.StateChanged += delegate
            {
                // Lido e anotado sob o mesmo cadeado de Settled: um aviso atrasado não devolve um trabalho já tratado.
                lock (_sync)
                {
                    JobState s = job.Snapshot().State;
                    Action seam = AfterStateRead;
                    if (seam != null) seam();
                    if (!Ended(s)) _ops.Add(job);
                }
            };
        }

        // Só para os testes: roda entre ler o estado do trabalho e anotá-lo.
        internal Action AfterStateRead;

        // O fim do trabalho foi tratado: sai, a menos que ele já esteja rodando de novo (o próximo fim o tira).
        public void Settled(Job job)
        {
            if (job == null) return;
            lock (_sync)
            {
                if (Ended(job.Snapshot().State)) _ops.Remove(job);
            }
        }

        static bool Ended(JobState s)
        {
            return s == JobState.Finished || s == JobState.Cancelled;
        }
    }

    // Roda as ações uma de cada vez, fora da thread de quem posta, na ordem em que foram postadas. Uma falha vai para
    // Failed e não para as seguintes.
    public sealed class SerialWork
    {
        readonly object _sync = new object();
        readonly Queue<Action> _queue = new Queue<Action>();
        bool _draining;
        int _pending;

        public Action<Exception> Failed;

        public int Pending { get { return Volatile.Read(ref _pending); } }

        public void Post(Action a)
        {
            if (a == null) return;
            lock (_sync)
            {
                _queue.Enqueue(a);
                _pending++;
                if (_draining) return;
                _draining = true;
            }
            Starter.Shared.Run(delegate { Drain(null); });   // pode vir da interface: ela não enfileira no pool
        }

        void Drain(object state)
        {
            while (true)
            {
                Action a;
                lock (_sync)
                {
                    if (_queue.Count == 0) { _draining = false; return; }
                    a = _queue.Dequeue();
                }
                try { a(); }
                catch (Exception ex)
                {
                    Action<Exception> f = Failed;
                    if (f != null)
                        try { f(ex); }
                        catch (Exception) { }
                }
                finally
                {
                    lock (_sync)
                    {
                        _pending--;
                        Monitor.PulseAll(_sync);
                    }
                }
            }
        }

        // Para testes e para quem pode esperar (nunca a thread da interface).
        public bool WaitIdle(int timeoutMs)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            lock (_sync)
            {
                while (_pending > 0)
                {
                    int left = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                    if (left <= 0) return false;
                    Monitor.Wait(_sync, left);
                }
                return true;
            }
        }
    }
}
