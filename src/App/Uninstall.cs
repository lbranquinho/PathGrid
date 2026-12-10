using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace PathGrid.App
{
    // "PathGrid.exe /uninstall", chamado por Configurações > Aplicativos instalados. Um executável em uso não se apaga:
    // o instalado copia a si mesmo para uma pasta temporária e sai; a cópia pergunta, desinstala e some.
    static class Uninstall
    {
        const string Title = "Desinstalar o PathGrid";
        const string FromArg = "/from=";

        static bool _quiet;   // /quiet: sem perguntas nem avisos, mantendo as configurações; o código de saída diz o resultado

        static void Say(string text, MessageBoxIcon icon)
        {
            if (!_quiet) MessageBox.Show(text, Title, MessageBoxButtons.OK, icon);
        }

        public static bool Asked(string[] args)
        {
            return args.Length > 0 && string.Equals(args[0], Installer.UninstallArg, StringComparison.OrdinalIgnoreCase);
        }

        public static int Run(string[] args)
        {
            Application.EnableVisualStyles();
            try
            {
                string from = null;
                foreach (string a in args)
                    if (a.StartsWith(FromArg, StringComparison.OrdinalIgnoreCase)) from = a.Substring(FromArg.Length);
                    else if (string.Equals(a, "/quiet", StringComparison.OrdinalIgnoreCase)) _quiet = true;
                return from == null ? Relaunch() : Remove(from);
            }
            catch (Exception ex)
            {
                Say("A desinstalação não terminou.\n\n" + ex.Message, MessageBoxIcon.Error);
                return 1;
            }
        }

        static int Relaunch()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PathGrid-uninstall-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string copy = Path.Combine(dir, "PathGridUninstall.exe");
            File.Copy(Application.ExecutablePath, copy);
            Process.Start(new ProcessStartInfo(copy, Installer.UninstallArg + " " + FromArg + Process.GetCurrentProcess().Id + (_quiet ? " /quiet" : "")) { UseShellExecute = false });
            return 0;
        }

        static int Remove(string parentId)
        {
            InstallPlace place = InstallPlace.Default();
            if (!_quiet && MessageBox.Show("Desinstalar o PathGrid deste usuário?", Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                RemoveSelfLater();
                return 2;
            }
            bool keep = _quiet || MessageBox.Show("Manter as configurações e os favoritos, para uma próxima instalação?", Title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

            int pid;
            if (int.TryParse(parentId, out pid))
                try { using (Process parent = Process.GetProcessById(pid)) parent.WaitForExit(Tuning.InstallCloseWaitMs); }
                catch (Exception) { }   // já saiu

            if (Installer.Running(place.Exe).Count > 0 && !Installer.AskToClose(place.Exe, Tuning.InstallCloseWaitMs))
            {
                Say("O PathGrid está aberto e não fechou (pode haver uma cópia em andamento ou uma pergunta esperando resposta).\n\n" +
                    "Feche o PathGrid e desinstale de novo. Nada foi removido.", MessageBoxIcon.Warning);
                RemoveSelfLater();
                return 3;
            }

            // a ordem do desenho: o padrão do sistema sai antes dos arquivos, ou o Windows ficaria mandando abrir pastas com
            // um programa que não existe mais. Se não der para desfazer, nada é removido.
            try { DefaultManager.TurnOff(DefaultPlace.Default()); }
            catch (Exception ex)
            {
                Say("Não foi possível devolver ao Windows a abertura de pastas, e por isso nada foi removido.\n\n" + ex.Message, MessageBoxIcon.Error);
                RemoveSelfLater();
                return 5;
            }
            List<string> left = Installer.Uninstall(place);
            bool settingsGone = keep || Installer.DeleteSettings(Settings.Dir);

            string end = left.Count == 0 ? "O PathGrid foi desinstalado." : "Não foi possível apagar:\n" + string.Join("\n", left) + "\n\nFeche o que estiver usando esses arquivos e desinstale de novo.";
            if (keep) end += "\n\nAs configurações ficaram em " + Settings.Dir + ".";
            else if (!settingsGone) end += "\n\nAs configurações não puderam ser apagadas: " + Settings.Dir + ".";
            Say(end, left.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RemoveSelfLater();
            return left.Count == 0 ? 0 : 4;
        }

        // A cópia temporária apaga a própria pasta depois de sair. Só uma pasta que ela mesma criou, com o nome dela.
        static void RemoveSelfLater()
        {
            try
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                if (!Path.GetFileName(dir).StartsWith("PathGrid-uninstall-", StringComparison.Ordinal)) return;
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
                });
            }
            catch (Exception) { }
        }
    }
}
