using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace PathGrid.Core
{
    // Etapas da thread da interface, com nome e tempo, para explicar uma travada (meta M2). As chamadas a Begin/End/Mark só
    // existem na versão de desenvolvimento ([Conditional("DEV")]: o compilador as tira do executável normal). O vigia da M2
    // lê Current e Recent de outra thread. Nada aqui grava em disco na thread de quem chama: o registro vai por Write.
    public static class UiTrace
    {
        static readonly StageClock Clock = new StageClock(Stopwatch.GetTimestamp, Stopwatch.Frequency, Tuning.StageRing);

        // A medição nunca lança no código medido: um erro dela fica só sem registro.
        [Conditional("DEV")]
        public static void Begin(string stage)
        {
            try { Clock.Begin(stage); }
            catch (Exception) { }
        }

        // Fecha a última aberta. Uma etapa de Tuning.StageLogMs ou mais vai para o registro.
        [Conditional("DEV")]
        public static void End()
        {
            try
            {
                StageClock.Done d = Clock.End();
                if (d != null && d.Ms >= Tuning.StageLogMs) Write("ui-etapa", d.Path + " | " + d.Ms.ToString("0.0") + " ms");
            }
            catch (Exception) { }
        }

        // Fecha a última aberta e só a guarda se levou keepAtLeastMs ou mais: para a etapa curta repetida a cada linha,
        // que encheria o anel e esconderia as outras.
        [Conditional("DEV")]
        public static void End(double keepAtLeastMs)
        {
            try
            {
                StageClock.Done d = Clock.End(keepAtLeastMs);
                if (d != null && d.Ms >= Tuning.StageLogMs) Write("ui-etapa", d.Path + " | " + d.Ms.ToString("0.0") + " ms");
            }
            catch (Exception) { }
        }

        // Um trecho medido à parte (o tempo já veio contado), como uma etapa completa.
        [Conditional("DEV")]
        public static void Mark(string stage, double ms)
        {
            try
            {
                StageClock.Done d = Clock.Mark(stage, ms);
                if (d != null && d.Ms >= Tuning.StageLogMs) Write("ui-etapa", d.Path + " | " + d.Ms.ToString("0.0") + " ms");
            }
            catch (Exception) { }
        }

        // A thread que chama (a da interface, na abertura) passa a ser a única medida.
        [Conditional("DEV")]
        public static void BindToThisThread() { Clock.Bind(); }

        // Para o vigia (qualquer thread).
        public static string Current { get { return Clock.Current; } }
        public static long Now { get { return Stopwatch.GetTimestamp(); } }
        public static List<StageClock.Done> Since(long ticks) { return Clock.Since(ticks); }

        // A última mensagem que o laço da interface tirou da fila (filtro de mensagens da versão de desenvolvimento).
        static long _lastMsg, _lastHwnd;
        public static void SetLastMessage(int msg, IntPtr hwnd)
        {
            Interlocked.Exchange(ref _lastMsg, msg);
            Interlocked.Exchange(ref _lastHwnd, hwnd.ToInt64());
        }
        public static int LastMessage { get { return (int)Interlocked.Read(ref _lastMsg); } }
        public static IntPtr LastWindow { get { return new IntPtr(Interlocked.Read(ref _lastHwnd)); } }

        // Grava no registro numa thread do sistema, na ordem em que as linhas chegaram.
        static readonly ConcurrentQueue<KeyValuePair<string, string>> Lines = new ConcurrentQueue<KeyValuePair<string, string>>();
        static int _draining;

        public static void Write(string area, string line)
        {
            Lines.Enqueue(new KeyValuePair<string, string>(area, line));
            if (Interlocked.CompareExchange(ref _draining, 1, 0) == 0) Starter.Shared.Run(delegate { Drain(null); });
        }

        static void Drain(object unused)
        {
            while (true)
            {
                try
                {
                    KeyValuePair<string, string> l;
                    while (Lines.TryDequeue(out l)) Log.Info(l.Key, l.Value);
                }
                catch (Exception) { }   // o registro falhou: as linhas seguintes tentam de novo
                finally { Interlocked.Exchange(ref _draining, 0); }
                if (Lines.IsEmpty || Interlocked.CompareExchange(ref _draining, 1, 0) != 0) return;
            }
        }
    }

    // A pilha de etapas abertas de uma thread e as últimas etapas terminadas. Begin/End/Mark contam só na thread dona (as
    // de outra thread são ignoradas); Current e Since de qualquer uma.
    public sealed class StageClock
    {
        public sealed class Done
        {
            public string Path;          // "fora > dentro"
            public long StartTicks, EndTicks;
            public double Ms;
        }

        readonly Func<long> _now;
        readonly double _ticksPerMs;
        readonly List<KeyValuePair<string, long>> _open = new List<KeyValuePair<string, long>>();
        volatile string _current = "";
        readonly object _ringSync = new object();
        readonly Done[] _ring;
        int _next, _count;

        public StageClock(Func<long> now, long ticksPerSecond, int ring)
        {
            _now = now;
            _ticksPerMs = ticksPerSecond / 1000.0;
            _ring = new Done[Math.Max(1, ring)];
        }

        // A thread dona (0: ainda nenhuma; a primeira que chamar Begin ou Mark vira a dona).
        int _owner;

        // Esta thread passa a ser a dona; a pilha aberta de antes não vale mais.
        public void Bind()
        {
            _open.Clear();
            _current = "";
            Thread.VolatileWrite(ref _owner, Thread.CurrentThread.ManagedThreadId);
        }

        bool Mine()
        {
            int me = Thread.CurrentThread.ManagedThreadId;
            return Interlocked.CompareExchange(ref _owner, me, 0) == 0 || Thread.VolatileRead(ref _owner) == me;
        }

        public string Current { get { return _current; } }

        public void Begin(string stage)
        {
            if (!Mine()) return;
            _open.Add(new KeyValuePair<string, long>(stage ?? "?", _now()));
            _current = PathOf(_open.Count);
        }

        // null se não havia etapa aberta ou se quem chama não é a dona.
        public Done End() { return End(0); }

        // Fecha a última aberta; só entra no anel (e só volta) se levou keepAtLeastMs ou mais.
        public Done End(double keepAtLeastMs)
        {
            if (!Mine() || _open.Count == 0) return null;
            long end = _now();
            KeyValuePair<string, long> top = _open[_open.Count - 1];
            var d = new Done { Path = PathOf(_open.Count), StartTicks = top.Value, EndTicks = end, Ms = (end - top.Value) / _ticksPerMs };
            _open.RemoveAt(_open.Count - 1);
            _current = PathOf(_open.Count);
            if (d.Ms < keepAtLeastMs) return null;
            Keep(d);
            return d;
        }

        // null se quem chama não é a dona.
        public Done Mark(string stage, double ms)
        {
            if (!Mine()) return null;
            long end = _now();
            string outer = PathOf(_open.Count);
            var d = new Done
            {
                Path = outer.Length == 0 ? stage : outer + " > " + stage,
                StartTicks = end - (long)(ms * _ticksPerMs), EndTicks = end, Ms = ms
            };
            Keep(d);
            return d;
        }

        // As etapas terminadas que acabaram a partir de ticks, da mais antiga à mais nova (só as que o anel ainda guarda).
        public List<Done> Since(long ticks)
        {
            var list = new List<Done>();
            lock (_ringSync)
            {
                for (int i = 0; i < _count; i++)
                {
                    Done d = _ring[(_next - _count + i + _ring.Length) % _ring.Length];
                    if (d.EndTicks >= ticks) list.Add(d);
                }
            }
            return list;
        }

        void Keep(Done d)
        {
            lock (_ringSync)
            {
                _ring[_next] = d;
                _next = (_next + 1) % _ring.Length;
                if (_count < _ring.Length) _count++;
            }
        }

        string PathOf(int depth)
        {
            if (depth == 0) return "";
            var sb = new StringBuilder(_open[0].Key);
            for (int i = 1; i < depth; i++) sb.Append(" > ").Append(_open[i].Key);
            return sb.ToString();
        }
    }
}
