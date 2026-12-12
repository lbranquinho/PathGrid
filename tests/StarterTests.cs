using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using PathGrid.Core;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // Quem pede volta na hora, mesmo com o lançamento preso (criar a thread do sistema pode levar segundos).
        public static void Starter_LaunchBlocked_CallerReturnsAtOnce()
        {
            var gate = new ManualResetEventSlim(false);
            int ran = 0;
            var s = new Starter(delegate(Action a) { gate.Wait(); a(); });
            Stopwatch sw = Stopwatch.StartNew();
            s.Run(delegate { Interlocked.Increment(ref ran); });
            s.Run(delegate { Interlocked.Increment(ref ran); });
            long ms = sw.ElapsedMilliseconds;
            T.True(ms < 200, "voltou sem esperar o lançamento: " + ms + " ms");
            T.Eq(0, Volatile.Read(ref ran), "nada rodou ainda");
            gate.Set();
            for (int i = 0; i < 500 && Volatile.Read(ref ran) < 2; i++) Thread.Sleep(10);
            T.Eq(2, Volatile.Read(ref ran), "os dois rodaram depois de soltar");
        }

        // O trabalho nunca roda na thread de quem pediu.
        public static void Starter_Default_RunsOffCaller()
        {
            int caller = Thread.CurrentThread.ManagedThreadId, on = -1;
            var done = new ManualResetEventSlim(false);
            Starter.Shared.Run(delegate { on = Thread.CurrentThread.ManagedThreadId; done.Set(); });
            T.True(done.Wait(5000), "rodou");
            T.True(on != caller, "em outra thread");
        }

        // O lançamento falhou (sem memória para outra thread): o trabalho roda na thread do lançador, e o contador que
        // quem pediu marcou antes volta. Com a pilha pedida, que é a do Deep.
        public static void Starter_LaunchFails_WorkStillRuns_OnLauncherStack()
        {
            int pending = 0, caller = Thread.CurrentThread.ManagedThreadId, on = -1;
            long stack = 0;
            var done = new ManualResetEventSlim(false);
            var s = new Starter(delegate(Action a) { throw new OutOfMemoryException("teste"); }, Tuning.JobStackBytes, "teste");
            Interlocked.Increment(ref pending);
            s.Run(delegate
            {
                IntPtr low, high;
                GetCurrentThreadStackLimits(out low, out high);
                stack = high.ToInt64() - low.ToInt64();
                on = Thread.CurrentThread.ManagedThreadId;
                Interlocked.Decrement(ref pending);
                done.Set();
            });
            T.True(done.Wait(5000), "rodou mesmo sem lançamento");
            T.Eq(0, Volatile.Read(ref pending), "o contador voltou");
            T.True(on != caller, "não na thread de quem pediu");
            T.True(stack >= Tuning.JobStackBytes, "na pilha pedida: " + stack);
        }

        // Em fila: na ordem, um de cada vez; o que lança exceção roda uma vez só e não para os seguintes.
        public static void Starter_Serial_InOrder_ThrowRunsOnce()
        {
            var seen = new System.Collections.Generic.List<int>();
            int thrower = 0;
            var done = new ManualResetEventSlim(false);
            for (int i = 0; i < 5; i++)
            {
                int k = i;
                Starter.Serial.Run(delegate { lock (seen) seen.Add(k); });
            }
            Starter.Serial.Run(delegate { Interlocked.Increment(ref thrower); throw new InvalidOperationException("teste"); });
            Starter.Serial.Run(delegate { done.Set(); });
            T.True(done.Wait(5000), "o seguinte rodou");
            T.Eq(1, Volatile.Read(ref thrower), "uma vez só");
            lock (seen) T.Eq("0,1,2,3,4", string.Join(",", seen), "na ordem");
        }

        // O desfazer roda por Starter.Deep: pode apagar de vez uma pasta funda, então a thread dele tem a pilha de Tuning.
        public static void Starter_Deep_RunsOnThreadWithJobStack()
        {
            int caller = Thread.CurrentThread.ManagedThreadId, on = -1;
            long stack = 0;
            bool background = false;
            var done = new ManualResetEventSlim(false);
            Starter.Deep.Run(delegate
            {
                IntPtr low, high;
                GetCurrentThreadStackLimits(out low, out high);
                stack = high.ToInt64() - low.ToInt64();
                on = Thread.CurrentThread.ManagedThreadId;
                background = Thread.CurrentThread.IsBackground;
                done.Set();
            });
            T.True(done.Wait(5000), "rodou");
            T.True(on != caller, "em outra thread");
            T.True(background, "não segura o processo");
            T.True(stack >= Tuning.JobStackBytes, "a pilha: " + stack);
        }

        // O lançador sob demanda (o do Deep) não tem thread parado: nasce no pedido, roda a fila na ordem, termina, e o
        // pedido seguinte cria outra. Com a pilha pedida, para o trabalho que tiver de rodar nela.
        public static void Starter_OnDemand_ThreadOnlyWhileThereIsWork()
        {
            var seen = new List<int>();
            long stack = 0;
            var s = new Starter(delegate(Action a) { a(); }, Tuning.JobStackBytes, "teste", true);
            T.True(!s.ThreadAlive, "sem pedido, sem thread");
            for (int round = 0; round < 3; round++)
            {
                var done = new ManualResetEventSlim(false);
                int caller = Thread.CurrentThread.ManagedThreadId, on = -1, baseK = round * 3;
                for (int i = 0; i < 3; i++)
                {
                    int k = baseK + i;
                    s.Run(delegate
                    {
                        IntPtr low, high;
                        GetCurrentThreadStackLimits(out low, out high);
                        stack = high.ToInt64() - low.ToInt64();
                        on = Thread.CurrentThread.ManagedThreadId;
                        lock (seen) seen.Add(k);
                        if (k == baseK + 2) done.Set();
                    });
                }
                T.True(done.Wait(5000), "rodou na rodada " + round);
                T.True(on != caller, "em outra thread");
                T.True(stack >= Tuning.JobStackBytes, "na pilha pedida: " + stack);
                for (int i = 0; i < 500 && s.ThreadAlive; i++) Thread.Sleep(10);
                T.True(!s.ThreadAlive, "fila vazia: a thread terminou (rodada " + round + ")");
            }
            lock (seen) T.Eq("0,1,2,3,4,5,6,7,8", string.Join(",", seen), "na ordem, nada perdido");
        }

        // A regra: pool e Task só pelo Starter (a interface só enfileira). Uma thread nova só nos lugares conhecidos, cada
        // um com o motivo de poder estar ali; uma nova precisa de motivo e de entrar nesta lista.
        public static void Starter_Rule_PoolOnlyThroughStarter_ThreadsKnown()
        {
            string src = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "src"));
            T.True(Directory.Exists(src), "fontes em " + src);
            var pool = new Regex(@"Task\.Run\(|Task\.Factory|ThreadPool\.|ContinueWith\(|Parallel\.|new\s+System\.Threading\.Tasks\.Task\(");
            var thread = new Regex(@"new\s+Thread\(");
            var known = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { @"Core\Starter.cs", 2 },     // a thread de cada lançador (a do Deep, sob demanda, criada pelo Serial) e a do trabalho do Deep, criada pelo lançador
                { @"Core\CopyQueue.cs", 3 },   // a da fila (uma vez, na primeira cópia) e as que a thread da fila cria
                { @"Core\Job.cs", 1 },         // thread da passada
                { @"Core\Scanner.cs", 1 },     // thread da passada
                { @"Core\Transfer.cs", 1 },    // thread da passada
                { @"Core\RecycleBin.cs", 1 },  // thread da passada
                { @"Core\StaQueue.cs", 1 },    // iniciada pelo Starter.Serial
                { @"Core\StaPool.cs", 1 },     // as threads STA das miniaturas e dos ícones grandes: iniciadas pelo Starter.Serial
                { @"Core\DeviceBackend.cs", 1 },   // a thread dos aparelhos (WPD): uma, na primeira consulta, nunca pedida pela interface
                { @"Core\SingleInstance.cs", 1 },   // o canal entre processos: uma vez, quando a janela aparece
                { @"Shell\Icons.cs", 1 },      // uma vez, na primeira pintura
                { @"UI\Commands.cs", 1 },      // OnSta: iniciada pelo Starter.Serial
            };
            var bad = new List<string>();
            foreach (string f in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                string rel = f.Substring(src.Length + 1);
                string text = File.ReadAllText(f);
                if (!rel.Equals(@"Core\Starter.cs", StringComparison.OrdinalIgnoreCase) && pool.IsMatch(text))
                    bad.Add(rel + ": pool fora do Starter");
                int n = thread.Matches(text).Count, allowed;
                if (!known.TryGetValue(rel, out allowed)) allowed = 0;
                if (n != allowed) bad.Add(rel + ": " + n + " new Thread (conhecidas: " + allowed + ")");
            }
            T.Eq("", string.Join("; ", bad), "uso de thread e pool");
        }
    }
}
