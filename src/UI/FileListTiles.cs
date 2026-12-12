using PathGrid.Core;
using PathGrid.Shell;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Os modos com ícones da lista ("Ícones grandes" e "Ícones médios") e as miniaturas.
    // A lista continua sendo o mesmo controle virtual: só muda de visão (ícones no lugar de detalhes), com cada item
    // desenhado aqui num quadro: a miniatura em cima e o nome embaixo. Seleção, foco, teclado, arrastar e rolagem são os
    // do controle, como nos detalhes.
    // Miniaturas: a pintura nunca espera. Ela desenha o que já está guardado (ThumbCache) e, para o que falta, o ícone
    // do tipo; quem falta entra na fila (ThumbQueue) pelo Pump, que olha só o que está na tela. A extração roda fora da
    // thread da interface (Starter.Shared) e a entrega volta para ela. A miniatura é procurada pelo arquivo (caminho,
    // tamanho, data e lado), nunca pela linha: uma linha reaproveitada pela lista virtual não mostra a imagem de outro.
    // Tudo isto é da aba: o cache e a fila morrem com a lista, e a aba escondida não extrai nada.
    public sealed partial class FileList
    {
        ViewMode _mode = ViewMode.Details;   // o modo pedido
        bool _tiles;                         // o modo em uso é de ícones ("Este Computador" fica sempre em detalhes)
        int _thumbPx;                        // lado da miniatura, em pixels da tela; 0 em detalhes
        Size _tile;                          // o quadro de um item
        IntPtr _tileList;                    // lista de imagens vazia que dá ao controle o tamanho do quadro

        ThumbCache<Bitmap> _thumbs;
        ThumbQueue<ThumbKey> _thumbQueue;
        Timer _thumbTimer;
        bool _thumbsPaused, _pumpPosted;
        static readonly System.Diagnostics.Stopwatch ThumbClock = System.Diagnostics.Stopwatch.StartNew();
#if DEV
        int _thumbShown, _thumbNone, _thumbLate, _thumbDropped, _thumbStarted;
#endif

        // O modo de exibição desta lista (o da aba). Em "Este Computador" o modo fica guardado e a lista segue em detalhes.
        public ViewMode Mode
        {
            get { return _mode; }
            set
            {
                if (_mode == value) return;
                _mode = value;
                ApplyView();
            }
        }

        void ApplyView()
        {
            bool tiles = _mode != ViewMode.Details && _rootInfo == null;
            int px = tiles ? ViewRules.ImagePx(_mode, Theme.Scale) : 0;
            if (tiles == _tiles && px == _thumbPx) return;
            UiTrace.Begin("modo de exibição");
            try
            {
                int top = IsHandleCreated && _shown.Length > 0 ? TopIndex() : -1;
                ThumbsReset();   // as miniaturas guardadas são do outro tamanho
                _tiles = tiles;
                _thumbPx = px;
                if (tiles)
                {
                    int w, h;
                    ViewRules.TileSize(_mode, Theme.Scale, out w, out h);
                    _tile = new Size(w, h);
                }
                if (!IsHandleCreated)
                {
                    View = tiles ? View.LargeIcon : View.Details;
                    return;
                }
                FinishMarking();
                BeginUpdate();
                try
                {
                    UiTrace.Begin("trocar a visão do controle");
                    View = tiles ? View.LargeIcon : View.Details;
                    UiTrace.End();
                    UiTrace.Begin("medidas do quadro");
                    SetTileMetrics();
                    UiTrace.End();
                }
                finally
                {
                    UiTrace.Begin("EndUpdate");
                    EndUpdateNoPaint();
                    UiTrace.End();
                }
                TileLabelCheck();
                UiTrace.Begin("rolagem");
                if (top > 0 && top < _shown.Length) ScrollToTop(top);
                UiTrace.End();
                FitColumns();
                Invalidate();
                InvalidateHeader();
            }
            finally { UiTrace.End(); }
        }

        // O controle calcula a grade pelo tamanho do "ícone" e pelo espaçamento. Ele reserva, abaixo do ícone, uma linha
        // para o texto dele (que aqui é vazio): o ícone é o quadro menos essa linha, para o item do controle ter o tamanho
        // do quadro e não invadir a fileira de baixo (a seleção com Shift pegaria a fileira seguinte junto).
        // A altura dessa linha depende da fonte; é medida no primeiro item que aparecer (TileLabelCheck).
        static int _tileLabel = -1;   // -1: ainda não medida

        void SetTileMetrics()
        {
            if (!IsHandleCreated) return;
            IntPtr old = _tileList;
            _tileList = IntPtr.Zero;
            if (_tiles)
            {
                _tileList = ImageList_Create(_tile.Width, Math.Max(1, _tile.Height - Math.Max(0, _tileLabel)), ILC_COLOR32, 1, 0);
                SendMessage(Handle, LVM_SETIMAGELIST, IntPtr.Zero /*LVSIL_NORMAL*/, _tileList);
                int gap = Theme.S(Tuning.TileGap);
                Send(LVM_SETICONSPACING, 0, ((_tile.Height + gap) << 16) | ((_tile.Width + gap) & 0xFFFF));
            }
            else SendMessage(Handle, LVM_SETIMAGELIST, IntPtr.Zero, IntPtr.Zero);
            if (old != IntPtr.Zero) ImageList_Destroy(old);
        }

        const int LVM_GETITEMRECT = 0x1000 + 14, LVM_HITTEST = 0x1000 + 18, LVM_SETIMAGELIST = 0x1000 + 3, LVM_SETICONSPACING = 0x1000 + 53;
        const int LVIR_BOUNDS = 0, LVIR_ICON = 1;
        const uint ILC_COLOR32 = 0x20;

        [DllImport("comctl32.dll")] static extern IntPtr ImageList_Create(int cx, int cy, uint flags, int initial, int grow);
        [DllImport("comctl32.dll")] static extern bool ImageList_Destroy(IntPtr list);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref RECT l);

        // O retângulo de uma linha como o controle o vê (sem exceção para linha que não existe: false).
        bool ItemRect(int index, int portion, out Rectangle r)
        {
            r = Rectangle.Empty;
            if (!IsHandleCreated || index < 0 || index >= _shown.Length) return false;
            var rc = new RECT { Left = portion };
            if (SendMessage(Handle, LVM_GETITEMRECT, new IntPtr(index), ref rc) == IntPtr.Zero) return false;
            r = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            return true;
        }

        // Com o primeiro item na lista: mede a linha que o controle reserva para o texto e refaz a grade sem ela.
        void TileLabelCheck()
        {
            if (!_tiles || _tileLabel >= 0 || !IsHandleCreated || _shown.Length == 0) return;
            Rectangle ic, all;
            if (!ItemRect(0, LVIR_ICON, out ic) || !ItemRect(0, LVIR_BOUNDS, out all)) return;
            _tileLabel = Math.Max(0, Math.Min(all.Height - ic.Height, _tile.Height / 2));
            if (_tileLabel > 0) SetTileMetrics();
        }

        // O quadro do item index, em coordenadas da lista: do tamanho de _tile, a partir do alto da célula do controle.
        Rectangle TileRect(int index)
        {
            Rectangle ic;
            if (!ItemRect(index, LVIR_ICON, out ic)) return Rectangle.Empty;
            return new Rectangle(ic.X + (ic.Width - _tile.Width) / 2, ic.Y + Theme.S(Tuning.TileGap) / 2, _tile.Width, _tile.Height);
        }

        // O quadro sob o ponto (coordenadas da lista), ou -1. Só os da tela são conferidos.
        int TileAt(Point client)
        {
            int first, end;
            VisibleRange(out first, out end);
            for (int i = first; i < end; i++)
                if (TileRect(i).Contains(client)) return i;
            return -1;
        }

        // Para o controle, o item termina onde termina o "ícone" dele; o nome, no pé do quadro, passa um pouco disso. Um
        // clique nessa faixa é entregue ao controle como se fosse na última linha do ícone do mesmo quadro: clicar no
        // nome seleciona, abre e arrasta como clicar na miniatura.
        IntPtr TileMouse(IntPtr lParam)
        {
            long lp = lParam.ToInt64();
            var pt = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            int i = TileAt(pt);
            Rectangle ic;
            if (i < 0 || !ItemRect(i, LVIR_ICON, out ic) || pt.Y < ic.Bottom) return lParam;
            return new IntPtr(((long)(ushort)(ic.Bottom - 1) << 16) | (long)(ushort)pt.X);
        }

        // Onde o nome é escrito no quadro (a edição no lugar fica por cima): uma linha, logo abaixo da miniatura.
        Rectangle TileNameBounds(int index)
        {
            Rectangle r = TileRect(index);
            if (r.IsEmpty) return r;
            int top = r.Y + Theme.S(Tuning.TilePad) + _thumbPx + Theme.S(2);
            return new Rectangle(r.X + Theme.S(6), top, Math.Max(0, r.Width - Theme.S(6)), Theme.S(24));
        }

        // Quantos quadros cabem numa fileira, perguntando ao controle (ele é quem distribui).
        int TileColumns()
        {
            Rectangle first, r;
            if (!ItemRect(0, LVIR_ICON, out first)) return 1;
            int cols = 1;
            while (cols < _shown.Length && cols < 4096 && ItemRect(cols, LVIR_ICON, out r) && r.Y == first.Y) cols++;
            return cols;
        }

        // As linhas que estão na tela: de first até end (sem end). Nos detalhes, com uma folga de duas.
        void VisibleRange(out int first, out int end)
        {
            first = end = 0;
            if (!IsHandleCreated || _shown.Length == 0) return;
            if (!_tiles)
            {
                first = Math.Max(0, Send(LVM_GETTOPINDEX, 0, 0));
                end = Math.Min(_shown.Length, first + Send(LVM_GETCOUNTPERPAGE, 0, 0) + 2);
                return;
            }
            Rectangle r0 = TileRect(0);
            if (r0.IsEmpty) return;
            int gap = Theme.S(Tuning.TileGap);
            ViewRules.VisibleRange(r0.Y - gap, _tile.Height + gap, TileColumns(), ClientSize.Height, _shown.Length, out first, out end);
        }

        // A primeira linha visível (nos ícones, o primeiro quadro da primeira fileira visível).
        int TopIndex()
        {
            if (!_tiles) return Send(LVM_GETTOPINDEX, 0, 0);
            int first, end;
            VisibleRange(out first, out end);
            return first;
        }

        // Nos ícones: rola até a fileira do item index ficar no alto da lista (ou até o fim, se depois dela não há uma
        // página inteira). Pedir ao controle uma rolagem em pixels (LVM_SCROLL) nos ícones faz ele animar o caminho dentro
        // da mensagem, por uns 110 ms com a interface presa (medido em 12/12); trazer um item para a vista
        // (LVM_ENSUREVISIBLE) rola de uma vez. Por isso em dois pedidos: primeiro o item que fica no pé da lista quando a
        // fileira pedida está no alto, depois o próprio item, que então sobe só o que falta para aparecer inteiro.
        void TileScrollTo(int index)
        {
            if (!IsHandleCreated || index < 0 || index >= _shown.Length) return;
            int below = ViewRules.BelowForTop(index, TileColumns(), _tile.Height + Theme.S(Tuning.TileGap), ClientSize.Height, _shown.Length);
            if (below > index) Send(LVM_ENSUREVISIBLE, below, 0);
            Send(LVM_ENSUREVISIBLE, index, 0);
        }

        // ------------------------------------------------------------ desenho do quadro

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            if (!_tiles) return;   // nos detalhes cada coluna é desenhada em OnDrawSubItem
            int index = e.ItemIndex;
            if (index < 0 || index >= _shown.Length) return;
            Item it = _shown[index];
            if (it == null) return;
            try { DrawTile(e.Graphics, it, index, TileRect(index)); }
            catch (Exception) { }   // um item estranho não pode derrubar a pintura da lista
        }

        void DrawTile(Graphics g, Item it, int index, Rectangle r)
        {
            if (r.IsEmpty) return;
            Palette p = Theme.P;
            bool sel = RowSelected(index), drop = index == _dropRow;
            bool strong = sel && !drop && _activeLook;
            bool dim = sel && !drop && !_activeLook && p.SelDimSolid;   // como nas linhas: texto claro sobre a seleção escura
            if (sel || drop)
            {
                var state = g.Save();
                Theme.Hq(g);
                var rf = new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1);
                Theme.FillRound(g, drop ? Mix(p.Blue, CardNow, 0.22) : strong ? p.Blue : p.SelDim, rf, Theme.Sf(6));
                if (drop) Theme.DrawRound(g, p.Blue, rf, Theme.Sf(6), 1f);
                g.Restore(state);
            }
            bool hidden = (it.Flags & ItemFlags.Hidden) != 0;
            Color main = hidden ? p.Text3 : p.Text, second = hidden ? p.Text3 : p.Text2;
            if (strong) { main = Color.White; second = Theme.Mix(Color.White, p.Blue, 0.22f); }
            else if (dim) { main = Color.White; second = Theme.Mix(Color.White, p.SelDim, 0.15f); }

            int pad = Theme.S(Tuning.TilePad), px = _thumbPx;
            var box = new Rectangle(r.X + (r.Width - px) / 2, r.Y + pad, px, px);
            DrawTileImage(g, it, box, hidden);
            if ((it.Flags & ItemFlags.CloudOnly) != 0)
                Theme.Glyph(g, GlyphCloud, 9f, second, new Rectangle(box.X, box.Bottom - Theme.S(16), Theme.S(18), Theme.S(16)));
            DrawTileCompareMark(g, it, r, strong || dim);

            var label = new Rectangle(r.X + Theme.S(3), box.Bottom + Theme.S(3), Math.Max(0, r.Width - Theme.S(6)), Math.Max(0, r.Bottom - box.Bottom - Theme.S(5)));
            Theme.Text(g, it.Name ?? "", Theme.F(9f), main, label,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl);
        }

        // A miniatura guardada; sem ela, o ícone grande do tipo; sem ele ainda, o ícone pequeno ampliado.
        void DrawTileImage(Graphics g, Item it, Rectangle box, bool hidden)
        {
            Image img = null;
            bool photo = false;
            ThumbKind kind = ViewRules.Kind(it);
            if (kind != ThumbKind.None)
            {
                Bitmap t;
                if (Thumbs.TryGet(ThumbKey.Of(it, _thumbPx), out t))
                {
                    img = t;
                    photo = t != null && kind == ThumbKind.Thumbnail;
                }
                else PumpSoon();
            }
            if (img == null) img = ThumbShell.TypeIcon(it, _thumbPx);
            if (img == null)
            {
                Image small = Icons.Small(it);
                if (small == null) return;
                int s = Math.Min(box.Width, Theme.S(32));
                g.DrawImage(small, box.X + (box.Width - s) / 2, box.Y + (box.Height - s) / 2, s, s);
                return;
            }
            int w = img.Width, h = img.Height;
            if (w > box.Width || h > box.Height)
            {
                float k = Math.Min(box.Width / (float)w, box.Height / (float)h);
                w = Math.Max(1, (int)Math.Round(w * k));
                h = Math.Max(1, (int)Math.Round(h * k));
            }
            var dst = new Rectangle(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
            if (hidden)
            {
                // item oculto: a imagem meio apagada, como o nome
                using (var attrs = new ImageAttributes())
                {
                    var m = new ColorMatrix { Matrix33 = 0.5f };
                    attrs.SetColorMatrix(m);
                    g.DrawImage(img, dst, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attrs);
                }
            }
            else g.DrawImage(img, dst);
            // um fio em volta da foto: uma imagem clara não some no fundo claro (nem uma escura no escuro)
            if (photo)
                using (var pen = new Pen(Theme.P.Border)) g.DrawRectangle(pen, dst.X, dst.Y, dst.Width - 1, dst.Height - 1);
        }

        // Comparar pastas: o ponto colorido no canto do quadro (o texto da marca não cabe aqui).
        void DrawTileCompareMark(Graphics g, Item it, Rectangle r, bool strong)
        {
            Func<Item, CompareRow> mark = _compareMark;
            if (mark == null) return;
            CompareRow row = mark(it);
            if (row == null) return;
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
            if (strong) c = Color.White;
            int dot = Theme.S(8), pad = Theme.S(5);
            var state = g.Save();
            Theme.Hq(g);
            using (var b = new SolidBrush(c)) g.FillEllipse(b, r.Right - pad - dot, r.Y + pad, dot, dot);
            g.Restore(state);
        }

        // ------------------------------------------------------------ miniaturas

        ThumbCache<Bitmap> Thumbs
        {
            get
            {
                if (_thumbs == null) _thumbs = new ThumbCache<Bitmap>(Tuning.ThumbCacheBytes, delegate(Bitmap b) { b.Dispose(); });
                return _thumbs;
            }
        }

        // A aba foi para trás de outra (true): nada é extraído, o que esperava é descartado e do que estava guardado fica
        // só a última tela. De volta à frente (false), a pintura pede o que faltar.
        internal bool ThumbsPaused
        {
            get { return _thumbsPaused; }
            set
            {
                if (_thumbsPaused == value) return;
                _thumbsPaused = value;
                if (value)
                {
                    if (_thumbQueue != null) _thumbQueue.Cancel();
                    if (_thumbs != null) _thumbs.Trim(Tuning.ThumbParkedBytes);
                    if (_thumbTimer != null) _thumbTimer.Stop();
                }
                else if (_tiles && IsHandleCreated) Invalidate();
            }
        }

        // Saiu da pasta (ou mudou o tamanho das miniaturas): cancela o que estava a caminho e solta o que estava guardado.
        internal void ThumbsReset()
        {
            if (_thumbQueue != null) _thumbQueue.Cancel();
            if (_thumbs != null) _thumbs.Clear();
            if (_thumbTimer != null) _thumbTimer.Stop();
        }

        // Ao fechar a aba.
        void ThumbsDispose()
        {
            ThumbsReset();
            if (_thumbTimer != null) _thumbTimer.Dispose();
            _thumbTimer = null;
            IntPtr list = _tileList;
            _tileList = IntPtr.Zero;
            if (list != IntPtr.Zero) ImageList_Destroy(list);
        }

        // Um pedido só, mesmo com muitos quadros pintados sem miniatura: o Pump roda depois da pintura.
        void PumpSoon()
        {
            if (_pumpPosted || _thumbsPaused || !_tiles || IsDisposed || !IsHandleCreated) return;
            _pumpPosted = true;
            try { BeginInvoke((Action)Pump); }
            catch (InvalidOperationException) { _pumpPosted = false; }
        }

        // A fila passa a ser o que está na tela e ainda não tem resposta, na ordem da tela; e começa o que couber.
        void Pump()
        {
            _pumpPosted = false;
            if (IsDisposed || !IsHandleCreated) return;
            if (_thumbQueue == null)
            {
                if (!_tiles || _thumbsPaused) return;
                _thumbQueue = new ThumbQueue<ThumbKey>(Tuning.ThumbParallel, Tuning.ThumbTimeoutMs, null);
            }
            ThumbQueue<ThumbKey> q = _thumbQueue;
            var wanted = new List<ThumbKey>();
            if (_tiles && !_thumbsPaused && Visible)
            {
                int first, end;
                VisibleRange(out first, out end);
                ThumbCache<Bitmap> cache = Thumbs;
                for (int i = first; i < end; i++)
                {
                    Item it = _shown[i];
                    if (it == null || ViewRules.Kind(it) == ThumbKind.None) continue;
                    ThumbKey key = ThumbKey.Of(it, _thumbPx);
                    if (!cache.Contains(key)) wanted.Add(key);
                }
            }
            q.SetWanted(wanted);
            ThumbKey next;
            int ticket;
            // quem aceita é o grupo de threads das miniaturas (do programa todo): recusa o arquivo que ainda está sendo
            // extraído por um pedido anterior, e tudo enquanto houver chamadas presas demais; o recusado fica na fila
            while (q.TryStart(delegate(ThumbKey key, int t) { return ThumbShell.Pool.TryPost(key, Extraction(q, key, t)); }, out next, out ticket))
            {
#if DEV
                _thumbStarted++;
#endif
            }
            if (q.Running > 0 || q.Pending > 0)
            {
                if (_thumbTimer == null)
                {
                    _thumbTimer = new Timer { Interval = Tuning.ThumbWatchMs };
                    _thumbTimer.Tick += delegate { ThumbWatch(); };
                }
                _thumbTimer.Start();
            }
        }

        // O trabalho de uma extração, para uma thread STA das miniaturas: pede a imagem ao Windows e entrega. Cancelada
        // antes de começar (saiu da pasta), não pede nada. O que volta depois do prazo, ou de uma pasta de onde já se
        // saiu, é descartado na entrega.
        Action Extraction(ThumbQueue<ThumbKey> q, ThumbKey key, int ticket)
        {
            bool iconOnly = ViewRules.KindOfName(PathUtil.Name(key.Path)) == ThumbKind.OwnIcon;
            return delegate
            {
                Bitmap bmp = null;
                if (q.Began(ticket, ThumbClock.ElapsedMilliseconds))
                {
                    try { bmp = ThumbShell.Extract(key.Path, key.Px, iconOnly); }
                    catch (Exception) { }
                }
                // a vaga só é devolvida na entrega, já com a resposta guardada: entre uma coisa e outra o Pump pediria
                // o mesmo arquivo de novo
                try { BeginInvoke((Action)delegate { Deliver(q, key, bmp, ticket); }); }
                catch (InvalidOperationException)
                {
                    // a lista fechou
                    q.Finish(ticket);
                    if (bmp != null) bmp.Dispose();
                }
            };
        }

        void Deliver(ThumbQueue<ThumbKey> q, ThumbKey key, Bitmap bmp, int ticket)
        {
            bool valid = q.Finish(ticket);
            if (IsDisposed || !valid || key.Px != _thumbPx)
            {
                if (bmp != null) bmp.Dispose();
#if DEV
                _thumbDropped++;
#endif
                if (!IsDisposed) PumpSoon();
                return;
            }
#if DEV
            if (bmp != null) _thumbShown++; else _thumbNone++;
#endif
            Thumbs.Put(key, bmp, bmp == null ? Tuning.ThumbEntryBytes : (long)bmp.Width * bmp.Height * 4 + Tuning.ThumbEntryBytes);
            if (bmp != null) InvalidateThumb(key);
            Pump();
        }

        // O relógio das extrações em andamento: a que passou do prazo deixa o item com o ícone do tipo e libera a vaga.
        void ThumbWatch()
        {
            ThumbQueue<ThumbKey> q = _thumbQueue;
            if (q == null || IsDisposed) { if (_thumbTimer != null) _thumbTimer.Stop(); return; }
            ThumbShell.Pool.Sweep();   // a thread da que passou do prazo deixa de contar e outra nasce no lugar
            List<ThumbKey> late = q.Expire(ThumbClock.ElapsedMilliseconds);
            if (late.Count > 0)
            {
                foreach (ThumbKey key in late)
                {
                    if (key.Px == _thumbPx) Thumbs.Put(key, null, Tuning.ThumbEntryBytes);
                    string line = "sem resposta em " + Tuning.ThumbTimeoutMs + " ms, fica o ícone: " + key.Path;
                    Starter.Serial.Run(delegate { Log.Info("Miniatura", line); });
                }
#if DEV
                _thumbLate += late.Count;
#endif
                Pump();
            }
            // o que foi recusado (arquivo ainda preso num pedido anterior, presas demais) é tentado de novo daqui
            else if (q.Pending > 0 && q.Running < Tuning.ThumbParallel) Pump();
            if (q.Running == 0 && q.Pending == 0 && _thumbTimer != null) _thumbTimer.Stop();
        }

        // A miniatura chegou: só o quadro desse arquivo se repinta, se ele ainda está na tela (em qualquer linha).
        void InvalidateThumb(ThumbKey key)
        {
            if (!_tiles || !IsHandleCreated) return;
            int first, end;
            VisibleRange(out first, out end);
            for (int i = first; i < end; i++)
            {
                Item it = _shown[i];
                if (it == null || it.Size != key.Size || it.ModifiedUtc.Ticks != key.Ticks) continue;
                if (!string.Equals(it.Path, key.Path, StringComparison.OrdinalIgnoreCase)) continue;
                Rectangle r = TileRect(i);
                if (!r.IsEmpty) Invalidate(r);
            }
        }

#if DEV
        // Para o condutor de teste: o modo, a grade e o estado das miniaturas numa linha.
        internal string ThumbState()
        {
            int first = 0, end = 0, cols = 0;
            if (_tiles) { VisibleRange(out first, out end); cols = TileColumns(); }
            Rectangle ic = Rectangle.Empty, bounds = Rectangle.Empty;
            ItemRect(0, LVIR_ICON, out ic);
            ItemRect(0, LVIR_BOUNDS, out bounds);
            ThumbQueue<ThumbKey> q = _thumbQueue;
            return "modo " + ViewRules.Text(_mode) + (_tiles ? "" : _mode != ViewMode.Details ? " (em detalhes aqui)" : "") +
                "; lado " + _thumbPx + " px; quadro " + _tile.Width + "x" + _tile.Height + "; colunas " + cols + "; na tela " + first + ".." + end + " de " + _shown.Length +
                "; guardadas " + (_thumbs == null ? 0 : _thumbs.Count) + " (" + (_thumbs == null ? 0 : _thumbs.Bytes / 1024) + " KB)" +
                "; fila " + (q == null ? 0 : q.Pending) + ", extraindo " + (q == null ? 0 : q.Running) + ", presas (no programa) " + ThumbShell.Pool.Stuck +
                "; iniciadas " + _thumbStarted + ", com imagem " + _thumbShown + ", sem imagem " + _thumbNone + ", fora do prazo " + _thumbLate + ", descartadas " + _thumbDropped +
                (_thumbsPaused ? "; em pausa" : "") + "; " + ThumbShell.TypeIconStats + "; ícone0 " + ic + " item0 " + bounds;
        }

        // Um ponto do quadro do item (coordenadas da lista): no meio da miniatura ou no pé do nome. Vazio se não está na tela.
        internal Point TilePoint(string name, bool label)
        {
            for (int i = 0; i < _shown.Length; i++)
            {
                if (!string.Equals(_shown[i].Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                Rectangle r = TileRect(i);
                if (r.IsEmpty) break;
                return label ? new Point(r.X + r.Width / 2, r.Bottom - Theme.S(4)) : new Point(r.X + r.Width / 2, r.Y + Theme.S(Tuning.TilePad) + _thumbPx / 2);
            }
            return Point.Empty;
        }

        // Para a linha das abas: o modo e o que a aba guarda de miniaturas.
        internal string ThumbBrief
        {
            get
            {
                ThumbQueue<ThumbKey> q = _thumbQueue;
                return ViewRules.Text(_mode) + ", " + (_thumbs == null ? 0 : _thumbs.Count) + " miniaturas guardadas" +
                    (q != null && !q.Idle ? ", extraindo" : "") + (_thumbsPaused ? ", em pausa" : "");
            }
        }

        internal bool ThumbsIdle
        {
            get { return !_pumpPosted && (_thumbQueue == null || _thumbQueue.Idle); }
        }

        // O que o quadro do item mostra agora: "miniatura WxH", "sem miniatura" (resposta guardada), "à espera" ou "ícone do tipo".
        internal string ThumbOf(string name)
        {
            foreach (Item it in _shown)
            {
                if (!string.Equals(it.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (ViewRules.Kind(it) == ThumbKind.None) return "ícone do tipo";
                Bitmap t;
                if (_thumbs == null || !_thumbs.TryGet(ThumbKey.Of(it, _thumbPx), out t)) return "à espera";
                return t == null ? "sem miniatura" : "miniatura " + t.Width + "x" + t.Height;
            }
            return "não está na lista";
        }
#endif
    }
}
