using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static string StTemp()
        {
            string d = Path.Combine(T.TempDir(), "cfg");
            Settings.Dir = d;
            return d;
        }

        public static void Settings_RoundTrip_AndDefault()
        {
            string d = StTemp();
            try
            {
                T.Eq("padrao", Settings.Get("theme", "padrao"), "chave ausente");
                Settings.Set("theme", "dark");
                Settings.Set("window", "10,20,800,600");
                T.Eq("dark", Settings.Get("theme", "x"), "lido da memória");
                Settings.Dir = d;   // descarta a memória
                T.Eq("dark", Settings.Get("theme", "x"), "recarregado do disco");
                T.Eq("10,20,800,600", Settings.Get("window", "x"), "outra chave");
                T.True(File.Exists(Path.Combine(d, "settings.json")), "settings.json existe");
                T.True(!File.Exists(Path.Combine(d, "settings.json.tmp")), "sem temporário sobrando");
            }
            finally { Settings.Dir = null; }
        }

        public static void Settings_CorruptFile_FallsBackToDefaults()
        {
            string d = StTemp();
            try
            {
                Directory.CreateDirectory(d);
                string f = Path.Combine(d, "settings.json");
                foreach (string junk in new[] { "{{{ lixo \u0001", "", "[1,2,3]", "\"texto\"" })
                {
                    File.WriteAllText(f, junk);
                    Settings.Dir = d;
                    T.Eq("pad", Settings.Get("theme", "pad"), "padrão com arquivo: " + junk);
                    T.Eq(0, Settings.GetList("favorites").Count, "lista vazia");
                }
                Settings.Set("theme", "light");   // e volta a gravar normalmente
                Settings.Dir = d;
                T.Eq("light", Settings.Get("theme", "x"), "gravou por cima do lixo");
            }
            finally { Settings.Dir = null; }
        }

        public static void Settings_List_RoundTrip()
        {
            string d = StTemp();
            try
            {
                T.Eq(0, Settings.GetList("favorites").Count, "ausente = vazia");
                Settings.SetList("favorites", new List<string> { @"D:\Fotos", @"E:\Trabalho\Ç" });
                Settings.Dir = d;
                IList<string> l = Settings.GetList("favorites");
                T.Eq(2, l.Count, "duas");
                T.Eq(@"D:\Fotos", l[0], "primeira");
                T.Eq(@"E:\Trabalho\Ç", l[1], "segunda");
                T.Eq("x", Settings.Get("favorites", "x"), "lista não é texto");
            }
            finally { Settings.Dir = null; }
        }

        public static void Log_JobDone_WritesOneLine()
        {
            StTemp();
            try
            {
                Log.Info("teste", "primeira");
                var spec = new JobSpec
                {
                    Kind = JobKind.Copy, Source = FsLocation.Instance, Dest = FsLocation.Instance,
                    SourcePaths = new List<string> { Path.Combine(T.TempDir(), "a") },
                    DestDir = T.TempDir(), Policy = ConflictPolicy.AskAtEnd
                };
                Log.JobDone(new Job(spec));
                Log.Error("teste", new InvalidOperationException("quebrou\r\nem duas linhas"));
                string[] lines = File.ReadAllLines(Log.FilePath);
                T.Eq(3, lines.Length, "uma linha por entrada");
                T.True(System.Text.RegularExpressions.Regex.IsMatch(lines[0], @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d \| teste \| primeira$"), "formato: " + lines[0]);
                T.True(lines[1].Contains("copiados 0 | iguais 0 | conflitos 0 | erros 0 | atalhos pulados 0 | 0 B/s |"), "job: " + lines[1]);
                T.True(lines[1].Contains("Queued"), "estado: " + lines[1]);
                T.True(lines[2].Contains("InvalidOperationException") && lines[2].Contains("quebrou"), "erro: " + lines[2]);
            }
            finally { Settings.Dir = null; }
        }

        public static void Log_Rotates_Over2MB()
        {
            StTemp();
            try
            {
                Log.Info("teste", "semente");
                using (var fs = new FileStream(Log.FilePath, FileMode.Append))
                    fs.Write(new byte[2 * 1024 * 1024 + 10], 0, 2 * 1024 * 1024 + 10);
                Log.Info("teste", "depois");
                T.True(File.Exists(Log.FilePath + ".old"), ".old existe");
                T.True(new FileInfo(Log.FilePath + ".old").Length > 2 * 1024 * 1024, ".old guarda o antigo");
                string[] lines = File.ReadAllLines(Log.FilePath);
                T.Eq(1, lines.Length, "arquivo novo com uma linha");
                T.True(lines[0].EndsWith("depois"), "linha nova");
                // segunda rotação substitui o .old
                using (var fs = new FileStream(Log.FilePath, FileMode.Append))
                    fs.Write(new byte[2 * 1024 * 1024], 0, 2 * 1024 * 1024);
                Log.Info("teste", "terceira");
                T.Eq(1, File.ReadAllLines(Log.FilePath).Length, "de novo uma linha");
            }
            finally { Settings.Dir = null; }
        }

        public static void Log_UnwritableFolder_DoesNotThrow()
        {
            string blocker = Path.Combine(T.TempDir(), "arquivo");
            File.WriteAllText(blocker, "x");
            try
            {
                Settings.Dir = Path.Combine(blocker, "sub");   // sob um arquivo: nada pode ser criado
                Log.Info("teste", "x");
                Log.Error("teste", new Exception("e"));
                Settings.Set("theme", "dark");                  // falha de gravação: segue na memória
                T.Eq("dark", Settings.Get("theme", "x"), "valor fica na memória");
            }
            finally { Settings.Dir = null; }
        }

        public static void Settings_CorruptFile_IsKeptAsBad()
        {
            string d = StTemp();
            try
            {
                Directory.CreateDirectory(d);
                string f = Path.Combine(d, "settings.json");
                File.WriteAllText(f + ".bad", "antigo");
                File.WriteAllText(f, "{{{ lixo");
                Settings.Dir = d;
                T.Eq("pad", Settings.Get("theme", "pad"), "padrão");
                T.True(!File.Exists(f), "o inválido saiu do lugar");
                T.Eq("{{{ lixo", File.ReadAllText(f + ".bad"), ".bad guarda o inválido e substitui o antigo");
                Settings.Set("theme", "dark");
                T.Eq("{{{ lixo", File.ReadAllText(f + ".bad"), "o salvamento não destrói o .bad");
                T.Eq("dark", Settings.Get("theme", "x"), "novo arquivo");
            }
            finally { Settings.Dir = null; }
        }

        public static void Settings_ReadLockedBriefly_IsRetried()
        {
            string d = StTemp();
            try
            {
                Settings.Set("theme", "dark");
                string f = Path.Combine(d, "settings.json");
                Settings.Dir = d;   // descarta a memória
                var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
                var t = new System.Threading.Thread(delegate() { System.Threading.Thread.Sleep(10); fs.Dispose(); });
                t.Start();
                T.Eq("dark", Settings.Get("theme", "x"), "leu na segunda tentativa");
                t.Join();
            }
            finally { Settings.Dir = null; }
        }

        // O arquivo preso por outro programa nas duas tentativas da leitura: a primeira mudança não grava um arquivo só com
        // ela por cima do bom. Quando ele volta a abrir, o que mudou entra por cima do que estava no disco.
        // Recover: com o arquivo preso diz que não leu; solto, carrega o que estava gravado sem perder o que mudou no meio.
        public static void Settings_Recover_LoadsSavedListAfterFailedRead()
        {
            string d = StTemp();
            try
            {
                Settings.SetList("favorites", new List<string> { @"D:\Fotos", @"D:\Docs" });
                string f = Path.Combine(d, "settings.json");
                Settings.Dir = d;   // descarta a memória
                using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    T.Eq(0, Settings.GetList("favorites").Count, "sem ler: lista vazia");
                    T.True(!Settings.Recover(), "ainda preso: não leu");
                    Settings.Set("theme", "dark");
                }
                T.True(Settings.Recover(), "solto: leu");
                T.Eq(2, Settings.GetList("favorites").Count, "a lista gravada voltou");
                T.Eq("dark", Settings.Get("theme", "x"), "a mudança feita sem ler ficou");
                T.True(Settings.Recover(), "já lido: continua verdadeiro");
            }
            finally { Settings.Dir = null; }
        }

        // O programa é marcado como .NET 4.8: a biblioteca do .NET aceita caminhos acima de 260 caracteres. Sem a marca
        // (src\Core\TargetInfo.cs), o vigia de pasta e as configurações recusariam esses caminhos.
        public static void Settings_LongPath_DotNetAcceptsOver260()
        {
            string d = StTemp();
            try
            {
                string deep = d;
                while (deep.Length < 300) deep = Path.Combine(deep, new string('p', 40));
                Directory.CreateDirectory(deep);
                string f = Path.Combine(deep, "a.txt");
                File.WriteAllText(f, "x");
                T.True(f.Length > 260, "o caminho passa de 260: " + f.Length);
                T.Eq("x", File.ReadAllText(f), "lê o arquivo no caminho longo");
                using (var w = new FileSystemWatcher(deep)) { w.EnableRaisingEvents = true; }
            }
            finally { Settings.Dir = null; try { Directory.Delete(d, true); } catch (Exception) { } }
        }

        public static void Settings_ReadLocked_DoesNotWipeFile()
        {
            string d = StTemp();
            try
            {
                Settings.SetList("favorites", new List<string> { @"D:\Fotos" });
                Settings.Set("theme", "dark");
                string f = Path.Combine(d, "settings.json");
                string good = File.ReadAllText(f);
                Settings.Dir = d;   // descarta a memória
                using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    T.Eq("x", Settings.Get("theme", "x"), "sem ler: o padrão");
                    Settings.Set("window", "1,2,3,4");
                    T.Eq("1,2,3,4", Settings.Get("window", "x"), "a mudança fica na memória");
                    Settings.Set("window", "5,6,7,8");
                }
                T.Eq(good, File.ReadAllText(f), "o arquivo bom não foi trocado");
                Settings.Set("pane", @"C:\");
                Settings.Dir = d;
                T.Eq("dark", Settings.Get("theme", "x"), "o que estava no disco ficou");
                T.Eq(1, Settings.GetList("favorites").Count, "os favoritos ficaram");
                T.Eq("5,6,7,8", Settings.Get("window", "x"), "a mudança feita sem ler entrou");
                T.Eq(@"C:\", Settings.Get("pane", "x"), "e a de agora");
            }
            finally { Settings.Dir = null; }
        }

        public static void Log_RotationFails_StillAppends()
        {
            StTemp();
            try
            {
                Log.Info("teste", "semente");
                using (var fs = new FileStream(Log.FilePath, FileMode.Append))
                    fs.Write(new byte[2 * 1024 * 1024 + 10], 0, 2 * 1024 * 1024 + 10);
                using (new FileStream(Log.FilePath + ".old", FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    Log.Info("teste", "com o old trancado");
                }
                string text = File.ReadAllText(Log.FilePath);
                T.True(text.Contains("com o old trancado"), "a linha não se perdeu");
            }
            finally { Settings.Dir = null; }
        }

        public static void Log_Error_IncludesInnerMessages()
        {
            StTemp();
            try
            {
                Log.Error("teste", new Exception("de fora", new InvalidOperationException("causa de dentro")));
                string[] lines = File.ReadAllLines(Log.FilePath);
                T.Eq(1, lines.Length, "uma linha");
                T.True(lines[0].Contains("de fora") && lines[0].Contains("causa de dentro"), lines[0]);
            }
            finally { Settings.Dir = null; }
        }
    }
}
