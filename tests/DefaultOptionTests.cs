using Microsoft.Win32;
using PathGrid.Core;
using System;
using System.IO;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // A caixa das opções: só o registro de teste (DmPlace) e uma pasta de instalação de mentira.
        static InstallPlace DoInstall(out string exe)
        {
            string dir = Path.Combine(T.TempDir(), "Programs", "PathGrid");
            Directory.CreateDirectory(dir);
            exe = Path.Combine(dir, Installer.ExeName);
            File.WriteAllText(exe, "x");
            return new InstallPlace { Dir = dir, StartMenuDir = Path.Combine(dir, "menu"), UninstallKey = @"Software\PathGrid-Tests\" + Guid.NewGuid().ToString("N") };
        }

        public static void DefaultOption_IsInstalled_OnlyInsideTheInstallDir()
        {
            string exe; InstallPlace ip = DoInstall(out exe);
            T.True(DefaultOption.IsInstalled(exe, ip), "o executável da pasta de instalação");
            T.True(DefaultOption.IsInstalled(exe.ToUpperInvariant(), ip), "maiúsculas não mudam a pasta");
            T.True(DefaultOption.IsInstalled(Path.Combine(ip.Dir + "\\", "Outro.exe"), ip), "outro nome na mesma pasta ainda é a instalação");
            T.True(!DefaultOption.IsInstalled(Path.Combine(ip.Dir, "sub", Installer.ExeName), ip), "numa subpasta não");
            T.True(!DefaultOption.IsInstalled(Path.Combine(T.TempDir(), Installer.ExeName), ip), "uma cópia em outro lugar não");
            T.True(!DefaultOption.IsInstalled(ip.Dir + "2\\" + Installer.ExeName, ip), "uma pasta de nome parecido não");
            T.True(!DefaultOption.IsInstalled(null, ip) && !DefaultOption.IsInstalled("", ip) && !DefaultOption.IsInstalled(exe, null), "sem dados, não");
        }

        public static void DefaultOption_Installed_TurnsOnAndOff_RegistryIdentical()
        {
            string root; DefaultPlace p = DmPlace(out root);
            string exe; InstallPlace ip = DoInstall(out exe);
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.ClassesKey + @"\Folder\shell\open\command")) k.SetValue("", "\"C:\\outro.exe\" \"%1\"");
                string before = DmDump(root);

                DefaultOptionState s = DefaultOption.Read(p, ip, exe);
                T.True(s.Installed && !s.On && s.Enabled, "instalado e desligado: a caixa aceita clique");
                T.Eq(DefaultOption.TextUndo, s.Note, "o texto diz como voltar atrás");
                T.True(s.Note.Contains("PathGrid.exe /restore"), "com o comando de resgate");

                T.Eq(null, DefaultOption.Apply(p, ip, exe, true), "ligar");
                s = DefaultOption.Read(p, ip, exe);
                T.True(s.On && s.Enabled, "ligado");
                T.True(DefaultManager.PointsTo(p, exe), "as chaves apontam para o executável instalado");
                T.True(File.Exists(p.RescueFile), "o .reg de resgate foi gravado");

                T.Eq(null, DefaultOption.Apply(p, ip, exe, false), "desligar");
                T.True(!DefaultOption.Read(p, ip, exe).On, "desligado");
                T.Eq(before, DmDump(root), "o registro voltou ao que era");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }

        public static void DefaultOption_NotInstalled_DisabledWithReason_AndNothingWritten()
        {
            string root; DefaultPlace p = DmPlace(out root);
            string exe; InstallPlace ip = DoInstall(out exe);
            string loose = Path.Combine(T.TempDir(), Installer.ExeName);
            try
            {
                string before = DmDump(root);
                DefaultOptionState s = DefaultOption.Read(p, ip, loose);
                T.True(!s.Installed && !s.On && !s.Enabled, "fora da instalação: a caixa fica desligada");
                T.Eq(DefaultOption.TextNotInstalled, s.Note, "com o motivo");
                T.Eq(DefaultOption.TextNotInstalled, DefaultOption.Apply(p, ip, loose, true), "ligar é recusado");
                T.True(!DefaultManager.IsOn(p), "nada foi ligado");
                T.Eq(before, DmDump(root), "nenhuma chave foi criada");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }

        public static void DefaultOption_OnFromLooseCopy_CanStillBeTurnedOff()
        {
            string root; DefaultPlace p = DmPlace(out root);
            string exe; InstallPlace ip = DoInstall(out exe);
            string loose = Path.Combine(T.TempDir(), Installer.ExeName);
            try
            {
                Registry.CurrentUser.CreateSubKey(p.ClassesKey).Dispose();   // como HKCU\Software\Classes, que sempre existe
                string before = DmDump(root);
                DefaultManager.TurnOn(p, loose);   // como a linha de comando /default:on de uma cópia solta
                DefaultOptionState s = DefaultOption.Read(p, ip, loose);
                T.True(!s.Installed && s.On && s.Enabled, "ligado por uma cópia solta: dá para desligar");
                T.Eq(DefaultOption.TextOnElsewhere, s.Note, "o texto explica");
                T.Eq(null, DefaultOption.Apply(p, ip, loose, false), "desligar vale mesmo sem instalar");
                T.True(!DefaultManager.IsOn(p), "desligado");
                T.Eq(before, DmDump(root), "as chaves criadas saíram");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }

        public static void DefaultOption_FailureComesBackAsText()
        {
            string root; DefaultPlace p = DmPlace(out root);
            string exe; InstallPlace ip = DoInstall(out exe);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(p.BackupFile));
                File.WriteAllText(p.BackupFile, "isto não é a cópia do estado anterior");
                string why = DefaultOption.Apply(p, ip, exe, false);
                T.True(why != null && why.StartsWith(DefaultOption.TextFailed, StringComparison.Ordinal), "a falha volta como texto: " + why);
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }
    }
}
