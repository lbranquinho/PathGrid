using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PathGrid.Core
{
    public sealed class UsbLink
    {
        public bool IsUsb;
        public int SpeedCode;      // 0 = 1,5 Mb/s, 1 = 12 Mb/s, 2 = 480 Mb/s, 3 = USB 3
        public bool PortHasUsb3;
        public string Label;
    }

    // Velocidade negociada de verdade entre a unidade USB e a porta, lida do hub (Apêndice A do design).
    public static class UsbSpeed
    {
        public static string LabelFor(int speedCode, bool superSpeedPlus)
        {
            switch (speedCode)
            {
                case 0: return "USB 1 · 1,5 Mb/s";
                case 1: return "USB 1 · 12 Mb/s";
                case 2: return "USB 2 · 480 Mb/s";
                case 3: return superSpeedPlus ? "USB 3 · 10 Gb/s" : "USB 3 · 5 Gb/s";
                default: return "USB";
            }
        }

        // Disco da unidade → instância do disco → sobe até o aparelho USB → porta e hub → consultas no hub.
        public static UsbLink ForDrive(string root)
        {
            try
            {
                int disk = Disks.DiskNumber(root);
                if (disk < 0) return NotUsb();
                uint devInst;
                if (!DiskDevInst(disk, out devInst)) return NotUsb();

                uint usbDev;
                if (!UsbDeviceAbove(devInst, out usbDev)) return NotUsb();
                int port = PortOf(usbDev);
                uint hub;
                if (port <= 0 || Native.CM_Get_Parent(out hub, usbDev, 0) != Native.CR_SUCCESS) return NotUsb();
                string hubId = DeviceId(hub);
                if (hubId == null) return NotUsb();
                return ReadPort(@"\\?\" + hubId.Replace('\\', '#') + "#" + Native.GUID_DEVINTERFACE_USB_HUB, port);
            }
            catch (Exception) { return NotUsb(); }
        }

        static UsbLink NotUsb()
        {
            return new UsbLink { IsUsb = false, SpeedCode = 0, PortHasUsb3 = false, Label = "" };
        }

        // Instância (DevInst) do disco cujo número de aparelho é o pedido.
        static bool DiskDevInst(int diskNumber, out uint devInst)
        {
            devInst = 0;
            Guid g = Native.GUID_DEVINTERFACE_DISK;
            IntPtr set = Native.SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (set == Native.INVALID_HANDLE_VALUE) return false;
            IntPtr detail = Marshal.AllocHGlobal(4096);
            try
            {
                var ifd = new Native.SP_DEVICE_INTERFACE_DATA();
                ifd.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVICE_INTERFACE_DATA));
                for (int i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref ifd); i++)
                {
                    var did = new Native.SP_DEVINFO_DATA();
                    did.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVINFO_DATA));
                    // cbSize de SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 em 64 bits, 6 em 32 bits
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    int required;
                    if (!Native.SetupDiGetDeviceInterfaceDetailW(set, ref ifd, detail, 4096, out required, ref did)) continue;
                    string path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                    using (SafeFileHandle h = Disks.OpenDevice(path))
                    {
                        if (h.IsInvalid) continue;
                        if (Disks.DeviceNumberOf(h) == diskNumber)
                        {
                            devInst = did.DevInst;
                            return true;
                        }
                    }
                }
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
                Native.SetupDiDestroyDeviceInfoList(set);
            }
        }

        // Sobe pelos pais até o aparelho USB ligado à porta (USB\VID_..., sem ser uma interface &MI_ de aparelho composto).
        static bool UsbDeviceAbove(uint devInst, out uint usbDev)
        {
            usbDev = 0;
            uint cur = devInst;
            for (int depth = 0; depth < 16; depth++)
            {
                uint parent;
                if (Native.CM_Get_Parent(out parent, cur, 0) != Native.CR_SUCCESS) return false;
                string id = DeviceId(parent);
                if (id == null) return false;
                string up = id.ToUpperInvariant();
                if (up.StartsWith(@"USB\") && up.IndexOf("&MI_", StringComparison.Ordinal) < 0)
                {
                    if (up.StartsWith(@"USB\ROOT_HUB")) return false;
                    usbDev = parent;
                    return true;
                }
                cur = parent;
            }
            return false;
        }

        static string DeviceId(uint devInst)
        {
            var buf = new char[512];
            if (Native.CM_Get_Device_IDW(devInst, buf, buf.Length, 0) != Native.CR_SUCCESS) return null;
            int end = Array.IndexOf(buf, '\0');
            return new string(buf, 0, end < 0 ? buf.Length : end);
        }

        static int PortOf(uint devInst)
        {
            byte[] b = new byte[4];
            int type, len = b.Length;
            if (Native.CM_Get_DevNode_Registry_PropertyW(devInst, Native.CM_DRP_ADDRESS, out type, b, ref len, 0) != Native.CR_SUCCESS
                || len < 4)
                return -1;
            return BitConverter.ToInt32(b, 0);
        }

        static UsbLink ReadPort(string hubPath, int port)
        {
            // Mesma abertura do script de referência: GENERIC_WRITE, FILE_SHARE_WRITE; não pede administrador.
            using (SafeFileHandle h = Native.CreateFileW(hubPath, Native.GENERIC_WRITE, Native.FILE_SHARE_WRITE, IntPtr.Zero,
                Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return NotUsb();
                int r;

                byte[] ci = new byte[512];
                BitConverter.GetBytes(port).CopyTo(ci, 0);
                if (!Native.DeviceIoControl(h, Native.IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, ci, ci.Length, ci, ci.Length, out r, IntPtr.Zero)
                    || r < 35 || BitConverter.ToInt32(ci, 31) != 1)
                    return NotUsb();
                int speed = ci[23];

                // V2: entrada índice, tamanho 16, protocolos pedidos (1.1, 2.0, 3.x)
                byte[] v2 = new byte[16];
                BitConverter.GetBytes(port).CopyTo(v2, 0);
                BitConverter.GetBytes(16).CopyTo(v2, 4);
                BitConverter.GetBytes(7).CopyTo(v2, 8);
                uint protocols = 0, flags = 0;
                if (Native.DeviceIoControl(h, Native.IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2, v2, 16, v2, 16, out r, IntPtr.Zero))
                {
                    protocols = BitConverter.ToUInt32(v2, 8);
                    flags = BitConverter.ToUInt32(v2, 12);
                }

                byte[] cp = new byte[512];
                BitConverter.GetBytes(port).CopyTo(cp, 0);
                int companion = 0;
                if (Native.DeviceIoControl(h, Native.IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES, cp, cp.Length, cp, cp.Length, out r, IntPtr.Zero))
                    companion = BitConverter.ToUInt16(cp, 14);

                // Nesta máquina a consulta EX dá 2 (480 Mb/s) para aparelho que roda em SuperSpeed; o bit 0 da V2 é quem diz.
                if ((flags & 1) != 0) speed = 3;
                bool superSpeedPlus = (flags & 4) != 0;
                return new UsbLink
                {
                    IsUsb = true,
                    SpeedCode = speed,
                    PortHasUsb3 = (protocols & 4) != 0 || companion > 0,
                    Label = LabelFor(speed, superSpeedPlus)
                };
            }
        }
    }
}
