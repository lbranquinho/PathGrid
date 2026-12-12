using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Barra de endereço do painel: voltar, avançar e subir; a trilha clicável ("Este Computador › C: › Windows"); o selo
    // da velocidade USB. Ctrl+L ou clique na área vazia troca a trilha por uma caixa de texto com sugestões de subpastas.
    public sealed class AddressBar : PControl
    {
        public event Action<string> NavigateRequested;   // o texto digitado ou o caminho do trecho clicado
        public event Action BackClicked, ForwardClicked, UpClicked;
        public event Action EditClosed;                  // a caixa de texto fechou sem navegar (Esc)

        public const string ComputerName = "Este Computador";

        // De onde vêm as sugestões de subpastas (lidas numa thread).
        public ILocation Provider = FsLocation.Instance;
        public bool ShowHidden;   // as sugestões seguem o painel: sem ocultos e de sistema quando eles estão escondidos

        sealed class Seg
        {
            public string Text, Path;   // Path null: "…" (trechos escondidos por falta de espaço)
            public Rectangle R;
            public bool Last;
        }

        readonly PButton _back, _forward, _up;
        readonly TextBox _box;
        readonly Badge _badge;
        readonly ToolTip _tips = new ToolTip();
        readonly List<Seg> _segs = new List<Seg>();
        string _path = "";
        int _hover = -1;
        bool _editing;
        Rectangle _field;

        // sugestões: a pasta cujas subpastas estão em _sugNames; null enquanto a leitura não volta
        ListBox _suggest;
        string _sugDir;
        List<string> _sugNames;
        CancellationTokenSource _sugCts;
        int _sugGen;

        public AddressBar()
        {
            BackColor = Theme.P.Address;
            Height = Theme.S(44);
            _back = NavButton(G.Back, "Voltar (Alt+←)", delegate { Raise(BackClicked); });
            _forward = NavButton(G.Forward, "Avançar (Alt+→)", delegate { Raise(ForwardClicked); });
            _up = NavButton(G.Up, "Subir (Backspace)", delegate { Raise(UpClicked); });
            _badge = new Badge { Visible = false };
            Controls.Add(_badge);
            _box = new PTextBox(Theme.F(9.5f))
            {
                BorderStyle = BorderStyle.None,
                Visible = false,
                BackColor = Theme.P.Input,
                ForeColor = Theme.P.Text
            };
            _box.TextChanged += delegate { UpdateSuggest(); };
            _box.Leave += delegate { BeginInvokeSafe(delegate { if (_editing && !_box.Focused && !(_suggest != null && _suggest.Focused)) CloseEdit(false); }); };
            Controls.Add(_box);
        }

        PButton NavButton(string glyph, string tip, EventHandler click)
        {
            var b = new PButton("", BtnKind.Ghost, glyph) { TabStop = false };
            b.Size = new Size(Theme.S(30), Theme.S(30));
            b.Click += click;
            _tips.SetToolTip(b, tip);
            Controls.Add(b);
            return b;
        }

        static void Raise(Action a) { if (a != null) a(); }

        // ------------------------------------------------------------ API

        public string Path
        {
            get { return _path; }
            set
            {
                _path = value ?? "";
                LayoutTrail();
                Invalidate();
            }
        }

        public bool Editing { get { return _editing; } }

        public void SetButtons(bool back, bool forward, bool up)
        {
            _back.Enabled = back;
            _forward.Enabled = forward;
            _up.Enabled = up;
        }

        // null ou IsUsb falso: sem selo.
        public void SetBadge(UsbLink link)
        {
            if (link == null || !link.IsUsb)
            {
                _badge.Visible = false;
                _tips.SetToolTip(_badge, null);
            }
            else
            {
                bool slow = link.SpeedCode <= 2;
                _badge.Text = link.Label ?? "USB";
                _badge.Slow = slow;
                _badge.Width = TextRenderer.MeasureText(_badge.Text, Theme.Semi(8.5f)).Width + Theme.S(18);
                _badge.Visible = true;
                _tips.SetToolTip(_badge, slow && link.PortHasUsb3
                    ? "Esta porta aceita USB 3. O cabo ou o aparelho está limitando a velocidade." : null);
            }
            PerformLayout();
            Invalidate();
        }

        public void BeginEdit()
        {
            if (_editing) { _box.Focus(); _box.SelectAll(); return; }
            _editing = true;
            _hover = -1;
            _box.Text = _path;
            _box.Visible = true;
            _box.Focus();
            _box.SelectAll();
            Invalidate();
        }

        void CloseEdit(bool navigated)
        {
            if (!_editing) return;
            _editing = false;
            _sugGen++;
            if (_sugCts != null) { _sugCts.Cancel(); _sugCts = null; }
            _sugDir = null;
            _sugNames = null;
            HideSuggest();
            bool hadFocus = _box.Focused;
            _box.Visible = false;
            Invalidate();
            if (!navigated && hadFocus) Raise(EditClosed);
        }

        // ------------------------------------------------------------ disposição

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_box == null) return;   // ainda no construtor
            int pad = Theme.S(6), gap = Theme.S(2), bh = Theme.S(30);
            int y = (Height - bh) / 2;
            int x = pad;
            foreach (PButton b in new[] { _back, _forward, _up })
            {
                b.Bounds = new Rectangle(x, y, bh, bh);
                x += bh + gap;
            }
            x += Theme.S(4);
            _field = new Rectangle(x, y, Math.Max(0, Width - x - pad), bh);
            int bw = _badge.Visible ? _badge.Width : 0;
            if (_badge.Visible)
                _badge.Bounds = new Rectangle(_field.Right - Theme.S(4) - bw, _field.Y + (bh - Theme.S(22)) / 2, bw, Theme.S(22));
            int boxH = _box.PreferredHeight;
            _box.Bounds = new Rectangle(_field.X + Theme.S(10), _field.Y + (bh - boxH) / 2,
                Math.Max(0, _field.Width - Theme.S(20) - (bw > 0 ? bw + Theme.S(6) : 0)), boxH);
            LayoutTrail();
            if (_suggest != null && _suggest.Visible) PlaceSuggest(_suggest.Items.Count);
        }

        // Trechos da trilha; sem espaço, os da esquerda saem e um "…" fica no lugar deles.
        void LayoutTrail()
        {
            if (_badge == null) return;   // ainda no construtor
            _segs.Clear();
            var parts = new List<Seg> { new Seg { Text = ComputerName, Path = "" } };
            if (_path.Length > 0)
            {
                var chain = new List<string>();
                for (string p = _path; !string.IsNullOrEmpty(p) && chain.Count < 512; p = PathUtil.Parent(p)) chain.Add(p);
                chain.Reverse();
                foreach (string p in chain)
                {
                    bool root = PathUtil.Parent(p) == "";
                    parts.Add(new Seg { Text = DevicePath.IsRoot(p) ? DevicePath.RootLabel : root ? p.TrimEnd('\\') : PathUtil.Name(p), Path = p });
                }
            }
            parts[parts.Count - 1].Last = true;

            Font f = Theme.F(9.5f), fl = Theme.Semi(9.5f);
            int segPad = Theme.S(7), sep = Theme.S(16);
            int left = _field.X + Theme.S(4);
            int right = _field.Right - Theme.S(4) - (_badge.Visible ? _badge.Width + Theme.S(6) : 0);
            int avail = Math.Max(0, right - left);
            var widths = new int[parts.Count];
            for (int i = 0; i < parts.Count; i++)
                widths[i] = TextRenderer.MeasureText(parts[i].Text, parts[i].Last ? fl : f, Size.Empty, TextFormatFlags.NoPadding).Width + 2 * segPad;
            int ellipsisW = TextRenderer.MeasureText("…", f, Size.Empty, TextFormatFlags.NoPadding).Width + 2 * segPad;

            int first = 0, total = 0;
            for (int i = 0; i < parts.Count; i++) total += widths[i] + (i > 0 ? sep : 0);
            while (total > avail && first < parts.Count - 1)
            {
                total -= widths[first] + sep;
                if (first == 0) total += ellipsisW + sep;
                first++;
            }

            int x = left, h = Theme.S(24), y = _field.Y + (_field.Height - h) / 2;
            if (first > 0)
            {
                _segs.Add(new Seg { Text = "…", Path = null, R = new Rectangle(x, y, ellipsisW, h) });
                x += ellipsisW + sep;
            }
            for (int i = first; i < parts.Count; i++)
            {
                int w = Math.Min(widths[i], Math.Max(0, right - x));
                parts[i].R = new Rectangle(x, y, w, h);
                _segs.Add(parts[i]);
                x += w + sep;
            }
        }

        // ------------------------------------------------------------ desenho

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Palette p = Theme.P;
            g.Clear(BackColor);
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
            if (_field.Width <= 0) return;
            Theme.Hq(g);
            var fr = new RectangleF(_field.X + 0.5f, _field.Y + 0.5f, _field.Width - 1, _field.Height - 1);
            Theme.FillRound(g, p.Input, fr, Theme.Sf(6));
            Theme.DrawRound(g, _editing ? p.Blue : p.Border, fr, Theme.Sf(6), _editing ? Theme.Sf(1.5f) : 1f);
            if (_editing) return;

            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            for (int i = 0; i < _segs.Count; i++)
            {
                Seg s = _segs[i];
                if (i == _hover && s.Path != null) Theme.FillRound(g, p.CardHi, s.R, Theme.Sf(4));
                Theme.Text(g, s.Text, s.Last ? Theme.Semi(9.5f) : Theme.F(9.5f), s.Last ? p.Text : p.Text2, s.R, flags);
                if (i < _segs.Count - 1)
                    Theme.Text(g, "›", Theme.F(10f), p.Text3,
                        new Rectangle(s.R.Right, s.R.Y - Theme.S(1), Theme.S(16), s.R.Height), flags);
            }
        }

        public override void ApplyTheme(Color surface)
        {
            BackColor = Theme.P.Address;
            Invalidate();
        }

        public override Color Surface { get { return Theme.P.Address; } }

        // ------------------------------------------------------------ mouse

        int HitSeg(Point pt)
        {
            for (int i = 0; i < _segs.Count; i++)
                if (_segs[i].R.Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_editing) return;
            int h = HitSeg(e.Location);
            if (h >= 0 && _segs[h].Path == null) h = -1;
            Cursor = h >= 0 ? Cursors.Hand : (_field.Contains(e.Location) ? Cursors.IBeam : Cursors.Default);
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || _editing) return;
            int h = HitSeg(e.Location);
            if (h >= 0 && _segs[h].Path != null)
            {
                Action<string> nav = NavigateRequested;
                if (nav != null) nav(_segs[h].Path);
            }
            else if (_field.Contains(e.Location)) BeginEdit();
        }

        // ------------------------------------------------------------ teclado da caixa

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_editing && (_box.Focused || (_suggest != null && _suggest.Focused)))
            {
                bool listed = _suggest != null && _suggest.Visible && _suggest.Items.Count > 0;
                switch (keyData)
                {
                    case Keys.Escape:
                        CloseEdit(false);
                        return true;
                    case Keys.Enter:
                        Go(listed && _suggest.SelectedIndex >= 0 ? (string)_suggest.SelectedItem : null);
                        return true;
                    case Keys.Down:
                    case Keys.Up:
                        if (!listed) break;
                        int n = _suggest.Items.Count, i = _suggest.SelectedIndex;
                        i = keyData == Keys.Down ? (i + 1) % n : (i <= 0 ? n - 1 : i - 1);
                        _suggest.SelectedIndex = i;
                        return true;
                    case Keys.Tab:
                        if (!listed) break;
                        string name = (string)(_suggest.SelectedIndex >= 0 ? _suggest.SelectedItem : _suggest.Items[0]);
                        _box.Text = _sugDir + name + "\\";
                        _box.SelectionStart = _box.Text.Length;
                        _box.Focus();
                        return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // name: a sugestão escolhida (null = o texto da caixa).
        void Go(string name)
        {
            string target = name != null ? _sugDir + name : _box.Text;
            CloseEdit(true);
            Action<string> nav = NavigateRequested;
            if (nav != null) nav(target);
        }

        // ------------------------------------------------------------ sugestões

        // "C:\Win" → subpastas de "C:\" que começam com "Win". A pasta é lida numa thread, uma vez por pasta.
        void UpdateSuggest()
        {
            if (!_editing) return;
            string t = _box.Text;
            int cut = t.LastIndexOf('\\');
            bool rooted = (t.Length >= 3 && t[1] == ':' && t[2] == '\\') || t.StartsWith(@"\\") || DevicePath.Is(t);
            if (cut < 0 || !rooted) { HideSuggest(); return; }
            string dir = t.Substring(0, cut + 1), prefix = t.Substring(cut + 1);
            if (!string.Equals(dir, _sugDir, StringComparison.OrdinalIgnoreCase))
            {
                _sugDir = dir;
                _sugNames = null;
                HideSuggest();
                Fetch(dir);
                return;
            }
            if (_sugNames == null) return;   // ainda lendo
            var hits = new List<string>();
            foreach (string n in _sugNames)
            {
                if (n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !string.Equals(n, prefix, StringComparison.OrdinalIgnoreCase))
                {
                    // os nomes já vêm ordenados: corta depois de comparar, para a lista nunca receber milhares
                    hits.Add(n);
                    if (hits.Count == Tuning.SuggestListMax) break;
                }
            }
            if (hits.Count == 0) { HideSuggest(); return; }
            ShowSuggest(hits);
        }

        void Fetch(string dir)
        {
            if (_sugCts != null) _sugCts.Cancel();
            var cts = new CancellationTokenSource();
            _sugCts = cts;
            int gen = ++_sugGen;
            ILocation loc = DevicePath.Is(dir) ? DeviceRules.LocationOf(dir) : Provider;
            bool hidden = ShowHidden;
            Starter.Shared.Run(delegate
            {
                var names = new List<string>();
                try
                {
                    loc.List(dir, delegate(IList<Item> chunk)
                    {
                        foreach (Item it in chunk)
                        {
                            if (!it.IsDir || PathUtil.IsTempName(it.Name)) continue;
                            if (!hidden && (it.Flags & (ItemFlags.Hidden | ItemFlags.System)) != 0) continue;
                            names.Add(it.Name);
                        }
                    }, cts.Token);
                }
                catch (Exception) { }   // pasta que não existe ou não abre: sem sugestões
                if (cts.IsCancellationRequested) return;
                names.Sort(StringComparer.OrdinalIgnoreCase);
                BeginInvokeSafe(delegate
                {
                    if (gen != _sugGen || !_editing) return;
                    _sugNames = names;
                    UpdateSuggest();
                });
            });
        }

        void ShowSuggest(List<string> names)
        {
            Control host = Parent;
            if (host == null) return;
            if (_suggest == null)
            {
                _suggest = new ListBox
                {
                    BorderStyle = BorderStyle.FixedSingle,
                    IntegralHeight = false,
                    Font = Theme.F(9.5f),
                    TabStop = false,
                    BackColor = Theme.P.Card,
                    ForeColor = Theme.P.Text,
                    DrawMode = DrawMode.OwnerDrawFixed
                };
                _suggest.ItemHeight = Theme.S(26);
                _suggest.DrawItem += DrawSuggestion;
                _suggest.MouseClick += delegate(object s, MouseEventArgs e)
                {
                    int i = _suggest.IndexFromPoint(e.Location);
                    if (i >= 0) Go((string)_suggest.Items[i]);
                };
                host.Controls.Add(_suggest);
                Theme.NativeTheme(_suggest);
            }
            _suggest.BeginUpdate();
            _suggest.Items.Clear();
            foreach (string n in names) _suggest.Items.Add(n);
            _suggest.EndUpdate();
            PlaceSuggest(Math.Min(names.Count, Tuning.SuggestMax));   // mais que isso: a lista rola
            _suggest.Visible = true;
            _suggest.BringToFront();
        }

        void PlaceSuggest(int count)
        {
            _suggest.Bounds = new Rectangle(Left + _field.X, Top + _field.Bottom + Theme.S(2), Math.Min(_field.Width, Theme.S(420)),
                _suggest.ItemHeight * Math.Max(1, count) + 2);
        }

        void DrawSuggestion(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Palette p = Theme.P;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? p.CardHi : p.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            Rectangle r = e.Bounds;
            Theme.Glyph(e.Graphics, G.Folder, 10f, p.Text2, new Rectangle(r.X + Theme.S(6), r.Y, Theme.S(20), r.Height));
            Theme.Text(e.Graphics, (string)_suggest.Items[e.Index], Theme.F(9.5f), p.Text,
                new Rectangle(r.X + Theme.S(32), r.Y, r.Width - Theme.S(38), r.Height),
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }

        void HideSuggest()
        {
            if (_suggest != null && _suggest.Visible) _suggest.Visible = false;
        }

        void BeginInvokeSafe(Action a)
        {
            try
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke(a);
            }
            catch (InvalidOperationException) { }   // a janela fechou no meio do caminho
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_sugCts != null) _sugCts.Cancel();
                _tips.Dispose();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------ selo USB

        sealed class Badge : PControl
        {
            public bool Slow;

            public Badge() { BackColor = Theme.P.Input; }

            public override void ApplyTheme(Color surface) { BackColor = Theme.P.Input; Invalidate(); }

            protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                Theme.Hq(g);
                Color c = Slow ? Theme.P.Warn : Theme.P.Text2;
                var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                Theme.FillRound(g, Theme.Alpha(c, 28), r, Height / 2f);
                Theme.DrawRound(g, Theme.Alpha(c, 150), r, Height / 2f, 1f);
                Theme.Text(g, Text, Theme.Semi(8.5f), c, new Rectangle(0, 0, Width, Height),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }
}
