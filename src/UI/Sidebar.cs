using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // A barra lateral: pastas do usuário e favoritos em cima, unidades (com o espaço usado) e, por último, os aparelhos
    // (celulares e câmeras ligados por cabo). Um clique leva o
    // painel ativo para lá. A lista é lida fora da thread da interface.
    public sealed class Sidebar : PControl
    {
        sealed class Row
        {
            public RootEntry Entry;   // null: título de seção
            public string Title;
            public Rectangle R;
        }

        readonly List<Row> _rows = new List<Row>();
        readonly ToolTip _tip = new ToolTip();
        IList<RootEntry> _entries = new List<RootEntry>();
        int _hover = -1, _tipFor = -1;
        bool _loading;

        public event Action<string> Picked;

        public Sidebar()
        {
            Width = Theme.S(210);
            BackColor = Theme.P.Nav;
        }

        // A lateral tem o tom dela (no tema escuro, o mesmo do fundo da janela).
        public override void ApplyTheme(Color surface) { BackColor = Theme.P.Nav; Invalidate(); }

        // Relê pastas, favoritos e unidades. Chamar na thread da interface; a leitura acontece fora dela.
        public void Reload()
        {
            if (_loading || !IsHandleCreated) return;
            _loading = true;
            Starter.Shared.Run(delegate
            {
                IList<RootEntry> list = null;
                try { list = Roots.List(); }
                catch (Exception ex) { Log.Error("Barra lateral", ex); }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        _loading = false;
                        if (list == null) return;
                        _entries = list;
                        Arrange();
                        Invalidate();
                    });
                }
                catch (InvalidOperationException) { }   // a janela já saiu
            });
        }

        static bool IsDrive(RootEntry e) { return e.Kind == RootKind.Fixed || e.Kind == RootKind.Removable || e.Kind == RootKind.Network; }

        // 0 favoritos e pastas do usuário, 1 unidades, 2 aparelhos.
        static int Section(RootEntry e) { return IsDrive(e) ? 1 : e.Kind == RootKind.Device ? 2 : 0; }

        static readonly string[] SectionTitles = { "Favoritos", "Unidades", "Aparelhos" };

        void Arrange()
        {
            _rows.Clear();
            int pad = Theme.S(8), y = Theme.S(6), w = Math.Max(0, Width - 2 * pad);
            for (int section = 0; section < SectionTitles.Length; section++)
            {
                bool any = false;
                foreach (RootEntry e in _entries)
                {
                    if (Section(e) != section) continue;
                    if (!any)
                    {
                        _rows.Add(new Row { Title = SectionTitles[section], R = new Rectangle(pad, y, w, Theme.S(26)) });
                        y += Theme.S(26);
                        any = true;
                    }
                    int h = section == 1 && e.Total > 0 ? Theme.S(48) : Theme.S(30);
                    _rows.Add(new Row { Entry = e, R = new Rectangle(pad, y, w, h) });
                    y += h;
                }
                if (any) y += Theme.S(10);
            }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        int Hit(Point p)
        {
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].Entry != null && _rows[i].R.Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            if (h == _hover) return;
            _hover = h;
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h != _tipFor) { _tipFor = h; _tip.SetToolTip(this, h >= 0 ? _rows[h].Entry.Path : null); }
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int h = Hit(e.Location);
            if (e.Button != MouseButtons.Left || h < 0) return;
            Action<string> picked = Picked;
            if (picked != null) picked(_rows[h].Entry.Path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Palette p = Theme.P;
            g.Clear(BackColor);
            Theme.Hq(g);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            for (int i = 0; i < _rows.Count; i++)
            {
                Row row = _rows[i];
                Rectangle r = row.R;
                if (row.Entry == null)
                {
                    Theme.Text(g, row.Title, Theme.Semi(8.5f), p.Text3, new Rectangle(r.X + Theme.S(8), r.Y, r.Width - Theme.S(8), r.Height), flags);
                    continue;
                }
                RootEntry en = row.Entry;
                if (i == _hover) Theme.FillRound(g, Theme.Mix(BackColor, p.Text, Down ? 0.14f : 0.08f), new RectangleF(r.X, r.Y + 1, r.Width, r.Height - 2), Theme.Sf(6));
                bool usage = IsDrive(en) && en.Total > 0;
                int line = usage ? Theme.S(26) : r.Height;
                string glyph = IsDrive(en) ? G.Drive : en.Kind == RootKind.Device ? G.Phone : en.Kind == RootKind.Favorite ? G.Star : G.Folder;
                Theme.Glyph(g, glyph, 11f, p.Blue, new Rectangle(r.X + Theme.S(6), r.Y, Theme.S(22), line));
                Theme.Text(g, en.Label ?? en.Path, Theme.F(9.5f), p.Text, new Rectangle(r.X + Theme.S(32), r.Y, r.Width - Theme.S(38), line), flags);
                if (!usage) continue;
                // espaço usado: a barra e, ao lado, quanto resta
                string free = Format.Size(en.Free) + " livres";
                int fw = TextRenderer.MeasureText(free, Theme.F(8f)).Width;
                int bx = r.X + Theme.S(32), by = r.Y + Theme.S(31), bw = Math.Max(Theme.S(20), r.Width - Theme.S(44) - fw);
                double used = Math.Max(0, Math.Min(1, 1.0 - (double)en.Free / en.Total));
                Theme.FillRound(g, Theme.Mix(BackColor, p.Text, 0.14f), new RectangleF(bx, by, bw, Theme.S(4)), Theme.Sf(2));
                if (used > 0.01)
                    Theme.FillRound(g, used > 0.9 ? p.Danger : p.Blue, new RectangleF(bx, by, (float)Math.Max(Theme.S(4), bw * used), Theme.S(4)), Theme.Sf(2));
                Theme.Text(g, free, Theme.F(8f), p.Text2, new Rectangle(bx + bw + Theme.S(6), by - Theme.S(7), fw + Theme.S(4), Theme.S(18)), flags);
            }
        }
    }
}
