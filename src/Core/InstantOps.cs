using System;
using System.IO;

namespace PathGrid.Core
{
    // Operações que não passam pela fila: terminam na hora e devolvem o diário do que fizeram, para o desfazer.
    public static class InstantOps
    {
        static readonly char[] InvalidChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

        public static Journal Rename(ILocation loc, string path, string newName)
        {
            CheckName(newName);
            string current = path.TrimEnd('\\');
            string target = PathUtil.Combine(PathUtil.Parent(path), newName);
            // Trocar só a caixa das letras do próprio item pode: o "existente" que a consulta encontraria é ele mesmo.
            bool caseOnly = string.Equals(current, target, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(current, target, StringComparison.Ordinal);
            if (!caseOnly && loc.Stat(target) != null) throw new IOException("Já existe um item com esse nome.");
            loc.Rename(path, target);
            var journal = new Journal("renomear " + newName, loc);
            journal.Add(new JournalEntry { Kind = JournalKind.Renamed, From = path, Path = target });
            return journal;
        }

        // Se o nome já existe, a pasta nasce como "nome (2)", "nome (3)", ...
        public static Journal NewFolder(ILocation loc, string dir, string name)
        {
            CheckName(name);
            string final = PathUtil.KeepBothName(name, n => loc.Stat(PathUtil.Combine(dir, n)) != null);
            string path = PathUtil.Combine(dir, final);
            loc.CreateDir(path);
            var journal = new Journal("nova pasta " + final, loc) { NewFolder = true };
            journal.Add(new JournalEntry { Kind = JournalKind.CreatedDir, Path = path });
            return journal;
        }

        // O trabalho termina na hora, sem precisar da fila?
        public static bool IsInstant(JobSpec spec)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            if (spec.Pairs != null || spec.Kind == JobKind.Copy || spec.SourcePaths == null) return false;
            if (spec.Kind == JobKind.Delete) return !spec.Permanent && spec.SourcePaths.Count <= Tuning.InstantDeleteMax;
            // Mover só é renomear quando tudo está no volume do destino, visto pelo mesmo provedor.
            if (spec.Source == null || !ReferenceEquals(spec.Source, spec.Dest)) return false;
            var memo = new SameVolumeMemo(spec.Source);
            foreach (string path in spec.SourcePaths)
                if (!memo.Same(path, spec.DestDir)) return false;
            return true;
        }

        // Além dos caracteres proibidos: "." e "..", nomes que terminam em ponto ou espaço (o Windows corta o fim e o item
        // nasce com outro nome) e os nomes de dispositivo, com ou sem extensão ("NUL", "com1.txt").
        static void CheckName(string name)
        {
            bool bad = string.IsNullOrEmpty(name) || name.IndexOfAny(InvalidChars) >= 0
                || name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal) || IsDeviceName(name);
            if (bad) throw new ArgumentException("Nome inválido.");
        }

        internal static bool IsDeviceName(string name)
        {
            int dot = name.IndexOf('.');
            string stem = (dot < 0 ? name : name.Substring(0, dot)).TrimEnd(' ').ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL") return true;
            return stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] >= '1' && stem[3] <= '9';
        }
    }
}
