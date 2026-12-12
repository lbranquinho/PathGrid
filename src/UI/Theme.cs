using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PathGrid.UI
{
    public sealed class Palette
    {
        public bool Dark;
        public Color Bg, Side, Card, CardHi, Border, Input, Text, Text2, Text3, Blue, Ok, Danger, Warn;
        public Color SelDim;   // a seleção do painel que não está ativo
        // Cada área tem a sua cor de fundo. No tema escuro várias repetem outra (CardDim = Card, Nav = Bg, Tabs e Status =
        // Side, Address e Queue = Card, Track = Border); no claro são tons vizinhos de azul-acinzentado, para o painel
        // ativo se destacar e as áreas não se misturarem.
        public Color CardDim;  // a lista do painel que não está ativo (Card é a do ativo)
        public Color Nav;      // a barra lateral
        public Color Tabs;     // a faixa de abas
        public Color Address;  // a barra de endereço (e a aba da frente, que encosta nela)
        public Color Queue;    // o painel da fila
        public Color Status;   // a linha de estado da janela
        public Color Track;    // o trilho das barras de ocupação e de progresso
        public bool SelDimSolid;   // SelDim é um tom escuro: o texto sobre ela é claro, como na seleção do painel ativo
    }

    // Ícones da fonte Segoe Fluent Icons (Win11) / Segoe MDL2 Assets (Win10).
    public static class G
    {
        public const string Copy = "\uE8C8", Move = "\uE8C6", Rename = "\uE8AC", NewFolder = "\uE8F4",
            Delete = "\uE74D", Sun = "\uE706", Moon = "\uE708", Folder = "\uE8B7", Search = "\uE721",
            Check = "\uE73E", Close = "\uE711", Warn = "\uE7BA", Info = "\uE946", Drive = "\uEDA2",
            Phone = "\uE8EA", Up = "\uE74A", Back = "\uE72B", Forward = "\uE72A", Pause = "\uE769", Play = "\uE768",
            ChevronUp = "\uE70E", ChevronDown = "\uE70D", Star = "\uE734",
            Sort = "\uE8CB", View = "\uE8FD", More = "\uE712";
    }

    public static class Theme
    {
        public static readonly Palette DarkP = new Palette
        {
            Dark = true,
            Bg = Hex("#18191B"), Side = Hex("#1F2023"), Card = Hex("#25262A"), CardHi = Hex("#2F3A55"),
            Border = Hex("#34363A"), Input = Hex("#1A1B1E"),
            Text = Hex("#E6E6E6"), Text2 = Hex("#A9ABB0"), Text3 = Hex("#8B8D93"),
            Blue = Hex("#0A84FF"), Ok = Hex("#3ECF6E"), Danger = Hex("#FF5A5A"), Warn = Hex("#FFD166"), SelDim = Hex("#3A3C42"),
            // as mesmas cores de sempre: no tema escuro estas áreas não têm tom próprio
            CardDim = Hex("#25262A"), Nav = Hex("#18191B"), Tabs = Hex("#1F2023"), Address = Hex("#25262A"), Queue = Hex("#25262A"),
            Status = Hex("#1F2023"), Track = Hex("#34363A"), SelDimSolid = false
        };

        // Azul-acinzentado: o fundo da janela é o tom mais fechado, a lista do painel ativo é um cartão quase branco e a do
        // outro painel, um cartão apagado. Os textos têm pelo menos 4,5:1 sobre todos estes fundos; a borda, o azul e a
        // seleção do painel inativo, pelo menos 3:1 contra o fundo ao lado (WCAG).
        public static readonly Palette LightP = new Palette
        {
            Dark = false,
            Bg = Hex("#CBD4DF"), Side = Hex("#DDE3EA"), Card = Hex("#FCFDFE"), CardHi = Hex("#BFD3F5"),
            Border = Hex("#66727F"), Input = Hex("#FFFFFF"),
            Text = Hex("#171B21"), Text2 = Hex("#3E4550"), Text3 = Hex("#4F5762"),
            Blue = Hex("#0A50C2"), Ok = Hex("#0B6230"), Danger = Hex("#A81219"), Warn = Hex("#8A3F06"), SelDim = Hex("#56657A"),
            CardDim = Hex("#E6EBF1"), Nav = Hex("#D5DCE5"), Tabs = Hex("#D1D9E3"), Address = Hex("#DFE6EE"), Queue = Hex("#E9EEF3"),
            Status = Hex("#D8DFE7"), Track = Hex("#B4C0CD"), SelDimSolid = true
        };

        public static Palette P = DarkP;
        public static event EventHandler Changed;
        public static float Scale = 1f;
        public static string IconFamily = "Segoe MDL2 Assets";
        // A fonte do Windows 11 quando existe (mais próxima das fontes atuais); senão a Segoe UI de sempre.
        static string UiFamily = "Segoe UI", SemiFamily = "Segoe UI Semibold";
        static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();

        // Lê a escolha salva em "theme"; vazio segue o Windows.
        public static void Init()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                Scale = g.DpiX / 96f;
                // As mesmas famílias de sempre, mas perguntadas ao GDI uma a uma: listar as fontes pelo GDI+ carrega todas
                // as instaladas (mais de um segundo numa máquina com milhares delas).
                IntPtr dc = g.GetHdc();
                try
                {
                    if (FamilyExists(dc, "Segoe Fluent Icons")) IconFamily = "Segoe Fluent Icons";
                    if (FamilyExists(dc, "Segoe UI Variable Text")) UiFamily = "Segoe UI Variable Text";
                    if (FamilyExists(dc, "Segoe UI Variable Text Semibold")) SemiFamily = "Segoe UI Variable Text Semibold";
                    PresetSystemFonts(dc);
                }
                finally { g.ReleaseHdc(dc); }
            }
            string saved = Settings.Get("theme", "");
            bool dark = saved == "dark" || (saved != "light" && !WindowsUsesLight());
            P = dark ? DarkP : LightP;
        }

        // ---------------------------------------------------------------- fontes sem a lista do GDI+
        // Criar uma fonte pelo nome faz o GDI+ carregar a tabela de todas as fontes instaladas (mais de um segundo numa
        // máquina com milhares delas), e enquanto ela carrega qualquer outra chamada de fonte do GDI+ espera. Por isso as
        // fontes do programa vêm do próprio arquivo da fonte, numa coleção particular: o nome da família é o mesmo, e o
        // texto é desenhado pelo GDI (TextRenderer), que acha a fonte instalada pelo nome, como antes. O que o Windows Forms
        // cria pelo nome por conta própria (a fonte padrão dos controles e a dos menus) recebe antes a mesma fonte, tirada
        // do arquivo (PresetSystemFonts). A tabela só é carregada quando o programa sai da frente (WarmSystemFonts).

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct LogFont
        {
            public int Height, Width, Escapement, Orientation, Weight;
            public byte Italic, Underline, StrikeOut, Charset, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
        }

        delegate int EnumFontProc(IntPtr logFont, IntPtr metrics, int fontType, IntPtr param);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern int EnumFontFamiliesEx(IntPtr dc, ref LogFont lf, EnumFontProc proc, IntPtr param, uint flags);
        const int TrueTypeFont = 4;

        // true: há uma família TrueType/OpenType instalada com exatamente este nome (as que o GDI+ enxerga).
        static bool FamilyExists(IntPtr dc, string name)
        {
            bool found = false;
            var lf = new LogFont { Charset = 1 /* DEFAULT_CHARSET */, FaceName = name };
            EnumFontProc proc = delegate(IntPtr logFont, IntPtr metrics, int fontType, IntPtr param)
            {
                if ((fontType & TrueTypeFont) == 0) return 1;
                var got = (LogFont)Marshal.PtrToStructure(logFont, typeof(LogFont));
                if (!string.Equals(got.FaceName, name, StringComparison.OrdinalIgnoreCase)) return 1;
                found = true;
                return 0;   // basta uma
            };
            try { EnumFontFamiliesEx(dc, ref lf, proc, IntPtr.Zero, 0); }
            catch (Exception) { return false; }
            GC.KeepAlive(proc);
            return found;
        }

        // O arquivo de cada família usada, na pasta de fontes do Windows.
        static string FontFile(string family)
        {
            switch (family)
            {
                case "Segoe UI Variable Text":
                case "Segoe UI Variable Text Semibold": return "SegUIVar.ttf";
                case "Segoe UI": return "segoeui.ttf";
                case "Segoe UI Semibold": return "seguisb.ttf";
                case "Segoe Fluent Icons": return "SegoeIcons.ttf";
                case "Segoe MDL2 Assets": return "segmdl2.ttf";
                case "Consolas": return "consola.ttf";
                case "Microsoft Sans Serif": return "micross.ttf";
                case "Tahoma": return "tahoma.ttf";
                default: return null;
            }
        }

        static PrivateFontCollection _private;   // vive enquanto o processo viver: as fontes criadas dependem dela
        static readonly Dictionary<string, FontFamily> PrivateFamilies = new Dictionary<string, FontFamily>();
        static readonly HashSet<string> FilesTried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A família tirada do arquivo dela, ou null (arquivo ausente, ou sem uma família com exatamente este nome): então a
        // fonte é criada pelo nome, como sempre foi. Só na thread da interface.
        static FontFamily PrivateFamily(string family)
        {
            FontFamily ff;
            if (PrivateFamilies.TryGetValue(family, out ff)) return ff;
            string file = FontFile(family);
            if (file != null && FilesTried.Add(file))
            {
                try
                {
                    string path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);
                    if (System.IO.File.Exists(path))
                    {
                        if (_private == null) _private = new PrivateFontCollection();
                        _private.AddFontFile(path);
                        foreach (FontFamily f in _private.Families)
                            if (!PrivateFamilies.ContainsKey(f.Name)) PrivateFamilies[f.Name] = f;
                    }
                }
                catch (Exception) { }   // arquivo ilegível: fica o caminho pelo nome
            }
            PrivateFamilies.TryGetValue(family, out ff);
            if (ff == null) PrivateFamilies[family] = null;
            return ff;
        }

        static Font Make(string family, float size, FontStyle style)
        {
            FontFamily ff = PrivateFamily(family);
            if (ff != null)
                try { return new Font(ff, size, style); }
                catch (ArgumentException) { }   // a família não tem este estilo: pelo nome
            return new Font(family, size, style);
        }

        // O Windows Forms cria pelo nome, na primeira vez que precisa, a fonte padrão dos controles (pedida sempre que um
        // controle sem pai recebe uma fonte) e a dos menus (pedida por qualquer menu ou item de menu ao nascer). Os dois
        // campos internos que as guardam recebem aqui a mesma fonte que o Windows Forms calcularia (a fonte de diálogos e a
        // de menus do Windows, em pontos), tirada do arquivo dela. São campos particulares do .NET Framework 4.8: se um não
        // existir, já tiver valor, ou a fonte do Windows não for uma das conhecidas, ele não é mexido, e a primeira vez
        // que o Windows Forms precisar dela carrega a tabela como sempre.
        static Font _presetControl, _presetMenu;

        static System.Reflection.FieldInfo FontField(Type owner)
        {
            System.Reflection.FieldInfo f = owner.GetField("defaultFont", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            return f != null && f.FieldType == typeof(Font) ? f : null;
        }

        [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int id);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetObject(IntPtr h, int size, ref LogFont lf);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFontIndirect(ref LogFont lf);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetTextFace(IntPtr dc, int count, System.Text.StringBuilder name);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfo(int action, int size, ref NonClientMetrics data, int flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NonClientMetrics
        {
            public int Size, BorderWidth, ScrollWidth, ScrollHeight, CaptionWidth, CaptionHeight;
            public LogFont CaptionFont;
            public int SmCaptionWidth, SmCaptionHeight;
            public LogFont SmCaptionFont;
            public int MenuWidth, MenuHeight;
            public LogFont MenuFont, StatusFont, MessageFont;
            public int PaddedBorderWidth;
        }

        // A fonte que o GDI+ criaria a partir desta descrição (Font.FromLogFont e a conversão para pontos do Windows
        // Forms), tirada do arquivo da família que o GDI de fato escolhe. null: não dá para saber sem a tabela.
        static Font PrivateFromLogFont(IntPtr dc, LogFont lf)
        {
            if (lf.Height >= 0) return null;   // altura da célula ou padrão: a conta do GDI+ depende das medidas da fonte
            IntPtr font = CreateFontIndirect(ref lf);
            if (font == IntPtr.Zero) return null;
            var face = new System.Text.StringBuilder(64);
            IntPtr old = SelectObject(dc, font);
            try { GetTextFace(dc, face.Capacity, face); }
            finally
            {
                SelectObject(dc, old);
                DeleteObject(font);
            }
            FontFamily ff = PrivateFamily(face.ToString()) ?? PrivateFamily(Substitute(face.ToString()));
            if (ff == null) return null;
            FontStyle style = FontStyle.Regular;
            if (lf.Weight >= 700) style |= FontStyle.Bold;
            if (lf.Italic != 0) style |= FontStyle.Italic;
            if (lf.Underline != 0) style |= FontStyle.Underline;
            if (lf.StrikeOut != 0) style |= FontStyle.Strikeout;
            float points = -lf.Height * 72f / GetDeviceCaps(dc, 90 /* LOGPIXELSY */);
            return new Font(ff, points, style, GraphicsUnit.Point, lf.Charset, false);
        }

        // Um nome lógico ("MS Shell Dlg") é trocado pelo Windows por uma fonte de verdade; a troca fica no registro.
        static string Substitute(string face)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\FontSubstitutes"))
                {
                    string to = k == null ? null : k.GetValue(face) as string;
                    if (string.IsNullOrEmpty(to)) return "";
                    int comma = to.IndexOf(',');   // "nome,conjunto de caracteres"
                    return comma < 0 ? to : to.Substring(0, comma);
                }
            }
            catch (Exception) { return ""; }
        }

        static void PresetSystemFonts(IntPtr dc)
        {
            try
            {
                System.Reflection.FieldInfo field = FontField(typeof(Control));
                var lf = new LogFont();
                if (field != null && field.GetValue(null) == null && GetObject(GetStockObject(17 /* DEFAULT_GUI_FONT */), Marshal.SizeOf(typeof(LogFont)), ref lf) != 0)
                {
                    _presetControl = PrivateFromLogFont(dc, lf);
                    if (_presetControl != null) field.SetValue(null, _presetControl);
                }
            }
            catch (Exception) { }
            try
            {
                System.Reflection.FieldInfo field = FontField(typeof(ToolStripManager));
                var ncm = new NonClientMetrics { Size = Marshal.SizeOf(typeof(NonClientMetrics)) };
                if (field != null && field.GetValue(null) == null && SystemParametersInfo(0x29 /* SPI_GETNONCLIENTMETRICS */, ncm.Size, ref ncm, 0))
                {
                    _presetMenu = PrivateFromLogFont(dc, ncm.MenuFont);
                    if (_presetMenu != null) field.SetValue(null, _presetMenu);
                }
            }
            catch (Exception) { }
        }

        // Na thread da interface, com a tabela já carregada: os campos voltam a ficar vazios, e o Windows Forms calcula as
        // fontes dele na próxima vez que precisar, como sempre fez.
        static void RestoreSystemFonts()
        {
            try
            {
                System.Reflection.FieldInfo field = FontField(typeof(Control));
                if (field != null && _presetControl != null && ReferenceEquals(field.GetValue(null), _presetControl)) field.SetValue(null, null);
                field = FontField(typeof(ToolStripManager));
                if (field != null && _presetMenu != null && ReferenceEquals(field.GetValue(null), _presetMenu)) field.SetValue(null, null);
            }
            catch (Exception) { }
        }

#if DEV
        internal static string FontKeys { get { return string.Join(", ", new List<string>(Fonts.Keys).ToArray()); } }
#endif
        static int _warmStarted;

        // Carrega a tabela de fontes do GDI+ fora da thread da interface, uma vez, e então devolve ao Windows Forms as
        // fontes dele (na thread de owner). Chamado quando o programa sai da frente ou a janela se esconde: enquanto a
        // tabela carrega, uma pintura que precise de uma chamada de fonte do GDI+ espera, e ali ninguém está olhando. Com
        // ela carregada, criar uma fonte pelo nome (o que o programa não faz, mas o Windows Forms pode fazer) não custa mais.
        public static void WarmSystemFonts(Control owner)
        {
            if (System.Threading.Interlocked.Exchange(ref _warmStarted, 1) != 0) return;
            Starter.Shared.Run(delegate
            {
                try { using (var f = new Font("Segoe UI", 9f)) { } }
                catch (Exception) { }
                try { owner.BeginInvoke((Action)RestoreSystemFonts); }
                catch (InvalidOperationException) { }   // a janela já saiu
            });
        }

        static bool WindowsUsesLight()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v != 0;
                }
            }
            catch (Exception) { return false; }
        }

        // Troca e grava a escolha (o botão de tema).
        public static void Toggle()
        {
            Use(!P.Dark);
            SettingsWriter.Set("theme", P.Dark ? "dark" : "light");
        }

        // Troca sem gravar.
        public static void Use(bool dark)
        {
            P = dark ? DarkP : LightP;
            if (Changed != null) Changed(null, EventArgs.Empty);
        }

        public static int S(int v) { return (int)Math.Round(v * Scale); }
        public static float Sf(float v) { return v * Scale; }

        public static Color Hex(string h)
        {
            h = h.TrimStart('#');
            return Color.FromArgb(Convert.ToInt32(h.Substring(0, 2), 16), Convert.ToInt32(h.Substring(2, 2), 16), Convert.ToInt32(h.Substring(4, 2), 16));
        }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfo")]
        static extern bool SystemParametersInfoBool(int action, int param, out bool value, int flags);

        // "Efeitos de animação" do Windows. Desligado, nada se move sozinho na tela.
        public static bool Animations
        {
            get
            {
                bool on;
                return !SystemParametersInfoBool(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out on, 0) || on;
            }
        }

        // Âmbar de barra e marca (P.Warn no tema claro é escuro, feito para texto).
        public static Color Amber { get { return P.Dark ? P.Warn : Hex("#F59E0B"); } }

        public static Color Alpha(Color c, int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c); }

        public static Font F(float size) { return F(size, FontStyle.Regular, false); }
        public static Font F(float size, FontStyle style) { return F(size, style, false); }

        // Fonte em cache. semi = Segoe UI Semibold.
        public static Font F(float size, FontStyle style, bool semi)
        {
            string key = size + "|" + style + "|" + semi;
            Font f;
            if (!Fonts.TryGetValue(key, out f))
            {
                f = Make(semi ? SemiFamily : UiFamily, size, style);
                Fonts[key] = f;
            }
            return f;
        }

        public static Font Semi(float size) { return F(size, FontStyle.Regular, true); }

        public static Font Icon(float size)
        {
            string key = "icon|" + size;
            Font f;
            if (!Fonts.TryGetValue(key, out f))
            {
                f = Make(IconFamily, size, FontStyle.Regular);
                Fonts[key] = f;
            }
            return f;
        }

        public static Font Mono(float size)
        {
            string key = "mono|" + size;
            Font f;
            if (!Fonts.TryGetValue(key, out f))
            {
                f = Make("Consolas", size, FontStyle.Regular);
                Fonts[key] = f;
            }
            return f;
        }

        // ---------------------------------------------------------------- desenho

        public static void Hq(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Brush b, RectangleF r, float radius)
        {
            using (GraphicsPath p = Round(r, radius)) g.FillPath(b, p);
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float radius)
        {
            using (var b = new SolidBrush(c)) FillRound(g, b, r, radius);
        }

        public static void DrawRound(Graphics g, Color c, RectangleF r, float radius, float width)
        {
            using (GraphicsPath p = Round(r, radius))
            using (var pen = new Pen(c, width)) g.DrawPath(pen, p);
        }

        public static void Glyph(Graphics g, string glyph, float size, Color c, Rectangle r)
        {
            TextRenderer.DrawText(g, glyph, Icon(size), r, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        public static void Text(Graphics g, string text, Font f, Color c, Rectangle r, TextFormatFlags flags)
        {
            TextRenderer.DrawText(g, text, f, r, c, flags | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        static System.Drawing.Icon _appIcon;

        // Ícone do programa, lido do pathgrid.ico embutido no exe com todos os tamanhos.
        public static System.Drawing.Icon AppIcon
        {
            get
            {
                if (_appIcon != null) return _appIcon;
                try
                {
                    using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("pathgrid.ico"))
                        if (s != null) _appIcon = new System.Drawing.Icon(s, SystemInformation.IconSize);
                }
                catch (Exception) { }
                return _appIcon;
            }
        }

        // ---------------------------------------------------------------- janela / controles nativos

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        // Barra de título escura/clara e na cor da lateral (Windows 11).
        public static void ApplyWindow(Form f)
        {
            if (!f.IsHandleCreated) return;
            int dark = P.Dark ? 1 : 0;
            DwmSetWindowAttribute(f.Handle, 20, ref dark, 4);
            DwmSetWindowAttribute(f.Handle, 19, ref dark, 4);
            int caption = ColorRef(P.Side), text = ColorRef(P.Text), border = ColorRef(P.Border);
            DwmSetWindowAttribute(f.Handle, 35, ref caption, 4);
            DwmSetWindowAttribute(f.Handle, 36, ref text, 4);
            DwmSetWindowAttribute(f.Handle, 34, ref border, 4);
        }

        // Barras de rolagem e controles nativos no modo escuro/claro.
        public static void NativeTheme(Control c)
        {
            if (!c.IsHandleCreated) return;
            try
            {
                bool combo = c is ComboBox;
                SetWindowTheme(c.Handle, P.Dark ? (combo ? "DarkMode_CFD" : "DarkMode_Explorer") : "Explorer", null);
            }
            catch (Exception) { }
        }

        // Reaplica cores em controles nativos de uma árvore. surface = cor do fundo onde estão.
        public static void Restyle(Control root, Color surface)
        {
            foreach (Control c in root.Controls)
            {
                Color inner = surface;
                var themed = c as IThemed;
                if (themed != null)
                {
                    themed.ApplyTheme(surface);
                    inner = themed.Surface;
                }
                else if (c is TextBox || c is RichTextBox || c is ComboBox || c is NumericUpDown)
                {
                    c.BackColor = P.Input;
                    c.ForeColor = P.Text;
                    NativeTheme(c);
                }
                else if (c is TreeView || c is ListBox)
                {
                    c.BackColor = P.Card;
                    c.ForeColor = P.Text;
                    NativeTheme(c);
                }
                else if (c is Label)
                {
                    c.BackColor = surface;
                    c.ForeColor = LabelColor(c.Tag as string);
                }
                else if (c is CheckBox || c is RadioButton)
                {
                    c.BackColor = surface;
                    c.ForeColor = P.Text;
                }
                else if (c is Panel || c is FlowLayoutPanel || c is TableLayoutPanel || c is UserControl)
                {
                    c.BackColor = surface;
                    if (((ScrollableControl)c).AutoScroll) NativeTheme(c);
                }
                Restyle(c, inner);
                c.Invalidate();
            }
        }

        public static Color LabelColor(string role)
        {
            switch (role)
            {
                case "2": return P.Text2;
                case "3": return P.Text3;
                case "blue": return P.Blue;
                case "ok": return P.Ok;
                case "warn": return P.Warn;
                case "danger": return P.Danger;
                default: return P.Text;
            }
        }
    }

    // Controle que sabe se repintar com o tema. Surface = cor do fundo que oferece aos filhos.
    public interface IThemed
    {
        void ApplyTheme(Color surface);
        Color Surface { get; }
    }

    // Gravações de configuração feitas pela interface: fora da thread da interface e em ordem (Starter.Serial; a
    // interface só enfileira, nunca cria thread nem enfileira no pool).
    public static class SettingsWriter
    {
        public static void Set(string key, string value)
        {
            Starter.Serial.Run(delegate { Settings.Set(key, value); });
        }

        public static void SetList(string key, IList<string> value)
        {
            var copy = new List<string>(value ?? new string[0]);   // quem chama pode mudar a dele depois
            Starter.Serial.Run(delegate { Settings.SetList(key, copy); });
        }

        // Chamado ao sair, depois que a janela fechou, para não perder a última gravação.
        public static void Flush(int timeoutMs)
        {
            var done = new System.Threading.ManualResetEventSlim(false);
            Starter.Serial.Run(delegate { done.Set(); });   // em fila: passa depois das gravações pedidas antes
            done.Wait(timeoutMs);
        }
    }
}
