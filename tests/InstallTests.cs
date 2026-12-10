using Microsoft.Win32;
using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // Uma instalação de mentira: pasta temporária e uma chave própria em HKCU, apagada no fim.
        static InstallPlace InPlace(out string root)
        {
            root = Path.Combine(T.TempDir(), "inst");
            return new InstallPlace
            {
                Dir = Path.Combine(root, "Programs", "PathGrid"),
                StartMenuDir = Path.Combine(root, "Menu"),
                UninstallKey = @"Software\PathGrid-Tests\" + Guid.NewGuid().ToString("N")
            };
        }

        static void InClean(InstallPlace p) { Registry.CurrentUser.DeleteSubKeyTree(p.UninstallKey, false); }

        public static void Install_Fresh_WritesExeShortcutAndUninstallEntry()
        {
            string root; InstallPlace p = InPlace(out root);
            try
            {
                T.True(Installer.InstalledVersion(p) == null, "antes: não instalado");
                byte[] exe = IoBytes(5000, 7);
                Installer.Install(p, exe, "1.2.3.4");
                T.True(IoSame(exe, File.ReadAllBytes(p.Exe)), "o programa foi gravado inteiro");
                T.True(!File.Exists(p.Exe + ".new"), "sem arquivo provisório");
                T.True(new FileInfo(p.Shortcut).Length > 0, "o atalho do menu Iniciar existe");
                T.Eq("1.2.3.4", Installer.InstalledVersion(p), "a versão instalada");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(p.UninstallKey))
                {
                    T.Eq("PathGrid", (string)k.GetValue("DisplayName"), "o nome em Aplicativos instalados");
                    T.Eq("\"" + p.Exe + "\" /uninstall", (string)k.GetValue("UninstallString"), "o comando de desinstalar");
                    T.Eq(p.Dir, (string)k.GetValue("InstallLocation"), "a pasta");
                    T.Eq(1, (int)k.GetValue("NoModify"), "sem Modificar");
                }
            }
            finally { InClean(p); }
        }

        public static void Install_Over_UpdatesExeAndVersion()
        {
            string root; InstallPlace p = InPlace(out root);
            try
            {
                Installer.Install(p, IoBytes(5000, 1), "1.0.0.0");
                byte[] novo = IoBytes(7000, 2);
                Installer.Install(p, novo, "1.1.0.0");
                T.True(IoSame(novo, File.ReadAllBytes(p.Exe)), "o programa novo ficou");
                T.Eq("1.1.0.0", Installer.InstalledVersion(p), "a versão nova");
            }
            finally { InClean(p); }
        }

        // O programa aberto prende o arquivo: a atualização falha com a mensagem certa e o programa antigo fica inteiro.
        public static void Install_ExeInUse_OldStaysAndSaysBusy()
        {
            string root; InstallPlace p = InPlace(out root);
            try
            {
                byte[] velho = IoBytes(5000, 1);
                Installer.Install(p, velho, "1.0.0.0");
                string msg = null;
                using (new FileStream(p.Exe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    try { Installer.Install(p, IoBytes(7000, 2), "1.1.0.0"); }
                    catch (IOException ex) { msg = ex.Message; }
                }
                T.Eq(Installer.TextBusy, msg, "a mensagem");
                T.True(IoSame(velho, File.ReadAllBytes(p.Exe)), "o programa antigo continua inteiro");
                T.True(!File.Exists(p.Exe + ".new"), "sem arquivo provisório");
                T.Eq("1.0.0.0", Installer.InstalledVersion(p), "a versão não mudou");
            }
            finally { InClean(p); }
        }

        public static void Uninstall_RemovesEverything_ButNotStrangersFiles()
        {
            string root; InstallPlace p = InPlace(out root);
            try
            {
                Installer.Install(p, IoBytes(5000, 1), "1.0.0.0");
                List<string> left = Installer.Uninstall(p);
                T.Eq(0, left.Count, "nada sobrou");
                T.True(!Directory.Exists(p.Dir) && !File.Exists(p.Shortcut), "pasta e atalho saíram");
                T.True(Installer.InstalledVersion(p) == null, "a entrada de desinstalação saiu");
                T.True(Directory.Exists(p.StartMenuDir), "a pasta do menu Iniciar não é do programa: fica");

                Installer.Install(p, IoBytes(5000, 1), "1.0.0.0");
                string alheio = Path.Combine(p.Dir, "notas.txt");
                File.WriteAllText(alheio, "do dono");
                T.Eq(0, Installer.Uninstall(p).Count, "com um arquivo do dono na pasta: desinstala igual");
                T.True(File.Exists(alheio) && !File.Exists(p.Exe), "o arquivo do dono fica; o programa sai");
            }
            finally { InClean(p); }
        }

        // Com o programa preso, ele é listado como sobra e a entrada de desinstalação fica, para tentar de novo.
        public static void Uninstall_ExeInUse_KeepsEntryForRetry()
        {
            string root; InstallPlace p = InPlace(out root);
            try
            {
                Installer.Install(p, IoBytes(5000, 1), "1.0.0.0");
                List<string> left;
                using (new FileStream(p.Exe, FileMode.Open, FileAccess.Read, FileShare.Read)) left = Installer.Uninstall(p);
                T.True(left.Contains(p.Exe), "o programa preso é listado");
                T.Eq("1.0.0.0", Installer.InstalledVersion(p), "a entrada fica");
                T.Eq(0, Installer.Uninstall(p).Count, "solto: sai");
                T.True(Installer.InstalledVersion(p) == null, "e a entrada também");
            }
            finally { InClean(p); }
        }

        public static void Uninstall_DeleteSettings_OnlyAFolderNamedPathGrid()
        {
            string root = Path.Combine(T.TempDir(), "cfgs");
            string outra = Path.Combine(root, "Outra"), nossa = Path.Combine(root, "PathGrid");
            Directory.CreateDirectory(outra); Directory.CreateDirectory(nossa);
            File.WriteAllText(Path.Combine(nossa, "settings.json"), "{}");
            T.True(!Installer.DeleteSettings(outra) && Directory.Exists(outra), "pasta com outro nome: recusa");
            T.True(!Installer.DeleteSettings(null) && !Installer.DeleteSettings(""), "vazio: recusa");
            T.True(Installer.DeleteSettings(nossa) && !Directory.Exists(nossa), "a do programa sai");
        }
    }
}
