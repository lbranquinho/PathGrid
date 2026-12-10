using PathGrid.Core;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace PathGrid.Shell
{
    // Abrir com o programa padrão do Windows, a janela de propriedades e o destino de um atalho. Tudo aqui toca o disco
    // ou o shell: chame fora da thread da interface, numa thread STA (o shell espera STA para ShellExecuteEx).
    // Sem o prefixo \\?\: o shell e os programas que ele abre não aceitam a forma longa.
    public static class ShellOpen
    {
        const uint SEE_MASK_INVOKEIDLIST = 0x0000000C, SEE_MASK_NOASYNC = 0x00000100;
        const int SW_SHOWNORMAL = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFOW
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow;
            public IntPtr hInstApp, lpIDList;
            public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIconOrMonitor, hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ShellExecuteExW(ref SHELLEXECUTEINFOW info);

        // Verbo padrão, com a pasta do item como pasta de trabalho. Falha: Win32Exception com o motivo do Windows.
        public static void Open(string path)
        {
            Execute(path, null, 0);
        }

        // A janela de propriedades. Se o shell a criou nesta thread, segue tratando as mensagens dela (com Tab e as teclas
        // de diálogo) até ela fechar: a thread que chama não pode acabar com a janela aberta. Devolve quantas janelas
        // visíveis a thread tinha logo depois da chamada (0: o shell a abriu numa thread dele).
        public static int Properties(string path)
        {
            Execute(path, "properties", SEE_MASK_INVOKEIDLIST);
            return PumpWhileOwnWindowsOpen();
        }

        static int PumpWhileOwnWindowsOpen()
        {
            uint tid = GetCurrentThreadId();
            int first = VisibleThreadWindows(tid);
            if (first == 0) return 0;
            MSG msg;
            while (VisibleThreadWindows(tid) > 0)
            {
                while (PeekMessageW(out msg, IntPtr.Zero, 0, 0, PM_REMOVE))
                {
                    if (msg.message == WM_QUIT) return first;
                    IntPtr root = msg.hwnd == IntPtr.Zero ? IntPtr.Zero : GetAncestor(msg.hwnd, GA_ROOT);
                    if (root != IntPtr.Zero && IsDialogMessageW(root, ref msg)) continue;
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
                MsgWaitForMultipleObjects(0, null, false, 250, QS_ALLINPUT);
            }
            return first;
        }

        static int VisibleThreadWindows(uint tid)
        {
            int n = 0;
            EnumThreadWindows(tid, delegate(IntPtr h, IntPtr l) { if (IsWindowVisible(h)) n++; return true; }, IntPtr.Zero);
            return n;
        }

        const uint PM_REMOVE = 1, QS_ALLINPUT = 0x04FF, GA_ROOT = 2, WM_QUIT = 0x12;

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        delegate bool EnumWindowsProc(IntPtr h, IntPtr l);

        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint tid, EnumWindowsProc f, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, IntPtr h, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern bool IsDialogMessageW(IntPtr dlg, ref MSG m);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint n, IntPtr[] handles, bool all, uint ms, uint mask);

        static void Execute(string path, string verb, uint mask)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("Caminho vazio.", "path");
            var info = new SHELLEXECUTEINFOW
            {
                cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFOW)),
                // NOASYNC: a thread que chama pode acabar logo depois; o shell termina de agir antes de voltar
                fMask = mask | SEE_MASK_NOASYNC,
                hwnd = RecycleBin.OwnerWindow,
                lpVerb = verb,
                lpFile = path,
                lpDirectory = NullIfEmpty(PathUtil.Parent(path)),
                nShow = SW_SHOWNORMAL
            };
            if (!ShellExecuteExW(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        static string NullIfEmpty(string s) { return string.IsNullOrEmpty(s) ? null : s; }

        // ------------------------------------------------------------ atalhos (.lnk)

        // O caminho para onde o atalho aponta; null se não aponta para um caminho do disco ou não pôde ser lido.
        public static string LinkTarget(string lnkPath)
        {
            object link = null;
            try
            {
                link = new ShellLinkCoClass();
                ((IPersistFile)link).Load(lnkPath, 0);   // STGM_READ
                var sb = new StringBuilder(32768);
                // sem SLR_UPDATE nem resolução: só lê o que está gravado, não procura o alvo nem regrava o atalho
                ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string target = sb.ToString();
                return target.Length == 0 ? null : target;
            }
            catch (Exception) { return null; }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLinkCoClass { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }
    }
}
