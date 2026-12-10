using System;

namespace PathGrid.Core
{
    // Bytes transferidos nos últimos Tuning.SpeedWindowMs, guardados em fatias de Tuning.SpeedSlotMs.
    sealed class SpeedMeter
    {
        readonly long[] _slots = new long[Tuning.SpeedWindowMs / Tuning.SpeedSlotMs];
        long _newest;   // número da fatia mais nova

        public void Add(int bytes, long nowMs)
        {
            lock (_slots)
            {
                Advance(nowMs);
                _slots[_newest % _slots.Length] += bytes;
            }
        }

        // Média em bytes por segundo. sinceMs é quando o trecho atual de cópia começou: o tempo antes dele não divide.
        public double PerSecond(long nowMs, long sinceMs)
        {
            long sum = 0;
            lock (_slots)
            {
                Advance(nowMs);
                foreach (long s in _slots) sum += s;
            }
            // As fatias guardadas cobrem as anteriores inteiras e a atual até agora.
            long span = (_slots.Length - 1) * Tuning.SpeedSlotMs + nowMs % Tuning.SpeedSlotMs;
            span = Math.Max(Tuning.SpeedSlotMs, Math.Min(span, nowMs - sinceMs));
            return sum * 1000.0 / span;
        }

        // Esquece o que foi medido. O trabalho chama ao parar e ao voltar a rodar: os bytes de antes de uma pausa,
        // divididos pelo pouco tempo desde a retomada, dariam uma velocidade que não existe.
        public void Clear()
        {
            lock (_slots) Array.Clear(_slots, 0, _slots.Length);
        }

        // Zera as fatias que ficaram para trás desde a última vez.
        void Advance(long nowMs)
        {
            long slot = nowMs / Tuning.SpeedSlotMs;
            for (long i = Math.Max(_newest + 1, slot - _slots.Length + 1); i <= slot; i++) _slots[i % _slots.Length] = 0;
            if (slot > _newest) _newest = slot;
        }
    }
}
