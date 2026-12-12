using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace PathGrid.Core
{
    public enum RootKind { Fixed, Removable, Network, UserFolder, Favorite, Device }

    public sealed class RootEntry
    {
        public string Path, Label;
        public RootKind Kind;
        public long Total, Free;
    }

    // Os lugares da barra lateral e de "Este Computador". Pode demorar com unidade de rede fora do ar:
    // chamar fora da thread da interface.
    public static class Roots
    {
        const uint DRIVE_REMOVABLE = 2, DRIVE_REMOTE = 4;

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        [DllImport("ole32.dll")]
        static extern void CoTaskMemFree(IntPtr pv);

        static readonly Guid DownloadsId = new Guid("374DE290-123F-4565-9164-39C4925E467B");

        public static IList<RootEntry> List()
        {
            var list = new List<RootEntry>();
            try
            {
                AddUser(list, "Área de Trabalho", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                AddUser(list, "Downloads", DownloadsPath());
                AddUser(list, "Documentos", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                AddUser(list, "Imagens", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
                List<string> favs = FavoriteRules.Clean(Settings.GetList("favorites"));
                IList<string> labels = FavoriteRules.MenuLabels(favs);
                for (int i = 0; i < favs.Count; i++)
                    list.Add(new RootEntry { Path = favs[i], Label = labels[i], Kind = RootKind.Favorite });
                AddDrives(list);
                AddDevices(list);
            }
            catch (Exception ex) { Log.Error("Roots", ex); }
            return list;
        }

        static void AddUser(List<RootEntry> list, string label, string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
                list.Add(new RootEntry { Path = path, Label = label, Kind = RootKind.UserFolder });
            }
            catch (Exception) { }
        }

        static string DownloadsPath()
        {
            try
            {
                IntPtr p;
                if (SHGetKnownFolderPath(DownloadsId, 0, IntPtr.Zero, out p) == 0 && p != IntPtr.Zero)
                {
                    try { return Marshal.PtrToStringUni(p); }
                    finally { CoTaskMemFree(p); }
                }
            }
            catch (Exception) { }
            string profile = Environment.GetEnvironmentVariable("USERPROFILE");
            return string.IsNullOrEmpty(profile) ? null : PathUtil.Combine(profile, "Downloads");
        }

        // Celulares e câmeras ligados por cabo, depois das unidades. Sem resposta do Windows no prazo, ficam de fora.
        static void AddDevices(List<RootEntry> list)
        {
            try
            {
                foreach (KeyValuePair<string, DeviceInfo> d in DeviceLocation.Instance.Devices())
                    list.Add(new RootEntry { Path = DevicePath.Of(d.Key), Label = d.Key, Kind = RootKind.Device });
            }
            catch (Exception) { }
        }

        // A raiz comum ("Z:\"), sem o prefixo longo: com ele a consulta de unidade de rede se comporta diferente.
        static void AddDrives(List<RootEntry> list)
        {
            var fixedD = new List<RootEntry>();
            var removable = new List<RootEntry>();
            var network = new List<RootEntry>();
            string[] drives;
            try { drives = Directory.GetLogicalDrives(); }
            catch (Exception) { return; }
            foreach (string root in drives)
            {
                try
                {
                    uint type = Native.GetDriveTypeW(root);
                    RootKind kind;
                    string fallback;
                    if (type == Native.DRIVE_FIXED) { kind = RootKind.Fixed; fallback = "Disco Local"; }
                    else if (type == DRIVE_REMOVABLE) { kind = RootKind.Removable; fallback = "Disco Removível"; }
                    else if (type == DRIVE_REMOTE) { kind = RootKind.Network; fallback = "Rede"; }
                    else continue;   // CD/DVD, RAM disk e desconhecidos ficam de fora

                    string label = null;
                    long total = 0, free = 0;
                    try
                    {
                        var di = new DriveInfo(root);
                        if (di.IsReady)
                        {
                            label = di.VolumeLabel;
                            ulong avail, tot, tfree;
                            if (Native.GetDiskFreeSpaceExW(root, out avail, out tot, out tfree))
                            {
                                total = (long)tot;
                                free = (long)avail;
                            }
                        }
                    }
                    catch (Exception) { total = free = 0; }
                    string letter = root.Substring(0, 2);
                    var entry = new RootEntry
                    {
                        Path = root,
                        Label = (string.IsNullOrEmpty(label) ? fallback : label) + " (" + letter + ")",
                        Kind = kind, Total = total, Free = free
                    };
                    (kind == RootKind.Fixed ? fixedD : kind == RootKind.Removable ? removable : network).Add(entry);
                }
                catch (Exception) { }
            }
            list.AddRange(fixedD);
            list.AddRange(removable);
            list.AddRange(network);
        }
    }
}
