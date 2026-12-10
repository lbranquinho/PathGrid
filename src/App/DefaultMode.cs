using PathGrid.Core;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace PathGrid.App
{
    // Ser o programa que abre pastas, pela linha de comando, sem abrir a janela:
    //   PathGrid.exe /default:on     liga (guarda antes o estado anterior e o .reg de resgate)
    //   PathGrid.exe /default:off    desliga, devolvendo o registro ao que era
    //   PathGrid.exe /restore        o mesmo que desligar: o resgate
    // Com /quiet não mostra janelas; o código de saída 0 quer dizer que deu certo.
    static class DefaultMode
    {
        const string Title = "PathGrid";

        public static bool Asked(string[] args)
        {
            if (args.Length == 0) return false;
            string a = args[0].ToLowerInvariant();
            return a == "/default:on" || a == "/default:off" || a == "/restore";
        }

        public static int Run(string[] args)
        {
            bool quiet = false;
            foreach (string a in args) if (string.Equals(a, "/quiet", StringComparison.OrdinalIgnoreCase)) quiet = true;
            Application.EnableVisualStyles();
            DefaultPlace place = DefaultPlace.Default();
            try
            {
                string text;
                if (args[0].ToLowerInvariant() == "/default:on")
                {
                    DefaultManager.TurnOn(place, Application.ExecutablePath);
                    text = "O PathGrid passou a abrir as pastas deste usuário.\n\nPara voltar atrás: PathGrid.exe /restore, ou dois cliques em\n" + place.RescueFile;
                }
                else text = DefaultManager.TurnOff(place)
                    ? "O Windows voltou a abrir as pastas como antes."
                    : "O PathGrid não estava como padrão; nada foi alterado.";
                if (!quiet) MessageBox.Show(text, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                if (!quiet) MessageBox.Show("Não foi possível alterar o padrão.\n\n" + ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        // O Windows também manda para o programa padrão endereços que não são pastas do disco (Lixeira, Rede, "shell:",
        // "::{GUID}", "search-ms:"). Esses vão para o Explorer. true: foi repassado, e este processo deve sair.
        // Se o Explorer devolver o mesmo endereço em seguida, não repassa de novo: abre a janela, para nunca ficar em círculo.
        public static bool Forwarded(string raw)
        {
            if (string.IsNullOrEmpty(raw) || IsDiskPath(raw)) return false;
            string mark = Path.Combine(Path.GetTempPath(), "PathGrid-repasse.txt");
            try
            {
                if (File.Exists(mark) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(mark)).TotalMilliseconds < Tuning.ForwardLoopMs &&
                    string.Equals(File.ReadAllText(mark), raw, StringComparison.OrdinalIgnoreCase))
                    return false;
                File.WriteAllText(mark, raw);
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + raw + "\"") { UseShellExecute = false });
                return true;
            }
            catch (Exception) { return false; }
        }

        static bool IsDiskPath(string raw)
        {
            if (PathUtil.IsDriveLetterPath(raw) || raw.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            if (raw.Length == 2 && raw[1] == ':' && char.IsLetter(raw[0])) return true;   // "C:"
            if (raw.IndexOf(':') >= 0) return false;                                      // shell:, search-ms:, ::{GUID}
            try { return Directory.Exists(raw) || File.Exists(raw); }                     // relativo à pasta atual
            catch (Exception) { return false; }
        }
    }
}
