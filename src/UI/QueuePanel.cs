using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Faixa da fila de cópias, embaixo da janela: uma linha por trabalho, na ordem da fila, com progresso e os botões de
    // pausar, retomar, cancelar e reordenar. Os textos e os botões de cada linha vêm de QueueRules. Um relógio relê a fila
    // (Jobs e Snapshot não tocam em dispositivo) e redesenha só se algo mudou; Changed da fila, que vem de outra thread,
    // só marca que há o que reler. Sem trabalhos, a faixa tem altura zero.
    public sealed class QueuePanel : PControl
    {
        const string TextHeader = "Fila", TextClear = "Limpar concluídos", TextStartNow = "Iniciar agora",
            TextDetails = "Detalhes", TextContinue = "Continuar";

        sealed class Line
        {
            public Job Job;
            public QueueRow Row;
        }

        // Um botão desenhado: o trabalho dele (null no "Limpar concluídos") e o que faz.
        sealed class Hit
        {
            public Job Job;
            public RowButtons Button;
            public Rectangle Rect;

            public bool Same(Hit o) { return o != null && o.Job == Job && o.Button == Button; }
        }

        CopyQueue _queue;
        readonly Timer _timer = new Timer { Interval = Tuning.QueueRefreshMs };
        readonly ToolTip _tips = new ToolTip();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        volatile bool _dirty = true;
        int _jobCount;
        // por trabalho: quando apareceu na fila e a ordem em que terminou
        readonly Dictionary<Job, long> _firstSeen = new Dictionary<Job, long>();
        readonly Dictionary<Job, long> _endOrder = new Dictionary<Job, long>();
        long _endSeq;

        List<Line> _lines = new List<Line>();
        bool _anyClearable;
        string _key = "";
        int _desired, _scroll;
        List<Hit> _hits = new List<Hit>();
        Hit _hover, _down;

        public event Action<Job> DetailsRequested;
        public event EventHandler DesiredHeightChanged;

        public QueuePanel()
        {
            BackColor = Theme.P.Card;
            _timer.Tick += delegate { Reread(false); };
        }

        // A altura que mostra todas as linhas (0 sem trabalhos). Quem dispõe a janela limita e a faixa rola.
        public int DesiredHeight { get { return _desired; } }

        public void Bind(CopyQueue queue)
        {
            if (_queue != null) _queue.Changed -= OnQueueChanged;
            _queue = queue;
            if (queue != null) queue.Changed += OnQueueChanged;
            _dirty = true;
            _timer.Enabled = queue != null;
        }

        // Thread da fila: só marca. O relógio da interface relê.
        void OnQueueChanged()
        {
            _dirty = true;
        }

        public override void ApplyTheme(Color surface) { BackColor = Theme.P.Card; Invalidate(); }

        // ------------------------------------------------------------ leitura da fila

        // force: relê mesmo sem mudança avisada (depois de um clique).
        void Reread(bool force)
        {
            if (_queue == null || IsDisposed) return;
            if (!force && !_dirty && _jobCount == 0) return;
            UiTrace.Begin("fila: releitura");
            try { RereadNow(); }
            finally { UiTrace.End(); }
        }

        void RereadNow()
        {
            _dirty = false;
            long now = _clock.ElapsedMilliseconds;
            UiTrace.Begin("Jobs");
            IList<Job> jobs = _queue.Jobs;
            UiTrace.End();
            _jobCount = jobs.Count;
            Forget(jobs);

            var snaps = new JobProgress[jobs.Count];
            var cleanEnds = new List<long>(jobs.Count);
            for (int i = 0; i < jobs.Count; i++)
            {
                Job j = jobs[i];
                if (!_firstSeen.ContainsKey(j)) _firstSeen[j] = now;
                UiTrace.Begin("Snapshot");
                JobProgress p = j.Snapshot();
                UiTrace.End();
                snaps[i] = p;
                bool ended = p.State == JobState.Finished || p.State == JobState.Cancelled;
                if (!ended) _endOrder.Remove(j);
                else if (!_endOrder.ContainsKey(j)) _endOrder[j] = ++_endSeq;
                cleanEnds.Add(QueueRules.Clearable(p) ? _endOrder[j] : -1);
            }

            // Das terminadas limpas, só as mais recentes ficam. A fila só solta um trabalho depois que Run() volta: o que
            // não saiu agora sai numa próxima leitura.
            var gone = new HashSet<Job>();
            foreach (int i in QueueRules.Overflow(cleanEnds, Tuning.QueueKeepFinished))
            {
                UiTrace.Begin("Dismiss");
                _queue.Dismiss(jobs[i]);
                UiTrace.End();
                gone.Add(jobs[i]);
            }

            var lines = new List<Line>();
            bool anyClearable = false;
            var key = new StringBuilder();
            for (int i = 0; i < jobs.Count; i++)
            {
                Job j = jobs[i];
                // um trabalho instantâneo sai da fila antes disso: a faixa não pisca
                if (gone.Contains(j) || now - _firstSeen[j] < Tuning.QueueShowDelayMs) continue;
                JobProgress p = snaps[i];
                UiTrace.Begin("BlockedOn");
                string blocked = p.State == JobState.Queued ? _queue.BlockedOn(j) : null;
                UiTrace.End();
                QueueRow row = QueueRules.Row(j.Spec.Kind, j.Title, p, blocked, i == 0, i == jobs.Count - 1);
                lines.Add(new Line { Job = j, Row = row });
                if (QueueRules.Clearable(p)) anyClearable = true;
                key.Append(row.Key).Append('\n');
            }
            key.Append(anyClearable);
            string k = key.ToString();
            if (k == _key) return;
            _key = k;
            _lines = lines;
            _anyClearable = anyClearable;
            int desired = Measure(lines);
            ClampScroll();
            Invalidate();
            if (desired != _desired)
            {
                _desired = desired;
                if (DesiredHeightChanged != null) DesiredHeightChanged(this, EventArgs.Empty);
            }
        }

        void Forget(IList<Job> jobs)
        {
            var present = new HashSet<Job>(jobs);
            foreach (Job j in new List<Job>(_firstSeen.Keys))
                if (!present.Contains(j)) { _firstSeen.Remove(j); _endOrder.Remove(j); }
        }

        static int HeaderH { get { return Theme.S(30); } }
        static int RowH(Line l) { return l.Row.Compact ? Theme.S(26) : Theme.S(48); }

        static int Measure(List<Line> lines)
        {
            if (lines.Count == 0) return 0;
            int h = HeaderH + Theme.S(4);
            foreach (Line l in lines) h += RowH(l);
            return h;
        }

        int ContentH { get { return Measure(_lines); } }

        void ClampScroll()
        {
            _scroll = Math.Max(0, Math.Min(_scroll, ContentH - Height));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
        }

        // ------------------------------------------------------------ ações

        void Press(Job job, RowButtons button)
        {
            if (_queue == null) return;
            if (job == null)
            {
                // Limpar concluídos: os que não têm nada a decidir
                foreach (Job j in _queue.Jobs)
                    if (QueueRules.Clearable(j.Snapshot())) _queue.Dismiss(j);
            }
            else
            {
                switch (button)
                {
                    case RowButtons.Pause: job.Pause(); break;
                    case RowButtons.Resume:
                    case RowButtons.Continue: job.Resume(); break;
                    case RowButtons.Cancel: job.Cancel(); break;
                    case RowButtons.Up: _queue.MoveUp(job); break;
                    case RowButtons.Down: _queue.MoveDown(job); break;
                    case RowButtons.StartNow: _queue.StartNow(job); break;
                    case RowButtons.Dismiss: _queue.Dismiss(job); break;
                    case RowButtons.Details:
                        if (DetailsRequested != null) DetailsRequested(job);
                        break;
                }
            }
            Reread(true);
        }

        // ------------------------------------------------------------ mouse

        Hit HitAt(Point pt)
        {
            foreach (Hit h in _hits)
            {
                // botão de linha rolada para baixo do cabeçalho fixo: só a parte visível aceita o clique
                if (h.Job != null && pt.Y < HeaderH) continue;
                if (h.Rect.Contains(pt)) return h;
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SetHover(HitAt(e.Location));
        }

        void SetHover(Hit h)
        {
            if (h == null ? _hover == null : h.Same(_hover)) return;
            _hover = h;
            Cursor = h != null ? Cursors.Hand : Cursors.Default;
            _tips.SetToolTip(this, h == null ? "" : Tip(h.Button));
            Invalidate();
        }

        static string Tip(RowButtons b)
        {
            switch (b)
            {
                case RowButtons.Pause: return "Pausar";
                case RowButtons.Resume: return "Retomar";
                case RowButtons.Cancel: return "Cancelar";
                case RowButtons.Up: return "Subir na fila";
                case RowButtons.Down: return "Descer na fila";
                case RowButtons.Dismiss: return "Dispensar";
                default: return "";
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) _down = HitAt(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Hit down = _down;
            _down = null;
            if (e.Button != MouseButtons.Left || down == null || !down.Same(HitAt(e.Location))) return;
            Press(down.Job, down.Button);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _down = null;
            SetHover(null);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int old = _scroll;
            _scroll -= e.Delta / 120 * Theme.S(48);
            ClampScroll();
            if (_scroll != old) Invalidate();
        }

        // ------------------------------------------------------------ desenho

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Theme.Hq(g);
            var hits = new List<Hit>();
            Palette p = Theme.P;
            int pad = Theme.S(12);
            bool scrolls = ContentH > Height;
            int right = Width - pad - (scrolls ? Theme.S(6) : 0);

            // cabeçalho, fixo
            int hh = HeaderH;
            Theme.Text(g, TextHeader, Theme.Semi(9f), p.Text2, new Rectangle(pad, 0, Theme.S(200), hh), TextFormatFlags.VerticalCenter);
            if (_anyClearable)
            {
                Rectangle r = TextButtonRect(g, TextClear, right, 0, hh, Theme.S(24));
                DrawTextButton(g, r, TextClear, false, IsHover(null, RowButtons.None));
                hits.Add(new Hit { Job = null, Button = RowButtons.None, Rect = r });
            }

            // barra e contagem na mesma coluna em todas as linhas, mesmo com quantidades diferentes de botões
            int barCol = right;
            foreach (Line l in _lines)
                if (!l.Row.Compact && l.Row.Progress >= 0) barCol = Math.Min(barCol, Buttons(g, l, 0, RowH(l), right, null));
            _barCol = barCol - Theme.S(12);

            g.SetClip(new Rectangle(0, hh, Width, Math.Max(0, Height - hh)));
            int y = hh - _scroll;
            foreach (Line l in _lines)
            {
                int h = RowH(l);
                if (y + h > hh && y < Height)
                {
                    using (var pen = new Pen(p.Border)) g.DrawLine(pen, pad, y, Width - pad, y);
                    if (l.Row.Compact) PaintCompact(g, l, y, h, pad, right, hits);
                    else PaintFull(g, l, y, h, pad, right, hits);
                }
                y += h;
            }
            g.ResetClip();

            if (scrolls)
            {
                // indicador de rolagem
                int track = Height - hh - Theme.S(8);
                int thumb = Math.Max(Theme.S(16), track * (Height - hh) / Math.Max(1, ContentH - hh));
                int max = Math.Max(1, ContentH - Height);
                int ty = hh + Theme.S(4) + (track - thumb) * _scroll / max;
                Theme.FillRound(g, Theme.Mix(p.Border, p.Text3, 0.4f), new RectangleF(Width - Theme.S(8), ty, Theme.S(4), thumb), Theme.Sf(2));
            }
            _hits = hits;
        }

        bool IsHover(Job job, RowButtons b)
        {
            return _hover != null && _hover.Job == job && _hover.Button == b;
        }

        void PaintFull(Graphics g, Line l, int top, int h, int pad, int right, List<Hit> hits)
        {
            Palette p = Theme.P;
            QueueRow row = l.Row;
            int textRight = Buttons(g, l, top, h, right, hits) - Theme.S(12);
            int colRight = Math.Min(textRight, _barCol);
            Font headFont = Theme.Semi(9.5f), titleFont = Theme.F(9.5f), infoFont = Theme.F(9f);
            int y1 = top + Theme.S(6), h1 = Theme.S(20);
            int titleRight = textRight;
            if (row.Progress >= 0)
            {
                // contagem à direita, com largura mínima para não pular a cada arquivo
                int countW = Math.Max(Theme.S(96), row.Count == null ? 0 : TextRenderer.MeasureText(row.Count, infoFont).Width);
                int barW = Math.Max(Theme.S(80), Math.Min(Theme.S(240), (colRight - pad) * 3 / 10));
                int countX = colRight - countW;
                int barX = countX - Theme.S(10) - barW;
                if (row.Count != null)
                    Theme.Text(g, row.Count, infoFont, p.Text2, new Rectangle(countX, y1, countW, h1), TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
                PaintBar(g, new Rectangle(barX, y1 + (h1 - Theme.S(6)) / 2, barW, Theme.S(6)), row);
                titleRight = barX - Theme.S(14);
            }
            Color headColor = row.Pending ? p.Warn : p.Text;
            int headW = Math.Min(TextRenderer.MeasureText(row.Head, headFont).Width, Math.Max(0, titleRight - pad));
            Theme.Text(g, row.Head, headFont, headColor, new Rectangle(pad, y1, headW, h1), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            int tx = pad + headW + Theme.S(6);
            if (tx < titleRight)
                Theme.Text(g, row.Title, titleFont, p.Text, new Rectangle(tx, y1, titleRight - tx, h1),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (!string.IsNullOrEmpty(row.Info))
                Theme.Text(g, row.Info, infoFont, row.InfoWarn ? p.Warn : p.Text2,
                    new Rectangle(pad, top + Theme.S(26), Math.Max(0, textRight - pad), Theme.S(18)), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        void PaintBar(Graphics g, Rectangle r, QueueRow row)
        {
            Palette p = Theme.P;
            float rad = r.Height / 2f;
            Theme.FillRound(g, p.Dark ? Theme.Mix(p.Card, p.Text3, 0.25f) : Theme.Mix(p.Card, p.Border, 0.9f), r, rad);
            int w = (int)Math.Round(r.Width * Math.Max(0, Math.Min(1, row.Progress)));
            if (w <= 0) return;
            // fora de Running a barra apaga; em aviso, na cor do aviso
            Color fill = row.State == JobState.Running ? p.Blue : row.InfoWarn ? p.Warn : p.Text3;
            Theme.FillRound(g, fill, new RectangleF(r.X, r.Y, Math.Max(w, r.Height), r.Height), rad);
        }

        void PaintCompact(Graphics g, Line l, int top, int h, int pad, int right, List<Hit> hits)
        {
            Palette p = Theme.P;
            QueueRow row = l.Row;
            int textRight = Buttons(g, l, top, h, right, hits) - Theme.S(12);
            Font f = Theme.F(9f);
            bool cancelled = row.State == JobState.Cancelled;
            int gw = Theme.S(18);
            Theme.Glyph(g, cancelled ? G.Close : G.Check, 8.5f, cancelled ? p.Text3 : p.Ok, new Rectangle(pad, top, gw, h));
            int x = pad + gw + Theme.S(4);
            int headW = Math.Min(TextRenderer.MeasureText(row.Head, f).Width, Math.Max(0, textRight - x));
            Theme.Text(g, row.Head, f, row.Pending ? p.Warn : p.Text2, new Rectangle(x, top, headW, h), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            int tx = x + headW + Theme.S(10);
            if (tx < textRight)
                Theme.Text(g, row.Title, f, p.Text3, new Rectangle(tx, top, textRight - tx, h), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        int _barCol;

        // Os botões da linha, da direita para a esquerda. Devolve onde o primeiro começa. Sem hits, só mede.
        int Buttons(Graphics g, Line l, int top, int h, int right, List<Hit> hits)
        {
            RowButtons b = l.Row.Buttons;
            bool compact = l.Row.Compact;
            int size = compact ? Theme.S(22) : Theme.S(28), gap = Theme.S(4);
            int x = right;
            // ordem na tela, da esquerda para a direita
            var order = new[] { RowButtons.StartNow, RowButtons.Continue, RowButtons.Details, RowButtons.Up, RowButtons.Down,
                RowButtons.Pause, RowButtons.Resume, RowButtons.Cancel, RowButtons.Dismiss };
            for (int i = order.Length - 1; i >= 0; i--)
            {
                RowButtons one = order[i];
                if ((b & one) == 0) continue;
                bool hot = IsHover(l.Job, one);
                Rectangle r;
                string text = one == RowButtons.StartNow ? TextStartNow : one == RowButtons.Continue ? TextContinue
                    : one == RowButtons.Details ? TextDetails : null;
                if (text != null)
                {
                    r = TextButtonRect(g, text, x, top, h, compact ? Theme.S(22) : Theme.S(26));
                    bool strong = one == RowButtons.Continue || (one == RowButtons.Details && l.Row.Pending);
                    if (hits != null) DrawTextButton(g, r, text, strong, hot);
                }
                else
                {
                    r = new Rectangle(x - size, top + (h - size) / 2, size, size);
                    if (hits != null) DrawIconButton(g, r, Glyph(one), hot);
                }
                if (hits != null) hits.Add(new Hit { Job = l.Job, Button = one, Rect = r });
                x = r.Left - gap;
            }
            return x;
        }

        static string Glyph(RowButtons b)
        {
            switch (b)
            {
                case RowButtons.Pause: return G.Pause;
                case RowButtons.Resume: return G.Play;
                case RowButtons.Up: return G.ChevronUp;
                case RowButtons.Down: return G.ChevronDown;
                default: return G.Close;   // cancelar e dispensar
            }
        }

        static Rectangle TextButtonRect(Graphics g, string text, int right, int top, int h, int bh)
        {
            int w = TextRenderer.MeasureText(text, Theme.Semi(9f)).Width + Theme.S(20);
            return new Rectangle(right - w, top + (h - bh) / 2, w, bh);
        }

        void DrawTextButton(Graphics g, Rectangle r, string text, bool strong, bool hot)
        {
            Palette p = Theme.P;
            var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            Color fore;
            if (strong)
            {
                Theme.FillRound(g, hot ? Theme.Mix(p.Blue, Color.White, 0.12f) : p.Blue, rf, Theme.Sf(5));
                fore = Color.White;
            }
            else
            {
                Theme.FillRound(g, hot ? Theme.Mix(p.Card, p.CardHi, 0.7f) : p.Card, rf, Theme.Sf(5));
                Theme.DrawRound(g, p.Border, rf, Theme.Sf(5), 1f);
                fore = p.Text;
            }
            Theme.Text(g, text, Theme.Semi(9f), fore, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        void DrawIconButton(Graphics g, Rectangle r, string glyph, bool hot)
        {
            Palette p = Theme.P;
            if (hot) Theme.FillRound(g, p.CardHi, new RectangleF(r.X, r.Y, r.Width, r.Height), Theme.Sf(5));
            Theme.Glyph(g, glyph, 10f, hot ? p.Text : p.Text2, r);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_queue != null) _queue.Changed -= OnQueueChanged;
                _timer.Dispose();
                _tips.Dispose();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------ para o condutor de teste

        internal int RowCount { get { return _lines.Count; } }

        // As linhas como aparecem, uma por linha de texto.
        internal string Describe()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _lines.Count; i++)
            {
                QueueRow r = _lines[i].Row;
                sb.Append(i).Append(": ").Append(r.Head).Append(" | ").Append(r.Title);
                if (r.Count != null) sb.Append(" | ").Append(r.Count);
                if (r.Progress >= 0) sb.Append(" | barra ").Append((int)Math.Round(r.Progress * 100)).Append('%');
                if (!string.IsNullOrEmpty(r.Info)) sb.Append(" | ").Append(r.Info);
                sb.Append(" | botões: ").Append(r.Buttons).Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        // O mesmo que o clique no botão da linha (só se a linha o mostra agora). RowButtons.None com row -1: Limpar concluídos.
        internal bool PressRow(int row, RowButtons button)
        {
            if (row < 0 && button == RowButtons.None)
            {
                if (!_anyClearable) return false;
                Press(null, RowButtons.None);
                return true;
            }
            if (row < 0 || row >= _lines.Count || (_lines[row].Row.Buttons & button) == 0) return false;
            Press(_lines[row].Job, button);
            return true;
        }

        internal void RefreshNow() { Reread(true); }
    }
}
