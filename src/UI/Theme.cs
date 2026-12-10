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
    }

    // Ícones da fonte Segoe Fluent Icons (Win11) / Segoe MDL2 Assets (Win10).
    public static class G
    {
        public const string Copy = "\uE8C8", Move = "\uE8C6", Rename = "\uE8AC", NewFolder = "\uE8F4",
            Delete = "\uE74D", Sun = "\uE706", Moon = "\uE708", Folder = "\uE8B7", Search = "\uE721",
            Check = "\uE73E", Close = "\uE711", Warn = "\uE7BA", Info = "\uE946", Drive = "\uEDA2",
            Phone = "\uE8EA", Up = "\uE74A", Back = "\uE72B", Forward = "\uE72A", Pause = "\uE769", Play = "\uE768",
            ChevronUp = "\uE70E", ChevronDown = "\uE70D", Star = "\uE734";
    }

    public static class Theme
    {
        public static readonly Palette DarkP = new Palette
        {
            Dark = true,
            Bg = Hex("#1E1F22"), Side = Hex("#232428"), Card = Hex("#25262A"), CardHi = Hex("#2F3A55"),
            Border = Hex("#34363A"), Input = Hex("#1A1B1E"),
            Text = Hex("#E6E6E6"), Text2 = Hex("#A9ABB0"), Text3 = Hex("#8B8D93"),
            Blue = Hex("#2F6FED"), Ok = Hex("#3ECF6E"), Danger = Hex("#FF5A5A"), Warn = Hex("#FFD166")
        };

        public static readonly Palette LightP = new Palette
        {
            Dark = false,
            Bg = Hex("#F3F4F6"), Side = Hex("#FFFFFF"), Card = Hex("#FFFFFF"), CardHi = Hex("#DCE7FF"),
            Border = Hex("#D9DCE1"), Input = Hex("#FFFFFF"),
            Text = Hex("#1B1D21"), Text2 = Hex("#555A63"), Text3 = Hex("#7C828C"),
            Blue = Hex("#2563EB"), Ok = Hex("#16A34A"), Danger = Hex("#DC2626"), Warn = Hex("#B45309")
        };

        public static Palette P = DarkP;
        public static event EventHandler Changed;
        public static float Scale = 1f;
        public static string IconFamily = "Segoe MDL2 Assets";
        static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();

        // Lê a escolha salva em "theme"; vazio segue o Windows.
        public static void Init()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
            using (var fonts = new InstalledFontCollection())
                foreach (FontFamily f in fonts.Families)
                    if (f.Name == "Segoe Fluent Icons") { IconFamily = f.Name; break; }
            string saved = Settings.Get("theme", "");
            bool dark = saved == "dark" || (saved != "light" && !WindowsUsesLight());
            P = dark ? DarkP : LightP;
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
                f = new Font(semi ? "Segoe UI Semibold" : "Segoe UI", size, style);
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
                f = new Font(IconFamily, size);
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
                f = new Font("Consolas", size);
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
