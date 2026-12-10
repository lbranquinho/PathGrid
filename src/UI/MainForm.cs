using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace PathGrid.UI
{
    public sealed class MainForm : Form
    {
        public Pane LeftPane, RightPane;
        public QueuePanel Queue;

        // Botões da barra de comandos (ações em Commands).
        public PButton CopyButton, MoveButton, RenameButton, NewFolderButton, DeleteButton, FavoritesButton, ThemeButton;

        readonly Bar _commands;
        readonly Body _body;
        readonly Divider _divider;
        readonly StatusLine _status;
        readonly ToolTip _tips = new ToolTip();
        Pane _active;
        double _ratio = 0.5;      // largura do painel esquerdo / largura útil dos dois
        int _dragOffset = -1;     // >= 0 enquanto a divisória é arrastada

        public Pane Active { get { return _active; } }
        public Pane Other { get { return _active == LeftPane ? RightPane : LeftPane; } }

        // Para onde cada painel vai ao abrir e se mostra ocultos. Lidos das configurações antes da janela aparecer
        // (Settings.Get pode esperar a gravação em disco); o condutor de teste troca antes de abrir.
        public string StartLeft, StartRight;
        public bool StartShowHidden;
        bool _showHidden;

        public MainForm()
        {
            Starter.Init();   // as threads dos lançadores nascem aqui, não no primeiro pedido
            UiTrace.BindToThisThread();   // as etapas medidas são só as da thread da interface
            Text = "PathGrid";
            Font = Theme.F(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            DoubleBuffered = true;
            BackColor = Theme.P.Bg;
            if (Theme.AppIcon != null) Icon = Theme.AppIcon;

            _body = new Body(this);
            LeftPane = new Pane();
            RightPane = new Pane();
            _divider = new Divider();
            Queue = new QueuePanel();
            _body.Controls.Add(LeftPane);
            _body.Controls.Add(_divider);
            _body.Controls.Add(RightPane);
            _body.Controls.Add(Queue);
            _body.Layout += delegate { LayoutBody(); };
            Queue.Visible = false;
            Queue.DesiredHeightChanged += delegate { LayoutBody(); };
            Queue.Bind(CopyQueue.Instance);
            Queue.DetailsRequested += delegate(Job j) { Dialogs.JobDetails(this, j, CopyQueue.Instance); };

            _commands = new Bar(true) { Dock = DockStyle.Top, Height = Theme.S(44) };
            CopyButton = CommandButton("Copiar → F5", G.Copy);
            MoveButton = CommandButton("Mover → F6", G.Move);
            RenameButton = CommandButton("Renomear F2", G.Rename);
            NewFolderButton = CommandButton("Nova pasta F7", G.NewFolder);
            DeleteButton = CommandButton("Excluir", G.Delete);
            FavoritesButton = CommandButton("Favoritos", G.Star);
            ThemeButton = new PButton("", BtnKind.Ghost, null);
            ThemeButton.Size = new Size(Theme.S(36), Theme.S(32));
            ThemeButton.Click += delegate { Theme.Toggle(); };
            _commands.Controls.Add(ThemeButton);
            _commands.Layout += delegate { LayoutCommands(); };

            _status = new StatusLine { Dock = DockStyle.Bottom, Height = Theme.S(26) };

            // ordem importa no encaixe: o que preenche o meio entra primeiro
            Controls.Add(_body);
            Controls.Add(_commands);
            Controls.Add(_status);

            _active = LeftPane;
            LeftPane.Highlighted = true;
            LeftPane.Activated += delegate { SetActive(LeftPane); };
            RightPane.Activated += delegate { SetActive(RightPane); };
            LeftPane.MouseDown += delegate { SetActive(LeftPane); };
            RightPane.MouseDown += delegate { SetActive(RightPane); };
            StartLeft = Settings.Get("left", "");
            StartRight = Settings.Get("right", "");
            StartShowHidden = Settings.Get("showHidden", "") == "1";
            Commands.Attach(this);
            CopyButton.Click += delegate { Command(delegate { Commands.CopyToOther(this, false); }); };
            MoveButton.Click += delegate { Command(delegate { Commands.MoveToOther(this, false); }); };
            RenameButton.Click += delegate { Command(delegate { Commands.Rename(this); }); };
            NewFolderButton.Click += delegate { Command(delegate { Commands.NewFolder(this); }); };
            DeleteButton.Click += delegate { Command(delegate { Commands.Delete(this, false); }); };
            FavoritesButton.Click += delegate { OpenFavorites(); };
            _tips.SetToolTip(FavoritesButton, "Favoritos (Ctrl+D adiciona a pasta aberta)");

            _divider.MouseDown += OnDividerDown;
            _divider.MouseMove += OnDividerMove;
            _divider.MouseUp += OnDividerUp;
            _divider.DoubleClick += delegate { _ratio = 0.5; LayoutBody(); SaveSplitter(); };

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Math.Min(Theme.S(900), wa.Width), Math.Min(Theme.S(560), wa.Height));
            RestorePlacement();

            Theme.Changed += OnThemeChanged;
            ApplyColors();
        }

        // Botão da barra: o foco volta para a lista do painel ativo antes, para a edição do nome e as teclas seguirem nela.
        void Command(Action a)
        {
            _active.List.Focus();
            a();
        }

        // As teclas que mexem em arquivos só valem com uma lista de arquivos em foco; numa caixa de texto (endereço,
        // filtro, edição do nome) Del apaga um caractere e Ctrl+Z desfaz a digitação.
        bool FileKey(Keys keyData)
        {
            if (!LeftPane.List.Focused && !RightPane.List.Focused) return false;
            switch (keyData)
            {
                case Keys.F5: Commands.CopyToOther(this, false); return true;
                case Keys.Shift | Keys.F5: Commands.CopyToOther(this, true); return true;
                case Keys.F6: Commands.MoveToOther(this, false); return true;
                case Keys.Shift | Keys.F6: Commands.MoveToOther(this, true); return true;
                case Keys.F2: Commands.Rename(this); return true;
                case Keys.F7:
                case Keys.Control | Keys.Shift | Keys.N: Commands.NewFolder(this); return true;
                case Keys.Delete: Commands.Delete(this, false); return true;
                case Keys.Shift | Keys.Delete: Commands.Delete(this, true); return true;
                case Keys.Control | Keys.Z: Commands.Undo(this); return true;
                case Keys.Control | Keys.C: Commands.ClipboardCopy(this, false); return true;
                case Keys.Control | Keys.X: Commands.ClipboardCopy(this, true); return true;
                case Keys.Control | Keys.V: Commands.Paste(this); return true;
                case Keys.Alt | Keys.Enter: Commands.Properties(this); return true;
                case Keys.Control | Keys.D: Commands.AddFavorite(this); return true;
            }
            return false;
        }

        // ------------------------------------------------------------ favoritos

        const string TextNoFavorites = "Nenhum favorito ainda";
        const string TextAddFavorite = "Adicionar a pasta aberta (Ctrl+D)";
        const string TextRemoveFavorite = "Remover dos favoritos";
        bool _favRightClick;   // o botão direito desceu num favorito: o clique que vem junto não navega

        // O menu do botão Favoritos, montado a cada vez da lista em memória. Escolher um favorito vai para ele no painel
        // ativo; uma pasta que não existe mais segue a regra de falha do painel (a mensagem e a pasta mais próxima).
        internal ContextMenuStrip OpenFavorites()
        {
            _favRightClick = false;
            var menu = NewMenu();
            IList<string> favs = Commands.Favorites;
            IList<string> labels = FavoriteRules.MenuLabels(favs);
            for (int i = 0; i < favs.Count; i++)
            {
                string path = favs[i];
                var it = MenuItem(menu, labels[i], true, delegate
                {
                    if (_favRightClick) return;
                    Command(delegate { _active.Navigate(path); });
                });
                it.ToolTipText = path;
                // o Windows Forms entrega o clique do botão direito antes do MouseUp: a marca vem do MouseDown
                it.MouseDown += delegate(object s, MouseEventArgs e) { _favRightClick = e.Button == MouseButtons.Right; };
                it.MouseUp += delegate(object s, MouseEventArgs e)
                {
                    if (e.Button != MouseButtons.Right) return;
                    Point at = Cursor.Position;
                    menu.Close();
                    BeginInvoke((Action)delegate { OpenFavoriteActions(path, at); });
                };
            }
            if (favs.Count == 0) MenuItem(menu, TextNoFavorites, false, null);
            menu.Items.Add(new ToolStripSeparator());
            MenuItem(menu, TextAddFavorite, true, delegate { Command(delegate { Commands.AddFavorite(this); }); });
            menu.ShowItemToolTips = true;
            menu.Show(FavoritesButton, new Point(0, FavoritesButton.Height + Theme.S(2)));
            return menu;
        }

        // Botão direito num favorito do menu.
        internal ContextMenuStrip OpenFavoriteActions(string path, Point screen)
        {
            var menu = NewMenu();
            MenuItem(menu, TextRemoveFavorite, true, delegate { Commands.RemoveFavorite(this, path); });
            menu.Show(screen);
            return menu;
        }

        ContextMenuStrip NewMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new MenuRenderer(), ShowImageMargin = false, Font = Theme.F(9.5f) };
            menu.Closed += delegate
            {
                if (!_active.List.Focused) _active.List.Focus();
                // o clique no item chega depois de o menu fechar: descarta depois
                try { BeginInvoke((Action)menu.Dispose); }
                catch (InvalidOperationException) { menu.Dispose(); }
            };
            return menu;
        }

        static ToolStripMenuItem MenuItem(ContextMenuStrip menu, string text, bool enabled, Action click)
        {
            var it = new ToolStripMenuItem(text) { Enabled = enabled, Height = Theme.S(30) };
            if (click != null) it.Click += delegate { click(); };
            menu.Items.Add(it);
            return it;
        }

        PButton CommandButton(string text, string glyph)
        {
            var b = new PButton(text, BtnKind.Secondary, glyph);
            b.Height = Theme.S(32);
            _commands.Controls.Add(b);
            return b;
        }

        public void SetActive(Pane p)
        {
            if (p != LeftPane && p != RightPane) throw new ArgumentException("O painel não é desta janela.", "p");
            if (p == _active) return;
            _active = p;
            LeftPane.Highlighted = p == LeftPane;
            RightPane.Highlighted = p == RightPane;
            _body.Invalidate();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _showHidden = StartShowHidden;
            LeftPane.ShowHidden = RightPane.ShowHidden = _showHidden;
            LeftPane.Navigate(StartLeft ?? "");
            RightPane.Navigate(StartRight ?? "");
        }

        // Outro processo do programa pediu (instância única): traz a janela para a frente e, se veio uma pasta, o painel
        // ativo navega para ela. Na thread da interface.
        public void OpenFromOutside(string path)
        {
            if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9 /* SW_RESTORE */);
            Activate();
            SetForegroundWindow(Handle);
            if (!string.IsNullOrEmpty(path)) _active.Navigate(path);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _active.List.Focus();
#if DEV
            Application.AddMessageFilter(new LastMessageFilter());
            _stalls = new StallWatch(this);
#endif
        }

        // O que a barra de estado mostra agora (o condutor de teste e o aviso de ordenação que falhou).
        internal string StatusText { get { return _status.Message; } }

#if DEV
        StallWatch _stalls;

        // Vigia da meta M2: posta na thread da interface a cada Tuning.StallProbeMs e registra quando a resposta demora mais
        // que Tuning.StallLimitMs.
        sealed class StallWatch
        {
            readonly Control _ui;
            volatile bool _stop;

            readonly int _uiThread = NativeStack.CurrentThreadId();   // construída na thread da interface
            int _stacks;   // pilhas nativas tiradas nesta execução (no máximo 5)

            public StallWatch(Control ui)
            {
                _ui = ui;
                var t = new System.Threading.Thread(Loop) { IsBackground = true, Name = "pg-vigia-m2" };
                t.Start();
            }

            public void Stop() { _stop = true; }

            void Loop()
            {
                // um evento, um relógio e um delegado para todas as sondas: só uma está no ar por vez
                var answered = new System.Threading.ManualResetEventSlim(false);
                var clock = new System.Diagnostics.Stopwatch();
                Action answer = delegate { answered.Set(); };
                var seen = new Dictionary<string, int>();   // etapa em curso a cada amostra, enquanto a sonda espera
                while (!_stop)
                {
                    answered.Reset();
                    seen.Clear();
                    string stack = null;
                    long from = UiTrace.Now;
                    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    clock.Restart();
                    try { _ui.BeginInvoke(answer); }
                    catch (InvalidOperationException) { return; }   // a janela fechou
                    while (!_stop && !answered.Wait(Tuning.StallSampleMs))
                    {
                        if (clock.ElapsedMilliseconds <= Tuning.StallLimitMs / 2) continue;
                        string cur = UiTrace.Current;
                        if (cur.Length == 0) cur = "(fora das etapas; última mensagem " + MessageName(UiTrace.LastMessage, UiTrace.LastWindow) + ")";
                        int k;
                        seen.TryGetValue(cur, out k);
                        seen[cur] = k + 1;
                        // presa há 1 s: a pilha nativa da thread da interface diz em que ela espera
                        if (stack == null && clock.ElapsedMilliseconds >= 1000 && _stacks < 5)
                        {
                            _stacks++;
                            try { stack = NativeStack.Capture(_uiThread); }
                            catch (Exception ex) { stack = "falhou: " + ex.Message; }
                        }
                    }
                    if (_stop) return;
                    long ms = clock.ElapsedMilliseconds;
                    if (ms > Tuning.StallLimitMs) Report(ms, from, seen, GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
                    if (stack != null) UiTrace.Write("ui-stall", "pilha nativa da interface depois de 1 s: " + stack);
                    System.Threading.Thread.Sleep(Tuning.StallProbeMs);
                }
            }

            // O que rodava: as etapas terminadas dentro da espera (com o tempo de cada uma), as amostras da etapa em curso e
            // as coletas de lixo no meio. Uma etapa de fora (ainda não instrumentada) aparece pela última mensagem tirada.
            static void Report(long ms, long from, Dictionary<string, int> seen, int g0, int g1, int g2)
            {
                var sb = new System.Text.StringBuilder(ms + " ms");
                var done = UiTrace.Since(from);
                var parts = new List<string>();
                foreach (StageClock.Done d in done)
                    if (d.Ms >= 5 && d.Path.IndexOf(" > ", StringComparison.Ordinal) < 0) parts.Add(d.Path + " " + d.Ms.ToString("0.0") + " ms");
                sb.Append(" | etapas terminadas: ").Append(parts.Count == 0 ? "nenhuma de 5 ms ou mais" : string.Join(", ", parts));
                var inner = new List<string>();
                foreach (StageClock.Done d in done)
                    if (d.Ms >= 5 && d.Path.IndexOf(" > ", StringComparison.Ordinal) >= 0) inner.Add(d.Path + " " + d.Ms.ToString("0.0") + " ms");
                if (inner.Count > 0) sb.Append(" | por dentro: ").Append(string.Join(", ", inner));
                var samples = new List<string>();
                foreach (KeyValuePair<string, int> s in seen) samples.Add(s.Key + " ×" + s.Value);
                if (samples.Count > 0) sb.Append(" | em curso (amostras a cada ").Append(Tuning.StallSampleMs).Append(" ms): ").Append(string.Join(", ", samples));
                sb.Append(" | GC +").Append(g0).Append('/').Append(g1).Append('/').Append(g2);
                UiTrace.Write("ui-stall", sb.ToString());
            }

            static string MessageName(int msg, IntPtr hwnd)
            {
                string name;
                switch (msg)
                {
                    case 0x000F: name = "WM_PAINT"; break;
                    case 0x0113: name = "WM_TIMER"; break;
                    case 0x0100: name = "WM_KEYDOWN"; break;
                    case 0x0102: name = "WM_CHAR"; break;
                    case 0x0200: name = "WM_MOUSEMOVE"; break;
                    case 0x0201: name = "WM_LBUTTONDOWN"; break;
                    case 0x0202: name = "WM_LBUTTONUP"; break;
                    case 0x020A: name = "WM_MOUSEWHEEL"; break;
                    default: name = msg == InvokeMessage ? "BeginInvoke (fila de delegados)" : "0x" + msg.ToString("X4"); break;
                }
                Control c = null;
                try { c = Control.FromHandle(hwnd); }
                catch (Exception) { }
                return name + (c != null ? " para " + c.GetType().Name : "");
            }

            static readonly int InvokeMessage = RegisterWindowMessage("WindowsForms12_ThreadCallbackMessage");

            [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            static extern int RegisterWindowMessage(string name);
        }

        // A pilha nativa de outra thread (diagnóstico de travadas, só DEV): suspende a thread, desenrola pela tabela de
        // exceções (.pdata) de cada módulo, lida direto da memória, e solta. Enquanto ela está suspensa nada aqui aloca
        // memória gerenciada nem toma cadeado do carregador; para no primeiro endereço fora de um módulo (código JIT).
        // Uma coleta de lixo começada por outra thread nesse meio prenderia as duas (a coleta espera a interface, que
        // está suspensa; esta thread para na volta de GetThreadContext/RtlVirtualUnwind esperando a coleta): a captura
        // roda numa região sem coleta (GC.TryStartNoGCRegion). Fica o risco de outra thread alocar mais que
        // Tuning.StackCaptureNoGcBytes no meio milissegundo da captura; se a região não puder ser aberta, não captura.
        static class NativeStack
        {
            [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
            [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr OpenThread(int access, bool inherit, int id);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int SuspendThread(IntPtr h);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int ResumeThread(IntPtr h);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetThreadContext(IntPtr h, IntPtr ctx);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            static extern IntPtr RtlVirtualUnwind(int type, long imageBase, long pc, IntPtr entry, IntPtr ctx, out IntPtr handlerData, out long establisher, IntPtr pointers);

            public static int CurrentThreadId() { return GetCurrentThreadId(); }

            // Uma coleta no meio (outra thread passou do limite) já fechou a região: aí lança, e não há o que fazer.
            static void EndNoGc()
            {
                try { GC.EndNoGCRegion(); }
                catch (Exception) { }
            }

            public static string Capture(int threadId)
            {
                var mods = new List<System.Diagnostics.ProcessModule>();
                foreach (System.Diagnostics.ProcessModule m in System.Diagnostics.Process.GetCurrentProcess().Modules) mods.Add(m);
                int nm = mods.Count;
                long[] bases = new long[nm], ends = new long[nm];
                for (int i = 0; i < nm; i++)
                {
                    bases[i] = mods[i].BaseAddress.ToInt64();
                    ends[i] = bases[i] + mods[i].ModuleMemorySize;
                }
                long[] frames = new long[48];
                int count = 0;
                IntPtr raw = System.Runtime.InteropServices.Marshal.AllocHGlobal(0x4D0 + 16);
                IntPtr ctx = new IntPtr((raw.ToInt64() + 15) & ~15L);
                IntPtr h = OpenThread(0x0002 | 0x0008, false, threadId);   // SUSPEND_RESUME, GET_CONTEXT
                if (h == IntPtr.Zero) { System.Runtime.InteropServices.Marshal.FreeHGlobal(raw); return "sem acesso à thread"; }
                try
                {
                    for (int o = 0; o < 0x4D0; o += 8) System.Runtime.InteropServices.Marshal.WriteInt64(ctx, o, 0);
                    System.Runtime.InteropServices.Marshal.WriteInt32(ctx, 0x30, 0x100003);   // CONTEXT_AMD64 | CONTROL | INTEGER
                    bool noGc = false;
                    try { noGc = GC.TryStartNoGCRegion(Tuning.StackCaptureNoGcBytes); }
                    catch (Exception) { }
                    if (!noGc) return "sem região livre de coleta: não capturou";
                    if (SuspendThread(h) < 0) { EndNoGc(); return "não suspendeu"; }
                    try
                    {
                        if (!GetThreadContext(h, ctx)) return "sem contexto";
                        while (count < frames.Length)
                        {
                            long rip = System.Runtime.InteropServices.Marshal.ReadInt64(ctx, 0xF8);
                            if (rip == 0) break;
                            frames[count++] = rip;
                            int mi = -1;
                            for (int i = 0; i < nm; i++) if (rip >= bases[i] && rip < ends[i]) { mi = i; break; }
                            if (mi < 0) break;   // código JIT ou desconhecido: para aqui
                            IntPtr entry = FindEntry(bases[mi], rip);
                            if (entry == IntPtr.Zero)
                            {
                                // função folha: o endereço de volta está no topo da pilha
                                long rsp = System.Runtime.InteropServices.Marshal.ReadInt64(ctx, 0x98);
                                System.Runtime.InteropServices.Marshal.WriteInt64(ctx, 0xF8, System.Runtime.InteropServices.Marshal.ReadInt64(new IntPtr(rsp)));
                                System.Runtime.InteropServices.Marshal.WriteInt64(ctx, 0x98, rsp + 8);
                            }
                            else
                            {
                                IntPtr hd;
                                long est;
                                RtlVirtualUnwind(0, bases[mi], rip, entry, ctx, out hd, out est, IntPtr.Zero);
                            }
                        }
                    }
                    finally
                    {
                        ResumeThread(h);
                        EndNoGc();
                    }
                }
                finally
                {
                    CloseHandle(h);
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(raw);
                }
                var parts = new List<string>();
                for (int f = 0; f < count; f++)
                {
                    int mi = -1;
                    for (int i = 0; i < nm; i++) if (frames[f] >= bases[i] && frames[f] < ends[i]) { mi = i; break; }
                    parts.Add(mi < 0 ? "0x" + frames[f].ToString("X") + " (fora de módulo: JIT?)" : Name(mods[mi].ModuleName, bases[mi], frames[f]));
                }
                return string.Join(" <- ", parts);
            }

            // RUNTIME_FUNCTION da tabela de exceções do módulo (busca binária), lida da imagem em memória.
            static IntPtr FindEntry(long b, long pc)
            {
                IntPtr basePtr = new IntPtr(b);
                int nt = System.Runtime.InteropServices.Marshal.ReadInt32(basePtr, 0x3C);
                int opt = nt + 24;
                if (System.Runtime.InteropServices.Marshal.ReadInt16(basePtr, opt) != 0x20B) return IntPtr.Zero;   // não é PE32+
                int dirRva = System.Runtime.InteropServices.Marshal.ReadInt32(basePtr, opt + 112 + 3 * 8);
                int dirSize = System.Runtime.InteropServices.Marshal.ReadInt32(basePtr, opt + 112 + 3 * 8 + 4);
                if (dirRva == 0 || dirSize < 12) return IntPtr.Zero;
                long rva = pc - b;
                int lo = 0, hi = dirSize / 12 - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    long e = b + dirRva + mid * 12L;
                    uint begin = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(new IntPtr(e));
                    uint end = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(new IntPtr(e + 4));
                    if (rva < begin) hi = mid - 1;
                    else if (rva >= end) lo = mid + 1;
                    else return new IntPtr(e);
                }
                return IntPtr.Zero;
            }

            // módulo!exportação+deslocamento, pela exportação mais próxima abaixo do endereço.
            static string Name(string module, long b, long pc)
            {
                string best = null;
                long bestRva = -1, rva = pc - b;
                try
                {
                    IntPtr basePtr = new IntPtr(b);
                    int nt = System.Runtime.InteropServices.Marshal.ReadInt32(basePtr, 0x3C);
                    int exp = System.Runtime.InteropServices.Marshal.ReadInt32(basePtr, nt + 24 + 112);
                    if (exp != 0)
                    {
                        IntPtr ed = new IntPtr(b + exp);
                        int names = System.Runtime.InteropServices.Marshal.ReadInt32(ed, 24);
                        int funcs = System.Runtime.InteropServices.Marshal.ReadInt32(ed, 28);
                        int nameTab = System.Runtime.InteropServices.Marshal.ReadInt32(ed, 32);
                        int ordTab = System.Runtime.InteropServices.Marshal.ReadInt32(ed, 36);
                        for (int i = 0; i < names; i++)
                        {
                            int ord = (ushort)System.Runtime.InteropServices.Marshal.ReadInt16(new IntPtr(b + ordTab + i * 2));
                            long f = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(new IntPtr(b + funcs + ord * 4));
                            if (f <= rva && f > bestRva)
                            {
                                bestRva = f;
                                best = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(new IntPtr(b + System.Runtime.InteropServices.Marshal.ReadInt32(new IntPtr(b + nameTab + i * 4))));
                            }
                        }
                    }
                }
                catch (Exception) { }
                return best == null ? module + "+0x" + rva.ToString("X") : module + "!" + best + "+0x" + (rva - bestRva).ToString("X");
            }
        }

        // Guarda a última mensagem tirada da fila pela thread da interface, para o vigia nomear uma travada fora das etapas.
        sealed class LastMessageFilter : IMessageFilter
        {
            public bool PreFilterMessage(ref Message m)
            {
                UiTrace.SetLastMessage(m.Msg, m.HWnd);
                return false;
            }
        }
#endif

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (FileKey(keyData)) return true;
            switch (keyData)
            {
                case Keys.Tab:
                case Keys.Shift | Keys.Tab:
                    Other.List.Focus();
                    return true;
                case Keys.Control | Keys.H:
                    _showHidden = !_showHidden;
                    LeftPane.ShowHidden = RightPane.ShowHidden = _showHidden;
                    SettingsWriter.Set("showHidden", _showHidden ? "1" : "0");
                    Status(_showHidden ? "Mostrando itens ocultos e de sistema" : "Itens ocultos e de sistema escondidos");
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Pode ser chamado de qualquer thread. Nulo ou vazio limpa a linha. Fora da thread da interface só posta: com a
        // janela fechando, InvokeRequired pode dizer false e a linha seria mexida da thread errada.
        public void Status(string message)
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _uiThread)
            {
                try { BeginInvoke((Action)delegate { Status(message); }); }
                catch (InvalidOperationException) { }   // a janela fechou no meio do caminho
                return;
            }
            if (IsDisposed) return;
            _status.Message = message ?? "";
        }

        readonly int _uiThread = System.Threading.Thread.CurrentThread.ManagedThreadId;

        // ------------------------------------------------------------ disposição

        void LayoutCommands()
        {
            int pad = Theme.S(8), gap = Theme.S(6), h = Theme.S(32);
            int y = (_commands.Height - h) / 2;
            int x = pad;
            foreach (PButton b in new[] { CopyButton, MoveButton, RenameButton, NewFolderButton, DeleteButton })
            {
                b.Bounds = new Rectangle(x, y, b.PreferredWidth, h);
                x += b.Width + gap;
            }
            ThemeButton.Location = new Point(_commands.Width - pad - ThemeButton.Width, y);
            int fw = FavoritesButton.PreferredWidth;
            FavoritesButton.Bounds = new Rectangle(ThemeButton.Left - gap - fw, y, fw, h);
        }

        Rectangle Inner()
        {
            int pad = Theme.S(8);
            return new Rectangle(pad, pad, _body.ClientSize.Width - 2 * pad, _body.ClientSize.Height - 2 * pad);
        }

        // Largura do painel esquerdo para a proporção atual, com cada painel de pelo menos S(280).
        int LeftWidth(int avail, double ratio)
        {
            int min = Theme.S(280);
            if (avail < 2 * min) return avail / 2;
            int lw = (int)Math.Round(avail * ratio);
            return Math.Max(min, Math.Min(avail - min, lw));
        }

        void LayoutBody()
        {
            Rectangle inner = Inner();
            if (inner.Width <= 0 || inner.Height <= 0) return;
            int gap = Theme.S(8);
            // a fila mostra todas as linhas até uma parte da janela; acima disso, rola
            int qh = Math.Min(Queue.DesiredHeight, inner.Height * Tuning.QueueMaxHeightPercent / 100);
            Queue.Visible = qh > 0;
            if (qh > 0) Queue.Bounds = new Rectangle(inner.X, inner.Bottom - qh, inner.Width, qh);
            int h = Math.Max(0, inner.Height - (qh > 0 ? qh + gap : 0));
            int avail = Math.Max(0, inner.Width - gap);
            int lw = LeftWidth(avail, _ratio);
            LeftPane.Bounds = new Rectangle(inner.X, inner.Y, lw, h);
            // 1 px de folga de cada lado para não cobrir a moldura dos painéis
            _divider.Bounds = new Rectangle(inner.X + lw + 1, inner.Y, gap - 2, h);
            RightPane.Bounds = new Rectangle(inner.X + lw + gap, inner.Y, avail - lw, h);
            _body.Invalidate();
        }

        void OnDividerDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _dragOffset = e.X;
        }

        void OnDividerMove(object sender, MouseEventArgs e)
        {
            if (_dragOffset < 0) return;
            Rectangle inner = Inner();
            int avail = inner.Width - Theme.S(8);
            if (avail <= 0) return;
            int x = _body.PointToClient(Cursor.Position).X - _dragOffset - 1 - inner.X;
            _ratio = LeftWidth(avail, (double)x / avail) / (double)avail;
            LayoutBody();
            _body.Update();
        }

        void OnDividerUp(object sender, MouseEventArgs e)
        {
            if (_dragOffset < 0) return;
            _dragOffset = -1;
            SaveSplitter();
        }

        void SaveSplitter()
        {
            SettingsWriter.Set("splitter", _ratio.ToString("0.0000", CultureInfo.InvariantCulture));
        }

        // ------------------------------------------------------------ posição da janela

        void RestorePlacement()
        {
            double r;
            if (double.TryParse(Settings.Get("splitter", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out r) && r > 0 && r < 1)
                _ratio = r;

            StartPosition = FormStartPosition.Manual;
            bool max;
            Rectangle saved = ParseWindow(Settings.Get("window", ""), out max);
            if (saved != Rectangle.Empty && OnSomeScreen(saved))
            {
                Bounds = saved;
                if (max) WindowState = FormWindowState.Maximized;
                return;
            }
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w = Math.Min(wa.Width, Math.Max(MinimumSize.Width, wa.Width * 8 / 10));
            int h = Math.Min(wa.Height, Math.Max(MinimumSize.Height, wa.Height * 8 / 10));
            Bounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
        }

        static Rectangle ParseWindow(string s, out bool max)
        {
            max = false;
            string[] parts = (s ?? "").Split(',');
            if (parts.Length != 5) return Rectangle.Empty;
            int[] v = new int[5];
            for (int i = 0; i < 5; i++)
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i])) return Rectangle.Empty;
            if (v[2] <= 0 || v[3] <= 0) return Rectangle.Empty;
            max = v[4] == 1;
            return new Rectangle(v[0], v[1], v[2], v[3]);
        }

        // A janela só volta para onde estava se um pedaço útil dela cair numa tela ainda conectada.
        static bool OnSomeScreen(Rectangle r)
        {
            foreach (Screen s in Screen.AllScreens)
            {
                Rectangle hit = Rectangle.Intersect(s.WorkingArea, r);
                if (hit.Width >= Theme.S(200) && hit.Height >= Theme.S(100)) return true;
            }
            return false;
        }

        // ------------------------------------------------------------ fechar com trabalho em andamento

        // As threads de trabalho são de fundo: o processo saindo as mata no meio. Por isso a janela só fecha de fato quando
        // nada mais mexe no disco (Commands.CloseInventory: a fila, o desfazer, renomear e nova pasta, os fins ainda por
        // registrar), ou quando o dono escolhe "Sair assim mesmo" sabendo o que fica para trás. A espera é um relógio na
        // thread da interface, que só lê estados e nunca espera ninguém: a janela continua respondendo.
        bool _closeConfirmed;   // pode fechar de fato
        bool _closeWaiting;     // cancelado tudo, esperando parar
        bool _closeByUser;      // a espera começou pela escolha do dono, não só pelo encerramento do Windows
        bool _endingSession;    // o Windows pediu para encerrar a sessão e ainda não desistiu: nenhuma pergunta
        bool _blockReason;      // o motivo do bloqueio do encerramento está registrado no Windows
        bool _askingStuck;      // a pergunta do prazo está aberta
        int _checkFailures;     // batidas seguidas em que conferir o que roda falhou
        Form _stuckQuestion;
        Timer _closeTimer;
        System.Diagnostics.Stopwatch _closeClock;

        // O que o dono deixou para trás ao sair assim mesmo: Program grava depois que a janela fecha, fora da interface.
        static IList<string> _exitLog;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || _closeConfirmed) return;
            if (_closeWaiting) { e.Cancel = true; return; }
            try
            {
                if (e.CloseReason == CloseReason.WindowsShutDown)
                {
                    // ninguém para responder: segura só se algo ainda mexe no disco
                    if (HoldForSessionEnd()) e.Cancel = true;
                    return;
                }
                CloseState s = Commands.CloseInventory();
                string ask = CloseRules.AskText(s);
                if (ask == null) return;
                e.Cancel = true;
                if (!Dialogs.Confirm(this, CloseRules.Title, ask, CloseRules.AskOk(s), CloseRules.AskCancel(s))) return;
                CloseState now = Commands.CloseInventory();
                if (!now.Busy)
                {
                    // só pendências, ou tudo parou enquanto a pergunta estava aberta
                    _exitLog = CloseRules.AbandonLog(now);
                    _closeConfirmed = true;
                    BeginInvoke((Action)Close);
                    return;
                }
                _closeByUser = true;
                StartCloseWait();
            }
            catch (Exception ex)
            {
                // uma falha aqui não fecha nada sozinha: o dono decide, sabendo que não deu para conferir
                LogLater(ex);
                e.Cancel = true;
                if (_closeWaiting) return;
                if (!Dialogs.Confirm(this, CloseRules.Title, CloseRules.TextCheckFailed, CloseRules.TextLeaveAnyway, CloseRules.TextBack)) return;
                _exitLog = new[] { TextLeftUnchecked };
                _closeConfirmed = true;
                BeginInvoke((Action)Close);
            }
        }

        const string TextLeftUnchecked = "saiu sem conferir o que estava em andamento (ver o erro acima)";
        internal const string TextNotClosing = "A janela não vai fechar agora. O que estava em andamento foi cancelado; o que já tinha terminado ficou.";

        // Cancela tudo e começa a esperar. O que entrar na fila durante a espera (o trabalho de volta de um desfazer) é
        // cancelado a cada batida.
        void StartCloseWait()
        {
            _closeWaiting = true;
            UseWaitCursor = true;
            _closeClock = System.Diagnostics.Stopwatch.StartNew();
            if (_closeTimer == null)
            {
                _closeTimer = new Timer { Interval = Tuning.CloseSliceMs };
                _closeTimer.Tick += delegate { CloseTick(); };
            }
            _closeTimer.Start();
            CloseTick();
        }

        void CloseTick()
        {
            if (_closeConfirmed || IsDisposed || !_closeWaiting) return;
            try
            {
                CancelAll();
                CloseState s = Commands.CloseInventory();
                if (_askingStuck)
                {
                    // tudo parou com a pergunta do prazo aberta: ela perde o sentido
                    if (!s.Busy && _stuckQuestion != null) _stuckQuestion.DialogResult = DialogResult.Cancel;
                    _checkFailures = 0;
                    return;
                }
                CloseStep step = CloseRules.Next(s, _closeClock.ElapsedMilliseconds);
                if (step == CloseStep.Close) { FinishClose(s); return; }
                Status(CloseRules.FinishingStatus(s));
                if (step == CloseStep.Wait || _endingSession)   // no encerramento, quem decide é o dono na tela do Windows
                {
                    _checkFailures = 0;
                    return;
                }
                bool leave = AskStuck(s);
                s = Commands.CloseInventory();   // pode ter parado enquanto a pergunta estava aberta
                if (!s.Busy || leave) { FinishClose(s); return; }
                _closeClock.Restart();   // "Continuar esperando": outro prazo inteiro antes de perguntar de novo
                _checkFailures = 0;      // a batida inteira deu certo
            }
            catch (Exception ex)
            {
                LogLater(ex);   // a espera continua na próxima batida
                _checkFailures++;
                // falhando sempre, a janela nunca fecharia: o dono decide (no encerramento, a tela do Windows decide)
                if (!CloseRules.GiveUpChecking(_checkFailures) || _endingSession || _askingStuck) return;
                _checkFailures = 0;
                _askingStuck = true;
                bool leave;
                try { leave = Dialogs.Confirm(this, CloseRules.Title, CloseRules.TextCheckFailed, CloseRules.TextLeaveAnyway, CloseRules.TextBack); }
                finally { _askingStuck = false; }
                if (!_closeWaiting || _closeConfirmed) return;
                if (leave)
                {
                    if (_closeTimer != null) _closeTimer.Stop();
                    // uma última tentativa de dizer no registro o que ficou
                    try { _exitLog = CloseRules.AbandonLog(Commands.CloseInventory()); }
                    catch (Exception) { _exitLog = null; }
                    var lines = new List<string> { TextLeftUnchecked };
                    if (_exitLog != null) lines.AddRange(_exitLog);
                    _exitLog = lines;
                    ReleaseSessionBlock();
                    _closeConfirmed = true;
                    Close();
                }
                else StopCloseWait(TextNotClosing);
            }
        }

        bool AskStuck(CloseState s)
        {
            _askingStuck = true;
            try
            {
                return Dialogs.Confirm(this, CloseRules.Title, CloseRules.StuckText(s, _closeClock.ElapsedMilliseconds),
                    CloseRules.TextLeaveAnyway, CloseRules.TextKeepWaiting, delegate(Form q) { _stuckQuestion = q; });
            }
            finally
            {
                _askingStuck = false;
                _stuckQuestion = null;
            }
        }

        // s: o que ainda roda (sair assim mesmo) e as pendências, para o registro; vazio quando tudo parou limpo.
        void FinishClose(CloseState s)
        {
            if (_closeTimer != null) _closeTimer.Stop();
            ReleaseSessionBlock();
            _exitLog = CloseRules.AbandonLog(s);
            _closeConfirmed = true;
            Close();
        }

        // ---- encerramento da sessão do Windows ----
        // Com algo mexendo no disco, o pedido do Windows é segurado: o motivo aparece na tela de encerramento, tudo é
        // cancelado e a janela fecha sozinha quando tudo parar (o Windows segue então). Nada espera na thread da interface.
        // Se o dono escolher encerrar assim mesmo na tela do Windows, o que ficar para trás é o mesmo de uma queda de energia.

        const int WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool ShutdownBlockReasonCreate(IntPtr hWnd, string reason);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ShutdownBlockReasonDestroy(IntPtr hWnd);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_QUERYENDSESSION && !_closeConfirmed && HoldForSessionEnd())
            {
                m.Result = IntPtr.Zero;   // ainda não
                return;
            }
            if (m.Msg == WM_ENDSESSION && !_closeConfirmed) SessionEnded(m.WParam != IntPtr.Zero);
            base.WndProc(ref m);
        }

        // true: algo ainda mexe no disco, e o encerramento fica segurado até parar.
        bool HoldForSessionEnd()
        {
            try
            {
                CloseState s = Commands.CloseInventory();
                if (!CloseRules.HoldsSessionEnd(s))
                {
                    if (s.Undecided > 0) _exitLog = CloseRules.AbandonLog(s);   // as pendências saem com a sessão
                    return false;
                }
                _endingSession = true;
                if (!_blockReason) _blockReason = ShutdownBlockReasonCreate(Handle, CloseRules.ShutdownReasonFor(s));
                string what = CloseRules.FinishingStatus(s);
                Starter.Serial.Run(delegate { Log.Info("Fechar", "o Windows pediu para encerrar a sessão; cancelando e esperando. " + what); });
                if (!_closeWaiting) StartCloseWait();
                return true;
            }
            catch (Exception ex)
            {
                // sem conferir, o lado seguro é segurar: a tela do Windows deixa o dono encerrar assim mesmo
                LogLater(ex);
                if (!_closeWaiting)
                    try { StartCloseWait(); }
                    catch (Exception again) { LogLater(again); }
                return true;
            }
        }

        void SessionEnded(bool ending)
        {
            try
            {
                if (!ending)
                {
                    // o Windows desistiu: se a espera foi só por ele, a janela fica aberta (o que foi cancelado, ficou)
                    _endingSession = false;
                    ReleaseSessionBlock();
                    if (_closeWaiting && !_closeByUser) StopCloseWait(TextSessionKept);
                    return;
                }
                // o processo pode ser encerrado a qualquer momento depois de voltar daqui: o registro vai agora, com prazo
                CloseState s = Commands.CloseInventory();
                IList<string> lines = CloseRules.SessionEndLog(s);
                _exitLog = null;   // já vai aqui: não repetir depois
                if (lines.Count == 0) return;
                var written = new System.Threading.ManualResetEventSlim(false);
                Starter.Serial.Run(delegate
                {
                    try { foreach (string line in lines) Log.Info("Fechar", line); }
                    finally { written.Set(); }
                });
                written.Wait(Tuning.EndSessionLogMs);   // com prazo, como antes
            }
            catch (Exception ex) { LogLater(ex); }
        }

        internal const string TextSessionKept = "O Windows não encerrou. O que estava em andamento foi cancelado; o que já tinha terminado ficou.";

        void StopCloseWait(string message)
        {
            if (_closeTimer != null) _closeTimer.Stop();
            _closeWaiting = false;
            _closeByUser = false;
            UseWaitCursor = false;
            Status(message);
        }

        void ReleaseSessionBlock()
        {
            if (!_blockReason) return;
            _blockReason = false;
            try { ShutdownBlockReasonDestroy(Handle); }
            catch (Exception ex) { LogLater(ex); }
        }

        // Enquanto a janela espera para fechar, nenhuma operação nova começa.
        internal bool ClosingForCopies { get { return _closeWaiting; } }
        internal const string TextClosing = "A janela está fechando: nenhuma operação nova começa.";

        static void CancelAll()
        {
            foreach (Job j in CopyQueue.Instance.Jobs) j.Cancel();
        }

        // O registro grava no disco: nunca na thread da interface.
        static void LogLater(Exception ex)
        {
            Starter.Serial.Run(delegate { Log.Error("Fechar", ex); });
        }

        // Depois que a janela fechou (Program, fora do laço da interface): o que foi deixado para trás vai para o registro.
        internal static void WriteExitRecord()
        {
            IList<string> log = _exitLog;
            if (log != null) foreach (string line in log) Log.Info("Fechar", line);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            bool max = WindowState == FormWindowState.Maximized;
            SettingsWriter.Set("window", string.Join(",", new[] {
                b.X.ToString(CultureInfo.InvariantCulture), b.Y.ToString(CultureInfo.InvariantCulture),
                b.Width.ToString(CultureInfo.InvariantCulture), b.Height.ToString(CultureInfo.InvariantCulture),
                max ? "1" : "0" }));
            SettingsWriter.Set("left", LeftPane.CurrentPath);
            SettingsWriter.Set("right", RightPane.CurrentPath);
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------ tema

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RecycleBin.OwnerWindow = Handle;
            Theme.ApplyWindow(this);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (RecycleBin.OwnerWindow == Handle) RecycleBin.OwnerWindow = IntPtr.Zero;
            base.OnHandleDestroyed(e);
        }

        void OnThemeChanged(object sender, EventArgs e)
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != _uiThread)
            {
                try { BeginInvoke((Action)delegate { OnThemeChanged(sender, e); }); }
                catch (InvalidOperationException) { }
                return;
            }
            if (IsDisposed) return;
            Theme.ApplyWindow(this);
            ApplyColors();
        }

        void ApplyColors()
        {
            BackColor = Theme.P.Bg;
            Theme.Restyle(this, Theme.P.Bg);
            // mostra o tema para onde o botão leva
            ThemeButton.Glyph = Theme.P.Dark ? G.Sun : G.Moon;
            _tips.SetToolTip(ThemeButton, Theme.P.Dark ? "Tema claro" : "Tema escuro");
            ThemeButton.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
#if DEV
                if (_stalls != null) _stalls.Stop();
#endif
                Theme.Changed -= OnThemeChanged;
                Commands.Detach(this);
                _tips.Dispose();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------ peças da janela

        // Barra de cima (comandos): fundo da lateral e linha de borda embaixo.
        sealed class Bar : Panel, IThemed
        {
            readonly bool _lineBelow;

            public Bar(bool lineBelow)
            {
                _lineBelow = lineBelow;
                DoubleBuffered = true;
                BackColor = Theme.P.Side;
            }

            public void ApplyTheme(Color surface) { BackColor = Theme.P.Side; Invalidate(); }
            public Color Surface { get { return BackColor; } }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                int y = _lineBelow ? Height - 1 : 0;
                using (var pen = new Pen(Theme.P.Border)) e.Graphics.DrawLine(pen, 0, y, Width, y);
            }
        }

        // Área do meio: desenha a moldura dos painéis e da fila; a do painel ativo em azul.
        sealed class Body : Panel
        {
            readonly MainForm _form;

            public Body(MainForm form)
            {
                _form = form;
                Dock = DockStyle.Fill;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Frame(e.Graphics, _form.LeftPane, _form._active == _form.LeftPane);
                Frame(e.Graphics, _form.RightPane, _form._active == _form.RightPane);
                if (_form.Queue.Visible) Frame(e.Graphics, _form.Queue, false);
            }

            static void Frame(Graphics g, Control c, bool active)
            {
                Rectangle r = c.Bounds;
                r.Inflate(1, 1);
                using (var pen = new Pen(active ? Theme.P.Blue : Theme.P.Border))
                    g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
        }

        // Divisória arrastável entre os painéis; duplo clique volta a meio a meio.
        sealed class Divider : PControl
        {
            public Divider()
            {
                Cursor = Cursors.VSplit;
            }

            public override void ApplyTheme(Color surface) { BackColor = surface; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                if (!Hover && !Down) return;
                int x = Width / 2;
                using (var pen = new Pen(Theme.P.Blue, Math.Max(1f, Theme.Sf(2))))
                    e.Graphics.DrawLine(pen, x, 0, x, Height);
            }
        }

        // Barra de estado de uma linha.
        sealed class StatusLine : PControl
        {
            string _message = "";

            public string Message
            {
                get { return _message; }
                set { _message = value ?? ""; Invalidate(); }
            }

            public StatusLine() { BackColor = Theme.P.Side; }

            public override void ApplyTheme(Color surface) { BackColor = Theme.P.Side; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                using (var pen = new Pen(Theme.P.Border)) g.DrawLine(pen, 0, 0, Width, 0);
                Theme.Text(g, _message, Theme.F(9f), Theme.P.Text2,
                    new Rectangle(Theme.S(10), 1, Width - Theme.S(20), Height - 1), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
