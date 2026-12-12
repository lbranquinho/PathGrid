using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Base dos controles desenhados à mão.
    public class PControl : Control, IThemed
    {
        public PControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.P.Bg;
        }

        public virtual void ApplyTheme(Color surface) { BackColor = surface; Invalidate(); }
        public virtual Color Surface { get { return BackColor; } }

        protected bool Hover, Down;
        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Down = false; Invalidate(); base.OnMouseUp(e); }
    }

    public enum BtnKind { Primary, Secondary, Outline, Danger, Ghost }

    public class PButton : PControl
    {
        public BtnKind Kind = BtnKind.Primary;
        public string Glyph;
        bool _busy;

        public PButton(string text, BtnKind kind, string glyph)
        {
            Text = text;
            Kind = kind;
            Glyph = glyph;
            Cursor = Cursors.Hand;
            Height = Theme.S(36);
            Width = PreferredWidth;
            TabStop = true;
        }

        public int PreferredWidth
        {
            get
            {
                if (string.IsNullOrEmpty(Text)) return Theme.S(36);
                int w = TextRenderer.MeasureText(Text, Theme.Semi(9.5f)).Width + Theme.S(32);
                if (!string.IsNullOrEmpty(Glyph)) w += Theme.S(24);
                return Math.Max(w, Theme.S(90));
            }
        }

        string _busyText;

        // Mostra "Aguarde..." (ou BusyText) e bloqueia cliques enquanto uma tarefa roda.
        public bool Busy
        {
            get { return _busy; }
            set { _busy = value; if (!value) _busyText = null; Enabled = !value; Invalidate(); }
        }

        public string BusyText
        {
            get { return _busyText; }
            set { _busyText = value; Invalidate(); }
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Hq(g);
            g.Clear(BackColor);
            Palette p = Theme.P;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = Theme.Sf(8);
            Color fore = p.Text;
            switch (Kind)
            {
                case BtnKind.Primary:
                case BtnKind.Danger:
                {
                    Color fill = Kind == BtnKind.Primary ? p.Blue : p.Danger;
                    fore = Color.White;
                    if (!Enabled)
                    {
                        // o texto sai pelo GDI, que ignora transparência: apagado é misturar fundo e texto com o que está atrás
                        fill = Theme.Mix(fill, BackColor, 0.55f);
                        fore = Theme.Mix(Color.White, fill, 0.45f);
                    }
                    else if (Hover)
                        fill = Kind == BtnKind.Primary ? Theme.Mix(fill, Color.White, Down ? 0.2f : 0.1f) : Theme.Mix(fill, Color.White, 0.12f);
                    Theme.FillRound(g, fill, r, rad);
                    break;
                }
                case BtnKind.Secondary:
                    // sem borda: um preenchimento discreto já diz que é botão
                    Theme.FillRound(g, Theme.Mix(BackColor, p.Text, Hover ? (Down ? 0.2f : 0.14f) : 0.08f), r, rad);
                    break;
                case BtnKind.Outline:
                    Theme.FillRound(g, Hover ? Theme.Alpha(p.Blue, 30) : Theme.Alpha(p.Blue, 10), r, rad);
                    Theme.DrawRound(g, Theme.Alpha(p.Blue, Hover ? 230 : 150), r, rad, Theme.Sf(1.2f));
                    fore = p.Dark ? Theme.Mix(p.Blue, Color.White, 0.35f) : p.Blue;
                    break;
                case BtnKind.Ghost:
                    if (Hover) Theme.FillRound(g, Theme.Mix(BackColor, p.Text, Down ? 0.16f : 0.1f), r, rad);
                    fore = p.Text2;
                    break;
            }
            // o texto sai pelo GDI, que ignora transparência: nos botões sem fundo cheio, apagado é misturar com o fundo
            if (!Enabled && Kind != BtnKind.Primary && Kind != BtnKind.Danger) fore = Theme.Mix(fore, BackColor, 0.6f);
            string text = _busy ? (_busyText ?? "Aguarde...") : Text;
            if (string.IsNullOrEmpty(text))
            {
                if (!string.IsNullOrEmpty(Glyph)) Theme.Glyph(g, Glyph, 12f, fore, new Rectangle(0, 0, Width, Height));
            }
            else
            {
                Size ts = TextRenderer.MeasureText(text, Theme.Semi(9.5f));
                int gw = string.IsNullOrEmpty(Glyph) ? 0 : Theme.S(22);
                int x = (Width - ts.Width - gw) / 2;
                if (gw > 0) Theme.Glyph(g, Glyph, 11f, fore, new Rectangle(x, 0, Theme.S(18), Height));
                Theme.Text(g, text, Theme.Semi(9.5f), fore, new Rectangle(x + gw, 0, ts.Width + 4, Height), TextFormatFlags.VerticalCenter);
            }
        }
    }

    // Caixa de marcar (ou opção de uma escolha, com Radio) desenhada no tema.
    public sealed class PCheck : PControl
    {
        public readonly bool Radio;
        bool _checked;

        public event EventHandler CheckedChanged;

        public PCheck(string text, bool radio)
        {
            Text = text;
            Radio = radio;
            TabStop = true;
            Cursor = Cursors.Hand;
            Height = Theme.S(26);
            Width = PreferredWidth;
        }

        public int PreferredWidth { get { return Theme.S(26) + TextRenderer.MeasureText(Text ?? "", Theme.F(9.5f)).Width + Theme.S(8); } }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            Focus();
            Checked = Radio || !Checked;
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Theme.Hq(g);
            Palette p = Theme.P;
            int box = Theme.S(16);
            var r = new RectangleF(Theme.S(2) + 0.5f, (Height - box) / 2 + 0.5f, box - 1, box - 1);
            Color edge = _checked ? p.Blue : Hover ? p.Text2 : p.Text3;
            if (Radio)
            {
                using (var pen = new Pen(edge, Theme.Sf(1.4f))) g.DrawEllipse(pen, r);
                if (_checked)
                {
                    float d = box * 0.5f;
                    using (var b = new SolidBrush(p.Blue)) g.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                }
            }
            else if (_checked)
            {
                Theme.FillRound(g, p.Blue, r, Theme.Sf(3));
                Theme.Glyph(g, G.Check, 8.5f, Color.White, Rectangle.Round(r));
            }
            else Theme.DrawRound(g, edge, r, Theme.Sf(3), Theme.Sf(1.4f));
            var tr = new Rectangle(Theme.S(26), 0, Width - Theme.S(26), Height);
            Theme.Text(g, Text ?? "", Theme.F(9.5f), Enabled ? p.Text : p.Text3, tr, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (Focused)
            {
                // o foco do teclado: um traço sob o texto
                int w = Math.Min(tr.Width, TextRenderer.MeasureText(Text ?? "", Theme.F(9.5f)).Width);
                using (var pen = new Pen(Theme.Alpha(p.Blue, 200), Theme.Sf(1)))
                    g.DrawLine(pen, tr.X, Height - Theme.S(3), tr.X + w, Height - Theme.S(3));
            }
        }
    }

    // Abas desenhadas: o título de cada uma; a escolhida sublinhada em azul.
    public sealed class TabStrip : PControl
    {
        string[] _titles = new string[0];
        int _selected, _hover = -1;

        public event EventHandler SelectedChanged;

        public TabStrip()
        {
            TabStop = true;
            Height = Theme.S(36);
        }

        public void SetTitles(string[] titles)
        {
            _titles = titles ?? new string[0];
            Invalidate();
        }

        public int Selected
        {
            get { return _selected; }
            set
            {
                if (value < 0 || value >= _titles.Length || value == _selected) return;
                _selected = value;
                Invalidate();
                if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
            }
        }

        Rectangle TabRect(int i)
        {
            int x = 0;
            for (int k = 0; k < _titles.Length; k++)
            {
                int w = TextRenderer.MeasureText(_titles[k], Theme.Semi(10f)).Width + Theme.S(28);
                if (k == i) return new Rectangle(x, 0, w, Height - 1);
                x += w + Theme.S(2);
            }
            return Rectangle.Empty;
        }

        int At(Point pt)
        {
            for (int i = 0; i < _titles.Length; i++)
                if (TabRect(i).Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = At(e.Location);
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = At(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0) Selected = i;
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Left || keyData == Keys.Right || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Selected = Math.Max(0, _selected - 1);
            else if (e.KeyCode == Keys.Right) Selected = Math.Min(_titles.Length - 1, _selected + 1);
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Theme.Hq(g);
            Palette p = Theme.P;
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
            for (int i = 0; i < _titles.Length; i++)
            {
                Rectangle r = TabRect(i);
                bool sel = i == _selected;
                if (i == _hover && !sel) Theme.FillRound(g, Theme.Mix(BackColor, p.CardHi, 0.6f), new RectangleF(r.X, r.Y + Theme.S(3), r.Width, r.Height - Theme.S(6)), Theme.Sf(5));
                Theme.Text(g, _titles[i], Theme.Semi(10f), sel ? p.Text : p.Text2, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                if (sel)
                {
                    int lw = r.Width - Theme.S(16);
                    Theme.FillRound(g, p.Blue, new RectangleF(r.X + (r.Width - lw) / 2, Height - Theme.S(3), lw, Theme.S(3)), Theme.Sf(1.5f));
                    if (Focused)
                        using (var pen = new Pen(Theme.Alpha(p.Blue, 160)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot })
                            g.DrawRectangle(pen, r.X + 2, r.Y + 2, r.Width - 5, r.Height - Theme.S(6));
                }
            }
        }
    }

    // Uma coluna de GridList. Colunas vizinhas com o mesmo Group ganham um título comum numa linha acima.
    public sealed class GridColumn
    {
        public string Group, Title;
        public int Width;       // 0: ocupa o que sobra (uma só)
        public bool Right;      // alinhada à direita
        public bool Path;       // reticências no meio do caminho, para o nome do arquivo aparecer
        public bool Main;       // texto principal (as outras em Text2)
    }

    // Lista de texto com colunas e seleção múltipla (clique, Ctrl, Shift, setas, Ctrl+A), desenhada no tema. Só desenha
    // as linhas visíveis.
    public sealed class GridList : PControl
    {
        readonly List<GridColumn> _cols = new List<GridColumn>();
        List<string[]> _rows = new List<string[]>();
        readonly HashSet<int> _sel = new HashSet<int>();
        int _anchor = -1, _focus = -1, _scroll, _thumbGrab = -1;
        public string EmptyText = "";
        public bool Selectable = true;

        // A cor de uma célula (linha, coluna) pelo papel de Theme.LabelColor ("danger", "3"...); null: a cor de sempre.
        public Func<int, int, string> CellRole;
        // O texto da dica da linha sob o mouse (null: sem dica). Serve para ler inteiro o que a coluna corta.
        public Func<int, string> RowTip;
        ToolTip _tip;
        int _tipRow = -1;

        public event EventHandler SelectionChanged;

        public GridList()
        {
            TabStop = true;
            BackColor = Theme.P.Input;
        }

        public IList<GridColumn> Columns { get { return _cols; } }
        public int RowCount { get { return _rows.Count; } }

        public override void ApplyTheme(Color surface) { BackColor = Theme.P.Input; Invalidate(); }

        bool Grouped
        {
            get
            {
                foreach (GridColumn c in _cols) if (c.Group != null) return true;
                return false;
            }
        }

        int HeaderH { get { return Grouped ? Theme.S(48) : Theme.S(28); } }
        static int RowH { get { return Theme.S(26); } }
        int ViewH { get { return Math.Max(0, Height - HeaderH - 1); } }
        int ContentH { get { return _rows.Count * RowH; } }
        bool Scrolls { get { return ContentH > ViewH; } }
        int BarW { get { return Theme.S(12); } }

        // Troca as linhas; selected: os índices que ficam selecionados.
        public void SetRows(List<string[]> rows, ICollection<int> selected)
        {
            _rows = rows ?? new List<string[]>();
            _tipRow = -1;   // a próxima passada do mouse lê o texto novo
            _sel.Clear();
            if (Selectable && selected != null)
                foreach (int i in selected)
                    if (i >= 0 && i < _rows.Count) _sel.Add(i);
            if (_focus >= _rows.Count) _focus = _rows.Count - 1;
            if (_anchor >= _rows.Count) _anchor = -1;
            ClampScroll();
            Invalidate();
            Raise();
        }

        public List<int> SelectedIndices
        {
            get
            {
                var l = new List<int>(_sel);
                l.Sort();
                return l;
            }
        }

        public void SelectAll()
        {
            if (!Selectable) return;
            for (int i = 0; i < _rows.Count; i++) _sel.Add(i);
            Invalidate();
            Raise();
        }

        void Raise()
        {
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        void ClampScroll()
        {
            _scroll = Math.Max(0, Math.Min(_scroll, ContentH - ViewH));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
        }

        void EnsureVisible(int row)
        {
            if (row < 0) return;
            int top = row * RowH;
            if (top < _scroll) _scroll = top;
            else if (top + RowH > _scroll + ViewH) _scroll = top + RowH - ViewH;
            ClampScroll();
        }

        int RowAt(int y)
        {
            if (y < HeaderH) return -1;
            int r = (y - HeaderH + _scroll) / RowH;
            return r >= 0 && r < _rows.Count ? r : -1;
        }

        Rectangle Thumb()
        {
            int track = ViewH - Theme.S(4);
            int thumb = Math.Max(Theme.S(20), track * ViewH / Math.Max(1, ContentH));
            int max = Math.Max(1, ContentH - ViewH);
            int y = HeaderH + Theme.S(2) + (track - thumb) * _scroll / max;
            return new Rectangle(Width - BarW, y, BarW, thumb);
        }

        // Clique: só a linha; Ctrl: soma ou tira; Shift: da âncora até ela.
        void Pick(int row, bool ctrl, bool shift)
        {
            if (row < 0 || !Selectable) return;
            if (shift && _anchor >= 0)
            {
                if (!ctrl) _sel.Clear();
                for (int i = Math.Min(_anchor, row); i <= Math.Max(_anchor, row); i++) _sel.Add(i);
            }
            else if (ctrl)
            {
                if (!_sel.Remove(row)) _sel.Add(row);
                _anchor = row;
            }
            else
            {
                _sel.Clear();
                _sel.Add(row);
                _anchor = row;
            }
            _focus = row;
            EnsureVisible(row);
            Invalidate();
            Raise();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            if (Scrolls && e.X >= Width - BarW && e.Y >= HeaderH)
            {
                Rectangle t = Thumb();
                if (t.Contains(e.Location)) _thumbGrab = e.Y - t.Y;
                else
                {
                    _scroll += e.Y < t.Y ? -ViewH : ViewH;
                    ClampScroll();
                    Invalidate();
                }
                return;
            }
            Pick(RowAt(e.Y), (ModifierKeys & Keys.Control) != 0, (ModifierKeys & Keys.Shift) != 0);
        }

        void UpdateTip(int row)
        {
            if (RowTip == null || row == _tipRow) return;
            _tipRow = row;
            if (_tip == null) _tip = new ToolTip { AutoPopDelay = 30000, InitialDelay = 400, ReshowDelay = 100 };
            string text = row >= 0 ? RowTip(row) : null;
            _tip.SetToolTip(this, text ?? "");
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UpdateTip(-1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _tip != null) _tip.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_thumbGrab < 0)
            {
                UpdateTip(Scrolls && e.X >= Width - BarW ? -1 : RowAt(e.Y));
                return;
            }
            int track = ViewH - Theme.S(4), thumb = Thumb().Height;
            int pos = e.Y - _thumbGrab - HeaderH - Theme.S(2);
            _scroll = track - thumb <= 0 ? 0 : (int)((long)pos * (ContentH - ViewH) / (track - thumb));
            ClampScroll();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _thumbGrab = -1;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll -= e.Delta / 120 * 3 * RowH;
            ClampScroll();
            Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_rows.Count == 0) return;
            if (e.KeyCode == Keys.A && e.Control) { SelectAll(); e.Handled = true; return; }
            if (e.KeyCode == Keys.Space && _focus >= 0) { Pick(_focus, true, false); e.Handled = true; return; }
            int page = Math.Max(1, ViewH / RowH - 1), to = _focus;
            switch (e.KeyCode)
            {
                case Keys.Up: to = _focus - 1; break;
                case Keys.Down: to = _focus + 1; break;
                case Keys.Home: to = 0; break;
                case Keys.End: to = _rows.Count - 1; break;
                case Keys.PageUp: to = _focus - page; break;
                case Keys.PageDown: to = _focus + page; break;
                default: return;
            }
            to = Math.Max(0, Math.Min(_rows.Count - 1, to));
            if (e.Control) { _focus = to; EnsureVisible(to); Invalidate(); }
            else Pick(to, false, e.Shift);
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        // As bordas de cada coluna, da esquerda para a direita.
        int[] Edges(int width)
        {
            int pad = Theme.S(4), fixedW = 0;
            foreach (GridColumn c in _cols) fixedW += Theme.S(c.Width);
            int fill = Math.Max(Theme.S(60), width - 2 * pad - fixedW);
            var x = new int[_cols.Count + 1];
            x[0] = pad;
            for (int i = 0; i < _cols.Count; i++) x[i + 1] = x[i] + (_cols[i].Width == 0 ? fill : Theme.S(_cols[i].Width));
            return x;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Palette p = Theme.P;
            g.Clear(BackColor);
            int usable = Width - (Scrolls ? BarW : 0);
            int[] x = Edges(usable);
            int cellPad = Theme.S(8), hh = HeaderH;

            // cabeçalho
            Color head = p.Dark ? Theme.Mix(p.Input, p.Card, 0.7f) : Theme.Mix(p.Input, p.Bg, 0.7f);
            using (var b = new SolidBrush(head)) g.FillRectangle(b, 0, 0, Width, hh);
            Font hf = Theme.Semi(9f);
            int lineH = Theme.S(24);
            bool grouped = Grouped;
            for (int i = 0; i < _cols.Count; )
            {
                GridColumn c = _cols[i];
                int j = i;
                while (grouped && c.Group != null && j + 1 < _cols.Count && _cols[j + 1].Group == c.Group) j++;
                if (grouped && c.Group != null)
                {
                    var gr = new Rectangle(x[i] + cellPad, Theme.S(2), x[j + 1] - x[i] - 2 * cellPad, lineH - Theme.S(2));
                    Theme.Text(g, c.Group, hf, p.Text, gr, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    using (var pen = new Pen(p.Border)) g.DrawLine(pen, gr.X, lineH, gr.Right, lineH);
                }
                for (int k = i; k <= j; k++)
                {
                    GridColumn col = _cols[k];
                    bool alone = !grouped || col.Group == null;
                    var r = new Rectangle(x[k] + cellPad, alone ? 0 : lineH, x[k + 1] - x[k] - 2 * cellPad, alone ? hh : hh - lineH);
                    Theme.Text(g, col.Title, hf, alone ? p.Text : p.Text2, r,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | (col.Right ? TextFormatFlags.Right : 0));
                }
                i = j + 1;
            }
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, hh - 1, Width, hh - 1);

            // linhas
            g.SetClip(new Rectangle(0, hh, Width, Math.Max(0, Height - hh)));
            if (_rows.Count == 0 && !string.IsNullOrEmpty(EmptyText))
                Theme.Text(g, EmptyText, Theme.F(9.5f), p.Text3, new Rectangle(0, hh, Width, Math.Max(0, Height - hh)),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            int first = _scroll / RowH, rh = RowH;
            Font f = Theme.F(9.5f);
            for (int r = first; r < _rows.Count; r++)
            {
                int y = hh + r * rh - _scroll;
                if (y >= Height) break;
                bool sel = _sel.Contains(r);
                if (sel)
                {
                    Theme.Hq(g);
                    Theme.FillRound(g, p.CardHi, new RectangleF(Theme.S(2), y + 1, usable - Theme.S(4), rh - 2), Theme.Sf(4));
                }
                if (r == _focus && Focused)
                {
                    Theme.Hq(g);
                    Theme.DrawRound(g, Theme.Alpha(p.Blue, 170), new RectangleF(Theme.S(2) + 0.5f, y + 1.5f, usable - Theme.S(4) - 1, rh - 3), Theme.Sf(4), 1f);
                }
                string[] cells = _rows[r];
                for (int k = 0; k < _cols.Count && k < cells.Length; k++)
                {
                    GridColumn col = _cols[k];
                    var cr = new Rectangle(x[k] + cellPad, y, x[k + 1] - x[k] - 2 * cellPad, rh);
                    TextFormatFlags fl = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                        (col.Path ? TextFormatFlags.PathEllipsis : TextFormatFlags.EndEllipsis) | (col.Right ? TextFormatFlags.Right : 0);
                    string role = CellRole != null ? CellRole(r, k) : null;
                    Theme.Text(g, cells[k] ?? "", f, role != null ? Theme.LabelColor(role) : col.Main || sel ? p.Text : p.Text2, cr, fl);
                }
            }
            g.ResetClip();

            if (Scrolls)
            {
                Theme.Hq(g);
                Rectangle t = Thumb();
                Theme.FillRound(g, Theme.Mix(p.Border, p.Text3, _thumbGrab >= 0 ? 0.8f : 0.4f),
                    new RectangleF(t.X + Theme.S(3), t.Y, Theme.S(6), t.Height), Theme.Sf(3));
            }
            using (var pen = new Pen(Focused ? Theme.Mix(p.Border, p.Blue, 0.6f) : p.Border))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        // Para o condutor de teste: as linhas como aparecem.
        internal string Describe()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < _rows.Count; i++)
                sb.Append(_sel.Contains(i) ? "* " : "  ").Append(string.Join(" | ", _rows[i])).Append('\n');
            return sb.ToString().TrimEnd('\n');
        }
    }

    // Caixa de texto que não pede a fonte padrão do Windows Forms ao nascer: pedir faz o GDI+ carregar todas as fontes
    // instaladas (ver Theme). A fonte vem no construtor, antes de qualquer outra propriedade.
    public class PTextBox : TextBox
    {
        public PTextBox() { }
        public PTextBox(Font font) { Font = font; }

        // o padrão da TextBox calcula a altura pela fonte, que ainda não chegou
        protected override Size DefaultSize { get { return new Size(100, 20); } }
    }

    // Atalhos para criar rótulos e botões.
    public static class UI
    {
        public static Label L(string text, float size, string role, bool semi)
        {
            var l = new Label
            {
                Text = text,
                AutoSize = false,
                Font = semi ? Theme.Semi(size) : Theme.F(size),
                Tag = role,
                ForeColor = Theme.LabelColor(role),
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft
            };
            l.Height = TextRenderer.MeasureText("Ag", l.Font).Height + Theme.S(4);
            return l;
        }

        // Rótulo de várias linhas com altura calculada para a largura dada.
        public static Label Para(string text, float size, string role, int width)
        {
            var l = L(text, size, role, false);
            l.TextAlign = ContentAlignment.TopLeft;
            l.Height = TextRenderer.MeasureText(text, l.Font, new Size(width, 2000), TextFormatFlags.WordBreak).Height + Theme.S(4);
            return l;
        }

        public static PButton Btn(string text, BtnKind kind, string glyph, EventHandler click)
        {
            var b = new PButton(text, kind, glyph);
            if (click != null) b.Click += click;
            return b;
        }

        public static void Spacer(Control parent, int h)
        {
            parent.Controls.Add(new Panel { Height = h });
        }
    }

    // Menus (ContextMenuStrip) no tema.
    public class MenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var b = new SolidBrush(Theme.P.Card)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(Theme.P.Border)) e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            Theme.Hq(e.Graphics);
            Theme.FillRound(e.Graphics, Theme.P.CardHi, new RectangleF(3, 1, e.Item.Width - 6, e.Item.Height - 2), Theme.Sf(6));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var mi = e.Item as ToolStripMenuItem;
            Color c = mi != null && mi.Checked ? Theme.P.Blue : Theme.P.Text;
            if (!e.Item.Enabled) c = Theme.P.Text3;
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, new Rectangle(Theme.S(12), 0, e.Item.Width - Theme.S(16), e.Item.Height), c,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var pen = new Pen(Theme.P.Border)) e.Graphics.DrawLine(pen, 8, e.Item.Height / 2, e.Item.Width - 8, e.Item.Height / 2);
        }
    }
}
