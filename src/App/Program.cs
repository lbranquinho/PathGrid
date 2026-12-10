using PathGrid.Core;
using PathGrid.UI;
using System;
using System.Windows.Forms;

namespace PathGrid.App
{
    static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

        // A pasta pedida na linha de comando (o primeiro argumento que não é opção), já como caminho completo; de um
        // arquivo, a pasta dele. null: nenhuma.
        static string Wanted(string[] args)
        {
            foreach (string a in args)
            {
                if (string.IsNullOrEmpty(a) || a[0] == '/') continue;
                try
                {
                    string full = System.IO.Path.GetFullPath(a);
                    if (!System.IO.Directory.Exists(full) && System.IO.File.Exists(full)) full = System.IO.Path.GetDirectoryName(full);
                    return System.IO.Directory.Exists(full) ? full : null;   // o que não é pasta do disco não vira pasta inicial
                }
                catch (Exception) { return null; }
            }
            return null;
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (Uninstall.Asked(args)) return Uninstall.Run(args);
            if (DefaultMode.Asked(args)) return DefaultMode.Run(args);
#if DEV
            if (!DevDriver.Parse(args)) return 1;
#endif
#if !DEV
            // Um processo só: se já há um aberto, ele recebe a pasta pedida e este sai. A versão de desenvolvimento fica
            // de fora, porque os testes abrem várias janelas ao mesmo tempo.
            foreach (string a in args)
                if (!string.IsNullOrEmpty(a) && a[0] != '/') { if (DefaultMode.Forwarded(a)) return 0; break; }
            string wanted = Wanted(args);
            var one = new SingleInstance(SingleInstance.DefaultName);
            if (!one.Acquire())
            {
                AllowSetForegroundWindow(-1);   // deixa o outro processo vir para a frente
                if (SingleInstance.Send(SingleInstance.DefaultName, SingleInstance.Open, wanted ?? "", Tuning.InstanceSendMs)) return 0;
                // o outro não atendeu (travado ou saindo): abre assim mesmo, sem escutar o canal
                one = null;
            }
#endif
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.Init();
#if DEV
            DevDriver.ApplyTheme();
#endif
            using (var form = new MainForm())
            {
#if DEV
                DevDriver.Attach(form);
#endif
#if !DEV
                if (wanted != null) form.StartLeft = wanted;
                // ligado como padrão e o programa mudou de pasta: as chaves passam a apontar para cá
                try { DefaultManager.Refresh(DefaultPlace.Default(), Application.ExecutablePath); }
                catch (Exception ex) { Log.Error("Padrão do sistema", ex); }
                if (one != null)
                {
                    MainForm target = form;
                    one.Received += delegate(string cmd, string arg)
                    {
                        try
                        {
                            target.BeginInvoke((Action)delegate
                            {
                                if (cmd == SingleInstance.Close) target.Close();
                                else if (cmd == SingleInstance.Open) target.OpenFromOutside(arg);
                            });
                        }
                        catch (InvalidOperationException) { }   // a janela já saiu
                    };
                    form.Shown += delegate { one.Listen(); };
                }
#endif
                Application.Run(form);
            }
#if !DEV
            if (one != null) one.Dispose();   // solta o nome já: as gravações finais não devem segurar um novo início
#endif
            // a janela já fechou: o que o dono deixou para trás ao sair assim mesmo vai para o registro, e espera a última
            // gravação das configurações
            MainForm.WriteExitRecord();
            SettingsWriter.Flush(3000);
#if DEV
            return DevDriver.ExitCode;
#else
            return 0;
#endif
        }
    }
}
