using PathGrid.Core;
using System.Collections.Generic;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static List<string> Favs(params string[] paths)
        {
            return new List<string>(paths);
        }

        public static void Fav_Add_AppendsAtEnd_WithoutChangingInput()
        {
            var saved = Favs(@"C:\Fotos", @"D:\Projetos");
            string message;
            List<string> next = FavoriteRules.Add(saved, @"E:\Musica", false, out message);
            T.True(next != null, "lista nova");
            T.Eq(3, next.Count, "tamanho");
            T.Eq(@"C:\Fotos", next[0], "primeiro continua primeiro");
            T.Eq(@"D:\Projetos", next[1], "segundo continua segundo");
            T.Eq(@"E:\Musica", next[2], "nova no fim");
            T.Eq(2, saved.Count, "a lista de entrada não muda");
            T.Eq("Adicionada aos favoritos: Musica", message, "mensagem");
        }

        public static void Fav_Add_AlreadyThere_IgnoresCaseAndTrailingBackslash()
        {
            var saved = Favs(@"C:\Fotos\Viagem");
            string message;
            T.True(FavoriteRules.Add(saved, @"c:\fotos\viagem\", false, out message) == null, "nada muda");
            T.Eq("Esta pasta já está nos favoritos.", message, "mensagem");
            T.True(FavoriteRules.Add(saved, @"C:\Fotos\Viagem", false, out message) == null, "mesmo texto");
            T.Eq(FavoriteRules.TextAlready, message, "mensagem 2");
        }

        public static void Fav_Add_ThisComputer_AsksForAFolder()
        {
            string message;
            T.True(FavoriteRules.Add(Favs(), "", false, out message) == null, "Este Computador");
            T.Eq("Abra uma pasta para adicioná-la aos favoritos.", message, "mensagem");
            T.True(FavoriteRules.Add(Favs(), null, false, out message) == null, "nulo");
            T.Eq(FavoriteRules.TextNoFolder, message, "mensagem nulo");
        }

        // A pasta ainda abrindo pode nem existir: um erro levaria o painel para outro lugar.
        public static void Fav_Add_WhileFolderLoads_Refuses()
        {
            string message;
            T.True(FavoriteRules.Add(Favs(), @"C:\Fotos", true, out message) == null, "carregando");
            T.Eq(CommandRules.TextFolderLoading, message, "mensagem");
        }

        public static void Fav_Add_DriveRoot_SavedWithBackslash()
        {
            string message;
            List<string> next = FavoriteRules.Add(Favs(), "D:", false, out message);
            T.Eq(@"D:\", next[0], "raiz com barra");
            T.Eq(@"Adicionada aos favoritos: D:\", message, "mensagem");
            T.True(FavoriteRules.Add(next, @"d:\", false, out message) == null, "a mesma raiz");
            T.Eq(FavoriteRules.TextAlready, message, "já está");
        }

        public static void Fav_Add_TrailingBackslashDropped()
        {
            string message;
            List<string> next = FavoriteRules.Add(Favs(), @"C:\Fotos\", false, out message);
            T.Eq(@"C:\Fotos", next[0], "sem a barra do fim");
            next = FavoriteRules.Add(Favs(), @"\\servidor\pasta\", false, out message);
            T.Eq(@"\\servidor\pasta", next[0], "rede sem a barra do fim");
        }

        public static void Fav_Remove_KeepsOrderOfTheRest()
        {
            var saved = Favs(@"C:\A", @"C:\B", @"C:\C");
            string message;
            List<string> next = FavoriteRules.Remove(saved, @"c:\b\", out message);
            T.Eq(2, next.Count, "tamanho");
            T.Eq(@"C:\A", next[0], "primeiro");
            T.Eq(@"C:\C", next[1], "terceiro sobe");
            T.Eq(3, saved.Count, "a lista de entrada não muda");
            T.Eq("Removida dos favoritos: B", message, "mensagem");
        }

        public static void Fav_Remove_NotThere_ChangesNothing()
        {
            string message;
            T.True(FavoriteRules.Remove(Favs(@"C:\A"), @"C:\Z", out message) == null, "nada muda");
            T.Eq(null, message, "sem mensagem");
        }

        public static void Fav_Contains()
        {
            var saved = Favs(@"C:\Fotos", @"E:\");
            T.True(FavoriteRules.Contains(saved, @"c:\FOTOS\"), "maiúsculas e barra");
            T.True(FavoriteRules.Contains(saved, "E:"), "raiz sem barra");
            T.True(!FavoriteRules.Contains(saved, @"C:\Fotos\Viagem"), "subpasta não conta");
            T.True(!FavoriteRules.Contains(saved, ""), "Este Computador");
        }

        public static void Fav_Label()
        {
            T.Eq("Viagem", FavoriteRules.Label(@"C:\Fotos\Viagem"), "nome da pasta");
            T.Eq(@"C:\", FavoriteRules.Label(@"C:\"), "raiz");
            T.Eq("pasta", FavoriteRules.Label(@"\\servidor\pasta"), "rede");
        }

        // Duas pastas com o mesmo nome: o menu mostra de onde cada uma é.
        public static void Fav_MenuLabels_RepeatedNamesShowTheParent()
        {
            IList<string> labels = FavoriteRules.MenuLabels(Favs(@"C:\Fotos", @"D:\Backup\Fotos", @"C:\Projetos", @"E:\"));
            T.Eq(4, labels.Count, "um por favorito");
            T.Eq(@"Fotos (C:\)", labels[0], "primeira Fotos");
            T.Eq(@"Fotos (D:\Backup)", labels[1], "segunda Fotos");
            T.Eq("Projetos", labels[2], "nome único");
            T.Eq(@"E:\", labels[3], "raiz");
        }

        // O arquivo de configurações pode ter sido editado à mão.
        public static void Fav_Clean_DropsEmptyAndRepeated_KeepsOrder()
        {
            List<string> clean = FavoriteRules.Clean(Favs(@"C:\B", "", null, @"c:\b\", @"C:\A", "  ", @"C:\A"));
            T.Eq(2, clean.Count, "tamanho");
            T.Eq(@"C:\B", clean[0], "ordem");
            T.Eq(@"C:\A", clean[1], "ordem 2");
            T.Eq(0, FavoriteRules.Clean(null).Count, "nulo");
        }
    }
}
