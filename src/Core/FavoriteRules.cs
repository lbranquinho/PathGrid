using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    // Os favoritos (a lista "favorites" das configurações), na ordem em que foram acrescentados. Sem disco e sem
    // interface: quem chama guarda a lista e grava a nova que estas regras devolvem.
    public static class FavoriteRules
    {
        public const string TextAlready = "Esta pasta já está nos favoritos.";
        public const string TextUnread = "As configurações não puderam ser lidas; os favoritos não foram alterados. Tente de novo.";
        public const string TextNoFolder = "Abra uma pasta para adicioná-la aos favoritos.";

        // A forma guardada: raiz de unidade com a barra ("D:\"), o resto sem a barra do fim.
        public static string Normalize(string path)
        {
            string p = (path ?? "").Trim();
            if (p.Length >= 2 && p[1] == ':' && p.TrimEnd('\\').Length == 2) return p.Substring(0, 2) + "\\";
            return p.TrimEnd('\\');
        }

        static bool Same(string a, string b)
        {
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        public static bool Contains(IList<string> favorites, string path)
        {
            if (favorites == null || Normalize(path).Length == 0) return false;
            foreach (string f in favorites)
                if (Same(f, path)) return true;
            return false;
        }

        // path "" = Este Computador. loading: a pasta do painel ainda abre (pode nem existir). Devolve a lista nova, com a
        // pasta no fim, ou null quando nada muda; message é o texto da barra de estado.
        public static List<string> Add(IList<string> favorites, string path, bool loading, out string message)
        {
            string p = Normalize(path);
            if (p.Length == 0) { message = TextNoFolder; return null; }
            if (loading) { message = CommandRules.TextFolderLoading; return null; }
            if (Contains(favorites, p)) { message = TextAlready; return null; }
            var next = favorites == null ? new List<string>() : new List<string>(favorites);
            next.Add(p);
            message = "Adicionada aos favoritos: " + Label(p);
            return next;
        }

        // Devolve a lista sem a pasta, ou null (e message null) se ela não estava lá.
        public static List<string> Remove(IList<string> favorites, string path, out string message)
        {
            message = null;
            if (!Contains(favorites, path)) return null;
            var next = new List<string>();
            string removed = null;
            foreach (string f in favorites)
            {
                if (!Same(f, path)) next.Add(f);
                else if (removed == null) removed = f;
            }
            message = "Removida dos favoritos: " + Label(removed);
            return next;
        }

        // A lista lida do arquivo: sem vazios nem repetidos, na ordem.
        public static List<string> Clean(IList<string> saved)
        {
            var clean = new List<string>();
            if (saved == null) return clean;
            foreach (string f in saved)
            {
                string p = Normalize(f);
                if (p.Length > 0 && !Contains(clean, p)) clean.Add(p);
            }
            return clean;
        }

        // O nome da pasta; uma raiz mostra o próprio caminho.
        public static string Label(string path)
        {
            string p = Normalize(path);
            string name = PathUtil.Name(p);
            return name.Length > 0 ? name : p;
        }

        // Os textos do menu, um por favorito: nomes repetidos levam a pasta de cima entre parênteses.
        public static IList<string> MenuLabels(IList<string> favorites)
        {
            var labels = new List<string>();
            if (favorites == null) return labels;
            var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in favorites)
            {
                string l = Label(f);
                int n;
                count.TryGetValue(l, out n);
                count[l] = n + 1;
            }
            foreach (string f in favorites)
            {
                string l = Label(f);
                string parent = PathUtil.Parent(Normalize(f));
                labels.Add(count[l] > 1 && parent.Length > 0 ? l + " (" + parent + ")" : l);
            }
            return labels;
        }
    }
}
