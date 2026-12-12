using System;

namespace PathGrid.Core
{
    public static class PathUtil
    {
        const string LongPrefix = @"\\?\";

        // Convenção antiga, mantida para reconhecer trabalhos de compatibilidade e testes do provedor em memória.
        public static string ShortTemp(string finalPath)
        {
            return Combine(Parent(finalPath), "~pg" + ShortId(finalPath) + ".tmp");
        }

        // Convenção antiga. O gravador de disco usa UniqueTemp e nunca abre este nome determinístico.
        public static string TempFor(string finalPath)
        {
            if (Name(finalPath).Length + Tuning.TempSuffix.Length <= 255) return finalPath + Tuning.TempSuffix;
            return ShortTemp(finalPath);
        }

        // Nome exclusivo para o gravador de disco. CREATE_NEW garante que até uma colisão de GUID não trunque um arquivo.
        internal static string UniqueTemp(string finalPath, string id)
        {
            string suffix = ".~pg-" + id + ".tmp";
            string name = Name(finalPath);
            if (name.Length + suffix.Length <= 255) return finalPath + suffix;
            return Combine(Parent(finalPath), "~pg-" + id + ".tmp");
        }

        // Só reconhece o formato aleatório atual. Nomes determinísticos antigos podem pertencer ao usuário e ficam visíveis.
        public static bool IsTempName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            int marker = name.LastIndexOf(".~pg-", StringComparison.OrdinalIgnoreCase);
            if (marker >= 0 && name.Length - marker == 41 && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                bool hex = true;
                for (int i = marker + 5; i < marker + 37; i++) if (!Uri.IsHexDigit(name[i])) { hex = false; break; }
                if (hex) return true;
            }
            if (name.Length == 40 && name.StartsWith("~pg-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                bool hex = true;
                for (int i = 4; i < 36; i++) if (!Uri.IsHexDigit(name[i])) { hex = false; break; }
                if (hex) return true;
            }
            return false;
        }

        static string ShortId(string finalPath)
        {
            uint id = unchecked((uint)XxHash64.Of(System.Text.Encoding.Unicode.GetBytes(Name(finalPath).ToUpperInvariant())));
            return id.ToString("X8");
        }

        // Nome com que o arquivo antigo fica de lado quando um mover no mesmo volume o substitui: "nome.~pg.old" (n = 1),
        // "nome.~pg2.old", ... Nenhum gravador abre um nome assim, então
        // um antigo que ficou na pasta não é sobrescrito pela cópia seguinte do mesmo nome; e a lista não o esconde.
        public static string Aside(string finalPath, int n)
        {
            return Numbered(finalPath + Tuning.AsideSuffix, n);
        }

        // O mesmo com um nome curto na mesma pasta ("~pgXXXXXXXX.old"), para quando o caminho com o sufixo não cabe na
        // Lixeira. Difere do nome curto do temporário de cópia (ShortTemp) pela extensão.
        public static string ShortAside(string finalPath, int n)
        {
            return Numbered(Combine(Parent(finalPath), "~pg" + ShortId(finalPath) + Tuning.AsideSuffix.Substring(Tuning.AsideSuffix.LastIndexOf('.'))), n);
        }

        // true quando candidate é um dos nomes de Aside ou ShortAside de finalPath (o item que a Lixeira guardou com o
        // nome posto de lado volta com o nome de verdade).
        public static bool IsAsideOf(string candidate, string finalPath)
        {
            if (candidate == null || finalPath == null) return false;
            return IsNumbered(candidate, Aside(finalPath, 1)) || IsNumbered(candidate, ShortAside(finalPath, 1));
        }

        // n = 1: o próprio nome; depois, o número antes da extensão ("a.~pg.old" vira "a.~pg2.old").
        static string Numbered(string path, int n)
        {
            if (n <= 1) return path;
            int dot = path.LastIndexOf('.');
            return path.Substring(0, dot) + n + path.Substring(dot);
        }

        static bool IsNumbered(string candidate, string basePath)
        {
            int dot = basePath.LastIndexOf('.');
            string head = basePath.Substring(0, dot), ext = basePath.Substring(dot);
            if (candidate.Length < basePath.Length || !candidate.StartsWith(head, StringComparison.OrdinalIgnoreCase)
                || !candidate.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = head.Length; i < candidate.Length - ext.Length; i++)
                if (candidate[i] < '0' || candidate[i] > '9') return false;
            return true;
        }

        static bool IsDriveRoot(string p)
        {
            return p.Length >= 2 && p[1] == ':' && (p.Length == 2 || (p.Length == 3 && p[2] == '\\'));
        }

        // \\srv\share (sem nada depois) é raiz.
        static bool IsUncRoot(string p)
        {
            if (!p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith(LongPrefix, StringComparison.Ordinal)) return false;
            string[] parts = p.TrimEnd('\\').Substring(2).Split('\\');
            return parts.Length <= 2;
        }

        public static string Combine(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir)) return name;
            return dir.TrimEnd('\\') + "\\" + name;
        }

        public static string Parent(string path)
        {
            if (string.IsNullOrEmpty(path) || IsDriveRoot(path) || IsUncRoot(path)) return "";
            string p = path.TrimEnd('\\');
            int i = p.LastIndexOf('\\');
            if (i < 0) return "";
            string parent = p.Substring(0, i);
            if (parent.Length == 2 && parent[1] == ':') parent += "\\";
            return parent;
        }

        public static string Name(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (IsDriveRoot(path)) return path;
            string p = path.TrimEnd('\\');
            return p.Substring(p.LastIndexOf('\\') + 1);
        }

        // "X:\..." (ou "X:/..."): o caminho de uma letra de unidade. UNC, "\\?\", relativo e "C:a" não são.
        public static bool IsDriveLetterPath(string path)
        {
            return path != null && path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/') &&
                char.IsLetter(path[0]);
        }

        // Um caminho cru (alvo de atalho) normalizado ("..", ".", "/"), ou null se não é de letra de unidade ou não
        // normaliza. Relativo seria resolvido contra a pasta atual do processo: recusado antes.
        public static string LocalDrivePath(string raw)
        {
            if (!IsDriveLetterPath(raw)) return null;
            string full;
            try { full = System.IO.Path.GetFullPath(raw); }
            catch (Exception) { return null; }
            return IsDriveLetterPath(full) && full[2] == '\\' ? full : null;
        }

        public static string Long(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith(LongPrefix, StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return LongPrefix + "UNC\\" + path.Substring(2);
            return LongPrefix + path;
        }

        public static bool IsSameOrInside(string path, string dir)
        {
            if (path == null || dir == null) return false;
            string a = path.TrimEnd('\\'), d = dir.TrimEnd('\\');
            if (string.Equals(a, d, StringComparison.OrdinalIgnoreCase)) return true;
            return a.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // ".gitignore" não tem extensão; "a." também não.
        public static void SplitExt(string name, out string stem, out string ext)
        {
            int i = name.LastIndexOf('.');
            if (i <= 0 || i == name.Length - 1) { stem = name; ext = ""; return; }
            stem = name.Substring(0, i);
            ext = name.Substring(i);
        }

        public static string KeepBothName(string name, Func<string, bool> exists)
        {
            if (!exists(name)) return name;
            string stem, ext;
            SplitExt(name, out stem, out ext);
            for (int n = 2; ; n++)
            {
                string candidate = stem + " (" + n + ")" + ext;
                if (!exists(candidate)) return candidate;
            }
        }

        public static string NearestExisting(ILocation loc, string path)
        {
            string p = path;
            while (!string.IsNullOrEmpty(p))
            {
                try { if (loc.Stat(p) != null) return p; }
                catch (System.IO.IOException) { }   // unidade fora do ar: continua subindo
                p = Parent(p);
            }
            return "";
        }
    }
}
