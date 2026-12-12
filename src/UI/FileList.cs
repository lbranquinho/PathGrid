using PathGrid.Core;
using PathGrid.Shell;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using SortKey = PathGrid.Core.SortKey;

namespace PathGrid.UI
{
    // A lista de arquivos de um painel: ListView virtual desenhado à mão. Mostra o que Model tinha no último Reload().
    public sealed partial class FileList : ListView, IThemed
    {
        public event Action<Item> ItemActivated;
        public event Action<SortKey, bool> SortChanged;
        public event Action Scrolled;   // depois de rolar pela barra ou pela roda do mouse
        // Botão direito, tecla Menu ou Shift+F10, com a seleção já acertada (vazia = o fundo da pasta). Ponto na tela.
        public event Action<Point> MenuRequested;

        // "Este Computador": devolve a unidade ou o lugar por trás de um item, ou null para um item comum.
        public Func<Item, RootEntry> RootInfo
        {
            get { return _rootInfo; }
            set
            {
                _rootInfo = value;
                ApplyView();   // "Este Computador" fica sempre em detalhes; saindo dele, volta o modo da aba
                if (Columns.Count > 1) Columns[ColSize].Width = Theme.S(value != null ? 190 : 100);
                FitColumns();
                Invalidate();
            }
        }

        public ListModel Model { get { return _model; } }

        // Comparar pastas: a marca de cada linha (igual, diferente, só aqui...), escrita no fim da coluna do nome. mark
        // devolve null para a linha sem marca; mark null tira todas. left: este lado é o esquerdo da comparação.
        internal void SetCompare(Func<Item, CompareRow> mark, bool left)
        {
            _compareMark = mark;
            _compareLeft = left;
            Invalidate();
        }

        // Resultados de busca: a pasta de onde a busca partiu (null fora dela). A coluna "Tipo" vira "Pasta" e mostra onde
        // cada item está; e, como dois resultados podem ter o mesmo nome, seleção, foco e rolagem acompanham o próprio
        // item, não o nome dele.
        internal string SearchBase
        {
            get { return _searchBase; }
            set
            {
                if (_searchBase == value) return;
                bool was = _searchBase != null, now = value != null;
                _searchBase = value;
                if (was != now && Columns.Count > ColType)
                {
                    Columns[ColType].Text = now ? SearchRules.TextColumnFolder : "Tipo";
                    // o nome encolhe antes de a coluna crescer: as colunas nunca passam da largura da lista, nem por um
                    // instante (o controle criaria a barra horizontal)
                    int width = Theme.S(now ? 240 : 130), grow = width - Columns[ColType].Width;
                    _fitting = true;
                    try
                    {
                        if (grow > 0) Columns[ColName].Width = Math.Max(Theme.S(160), Columns[ColName].Width - grow);
                        Columns[ColType].Width = width;
                    }
                    finally { _fitting = false; }
                    FitColumns();
                }
                Invalidate();
                InvalidateHeader();
            }
        }

        string _searchBase;

        // O que identifica uma linha de uma lista para a seguinte: o nome numa pasta, o próprio item nos resultados.
        object RowKey(Item it)
        {
            return _searchBase != null ? (object)it : (it.Name ?? "");
        }

        sealed class RowKeys : IEqualityComparer<object>
        {
            public static readonly RowKeys Instance = new RowKeys();

            public new bool Equals(object a, object b)
            {
                var x = a as string;
                var y = b as string;
                if (x != null || y != null) return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
                return ReferenceEquals(a, b);
            }

            public int GetHashCode(object o)
            {
                var x = o as string;
                return x != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(x) : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
            }
        }

        Func<Item, CompareRow> _compareMark;
        bool _compareLeft;
        static readonly Dictionary<string, int> MarkWidths = new Dictionary<string, int>(StringComparer.Ordinal);

        const int ColName = 0, ColSize = 1, ColDate = 2, ColType = 3;
        static readonly string[] BlankRow = { "", "", "", "" };
        const string GlyphCloud = "\uE753", GlyphUp = "\uE70E", GlyphDown = "\uE70D";

        readonly ListModel _model = new ListModel();
        Item[] _shown = new Item[0];   // o que a lista mostra; os índices do controle valem para isto
        int _listVersion;              // sobe a cada troca de _shown

        // Muda toda vez que a lista mostrada é trocada: quem percorre as linhas em fatias confere antes de continuar.
        public int ListVersion { get { return _listVersion; } }
        Func<Item, RootEntry> _rootInfo;
        bool _fitting;

        public FileList()
        {
            View = View.Details;
            VirtualMode = true;
            OwnerDraw = true;
            FullRowSelect = true;
            HideSelection = false;
            MultiSelect = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Clickable;
            DoubleBuffered = true;
            Font = Theme.F(9.5f);
            BackColor = CardNow;
            ForeColor = Theme.P.Text;
            // a altura da linha vem da lista de imagens; os ícones são desenhados à parte
            SmallImageList = new ImageList { ImageSize = new Size(1, Theme.S(26)) };
            Columns.Add("Nome", Theme.S(300));
            Columns.Add("Tamanho", Theme.S(100), HorizontalAlignment.Right);
            Columns.Add("Data de modificação", Theme.S(140));
            Columns.Add("Tipo", Theme.S(130));
            Icons.Loaded += OnIconLoaded;
            Icons.ExtensionLoaded += OnExtensionIconLoaded;
            ThumbShell.TypeIconLoaded += OnExtensionIconLoaded;   // o ícone grande de um tipo, nos modos com ícones
        }

        // ------------------------------------------------------------ API

        // Depois de Model.Apply(): mostra a visão nova, mantendo seleção, foco e rolagem dos itens que continuam nela.
        public void Reload()
        {
            UiTrace.Begin("Reload");
            try { ReloadNow(); }
            finally { UiTrace.End(); }
        }

        void ReloadNow()
        {
            Item[] old = _shown;
            _dropRow = -1;   // o índice valia para a lista anterior; o próximo DragOver marca de novo
            int n = _model.Count;
            var now = new Item[n];
            for (int i = 0; i < n; i++) now[i] = _model[i];

            if (!IsHandleCreated)
            {
                _shown = now;
                _listVersion++;
                VirtualListSize = n;
                return;
            }

            // a mesma ordem, só com linhas entrando e saindo (a releitura pelo vigia): o controle desloca seleção e foco
            // (com uma marcação em fatias a caminho o controle ainda não tem a seleção toda: segue pelos nomes)
            if (!_tiles && _searchBase == null && _marking == null && old.Length > 0 && Send(LVM_GETITEMCOUNT, 0, 0) == old.Length)
            {
                UiTrace.Begin("comparar com a anterior");
                List<RowEdits.Op> ops = RowEdits.Compute(old, now, NameOf, Tuning.RowEditMax);
                UiTrace.End();
                if (ops != null)
                {
                    if (ShiftRows(old, now, ops)) return;
                    old = _shown;   // o controle não fez tudo: segue pelos nomes, a partir do que ele mostra
                }
            }

            UiTrace.Begin("seleção antiga");
            // "nomes" aqui são as chaves das linhas (RowKey): o nome numa pasta, o próprio item nos resultados de busca
            object focusName = null, topName = null;
            HashSet<object> selNames = null;
            RowKeys same = RowKeys.Instance;
            int oldTop = TopIndex();
            if (old.Length > 0)
            {
                int f = Next(-1, LVNI_FOCUSED);
                if (f >= 0 && f < old.Length) focusName = RowKey(old[f]);
                if (oldTop >= 0 && oldTop < old.Length) topName = RowKey(old[oldTop]);
                int count = SelectedCount;
                if (count > 0)
                {
                    // seleção de qualquer tamanho, pelos nomes; tudo selecionado sai da lista antiga sem perguntar ao controle
                    selNames = new HashSet<object>(same);
                    if (count == old.Length)
                        foreach (Item it in old) selNames.Add(RowKey(it));
                    else if (_marking != null)
                        foreach (Item it in SelectedItemsList) selNames.Add(RowKey(it));
                    else
                        for (int i = Next(-1, LVNI_SELECTED); i >= 0 && i < old.Length; i = Next(i, LVNI_SELECTED))
                            selNames.Add(RowKey(old[i]));
                }
            }
            DropMarking();   // a seleção vai ser refeita do zero, pelos nomes

            UiTrace.End();
            UiTrace.Begin("casar nomes");
            int focus = -1, top = -1, kept = 0;
            if (focusName != null || topName != null || selNames != null)
            {
                for (int i = 0; i < n; i++)
                {
                    object name = RowKey(now[i]);
                    if (focus < 0 && focusName != null && same.Equals(name, focusName)) focus = i;
                    if (top < 0 && topName != null && same.Equals(name, topName)) top = i;
                    if (selNames != null && selNames.Contains(name)) kept++;
                }
            }
            bool allSelected = n > 0 && kept == n;   // uma mensagem só
            UiTrace.End();

            BeginUpdate();
            try
            {
                UiTrace.Begin("tamanho da lista");
                SetState(-1, 0, LVIS_SELECTED | LVIS_FOCUSED);
                _shown = now;
                _listVersion++;
                if (VirtualListSize != n) VirtualListSize = n;
                UiTrace.End();
                if (n > 0)
                {
                    UiTrace.Begin("seleção (" + kept + " de " + n + ")");
                    // cada linha marcada custa uma mensagem ao controle (~26 µs): marca o lado menor, em fatias (MarkRows)
                    _bulk = true;
                    try
                    {
                        if (allSelected) SetState(-1, LVIS_SELECTED, LVIS_SELECTED);
                        else if (kept > 0)
                        {
                            bool most = kept > n / 2;
                            if (most) SetState(-1, LVIS_SELECTED, LVIS_SELECTED);
                            var rows = new List<int>(most ? n - kept : kept);
                            for (int i = 0; i < n; i++)
                                if (selNames.Contains(RowKey(now[i])) != most) rows.Add(i);
                            MarkRows(rows, !most);
                        }
                    }
                    finally { _bulk = false; }
                    UiTrace.End();
                    UiTrace.Begin("foco e rolagem");
                    if (focus >= 0)
                    {
                        SetState(focus, LVIS_FOCUSED, LVIS_FOCUSED);
                        Send(LVM_SETSELECTIONMARK, 0, focus);
                    }
                    ScrollToTop(top >= 0 ? top : Math.Min(Math.Max(oldTop, 0), n - 1));
                    UiTrace.End();
                }
            }
            finally
            {
                UiTrace.Begin("EndUpdate");
                EndUpdateNoPaint();
                UiTrace.End();
            }
            TileLabelCheck();
            OnSelectedIndexChanged(EventArgs.Empty);   // os avisos linha a linha foram calados: um só, com a seleção pronta
            FitColumns();
            Invalidate();
            InvalidateHeader();
        }

        // Ao religar o desenho o controle do Windows pinta a lista na hora, dentro da chamada, e logo depois quem chamou
        // invalida tudo de novo (colunas, cabeçalho): duas pinturas por entrega, a primeira presa dentro dela (25 a 40 ms na
        // abertura). Aqui a pintura de dentro só dá a área por pintada; a que vale é a do Invalidate que vem em seguida,
        // feita quando a interface estiver livre.
        bool _holdPaint;

        void EndUpdateNoPaint()
        {
            _holdPaint = true;
            try { EndUpdate(); }
            finally { _holdPaint = false; }
        }

        [DllImport("user32.dll")] static extern bool ValidateRect(IntPtr h, IntPtr rect);

        static readonly Func<Item, string> NameOf = delegate(Item it) { return it.Name; };

        // Insere e apaga linhas no controle: as que ficam guardam seleção e foco, sem uma mensagem por linha marcada.
        // false: o controle não fez uma das operações (a contagem dele não bateu); _shown fica com o que ele mostra, e
        // quem chama segue pelos nomes.
        bool ShiftRows(Item[] old, Item[] now, List<RowEdits.Op> ops)
        {
            int oldTop = TopIndex();
            BeginUpdate();
            try
            {
                UiTrace.Begin("linhas entram e saem (" + ops.Count + ")");
                try
                {
                    var row = new LVITEM();
                    int expect = old.Length;
                    for (int k = 0; k < ops.Count; k++)
                    {
                        RowEdits.Op op = ops[k];
                        if (op.Insert)
                        {
                            row.iItem = op.Row;
                            SendMessage(Handle, LVM_INSERTITEMW, IntPtr.Zero, ref row);
                            expect++;
                        }
                        else
                        {
                            Send(LVM_DELETEITEM, op.Row, 0);
                            expect--;
                        }
                        int count = Send(LVM_GETITEMCOUNT, 0, 0);
                        if (count != expect)
                        {
                            string line = "deslocar linhas: o controle ficou com " + count + " de " + expect + "; segue pelos nomes";
                            Starter.Serial.Run(delegate { Log.Info("Lista", line); });
                            // a que falhou não entrou na contagem: o controle mostra a lista com as anteriores feitas
                            int done = count == expect - (op.Insert ? 1 : -1) ? k : -1;
                            _listVersion++;
                            if (done >= 0) _shown = RowEdits.Partial(old, now, ops, done).ToArray();
                            else
                            {
                                // nem isso: sem lista certa, a seleção começa de novo
                                _shown = new Item[0];
                                VirtualListSize = 0;
                            }
                            return false;
                        }
                    }
                    _shown = now;
                    _listVersion++;
                    if (VirtualListSize != now.Length) VirtualListSize = now.Length;
                }
                finally { UiTrace.End(); }
                if (ops.Count > 0 && oldTop >= 0 && now.Length > 0) ScrollToTop(Math.Min(RowEdits.MapRow(ops, oldTop), now.Length - 1));
            }
            finally
            {
                EndUpdateNoPaint();
            }
            OnSelectedIndexChanged(EventArgs.Empty);   // a lista mudou: quem mostra a seleção (linha de estado) refaz a conta
            FitColumns();
            Invalidate();
            InvalidateHeader();
            return true;
        }

        public IList<Item> SelectedItemsList
        {
            get
            {
                var list = new List<Item>();
                if (!IsHandleCreated) return list;
                int count = SelectedCount;
                if (count <= 0) return list;
                if (count == _shown.Length) { list.AddRange(_shown); return list; }
                Marking k = _marking;
                if (k == null)
                {
                    for (int i = Next(-1, LVNI_SELECTED); i >= 0 && i < _shown.Length; i = Next(i, LVNI_SELECTED))
                        list.Add(_shown[i]);
                    return list;
                }
                // marcação em fatias a caminho: a linha que ainda vai mudar vale pelo destino; as outras, pelo controle
                int sel = Next(-1, LVNI_SELECTED);
                for (int i = 0; i < _shown.Length; i++)
                {
                    bool on = sel == i;
                    if (on) sel = Next(i, LVNI_SELECTED);
                    if (k.Mask[i]) on = k.Select;
                    if (on) list.Add(_shown[i]);
                }
                return list;
            }
        }

        // Quantos estão selecionados, sem percorrer a lista (com a marcação em fatias a caminho, já como vai ficar).
        public int SelectedCount
        {
            get
            {
                if (!IsHandleCreated) return 0;
                int count = Send(LVM_GETSELECTEDCOUNT, 0, 0);
                Marking k = _marking;
                // cada linha que falta muda de estado: MarkRows só recebe as que estão do outro lado
                if (k != null) count += k.Select ? k.Rows.Count - k.Next : k.Next - k.Rows.Count;
                return count;
            }
        }

        // Soma os tamanhos dos arquivos selecionados a partir da linha row, por no máximo budgetMs; devolve false se parou
        // antes do fim (row diz onde continuar). Para a linha de estado não prender a interface com seleções enormes.
        public bool SumSelected(ref int row, ref long size, ref bool files, int budgetMs)
        {
            if (!IsHandleCreated) { row = _shown.Length; return true; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int n = _shown.Length;
            while (row < n)
            {
                if (RowSelected(row))
                {
                    Item it = _shown[row];
                    if (!it.IsDir) { size += Math.Max(0, it.Size); files = true; }
                }
                row++;
                if ((row & 63) == 0 && clock.ElapsedMilliseconds >= budgetMs) return row >= n;
            }
            return true;
        }

        public Item FocusedItemOrNull
        {
            get
            {
                if (!IsHandleCreated) return null;
                int i = Next(-1, LVNI_FOCUSED);
                return i >= 0 && i < _shown.Length ? _shown[i] : null;
            }
        }

        // Onde o nome do item é escrito, em coordenadas da lista (a edição no lugar fica por cima). Vazio se o item não está
        // na lista mostrada.
        public Rectangle NameTextBounds(string name)
        {
            if (!IsHandleCreated || name == null || Columns.Count == 0) return Rectangle.Empty;
            for (int i = 0; i < _shown.Length; i++)
            {
                if (!string.Equals(_shown[i].Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (_tiles) return TileNameBounds(i);
                Rectangle row = GetItemRect(i);
                int x = row.X + Theme.S(32);   // o mesmo recuo de DrawName: margem, ícone e espaço
                return new Rectangle(x, row.Y, Math.Max(0, row.X + Columns[ColName].Width - Theme.S(6) - x), row.Height);
            }
            return Rectangle.Empty;
        }

        // Onde as linhas começam: a altura do cabeçalho das colunas, em coordenadas da lista.
        public int HeaderBottom
        {
            get
            {
                if (!IsHandleCreated || _tiles) return 0;   // nos modos com ícones não há cabeçalho
                RECT hr;
                IntPtr header = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                return header != IntPtr.Zero && IsWindowVisible(header) && GetWindowRect(header, out hr) ? hr.Bottom - hr.Top : 0;
            }
        }

        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);

        // O item sob um ponto em coordenadas da lista (qualquer coluna), ou null. index: a linha, ou -1.
        public Item ItemAt(Point client, out int index)
        {
            index = -1;
            if (!IsHandleCreated || client.Y < HeaderBottom) return null;
            int i;
            if (_tiles) i = TileAt(client);
            else
            {
                var hit = new LVHITTESTINFO { x = client.X, y = client.Y };
                i = (int)(long)SendMessage(Handle, LVM_SUBITEMHITTEST, IntPtr.Zero, ref hit);
            }
            if (i < 0 || i >= _shown.Length) return null;
            index = i;
            return _shown[i];
        }

        // A linha de pasta destacada como destino de um arrastar; -1 = nenhuma.
        public int DropRow
        {
            get { return _dropRow; }
            set
            {
                if (value == _dropRow) return;
                InvalidateRow(_dropRow);
                _dropRow = value;
                InvalidateRow(_dropRow);
            }
        }

        int _dropRow = -1;

        void InvalidateRow(int i)
        {
            if (IsHandleCreated && i >= 0 && i < _shown.Length) Invalidate(GetItemRect(i));
        }

        public void SelectByName(string name)
        {
            if (!IsHandleCreated || name == null) return;
            int idx = -1;
            for (int i = 0; i < _shown.Length; i++)
                if (string.Equals(_shown[i].Name, name, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            if (idx < 0) return;
            DropMarking();
            SetState(-1, 0, LVIS_SELECTED);
            FocusOn(idx, true);
        }

        // Só o foco (e a rolagem até ele), sem mexer na seleção: uma aba reaberta volta ao item em que se estava.
        public void FocusByName(string name)
        {
            if (!IsHandleCreated || name == null) return;
            for (int i = 0; i < _shown.Length; i++)
                if (string.Equals(_shown[i].Name, name, StringComparison.OrdinalIgnoreCase)) { FocusOn(i, false); return; }
        }

        // Curingas * e ?, sem diferenciar caixa. A seleção passa a ser exatamente o que casa.
        public void SelectMatching(string pattern)
        {
            if (!IsHandleCreated) return;
            DropMarking();
            SetState(-1, 0, LVIS_SELECTED);
            if (string.IsNullOrEmpty(pattern)) return;
            var re = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
            var hits = new List<int>();
            for (int i = 0; i < _shown.Length; i++)
                if (re.IsMatch(_shown[i].Name ?? "")) hits.Add(i);
            SelectRows(hits);
        }

        // A seleção passa a ser exatamente os itens com estes nomes (o conjunto diz se diferencia maiúsculas).
        public void SelectNames(ICollection<string> names)
        {
            if (!IsHandleCreated) return;
            DropMarking();
            SetState(-1, 0, LVIS_SELECTED);
            if (names == null || names.Count == 0) return;
            var hits = new List<int>();
            for (int i = 0; i < _shown.Length; i++)
                if (names.Contains(_shown[i].Name ?? "")) hits.Add(i);
            SelectRows(hits);
        }

        // hits: em ordem crescente, com a seleção já vazia.
        void SelectRows(List<int> hits)
        {
            if (hits.Count == 0) return;
            _bulk = true;
            try
            {
                if (hits.Count == _shown.Length) SetState(-1, LVIS_SELECTED, LVIS_SELECTED);
                else if (hits.Count > _shown.Length / 2)
                {
                    // marca o lado menor: tudo numa mensagem, depois desmarca o que não casa
                    SetState(-1, LVIS_SELECTED, LVIS_SELECTED);
                    var rest = new List<int>(_shown.Length - hits.Count);
                    int h = 0;
                    for (int i = 0; i < _shown.Length; i++)
                        if (h < hits.Count && hits[h] == i) h++;
                        else rest.Add(i);
                    MarkRows(rest, false);
                }
                else MarkRows(hits, true);
            }
            finally { _bulk = false; }
            Invalidate();
            OnSelectedIndexChanged(EventArgs.Empty);   // um aviso só, no lugar de um por linha
            FocusOn(hits[0], false);
        }

        // Uma mensagem só, para qualquer quantidade de itens.
        public void SelectAll()
        {
            DropMarking();
            if (IsHandleCreated && _shown.Length > 0) SetState(-1, LVIS_SELECTED, LVIS_SELECTED);
        }

        // ------------------------------------------------------------ marcação em fatias

        // Marcar uma linha custa uns 26 µs dentro do controle do Windows, e milhares delas prendiam a interface por
        // centenas de ms. Aqui as primeiras são marcadas na hora e o resto em fatias de Tuning.MarkSliceMs, uma a cada
        // batida de um Timer (que só roda quando não há tecla, clique nem pintura à espera). Enquanto isso a seleção já
        // vale como vai ficar: o desenho (RowSelected) e quem lê a seleção (SelectedItemsList, SelectedCount) consultam
        // Mask para as linhas que faltam. O que mexe na seleção do controle por conta própria (teclado e mouse na lista)
        // termina a marcação antes (FinishMarking); o que refaz a seleção inteira a abandona (DropMarking).
        sealed class Marking
        {
            public List<int> Rows;                     // linhas a levar para Select; todas estão do outro lado
            public int Next;                           // a primeira que falta
            public bool Select;
            public System.Collections.BitArray Mask;   // true: a linha ainda falta
        }

        Marking _marking;
        Timer _markTimer;

        internal bool MarkingPending { get { return _marking != null; } }

        // rows: em ordem crescente, todas no estado contrário de select.
        void MarkRows(List<int> rows, bool select)
        {
            DropMarking();
            if (rows.Count == 0) return;
            var k = new Marking { Rows = rows, Select = select, Mask = new System.Collections.BitArray(_shown.Length) };
            foreach (int r in rows) k.Mask[r] = true;
            _marking = k;
            MarkSlice(Tuning.MarkSliceMs);
            if (_marking == null) return;
            if (_markTimer == null)
            {
                _markTimer = new Timer { Interval = 1 };
                _markTimer.Tick += delegate
                {
                    UiTrace.Begin("marcação em fatias");
                    try { MarkSlice(Tuning.MarkSliceMs); }
                    finally { UiTrace.End(); }
                };
            }
            _markTimer.Start();
        }

        // budgetMs < 0: até o fim.
        void MarkSlice(int budgetMs)
        {
            Marking k = _marking;
            if (k == null || !IsHandleCreated)
            {
                DropMarking();
                return;
            }
            if (_inMarkSlice) return;   // chamado de dentro de uma fatia: a de fora continua (ou para, se a marcação foi trocada)
            var clock = System.Diagnostics.Stopwatch.StartNew();
            uint state = k.Select ? LVIS_SELECTED : 0;
            bool was = _bulk;
            _bulk = true;   // o aviso de cada linha é calado: quem pediu a marcação já avisou, com a seleção como vai ficar
            _inMarkSlice = true;
            try
            {
                // SetState é síncrono e o controle devolve avisos na hora: se algo nesse caminho trocou ou abandonou a
                // marcação (MarkRows, DropMarking), esta fatia para e não mexe na nova.
                while (ReferenceEquals(_marking, k) && k.Next < k.Rows.Count)
                {
                    int r = k.Rows[k.Next];
                    k.Mask[r] = false;   // antes de marcar: quem ler a linha de dentro do aviso já pergunta ao controle
                    k.Next++;
                    SetState(r, state, LVIS_SELECTED);
#if DEV
                    Action hook = SliceHook;
                    if (hook != null) hook();
#endif
                    if (budgetMs >= 0 && (k.Next & 31) == 0 && clock.ElapsedMilliseconds >= budgetMs) break;
                }
            }
            finally
            {
                _bulk = was;
                _inMarkSlice = false;
            }
            if (ReferenceEquals(_marking, k) && k.Next >= k.Rows.Count) DropMarking();
        }

        bool _inMarkSlice;
#if DEV
        // Para o condutor de teste: chamado depois de cada linha marcada numa fatia (força a reentrância).
        internal Action SliceHook;
#endif

        // Dentro de uma fatia não faz nada: MarkSlice não reentra.
        void FinishMarking()
        {
            if (_marking != null) MarkSlice(-1);
        }

        void DropMarking()
        {
            _marking = null;
            if (_markTimer != null) _markTimer.Stop();
        }

        void FocusOn(int idx, bool select)
        {
            uint state = select ? LVIS_SELECTED | LVIS_FOCUSED : LVIS_FOCUSED;
            SetState(idx, state, state);
            Send(LVM_SETSELECTIONMARK, 0, idx);
            Send(LVM_ENSUREVISIBLE, idx, 0);
        }

        // ------------------------------------------------------------ entrada

        protected override void OnRetrieveVirtualItem(RetrieveVirtualItemEventArgs e)
        {
            // o desenho lê de _shown; o item só existe porque o ListView exige um com as quatro colunas
            e.Item = new ListViewItem(BlankRow);
        }

        protected override void OnItemActivate(EventArgs e)
        {
            base.OnItemActivate(e);
            Item it = FocusedItemOrNull;
            if (it == null)
            {
                IList<Item> sel = SelectedItemsList;
                if (sel.Count > 0) it = sel[0];
            }
            Action<Item> h = ItemActivated;
            if (it != null && h != null) h(it);
        }

        // O controle avisa depois que o mouse passou do limite de arrasto do sistema com o botão esquerdo sobre uma linha
        // (que ele seleciona antes). Só copiar e mover; quem recebe faz o trabalho e este lado nunca apaga nada depois.
        // Em "Este Computador" não há o que arrastar.
        protected override void OnItemDrag(ItemDragEventArgs e)
        {
            base.OnItemDrag(e);
            if (e.Button != MouseButtons.Left || _rootInfo != null) return;
            IList<Item> sel = SelectedItemsList;
            if (sel.Count == 0) return;
            if (DevicePath.Is(sel[0].Path)) return;   // um item de aparelho não é um arquivo que outro programa consiga abrir
            var paths = new List<string>(sel.Count);
            foreach (Item it in sel) paths.Add(it.Path);
            try { DoDragDrop(ClipboardFiles.ForDrag(paths), DragDropEffects.Copy | DragDropEffects.Move); }
            catch (Exception ex) { Log.Error("Arrastar", ex); }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.A && e.Modifiers == Keys.Control)
            {
                SelectAll();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            FinishMarking();   // a tecla pode mexer na seleção do controle: ele precisa estar com ela inteira
            base.OnKeyDown(e);
        }

        // Primeiro clique: Tamanho e Data em ordem decrescente, Nome e Tipo crescente. De novo na mesma coluna inverte.
        // Com uma ordenação ainda a caminho, o clique conta a partir dela.
        protected override void OnColumnClick(ColumnClickEventArgs e)
        {
            base.OnColumnClick(e);
            if (_rootInfo != null) return;   // "Este Computador" fica na ordem de Roots.List
            // o pedido mais novo conta: o que espera a listagem, o que está a caminho, ou a ordem da lista
            SortKey key = KeyOf(e.Column), nowKey = _held ? _heldKey : _sorting != null ? _sorting.Key : _model.Key;
            bool nowAsc = _held ? _heldAsc : _sorting != null ? _sorting.Ascending : _model.Ascending;
            bool asc = key == nowKey ? !nowAsc : key == SortKey.Name || key == SortKey.Type;
            UiTrace.Begin("cabeçalho: ordenar " + key + " (" + _model.Total + " itens)");
            try { Sort(key, asc); }
            finally { UiTrace.End(); }
        }

        // A ordenação a caminho (null: nenhuma). Só a última conta.
        ListModel.SortJob _sorting;

        // Enquanto a pasta lista, os blocos chegam preparados na ordem do começo da listagem: trocar a ordem no meio faria
        // cada entrega reordenar tudo na thread da interface. O pedido espera o fim da listagem (o último vale).
        bool _holdSort, _held, _heldAsc;
        SortKey _heldKey;

        public bool HoldSort
        {
            get { return _holdSort; }
            set
            {
                _holdSort = value;
                if (value || !_held) return;
                _held = false;
                if (_rootInfo == null) Sort(_heldKey, _heldAsc);   // "Este Computador" fica na ordem de Roots.List
            }
        }

        // Lista pequena: na hora. Grande: numa thread do pool; a lista fica como está até o resultado entrar.
        void Sort(SortKey key, bool asc)
        {
            if (_holdSort)
            {
                _sorting = null;
                _held = true;
                _heldKey = key;
                _heldAsc = asc;
                return;
            }
            _held = false;
            if (_model.Total <= Tuning.SortSyncMax)
            {
                _sorting = null;
                _model.Key = key;
                _model.Ascending = asc;
                UiTrace.Begin("Apply");
                _model.Apply();
                UiTrace.End();
                Reload();
                SortInstalled();
                return;
            }
            ListModel.SortJob job = _model.StartSort(key, asc);
            _sorting = job;
            Starter.Shared.Run(delegate
            {
                bool failed = false;
                try
                {
#if DEV
                    if (FailNextSort) { FailNextSort = false; throw new InvalidOperationException("ordenação que falha, pedida pelo condutor de teste"); }
#endif
                    job.Run();
                }
                catch (Exception ex)
                {
                    failed = true;   // Result fica null: SortDone avisa e a lista fica como estava
                    Log.Error("Ordenar", ex);
                }
                try { BeginInvoke((Action)delegate { SortDone(job, failed); }); }
                catch (InvalidOperationException) { }   // a janela fechou
            });
        }

#if DEV
        internal static volatile bool FailNextSort;
#endif

        internal const string TextSortFailed = "Não foi possível ordenar a lista; ela continua na ordem anterior.";

        void SortDone(ListModel.SortJob job, bool failed)
        {
            if (job != _sorting || IsDisposed) return;   // outro clique veio depois
            _sorting = null;
            if (_rootInfo != null) return;   // foi para "Este Computador"
            if (failed)
            {
                var form = FindForm() as MainForm;
                if (form != null) form.Status(TextSortFailed);
                return;
            }
            // a listagem começou depois do pedido: espera o fim dela e ordena o que houver então
            if (_holdSort) { Sort(job.Key, job.Ascending); return; }
            UiTrace.Begin("ordenação: entrar (" + job.Count + " itens)");
            try
            {
                if (_model.Install(job))
                {
                    Reload();
                    SortInstalled();
                }
                // os itens mudaram no meio (entrega da listagem, outra pasta): ordena de novo o que há agora
                else if (job.Done) Sort(job.Key, job.Ascending);
            }
            finally { UiTrace.End(); }
        }

        void SortInstalled()
        {
            var form = FindForm() as MainForm;
            if (form != null && form.StatusText == TextSortFailed) form.Status(null);   // o aviso de antes não vale mais
            Action<SortKey, bool> h = SortChanged;
            if (h != null) h(_model.Key, _model.Ascending);
        }

        // O menu Classificar: a ordem pedida, sem a regra de inverter do clique no cabeçalho.
        internal SortKey CurrentKey { get { return _held ? _heldKey : _sorting != null ? _sorting.Key : _model.Key; } }
        internal bool CurrentAscending { get { return _held ? _heldAsc : _sorting != null ? _sorting.Ascending : _model.Ascending; } }
        internal void SortBy(SortKey key, bool ascending)
        {
            if (_rootInfo != null) return;   // "Este Computador" fica na ordem de Roots.List
            Sort(key, ascending);
        }

        public void ClearSelection()
        {
            DropMarking();
            if (IsHandleCreated) SetState(-1, 0, LVIS_SELECTED);
        }

        // Troca o que está selecionado pelo que não está. Marca sempre o lado menor, linha a linha (ver _bulk).
        public void InvertSelection()
        {
            if (!IsHandleCreated || _shown.Length == 0) return;
            // a seleção de agora, linha a linha (com uma marcação a caminho, como ela vai ficar)
            var on = new bool[_shown.Length];
            int count = 0;
            for (int i = Next(-1, LVNI_SELECTED); i >= 0 && i < on.Length; i = Next(i, LVNI_SELECTED)) on[i] = true;
            Marking k = _marking;
            for (int i = 0; i < on.Length; i++)
            {
                if (k != null && k.Mask[i]) on[i] = k.Select;
                if (on[i]) count++;
            }
            if (count == 0) { SelectAll(); return; }
            if (count == _shown.Length) { ClearSelection(); return; }
            DropMarking();
            _bulk = true;
            try
            {
                // o lado menor linha a linha: quem estava selecionado sai (depois de tudo marcado), ou quem não estava entra
                bool few = count <= _shown.Length / 2;
                SetState(-1, few ? LVIS_SELECTED : 0, LVIS_SELECTED);
                var rows = new List<int>(few ? count : _shown.Length - count);
                for (int i = 0; i < on.Length; i++)
                    if (on[i] == few) rows.Add(i);
                MarkRows(rows, !few);
            }
            finally { _bulk = false; }
            Invalidate();
            OnSelectedIndexChanged(EventArgs.Empty);
        }

#if DEV
        // Para o condutor de teste: o mesmo caminho do clique no cabeçalho da coluna.
        internal void ClickHeader(int column) { OnColumnClick(new ColumnClickEventArgs(column)); }

        // Para o condutor de teste: a primeira linha à vista.
        internal int TopRow { get { return IsHandleCreated ? TopIndex() : -1; } }


        // Para o condutor de teste: foco, marca de seleção (âncora do Shift) e seleção, como o controle os tem agora.
        internal string FocusState()
        {
            FinishMarking();
            int f = Next(-1, LVNI_FOCUSED), mark = Send(LVM_FIRST + 66 /*LVM_GETSELECTIONMARK*/, 0, 0);
            int sel = Send(LVM_GETSELECTEDCOUNT, 0, 0), first = Next(-1, LVNI_SELECTED);
            Func<int, string> at = delegate(int i) { return i >= 0 && i < _shown.Length ? i + " (" + _shown[i].Name + ")" : i.ToString(); };
            return "foco " + at(f) + "; marca " + at(mark) + "; selecionados " + sel + ", o primeiro " + at(first) + "; linhas " + Send(LVM_GETITEMCOUNT, 0, 0);
        }
#endif

        static SortKey KeyOf(int column)
        {
            switch (column)
            {
                case ColSize: return SortKey.Size;
                case ColDate: return SortKey.Modified;
                case ColType: return SortKey.Type;
                default: return SortKey.Name;
            }
        }

        // A linha pode ter mudado de lugar enquanto o ícone carregava: procura só entre as visíveis.
        void OnIconLoaded(string path)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    int top, end;
                    VisibleRange(out top, out end);
                    for (int i = top; i < end; i++)
                        if (string.Equals(_shown[i].Path, path, StringComparison.OrdinalIgnoreCase))
                            Invalidate(GetItemRect(i));
                });
            }
            catch (InvalidOperationException) { }   // a janela fechou no meio do caminho
        }

        // Chegou o ícone de uma extensão: as linhas visíveis se repintam (só o que está na tela é desenhado). Vários
        // seguidos viram uma repintura: com uma já pedida, não se pede outra.
        int _extRepaint;

        void OnExtensionIconLoaded()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (System.Threading.Interlocked.Exchange(ref _extRepaint, 1) == 1) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    System.Threading.Interlocked.Exchange(ref _extRepaint, 0);
                    if (!IsDisposed && IsHandleCreated) Invalidate();
                });
            }
            catch (InvalidOperationException) { System.Threading.Interlocked.Exchange(ref _extRepaint, 0); }
        }

        // ------------------------------------------------------------ colunas

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitColumns();
        }

        protected override void OnColumnWidthChanged(ColumnWidthChangedEventArgs e)
        {
            base.OnColumnWidthChanged(e);
            if (e.ColumnIndex != ColName) FitColumns();
        }

        // Nome fica com o espaço que sobra; as colunas cabem sem barra horizontal.
        void FitColumns()
        {
            if (_fitting || Columns.Count < 4) return;
            _fitting = true;
            try
            {
                int others = Columns[ColSize].Width + Columns[ColDate].Width + Columns[ColType].Width;
                int w = Math.Max(Theme.S(160), ClientSize.Width - others - 1);
                if (Columns[ColName].Width != w) Columns[ColName].Width = w;
                // As colunas cabem e o controle ainda mostra a barra horizontal: ela apareceu quando a barra vertical
                // entrou (com a lista crescendo) e o ajuste das colunas, feito com o desenho desligado, não a tirou.
                else if (IsHandleCreated && w + others <= ClientSize.Width && (GetWindowLongPtr(Handle, GWL_STYLE).ToInt64() & WS_HSCROLL) != 0)
                {
                    // só uma largura diferente faz o controle refazer a conta da rolagem
                    Send(LVM_SETCOLUMNWIDTH, ColName, w - 1);
                    Send(LVM_SETCOLUMNWIDTH, ColName, w);
                }
            }
            finally { _fitting = false; }
        }

        // ------------------------------------------------------------ desenho

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            Palette p = Theme.P;
            Graphics g = e.Graphics;
            using (var b = new SolidBrush(CardNow)) g.FillRectangle(b, e.Bounds);
            using (var pen = new Pen(p.Border))
            {
                g.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                if (e.ColumnIndex < Columns.Count - 1)
                    g.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + Theme.S(6), e.Bounds.Right - 1, e.Bounds.Bottom - Theme.S(6));
            }
            bool sorted = _rootInfo == null && KeyOf(e.ColumnIndex) == _model.Key;
            bool right = e.ColumnIndex == ColSize;
            int pad = Theme.S(10), arrow = sorted ? Theme.S(14) : 0;
            var r = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - 2 * pad - arrow, e.Bounds.Height);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            if (right) flags |= TextFormatFlags.Right;
            Font f = Theme.Semi(9f);
            Theme.Text(g, e.Header.Text, f, sorted ? p.Text : p.Text2, r, flags);
            if (sorted && r.Width > 0)
            {
                int textW = Math.Min(r.Width, TextRenderer.MeasureText(g, e.Header.Text, f, r.Size, flags | TextFormatFlags.NoPadding).Width);
                int ax = right ? r.Right : r.X + textW + Theme.S(4);
                Theme.Glyph(g, _model.Ascending ? GlyphUp : GlyphDown, 7f, p.Text2, new Rectangle(ax, e.Bounds.Y, arrow, e.Bounds.Height));
            }
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            Palette p = Theme.P;
            Graphics g = e.Graphics;
            Rectangle cell = e.Bounds;
            int index = e.ItemIndex;
            bool sel = RowSelected(index);
            bool drop = index >= 0 && index == _dropRow;   // destino de um arrastar: tinta azul e contorno
            Color card = CardNow;
            Color rowBg = index % 2 == 1 ? Theme.Mix(card, p.Text, 0.03f) : card;   // listras discretas ajudam a seguir a linha
            using (var b = new SolidBrush(drop ? Mix(p.Blue, card, 0.22) : rowBg)) g.FillRectangle(b, cell);
            bool strong = sel && !drop && _activeLook;   // seleção do painel ativo: azul cheio, texto branco
            bool dim = sel && !drop && !_activeLook && p.SelDimSolid;   // seleção do outro painel num tom escuro: texto claro
            if (sel && !drop) DrawSelection(g, cell, e.ColumnIndex, index, strong ? p.Blue : p.SelDim);
            if (drop)
                using (var pen = new Pen(p.Blue))
                {
                    g.DrawLine(pen, cell.Left, cell.Top, cell.Right - 1, cell.Top);
                    g.DrawLine(pen, cell.Left, cell.Bottom - 1, cell.Right - 1, cell.Bottom - 1);
                    if (e.ColumnIndex == 0) g.DrawLine(pen, cell.Left, cell.Top, cell.Left, cell.Bottom - 1);
                    if (e.ColumnIndex == Columns.Count - 1) g.DrawLine(pen, cell.Right - 1, cell.Top, cell.Right - 1, cell.Bottom - 1);
                }
            if (index < 0 || index >= _shown.Length) return;
            Item it = _shown[index];
            if (it == null) return;

            try
            {
                bool hidden = (it.Flags & ItemFlags.Hidden) != 0;
                Color main = hidden ? p.Text3 : p.Text, second = hidden ? p.Text3 : p.Text2;
                if (strong) { main = Color.White; second = Theme.Mix(Color.White, p.Blue, 0.22f); }
                else if (dim) { main = Color.White; second = Theme.Mix(Color.White, p.SelDim, 0.15f); }
                RootEntry root = _rootInfo != null ? _rootInfo(it) : null;
                int pad = Theme.S(10);
                TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                switch (e.ColumnIndex)
                {
                    case ColName:
                        DrawName(g, it, cell, main, second, strong || dim);
                        break;
                    case ColSize:
                        if (root != null) DrawUsage(g, root, cell, second);
                        else if (!it.IsDir)
                            Theme.Text(g, Format.Size(it.Size), Theme.F(9f), second,
                                new Rectangle(cell.X + pad, cell.Y, cell.Width - 2 * pad, cell.Height), flags | TextFormatFlags.Right);
                        break;
                    case ColDate:
                        Theme.Text(g, DateText(it.ModifiedUtc), Theme.F(9f), second,
                            new Rectangle(cell.X + pad, cell.Y, cell.Width - 2 * pad, cell.Height), flags);
                        break;
                    case ColType:
                        Theme.Text(g, root != null ? KindText(root.Kind) : _searchBase != null ? FolderText(it) : TypeText(it), Theme.F(9f), second,
                            new Rectangle(cell.X + pad, cell.Y, cell.Width - 2 * pad, cell.Height), flags);
                        break;
                }
            }
            catch (Exception) { }   // uma linha estranha não pode derrubar a pintura da lista
        }

        bool _activeLook;

        // O painel ativo mostra a seleção em azul e a lista no cartão claro; o outro, a seleção em cinza e o cartão apagado.
        internal bool ActiveLook
        {
            get { return _activeLook; }
            set
            {
                if (_activeLook == value) return;
                _activeLook = value;
                if (BackColor != CardNow) BackColor = CardNow;
                Invalidate();
                InvalidateHeader();
            }
        }

        // O fundo da lista agora: o cartão do painel ativo ou o do outro.
        internal Color CardNow { get { return _activeLook ? Theme.P.Card : Theme.P.CardDim; } }

        // Com a marcação em fatias a caminho, a linha que ainda falta já conta como vai ficar.
        bool RowSelected(int i)
        {
            if (i < 0 || i >= _shown.Length) return false;
            Marking k = _marking;
            if (k != null && k.Mask[i]) return k.Select;
            return (Ask(LVM_GETITEMSTATE, i, (int)LVIS_SELECTED) & (int)LVIS_SELECTED) != 0;
        }

        // A seleção é uma faixa arredondada, recuada das bordas; linhas vizinhas selecionadas se juntam num bloco só.
        // Cada célula desenha o seu pedaço: o retângulo arredondado passa dos lados que não são ponta, e o recorte esconde.
        void DrawSelection(Graphics g, Rectangle cell, int col, int index, Color fill)
        {
            int inset = Theme.S(5), far = Theme.S(16);
            bool first = col == 0, last = col == Columns.Count - 1;
            int left = first ? cell.X + inset : cell.X - far, right = last ? cell.Right - inset : cell.Right + far;
            int top = RowSelected(index - 1) ? cell.Y - far : cell.Y, bottom = RowSelected(index + 1) ? cell.Bottom + far : cell.Bottom;
            var state = g.Save();
            g.SetClip(cell);
            Theme.Hq(g);
            Theme.FillRound(g, fill, new RectangleF(left, top, right - left, bottom - top), Theme.Sf(6));
            g.Restore(state);
        }

        // A marca da comparação, encostada no fim da célula do nome: um ponto colorido e o texto. Devolve a largura que
        // ela ocupou (o nome fica com o resto). Sem espaço para o texto, fica só o ponto.
        int DrawCompareMark(Graphics g, Item it, Rectangle cell, int nameX, bool strong)
        {
            Func<Item, CompareRow> mark = _compareMark;
            if (mark == null || _rootInfo != null) return 0;
            CompareRow row = mark(it);
            if (row == null) return 0;
            Palette p = Theme.P;
            Color c;
            switch (row.State)
            {
                case CompareState.Same: c = p.Ok; break;
                case CompareState.Different: c = p.Warn; break;
                case CompareState.OnlyLeft:
                case CompareState.OnlyRight: c = p.Blue; break;
                case CompareState.Folder: c = p.Text3; break;
                default: c = p.Danger; break;
            }
            if (strong) c = Color.White;   // sobre a seleção azul do painel ativo (ou a escura do outro, no tema claro)
            string label = FolderCompare.Label(row, _compareLeft);
            Font f = Theme.F(8.5f);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            int textW;
            if (!MarkWidths.TryGetValue(label, out textW))
                MarkWidths[label] = textW = TextRenderer.MeasureText(g, label, f, cell.Size, flags | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            int dot = Theme.S(7), gap = Theme.S(5), pad = Theme.S(8);
            bool text = cell.Right - nameX - (dot + gap + textW + 2 * pad) >= Theme.S(90);
            int w = text ? dot + gap + textW + 2 * pad : dot + 2 * pad;
            int x = cell.Right - w + pad;
            var state = g.Save();
            Theme.Hq(g);
            using (var b = new SolidBrush(c)) g.FillEllipse(b, x, cell.Y + (cell.Height - dot) / 2f, dot, dot);
            g.Restore(state);
            if (text) Theme.Text(g, label, f, c, new Rectangle(x + dot + gap, cell.Y, textW + 1, cell.Height), flags);
            return w;
        }

        void DrawName(Graphics g, Item it, Rectangle cell, Color main, Color second, bool strong)
        {
            int x = cell.X + Theme.S(8), icon = Theme.S(16);
            UiTrace.Begin("ícone");
            Image img = Icons.Small(it);
            UiTrace.End(Tuning.IconStageKeepMs);   // o que veio do cache não ocupa o anel
            if (img != null) g.DrawImage(img, x, cell.Y + (cell.Height - icon) / 2, icon, icon);
            x += icon + Theme.S(8);
            bool cloud = (it.Flags & ItemFlags.CloudOnly) != 0;
            int cloudW = cloud ? Theme.S(22) : 0;
            int markW = DrawCompareMark(g, it, cell, x, strong);
            var r = new Rectangle(x, cell.Y, Math.Max(0, cell.Right - x - Theme.S(6) - cloudW - markW), cell.Height);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            string name = it.Name ?? "";
            Font f = Theme.F(9.5f);
            Theme.Text(g, name, f, main, r, flags);
            if (cloud)
            {
                int w = Math.Min(r.Width, TextRenderer.MeasureText(g, name, f, r.Size, flags | TextFormatFlags.NoPadding).Width);
                Theme.Glyph(g, GlyphCloud, 9f, second, new Rectangle(r.X + w + Theme.S(4), cell.Y, Theme.S(18), cell.Height));
            }
        }

        // "412 GB livres de 930 GB" e uma barra fina de ocupação embaixo; nada quando o tamanho é desconhecido.
        void DrawUsage(Graphics g, RootEntry root, Rectangle cell, Color color)
        {
            if (root.Total <= 0) return;
            int pad = Theme.S(10);
            int barH = Math.Max(2, Theme.S(3));
            var text = new Rectangle(cell.X + pad, cell.Y, cell.Width - 2 * pad, cell.Height - barH - Theme.S(4));
            Theme.Text(g, Format.Size(root.Free) + " livres de " + Format.Size(root.Total), Theme.F(8.5f), color, text,
                TextFormatFlags.Bottom | TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            var bar = new Rectangle(cell.X + pad, cell.Bottom - barH - Theme.S(4), cell.Width - 2 * pad, barH);
            if (bar.Width <= 0) return;
            double used = 1.0 - Math.Max(0, Math.Min(root.Total, root.Free)) / (double)root.Total;
            using (var b = new SolidBrush(Theme.P.Track)) g.FillRectangle(b, bar);
            Color fill = root.Free < root.Total / 10 ? Theme.P.Danger : Theme.P.Blue;
            using (var b = new SolidBrush(fill)) g.FillRectangle(b, bar.X, bar.Y, (int)Math.Round(bar.Width * used), bar.Height);
        }

        static Color Mix(Color a, Color b, double amountOfA)
        {
            return Color.FromArgb(
                (int)Math.Round(a.R * amountOfA + b.R * (1 - amountOfA)),
                (int)Math.Round(a.G * amountOfA + b.G * (1 - amountOfA)),
                (int)Math.Round(a.B * amountOfA + b.B * (1 - amountOfA)));
        }

        // Datas fora do que dá para mostrar (o Core limita as quebradas a Min/MaxValue) ficam vazias.
        static string DateText(DateTime utc)
        {
            if (utc == DateTime.MinValue || utc == DateTime.MaxValue) return "";
            try
            {
                DateTime local = (utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToLocalTime();
                DateTime today = DateTime.Today;
                if (local.Date == today) return "Hoje " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (local.Date == today.AddDays(-1)) return "Ontem " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
                return local.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            }
            catch (Exception) { return ""; }
        }

        // Resultados de busca: onde o item está, a partir da pasta da busca. Um texto por pasta (os itens de uma pasta
        // partilham o mesmo Dir), guardado enquanto a pasta da busca for a mesma.
        readonly Dictionary<string, string> _folderTexts = new Dictionary<string, string>(StringComparer.Ordinal);
        string _folderTextsBase;

        string FolderText(Item it)
        {
            string root = _searchBase;
            if (root == null) return "";
            if (!ReferenceEquals(root, _folderTextsBase) || _folderTexts.Count > 4096)
            {
                _folderTexts.Clear();
                _folderTextsBase = root;
            }
            string dir = SearchRules.FolderOf(it), text;
            if (!_folderTexts.TryGetValue(dir, out text)) _folderTexts[dir] = text = SearchRules.RelativeFolder(root, dir);
            return text;
        }

        static string TypeText(Item it)
        {
            if (it.IsDir) return "Pasta";
            string stem, ext;
            PathUtil.SplitExt(it.Name ?? "", out stem, out ext);
            if (ext.Length == 0) return "Arquivo";
            string known;
            return KnownTypes.TryGetValue(ext.Substring(1), out known) ? known : "Arquivo " + ext.Substring(1).ToUpperInvariant();
        }

        // Nomes para os tipos mais comuns, sem perguntar ao Windows (isso tocaria o disco na thread da interface).
        static readonly Dictionary<string, string> KnownTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "txt", "Texto" }, { "md", "Texto Markdown" }, { "log", "Registro" }, { "pdf", "Documento PDF" },
            { "doc", "Documento do Word" }, { "docx", "Documento do Word" }, { "xls", "Planilha do Excel" }, { "xlsx", "Planilha do Excel" },
            { "ppt", "Apresentação" }, { "pptx", "Apresentação" }, { "csv", "Planilha CSV" },
            { "jpg", "Imagem JPEG" }, { "jpeg", "Imagem JPEG" }, { "png", "Imagem PNG" }, { "gif", "Imagem GIF" }, { "heic", "Imagem HEIC" },
            { "webp", "Imagem WebP" }, { "bmp", "Imagem BMP" }, { "svg", "Imagem SVG" }, { "ico", "Ícone" },
            { "mp4", "Vídeo MP4" }, { "mkv", "Vídeo MKV" }, { "mov", "Vídeo MOV" }, { "avi", "Vídeo AVI" },
            { "mp3", "Áudio MP3" }, { "wav", "Áudio WAV" }, { "flac", "Áudio FLAC" }, { "m4a", "Áudio M4A" },
            { "zip", "Arquivo ZIP" }, { "rar", "Arquivo RAR" }, { "7z", "Arquivo 7z" }, { "iso", "Imagem de disco" },
            { "exe", "Aplicativo" }, { "msi", "Instalador" }, { "lnk", "Atalho" }, { "dll", "Biblioteca" },
            { "bat", "Script" }, { "cmd", "Script" }, { "ps1", "Script PowerShell" }, { "json", "Dados JSON" }, { "xml", "Dados XML" },
            { "html", "Página da web" }, { "htm", "Página da web" }, { "cs", "Código C#" }, { "js", "Código JavaScript" }, { "py", "Código Python" }
        };

        static string KindText(RootKind k)
        {
            switch (k)
            {
                case RootKind.Fixed: return "Disco local";
                case RootKind.Removable: return "Removível";
                case RootKind.Network: return "Rede";
                case RootKind.Favorite: return "Favorito";
                case RootKind.Device: return "Aparelho";
                default: return "Pasta";
            }
        }

        // ------------------------------------------------------------ tema

        public void ApplyTheme(Color surface)
        {
            BackColor = CardNow;
            ForeColor = Theme.P.Text;
            MarkWidths.Clear();   // as larguras medidas valem para a fonte e a escala de antes
            Theme.NativeTheme(this);
            if (IsHandleCreated)
            {
                IntPtr header = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero)
                    try { SetWindowTheme(header, Theme.P.Dark ? "DarkMode_ItemsView" : "ItemsView", null); }
                    catch (Exception) { }
            }
            Invalidate();
            InvalidateHeader();
        }

        public Color Surface { get { return CardNow; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DropMarking();   // controle novo: o que faltava marcar valia para o anterior
            if (_tiles) SetTileMetrics();
            ApplyTheme(Theme.P.Card);
            FitColumns();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Icons.Loaded -= OnIconLoaded;
                Icons.ExtensionLoaded -= OnExtensionIconLoaded;
                ThumbShell.TypeIconLoaded -= OnExtensionIconLoaded;
                ThumbsDispose();
                _marking = null;
                if (_markTimer != null) _markTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------ mensagens do controle

        const int LVM_FIRST = 0x1000;
        const int LVM_GETNEXTITEM = LVM_FIRST + 12, LVM_ENSUREVISIBLE = LVM_FIRST + 19, LVM_SCROLL = LVM_FIRST + 20,
            LVM_GETHEADER = LVM_FIRST + 31, LVM_GETTOPINDEX = LVM_FIRST + 39, LVM_GETCOUNTPERPAGE = LVM_FIRST + 40,
            LVM_SETITEMSTATE = LVM_FIRST + 43, LVM_GETITEMSTATE = LVM_FIRST + 44, LVM_GETSELECTEDCOUNT = LVM_FIRST + 50,
            LVM_SETSELECTIONMARK = LVM_FIRST + 67;
        const int LVNI_FOCUSED = 1, LVNI_SELECTED = 2;
        const uint LVIS_FOCUSED = 1, LVIS_SELECTED = 2;

        const int LVM_SUBITEMHITTEST = LVM_FIRST + 57;

        [StructLayout(LayoutKind.Sequential)]
        struct LVHITTESTINFO
        {
            public int x, y;
            public uint flags;
            public int iItem, iSubItem, iGroup;
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref LVHITTESTINFO l);

        [StructLayout(LayoutKind.Sequential)]
        struct LVITEM
        {
            public uint mask;
            public int iItem, iSubItem;
            public uint state, stateMask;
            public IntPtr pszText;
            public int cchTextMax, iImage;
            public IntPtr lParam;
            public int iIndent, iGroupId;
            public uint cColumns;
            public IntPtr puColumns, piColFmt;
            public int iGroup;
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref LVITEM l);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr rect, bool erase);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        const int GWL_STYLE = -16, LVM_SETCOLUMNWIDTH = 0x1000 + 30;
#if DEV
        [StructLayout(LayoutKind.Sequential)] struct SCROLLINFO { public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos; }
        [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr h, int bar, ref SCROLLINFO si);
        internal string ScrollDiag()
        {
            var si = new SCROLLINFO { cbSize = 28, fMask = 0x17 };
            bool ok = GetScrollInfo(Handle, 0, ref si);
            return "estilo H=" + ((GetWindowLongPtr(Handle, GWL_STYLE).ToInt64() & WS_HSCROLL) != 0) + " info=" + ok + " min " + si.nMin + " max " + si.nMax + " page " + si.nPage + " pos " + si.nPos + " cliente " + ClientSize;
        }
#endif
        const long WS_HSCROLL = 0x00100000;
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string idList);

        int Send(int msg, int w, int l)
        {
            return (int)(long)SendMessage(Handle, msg, new IntPtr(w), new IntPtr(l));
        }

        // Uma pergunta ao controle sem a volta pelo Windows Forms. Send entra pela fila de janelas do Windows e volta
        // por este WndProc até chegar ao controle (perto de 1 µs por pergunta, medido em 12/12: ler 99.999 linhas
        // selecionadas levava 100 a 110 ms); aqui a mensagem vai direto ao procedimento do controle. Só para perguntas
        // que não mudam nada (a próxima linha selecionada, o estado de uma linha), feitas aos milhares.
        int Ask(int msg, int w, int l)
        {
            Message m = Message.Create(Handle, msg, new IntPtr(w), new IntPtr(l));
            DefWndProc(ref m);
            return (int)(long)m.Result;
        }

        int Next(int start, int flags) { return Ask(LVM_GETNEXTITEM, start, flags); }

        // index -1 = todos os itens numa mensagem só.
        void SetState(int index, uint state, uint mask)
        {
            var it = new LVITEM { stateMask = mask, state = state };
            SendMessage(Handle, LVM_SETITEMSTATE, new IntPtr(index), ref it);
        }

        void ScrollToTop(int index)
        {
            int cur = TopIndex();
            if (index == cur || index < 0) return;
            if (_tiles)
            {
                TileScrollTo(index);
                return;
            }
            int rowH = GetItemRect(0).Height;
            if (rowH > 0) Send(LVM_SCROLL, 0, (index - cur) * rowH);
        }

        // O controle risca as divisões das colunas na área vazia abaixo da última linha. Pede o aviso de fim de
        // pintura e cobre essa área ainda dentro do buffer duplo, sem piscar.
        protected override void WndProc(ref Message m)
        {
            // o clique mexe na seleção do controle: ele precisa estar com ela inteira
            if (_marking != null && (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK || m.Msg == WM_RBUTTONDOWN || m.Msg == WM_MBUTTONDOWN))
                FinishMarking();
            if (_tiles && (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK || m.Msg == WM_RBUTTONDOWN || m.Msg == WM_MBUTTONDOWN || m.Msg == WM_LBUTTONUP))
                m.LParam = TileMouse(m.LParam);
            if (m.Msg == WM_CONTEXTMENU)
            {
                FinishMarking();
                OnMenuKeyOrClick(m.LParam);
                return;
            }
            if (m.Msg == WM_REFLECT_NOTIFY)
            {
                var hdr = (NMHDR)Marshal.PtrToStructure(m.LParam, typeof(NMHDR));
                // marcando muitas linhas de uma vez: o aviso de cada uma custaria mais que a marcação; quem marca avisa no fim
                if (_bulk && (hdr.code == LVN_ITEMCHANGING || hdr.code == LVN_ITEMCHANGED || hdr.code == LVN_ODSTATECHANGED))
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (hdr.code == NM_CUSTOMDRAW && hdr.hwndFrom == Handle)
                {
                    var cd = (NMCUSTOMDRAW)Marshal.PtrToStructure(m.LParam, typeof(NMCUSTOMDRAW));
                    if (cd.dwDrawStage == CDDS_PREPAINT)
                    {
                        base.WndProc(ref m);
                        m.Result = new IntPtr(m.Result.ToInt64() | CDRF_NOTIFYPOSTPAINT);
                        return;
                    }
                    if (cd.dwDrawStage == CDDS_POSTPAINT)
                    {
                        PaintEmptyArea(cd.hdc);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                }
            }
            if (m.Msg == WM_NOTIFY && DrawHeaderItem(ref m)) return;
            if (m.Msg == WM_PAINT && _holdPaint)
            {
                ValidateRect(Handle, IntPtr.Zero);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_PAINT)
            {
                UiTrace.Begin("pintura da lista");
                try { base.WndProc(ref m); }
                finally { UiTrace.End(); }
                return;
            }
            if (m.Msg == WM_VSCROLL && PageScroll(ref m))
            {
                Action paged = Scrolled;
                if (paged != null) paged();
                PumpSoon();
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_VSCROLL || m.Msg == WM_HSCROLL || m.Msg == WM_MOUSEWHEEL)
            {
                Action h = Scrolled;
                if (h != null) h();
                PumpSoon();   // o que saiu da tela deixa a fila das miniaturas
            }
        }

        // Uma página pela barra de rolagem (o clique no trilho). O controle do Windows anima essa rolagem dentro da própria
        // mensagem, em dezenas de pinturas pequenas: medido em 12/12, 105 a 130 ms nos ícones e 52 a 67 ms nos detalhes em
        // cada uma das quatro primeiras páginas seguidas (depois ele rola de uma vez), com a thread da interface presa do
        // começo ao fim (meta M2). Aqui a página é rolada de uma vez: nos detalhes as linhas que cabem na lista, como o
        // controle faz; nos ícones as fileiras inteiras que cabem (TileScrollTo).
        // true: rolado, e a resposta já está em m.Result.
        bool PageScroll(ref Message m)
        {
            int code = (int)(m.WParam.ToInt64() & 0xFFFF);
            if ((code != SB_PAGEUP && code != SB_PAGEDOWN) || !IsHandleCreated || _shown.Length == 0) return false;
            bool down = code == SB_PAGEDOWN;
            if (_tiles)
            {
                // fileiras inteiras: a primeira à vista dá lugar à que está uma página adiante (ou atrás)
                TileScrollTo(ViewRules.PageTop(TopIndex(), down, TileColumns(), _tile.Height + Theme.S(Tuning.TileGap), ClientSize.Height, _shown.Length));
            }
            else
            {
                Rectangle row;
                if (!ItemRect(0, LVIR_BOUNDS, out row) || row.Height <= 0) return false;
                int page = Math.Max(1, Send(LVM_GETCOUNTPERPAGE, 0, 0)) * row.Height;
                Send(LVM_SCROLL, 0, down ? page : -page);
            }
            m.Result = IntPtr.Zero;
            return true;
        }

        const int SB_PAGEUP = 2, SB_PAGEDOWN = 3;

        // O cabeçalho pede o desenho de cada coluna. O Windows Forms, antes de chamar OnDrawColumnHeader, cria uma fonte a
        // partir da do cabeçalho (Font.FromHfont), e a primeira criação assim carrega a tabela de todas as fontes instaladas
        // no GDI+ (ver Theme). O desenho daqui não usa essa fonte: o pedido é atendido aqui, com o mesmo OnDrawColumnHeader.
        // true: desenhado, e a resposta já está em m.Result.
        bool DrawHeaderItem(ref Message m)
        {
            var hdr = (NMHDR)Marshal.PtrToStructure(m.LParam, typeof(NMHDR));
            if (hdr.code != NM_CUSTOMDRAW || hdr.hwndFrom == Handle) return false;
            if (hdr.hwndFrom != SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero)) return false;
            var cd = (NMCUSTOMDRAW)Marshal.PtrToStructure(m.LParam, typeof(NMCUSTOMDRAW));
            if (cd.dwDrawStage != CDDS_ITEMPREPAINT) return false;   // o pedido inicial segue para o Windows Forms
            int col = (int)cd.dwItemSpec.ToUInt64();
            if (col < 0 || col >= Columns.Count) return false;
            using (Graphics g = Graphics.FromHdc(cd.hdc))
                OnDrawColumnHeader(new DrawListViewColumnHeaderEventArgs(g, Rectangle.FromLTRB(cd.rc.Left, cd.rc.Top, cd.rc.Right, cd.rc.Bottom), col,
                    Columns[col], (ListViewItemStates)cd.uItemState, ForeColor, BackColor, Font));
            m.Result = new IntPtr(CDRF_SKIPDEFAULT);
            return true;
        }

        const int WM_NOTIFY = 0x4E, CDDS_ITEMPREPAINT = 0x10001, CDRF_SKIPDEFAULT = 4;
        const int WM_LBUTTONUP = 0x202;
        const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONDBLCLK = 0x203, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207;
        const int WM_PAINT = 0x0F, WM_HSCROLL = 0x114, WM_VSCROLL = 0x115, WM_MOUSEWHEEL = 0x20A, WM_CONTEXTMENU = 0x7B;
        // Pelo mouse: o item sob o cursor entra na seleção (sozinho, se não estava nela); no vazio, a seleção sai e o menu
        // é o da pasta. Pelo teclado (-1, -1): a seleção como está, com o menu na linha em foco.
        void OnMenuKeyOrClick(IntPtr lParam)
        {
            long lp = lParam.ToInt64();
            int x = (short)(lp & 0xFFFF), y = (short)((lp >> 16) & 0xFFFF);
            Point screen;
            if (x == -1 && y == -1)
            {
                int f = Next(-1, LVNI_FOCUSED);
                if (f >= 0 && f < _shown.Length)
                {
                    Send(LVM_ENSUREVISIBLE, f, 0);
                    Rectangle r = GetItemRect(f);
                    screen = PointToScreen(new Point(r.X + Theme.S(32), r.Y + r.Height / 2));
                }
                else screen = PointToScreen(new Point(Theme.S(8), HeaderBottom + Theme.S(4)));
            }
            else
            {
                screen = new Point(x, y);
                Point client = PointToClient(screen);
                if (client.Y < HeaderBottom) return;   // cabeçalho das colunas: sem menu
                int at;
                Item it = ItemAt(client, out at);
                if (it == null) SetState(-1, 0, LVIS_SELECTED);
                else if ((Send(LVM_GETITEMSTATE, at, (int)LVIS_SELECTED) & (int)LVIS_SELECTED) == 0)
                {
                    SetState(-1, 0, LVIS_SELECTED);
                    FocusOn(at, true);
                }
                else SetState(at, LVIS_FOCUSED, LVIS_FOCUSED);
            }
            Action<Point> h = MenuRequested;
            if (h != null) h(screen);
        }

        void PaintEmptyArea(IntPtr hdc)
        {
            if (_tiles) return;   // sem colunas, nada a cobrir
            try
            {
                int top;
                if (_shown.Length > 0) top = GetItemRect(_shown.Length - 1).Bottom;
                else
                {
                    RECT hr;
                    IntPtr header = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                    top = header != IntPtr.Zero && GetWindowRect(header, out hr) ? hr.Bottom - hr.Top : 0;
                }
                if (top >= ClientSize.Height) return;
                using (Graphics g = Graphics.FromHdc(hdc))
                using (var b = new SolidBrush(CardNow))
                    g.FillRectangle(b, 0, Math.Max(0, top), ClientSize.Width, ClientSize.Height - Math.Max(0, top));
            }
            catch (Exception) { }
        }

        const int WM_REFLECT_NOTIFY = 0x2000 + 0x004E, NM_CUSTOMDRAW = -12;
        const int LVN_ITEMCHANGING = -100, LVN_ITEMCHANGED = -101, LVN_ODSTATECHANGED = -115;
        // true enquanto muitas linhas são marcadas de uma vez. Cada marcação custa uns 26 µs dentro do controle do Windows
        // quando outros programas pedem avisos de acessibilidade (medido em 10/12: NotifyWinEvent), e isso não dá para
        // evitar daqui; o que dá é não tratar o aviso de cada linha (34 -> 26 µs) e marcar sempre o lado menor.
        bool _bulk;
        internal bool Bulk { get { return _bulk; } }
        const int LVM_GETITEMCOUNT = 0x1000 + 4, LVM_INSERTITEMW = 0x1000 + 77, LVM_DELETEITEM = 0x1000 + 8;
        const int CDDS_PREPAINT = 1, CDDS_POSTPAINT = 2, CDRF_NOTIFYPOSTPAINT = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        struct NMHDR { public IntPtr hwndFrom; public UIntPtr idFrom; public int code; }

        [StructLayout(LayoutKind.Sequential)]
        struct NMCUSTOMDRAW
        {
            public NMHDR hdr;
            public int dwDrawStage;
            public IntPtr hdc;
            public RECT rc;
            public UIntPtr dwItemSpec;
            public uint uItemState;
            public IntPtr lItemlParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        void InvalidateHeader()
        {
            if (!IsHandleCreated) return;
            IntPtr header = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) InvalidateRect(header, IntPtr.Zero, true);
        }
    }
}
