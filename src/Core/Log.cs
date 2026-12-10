using System;
using System.IO;
using System.Text;

namespace PathGrid.Core
{
    // Registro de atividades. Nunca lança: uma cópia não pode falhar porque o registro não pôde ser gravado.
    public static class Log
    {
        static readonly object Sync = new object();

        public static string FilePath
        {
            get { return Path.Combine(Settings.Dir, "logs", "pathgrid.log"); }
        }

        public static void JobDone(Job j)
        {
            try
            {
                if (j == null) return;
                JobProgress p = j.Snapshot();
                Write(Join(j.Title, p.State.ToString(),
                    "copiados " + Format.Count(p.Copied),
                    "iguais " + Format.Count(p.Identical),
                    "conflitos " + Format.Count(p.Conflicts),
                    "erros " + Format.Count(p.Errors),
                    "atalhos pulados " + Format.Count(p.SkippedLinks),
                    Format.Speed(p.SpeedAvg),
                    Format.Eta(p.ElapsedSeconds).TrimStart('~')));
                foreach (string temp in p.TempsLeft) Write(Join(j.Title, "temporário que não pôde ser apagado: " + temp));
            }
            catch (Exception) { }
        }

        public static void Info(string area, string msg)
        {
            Write(Join(area, msg));
        }

        public static void Error(string area, Exception ex)
        {
            string text = Describe(ex);
            Write(Join(area, "ERRO", text));
        }

        static string Describe(Exception ex)
        {
            if (ex == null) return "(sem detalhe)";
            var sb = new StringBuilder(ex.GetType().FullName + ": " + ex.Message);
            for (Exception inner = ex.InnerException; inner != null; inner = inner.InnerException)
                sb.Append(" <- ").Append(inner.GetType().FullName).Append(": ").Append(inner.Message);
            return sb.Append(' ').Append(ex.StackTrace).ToString();
        }

        static string Join(params string[] parts)
        {
            for (int i = 0; i < parts.Length; i++)
                parts[i] = (parts[i] ?? "").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
            return string.Join(" | ", parts);
        }

        static void Write(string line)
        {
            try
            {
                string file = FilePath;
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | ";
                lock (Sync)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > Tuning.LogMaxBytes)
                    {
                        try
                        {
                            string old = file + ".old";
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(file, old);
                        }
                        catch (Exception) { }   // .old em uso: segue anexando ao arquivo atual
                    }
                    File.AppendAllText(file, stamp + line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch (Exception) { }
        }
    }
}
