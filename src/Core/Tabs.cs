using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PathGrid.Core
{
    // O que se guarda de uma aba para abri-la de novo: a pasta, a ordem da lista, o modo de exibição e o item que tinha o
    // foco.
    public sealed class TabInfo
    {
        public string Path = "";               // "" = Este Computador
        public SortKey Key = SortKey.Name;
        public bool Ascending = true;
        public string Focus;                   // caminho do item em foco; null = nenhum
        public ViewMode View = ViewMode.Details;   // detalhes, ícones médios ou ícones grandes

        public TabInfo Clone()
        {
            return new TabInfo { Path = Path, Key = Key, Ascending = Ascending, Focus = Focus, View = View };
        }
    }

    // As regras das abas que não dependem da tela: o título, a forma gravada nas configurações e as contas da faixa
    // (largura de cada aba, rolagem, a aba sob o cursor e para onde vai a que está sendo arrastada).
    public static class TabRules
    {
        public const string TextComputer = "Este Computador";
        public const string TextSearchPrefix = "Busca: ";
        public const string TextMenuNew = "Nova aba (Ctrl+T)";
        public const string TextMenuDuplicate = "Duplicar aba";
        public const string TextMenuClose = "Fechar aba (Ctrl+W)";
        public const string TextMenuCloseOthers = "Fechar as outras abas";
        public const string TextMenuReopen = "Reabrir aba fechada (Ctrl+Shift+T)";
        public const string TextTipNew = "Nova aba (Ctrl+T)";
        public const string TextTipClose = "Fechar aba (Ctrl+W)";
        public const string TextLastTab = "Esta é a única aba do painel: ela não fecha.";
        public const string TextNothingToReopen = "Nenhuma aba fechada para reabrir neste painel.";
        public const string TextCompareOtherTab = "A comparação é de outras abas: volte a elas para selecionar os diferentes.";
        public const string TextCompareTabClosed = "Comparação encerrada: uma das abas comparadas foi fechada.";

        public const string TextLastTabStays = "Esta é a única aba do painel: ela não sai dele. Abra outra aba antes (Ctrl+T).";
        public const string TextMovedToOther = "A aba foi para o outro painel.";

        public static string TextTooMany { get { return "Este painel já tem " + Tuning.TabsMax + " abas: feche uma antes de abrir outra."; } }

        // O que a aba mostra: o nome da pasta (a unidade, na raiz; o rótulo da lista de aparelhos; "Este Computador").
        // search: a aba mostra resultados de uma busca feita a partir dessa pasta.
        public static string Title(string path, bool search)
        {
            string t;
            if (string.IsNullOrEmpty(path)) t = TextComputer;
            else if (DevicePath.IsRoot(path)) t = DevicePath.RootLabel;
            else
            {
                t = PathUtil.Name(path);
                if (t.Length > 1) t = t.TrimEnd('\\');   // "C:\" aparece como "C:"
                if (t.Length == 0) t = path;
            }
            return search ? TextSearchPrefix + t : t;
        }

        // A dica da aba: o caminho inteiro.
        public static string Tip(string path)
        {
            return string.IsNullOrEmpty(path) ? TextComputer : path;
        }

        // null: pode abrir mais uma. Senão, o porquê.
        public static string CheckNew(int count)
        {
            return count >= Tuning.TabsMax ? TextTooMany : null;
        }

        // ------------------------------------------------------------ configurações

        // Uma aba numa linha: "<ordem><sentido>[<modo>]|<pasta>|<foco>". A ordem é N, S, M ou T (nome, tamanho, data, tipo),
        // o sentido + ou - e o modo G ou M (ícones grandes ou médios; sem a letra, detalhes: é a forma das versões sem
        // miniaturas). A pasta e o foco levam % e | trocados por %25 e %7C; sem foco, a linha termina na pasta.
        public static string Encode(TabInfo t)
        {
            if (t == null) return null;
            var sb = new StringBuilder();
            sb.Append(KeyChar(t.Key)).Append(t.Ascending ? '+' : '-');
            if (t.View != ViewMode.Details) sb.Append(ViewRules.Letter(t.View));
            sb.Append('|').Append(Escape(t.Path ?? ""));
            if (t.Focus != null) sb.Append('|').Append(Escape(t.Focus));
            return sb.ToString();
        }

        // null: a linha não é de uma aba (arquivo mexido à mão, versão futura).
        public static TabInfo Decode(string s)
        {
            if (s == null) return null;
            string[] parts = s.Split('|');
            if (parts.Length < 2 || parts.Length > 3 || parts[0].Length < 2 || parts[0].Length > 3) return null;
            ViewMode view = ViewMode.Details;
            if (parts[0].Length == 3 && (!ViewRules.FromLetter(parts[0][2], out view) || view == ViewMode.Details)) return null;
            SortKey key;
            if (!KeyOf(parts[0][0], out key)) return null;
            char dir = parts[0][1];
            if (dir != '+' && dir != '-') return null;
            string path = Unescape(parts[1]);
            if (path == null) return null;
            string focus = null;
            if (parts.Length == 3)
            {
                focus = Unescape(parts[2]);
                if (focus == null) return null;
            }
            return new TabInfo { Path = path, Key = key, Ascending = dir == '+', Focus = focus, View = view };
        }

        public static List<string> EncodeAll(IList<TabInfo> tabs)
        {
            var list = new List<string>();
            if (tabs != null)
                foreach (TabInfo t in tabs)
                    if (t != null) list.Add(Encode(t));
            return list;
        }

        // As linhas que não são abas ficam de fora; acima de max, as últimas ficam de fora.
        public static List<TabInfo> DecodeAll(IList<string> saved, int max)
        {
            var list = new List<TabInfo>();
            if (saved == null) return list;
            foreach (string s in saved)
            {
                if (list.Count >= max) break;
                TabInfo t = Decode(s);
                if (t != null) list.Add(t);
            }
            return list;
        }

        // A aba que estava na frente, como foi gravada; fora da lista (ou ilegível), a primeira.
        public static int ParseActive(string s, int count)
        {
            int i;
            if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return 0;
            return i >= 0 && i < count ? i : 0;
        }

        static char KeyChar(SortKey k)
        {
            switch (k)
            {
                case SortKey.Size: return 'S';
                case SortKey.Modified: return 'M';
                case SortKey.Type: return 'T';
                default: return 'N';
            }
        }

        static bool KeyOf(char c, out SortKey k)
        {
            k = SortKey.Name;
            switch (c)
            {
                case 'N': return true;
                case 'S': k = SortKey.Size; return true;
                case 'M': k = SortKey.Modified; return true;
                case 'T': k = SortKey.Type; return true;
            }
            return false;
        }

        static string Escape(string s)
        {
            return s.Replace("%", "%25").Replace("|", "%7C");
        }

        // null: um % que não é %25 nem %7C.
        static string Unescape(string s)
        {
            if (s.IndexOf('%') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '%') { sb.Append(s[i]); continue; }
                if (string.CompareOrdinal(s, i, "%25", 0, 3) == 0) sb.Append('%');
                else if (string.CompareOrdinal(s, i, "%7C", 0, 3) == 0) sb.Append('|');
                else return null;
                i += 2;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------ a faixa (medidas em pixels, já na escala da tela)

        // A largura de cada aba: todas iguais, dividindo o espaço, entre min e max. Com abas demais para o espaço elas
        // ficam em min e a faixa rola.
        public static int TabWidth(int count, int avail, int min, int max)
        {
            if (count <= 0) return max;
            if (min < 1) min = 1;
            if (max < min) max = min;
            int w = avail / count;
            return w < min ? min : w > max ? max : w;
        }

        // A rolagem da faixa (pixels escondidos à esquerda) para a aba active aparecer inteira, mexendo o mínimo em scroll;
        // nunca deixa espaço vazio depois da última aba se há abas escondidas antes.
        public static int Scroll(int count, int width, int avail, int active, int scroll)
        {
            int most = Math.Max(0, count * width - Math.Max(0, avail));
            if (scroll > most) scroll = most;
            if (scroll < 0) scroll = 0;
            if (active < 0 || active >= count) return scroll;
            int left = active * width, right = left + width;
            if (left < scroll) scroll = left;
            else if (right > scroll + avail) scroll = Math.Max(0, right - avail);
            return scroll > most ? most : scroll;
        }

        // A aba sob x (coordenada da faixa), ou -1.
        public static int IndexAt(int x, int scroll, int width, int count)
        {
            if (width <= 0 || count <= 0) return -1;
            int at = x + scroll;
            if (at < 0) return -1;
            int i = at / width;
            return i < count ? i : -1;
        }

        // Arrastando uma aba para a faixa do outro painel: o lugar em que ela entra (0 a count). Com a faixa de lá
        // escondida (uma aba só), entra no fim. O meio de cada aba decide entre antes e depois dela.
        public static int CrossDropIndex(int x, int scroll, int width, int count, bool stripVisible)
        {
            if (!stripVisible || width <= 0 || count <= 0) return count < 0 ? 0 : count;
            int at = x + scroll + width / 2;
            if (at < 0) return 0;
            int i = at / width;
            return i > count ? count : i;
        }

        // null: a aba pode ir para o outro painel. A única aba do painel não sai dele, e o outro tem limite.
        public static string CheckMoveToOther(int sourceCount, int targetCount)
        {
            if (sourceCount < 2) return TextLastTabStays;
            return CheckNew(targetCount);
        }

        // Arrastando arquivos, parado sobre a aba hover há elapsedMs: ela vem para a frente? (como num navegador)
        public static bool HoverSwitches(int hover, int active, int elapsedMs)
        {
            return hover >= 0 && hover != active && elapsedMs >= Tuning.TabHoverSwitchMs;
        }

        // Dá para soltar arquivos sobre a aba? Não em resultados de busca (não são uma pasta), nem em Este Computador,
        // nem com a aba ainda indo para outra pasta.
        public static bool CanDropOn(string path, bool search, bool navigating)
        {
            return !search && !navigating && !string.IsNullOrEmpty(path);
        }

        // Arrastando a aba from com o cursor em x: o lugar para onde ela vai. Só troca com a vizinha quando o cursor passa
        // do meio dela, para a troca não desfazer a si mesma no movimento seguinte.
        public static int DragTarget(int x, int scroll, int width, int count, int from)
        {
            if (width <= 0 || count <= 0 || from < 0 || from >= count) return from;
            int at = x + scroll;
            int to = from;
            while (to + 1 < count && at >= (to + 1) * width + width / 2) to++;
            while (to > 0 && at < (to - 1) * width + width / 2) to--;
            return to;
        }
    }

    // As abas abertas de um painel, na ordem da faixa, e qual está na frente. Sempre há pelo menos uma depois da primeira
    // entrar: a última nunca fecha. Só a thread da interface usa; sem trava.
    public sealed class TabList<T> where T : class
    {
        readonly List<T> _items = new List<T>();
        int _active = -1;

        public int Count { get { return _items.Count; } }
        public T this[int i] { get { return _items[i]; } }
        public int Active { get { return _active; } }
        public T Current { get { return _active >= 0 ? _items[_active] : null; } }
        public bool CanClose { get { return _items.Count > 1; } }
        public int IndexOf(T item) { return _items.IndexOf(item); }

        // Põe item no lugar at (fora da faixa: no fim) e devolve onde ficou. activate: ele passa a ser o da frente;
        // senão o da frente continua sendo o mesmo. O primeiro a entrar é sempre o da frente.
        public int Insert(T item, int at, bool activate)
        {
            if (item == null) throw new ArgumentNullException("item");
            if (at < 0 || at > _items.Count) at = _items.Count;
            _items.Insert(at, item);
            if (activate || _active < 0) _active = at;
            else if (at <= _active) _active++;
            return at;
        }

        // Uma aba nova entra logo depois da que está na frente e passa a ser a da frente.
        public int InsertAfterActive(T item)
        {
            return Insert(item, _active + 1, true);
        }

        // Troca tudo de uma vez (as abas salvas, ao abrir o programa).
        public void Reset(IList<T> items, int active)
        {
            if (items == null || items.Count == 0) throw new ArgumentException("Pelo menos uma aba.", "items");
            _items.Clear();
            _items.AddRange(items);
            _active = active >= 0 && active < _items.Count ? active : 0;
        }

        // Fecha a aba index e a devolve; null se é a única (ou index não existe). Fechando a da frente, a seguinte toma
        // o lugar dela; se era a última da faixa, a anterior.
        public T Close(int index)
        {
            if (!CanClose || index < 0 || index >= _items.Count) return null;
            T closed = _items[index];
            _items.RemoveAt(index);
            if (index < _active) _active--;
            else if (index == _active && _active >= _items.Count) _active = _items.Count - 1;
            return closed;
        }

        // Fecha todas menos keep, que passa a ser a da frente. Devolve as fechadas, na ordem da faixa.
        public List<T> CloseOthers(int keep)
        {
            var closed = new List<T>();
            if (keep < 0 || keep >= _items.Count) return closed;
            T kept = _items[keep];
            foreach (T t in _items)
                if (!ReferenceEquals(t, kept)) closed.Add(t);
            _items.Clear();
            _items.Add(kept);
            _active = 0;
            return closed;
        }

        // Leva a aba from para o lugar to; a da frente continua sendo a mesma aba. false: nada mudou.
        public bool Move(int from, int to)
        {
            if (from < 0 || from >= _items.Count || to < 0 || to >= _items.Count || from == to) return false;
            T current = Current;
            T moved = _items[from];
            _items.RemoveAt(from);
            _items.Insert(to, moved);
            _active = _items.IndexOf(current);
            return true;
        }

        // false: index não existe ou já é a da frente.
        public bool Select(int index)
        {
            if (index < 0 || index >= _items.Count || index == _active) return false;
            _active = index;
            return true;
        }

        // A aba seguinte (step 1) ou a anterior (step -1), dando a volta. Com uma aba só, ela mesma.
        public int Neighbor(int step)
        {
            int n = _items.Count;
            if (n == 0) return -1;
            return ((_active + step) % n + n) % n;
        }
    }

    // As abas fechadas de um painel, para reabrir a última (Ctrl+Shift+T): pilha limitada, as mais velhas saem.
    public sealed class ClosedTabs<T> where T : class
    {
        struct Entry
        {
            public T Tab;
            public int Index;
        }

        readonly int _max;
        readonly List<Entry> _list = new List<Entry>();

        public ClosedTabs(int max)
        {
            _max = Math.Max(1, max);
        }

        public int Count { get { return _list.Count; } }

        // index: o lugar que a aba ocupava na faixa. Devolve a que saiu por causa do limite (para quem chama descartar), ou null.
        public T Push(T tab, int index)
        {
            if (tab == null) throw new ArgumentNullException("tab");
            _list.Add(new Entry { Tab = tab, Index = index });
            if (_list.Count <= _max) return null;
            T dropped = _list[0].Tab;
            _list.RemoveAt(0);
            return dropped;
        }

        // A última fechada e o lugar que ela ocupava; null se não há nenhuma.
        public T Pop(out int index)
        {
            index = -1;
            if (_list.Count == 0) return null;
            Entry e = _list[_list.Count - 1];
            _list.RemoveAt(_list.Count - 1);
            index = e.Index;
            return e.Tab;
        }
    }
}
