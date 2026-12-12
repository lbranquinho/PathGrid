using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PathGrid.Core
{
    public enum SortKey { Name, Size, Modified, Type }

    // A visão ordenada e filtrada de uma pasta. A instância é só da thread da interface (sem trava); Prepare é estático
    // e roda na thread da listagem: monta as chaves e ordena o bloco, para a interface só intercalar.
    public sealed class ListModel
    {
        internal sealed class Entry
        {
            public Item Item;
            public string Ext;      // extensão sem ponto, minúscula
            public string Key;      // nome sem acento e minúsculo: serve à ordem por nome e ao filtro
        }

        // Um bloco já ordenado, carimbado com a ordem usada. Imutável depois de pronto.
        public sealed class Prepared
        {
            internal readonly Entry[] Entries;
            internal readonly SortKey Key;
            internal readonly bool Ascending, KeepOrder;

            internal Prepared(Entry[] entries, SortKey key, bool ascending, bool keepOrder)
            {
                Entries = entries;
                Key = key;
                Ascending = ascending;
                KeepOrder = keepOrder;
            }

            public int Count { get { return Entries.Length; } }
        }

        public SortKey Key;
        public bool Ascending = true;
        public string Filter;
        public bool ShowHidden;
        public bool KeepOrder;      // não ordena: a visão fica na ordem em que os itens chegaram ("Este Computador")

        // Uma ordenação feita fora da thread da interface: captura o _master de agora e a ordem pedida; Run roda em
        // qualquer thread (o arranjo capturado nunca é alterado: cada mudança do _master cria outro); Install, na
        // interface, só aceita se o _master ainda é o mesmo.
        public sealed class SortJob
        {
            internal readonly Entry[] Source;
            public readonly SortKey Key;
            public readonly bool Ascending;
            internal Entry[] Result;

            internal SortJob(Entry[] source, SortKey key, bool ascending)
            {
                Source = source;
                Key = key;
                Ascending = ascending;
            }

            public int Count { get { return Source.Length; } }
            public bool Done { get { return Result != null; } }   // false depois do Run: a ordenação falhou

            public void Run()
            {
                var arr = (Entry[])Source.Clone();
                Array.Sort(arr, Comparer(Key, Ascending));
                Result = arr;
            }
        }

        static readonly Entry[] None = new Entry[0];
        Entry[] _master = None;     // todos os itens, na ordem do carimbo abaixo; nunca alterado no lugar
        SortKey _sortedKey;
        bool _sortedAsc = true, _sortedKeep;
        Entry[] _view = None;       // sem filtro nem oculto a esconder, é o próprio _master

        public int Count { get { return _view.Length; } }
        public int Total { get { return _master.Length; } }
        public Item this[int index] { get { return _view[index].Item; } }

        // folderAsType: resultados de busca. A coluna "Tipo" vira "Pasta" e a chave Type ordena pela pasta do item.
        public static Prepared Prepare(IList<Item> chunk, SortKey key, bool ascending, bool keepOrder, bool folderAsType = false)
        {
            var list = new List<Entry>(chunk == null ? 0 : chunk.Count);
            var exts = new Dictionary<string, string>(StringComparer.Ordinal);   // uma cópia de cada extensão no bloco
            if (chunk != null)
                for (int i = 0; i < chunk.Count; i++)
                {
                    Item it = chunk[i];
                    if (it == null) continue;
                    string name = it.Name ?? "", ext = "";
                    if (folderAsType)
                    {
                        string dir = it.Dir ?? PathUtil.Parent(it.Path ?? "");
                        if (!exts.TryGetValue(dir, out ext)) exts[dir] = ext = Fold(dir);   // uma chave por pasta no bloco
                    }
                    else if (!it.IsDir)
                    {
                        string stem, dotted;
                        PathUtil.SplitExt(name, out stem, out dotted);
                        ext = dotted.TrimStart('.').ToLowerInvariant();
                        string same;
                        if (exts.TryGetValue(ext, out same)) ext = same;
                        else exts[ext] = ext;
                    }
                    string folded = Fold(name);
                    if (string.Equals(folded, name, StringComparison.Ordinal)) folded = name;   // nome já minúsculo e sem acento: o mesmo texto
                    list.Add(new Entry { Item = it, Ext = ext, Key = folded });
                }
            Entry[] arr = list.ToArray();
            if (!keepOrder) Array.Sort(arr, Comparer(key, ascending));
            return new Prepared(arr, key, ascending, keepOrder);
        }

        // Os dois mudam a visão na hora, com o filtro e os ocultos de agora.
        public void Merge(Prepared p)
        {
            MergeMaster(p);
            Rebuild();
        }

        public void Replace(Prepared p)
        {
            _master = None;
            Stamp();
            MergeMaster(p);
            Rebuild();
        }

        // Os de antes: mudam os itens, a visão só no Apply.
        public void SetItems(IList<Item> items)
        {
            _master = None;
            Stamp();
            Add(items);
        }

        public void Add(IList<Item> chunk)
        {
            MergeMaster(Prepare(chunk, Key, Ascending, KeepOrder));
        }

        // Reordena só se a ordem pedida mudou; filtro e ocultos são uma passada linear.
        public void Apply()
        {
            if (!SortedAsAsked())
            {
                Entry[] arr = (Entry[])_master.Clone();
                if (!KeepOrder) Array.Sort(arr, Comparer(Key, Ascending));
                // de KeepOrder para KeepOrder não há o que refazer; de ordenado para KeepOrder a ordem de chegada se perdeu
                _master = arr;
                Stamp();
            }
            Rebuild();
        }

        // A ordem pedida não muda aqui: o modelo segue na ordem de agora até o Install.
        public SortJob StartSort(SortKey key, bool ascending)
        {
            return new SortJob(_master, key, ascending);
        }

        // false: o resultado é velho (os itens mudaram, outra ordenação entrou, ordem de chegada) ou não rodou.
        public bool Install(SortJob job)
        {
            if (job == null || job.Result == null || KeepOrder || !ReferenceEquals(job.Source, _master)) return false;
            Key = job.Key;
            Ascending = job.Ascending;
            _master = job.Result;
            Stamp();
            Rebuild();
            return true;
        }

        // Todos os itens da pasta, com os ocultos e os que o filtro esconde (comparar pastas confere o que mudou).
        public Item[] AllItems()
        {
            Entry[] all = _master;
            var items = new Item[all.Length];
            for (int i = 0; i < all.Length; i++) items[i] = all[i].Item;
            return items;
        }

        public int IndexOf(string name)
        {
            if (name == null) return -1;
            for (int i = 0; i < _view.Length; i++)
                if (string.Equals(_view[i].Item.Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        bool SortedAsAsked()
        {
            if (KeepOrder || _sortedKeep) return KeepOrder == _sortedKeep;
            return _sortedKey == Key && _sortedAsc == Ascending;
        }

        void Stamp()
        {
            _sortedKey = Key;
            _sortedAsc = Ascending;
            _sortedKeep = KeepOrder;
        }

        void MergeMaster(Prepared p)
        {
            if (p == null || p.Entries.Length == 0) return;
            if (_master.Length == 0) Stamp();
            bool sameOrder = p.KeepOrder == _sortedKeep && (p.KeepOrder || (p.Key == _sortedKey && p.Ascending == _sortedAsc));
            if (!sameOrder || !SortedAsAsked())
            {
                // um cabeçalho clicado no meio da listagem: o bloco veio na ordem antiga, ordena tudo desta vez
                var all = new Entry[_master.Length + p.Entries.Length];
                Array.Copy(_master, all, _master.Length);
                Array.Copy(p.Entries, 0, all, _master.Length, p.Entries.Length);
                if (!KeepOrder) Array.Sort(all, Comparer(Key, Ascending));
                _master = all;
                Stamp();
                return;
            }
            Entry[] a = _master, b = p.Entries;
            var r = new Entry[a.Length + b.Length];
            if (_sortedKeep)
            {
                Array.Copy(a, r, a.Length);
                Array.Copy(b, 0, r, a.Length, b.Length);
            }
            else
            {
                Comparison<Entry> cmp = Comparer(_sortedKey, _sortedAsc);
                int i = 0, j = 0, k = 0;
                while (i < a.Length && j < b.Length) r[k++] = cmp(b[j], a[i]) < 0 ? b[j++] : a[i++];
                while (i < a.Length) r[k++] = a[i++];
                while (j < b.Length) r[k++] = b[j++];
            }
            _master = r;
        }

        void Rebuild()
        {
            string needle = string.IsNullOrEmpty(Filter) ? null : Fold(Filter);
            Entry[] all = _master;
            List<Entry> kept = null;
            for (int i = 0; i < all.Length; i++)
            {
                Entry e = all[i];
                bool keep = (ShowHidden || (e.Item.Flags & (ItemFlags.Hidden | ItemFlags.System)) == 0) &&
                    (needle == null || e.Key.IndexOf(needle, StringComparison.Ordinal) >= 0);
                if (keep) { if (kept != null) kept.Add(e); }
                else if (kept == null)
                {
                    kept = new List<Entry>(all.Length);
                    for (int k = 0; k < i; k++) kept.Add(all[k]);
                }
            }
            _view = kept == null ? all : kept.ToArray();
        }

#if DEV
        // Censo (desenvolvimento): quantos objetos de cada estrutura e quanto ocupam, estimado pelo leiaute do .NET x64
        // (cabeçalho de 16 bytes, referências de 8, texto 22 + 2 por caractere, arredondado a 8). Texto compartilhado
        // conta uma vez.
        public string Census()
        {
            var seen = new HashSet<object>(SameRef.Instance);
            long items = 0, entries = _master.Length, names = 0, paths = 0, exts = 0, keys = 0;
            long nameB = 0, pathB = 0, extB = 0, keyB = 0;
            foreach (Entry e in _master)
            {
                if (seen.Add(e.Item)) items++;
                if (e.Item.Name != null && seen.Add(e.Item.Name)) { names++; nameB += StrBytes(e.Item.Name); }
                string p = e.Item.StoredPath;
                if (p != null && seen.Add(p)) { paths++; pathB += StrBytes(p); }
                if (e.Ext != null && seen.Add(e.Ext)) { exts++; extB += StrBytes(e.Ext); }
                if (e.Key != null && seen.Add(e.Key)) { keys++; keyB += StrBytes(e.Key); }
            }
            long itemB = items * Item.Bytes, entryB = entries * 40, arrB = 24 + 8L * _master.Length;
            long viewB = ReferenceEquals(_view, _master) ? 0 : 24 + 8L * _view.Length;
            long total = itemB + entryB + arrB + viewB + nameB + pathB + extB + keyB;
            return "Item " + items + " × " + Item.Bytes + " = " + Kb(itemB) + "; Entry " + entries + " × 40 = " + Kb(entryB) +
                "; _master " + Kb(arrB) + "; _view " + (viewB == 0 ? "o próprio _master" : Kb(viewB)) +
                "; Name " + names + " textos " + Kb(nameB) + "; Path " + paths + " textos " + Kb(pathB) +
                "; Ext " + exts + " textos " + Kb(extB) + "; Key " + keys + " textos " + Kb(keyB) + "; total estimado " + Kb(total);
        }

        static long StrBytes(string s) { return (22 + 2L * s.Length + 7) / 8 * 8; }
        static string Kb(long b) { return (b / 1024) + " KB"; }

        sealed class SameRef : IEqualityComparer<object>
        {
            public static readonly SameRef Instance = new SameRef();
            public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
            public int GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }
#endif

        // A ordem capturada: nada aqui lê os campos do modelo, que a interface pode mudar no meio de uma ordenação.
        static Comparison<Entry> Comparer(SortKey key, bool ascending)
        {
            return delegate(Entry a, Entry b) { return Compare(a, b, key, ascending); };
        }

        static int Compare(Entry a, Entry b, SortKey key, bool ascending)
        {
            if (ReferenceEquals(a, b)) return 0;
            bool da = a.Item.IsDir, db = b.Item.IsDir;
            if (da != db) return da ? -1 : 1;   // pastas sempre primeiro, em qualquer chave e direção
            int c = 0;
            switch (key)
            {
                case SortKey.Name: c = NameCompare(a, b); break;
                case SortKey.Size: c = a.Item.Size.CompareTo(b.Item.Size); break;
                case SortKey.Modified: c = a.Item.ModifiedUtc.CompareTo(b.Item.ModifiedUtc); break;
                case SortKey.Type: c = Natural(a.Ext, b.Ext); break;   // extensão, ou a pasta nos resultados de busca (p2 antes de p10)
            }
            if (!ascending) c = -c;
            if (c != 0 || key == SortKey.Name) return c;
            // desempate pelo nome, sempre crescente
            return NameCompare(a, b);
        }

        // Ordem do Explorer: sem diferenciar caixa nem acento, trechos de dígitos comparados como números.
        // Gerenciada porque a StrCmpLogicalW nativa passou de 300 ms com 100.000 itens. O desempate é pelo nome exato.
        static int NameCompare(Entry a, Entry b)
        {
            int c = Natural(a.Key, b.Key);
            if (c != 0) return c;
            return string.CompareOrdinal(a.Item.Name ?? "", b.Item.Name ?? "");
        }

        static int Natural(string x, string y)
        {
            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                char cx = x[i], cy = y[j];
                if (cx >= '0' && cx <= '9' && cy >= '0' && cy <= '9')
                {
                    int sx = i, sy = j;
                    while (sx < x.Length && x[sx] == '0') sx++;
                    while (sy < y.Length && y[sy] == '0') sy++;
                    int ex = sx, ey = sy;
                    while (ex < x.Length && x[ex] >= '0' && x[ex] <= '9') ex++;
                    while (ey < y.Length && y[ey] >= '0' && y[ey] <= '9') ey++;
                    int lx = ex - sx, ly = ey - sy;
                    if (lx != ly) return lx < ly ? -1 : 1;
                    for (int k = 0; k < lx; k++)
                        if (x[sx + k] != y[sy + k]) return x[sx + k] < y[sy + k] ? -1 : 1;
                    i = ex; j = ey;
                    continue;
                }
                if (cx != cy) return cx < cy ? -1 : 1;
                i++; j++;
            }
            return (x.Length - i).CompareTo(y.Length - j);
        }

        internal static string Fold(string s)
        {
            try
            {
                string d = s.Normalize(NormalizationForm.FormD);
                var sb = new StringBuilder(d.Length);
                foreach (char ch in d)
                    if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
                return sb.ToString().ToLowerInvariant();
            }
            catch (ArgumentException)
            {
                // nome com substituto (surrogate) solto: o NTFS aceita, o Normalize não
                return s.ToLowerInvariant();
            }
        }
    }
}
