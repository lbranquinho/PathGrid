using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace PathGrid.Core
{
    // Onde a instalação por usuário mexe. Os testes trocam tudo por uma pasta e uma chave próprias.
    public sealed class InstallPlace
    {
        public string Dir;            // a pasta do programa
        public string StartMenuDir;   // onde fica o atalho do menu Iniciar
        public string UninstallKey;   // chave em HKCU com a entrada de "Aplicativos instalados"

        public string Exe { get { return Path.Combine(Dir, Installer.ExeName); } }
        public string Shortcut { get { return Path.Combine(StartMenuDir, Installer.ShortcutName); } }

        public static InstallPlace Default()
        {
            return new InstallPlace
            {
                Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PathGrid"),
                StartMenuDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PathGrid"
            };
        }
    }

    // Instalar, atualizar e desinstalar por usuário: nada aqui pede administrador nem grava fora de HKCU e das pastas do
    // próprio usuário. Sem janelas: quem chama pergunta e avisa.
    public static class Installer
    {
        public const string ExeName = "PathGrid.exe";
        public const string ShortcutName = "PathGrid.lnk";
        public const string UninstallArg = "/uninstall";
        public const string TextBusy = "O PathGrid está aberto e o arquivo do programa não pôde ser trocado. Feche o PathGrid e tente de novo.";

        // null: não instalado. Senão a versão gravada na entrada de desinstalação ("" se a entrada não diz).
        public static string InstalledVersion(InstallPlace p)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(p.UninstallKey))
            {
                if (k == null) return File.Exists(p.Exe) ? "" : null;
                return (k.GetValue("DisplayVersion") as string) ?? "";
            }
        }

        // Grava o executável (por um arquivo ao lado, para nunca deixar um programa pela metade), o atalho e a entrada de
        // desinstalação. Por cima de uma instalação anterior, atualiza. O programa aberto prende o arquivo: TextBusy.
        public static void Install(InstallPlace p, byte[] exe, string version)
        {
            if (exe == null || exe.Length == 0) throw new ArgumentException("executável vazio");
            Directory.CreateDirectory(p.Dir);
            string fresh = p.Exe + ".new";
            File.WriteAllBytes(fresh, exe);
            try
            {
                if (File.Exists(p.Exe)) File.Delete(p.Exe);
                File.Move(fresh, p.Exe);
            }
            catch (Exception ex)
            {
                try { File.Delete(fresh); } catch (Exception) { }
                if (ex is UnauthorizedAccessException || ex is IOException) throw new IOException(TextBusy, ex);
                throw;
            }

            Directory.CreateDirectory(p.StartMenuDir);
            WriteShortcut(p.Shortcut, p.Exe, p.Dir);

            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.UninstallKey))
            {
                k.SetValue("DisplayName", "PathGrid");
                k.SetValue("DisplayVersion", version ?? "");
                k.SetValue("Publisher", "PathGrid");
                k.SetValue("DisplayIcon", p.Exe + ",0");
                k.SetValue("InstallLocation", p.Dir);
                k.SetValue("UninstallString", "\"" + p.Exe + "\" " + UninstallArg);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", Math.Max(1, exe.Length / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        // Apaga o atalho, o programa e a entrada de desinstalação; a pasta do programa só sai se ficou vazia (o que o dono
        // tiver posto lá continua). Devolve o que não pôde ser apagado (vazio: saiu tudo). Chamar de fora da pasta
        // instalada: um executável em uso não se apaga.
        public static List<string> Uninstall(InstallPlace p)
        {
            var left = new List<string>();
            TryDelete(p.Shortcut, left);
            TryDelete(p.Exe, left);
            TryDelete(p.Exe + ".new", left);
            try { if (Directory.Exists(p.Dir) && Directory.GetFileSystemEntries(p.Dir).Length == 0) Directory.Delete(p.Dir); }
            catch (Exception) { left.Add(p.Dir); }
            if (left.Count == 0)   // com o programa ainda lá, a entrada fica: é por ela que se tenta de novo
                Registry.CurrentUser.DeleteSubKeyTree(p.UninstallKey, false);
            return left;
        }

        // As configurações e o registro de erros do programa. Só apaga uma pasta chamada PathGrid.
        public static bool DeleteSettings(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !string.Equals(Path.GetFileName(dir.TrimEnd('\\')), "PathGrid", StringComparison.OrdinalIgnoreCase))
                return false;
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return true; }
            catch (Exception) { return false; }
        }

        // Os processos abertos a partir deste executável (menos o próprio).
        public static List<Process> Running(string exe)
        {
            var found = new List<Process>();
            int me = Process.GetCurrentProcess().Id;
            foreach (Process pr in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                bool same = false;
                try { same = pr.Id != me && string.Equals(pr.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                catch (Exception) { }
                if (same) found.Add(pr); else pr.Dispose();
            }
            return found;
        }

        // Pede a cada janela que feche, como o X: o programa ainda pode perguntar por cópias em andamento, e nada é
        // encerrado à força. true: todos saíram dentro do prazo.
        public static bool AskToClose(string exe, int waitMs)
        {
            List<Process> open = Running(exe);
            // pelo canal do programa (vale também com a janela escondida); uma versão antiga, sem canal, recebe o X
            if (!SingleInstance.Send(SingleInstance.DefaultName, SingleInstance.Close, "", Tuning.InstancePipeReadMs))
                foreach (Process pr in open)
                    try { pr.CloseMainWindow(); } catch (Exception) { }
            Stopwatch clock = Stopwatch.StartNew();
            bool all = true;
            foreach (Process pr in open)
            {
                int rest = Math.Max(0, waitMs - (int)clock.ElapsedMilliseconds);
                try { if (!pr.WaitForExit(rest)) all = false; }
                catch (Exception) { }
                pr.Dispose();
            }
            return all;
        }

        static void TryDelete(string file, List<string> left)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception) { left.Add(file); }
        }

        static void WriteShortcut(string lnk, string target, string workDir)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) throw new IOException("O Windows não deixou criar o atalho do menu Iniciar.");
            object shell = Activator.CreateInstance(t);
            try
            {
                dynamic sh = shell;
                dynamic s = sh.CreateShortcut(lnk);
                s.TargetPath = target;
                s.WorkingDirectory = workDir;
                s.Description = "Gerenciador de arquivos de dois painéis";
                s.IconLocation = target + ",0";
                s.Save();
                Marshal.FinalReleaseComObject(s);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }
}
