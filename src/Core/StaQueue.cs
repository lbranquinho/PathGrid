using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    // Roda as ações uma de cada vez, na ordem em que foram postadas, numa thread STA de trabalho (a área de
    // transferência pede STA). Uma ação que passa de timeoutMs é abandonada: timedOut é chamado (numa thread do
    // temporizador) e as seguintes vão para uma thread nova; a presa fica para trás como thread de fundo e, quando voltar,
    // Ticket.Complete() diz false (o resultado dela não vale mais). Exatamente um dos dois acontece: Complete() true ou
    // timedOut.
    public sealed class StaQueue
    {
        public sealed class Ticket
        {
            int _state;   // 0 rodando, 1 entregue, 2 tempo esgotado

            // true: a ação pode entregar o resultado. false: o tempo já esgotou e quem postou já foi avisado.
            public bool Complete()
            {
                return Interlocked.CompareExchange(ref _state, 1, 0) != 2;
            }

            // Só olha, sem entregar: quem postou já foi avisado do tempo esgotado?
            public bool Expired
            {
                get { return Thread.VolatileRead(ref _state) == 2; }
            }

            internal bool Expire()
            {
                return Interlocked.CompareExchange(ref _state, 2, 0) == 0;
            }
        }

        sealed class Work
        {
            public Action<Ticket> Run;
            public Action TimedOut;
        }

        readonly object _sync = new object();
        readonly Queue<Work> _queue = new Queue<Work>();
        readonly int _timeoutMs;
        Thread _worker;

        public Action<Exception> Failed;

        public StaQueue(int timeoutMs)
        {
            _timeoutMs = timeoutMs;
        }

        public void Post(Action<Ticket> run, Action timedOut)
        {
            if (run == null) return;
            lock (_sync)
            {
                _queue.Enqueue(new Work { Run = run, TimedOut = timedOut });
                if (_worker == null) StartWorker();
            }
        }

        // Com _sync tomado.
        void StartWorker()
        {
            var t = new Thread(Loop);
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Name = "pg-sta";
            _worker = t;
            // A thread nasce na do lançador: Post vem da interface, e criar thread pode demorar segundos com uma movida
            // grande. Se não nascer, a vaga fica livre e o próximo Post tenta de novo.
            Starter.Serial.Run(delegate
            {
                try { t.Start(t); }
                catch (Exception ex)
                {
                    lock (_sync) if (_worker == t) _worker = null;
                    Report(ex);
                }
            });
        }

        void Loop(object self)
        {
            while (true)
            {
                Work w;
                lock (_sync)
                {
                    if (_worker != self) return;   // abandonada por tempo esgotado: outra já segue a fila
                    if (_queue.Count == 0) { _worker = null; return; }
                    w = _queue.Dequeue();
                }
                var ticket = new Ticket();
                using (new Timer(delegate { Expire(self, ticket, w); }, null, _timeoutMs, Timeout.Infinite))
                {
                    try { w.Run(ticket); }
                    catch (Exception ex) { Report(ex); }
                    finally { ticket.Complete(); }
                }
            }
        }

        void Expire(object self, Ticket ticket, Work w)
        {
            // A troca dentro do cadeado: fora dele, a ação presa podia terminar entre a troca e o cadeado, e a thread
            // dela pegava a próxima ação enquanto esta abria outra thread, as duas rodando juntas.
            lock (_sync)
            {
                if (!ticket.Expire()) return;
                if (_worker == self)
                {
                    _worker = null;
                    if (_queue.Count > 0) StartWorker();
                }
            }
            if (w.TimedOut != null)
                try { w.TimedOut(); }
                catch (Exception ex) { Report(ex); }
        }

        void Report(Exception ex)
        {
            Action<Exception> f = Failed;
            if (f != null)
                try { f(ex); }
                catch (Exception) { }
        }
    }
}
