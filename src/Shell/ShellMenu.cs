using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PathGrid.Shell
{
    // O menu de botão direito do próprio Windows (com Abrir com, Enviar para, Propriedades e as extensões instaladas),
    // montado pelo shell e mostrado sobre a janela do programa. Roda na thread da interface: o shell exige a thread da
    // janela, e as extensões carregam na primeira vez que um menu abre. Nunca lança exceção.
    // Sem o prefixo \\?\: o shell não aceita a forma longa; um caminho que ele não reconhece não ganha menu.
    public static class ShellMenu
    {
        // Recebe o verbo canônico do comando escolhido; true = o programa cuidou dele e o Windows não é chamado.
        public static Func<string, bool> VerbHandler;

        // O texto para a barra de estado quando o comando escolhido falhou no Windows; null se não falhou.
        public static string LastError { get; private set; }

        const uint CMF_NORMAL = 0, CMF_CANRENAME = 0x10, CMF_EXTENDEDVERBS = 0x100;
        const uint IdFirst = 1, IdLast = 0x7FFF;
        const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100;
        const uint GCS_VERBW = 4;
        const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_SHIFT_DOWN = 0x10000000, CMIC_MASK_PTINVOKE = 0x20000000,
            CMIC_MASK_CONTROL_DOWN = 0x40000000;
        const int SW_SHOWNORMAL = 1;
        const int E_CANCELLED = unchecked((int)0x800704C7);   // a pessoa desistiu numa janela do comando
        const int VerbChars = 260;

        static readonly Guid IID_IShellFolder = new Guid("000214E6-0000-0000-C000-000000000046");
        static readonly Guid IID_IContextMenu = new Guid("000214E4-0000-0000-C000-000000000046");

        // Menu dos itens (todos da pasta do primeiro). true: o menu apareceu, escolhendo algo ou não.
        public static bool ShowForItems(Control owner, Point screen, IList<string> paths)
        {
            return Show(owner, screen, paths, null);
        }

        // Menu do fundo de uma pasta (Novo, Colar, Propriedades da pasta...).
        public static bool ShowForBackground(Control owner, Point screen, string dir)
        {
            return Show(owner, screen, null, dir);
        }

        static bool Show(Control owner, Point screen, IList<string> paths, string dir)
        {
            LastError = null;
            Built b = null;
            try
            {
                IntPtr hwnd = owner.Handle;
                b = paths != null ? ForItems(hwnd, paths, ShiftDown()) : ForBackground(hwnd, dir, ShiftDown());
                if (b == null)
                {
                    string what = paths != null ? (paths.Count > 0 ? paths[0] : "(nada)") : dir;
                    Log.Error("Menu do Windows", new InvalidOperationException("O Windows não montou o menu de " + what));
                    return false;
                }
                Track(owner, screen, b);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Menu do Windows", ex);
                if (b == null || !b.Shown) return false;
                LastError = CommandRules.TextMenuFailed;
                return true;
            }
            finally
            {
                if (b != null) b.Dispose();
            }
        }

        // O primeiro menu de um processo espera o Windows carregar as extensões instaladas (perto de 1 s numa máquina com
        // muitas); os seguintes saem em menos de 0,1 s. Isto monta e descarta um menu do item, sem dono e sem mostrar, para
        // essa carga acontecer antes do primeiro clique. Numa thread STA própria, nunca na da interface. Não lança.
        public static void Warm(string path)
        {
            Built b = null;
            try { b = ForItems(IntPtr.Zero, new[] { path }, false); }
            catch (Exception) { }   // é só um adiantamento: o menu de verdade diz o que houver
            finally
            {
                if (b != null) b.Dispose();
            }
        }

#if DEV
        // Para o condutor de teste: monta o menu pelo mesmo caminho do botão direito (até QueryContextMenu), sem mostrar.
        // count: itens de primeiro nível (sem separadores); verbs: os verbos canônicos que deu para ler, na ordem.
        public static bool Probe(Control owner, IList<string> paths, string dir, out int count, out List<string> verbs)
        {
            count = 0;
            verbs = new List<string>();
            Built b = null;
            try
            {
                IntPtr hwnd = owner.Handle;
                b = paths != null && paths.Count > 0 ? ForItems(hwnd, paths, ShiftDown()) : ForBackground(hwnd, dir, ShiftDown());
                if (b == null) return false;
                count = Walk(b, b.HMenu, verbs);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Menu do Windows", ex);
                return false;
            }
            finally
            {
                if (b != null) b.Dispose();
            }
        }

        // Devolve quantos itens (sem separadores) o menu tem neste nível; os verbos vêm também dos submenus já montados.
        static int Walk(Built b, IntPtr menu, List<string> verbs)
        {
            int n = GetMenuItemCount(menu), shown = 0;
            for (int i = 0; i < n; i++)
            {
                var mii = new MENUITEMINFOW { fMask = MIIM_FTYPE | MIIM_ID | MIIM_SUBMENU };
                mii.cbSize = (uint)Marshal.SizeOf(mii);
                if (!GetMenuItemInfoW(menu, (uint)i, true, ref mii)) continue;
                if ((mii.fType & MFT_SEPARATOR) != 0) continue;
                shown++;
                if (mii.wID >= IdFirst && mii.wID <= IdLast)
                {
                    string verb = Verb(b.Menu, mii.wID - IdFirst);
                    if (verb != null && !verbs.Contains(verb)) verbs.Add(verb);
                }
                if (mii.hSubMenu != IntPtr.Zero) Walk(b, mii.hSubMenu, verbs);
            }
            return shown;
        }

        // Para o condutor de teste: o próximo menu não aparece; o comando com este verbo é escolhido como se fosse clicado.
        public static string ChooseVerb;

        static uint FindVerb(Built b, IntPtr menu, string verb)
        {
            int n = GetMenuItemCount(menu);
            for (int i = 0; i < n; i++)
            {
                var mii = new MENUITEMINFOW { fMask = MIIM_FTYPE | MIIM_ID | MIIM_SUBMENU };
                mii.cbSize = (uint)Marshal.SizeOf(mii);
                if (!GetMenuItemInfoW(menu, (uint)i, true, ref mii) || (mii.fType & MFT_SEPARATOR) != 0) continue;
                if (mii.wID >= IdFirst && mii.wID <= IdLast &&
                    string.Equals(Verb(b.Menu, mii.wID - IdFirst), verb, StringComparison.OrdinalIgnoreCase)) return mii.wID;
                if (mii.hSubMenu != IntPtr.Zero)
                {
                    // como ao abrir o submenu: o shell o preenche agora (Novo, Enviar para)
                    var cm2 = b.Menu as IContextMenu2;
                    if (cm2 != null)
                        try { cm2.HandleMenuMsg(WM_INITMENUPOPUP, mii.hSubMenu, new IntPtr(i)); }
                        catch (Exception) { }
                    uint id = FindVerb(b, mii.hSubMenu, verb);
                    if (id != 0) return id;
                }
            }
            return 0;
        }

        const uint MIIM_ID = 0x2, MIIM_SUBMENU = 0x4, MIIM_FTYPE = 0x100, MFT_SEPARATOR = 0x800;

        [StructLayout(LayoutKind.Sequential)]
        struct MENUITEMINFOW
        {
            public uint cbSize, fMask, fType, fState, wID;
            public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked;
            public UIntPtr dwItemData;
            public IntPtr dwTypeData;
            public uint cch;
            public IntPtr hbmpItem;
        }

        [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);
        [DllImport("user32.dll")] static extern bool GetMenuItemInfoW(IntPtr menu, uint item, bool byPosition, ref MENUITEMINFOW mii);
#endif

        static bool ShiftDown() { return (Control.ModifierKeys & Keys.Shift) != 0; }

        // ------------------------------------------------------------ montar

        // O que foi pedido ao shell para um menu; Dispose devolve tudo.
        sealed class Built : IDisposable
        {
            public readonly List<IntPtr> Pidls = new List<IntPtr>();
            public object Folder;     // IShellFolder
            public object Menu;       // IContextMenu
            public IntPtr HMenu;
            public string Dir;        // pasta de trabalho do comando; null para unidades
            public bool Shown;

            public void Dispose()
            {
                if (HMenu != IntPtr.Zero) { DestroyMenu(HMenu); HMenu = IntPtr.Zero; }
                if (Menu != null) { Marshal.ReleaseComObject(Menu); Menu = null; }
                if (Folder != null) { Marshal.ReleaseComObject(Folder); Folder = null; }
                foreach (IntPtr p in Pidls) Marshal.FreeCoTaskMem(p);
                Pidls.Clear();
            }
        }

        // null: o shell não montou o menu (caminho que ele não reconhece, longo demais ou que sumiu).
        static Built ForItems(IntPtr hwnd, IList<string> paths, bool extended)
        {
            List<string> list = CommandRules.MenuItems(paths);
            if (list.Count == 0) return null;
            var b = new Built();
            bool ok = false;
            try
            {
                foreach (string p in list)
                {
                    IntPtr pidl = Parse(p);
                    if (pidl == IntPtr.Zero) return null;
                    b.Pidls.Add(pidl);
                }
                Guid iidFolder = IID_IShellFolder;
                IntPtr folder, last;
                if (SHBindToParent(b.Pidls[0], ref iidFolder, out folder, out last) != 0 || folder == IntPtr.Zero) return null;
                b.Folder = Take(folder);
                var children = new IntPtr[b.Pidls.Count];
                for (int i = 0; i < children.Length; i++) children[i] = ILFindLastID(b.Pidls[i]);
                Guid iidMenu = IID_IContextMenu;
                IntPtr menu;
                int hr = ((IShellFolder)b.Folder).GetUIObjectOf(hwnd, (uint)children.Length, children, ref iidMenu, IntPtr.Zero, out menu);
                if (hr != 0 || menu == IntPtr.Zero) return null;
                b.Menu = Take(menu);
                string parent = PathUtil.Parent(list[0]);
                b.Dir = parent.Length == 0 ? null : parent;
                if (!Query(b, CMF_NORMAL | CMF_CANRENAME | (extended ? CMF_EXTENDEDVERBS : 0))) return null;
                ok = true;
                return b;
            }
            finally
            {
                if (!ok) b.Dispose();
            }
        }

        static Built ForBackground(IntPtr hwnd, string dir, bool extended)
        {
            if (string.IsNullOrEmpty(dir)) return null;   // "Este Computador" não tem menu de fundo
            var b = new Built();
            bool ok = false;
            try
            {
                IntPtr pidl = Parse(dir);
                if (pidl == IntPtr.Zero) return null;
                b.Pidls.Add(pidl);
                Guid iidFolder = IID_IShellFolder;
                IntPtr folder;
                if (SHBindToObject(IntPtr.Zero, pidl, IntPtr.Zero, ref iidFolder, out folder) != 0 || folder == IntPtr.Zero) return null;
                b.Folder = Take(folder);
                Guid iidMenu = IID_IContextMenu;
                IntPtr menu;
                if (((IShellFolder)b.Folder).CreateViewObject(hwnd, ref iidMenu, out menu) != 0 || menu == IntPtr.Zero) return null;
                b.Menu = Take(menu);
                b.Dir = dir;
                if (!Query(b, CMF_NORMAL | (extended ? CMF_EXTENDEDVERBS : 0))) return null;
                ok = true;
                return b;
            }
            finally
            {
                if (!ok) b.Dispose();
            }
        }

        static IntPtr Parse(string path)
        {
            if (string.IsNullOrEmpty(path) || CommandRules.TooLongToOpen(path)) return IntPtr.Zero;
            IntPtr pidl;
            uint attrs;
            // só monta o caminho em item do shell: não abre o arquivo nem traz da nuvem o que está só lá
            if (SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out attrs) != 0) return IntPtr.Zero;
            return pidl;
        }

        static bool Query(Built b, uint flags)
        {
            b.HMenu = CreatePopupMenu();
            if (b.HMenu == IntPtr.Zero) return false;
            return ((IContextMenu)b.Menu).QueryContextMenu(b.HMenu, 0, IdFirst, IdLast, flags) >= 0;
        }

        // A referência do ponteiro passa para o objeto do .NET.
        static object Take(IntPtr unknown)
        {
            try { return Marshal.GetObjectForIUnknown(unknown); }
            finally { Marshal.Release(unknown); }
        }

        // ------------------------------------------------------------ mostrar e executar

        static void Track(Control owner, Point screen, Built b)
        {
            // dono temporário do menu: repassa ao shell o que ele precisa para montar os submenus e desenhar os ícones
            var host = new MenuHost(b.Menu as IContextMenu2, b.Menu as IContextMenu3);
            try
            {
                host.CreateHandle(new CreateParams { Parent = owner.Handle, Style = WS_CHILD });
                uint cmd;
#if DEV
                if (ChooseVerb != null) cmd = FindVerb(b, b.HMenu, ChooseVerb);
                else
#endif
                cmd = TrackPopupMenuEx(b.HMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, screen.X, screen.Y, host.Handle, IntPtr.Zero);
                b.Shown = true;
                if (cmd < IdFirst || cmd > IdLast) return;   // fechado sem escolher
                uint offset = cmd - IdFirst;
                string verb = Verb(b.Menu, offset);
                Func<string, bool> h = VerbHandler;
                if (verb != null && h != null && h(verb)) return;
                Invoke(owner, screen, b, offset);
            }
            finally
            {
                host.DestroyHandle();
            }
        }

        // O verbo canônico do comando ("open", "delete", "properties"...), ou null se o comando não tem.
        static string Verb(object menu, uint offset)
        {
            IntPtr buf = Marshal.AllocCoTaskMem(VerbChars * 2);
            try
            {
                Marshal.Copy(new byte[VerbChars * 2], 0, buf, VerbChars * 2);
                if (((IContextMenu)menu).GetCommandString(new UIntPtr(offset), GCS_VERBW, IntPtr.Zero, buf, VerbChars) != 0) return null;
                string s = Marshal.PtrToStringUni(buf);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch (Exception) { return null; }   // extensão que não responde direito: o comando segue sem verbo
            finally { Marshal.FreeCoTaskMem(buf); }
        }

        static void Invoke(Control owner, Point screen, Built b, uint offset)
        {
            Keys mods = Control.ModifierKeys;
            var ci = new CMINVOKECOMMANDINFOEX();
            ci.cbSize = (uint)Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX));
            ci.fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE |
                ((mods & Keys.Shift) != 0 ? CMIC_MASK_SHIFT_DOWN : 0) | ((mods & Keys.Control) != 0 ? CMIC_MASK_CONTROL_DOWN : 0);
            ci.hwnd = owner.Handle;
            ci.lpVerb = new IntPtr(offset);
            ci.lpVerbW = new IntPtr(offset);
            ci.nShow = SW_SHOWNORMAL;
            ci.ptInvoke = new POINT { X = screen.X, Y = screen.Y };
            try
            {
                if (b.Dir != null)
                {
                    ci.lpDirectory = Marshal.StringToHGlobalAnsi(b.Dir);
                    ci.lpDirectoryW = Marshal.StringToHGlobalUni(b.Dir);
                }
                int hr = ((IContextMenu)b.Menu).InvokeCommand(ref ci);
                if (hr < 0 && hr != E_CANCELLED)
                {
                    Log.Error("Menu do Windows", new COMException("InvokeCommand", hr));
                    LastError = CommandRules.TextMenuFailed;
                }
            }
            finally
            {
                if (ci.lpDirectory != IntPtr.Zero) Marshal.FreeHGlobal(ci.lpDirectory);
                if (ci.lpDirectoryW != IntPtr.Zero) Marshal.FreeHGlobal(ci.lpDirectoryW);
            }
        }

        // Janela invisível, filha da lista, só enquanto o menu existe.
        sealed class MenuHost : NativeWindow
        {
            readonly IContextMenu2 _cm2;
            readonly IContextMenu3 _cm3;

            public MenuHost(IContextMenu2 cm2, IContextMenu3 cm3) { _cm2 = cm2; _cm3 = cm3; }

            protected override void WndProc(ref Message m)
            {
                if ((m.Msg == WM_INITMENUPOPUP || m.Msg == WM_DRAWITEM || m.Msg == WM_MEASUREITEM || m.Msg == WM_MENUCHAR) && Relay(ref m))
                    return;
                base.WndProc(ref m);
            }

            bool Relay(ref Message m)
            {
                try
                {
                    if (_cm3 != null)
                    {
                        IntPtr r;
                        if (_cm3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out r) < 0) return false;
                        m.Result = m.Msg == WM_MENUCHAR ? r : Handled(m.Msg);
                        return true;
                    }
                    if (_cm2 != null && m.Msg != WM_MENUCHAR)
                    {
                        if (_cm2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam) < 0) return false;
                        m.Result = Handled(m.Msg);
                        return true;
                    }
                }
                catch (Exception ex) { Log.Error("Menu do Windows", ex); }   // extensão com defeito: o menu segue sem ela
                return false;
            }

            // WM_INITMENUPOPUP tratado devolve 0; WM_DRAWITEM e WM_MEASUREITEM devolvem TRUE.
            static IntPtr Handled(int msg) { return msg == WM_INITMENUPOPUP ? IntPtr.Zero : new IntPtr(1); }
        }

        const int WM_INITMENUPOPUP = 0x117, WM_DRAWITEM = 0x2B, WM_MEASUREITEM = 0x2C, WM_MENUCHAR = 0x120;
        const int WS_CHILD = 0x40000000;

        // ------------------------------------------------------------ declarações do shell

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct CMINVOKECOMMANDINFOEX
        {
            public uint cbSize, fMask;
            public IntPtr hwnd, lpVerb, lpParameters, lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon, lpTitle, lpVerbW, lpParametersW, lpDirectoryW, lpTitleW;
            public POINT ptInvoke;
        }

        // A ordem dos métodos é a da tabela nativa.
        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellFolder
        {
            [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr pidl, IntPtr attrs);
            [PreserveSig] int EnumObjects(IntPtr hwnd, uint flags, out IntPtr list);
            [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint attrs);
            [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr reserved, out IntPtr ppv);
            [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
            [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr pidlOut);
        }

        [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX ci);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cchMax);
        }

        [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu2
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX ci);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cchMax);
            [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
        }

        [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IContextMenu3
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX ci);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cchMax);
            [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
        [DllImport("shell32.dll")]
        static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr pidlLast);
        [DllImport("shell32.dll")]
        static extern int SHBindToObject(IntPtr folder, IntPtr pidl, IntPtr bindCtx, ref Guid riid, out IntPtr ppv);
        [DllImport("shell32.dll")]
        static extern IntPtr ILFindLastID(IntPtr pidl);
        [DllImport("user32.dll")]
        static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")]
        static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")]
        static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    }
}
