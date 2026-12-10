using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Tests
{
    // Fila. Nenhuma espera fixa: com MemLocation.WriteGate fechado, um trabalho iniciado fica em Running pelo tempo que
    // o teste quiser, e cada espera é por uma condição, com prazo.
    public static partial class Cases
    {
        const int QuTimeout = 15000;
        static readonly DateTime QuTime = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);

        // X: e F: são exclusivos (celular, pendrive); as outras raízes são compartilhadas (SSD). Gravações seguradas.
        static MemLocation QuMem()
        {
            var m = new MemLocation();
            m.SetKind(@"X:\", DeviceKind.Exclusive);
            m.SetKind(@"F:\", DeviceKind.Exclusive);
            m.WriteGate = new ManualResetEventSlim(false);
            return m;
        }

        // Copia a pasta src (3 arquivos pequenos, criados aqui) para dentro de destDir.
        static JobSpec QuCopy(MemLocation m, string src, string destDir)
        {
            for (int i = 0; i < 3; i++) m.AddFile(src + "\\q" + i + ".bin", IoBytes(1000 + i, 70 + i), QuTime);
            return new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { src }, DestDir = destDir };
        }

        static JobState QuState(Job j) { return j.Snapshot().State; }

        static void QuUntil(Func<bool> cond, string msg)
        {
            T.True(TrWaitUntil(cond, QuTimeout), msg);
        }

        // Abre as gravações e espera a fila esvaziar.
        static void QuDrain(CopyQueue q, MemLocation m)
        {
            m.WriteGate.Set();
            T.True(q.WaitIdle(30000), "a fila esvaziou");
            T.True(!q.HasActive, "nada ativo no fim");
        }

        static void QuFinished(Job j, string msg)
        {
            JobProgress p = j.Snapshot();
            T.Eq(JobState.Finished, p.State, msg);
            string errors = "";
            foreach (ItemError e in j.PendingErrors) errors += " [" + e.Source.Path + ": " + e.Message + "]";
            T.Eq(0, p.Errors, msg + ": erros" + errors);
        }

        // Quantos trabalhos chegaram a estar em Running juntos, e em que ordem cada um entrou em Running pela primeira vez.
        sealed class QuPeak
        {
            public int Max;
            public readonly List<Job> Jobs = new List<Job>();
            public readonly List<Job> Started = new List<Job>();
        }

        static Job QuWatch(QuPeak p, Job j)
        {
            Action check = delegate
            {
                lock (p)
                {
                    int n = 0;
                    foreach (Job x in p.Jobs)
                    {
                        if (x.Snapshot().State != JobState.Running) continue;
                        n++;
                        if (!p.Started.Contains(x)) p.Started.Add(x);
                    }
                    if (n > p.Max) p.Max = n;
                }
            };
            lock (p) p.Jobs.Add(j);
            j.StateChanged += check;
            check();
            return j;
        }

        // Garante que a fila decidiu de novo depois deste ponto: um trabalho novo, em dispositivos livres, só começa numa
        // passada que percorreu a lista inteira depois de ele entrar.
        static void QuSettle(CopyQueue q, MemLocation m, string tag)
        {
            Job probe = q.Enqueue(QuCopy(m, @"K:\" + tag, @"L:\" + tag));
            QuUntil(() => QuState(probe) == JobState.Running, "a sonda começou: a fila passou pela lista");
        }

        // Os blocos de cópia não ficam guardados quando nenhum trabalho está rodando. Com dois trabalhos, o primeiro a
        // terminar não solta nada que o outro esteja usando.
        public static void Queue_Idle_ReleasesPooledBlocks()
        {
            BlockPool.Return(BlockPool.Rent());
            T.True(BlockPool.Pooled > 0, "há bloco guardado antes");
            MemLocation m = QuMem();
            m.AddFile(@"C:\g\g.bin", IoBytes(Tuning.LargeFile + 5, 77), QuTime);
            var q = new CopyQueue();
            Job a, b;
            try
            {
                a = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\g" }, DestDir = @"D:\dst" });
                b = q.Enqueue(QuCopy(m, @"E:\b", @"G:\dst"));
                QuUntil(() => QuState(a) == JobState.Running && QuState(b) == JobState.Running, "os dois rodando");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
            T.True(IoSame(IoBytes(Tuning.LargeFile + 5, 77), m.Read(@"D:\dst\g\g.bin")), "o grande copiou certo");
            T.Eq(0, BlockPool.Pooled, "fila ociosa: nenhum bloco guardado");
        }

        public static void Queue_TwoJobsSameExclusive_RunOneAfterAnother()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var p = new QuPeak();
            Job a, b;
            try
            {
                a = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst")));
                b = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst")));
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou");
                QuUntil(() => q.BlockedOn(b) != null, "o segundo espera");
                T.Eq(JobState.Queued, QuState(b), "o segundo não começou");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
            T.Eq(1, p.Max, "nunca os dois em Running ao mesmo tempo");
            T.True(m.Stat(@"C:\dst\a\q2.bin") != null && m.Stat(@"C:\dst\b\q2.bin") != null, "os dois copiaram");
        }

        public static void Queue_TwoJobsShared_RunTogether()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var p = new QuPeak();
            Job a, b;
            try
            {
                a = QuWatch(p, q.Enqueue(QuCopy(m, @"C:\a", @"D:\dst")));
                b = QuWatch(p, q.Enqueue(QuCopy(m, @"C:\b", @"D:\dst")));
                QuUntil(() => QuState(a) == JobState.Running && QuState(b) == JobState.Running, "os dois rodam juntos");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
            T.Eq(2, p.Max, "pico");
        }

        public static void Queue_SharedLimit_Respected()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var p = new QuPeak();
            var jobs = new List<Job>();
            try
            {
                int limit = Tuning.SharedLimit, total = limit + 2;   // dois além do limite ficam esperando
                for (int i = 0; i < total; i++) jobs.Add(QuWatch(p, q.Enqueue(QuCopy(m, @"C:\s" + i, @"D:\dst"))));
                QuUntil(() =>
                {
                    int n = 0;
                    foreach (Job j in jobs) if (QuState(j) == JobState.Running) n++;
                    return n == limit;
                }, "o limite de trabalhos no mesmo dispositivo compartilhado está rodando");
                QuUntil(() =>
                {
                    for (int i = limit; i < total; i++) if (q.BlockedOn(jobs[i]) == null) return false;
                    return true;
                }, "os que passam do limite esperam");
                for (int i = limit; i < total; i++)
                {
                    T.Eq(@"C:\", q.BlockedOn(jobs[i]), "quem segura o trabalho " + i);
                    T.Eq(JobState.Queued, QuState(jobs[i]), "o trabalho " + i + " não começou");
                }
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            foreach (Job j in jobs) QuFinished(j, j.Title);
            T.Eq(Tuning.SharedLimit, p.Max, "pico de Running");
        }

        public static void Queue_LaterJobWithFreeDevices_StartsWhileEarlierWaits()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job a, b, c;
            try
            {
                a = q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst"));
                b = q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst"));
                c = q.Enqueue(QuCopy(m, @"D:\c", @"E:\dst"));
                QuUntil(() => QuState(a) == JobState.Running && QuState(c) == JobState.Running, "o primeiro e o terceiro rodam");
                QuUntil(() => q.BlockedOn(b) != null, "o segundo espera");
                T.Eq(JobState.Queued, QuState(b), "o segundo não começou");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
            QuFinished(c, "c");
        }

        public static void Queue_PhoneToSsd_DoesNotBlock_SsdToSsd()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job a, b;
            try
            {
                a = q.Enqueue(QuCopy(m, @"X:\fotos", @"C:\dst"));   // celular → SSD
                QuUntil(() => QuState(a) == JobState.Running, "celular → SSD rodando");
                b = q.Enqueue(QuCopy(m, @"D:\docs", @"C:\dst"));    // SSD → o mesmo SSD de destino
                QuUntil(() => QuState(b) == JobState.Running, "SSD → SSD começa na hora");
                T.Eq(JobState.Running, QuState(a), "o primeiro continua");
                T.Eq(null, q.BlockedOn(b), "nada segura o segundo");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
        }

        public static void Queue_MoveUp_ChangesStartOrder()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var p = new QuPeak();
            Job a, b, c;
            try
            {
                a = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst")));
                b = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst")));
                c = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\c", @"C:\dst")));
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou");
                QuUntil(() => q.BlockedOn(b) != null && q.BlockedOn(c) != null, "os outros esperam");
                q.MoveUp(c);
                q.MoveUp(a);     // já é o primeiro: nada muda
                q.MoveDown(b);   // já é o último: nada muda
                IList<Job> order = q.Jobs;
                T.Eq(3, order.Count, "três na lista");
                T.True(order[0] == a && order[1] == c && order[2] == b, "ordem depois de subir o terceiro");
                q.MoveDown(c);
                q.MoveUp(c);
                order = q.Jobs;
                T.True(order[0] == a && order[1] == c && order[2] == b, "descer e subir volta ao mesmo lugar");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            lock (p)
            {
                T.Eq(3, p.Started.Count, "os três rodaram");
                T.True(p.Started[0] == a && p.Started[1] == c && p.Started[2] == b, "começaram na ordem nova");
            }
            T.Eq(1, p.Max, "um por vez no exclusivo");
        }

        public static void Queue_StartNow_IgnoresRule()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var p = new QuPeak();
            Job a, b;
            try
            {
                a = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst")));
                b = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst")));
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou");
                QuUntil(() => q.BlockedOn(b) != null, "o segundo espera");
                q.StartNow(b);
                QuUntil(() => QuState(b) == JobState.Running, "o segundo começou com o exclusivo ocupado");
                T.Eq(JobState.Running, QuState(a), "o primeiro continua");
                T.Eq(null, q.BlockedOn(b), "o iniciado não está esperando");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
            T.Eq(2, p.Max, "os dois juntos");
        }

        public static void Queue_Instant_BypassesBusyDevice()
        {
            MemLocation m = QuMem();
            m.SetKind(@"C:\", DeviceKind.Exclusive);
            m.AddFile(@"C:\m\f.txt", IoBytes(10, 3), QuTime);
            var q = new CopyQueue();
            Job a, mv;
            try
            {
                a = q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst"));
                QuUntil(() => QuState(a) == JobState.Running, "o trabalho longo ocupa o disco");
                var spec = new JobSpec { Kind = JobKind.Move, Source = m, Dest = m, SourcePaths = new List<string> { @"C:\m\f.txt" }, DestDir = @"C:\n" };
                T.True(InstantOps.IsInstant(spec), "mover no mesmo volume é instantâneo");
                mv = q.Enqueue(spec);
                QuUntil(() => QuState(mv) == JobState.Finished, "o mover terminou com o disco ocupado");
                T.Eq(JobState.Running, QuState(a), "o longo continua");
                T.True(m.Stat(@"C:\n\f.txt") != null && m.Stat(@"C:\m\f.txt") == null, "o arquivo foi movido");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(mv, "mover");
        }

        public static void Queue_Paused_KeepsDevice()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var p = new QuPeak();
            Job a, b;
            try
            {
                a = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst")));
                b = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst")));
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou");
                a.Pause();
                QuUntil(() => QuState(a) == JobState.Paused, "o primeiro pausou");
                QuSettle(q, m, "pausa");
                T.Eq(JobState.Queued, QuState(b), "o segundo não começou");
                T.Eq(@"X:\", q.BlockedOn(b), "o pausado segura o exclusivo");
                T.True(q.HasActive, "pausado conta como ativo");
                a.Resume();
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
            T.Eq(1, p.Max, "nunca os dois em Running ao mesmo tempo");
        }

        public static void Queue_Cancelled_ReleasesDevice()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job a, b;
            try
            {
                a = q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst"));
                b = q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst"));
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou");
                a.Cancel();
                T.Eq(JobState.Cancelled, QuState(a), "cancelado");
                // Cancelled é anunciado antes de Run() voltar; a vaga só sai com a volta de Run(), presa aqui pela gravação.
                QuSettle(q, m, "cancela");
                T.Eq(@"X:\", q.BlockedOn(b), "o cancelado ainda segura o exclusivo até Run() voltar");
            }
            finally { m.WriteGate.Set(); }
            QuUntil(() => QuState(b) == JobState.Running || QuState(b) == JobState.Finished, "com Run() de volta, o segundo começa");
            QuDrain(q, m);
            T.Eq(JobState.Cancelled, QuState(a), "a");
            QuFinished(b, "b");
            JobAssertNoTemp(m, @"C:\dst");
        }

        public static void Queue_CancelWhileWaiting_NeverStarts()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var p = new QuPeak();
            Job a, b;
            try
            {
                a = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst")));
                b = QuWatch(p, q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst")));
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou");
                QuUntil(() => q.BlockedOn(b) != null, "o segundo espera");
                b.Cancel();
                T.Eq(JobState.Cancelled, QuState(b), "cancelado na espera");
                q.Dismiss(a);   // rodando: fica
                T.Eq(2, q.Jobs.Count, "o que roda não sai da lista");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(a, "a");
            T.Eq(JobState.Cancelled, QuState(b), "b");
            lock (p) T.True(!p.Started.Contains(b), "o cancelado na espera nunca começou");
            T.True(m.Stat(@"C:\dst\b") == null, "nada do cancelado no destino");
            T.Eq(null, q.BlockedOn(b), "o cancelado não espera nada");
            q.Dismiss(b);
            q.Dismiss(a);
            T.Eq(0, q.Jobs.Count, "terminado e cancelado saem da lista");
        }

        public static void Queue_PausedWhileQueued_TakesNoSlot()
        {
            MemLocation m = QuMem();
            m.DeviceKeyGate = new ManualResetEventSlim(false);
            var q = new CopyQueue();
            Job a, b;
            try
            {
                a = q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst"));
                a.Pause();   // ainda na fila: a classificação dos dispositivos está segurada
                T.Eq(JobState.Paused, QuState(a), "pausado antes de começar");
                b = q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst"));
                m.DeviceKeyGate.Set();
                QuUntil(() => QuState(b) == JobState.Running, "o pausado na fila não ocupa o exclusivo");
                T.Eq(JobState.Paused, QuState(a), "o pausado continua");
                T.True(q.Jobs[0] == a && q.Jobs[1] == b, "o pausado mantém o lugar");
                a.Resume();
                QuSettle(q, m, "retoma");
                T.Eq(JobState.Queued, QuState(a), "retomado, espera o exclusivo");
                T.Eq(@"X:\", q.BlockedOn(a), "quem segura");
            }
            finally
            {
                m.DeviceKeyGate.Set();
                m.WriteGate.Set();
            }
            QuDrain(q, m);
            QuFinished(a, "a");
            QuFinished(b, "b");
        }

        public static void Queue_Changed_FiresOnStateChanges()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            var seen = new List<JobState>();
            int testThread = Thread.CurrentThread.ManagedThreadId;
            bool onWorker = true, lockFree = true;
            int calls = 0;
            var orders = new List<IList<Job>>();   // a ordem de Jobs vista em cada aviso
            Job forced = null;                      // sob lock (seen)
            bool forcedFree = false;                // um aviso viu o forçado fora da espera
            q.Changed += delegate { throw new InvalidOperationException("falha de quem escuta"); };
            q.Changed += delegate
            {
                Interlocked.Increment(ref calls);
                IList<Job> jobs = q.Jobs;   // quem escuta consulta a fila
                // Outra thread entra na fila durante o aviso: o cadeado da fila não está preso.
                var t = new Thread(delegate() { bool unused = q.HasActive; });
                t.IsBackground = true;
                t.Start();
                bool joined = t.Join(10000);
                lock (seen)
                {
                    if (!joined) lockFree = false;
                    if (Thread.CurrentThread.ManagedThreadId == testThread) onWorker = false;
                    foreach (Job j in jobs) seen.Add(j.Snapshot().State);
                    orders.Add(jobs);
                    if (forced != null && jobs.Contains(forced) && q.BlockedOn(forced) == null) forcedFree = true;
                }
            };
            Job a;
            try
            {
                a = q.Enqueue(QuCopy(m, @"C:\a", @"D:\dst"));
                QuUntil(() => { lock (seen) return seen.Count > 0; }, "aviso depois de entrar na fila");
                QuUntil(() => { lock (seen) return seen.Contains(JobState.Running); }, "aviso depois de começar");
                a.Pause();
                QuUntil(() => { lock (seen) return seen.Contains(JobState.Paused); }, "aviso depois da pausa");
                a.Resume();
            }
            finally { m.WriteGate.Set(); }
            QuUntil(() => { lock (seen) return seen.Contains(JobState.Finished); }, "aviso depois de terminar");
            T.True(q.WaitIdle(30000), "fila vazia");
            Job b = q.Enqueue(QuCopy(m, @"C:\b", @"D:\dst"));
            T.True(q.WaitIdle(30000), "um aviso com falha não parou a fila");
            QuFinished(b, "b");
            int before = Volatile.Read(ref calls);
            q.Dismiss(a);
            QuUntil(() => Volatile.Read(ref calls) > before, "aviso depois de tirar da lista");

            // Reordenar e StartNow também avisam: com X: exclusivo e gravações seguradas, c roda e d espera.
            MemLocation m2 = QuMem();
            Job c, d;
            try
            {
                c = q.Enqueue(QuCopy(m2, @"X:\c", @"C:\dst"));
                d = q.Enqueue(QuCopy(m2, @"X:\d", @"C:\dst"));
                QuUntil(() => QuState(c) == JobState.Running && q.BlockedOn(d) != null, "c roda, d espera");
                q.MoveUp(d);   // b, d, c
                QuUntil(() =>
                {
                    lock (seen)
                        foreach (IList<Job> o in orders)
                            if (o.Count == 3 && o[0] == b && o[1] == d && o[2] == c) return true;
                    return false;
                }, "aviso depois de reordenar");
                lock (seen) forced = d;
                q.StartNow(d);
                QuUntil(() => { lock (seen) return forcedFree; }, "aviso depois de StartNow");
            }
            finally { m2.WriteGate.Set(); }
            T.True(q.WaitIdle(30000), "fila vazia no fim");
            QuFinished(c, "c");
            QuFinished(d, "d");
            lock (seen)
            {
                T.True(onWorker, "Changed vem de uma thread de trabalho");
                T.True(lockFree, "Changed nunca com o cadeado da fila preso");
            }
        }

        public static void Queue_BlockedOn_ReturnsBusyRoot()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            Job a, b;
            try
            {
                a = q.Enqueue(QuCopy(m, @"X:\a", @"C:\dst"));
                b = q.Enqueue(QuCopy(m, @"X:\b", @"C:\dst"));
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou");
                QuUntil(() => q.BlockedOn(b) == @"X:\", "o segundo está preso no X:");
                T.Eq(null, q.BlockedOn(a), "o que roda não está preso");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            T.Eq(null, q.BlockedOn(b), "depois que o primeiro terminou");
            QuFinished(b, "b");
        }

        public static void Queue_SlowDeviceLookup_DoesNotStallOthers()
        {
            MemLocation slow = QuMem();
            slow.DeviceKeyGate = new ManualResetEventSlim(false);   // a consulta do primeiro fica parada
            MemLocation fast = QuMem();
            fast.WriteGate.Set();
            var q = new CopyQueue();
            Job a = null, b = null;
            bool sawBDone = false;
            q.Changed += delegate
            {
                Job x = b;
                if (x != null && x.Snapshot().State == JobState.Finished) Volatile.Write(ref sawBDone, true);
            };
            try
            {
                a = q.Enqueue(QuCopy(slow, @"X:\a", @"C:\dst"));
                QuUntil(() => slow.DeviceKeyCalls > 0, "a consulta do primeiro começou e está parada");
                b = q.Enqueue(QuCopy(fast, @"D:\b", @"E:\dst"));
                QuUntil(() => QuState(b) == JobState.Finished, "o segundo começou e terminou com a consulta do primeiro parada");
                QuUntil(() => Volatile.Read(ref sawBDone), "Changed avisou o fim do segundo");
                T.Eq(JobState.Queued, QuState(a), "o primeiro continua esperando a consulta");
                T.True(q.HasActive, "o primeiro ainda conta como ativo");
            }
            finally
            {
                slow.DeviceKeyGate.Set();
                slow.WriteGate.Set();
            }
            T.True(q.WaitIdle(30000), "com a consulta solta, a fila esvazia");
            QuFinished(a, "a");
            QuFinished(b, "b");
        }

        public static void Queue_Enqueue_DoesNotTouchDevice()
        {
            MemLocation m = QuMem();
            m.DeviceKeyGate = new ManualResetEventSlim(false);   // qualquer consulta ao dispositivo fica parada
            var q = new CopyQueue();
            JobSpec spec = QuCopy(m, @"X:\a", @"C:\dst");
            Job a = null;
            try
            {
                var t = new Thread(delegate() { a = q.Enqueue(spec); });
                t.IsBackground = true;
                t.Start();
                T.True(t.Join(10000), "Enqueue voltou sem consultar o dispositivo");
                QuUntil(() => m.DeviceKeyCalls > 0, "a thread da fila é quem consulta");
                T.Eq(JobState.Queued, QuState(a), "ainda não começou");
                T.True(q.HasActive, "esperando conta como ativo");
                T.True(!q.WaitIdle(0), "não está ocioso");
            }
            finally
            {
                m.DeviceKeyGate.Set();
                m.WriteGate.Set();
            }
            QuDrain(q, m);
            QuFinished(a, "a");
        }

        // Um trabalho que termina com um conflito em C:\dst\a.txt (a passada não grava nada, então termina mesmo com as
        // gravações seguradas). Devolve o conteúdo novo, que está na origem.
        static Job QuWithConflict(CopyQueue q, MemLocation m, out byte[] novo)
        {
            novo = IoBytes(300, 1);
            m.AddFile(@"X:\src\a.txt", novo, QuTime);
            m.AddFile(@"C:\dst\a.txt", IoBytes(200, 2), QuTime.AddDays(-1));
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"X:\src\a.txt" }, DestDir = @"C:\dst" });
            QuUntil(() => QuState(j) == JobState.Finished, "a primeira passada terminou");
            T.Eq(1, j.PendingConflicts.Count, "com um conflito");
            return j;
        }

        public static void Queue_Requeue_AfterResolve_RunsAgain()
        {
            MemLocation m = QuMem();
            m.WriteGate.Set();
            var q = new CopyQueue();
            byte[] novo;
            Job j = QuWithConflict(q, m, out novo);
            j.Resolve(j.PendingConflicts, ConflictChoice.Replace);
            q.Requeue(j);
            QuDrain(q, m);
            QuFinished(j, "de novo");
            T.Eq(0, j.PendingConflicts.Count, "sem conflito");
            T.True(IoSame(novo, m.Read(@"C:\dst\a.txt")), "o arquivo foi substituído");
            T.Eq(JournalKind.Replaced, j.Journal.Entries[0].Kind, "Replaced no diário");
        }

        // A janela vê Finished, decide e chama Requeue antes de o Run() da primeira passada voltar: o pedido não se perde.
        // O aviso de Finished fica segurado na thread do trabalho até o Requeue ter chegado.
        public static void Queue_Requeue_BeforeRunReturns_NotLost()
        {
            MemLocation m = QuMem();
            m.WriteGate.Set();
            m.DeviceKeyGate = new ManualResetEventSlim(false);   // o trabalho só começa depois de o aviso ser escutado
            var q = new CopyQueue();
            byte[] novo = IoBytes(300, 1);
            m.AddFile(@"X:\src\a.txt", novo, QuTime);
            m.AddFile(@"C:\dst\a.txt", IoBytes(200, 2), QuTime.AddDays(-1));
            var finished = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            int held = 0;
            Job j = null;
            Action hold = delegate
            {
                Job x = j;
                if (x == null || x.Snapshot().State != JobState.Finished) return;
                if (Interlocked.Exchange(ref held, 1) != 0) return;   // só o primeiro Finished
                finished.Set();
                release.Wait(30000);
            };
            JobSpec spec = new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = new List<string> { @"X:\src\a.txt" }, DestDir = @"C:\dst" };
            try
            {
                j = q.Enqueue(spec);
                j.StateChanged += hold;
                m.DeviceKeyGate.Set();
                T.True(finished.Wait(QuTimeout), "a primeira passada terminou e o aviso está segurado");
                T.Eq(1, j.PendingConflicts.Count, "com um conflito");
                j.Resolve(j.PendingConflicts, ConflictChoice.Replace);
                q.Requeue(j);   // Run() ainda não voltou
                T.True(q.HasActive, "o Run() que não voltou ainda conta");
            }
            finally
            {
                m.DeviceKeyGate.Set();
                release.Set();
            }
            QuUntil(() => j.PendingConflicts.Count == 0 && QuState(j) == JobState.Finished && IoSame(novo, m.Read(@"C:\dst\a.txt")),
                "a segunda passada rodou e substituiu");
            T.True(q.WaitIdle(30000), "a fila esvaziou");
            QuFinished(j, "de novo");
        }

        // Requeue de um trabalho que não tem passada a fazer (terminado sem decidir nada) é ignorado: ele sai da lista.
        public static void Queue_Requeue_NothingToRun_Ignored()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            byte[] novo;
            Job j = QuWithConflict(q, m, out novo);
            q.Requeue(j);
            T.True(q.WaitIdle(30000), "nada a rodar");
            T.Eq(JobState.Finished, QuState(j), "segue terminado");
            q.Dismiss(j);
            T.True(!q.Jobs.Contains(j), "saiu da lista: não ficou esperando");
        }

        // Requeue decide o trabalho como novo: os dispositivos são consultados de novo. C:\ passou a ser exclusivo e está
        // ocupado por outro trabalho, então o recolocado espera.
        public static void Queue_Requeue_LooksUpDevicesAgain()
        {
            MemLocation m = QuMem();
            var q = new CopyQueue();
            byte[] novo;
            Job j = QuWithConflict(q, m, out novo), other;
            try
            {
                m.SetKind(@"C:\", DeviceKind.Exclusive);
                other = q.Enqueue(QuCopy(m, @"D:\b", @"C:\outro"));
                QuUntil(() => QuState(other) == JobState.Running, "outro trabalho ocupa C:");
                j.Resolve(j.PendingConflicts, ConflictChoice.Replace);
                q.Requeue(j);
                QuUntil(() => q.BlockedOn(j) == @"C:\", "o recolocado espera o C:, agora exclusivo");
                T.Eq(JobState.Queued, QuState(j), "não começou");
            }
            finally { m.WriteGate.Set(); }
            QuDrain(q, m);
            QuFinished(j, "recolocado");
            QuFinished(other, "outro");
            T.True(IoSame(novo, m.Read(@"C:\dst\a.txt")), "o arquivo foi substituído");
        }

        // A consulta lança uma exceção que ninguém previa (aqui, a lista de caminhos muda debaixo dela): o trabalho é
        // classificado como exclusivo pela raiz de cada caminho, sem consultar de novo e sem esperar outra mudança.
        public static void Queue_DeviceLookupThrows_ExclusiveByRoot_NotRetried()
        {
            MemLocation m = QuMem(), m2 = QuMem();
            m.DeviceKeyGate = new ManualResetEventSlim(false);
            m2.DeviceKeyGate = new ManualResetEventSlim(false);
            var q = new CopyQueue();
            JobSpec sa = QuCopy(m, @"D:\a", @"C:\dst"), sb = QuCopy(m2, @"D:\b", @"C:\dst");   // D: e C: são compartilhados
            Job a, b;
            try
            {
                a = q.Enqueue(sa);
                QuUntil(() => m.DeviceKeyCalls > 0, "a consulta do primeiro parou no primeiro caminho");
                sa.SourcePaths.Add(@"D:\a\mais");
                m.DeviceKeyGate.Set();
                QuUntil(() => QuState(a) == JobState.Running, "o primeiro começou sem esperar outra mudança");
                b = q.Enqueue(sb);
                QuUntil(() => m2.DeviceKeyCalls > 0, "a consulta do segundo parou no primeiro caminho");
                sb.SourcePaths.Add(@"D:\b\mais");
                m2.DeviceKeyGate.Set();
                QuUntil(() => q.BlockedOn(b) == @"D:\", "exclusivo pela raiz: o segundo espera o primeiro");
                T.Eq(JobState.Queued, QuState(b), "o segundo não começou");
            }
            finally
            {
                m.DeviceKeyGate.Set();
                m2.DeviceKeyGate.Set();
                m.WriteGate.Set();
                m2.WriteGate.Set();
            }
            T.True(q.WaitIdle(30000), "a fila esvaziou");
            QuFinished(a, "a");
            QuFinished(b, "b");
            T.Eq(1, m.DeviceKeyCalls, "a consulta que lançou não foi repetida (primeiro)");
            T.Eq(1, m2.DeviceKeyCalls, "a consulta que lançou não foi repetida (segundo)");
        }

        // Milhares de fotos selecionadas num volume: a consulta cara ao dispositivo é feita uma vez por volume, não uma por
        // item, para o início não crescer com a seleção.
        public static void Queue_DeviceLookup_OncePerVolume()
        {
            var m = new MemLocation();
            var paths = new List<string>();
            for (int i = 0; i < 50; i++)
            {
                string p = (i % 2 == 0 ? @"D:\fotos\f" : @"D:\outras\f") + i + ".jpg";
                m.AddFile(p, IoBytes(100, i), QuTime);
                paths.Add(p);
            }
            var q = new CopyQueue();
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = paths, DestDir = @"C:\dst" });
            T.True(q.WaitIdle(30000), "a fila esvaziou");
            QuFinished(j, "um volume");
            T.Eq(2, m.DeviceKeyCalls, "uma consulta pelo volume de origem (duas pastas) e uma pelo destino");

            var m2 = new MemLocation();
            var two = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                string a = @"D:\fotos\f" + i + ".jpg", b = @"E:\fotos\g" + i + ".jpg";
                m2.AddFile(a, IoBytes(100, i), QuTime);
                m2.AddFile(b, IoBytes(100, i + 50), QuTime);
                two.Add(a);
                two.Add(b);
            }
            Job j2 = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m2, Dest = m2, SourcePaths = two, DestDir = @"C:\dst2" });
            T.True(q.WaitIdle(30000), "a fila esvaziou");
            QuFinished(j2, "dois volumes");
            T.Eq(3, m2.DeviceKeyCalls, "uma consulta por volume de origem e uma pelo destino");
        }

        // Itens de dentro de uma pasta onde outro dispositivo está montado (F:, exclusivo), misturados com itens de D:
        // (como numa soltura vinda de uma busca do Explorer): o trabalho fica com os dois dispositivos em qualquer ordem
        // da seleção e espera quem está usando F:. A pasta do ponto de montagem selecionada ela mesma é um link de
        // pasta, que a cópia não percorre: conta como o dispositivo da pasta onde ela está.
        public static void Queue_DeviceLookup_MountedFolder_AnyOrder()
        {
            foreach (bool mountedFirst in new[] { true, false })
            {
                string msg = mountedFirst ? "montada primeiro" : "montada por último";
                MemLocation busy = QuMem();   // F: exclusivo, com gravação presa: um trabalho fica rodando nele
                var q = new CopyQueue();
                Job holder = q.Enqueue(QuCopy(busy, @"F:\a", @"C:\x"));
                QuUntil(() => QuState(holder) == JobState.Running, msg + ": o trabalho em F: está rodando");

                var m = new MemLocation();
                m.SetKind(@"F:\", DeviceKind.Exclusive);
                var onD = new List<string>();
                for (int i = 0; i < 10; i++)
                {
                    string p = @"D:\fotos\f" + i + ".jpg";
                    m.AddFile(p, IoBytes(100, i), QuTime);
                    onD.Add(p);
                }
                m.AddFile(@"D:\fotos\cartao\c1.jpg", IoBytes(100, 77), QuTime);
                m.AddFile(@"D:\fotos\cartao\c2.jpg", IoBytes(100, 78), QuTime);
                m.Mount(@"D:\fotos\cartao", @"F:\");
                var onF = new List<string> { @"D:\fotos\cartao\c1.jpg", @"D:\fotos\cartao\c2.jpg" };
                var paths = new List<string>();
                if (mountedFirst) { paths.AddRange(onF); paths.Add(@"D:\fotos\cartao"); }
                paths.AddRange(onD);
                if (!mountedFirst) { paths.Add(@"D:\fotos\cartao"); paths.AddRange(onF); }
                Job j;
                try
                {
                    j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = paths, DestDir = @"C:\dst" });
                    QuUntil(() => q.BlockedOn(j) != null, msg + ": espera o dispositivo montado");
                    T.Eq(@"D:\fotos\cartao\", q.BlockedOn(j), msg + ": a espera mostra a pasta montada");
                    T.Eq(JobState.Queued, QuState(j), msg + ": não começou");
                }
                finally { busy.WriteGate.Set(); }
                T.True(q.WaitIdle(30000), msg + ": a fila esvaziou");
                QuFinished(holder, msg + ": o de F:");
                QuFinished(j, msg + ": o da seleção");
                T.Eq(3, m.DeviceKeyCalls, msg + ": uma consulta por pasta de volume diferente (D:\\fotos, a montada) e uma pelo destino");
            }
        }

        // O inverso: D: exclusivo e ocupado, o cartão montado livre. Se os arquivos de D: herdassem o dispositivo da pasta
        // montada (ou o contrário), o trabalho começaria sem esperar D:. Nas duas ordens ele espera D:.
        public static void Queue_DeviceLookup_MountedFolder_BusyParent_AnyOrder()
        {
            foreach (bool mountedFirst in new[] { true, false })
            {
                string msg = mountedFirst ? "montada primeiro" : "montada por último";
                MemLocation busy = QuMem();
                busy.SetKind(@"D:\", DeviceKind.Exclusive);
                var q = new CopyQueue();
                Job holder = q.Enqueue(QuCopy(busy, @"D:\a", @"D:\x"));
                QuUntil(() => QuState(holder) == JobState.Running, msg + ": o trabalho em D: está rodando");

                var m = new MemLocation();
                m.SetKind(@"D:\", DeviceKind.Exclusive);
                m.SetKind(@"F:\", DeviceKind.Exclusive);
                var onD = new List<string>();
                for (int i = 0; i < 10; i++)
                {
                    string p = @"D:\fotos\f" + i + ".jpg";
                    m.AddFile(p, IoBytes(100, i), QuTime);
                    onD.Add(p);
                }
                m.AddFile(@"D:\fotos\cartao\c1.jpg", IoBytes(100, 77), QuTime);
                m.AddFile(@"D:\fotos\cartao\c2.jpg", IoBytes(100, 78), QuTime);
                m.Mount(@"D:\fotos\cartao", @"F:\");
                var onF = new List<string> { @"D:\fotos\cartao\c1.jpg", @"D:\fotos\cartao\c2.jpg" };
                var paths = new List<string>();
                if (mountedFirst) { paths.AddRange(onF); paths.Add(@"D:\fotos\cartao"); }
                paths.AddRange(onD);
                if (!mountedFirst) { paths.Add(@"D:\fotos\cartao"); paths.AddRange(onF); }
                Job j;
                try
                {
                    j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = paths, DestDir = @"G:\dst" });
                    QuUntil(() => q.BlockedOn(j) != null, msg + ": espera D:");
                    T.Eq(@"D:\", q.BlockedOn(j), msg + ": a espera mostra D:");
                    T.Eq(JobState.Queued, QuState(j), msg + ": não começou");
                }
                finally { busy.WriteGate.Set(); }
                T.True(q.WaitIdle(30000), msg + ": a fila esvaziou");
                QuFinished(holder, msg + ": o de D:");
                QuFinished(j, msg + ": o da seleção");
            }
        }
        // Antes do primeiro byte, os arquivos selecionados não são abertos um a um para ver se contêm o destino: só uma
        // pasta pode contê-lo. A pasta selecionada continua conferida pela identidade. O destino já existe, então a
        // conferência acontece logo no início (o código antigo abria os 30 arquivos: files == 30).
        public static void Queue_ManyFiles_NoIdentityLookupPerFile()
        {
            var m = new MemLocation();
            m.AddDir(@"C:\dst");
            var paths = new List<string>();
            for (int i = 0; i < 30; i++)
            {
                string p = @"D:\fotos\f" + i + ".jpg";
                m.AddFile(p, IoBytes(100, i), QuTime);
                paths.Add(p);
            }
            m.AddFile(@"D:\fotos\sub\x.jpg", IoBytes(100, 99), QuTime);
            paths.Add(@"D:\fotos\sub");
            var q = new CopyQueue();
            Job j = q.Enqueue(new JobSpec { Kind = JobKind.Copy, Source = m, Dest = m, SourcePaths = paths, DestDir = @"C:\dst" });
            T.True(q.WaitIdle(30000), "a fila esvaziou");
            QuFinished(j, "copiou");
            int files = 0, folder = 0;
            foreach (string p in m.FileIdAskedCopy())
            {
                if (p.StartsWith(@"D:\fotos\f", StringComparison.OrdinalIgnoreCase)) files++;
                if (string.Equals(p.TrimEnd('\\'), @"D:\fotos\sub", StringComparison.OrdinalIgnoreCase)) folder++;
            }
            T.Eq(0, files, "nenhum arquivo selecionado foi aberto pela identidade");
            T.Eq(1, folder, "a pasta selecionada foi conferida uma vez");
        }
    }
}