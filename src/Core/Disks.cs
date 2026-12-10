using System;
using Microsoft.Win32.SafeHandles;

namespace PathGrid.Core
{
    public sealed class DiskInfo
    {
        public int Number;
        public bool SeekPenalty;
        public int BusType;
        public bool Removable;
    }

    // Qual disco físico está atrás de um caminho e de que tipo ele é. Nada aqui lança: falha vira null ou "unknown:".
    public static class Disks
    {
        const int BusUsb = 7, Bus1394 = 4, BusSd = 12, BusMmc = 13;

        // null para rede, volume espalhado em vários discos ou qualquer falha.
        public static DiskInfo ForPath(string path)
        {
            try
            {
                if (NetServer(path) != null) return null;
                int n = DiskNumber(path);
                if (n < 0) return null;
                using (SafeFileHandle h = OpenDevice(@"\\.\PhysicalDrive" + n))
                {
                    if (h.IsInvalid) return null;
                    byte[] dev = QueryProperty(h, Native.StorageDeviceProperty, 1024);
                    if (dev == null || dev.Length < 32) return null;
                    // Sem resposta de seek penalty, supõe disco mecânico: na dúvida, uma cópia por vez.
                    byte[] seek = QueryProperty(h, Native.StorageDeviceSeekPenaltyProperty, 12);
                    return new DiskInfo
                    {
                        Number = n,
                        Removable = dev[10] != 0,
                        BusType = BitConverter.ToInt32(dev, 28),
                        SeekPenalty = seek == null || seek.Length < 9 || seek[8] != 0
                    };
                }
            }
            catch (Exception) { return null; }
        }

        public static DeviceKind Classify(DiskInfo d, bool isNetwork)
        {
            if (isNetwork || d == null) return DeviceKind.Exclusive;
            if (d.Removable || d.SeekPenalty) return DeviceKind.Exclusive;
            if (d.BusType == BusUsb || d.BusType == Bus1394 || d.BusType == BusSd || d.BusType == BusMmc) return DeviceKind.Exclusive;
            return DeviceKind.Shared;
        }

        // "disk:<n>", "net:\\servidor" ou "unknown:<raiz>".
        public static string Key(string path)
        {
            try
            {
                string server = NetServer(path);
                if (server != null) return @"net:\\" + server.ToLowerInvariant();
                int n = DiskNumber(path);
                if (n >= 0) return "disk:" + n;
            }
            catch (Exception) { }
            return "unknown:" + Root(path);
        }

        // O ponto de montagem do volume do caminho ("E:\" ou a pasta onde o volume está montado); na rede, a raiz do
        // compartilhamento ("\\servidor\pasta\"). Não abre o dispositivo. null se não der.
        public static string VolumePath(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                string p = path.Length == 2 && path[1] == ':' ? path + "\\" : path;
                var buf = new char[32768];
                if (!Native.GetVolumePathNameW(PathUtil.Long(p), buf, buf.Length))
                {
                    // caminho que o Windows não aceita como está: pela pasta existente mais próxima, como DiskNumber
                    string existing = PathUtil.NearestExisting(FsLocation.Instance, path);
                    if (existing == "") return null;
                    if (existing.Length == 2 && existing[1] == ':') existing += "\\";
                    if (!Native.GetVolumePathNameW(PathUtil.Long(existing), buf, buf.Length)) return null;
                }
                string mount = new string(buf, 0, Array.IndexOf(buf, '\0'));
                if (mount.StartsWith(@"\\?\UNC\")) mount = @"\\" + mount.Substring(8);
                else if (mount.StartsWith(@"\\?\")) mount = mount.Substring(4);
                if (!mount.EndsWith("\\")) mount += "\\";
                return mount;
            }
            catch (Exception) { return null; }
        }

        // Número do disco físico do volume do caminho (pela pasta existente mais próxima); -1 se não der.
        internal static int DiskNumber(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || NetServer(path) != null) return -1;
                string existing = PathUtil.NearestExisting(FsLocation.Instance, path);
                if (existing == "") return -1;
                if (existing.Length == 2 && existing[1] == ':') existing += "\\";

                var buf = new char[32768];
                if (!Native.GetVolumePathNameW(PathUtil.Long(existing), buf, buf.Length)) return -1;
                string mount = new string(buf, 0, Array.IndexOf(buf, '\0'));
                if (mount.StartsWith(@"\\?\")) mount = mount.Substring(4);
                if (!mount.EndsWith("\\")) mount += "\\";

                var guid = new char[64];
                if (!Native.GetVolumeNameForVolumeMountPointW(mount, guid, guid.Length)) return -1;
                string volume = new string(guid, 0, Array.IndexOf(guid, '\0')).TrimEnd('\\');

                using (SafeFileHandle h = OpenDevice(volume))
                {
                    if (h.IsInvalid) return -1;
                    int r;
                    // Volume em mais de um disco não tem "o" disco dele.
                    byte[] ext = new byte[256];
                    if (Native.DeviceIoControl(h, Native.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, ext, ext.Length, out r, IntPtr.Zero)
                        && BitConverter.ToInt32(ext, 0) != 1)
                        return -1;
                    return DeviceNumberOf(h);
                }
            }
            catch (Exception) { return -1; }
        }

        // IOCTL_STORAGE_GET_DEVICE_NUMBER; -1 se falhar ou se o aparelho não for disco (ex.: leitor de CD).
        internal static int DeviceNumberOf(SafeFileHandle h)
        {
            byte[] dn = new byte[12];
            int r;
            if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, dn, dn.Length, out r, IntPtr.Zero) || r < 8)
                return -1;
            if (BitConverter.ToUInt32(dn, 0) != Native.FILE_DEVICE_DISK) return -1;
            return BitConverter.ToInt32(dn, 4);
        }

        // Acesso 0: só consultas, não precisa de administrador.
        internal static SafeFileHandle OpenDevice(string devicePath)
        {
            return Native.CreateFileW(devicePath, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero,
                Native.OPEN_EXISTING, 0, IntPtr.Zero);
        }

        static byte[] QueryProperty(SafeFileHandle h, int propertyId, int outSize)
        {
            byte[] q = new byte[12];   // STORAGE_PROPERTY_QUERY: PropertyId, QueryType = PropertyStandardQuery, AdditionalParameters
            BitConverter.GetBytes(propertyId).CopyTo(q, 0);
            byte[] o = new byte[outSize];
            int r;
            if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out r, IntPtr.Zero)) return null;
            if (r < o.Length) Array.Resize(ref o, r);
            return o;
        }

        // Servidor de um caminho UNC ou de uma letra mapeada para a rede; null se for local.
        static string NetServer(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string unc = null;
            if (path.StartsWith(@"\\") && !path.StartsWith(@"\\?\") && !path.StartsWith(@"\\.\"))
                unc = path;
            else if (path.Length >= 2 && path[1] == ':')
            {
                var buf = new char[1024];
                int len = buf.Length;
                int rc = Native.WNetGetConnectionW(path.Substring(0, 2), buf, ref len);
                // Mapeamento desconectado também conta como rede.
                if (rc == Native.NO_ERROR || rc == Native.ERROR_CONNECTION_UNAVAIL)
                {
                    int end = Array.IndexOf(buf, '\0');
                    unc = new string(buf, 0, end < 0 ? buf.Length : end);
                }
            }
            if (unc == null || !unc.StartsWith(@"\\")) return null;
            string server = unc.Substring(2).Split('\\')[0];
            return server == "" ? null : server;
        }

        static string Root(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (path.Length >= 2 && path[1] == ':') return char.ToUpperInvariant(path[0]) + ":\\";
            return path;
        }
    }
}
