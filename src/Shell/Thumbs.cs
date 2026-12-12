using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PathGrid.Shell
{
    // As imagens dos modos com ícones, pedidas ao Windows. Nada daqui roda na thread da interface, nem no pool do
    // .NET: o shell pede COM em STA, e o trabalho roda nas threads STA de Pool (miniaturas) e de TypePool (ícones).
    // - Extract: a miniatura de um arquivo (ou o ícone próprio dele), pelo IShellItemImageFactory. É a mesma que o
    //   Explorer mostra, vinda do cache de miniaturas do Windows quando já existe.
    // - TypeIcon: o ícone grande de um tipo, só pela extensão, sem tocar o disco (lista de ícones do sistema).
    public static class ThumbShell
    {
        const uint SIIGBF_RESIZETOFIT = 0x0, SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4, SIIGBF_THUMBNAILONLY = 0x8;

        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, uint flags, out IntPtr hbitmap);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")] static extern int GetObjectW(IntPtr h, int size, out BITMAP bm);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint start, uint lines, IntPtr bits, ref BITMAPINFOHEADER info, uint usage);

        // As threads das miniaturas, para o programa todo: o limite de extrações ao mesmo tempo, o prazo e a conta das
        // chamadas presas são daqui, e não de cada aba.
        public static readonly StaPool<ThumbKey> Pool = new StaPool<ThumbKey>(Tuning.ThumbParallel, Tuning.ThumbAbandonedMax,
            Tuning.ThumbTimeoutMs, Tuning.ThumbIdleMs, "pg-miniaturas", null, null);

#if DEV
        // Para o condutor de teste: a extração de um arquivo cujo nome contém SlowName espera SlowMs antes de voltar
        // (um arquivo que o Windows demora a abrir).
        internal static volatile string SlowName;
        internal static volatile int SlowMs;
#endif

        // A miniatura de path cabendo num quadrado de px de lado; iconOnly: o ícone próprio do arquivo, nesse tamanho.
        // null: o arquivo não tem miniatura (ou o Windows não conseguiu fazê-la): fica o ícone do tipo.
        // A imagem é de quem chama (Dispose).
        public static Bitmap Extract(string path, int px, bool iconOnly)
        {
            if (string.IsNullOrEmpty(path) || px <= 0) return null;
#if DEV
            string slow = SlowName;
            if (slow != null && path.IndexOf(slow, StringComparison.OrdinalIgnoreCase) >= 0) System.Threading.Thread.Sleep(SlowMs);
#endif
            IShellItemImageFactory factory = null;
            IntPtr hbmp = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) != 0 || factory == null) return null;
                var size = new SIZE { cx = px, cy = px };
                int hr = factory.GetImage(size, SIIGBF_RESIZETOFIT | (iconOnly ? SIIGBF_ICONONLY : SIIGBF_THUMBNAILONLY), out hbmp);
                if (hr != 0 || hbmp == IntPtr.Zero) return null;
                return FromHBitmap(hbmp, px);
            }
            catch (Exception) { return null; }
            finally
            {
                if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        // Copia os pixels (32 bits, cor já multiplicada pela transparência) para um Bitmap. Uma imagem sem transparência
        // pode vir com o canal alfa todo zerado: nesse caso ela é opaca.
        static unsafe Bitmap FromHBitmap(IntPtr hbmp, int px)
        {
            BITMAP bm;
            if (GetObjectW(hbmp, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0 || w > 4 * px + 64 || h > 4 * px + 64) return null;
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            bool ok = false;
            IntPtr dc = IntPtr.Zero;
            try
            {
                BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var info = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                    dc = CreateCompatibleDC(IntPtr.Zero);
                    if (dc != IntPtr.Zero && data.Stride == w * 4 && GetDIBits(dc, hbmp, 0, (uint)h, data.Scan0, ref info, 0) == h)
                    {
                        uint* p = (uint*)data.Scan0;
                        int n = w * h;
                        bool anyAlpha = false;
                        for (int i = 0; i < n; i++)
                            if ((p[i] & 0xFF000000) != 0) { anyAlpha = true; break; }
                        ok = true;
                        if (!anyAlpha)
                        {
                            // sem nenhuma transparência marcada: é uma imagem opaca que veio sem o canal alfa. Mas se
                            // a cor também é toda zero, a imagem é inteira transparente: não há o que mostrar (fica o
                            // ícone do tipo, e não um quadrado preto).
                            bool anyColor = false;
                            for (int i = 0; i < n; i++)
                                if ((p[i] & 0x00FFFFFF) != 0) { anyColor = true; break; }
                            if (anyColor)
                                for (int i = 0; i < n; i++) p[i] |= 0xFF000000;
                            else ok = false;
                        }
                        else if (StraightAlpha(p, n)) Premultiply(p, n);
                    }
                }
                finally { bmp.UnlockBits(data); }
            }
            finally
            {
                if (dc != IntPtr.Zero) DeleteDC(dc);
                if (!ok) bmp.Dispose();
            }
            return ok ? bmp : null;
        }

        // Uma cor mais forte que a própria transparência não existe numa imagem já multiplicada: esta veio com a cor
        // inteira (acontece com PNG de transparência parcial) e é multiplicada aqui, ou as bordas sairiam claras demais.
        static unsafe bool StraightAlpha(uint* p, int n)
        {
            for (int i = 0; i < n; i++)
            {
                uint c = p[i], a = c >> 24;
                if (a == 255) continue;
                if (((c >> 16) & 0xFF) > a || ((c >> 8) & 0xFF) > a || (c & 0xFF) > a) return true;
            }
            return false;
        }

        static unsafe void Premultiply(uint* p, int n)
        {
            for (int i = 0; i < n; i++)
            {
                uint c = p[i], a = c >> 24;
                if (a == 255) continue;
                uint r = ((c >> 16) & 0xFF) * a / 255, g = ((c >> 8) & 0xFF) * a / 255, b = (c & 0xFF) * a / 255;
                p[i] = (a << 24) | (r << 16) | (g << 8) | b;
            }
        }

        // ------------------------------------------------------------ ícone grande do tipo

        // Chegou o ícone grande de um tipo. Disparado fora da thread da interface.
        public static event Action TypeIconLoaded;

        const uint SHGFI_SYSICONINDEX = 0x4000, SHGFI_USEFILEATTRIBUTES = 0x10;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;
        const int SHIL_EXTRALARGE = 2, SHIL_JUMBO = 4;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFOW
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref SHFILEINFOW info, uint size, uint flags);
        [DllImport("shell32.dll", EntryPoint = "#727")]
        static extern int SHGetImageList(int list, ref Guid iid, out IntPtr imageList);
        [DllImport("comctl32.dll")] static extern IntPtr ImageList_GetIcon(IntPtr list, int index, uint flags);
        [DllImport("comctl32.dll")] static extern bool ImageList_GetIconSize(IntPtr list, out int cx, out int cy);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        // Por ícone do sistema e lado (ver TypeIconCache). Uma thread só: os pedidos de uma tela vão num lote.
        static readonly TypeIconCache<Bitmap> TypeIcons = new TypeIconCache<Bitmap>(Tuning.TypeIconExtMax, Tuning.TypeIconMax);
        static readonly StaPool<int> TypePool = new StaPool<int>(1, 1, Tuning.ThumbTimeoutMs, Tuning.ThumbIdleMs, "pg-ícones-grandes", null, null);
        static int _typeBatch;
#if DEV
        // Para o condutor de teste: quantos ícones grandes de tipo estão guardados, para quantas extensões, em quantos lotes.
        internal static string TypeIconStats
        {
            get { return TypeIcons.Images + " ícones de tipo para " + TypeIcons.Extensions + " extensões, " + _typeBatch + " lotes"; }
        }
#endif

        // O ícone grande do tipo do item (pasta, ou a extensão do arquivo), com px de lado. null enquanto não chegou:
        // quem desenha usa o ícone pequeno, e TypeIconLoaded avisa. Chamado da thread da interface; não toca o disco.
        public static Bitmap TypeIcon(Item item, int px)
        {
            if (item == null || px <= 0) return null;
            string ext;
            if (item.IsDir) ext = "\\dir";
            else
            {
                string stem;
                PathUtil.SplitExt(item.Name ?? "", out stem, out ext);
                ext = ext.TrimStart('.').ToLowerInvariant();
            }
            Bitmap img;
            if (TypeIcons.TryGet(ext, px, out img)) return img;
            if (TypeIcons.Request(ext, px) && !TypePool.TryPost(System.Threading.Interlocked.Increment(ref _typeBatch), DrainTypeIcons))
                TypeIcons.DrainFailed();
            return null;
        }

        // Na thread dos ícones grandes: atende todos os pedidos da fila e avisa uma vez só no fim.
        static void DrainTypeIcons()
        {
            string ext;
            int px;
            bool any = false;
            while (TypeIcons.Take(out ext, out px))
            {
                int index = TypeIconCache<Bitmap>.NoIcon;
                Bitmap img = null;
                try
                {
                    index = SystemIconIndex(ext);
                    if (!TypeIcons.HasImage(index, px)) img = LoadTypeIcon(index, px);
                }
                catch (Exception) { }
                Bitmap spare = TypeIcons.Put(ext, px, index, img);
                if (spare != null) spare.Dispose();
                any = true;
            }
            Action h = TypeIconLoaded;
            if (any && h != null)
            {
                try { h(); }
                catch (Exception) { }
            }
        }

        // O índice do ícone do tipo na lista de ícones do sistema, só pela extensão (sem tocar o disco).
        static int SystemIconIndex(string ext)
        {
            bool dir = ext == "\\dir";
            string fake = dir ? "pasta" : (ext.Length == 0 ? "arquivo" : "arquivo." + ext);
            var info = new SHFILEINFOW();
            IntPtr r = SHGetFileInfoW(fake, dir ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL, ref info, (uint)Marshal.SizeOf(info),
                SHGFI_SYSICONINDEX | SHGFI_USEFILEATTRIBUTES);
            return r == IntPtr.Zero || info.iIcon < 0 ? TypeIconCache<Bitmap>.NoIcon : info.iIcon;
        }

        // A lista de 48 serve até esse tamanho; acima, a de 256. Um tipo sem desenho de 256 vem pequeno num canto da de
        // 256: aí vale o de 48, ampliado. Nenhuma imagem intermediária fica para trás, nem quando algo falha.
        static Bitmap LoadTypeIcon(int index, int px)
        {
            if (index < 0) return null;
            Bitmap small = null, big = null, result = null;
            try
            {
                small = FromList(SHIL_EXTRALARGE, index);
                if (small == null || px > small.Width)
                {
                    big = FromList(SHIL_JUMBO, index);
                    if (big != null && InCorner(big)) { big.Dispose(); big = null; }
                }
                Bitmap chosen = big ?? small;
                if (chosen == null) return null;
                result = Fit(chosen, px);
                return result;
            }
            finally
            {
                if (small != null && !ReferenceEquals(small, result)) small.Dispose();
                if (big != null && !ReferenceEquals(big, result)) big.Dispose();
            }
        }

        static Bitmap FromList(int which, int index)
        {
            Guid iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");   // IImageList
            IntPtr list;
            if (SHGetImageList(which, ref iid, out list) != 0 || list == IntPtr.Zero) return null;
            try
            {
                IntPtr icon = ImageList_GetIcon(list, index, 0);
                if (icon == IntPtr.Zero) return null;
                try
                {
                    using (Icon ic = Icon.FromHandle(icon)) return ic.ToBitmap();
                }
                catch (Exception) { return null; }
                finally { DestroyIcon(icon); }
            }
            finally { Marshal.Release(list); }
        }

        // O desenho ocupa só o canto de cima à esquerda (menos de metade do lado): é um ícone pequeno numa tela grande.
        static unsafe bool InCorner(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    uint* row = (uint*)((byte*)data.Scan0 + (long)y * data.Stride);
                    int from = y < h / 2 ? w / 2 : 0;
                    for (int x = from; x < w; x++)
                        if ((row[x] & 0xFF000000) != 0) return false;
                }
                return true;
            }
            finally { bmp.UnlockBits(data); }
        }

        // Devolve a imagem com px de lado: a própria src, se já é desse tamanho, ou uma nova. src continua sendo de
        // quem chamou (que a solta quando não é a devolvida); a nova não fica para trás se o desenho falhar.
        static Bitmap Fit(Bitmap src, int px)
        {
            if (src.Width == px && src.Height == px) return src;
            var dst = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
            bool ok = false;
            try
            {
                using (Graphics g = Graphics.FromImage(dst))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, px, px), new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
                }
                ok = true;
                return dst;
            }
            finally { if (!ok) dst.Dispose(); }
        }
    }
}
