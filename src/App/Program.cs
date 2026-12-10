using PathGrid.UI;
using System;
using System.Windows.Forms;

namespace PathGrid.App
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (Uninstall.Asked(args)) return Uninstall.Run(args);
#if DEV
            if (!DevDriver.Parse(args)) return 1;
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
                Application.Run(form);
            }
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
