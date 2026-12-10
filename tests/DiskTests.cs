using PathGrid.Core;
using System;
using System.IO;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        public static void Disks_Classify()
        {
            T.Eq(DeviceKind.Shared,    Disks.Classify(new DiskInfo { SeekPenalty = false, BusType = 17 }, false), "NVMe");
            T.Eq(DeviceKind.Shared,    Disks.Classify(new DiskInfo { SeekPenalty = false, BusType = 11 }, false), "SSD SATA");
            T.Eq(DeviceKind.Exclusive, Disks.Classify(new DiskInfo { SeekPenalty = true,  BusType = 11 }, false), "HD mecânico");
            T.Eq(DeviceKind.Exclusive, Disks.Classify(new DiskInfo { SeekPenalty = false, BusType = 7  }, false), "USB");
            T.Eq(DeviceKind.Exclusive, Disks.Classify(new DiskInfo { Removable = true,    BusType = 12 }, false), "cartão SD");
            T.Eq(DeviceKind.Exclusive, Disks.Classify(null, true), "rede");
            T.Eq(DeviceKind.Exclusive, Disks.Classify(null, false), "desconhecido é tratado como exclusivo");
        }

        public static void Disks_Key_SameDiskSameKey()
        {
            string dir = T.TempDir();
            string a = Disks.Key(Path.Combine(dir, "a"));
            string b = Disks.Key(Path.Combine(dir, "b"));
            T.Eq(a, b, "mesma pasta, mesmo disco");
            T.True(a.StartsWith("disk:"), "começa com disk: (" + a + ")");
        }

        public static void Disks_Key_Unc()
        {
            T.Eq(@"net:\\srv", Disks.Key(@"\\srv\share\x"), "UNC vira o servidor");
        }

        public static void Disks_ForPath_NetworkIsNull()
        {
            T.Eq(null, Disks.ForPath(@"\\srv\share\x"), "rede não tem disco");
        }

        public static void Disks_SystemDrive_IsShared()
        {
            // nesta máquina C: é NVMe
            T.Eq(DeviceKind.Shared, FsLocation.Instance.KindOf(@"C:\"), "C: é NVMe");
        }

        public static void Disks_MissingDrive_DoesNotThrow()
        {
            string root = null;
            for (char c = 'Z'; c >= 'D'; c--)
                if (!Directory.Exists(c + ":\\")) { root = c + ":\\"; break; }
            if (root == null) return;
            T.Eq(null, Disks.ForPath(root + "x"), "unidade inexistente");
            T.Eq("unknown:" + root, Disks.Key(root + "x"), "chave de unidade inexistente");
            T.Eq(DeviceKind.Exclusive, FsLocation.Instance.KindOf(root), "unidade inexistente é exclusiva");
            T.Eq(false, UsbSpeed.ForDrive(root).IsUsb, "unidade inexistente não é USB");
        }

        public static void Usb_LabelFor()
        {
            T.Eq("USB 1 · 1,5 Mb/s", UsbSpeed.LabelFor(0, false), "low");
            T.Eq("USB 1 · 12 Mb/s", UsbSpeed.LabelFor(1, false), "full");
            T.Eq("USB 2 · 480 Mb/s", UsbSpeed.LabelFor(2, false), "high");
            T.Eq("USB 3 · 5 Gb/s", UsbSpeed.LabelFor(3, false), "super");
            T.Eq("USB 3 · 10 Gb/s", UsbSpeed.LabelFor(3, true), "super plus");
        }

        public static void Usb_ForDrive_InternalDisk_NotUsb()
        {
            T.Eq(false, UsbSpeed.ForDrive(@"C:\").IsUsb, "C: interno");
        }

        // Verificação manual: com pendrive ou disco USB ligado, imprime o selo de cada unidade local.
        public static void Usb_RemovableDrives_ReadWithoutError()
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed) continue;
                UsbLink u = UsbSpeed.ForDrive(d.Name);
                Console.WriteLine("  " + d.Name + " (" + d.DriveType + "): IsUsb=" + u.IsUsb + " SpeedCode=" + u.SpeedCode
                    + " PortHasUsb3=" + u.PortHasUsb3 + " Label=" + u.Label + " Key=" + Disks.Key(d.Name));
                if (u.IsUsb) T.True(!string.IsNullOrEmpty(u.Label), "selo vazio em " + d.Name);
            }
        }
    }
}
