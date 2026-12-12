using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Um lado da janela (esquerdo ou direito) com as abas dele. Cada aba é um Pane inteiro: a pasta, o histórico, a
    // ordem, a seleção, a rolagem, o filtro e uma busca em andamento são dela, e continuam como estavam enquanto outra
    // aba está na frente. Só o Pane da aba da frente fica visível; a faixa de abas aparece com duas ou mais.
    // Uma aba salva (ao abrir o programa) ou reaberta só ganha o Pane, e só lista a pasta, quando vem para a frente:
    // abrir com muitas abas, ou com uma pasta de rede lenta numa delas, não atrasa a janela.
    // A ordem das abas e qual está na frente ficam em Core.TabList; aqui só a tela.
    public sealed class PaneHost : Panel, IThemed
    {
        sealed class Tab
        {
            public Pane Pane;            // null: ainda não veio para a frente (ou está na pilha das fechadas)
            public TabInfo Info;         // sem Pane: o que abrir
            public NavHistory History;   // sem Pane: o histórico de uma aba duplicada ou fechada
        }

        // As abas mudaram (abriu, fechou, trocou de lugar, outra veio para a frente): quem escuta grava nas configurações.
        public event Action TabsChanged;
        // Uma aba vai fechar: o Pane ainda existe.
        public event Action<Pane> PaneClosing;
        // Botão direito na faixa: a aba (ou -1 no espaço vazio) e o ponto na tela.
        public event Action<int, Point> MenuRequested;

        readonly TabList<Tab> _tabs = new TabList<Tab>();
        readonly ClosedTabs<Tab> _closed = new ClosedTabs<Tab>(Tuning.TabsClosedMax);
        readonly PaneTabs _strip;
        readonly Action<Pane> _wire;
        bool _highlighted;

        // O outro lado da janela: uma aba arrastada até lá muda de painel.
        internal PaneHost Sibling;
        int _tabDrop = -1;   // uma aba do outro lado está sendo arrastada para cá: o lugar em que entraria

        // wire: chamado para cada Pane criado (o primeiro, já aqui), para a janela ligar os avisos dele.
        public PaneHost(Action<Pane> wire)
        {
            _wire = wire;
            BackColor = Theme.P.Address;
            DoubleBuffered = true;
            Padding = new Padding(0, Theme.S(2), 0, 0);   // a linha do painel ativo
            _strip = new PaneTabs(this) { Dock = DockStyle.Top, Visible = false };
            Controls.Add(_strip);
            var first = new Tab { Info = new TabInfo() };
            _tabs.Insert(first, 0, true);
            first.Pane = CreatePane();
            first.Pane.Visible = true;
        }

        // ------------------------------------------------------------ API

        // O painel da aba que está na frente.
        public Pane Current { get { return _tabs.Current.Pane; } }
        public int Count { get { return _tabs.Count; } }
        public int ActiveIndex { get { return _tabs.Active; } }
        public int ClosedCount { get { return _closed.Count; } }
        internal PaneTabs Strip { get { return _strip; } }

        // Os painéis que já existem (as abas que já vieram para a frente).
        public List<Pane> Panes
        {
            get
            {
                var list = new List<Pane>();
                for (int i = 0; i < _tabs.Count; i++)
                    if (_tabs[i].Pane != null) list.Add(_tabs[i].Pane);
                return list;
            }
        }

        public bool Owns(Pane p)
        {
            return p != null && !p.IsDisposed && p.Parent == this;
        }

        // A linha azul do lado ativo; quem decide é a MainForm.
        internal bool Highlighted
        {
            get { return _highlighted; }
            set
            {
                if (_highlighted == value) return;
                _highlighted = value;
                foreach (Pane p in Panes) p.Highlighted = value;
                Invalidate(new Rectangle(0, 0, Width, Padding.Top));
                _strip.Invalidate();
            }
        }

        // Ao abrir o programa: as abas salvas (pelo menos uma) e qual fica na frente. Só essa lista a pasta agora.
        public void Start(IList<TabInfo> tabs, int active)
        {
            if (tabs == null || tabs.Count == 0) tabs = new[] { new TabInfo() };
            if (active < 0 || active >= tabs.Count) active = 0;
            Pane first = Current;
            var list = new List<Tab>();
            foreach (TabInfo info in tabs) list.Add(new Tab { Info = (info ?? new TabInfo()).Clone() });
            list[active].Pane = first;
            _tabs.Reset(list, active);
            first.Open(list[active].Info, null);
            SyncStrip();
        }

        // O que gravar: uma linha por aba, na ordem da faixa.
        public List<TabInfo> SaveState()
        {
            var list = new List<TabInfo>();
            for (int i = 0; i < _tabs.Count; i++) list.Add(InfoOf(i));
            return list;
        }

        internal string TitleOf(int i)
        {
            Tab t = _tabs[i];
            return TabRules.Title(t.Pane != null ? t.Pane.CurrentPath : t.Info.Path, t.Pane != null && t.Pane.InSearch);
        }

        internal string TipOf(int i)
        {
            Tab t = _tabs[i];
            return TabRules.Tip(t.Pane != null ? t.Pane.CurrentPath : t.Info.Path);
        }

        // Ctrl+T: uma aba nova na pasta da que está na frente, com a mesma ordem e o mesmo modo de exibição, logo depois dela.
        public bool NewTab()
        {
            TabInfo from = InfoOf(_tabs.Active);
            return NewTab(from.Path, from);
        }

        // Uma aba nova nessa pasta, logo depois da que está na frente.
        public bool NewTab(string path)
        {
            return NewTab(path, InfoOf(_tabs.Active));
        }

        bool NewTab(string path, TabInfo order)
        {
            if (Refused()) return false;
            var t = new Tab { Info = new TabInfo { Path = path ?? "", Key = order.Key, Ascending = order.Ascending, View = order.View } };
            _tabs.InsertAfterActive(t);
            Activate(true);
            return true;
        }

        // Outra aba igual à index (pasta, ordem, item em foco e histórico), logo depois dela.
        public bool Duplicate(int index)
        {
            if (index < 0 || index >= _tabs.Count || Refused()) return false;
            Tab src = _tabs[index];
            var t = new Tab { Info = InfoOf(index) };
            NavHistory h = src.Pane != null ? src.Pane.History : src.History;
            if (h != null) t.History = h.Clone();
            _tabs.Insert(t, index + 1, true);
            Activate(true);
            return true;
        }

        bool Refused()
        {
            string why = TabRules.CheckNew(_tabs.Count);
            if (why == null) return false;
            Say(why);
            return true;
        }

        // Ctrl+W, o X da aba e o clique do meio. A única aba do painel não fecha.
        public bool CloseTab(int index)
        {
            if (index < 0 || index >= _tabs.Count) return false;
            if (!_tabs.CanClose) { Say(TabRules.TextLastTab); return false; }
            bool focus = ContainsFocus || _highlighted;
            Tab t = _tabs[index];
            Pane gone = Park(t);
            _tabs.Close(index);
            _closed.Push(t, index);
            Activate(focus);   // a que fica na frente aparece antes de a fechada sumir: o foco não passeia
            Discard(gone);
            return true;
        }

        // Fecha todas menos index, que fica na frente.
        public bool CloseOthers(int index)
        {
            if (index < 0 || index >= _tabs.Count || _tabs.Count < 2) return false;
            bool focus = ContainsFocus || _highlighted;
            var gone = new List<Pane>();
            for (int i = 0; i < _tabs.Count; i++)
            {
                if (i == index) continue;
                Tab t = _tabs[i];
                gone.Add(Park(t));
                _closed.Push(t, i);
            }
            _tabs.CloseOthers(index);
            Activate(focus);
            foreach (Pane p in gone) Discard(p);
            return true;
        }

        // Ctrl+Shift+T: a última aba fechada volta para o lugar em que estava, com a pasta, a ordem e o histórico.
        public bool Reopen()
        {
            if (_closed.Count == 0) { Say(TabRules.TextNothingToReopen); return false; }
            if (Refused()) return false;
            int index;
            Tab t = _closed.Pop(out index);
            _tabs.Insert(t, index, true);
            Activate(true);
            return true;
        }

        // Traz a aba index para a frente.
        public bool SelectTab(int index)
        {
            if (!_tabs.Select(index)) return false;
            Activate(ContainsFocus || _highlighted);
            return true;
        }

        // Ctrl+Tab (step 1) e Ctrl+Shift+Tab (step -1), dando a volta.
        public bool Step(int step)
        {
            return SelectTab(_tabs.Neighbor(step));
        }

        // Arrastar na faixa: a aba from vai para o lugar to; a da frente continua sendo a mesma.
        public bool MoveTab(int from, int to)
        {
            if (!_tabs.Move(from, to)) return false;
            SyncStrip();
            Quiet();
            Changed();
            return true;
        }

        // Uma aba do outro painel está sendo arrastada sobre este (index: onde entraria; -1: não está mais).
        internal void SetTabDrop(int index)
        {
            if (_tabDrop == index) return;
            _tabDrop = index;
            Invalidate(new Rectangle(0, 0, Width, Padding.Top));
            _strip.Invalidate();
        }

        internal int TabDrop { get { return _tabDrop; } }

        // Onde uma aba vinda do outro painel entraria, com o cursor neste ponto da tela.
        internal int CrossDropIndex(Point screen)
        {
            return _strip.CrossIndex(screen);
        }

        // A aba index vai para o outro painel, no lugar at de lá, com a pasta, o histórico, a ordem, o modo de
        // exibição e o item em foco. A seleção e uma busca em andamento não vão. A única aba do painel não sai.
        public bool MoveToSibling(int index, int at)
        {
            PaneHost other = Sibling;
            if (other == null || index < 0 || index >= _tabs.Count) return false;
            string why = TabRules.CheckMoveToOther(_tabs.Count, other._tabs.Count);
            if (why != null) { Say(why); return false; }
            Tab t = _tabs[index];
            Pane gone = Park(t);
            _tabs.Close(index);
            Activate(false);
            Discard(gone);
            other.Adopt(t, at);
            Say(TabRules.TextMovedToOther);
            return true;
        }

        void Adopt(Tab t, int at)
        {
            _tabs.Insert(t, at, true);
            Activate(true);
        }

        // Arrastando arquivos sobre a aba index: a pasta dela, ou null se não dá para soltar ali.
        internal string DropDirOf(int index)
        {
            if (index < 0 || index >= _tabs.Count) return null;
            Tab t = _tabs[index];
            string path = t.Pane != null ? t.Pane.CurrentPath : t.Info.Path;
            bool ok = TabRules.CanDropOn(path, t.Pane != null && t.Pane.InSearch, t.Pane != null && t.Pane.Navigating);
            return ok ? path : null;
        }

        internal void FocusCurrent()
        {
            Pane p = Current;
            if (p != null && !p.Renaming) p.List.Focus();
        }

        internal void RequestMenu(int index, Point screen)
        {
            Action<int, Point> h = MenuRequested;
            if (h != null) h(index, screen);
        }

#if DEV
        // Para o condutor de teste: as abas numa linha, a da frente entre colchetes.
        internal string Describe()
        {
            var parts = new List<string>();
            for (int i = 0; i < _tabs.Count; i++)
            {
                string s = TitleOf(i) + (_tabs[i].Pane == null ? " (não aberta)" : _tabs[i].Pane.WatchingForTest ? " (vigia; " : " (sem vigia; ") +
                    (_tabs[i].Pane == null ? "" : _tabs[i].Pane.List.ThumbBrief + ")");
                parts.Add(i == _tabs.Active ? "[" + s + "]" : s);
            }
            return _tabs.Count + (_tabs.Count == 1 ? " aba: " : " abas: ") + string.Join(" | ", parts) + "; fechadas=" + _closed.Count +
                "; faixa " + (_strip.Visible ? "à vista" : "escondida");
        }
#endif

        // ------------------------------------------------------------ por dentro

        TabInfo InfoOf(int i)
        {
            Tab t = _tabs[i];
            return t.Pane != null ? t.Pane.Snapshot() : t.Info.Clone();
        }

        Pane CreatePane()
        {
            var p = new Pane { Dock = DockStyle.Fill, Visible = false };
            p.Hosted = true;
            p.Highlighted = _highlighted;
            // o título da aba segue a pasta (e os resultados de uma busca)
            p.FolderChanged += delegate { _strip.Invalidate(); };
            p.Loaded += delegate { _strip.Invalidate(); };
            Controls.Add(p);
            Controls.SetChildIndex(p, 0);   // no encaixe, quem preenche o meio fica na frente da faixa
            if (_wire != null) _wire(p);
            return p;
        }

        // A aba deixa de ter painel: guarda o que é preciso para abri-la de novo e devolve o painel, para descartar.
        Pane Park(Tab t)
        {
            Pane p = t.Pane;
            if (p == null) return null;
            t.Info = p.Snapshot();
            t.History = p.History;
            t.Pane = null;
            return p;
        }

        void Discard(Pane p)
        {
            if (p == null) return;
            Action<Pane> h = PaneClosing;
            if (h != null) h(p);
            p.EndRename();
            Controls.Remove(p);
            p.Dispose();   // cancela a listagem ou a busca em andamento e solta o vigia da pasta
        }

        // Mostra a aba da frente (criando o painel dela na primeira vez) e esconde as outras.
        void Activate(bool focus)
        {
            Tab t = _tabs.Current;
            UiTrace.Begin(t.Pane == null ? "aba: criar e mostrar" : "aba: mostrar");
            SuspendLayout();
            try
            {
                if (t.Pane == null)
                {
                    t.Pane = CreatePane();
                    t.Pane.Open(t.Info, t.History);
                    t.History = null;
                }
                t.Pane.Visible = true;
                t.Pane.Unpark();   // estava atrás de outra: relê a pasta e volta a vigiá-la
                for (int i = 0; i < _tabs.Count; i++)
                {
                    Pane other = _tabs[i].Pane;
                    if (other == null || other == t.Pane) continue;
                    if (other.Visible) other.Visible = false;
                    other.Park();   // escondida, não segura a pasta (um pen drive pode ser ejetado)
                }
                SyncStrip();
            }
            finally
            {
                ResumeLayout(true);
                UiTrace.End();
            }
            if (focus) t.Pane.List.Focus();
            Quiet();
            Changed();
        }

        // Uma ação de aba que deu certo tira da barra de estado o aviso de uma que não tinha dado.
        void Quiet()
        {
            var form = FindForm() as MainForm;
            if (form == null) return;
            string s = form.StatusText;
            if (s == TabRules.TextLastTab || s == TabRules.TextNothingToReopen || s == TabRules.TextTooMany) form.Status(null);
        }

        void SyncStrip()
        {
            bool show = _tabs.Count > 1;
            if (_strip.Visible != show) _strip.Visible = show;
            _strip.TabsChanged();
        }

        void Changed()
        {
            Action h = TabsChanged;
            if (h != null) h();
        }

        void Say(string message)
        {
            var form = FindForm() as MainForm;
            if (form != null) form.Status(message);
        }

        // ------------------------------------------------------------ tema e desenho

        public void ApplyTheme(Color surface) { BackColor = Theme.P.Address; Invalidate(); }
        public Color Surface { get { return Theme.P.Address; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_highlighted || _tabDrop >= 0)
                using (var b = new SolidBrush(Theme.P.Blue)) e.Graphics.FillRectangle(b, 0, 0, Width, Padding.Top);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            FocusCurrent();
        }
    }

    // A faixa de abas de um painel, acima da barra de endereço. Clique traz a aba para a frente, o X e o clique do meio
    // fecham, arrastar muda a ordem, o botão direito abre o menu da aba e o + abre uma aba nova. Com abas demais para a
    // largura, elas ficam na largura mínima e duas setas rolam a faixa; a aba da frente fica sempre à vista.
    // As contas (largura, rolagem, aba sob o cursor, destino do arrasto) ficam em Core.TabRules.
    public sealed class PaneTabs : PControl
    {
        const string GlyphAdd = "", GlyphLeft = "", GlyphRight = "";
        const int PartNone = -1, PartNew = -2, PartLeft = -3, PartRight = -4;

        readonly PaneHost _host;
        readonly ToolTip _tip = new ToolTip();
        string _tipText = "";
        int _scroll;
        int _hover = PartNone;       // a aba (>= 0) ou a peça sob o cursor
        bool _hoverClose;            // sobre o X da aba _hover
        int _down = PartNone;        // onde o botão esquerdo desceu
        bool _downClose;
        int _downX;
        bool _dragging;
        int _dragIndex = -1;
        int _middle = -1;            // a aba em que o botão do meio desceu
        bool _cross;                 // a aba arrastada está sobre o outro painel
        // arquivos arrastados sobre a faixa
        string[] _filePaths;         // lidos uma vez, na entrada
        int _fileTab = -1;           // a aba sob os arquivos
        bool _fileOk;                // dá para soltar nela
        int _fileSince;              // desde quando estão parados sobre ela
        readonly Timer _hoverTimer = new Timer { Interval = 50 };

        struct Measure
        {
            public int Width;        // de cada aba
            public int Avail;        // espaço das abas
            public bool Over;        // não cabem: há setas
            public Rectangle New, Left, Right;
        }

        internal PaneTabs(PaneHost host)
        {
            _host = host;
            BackColor = Theme.P.Tabs;
            Height = Theme.S(Tuning.TabStripHeight);
            AllowDrop = true;
            _hoverTimer.Tick += delegate { HoverTick(); };
        }

        // ------------------------------------------------------------ arquivos arrastados sobre as abas

        // Parar ~600 ms sobre uma aba a traz para a frente (para soltar numa pasta dentro dela); soltar direto sobre a
        // aba copia ou move para a pasta dela, com as regras do soltar na lista (Pane.DropEffectInto).
        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            _filePaths = null;
            try
            {
                if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                    _filePaths = e.Data.GetData(DataFormats.FileDrop) as string[];
            }
            catch (Exception) { _filePaths = null; }   // quem arrasta não entregou os dados: recusa
            FileOver(e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            FileOver(e);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            EndFileDrag();
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            string dir;
            DragDropEffects effect = FileEffect(e, out dir);
            string[] paths = _filePaths;
            EndFileDrag();
            // mover: o próprio programa move e devolve "nada" a quem arrastou, como na lista
            e.Effect = effect == DragDropEffects.Copy ? DragDropEffects.Copy : DragDropEffects.None;
            if (effect == DragDropEffects.None) return;
            var form = FindForm() as MainForm;
            if (form == null) return;
            Commands.Drop(form, _host.Current, dir, paths, effect == DragDropEffects.Move);
        }

        // O efeito sob o cursor e a pasta de destino (a da aba), sem disco.
        DragDropEffects FileEffect(DragEventArgs e, out string dir)
        {
            dir = null;
            if (_filePaths == null || _filePaths.Length == 0) return DragDropEffects.None;
            bool close;
            int part = PartAt(PointToClient(new Point(e.X, e.Y)), out close);
            if (part < 0) return DragDropEffects.None;
            dir = _host.DropDirOf(part);
            if (dir == null) return DragDropEffects.None;
            if (CommandRules.IsDragged(_filePaths, dir)) return DragDropEffects.None;   // uma pasta na aba dela mesma
            return Pane.DropEffectInto(_filePaths, dir, e);
        }

        void FileOver(DragEventArgs e)
        {
            string dir;
            e.Effect = FileEffect(e, out dir);
            bool close;
            int part = _filePaths == null || _filePaths.Length == 0 ? PartNone : PartAt(PointToClient(new Point(e.X, e.Y)), out close);
            int tab = part >= 0 ? part : -1;
            bool ok = e.Effect != DragDropEffects.None;
            if (tab != _fileTab)
            {
                _fileTab = tab;
                _fileSince = Environment.TickCount;
                if (tab >= 0) _hoverTimer.Start(); else _hoverTimer.Stop();
                Invalidate();
            }
            if (ok != _fileOk) { _fileOk = ok; Invalidate(); }
        }

        void HoverTick()
        {
            if (_fileTab < 0 || _fileTab >= _host.Count) { _hoverTimer.Stop(); return; }
            if (!TabRules.HoverSwitches(_fileTab, _host.ActiveIndex, unchecked(Environment.TickCount - _fileSince))) return;
            _hoverTimer.Stop();
            _host.SelectTab(_fileTab);   // a faixa não rola por causa disto se a aba já estava à vista
        }

        void EndFileDrag()
        {
            _filePaths = null;
            _hoverTimer.Stop();
            if (_fileTab < 0 && !_fileOk) return;
            _fileTab = -1;
            _fileOk = false;
            Invalidate();
        }

        // Uma aba vinda do outro painel, com o cursor neste ponto da tela: o lugar em que entraria aqui.
        internal int CrossIndex(Point screen)
        {
            Measure m = Measured();
            return TabRules.CrossDropIndex(PointToClient(screen).X, _scroll, m.Width, _host.Count, Visible);
        }

        public override void ApplyTheme(Color surface) { BackColor = Theme.P.Tabs; Invalidate(); }
        public override Color Surface { get { return Theme.P.Tabs; } }

        Measure Measured()
        {
            var m = new Measure();
            int n = _host.Count, h = Height - 1;
            int plus = Theme.S(30), arrow = Theme.S(22);
            int min = Theme.S(Tuning.TabMinWidth), max = Theme.S(Tuning.TabMaxWidth);
            m.Avail = Math.Max(0, Width - plus);
            m.Width = TabRules.TabWidth(n, m.Avail, min, max);
            m.Over = n * m.Width > m.Avail;
            if (m.Over)
            {
                m.Avail = Math.Max(0, m.Avail - 2 * arrow);
                m.Width = min;
                m.Left = new Rectangle(m.Avail, 0, arrow, h);
                m.Right = new Rectangle(m.Avail + arrow, 0, arrow, h);
                m.New = new Rectangle(Width - plus, 0, plus, h);
            }
            else m.New = new Rectangle(n * m.Width, 0, plus, h);
            return m;
        }

        Rectangle TabRect(Measure m, int i)
        {
            return new Rectangle(i * m.Width - _scroll, 0, m.Width, Height - 1);
        }

        static Rectangle CloseRect(Rectangle tab)
        {
            int s = Theme.S(18);
            return new Rectangle(tab.Right - s - Theme.S(5), tab.Y + (tab.Height - s) / 2, s, s);
        }

        // A aba i, em coordenadas da faixa (o condutor de teste clica e arrasta por aqui).
        internal Rectangle TabBounds(int i)
        {
            return TabRect(Measured(), i);
        }

        // As abas mudaram: a rolagem é refeita para a da frente aparecer.
        internal void TabsChanged()
        {
            Measure m = Measured();
            _scroll = m.Over ? TabRules.Scroll(_host.Count, m.Width, m.Avail, _host.ActiveIndex, _scroll) : 0;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_host != null) TabsChanged();
        }

        // A aba ou a peça sob o ponto. close: sobre o X da aba.
        int PartAt(Point pt, out bool close)
        {
            close = false;
            if (pt.Y < 0 || pt.Y >= Height) return PartNone;
            Measure m = Measured();
            if (m.New.Contains(pt)) return PartNew;
            if (m.Over && m.Left.Contains(pt)) return PartLeft;
            if (m.Over && m.Right.Contains(pt)) return PartRight;
            if (pt.X >= m.Avail) return PartNone;
            int i = TabRules.IndexAt(pt.X, _scroll, m.Width, _host.Count);
            if (i < 0) return PartNone;
            close = _host.Count > 1 && CloseRect(TabRect(m, i)).Contains(pt);
            return i;
        }

        void SetHover(int part, bool close)
        {
            if (part == _hover && close == _hoverClose) return;
            _hover = part;
            _hoverClose = close;
            string tip = part >= 0 ? (close ? TabRules.TextTipClose : _host.TipOf(part)) : part == PartNew ? TabRules.TextTipNew : "";
            if (tip != _tipText)
            {
                _tipText = tip;
                _tip.SetToolTip(this, tip);
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_down >= 0 && !_downClose && (e.Button & MouseButtons.Left) != 0)
            {
                if (!_dragging && Math.Abs(e.X - _downX) >= Theme.S(Tuning.TabDragStartPx))
                {
                    _dragging = true;
                    _dragIndex = _host.ActiveIndex;   // o clique já a trouxe para a frente
                }
                if (_dragging)
                {
                    // sobre o outro painel: a aba muda de lado ao soltar
                    PaneHost other = _host.Sibling;
                    Point screen = PointToScreen(e.Location);
                    bool cross = other != null && other.Visible && other.RectangleToScreen(other.ClientRectangle).Contains(screen);
                    if (cross != _cross) { _cross = cross; Cursor = cross ? Cursors.Hand : Cursors.Default; }
                    if (other != null) other.SetTabDrop(cross ? other.CrossDropIndex(screen) : -1);
                    if (cross) return;
                    Measure m = Measured();
                    int to = TabRules.DragTarget(e.X, _scroll, m.Width, _host.Count, _dragIndex);
                    if (to != _dragIndex && _host.MoveTab(_dragIndex, to)) _dragIndex = to;
                    return;
                }
            }
            bool close;
            int part = PartAt(e.Location, out close);
            SetHover(part, close);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHover(PartNone, false);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            bool close;
            int part = PartAt(e.Location, out close);
            if (e.Button == MouseButtons.Middle) { _middle = part; return; }
            if (e.Button != MouseButtons.Left) return;
            _down = part;
            _downClose = close;
            _downX = e.X;
            _dragging = false;
            if (part >= 0 && !close) _host.SelectTab(part);
            else if (part == PartLeft || part == PartRight) ScrollBy(part == PartLeft ? -1 : 1);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool close;
            int part = PartAt(e.Location, out close);
            if (e.Button == MouseButtons.Middle)
            {
                int was = _middle;
                _middle = -1;
                if (part >= 0 && part == was) _host.CloseTab(part);
                return;
            }
            if (e.Button == MouseButtons.Right)
            {
                _host.RequestMenu(part >= 0 ? part : -1, PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int down = _down;
            bool downClose = _downClose, dragged = _dragging;
            int moving = _dragIndex;
            _down = PartNone;
            _downClose = _dragging = false;
            _dragIndex = -1;
            if (_cross)
            {
                _cross = false;
                Cursor = Cursors.Default;
                PaneHost other = _host.Sibling;
                int at = other != null ? other.TabDrop : -1;
                if (other != null) other.SetTabDrop(-1);
                if (dragged && at >= 0) { _host.MoveToSibling(moving, at); return; }
            }
            if (!dragged && part == down)
            {
                if (part >= 0 && close && downClose) { _host.CloseTab(part); return; }
                if (part == PartNew) { _host.NewTab(); return; }
            }
            _host.FocusCurrent();
            Invalidate();
        }

        // A captura do mouse se perdeu no meio de um arrasto (Alt+Tab, uma janela que apareceu): o botão não vai ser
        // solto aqui, então o arrasto termina sem efeito e a marca some do outro painel. No soltar de verdade a captura
        // também acaba, junto com o MouseUp; por isso a limpeza espera a mensagem terminar e só age se o MouseUp não
        // tiver tratado o arrasto (ele zera _down antes).
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || (_down == PartNone && !_dragging && !_cross)) return;
            try { BeginInvoke((Action)CancelDrag); }
            catch (InvalidOperationException) { CancelDrag(); }
        }

        void CancelDrag()
        {
            if (IsDisposed || Capture) return;   // a captura voltou: outro clique começou
            if (_down == PartNone && !_dragging && !_cross) return;   // o MouseUp já tratou
            _down = PartNone;
            _downClose = _dragging = false;
            _dragIndex = -1;
            if (_cross)
            {
                _cross = false;
                Cursor = Cursors.Default;
            }
            PaneHost other = _host.Sibling;
            if (other != null) other.SetTabDrop(-1);
            Invalidate();
        }

        // Duplo clique no espaço vazio da faixa: aba nova.
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            bool close;
            if (e.Button == MouseButtons.Left && PartAt(e.Location, out close) == PartNone) _host.NewTab();
        }

        void ScrollBy(int tabs)
        {
            Measure m = Measured();
            if (!m.Over) return;
            int most = Math.Max(0, _host.Count * m.Width - m.Avail);
            _scroll = Math.Max(0, Math.Min(most, _scroll + tabs * m.Width));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Palette p = Theme.P;
            g.Clear(BackColor);
            Measure m = Measured();
            int n = _host.Count, active = _host.ActiveIndex, bottom = Height - 1;
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, bottom, Width, bottom);
            Region old = g.Clip;
            g.SetClip(new Rectangle(0, 0, m.Avail, Height));
            for (int i = 0; i < n; i++)
            {
                Rectangle r = TabRect(m, i);
                if (r.Right <= 0 || r.Left >= m.Avail) continue;
                bool sel = i == active, hot = i == _hover || i == _fileTab;
                if (sel)
                {
                    // a aba da frente tem o fundo da barra de endereço e encosta nela (sem a linha de baixo)
                    using (var b = new SolidBrush(p.Address)) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height + 1);
                    using (var pen = new Pen(p.Border))
                    {
                        if (r.X > 0) g.DrawLine(pen, r.X, r.Y, r.X, bottom);
                        g.DrawLine(pen, r.Right - 1, r.Y, r.Right - 1, bottom);
                    }
                }
                else
                {
                    if (hot)
                        using (var b = new SolidBrush(Theme.Mix(BackColor, p.CardHi, 0.7f))) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height);
                    // um risco curto separa duas abas de trás
                    if (i + 1 != active && i + 1 < n)
                        using (var pen = new Pen(p.Border)) g.DrawLine(pen, r.Right - 1, r.Y + Theme.S(7), r.Right - 1, r.Bottom - Theme.S(7));
                }
                bool showClose = n > 1 && (sel || hot);
                Rectangle c = CloseRect(r);
                int padL = Theme.S(10);
                int textRight = showClose ? c.Left - Theme.S(2) : r.Right - Theme.S(8);
                var tr = new Rectangle(r.X + padL, r.Y, Math.Max(0, textRight - r.X - padL), r.Height);
                Theme.Text(g, _host.TitleOf(i), sel ? Theme.Semi(9.5f) : Theme.F(9.5f), sel ? p.Text : p.Text2, tr,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                if (showClose)
                {
                    bool over = hot && _hoverClose;
                    if (over)
                    {
                        Theme.Hq(g);
                        Theme.FillRound(g, sel ? p.CardHi : Theme.Mix(BackColor, p.Text3, 0.35f), new RectangleF(c.X, c.Y, c.Width, c.Height), Theme.Sf(4));
                    }
                    Theme.Glyph(g, G.Close, 6.5f, over ? p.Text : p.Text2, c);
                }
            }
            // arquivos sobre uma aba em que dá para soltar: a moldura azul do destino
            if (_fileTab >= 0 && _fileTab < n && _fileOk)
            {
                Rectangle r = TabRect(m, _fileTab);
                using (var pen = new Pen(p.Blue, Math.Max(1f, Theme.Sf(2)))) g.DrawRectangle(pen, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 2);
            }
            // uma aba do outro painel sendo arrastada para cá: o risco azul no lugar em que ela entra
            int drop = _host.TabDrop;
            if (drop >= 0)
            {
                int x = Math.Max(1, Math.Min(m.Avail - 2, drop * m.Width - _scroll));
                using (var pen = new Pen(p.Blue, Math.Max(2f, Theme.Sf(3)))) g.DrawLine(pen, x, 2, x, bottom - 1);
            }
            g.Clip = old;
            old.Dispose();
            if (m.Over)
            {
                int most = Math.Max(0, n * m.Width - m.Avail);
                Button(g, m.Left, GlyphLeft, PartLeft, _scroll > 0);
                Button(g, m.Right, GlyphRight, PartRight, _scroll < most);
            }
            Button(g, m.New, GlyphAdd, PartNew, true);
        }

        void Button(Graphics g, Rectangle r, string glyph, int part, bool enabled)
        {
            Palette p = Theme.P;
            if (enabled && _hover == part)
            {
                Theme.Hq(g);
                var f = new RectangleF(r.X + Theme.S(3), r.Y + Theme.S(4), r.Width - Theme.S(6), r.Height - Theme.S(8));
                Theme.FillRound(g, Theme.Mix(BackColor, p.CardHi, 0.7f), f, Theme.Sf(4));
            }
            Theme.Glyph(g, glyph, 8f, enabled ? p.Text2 : p.Text3, r);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tip.Dispose();
                _hoverTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
