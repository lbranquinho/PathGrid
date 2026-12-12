using Microsoft.Win32.SafeHandles;
using PathGrid.Core;
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PathGrid.Shell
{
    // O pedido de aviso de remoção de uma unidade (RegisterDeviceNotification com DBT_DEVTYP_HANDLE). O Windows só
    // pergunta "posso remover?" (DBT_DEVICEQUERYREMOVE) a quem registrou um handle aberto na unidade; por isso um
    // handle da pasta raiz fica aberto aqui, e é o primeiro a ser solto quando a pergunta chega. O registro continua
    // valendo depois disso, para o desfecho (removida, ou a remoção falhou) chegar.
    // Open, Reopen e Dispose tocam o disco: fora da thread da interface. Release só fecha o handle (na hora da pergunta).
    public sealed class VolumeNotify : IDisposable
    {
        public readonly string Root;
        readonly object _lock = new object();
        SafeFileHandle _dir;
        IntPtr _notify;

        VolumeNotify(string root) { Root = root; }

        // O identificador que vem no aviso (dbch_hdevnotify).
        public IntPtr NotifyHandle { get { lock (_lock) return _notify; } }
        public bool Holding { get { lock (_lock) return _dir != null && !_dir.IsClosed; } }

        // Só unidades que podem ser ejetadas e em que vale a pena pedir o aviso: removíveis e discos fixos (um SSD USB e
        // um disco virtual aparecem como fixos), menos a unidade do Windows. Rede, CD e o resto ficam de fora.
        public static bool Eligible(string root)
        {
            try
            {
                string r = EjectRules.VolumeRoot(root);
                if (r == null) return false;
                string sys = EjectRules.VolumeRoot(Environment.SystemDirectory);
                if (sys != null && string.Equals(sys, r, StringComparison.OrdinalIgnoreCase)) return false;
                DriveType t = new DriveInfo(r).DriveType;
                return t == DriveType.Removable || t == DriveType.Fixed;
            }
            catch (Exception) { return false; }
        }

        // null: a unidade não abriu ou o Windows não aceitou o registro.
        public static VolumeNotify Open(IntPtr window, string root)
        {
            string r = EjectRules.VolumeRoot(root);
            if (r == null) return null;
            var v = new VolumeNotify(r);
            return v.Register(window) ? v : null;
        }

        bool Register(IntPtr window)
        {
            SafeFileHandle dir = null;
            try
            {
                dir = CreateFileW(Root, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
                if (dir.IsInvalid) { dir.Dispose(); return false; }
                var filter = new DEV_BROADCAST_HANDLE { dbch_devicetype = EjectRules.TypeHandle, dbch_handle = dir.DangerousGetHandle() };
                filter.dbch_size = Marshal.SizeOf(filter);
                IntPtr n = RegisterDeviceNotificationW(window, ref filter, 0 /* DEVICE_NOTIFY_WINDOW_HANDLE */);
                if (n == IntPtr.Zero) { dir.Dispose(); return false; }
                lock (_lock)
                {
                    _dir = dir;
                    _notify = n;
                }
                return true;
            }
            catch (Exception)
            {
                if (dir != null) dir.Dispose();
                return false;
            }
        }

        // O Windows perguntou se pode remover: o handle da unidade é solto já. O registro fica, para o desfecho chegar.
        public void Release()
        {
            lock (_lock)
            {
                if (_dir != null) _dir.Dispose();
                _dir = null;
            }
        }

        // A remoção falhou: o registro antigo não serve mais (o handle dele foi fechado); abre e registra de novo.
        public bool Reopen(IntPtr window)
        {
            Dispose();
            return Register(window);
        }

        public void Dispose()
        {
            IntPtr n;
            SafeFileHandle dir;
            lock (_lock)
            {
                n = _notify;
                dir = _dir;
                _notify = IntPtr.Zero;
                _dir = null;
            }
            if (n != IntPtr.Zero)
                try { UnregisterDeviceNotification(n); }
                catch (Exception) { }
            if (dir != null) dir.Dispose();
        }

        const uint FILE_READ_ATTRIBUTES = 0x80, FILE_SHARE_ALL = 7, OPEN_EXISTING = 3, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

        [StructLayout(LayoutKind.Sequential)]
        struct DEV_BROADCAST_HANDLE
        {
            public int dbch_size, dbch_devicetype, dbch_reserved;
            public IntPtr dbch_handle, dbch_hdevnotify;
            public Guid dbch_eventguid;
            public int dbch_nameoffset;
            public byte dbch_data;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr RegisterDeviceNotificationW(IntPtr recipient, ref DEV_BROADCAST_HANDLE filter, int flags);
        [DllImport("user32.dll")]
        static extern bool UnregisterDeviceNotification(IntPtr handle);
    }
}
