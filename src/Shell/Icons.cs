using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace PathGrid.Shell
{
    // Ícones pequenos da lista. O comum vem por extensão, sem tocar o disco (SHGFI_USEFILEATTRIBUTES), mas o shell é
    // perguntado na thread dos ícones, nunca na pintura: até chegar, vai o genérico de arquivo (ou nada) e
    // ExtensionLoaded avisa. O ícone próprio de .exe, .lnk, .ico e das unidades precisa do item de verdade: carrega na
    // mesma thread, só para quem pediu (as linhas que estão sendo pintadas), e avisa por Loaded.
    public static class Icons
    {
        // Caminho cujo ícone próprio chegou. Disparado na thread dos ícones.
        public static event Action<string> Loaded;
        // Chegou o ícone de uma extensão. Disparado na thread dos ícones.
        public static event Action ExtensionLoaded;

        const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_USEFILEATTRIBUTES = 0x10;
        const uint SHGSI_ICON = 0x100, SHGSI_SMALLICON = 0x1;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;
        const uint SIID_DRIVEREMOVE = 7, SIID_DRIVEFIXED = 8, SIID_DRIVENET = 9;
        const uint DRIVE_REMOVABLE = 2, DRIVE_FIXED = 3, DRIVE_REMOTE = 4;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFOW
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHSTOCKICONINFO
        {
            public uint cbSize;
            public IntPtr hIcon;
            public int iSysImageIndex;
            public int iIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref SHFILEINFOW info, uint size, uint flags);
        [DllImport("shell32.dll")]
        static extern int SHGetStockIconInfo(uint id, uint flags, ref SHSTOCKICONINFO info);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetDriveTypeW(string root);

        // Só a thread da interface usa estes dois. ByExt é a cópia sem trava do que Exts já sabe.
        static readonly Dictionary<string, Image> ByExt = new Dictionary<string, Image>(StringComparer.Ordinal);
        static readonly Dictionary<uint, Image> Stock = new Dictionary<uint, Image>();

        // Compartilhados com a thread dos ícones: sob Sync.
        static readonly object Sync = new object();
        static readonly Dictionary<string, LinkedListNode<KeyValuePair<string, Image>>> ByPath =
            new Dictionary<string, LinkedListNode<KeyValuePair<string, Image>>>(StringComparer.OrdinalIgnoreCase);
        static readonly LinkedList<KeyValuePair<string, Image>> Recent = new LinkedList<KeyValuePair<string, Image>>();
        static readonly LinkedList<string> Pending = new LinkedList<string>();   // o mais novo na frente
        static readonly HashSet<string> Wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // na fila ou carregando
        static readonly PendingLookup<Image> Exts = new PendingLookup<Image>();   // as extensões vêm antes dos próprios
        static Thread _worker;

        // Chamar na abertura, fora da thread da interface: a thread dos ícones nasce aqui e os dois ícones que toda pasta
        // usa (pasta e arquivo sem tipo) já vêm a caminho. Sem isto, tudo acontecia dentro da primeira pintura da lista
        // (uns 20 ms da espera da abertura).
        public static void Warm()
        {
            lock (Sync)
            {
                Image img;
                Exts.TryGet("\\dir", out img);
                Exts.TryGet("", out img);
                StartWorker();
                Monitor.Pulse(Sync);
            }
        }

        public static Image Small(Item item)
        {
            if (item == null) return null;
            bool root = IsDriveRoot(item.Path);
            Image generic;
            if (root) generic = StockIcon(SIID_DRIVEFIXED);
            else if (item.IsDir) generic = ByExtension("\\dir");
            else generic = ByExtension(Ext(item.Name));
            if (!NeedsOwn(item, root)) return generic;

            lock (Sync)
            {
                LinkedListNode<KeyValuePair<string, Image>> node;
                if (ByPath.TryGetValue(item.Path, out node))
                {
                    Recent.Remove(node);
                    Recent.AddFirst(node);
                    return node.Value.Value ?? generic;
                }
                Request(item.Path);
            }
            return generic;
        }

        static bool NeedsOwn(Item item, bool root)
        {
            if (string.IsNullOrEmpty(item.Path) || (item.Flags & ItemFlags.CloudOnly) != 0) return false;
            if (root) return true;
            if (item.IsDir) return false;
            string ext = Ext(item.Name);
            if (ext != "exe" && ext != "lnk" && ext != "ico") return false;
            // ler o arquivo numa pasta de rede ou num pen drive: um acesso lento por ícone; fica o genérico
            return OnFixedDrive(item.Path);
        }

        // Só a thread da interface usa. O tipo de cada letra é perguntado uma vez.
        static readonly Dictionary<char, uint> DriveTypes = new Dictionary<char, uint>();

        static bool OnFixedDrive(string path)
        {
            if (!PathUtil.IsDriveLetterPath(path)) return false;   // UNC (\\servidor ou \\?\) e o resto
            char letter = char.ToUpperInvariant(path[0]);
            uint type;
            if (!DriveTypes.TryGetValue(letter, out type))
            {
                type = GetDriveTypeW(letter + ":\\");
                DriveTypes[letter] = type;
            }
            return type == DRIVE_FIXED;
        }

        static bool IsDriveRoot(string p)
        {
            return p != null && (p.Length == 2 || p.Length == 3) && p[1] == ':' && (p.Length == 2 || p[2] == '\\');
        }

        static string Ext(string name)
        {
            string stem, ext;
            PathUtil.SplitExt(name ?? "", out stem, out ext);
            return ext.TrimStart('.').ToLowerInvariant();
        }

        // Pela extensão. "\dir" = pasta; "" = arquivo sem extensão. A que ainda não chegou: o genérico de arquivo, se
        // esse já chegou; senão nada.
        static Image ByExtension(string ext)
        {
            Image img;
            if (Known(ext, out img)) return img;
            if (ext.Length == 0 || ext == "\\dir") return null;
            Known("", out img);
            return img;
        }

        static bool Known(string ext, out Image img)
        {
            if (ByExt.TryGetValue(ext, out img)) return true;
            lock (Sync)
            {
                if (!Exts.TryGet(ext, out img))
                {
                    StartWorker();
                    Monitor.Pulse(Sync);
                    return false;
                }
            }
            ByExt[ext] = img;   // null também fica: não pergunta de novo
            return true;
        }

        static Image LoadExtension(string ext)
        {
            bool dir = ext == "\\dir";
            string fake = dir ? "pasta" : (ext.Length == 0 ? "arquivo" : "arquivo." + ext);
            return FromFileInfo(fake, dir ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL, SHGFI_USEFILEATTRIBUTES);
        }

        static Image StockIcon(uint id)
        {
            Image img;
            if (Stock.TryGetValue(id, out img)) return img;
            img = FromStock(id);
            Stock[id] = img;
            return img;
        }

        // ------------------------------------------------------------ thread dos ícones próprios

        // Chamar com Sync tomado.
        static void Request(string path)
        {
            if (Wanted.Contains(path)) return;
            Wanted.Add(path);
            Pending.AddFirst(path);
            // a fila curta e o mais novo primeiro: o que já saiu da tela cai fora e volta a ser pedido se aparecer de novo
            while (Pending.Count > Tuning.IconPendingMax)
            {
                Wanted.Remove(Pending.Last.Value);
                Pending.RemoveLast();
            }
            StartWorker();
            Monitor.Pulse(Sync);
        }

        // Chamar com Sync tomado.
        static void StartWorker()
        {
            if (_worker != null) return;
            _worker = new Thread(Work) { IsBackground = true, Name = "Ícones" };
            _worker.SetApartmentState(ApartmentState.STA);   // o shell pede COM
            _worker.Start();
        }

        static void Work()
        {
            while (true)
            {
                string path, ext;
                lock (Sync)
                {
                    while (Pending.Count == 0 && Exts.PendingCount == 0) Monitor.Wait(Sync);
                    if (Exts.TryTake(out ext)) path = null;
                    else
                    {
                        path = Pending.First.Value;
                        Pending.RemoveFirst();
                    }
                }
                if (ext != null)
                {
                    Image icon = null;
                    try { icon = LoadExtension(ext); }
                    catch (Exception) { }
                    lock (Sync) Exts.Put(ext, icon);
                    Action arrived = ExtensionLoaded;
                    if (arrived != null)
                    {
                        try { arrived(); }
                        catch (Exception) { }
                    }
                    continue;
                }
                Image img = null;
                try { img = LoadOwn(path); }
                catch (Exception) { }
                lock (Sync)
                {
                    Wanted.Remove(path);
                    LinkedListNode<KeyValuePair<string, Image>> old;
                    if (ByPath.TryGetValue(path, out old)) Recent.Remove(old);
                    ByPath[path] = Recent.AddFirst(new KeyValuePair<string, Image>(path, img));
                    // As imagens que saem não são descartadas aqui: a interface pode estar desenhando uma delas agora.
                    while (Recent.Count > Tuning.IconCacheMax)
                    {
                        ByPath.Remove(Recent.Last.Value.Key);
                        Recent.RemoveLast();
                    }
                }
                Action<string> h = Loaded;
                if (h != null)
                {
                    try { h(path); }
                    catch (Exception) { }
                }
            }
        }

        // O SHGetFileInfoW não aceita o prefixo \\?\ (devolve 0): vai o caminho comum. Se falhar, fica o ícone genérico.
        static Image LoadOwn(string path)
        {
            if (IsDriveRoot(path))
            {
                string root = path.Substring(0, 2) + "\\";
                uint type = GetDriveTypeW(root);
                // unidade de rede fora do ar pode travar a consulta: fica o ícone padrão de rede
                if (type == DRIVE_REMOTE) return FromStock(SIID_DRIVENET);
                Image own = FromFileInfo(root, 0, 0);
                if (own != null) return own;
                return FromStock(type == DRIVE_REMOVABLE ? SIID_DRIVEREMOVE : SIID_DRIVEFIXED);
            }
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return LinkIcon(path);
            return FromFileInfo(path, 0, 0);
        }

        // Atalho: pedir o ícone ao shell pode chegar ao alvo, e um alvo só na nuvem seria baixado, ou um alvo numa
        // pasta de rede fora do ar prenderia esta thread. Lê o atalho sem resolvê-lo: com ícone próprio num caminho
        // local, usa esse; se o ícone viria do alvo, só pede ao shell quando o alvo é local e não está só na nuvem.
        // null = fica o ícone genérico de atalho.
        static Image LinkIcon(string lnk)
        {
            object obj = null;
            try
            {
                obj = new ShellLinkCoClass();
                ((IPersistFile)obj).Load(lnk, 0);   // STGM_READ; Load não resolve
                var link = (IShellLinkW)obj;
                var sb = new StringBuilder(1024);
                int index;
                link.GetIconLocation(sb, sb.Capacity, out index);
                string iconFile = Environment.ExpandEnvironmentVariables(sb.ToString());
                if (iconFile.Length > 0)
                {
                    if (!IsSafeLocal(iconFile)) return null;
                    IntPtr large, small;
                    if (ExtractIconExW(iconFile, index, out large, out small, 1) == 0 || small == IntPtr.Zero)
                    {
                        if (large != IntPtr.Zero) DestroyIcon(large);
                        return null;
                    }
                    if (large != IntPtr.Zero) DestroyIcon(large);
                    return ToImage(small);
                }
                sb.Length = 0;
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, SLGP_RAWPATH);
                string target = Environment.ExpandEnvironmentVariables(sb.ToString());
                // sem caminho (item do shell, aplicativo da loja): o shell não precisa de arquivo nenhum
                if (target.Length > 0 && !IsSafeLocal(target)) return null;
                return FromFileInfo(lnk, 0, 0);
            }
            catch (Exception) { return null; }
            finally { if (obj != null) Marshal.ReleaseComObject(obj); }
        }

        // Caminho local (não rede) e não só na nuvem. Atributos lidos sem abrir o arquivo. O alvo vem cru do atalho
        // ("C:\a\..\b.exe", barras "/"): normalizado antes de julgar; o que não normaliza não é seguro.
        static bool IsSafeLocal(string path)
        {
            path = PathUtil.LocalDrivePath(path);
            if (path == null) return false;   // UNC, relativo ou estranho
            if (GetDriveTypeW(path.Substring(0, 3)) == DRIVE_REMOTE) return false;
            uint a = GetFileAttributesW(PathUtil.Long(path));
            if (a == INVALID_FILE_ATTRIBUTES) return true;   // não existe: o shell devolve o genérico sem baixar nada
            return (a & AttrMask.CloudOnly) == 0;
        }

        const uint SLGP_RAWPATH = 0x4, INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLinkCoClass { }

        // Só até GetIconLocation: a ordem da tabela de métodos é a da interface nativa.
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, uint count);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetFileAttributesW(string path);

        // ------------------------------------------------------------ chamadas ao shell

        static Image FromFileInfo(string path, uint attrs, uint extraFlags)
        {
            var info = new SHFILEINFOW();
            IntPtr r = SHGetFileInfoW(path, attrs, ref info, (uint)Marshal.SizeOf(info), SHGFI_ICON | SHGFI_SMALLICON | extraFlags);
            if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            return ToImage(info.hIcon);
        }

        static Image FromStock(uint id)
        {
            var info = new SHSTOCKICONINFO();
            info.cbSize = (uint)Marshal.SizeOf(info);
            if (SHGetStockIconInfo(id, SHGSI_ICON | SHGSI_SMALLICON, ref info) != 0 || info.hIcon == IntPtr.Zero) return null;
            return ToImage(info.hIcon);
        }

        // Copia para um Bitmap e devolve o handle ao sistema.
        static Image ToImage(IntPtr hIcon)
        {
            try
            {
                using (Icon ic = Icon.FromHandle(hIcon)) return ic.ToBitmap();
            }
            catch (Exception) { return null; }
            finally { DestroyIcon(hIcon); }
        }
    }
}
