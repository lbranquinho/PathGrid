$src = @'
using System;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class UsbPorts {
  [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
  static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
  [DllImport("kernel32.dll", SetLastError = true)]
  static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int ret, IntPtr ov);

  const uint HUB_INFO_EX = 0x220454, CONNECTOR_PROPS = 0x220458, CONN_INFO_EX = 0x220448, CONN_INFO_V2 = 0x22045C;

  public static string Dump(string path) {
    var sb = new StringBuilder();
    using (var h = CreateFile(path, 0x40000000, 2, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
      if (h.IsInvalid) return "erro ao abrir o hub: " + Marshal.GetLastWin32Error();
      int r;
      byte[] hi = new byte[512];
      int ports = DeviceIoControl(h, HUB_INFO_EX, hi, hi.Length, hi, hi.Length, out r, IntPtr.Zero) ? BitConverter.ToUInt16(hi, 4) : 30;
      sb.AppendLine("Portas no hub raiz: " + ports);
      sb.AppendLine("Porta | Protocolos | Tipo-C | Par(USB2<->USB3) | Conectado");
      string[] speeds = { "1.5 Mb/s (USB1 low)", "12 Mb/s (USB1 full)", "480 Mb/s (USB 2.0)", "5 Gb/s+ (USB 3)" };
      for (int p = 1; p <= ports; p++) {
        byte[] cp = new byte[512]; BitConverter.GetBytes(p).CopyTo(cp, 0);
        uint props = 0; int comp = 0;
        if (DeviceIoControl(h, CONNECTOR_PROPS, cp, cp.Length, cp, cp.Length, out r, IntPtr.Zero)) {
          props = BitConverter.ToUInt32(cp, 8); comp = BitConverter.ToUInt16(cp, 14);
        }
        byte[] v2 = new byte[16];
        BitConverter.GetBytes(p).CopyTo(v2, 0); BitConverter.GetBytes(16).CopyTo(v2, 4); BitConverter.GetBytes(7).CopyTo(v2, 8);
        uint protos = 0, flags = 0;
        if (DeviceIoControl(h, CONN_INFO_V2, v2, 16, v2, 16, out r, IntPtr.Zero)) {
          protos = BitConverter.ToUInt32(v2, 8); flags = BitConverter.ToUInt32(v2, 12);
        }
        byte[] ci = new byte[512]; BitConverter.GetBytes(p).CopyTo(ci, 0);
        string dev = "-";
        if (DeviceIoControl(h, CONN_INFO_EX, ci, ci.Length, ci, ci.Length, out r, IntPtr.Zero) && BitConverter.ToInt32(ci, 31) == 1) {
          int sp = ci[23];
          dev = string.Format("VID_{0:X4}&PID_{1:X4} a {2}{3}{4}",
            BitConverter.ToUInt16(ci, 12), BitConverter.ToUInt16(ci, 14),
            sp < speeds.Length ? speeds[sp] : ("velocidade " + sp),
            (flags & 4) != 0 ? " [SuperSpeedPlus 10 Gb/s+]" : "",
            ci[24] != 0 ? " (hub)" : "");
        }
        string pr = ((protos & 1) != 0 ? "1.1 " : "") + ((protos & 2) != 0 ? "2.0 " : "") + ((protos & 4) != 0 ? "3.x" : "");
        sb.AppendLine(string.Format("{0,5} | {1,-10} | {2,-6} | {3,-16} | {4}",
          p, pr.Trim(), (props & 8) != 0 ? "sim" : "nao", comp > 0 ? ("porta " + comp) : "-", dev));
      }
    }
    return sb.ToString();
  }
}
'@
Add-Type -TypeDefinition $src
$root = Get-PnpDevice -PresentOnly -Class USB | Where-Object { $_.InstanceId -like 'USB\ROOT_HUB30*' } | Select-Object -First 1
$path = '\\?\' + ($root.InstanceId -replace '\\', '#') + '#{f18a0e88-c30c-11d0-8815-00a0c906bed8}'
[UsbPorts]::Dump($path)
