using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    // Consulta que nunca resolve na thread de quem pergunta: o que não se sabe entra na fila (uma vez) e outra thread
    // resolve e devolve por Put. Sem trava própria: o dono chama tudo sob o seu cadeado.
    public sealed class PendingLookup<T> where T : class
    {
        readonly Dictionary<string, T> _known = new Dictionary<string, T>(StringComparer.Ordinal);
        readonly HashSet<string> _asked = new HashSet<string>(StringComparer.Ordinal);   // na fila ou resolvendo
        readonly Queue<string> _pending = new Queue<string>();

        public int PendingCount { get { return _pending.Count; } }

        // true com o valor (null também vale) se já se sabe; senão pede e devolve false.
        public bool TryGet(string key, out T value)
        {
            if (_known.TryGetValue(key, out value)) return true;
            value = null;
            if (_asked.Add(key)) _pending.Enqueue(key);
            return false;
        }

        public bool TryTake(out string key)
        {
            if (_pending.Count == 0) { key = null; return false; }
            key = _pending.Dequeue();
            return true;
        }

        public void Put(string key, T value)
        {
            _known[key] = value;
            _asked.Remove(key);
        }
    }
}
