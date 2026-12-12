using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    // Histórico de voltar/avançar de um painel. Cada entrada lembra o item que tinha o foco quando se saiu dela.
    // Só a thread da interface usa; sem trava.
    public sealed class NavHistory
    {
        public sealed class Entry
        {
            public string Path, Focus;   // Focus: caminho do item com o foco; null = nenhum
        }

        readonly int _max;
        readonly List<Entry> _list = new List<Entry>();
        int _pos = -1;

        public NavHistory(int max)
        {
            _max = Math.Max(1, max);
        }

        public int Count { get { return _list.Count; } }
        public bool CanBack { get { return _pos > 0; } }
        public bool CanForward { get { return _pos >= 0 && _pos < _list.Count - 1; } }
        public Entry CurrentEntry { get { return _pos >= 0 ? _list[_pos] : null; } }
        public string Current { get { return _pos >= 0 ? _list[_pos].Path : null; } }

        // focus: o item com o foco na entrada atual, que se está deixando. Devolve false quando path já é a atual
        // (nada acrescentado). O que estava à frente sai; acima do limite, saem as mais velhas.
        public bool Go(string path, string focus)
        {
            Remember(focus);
            if (_pos >= 0 && Same(_list[_pos].Path, path)) return false;
            if (_pos < _list.Count - 1) _list.RemoveRange(_pos + 1, _list.Count - _pos - 1);
            _list.Add(new Entry { Path = path });
            if (_list.Count > _max) _list.RemoveRange(0, _list.Count - _max);
            _pos = _list.Count - 1;
            return true;
        }

        // null quando não há para onde ir.
        public Entry Back(string focus)
        {
            if (!CanBack) return null;
            Remember(focus);
            _pos--;
            return _list[_pos];
        }

        public Entry Forward(string focus)
        {
            if (!CanForward) return null;
            Remember(focus);
            _pos++;
            return _list[_pos];
        }

        // A entrada atual não abriu: passa a apontar para onde se foi parar; igual à anterior, as duas viram uma.
        public void Redirect(string path)
        {
            if (_pos < 0) { Go(path, null); return; }
            _list[_pos].Path = path;
            _list[_pos].Focus = null;
            if (_pos > 0 && Same(_list[_pos - 1].Path, path))
            {
                _list.RemoveAt(_pos);
                _pos--;
            }
        }

        // Uma cópia independente (duplicar a aba): as mesmas entradas, na mesma posição.
        public NavHistory Clone()
        {
            var h = new NavHistory(_max);
            foreach (Entry e in _list) h._list.Add(new Entry { Path = e.Path, Focus = e.Focus });
            h._pos = _pos;
            return h;
        }

        void Remember(string focus)
        {
            if (_pos >= 0) _list[_pos].Focus = focus;
        }

        public static bool Same(string a, string b)
        {
            if (a == null || b == null) return a == b;
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
    }
}
