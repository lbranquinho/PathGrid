using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static Item MdItem(string name, bool dir, long size, int day, ItemFlags extra)
        {
            return new Item
            {
                Name = name, Path = @"C:\t\" + name, Size = size,
                ModifiedUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day),
                Flags = (dir ? ItemFlags.Directory : ItemFlags.None) | extra
            };
        }

        static Item MdFile(string name) { return MdItem(name, false, 0, 0, ItemFlags.None); }

        static string MdNames(ListModel m)
        {
            var parts = new List<string>();
            for (int i = 0; i < m.Count; i++) parts.Add(m[i].Name);
            return string.Join(",", parts);
        }

        static ListModel MdModel(params Item[] items)
        {
            var m = new ListModel();
            m.SetItems(items);
            m.Apply();
            return m;
        }

        public static void Model_DirsFirst_NaturalOrder()
        {
            ListModel m = MdModel(MdFile("b"), MdFile("a10.txt"), MdFile("a2.txt"), MdItem("z", true, 0, 0, ItemFlags.None));
            T.Eq("z,a2.txt,a10.txt,b", MdNames(m), "crescente");
            m.Ascending = false;
            m.Apply();
            T.Eq("z,b,a10.txt,a2.txt", MdNames(m), "decrescente: pasta ainda primeiro");
        }

        // "Este Computador": a ordem é a de Roots.List, qualquer que seja a chave; filtro e ocultos continuam valendo.
        public static void Model_KeepOrder_KeepsInsertionOrder()
        {
            var m = new ListModel { KeepOrder = true, Key = SortKey.Name };
            m.SetItems(new[] { MdItem("Downloads", true, 0, 0, ItemFlags.None), MdFile("b"),
                MdItem("Área", true, 0, 0, ItemFlags.None), MdItem("oculta", true, 0, 0, ItemFlags.Hidden) });
            m.Apply();
            T.Eq("Downloads,b,Área", MdNames(m), "ordem de chegada, sem ocultos");
            m.Filter = "a";
            m.Apply();
            T.Eq("Downloads,Área", MdNames(m), "filtro sem acento mantém a ordem");
            m.KeepOrder = false;
            m.Filter = null;
            m.Apply();
            T.Eq("Área,Downloads,b", MdNames(m), "sem KeepOrder volta a ordenar");
        }

        public static void Model_SortBySize_Descending_DirsStillFirst()
        {
            ListModel m = MdModel(MdItem("p", false, 10, 0, ItemFlags.None), MdItem("g", false, 500, 0, ItemFlags.None),
                MdItem("m", false, 100, 0, ItemFlags.None), MdItem("d", true, 0, 0, ItemFlags.None));
            m.Key = SortKey.Size;
            m.Ascending = false;
            m.Apply();
            T.Eq("d,g,m,p", MdNames(m), "tamanho decrescente");
            m.Ascending = true;
            m.Apply();
            T.Eq("d,p,m,g", MdNames(m), "tamanho crescente");
            m.Key = SortKey.Modified;
            m.SetItems(new[] { MdItem("a", false, 0, 5, ItemFlags.None), MdItem("b", false, 0, 1, ItemFlags.None), MdItem("c", false, 0, 3, ItemFlags.None) });
            m.Apply();
            T.Eq("b,c,a", MdNames(m), "por data");
        }

        public static void Model_SortByType_ThenName()
        {
            ListModel m = MdModel(MdFile("b.TXT"), MdFile("a.txt"), MdFile("c.doc"), MdFile("sem"), MdFile("a10.doc"), MdFile("a2.doc"));
            m.Key = SortKey.Type;
            m.Apply();
            T.Eq("sem,a2.doc,a10.doc,c.doc,a.txt,b.TXT", MdNames(m), "extensão sem diferenciar caixa, depois nome");
        }

        public static void Model_Filter_ContainsIgnoreCase_AndAccents()
        {
            ListModel m = MdModel(MdItem("Fotos 2024", true, 0, 0, ItemFlags.None), MdFile("minhaFOTO.jpg"), MdFile("video.mp4"), MdFile("Relatório.docx"));
            m.Filter = "foto";
            m.Apply();
            T.Eq("Fotos 2024,minhaFOTO.jpg", MdNames(m), "foto");
            m.Filter = "relatorio";
            m.Apply();
            T.Eq("Relatório.docx", MdNames(m), "sem acento casa com acento");
            m.Filter = "RELATÓRIO";
            m.Apply();
            T.Eq("Relatório.docx", MdNames(m), "com acento casa com acento");
            m.Filter = "";
            m.Apply();
            T.Eq(4, m.Count, "vazio = sem filtro");
            T.Eq(4, m.Total, "Total");
            m.Filter = "zzz";
            m.Apply();
            T.Eq(0, m.Count, "nada casa");
            T.Eq(4, m.Total, "Total antes do filtro");
        }

        public static void Model_Hidden_ExcludedUnlessShowHidden()
        {
            ListModel m = MdModel(MdFile("a"), MdItem("h", false, 0, 0, ItemFlags.Hidden), MdItem("s", false, 0, 0, ItemFlags.System), MdFile("b"));
            T.Eq("a,b", MdNames(m), "ocultos fora");
            T.Eq(4, m.Total, "Total conta tudo");
            m.ShowHidden = true;
            m.Apply();
            T.Eq("a,b,h,s", MdNames(m), "ocultos dentro");
        }

        public static void Model_Add_ChunksKeepOrder()
        {
            var m = new ListModel();
            m.SetItems(new[] { MdFile("c"), MdFile("a") });
            m.Add(new[] { MdFile("d"), MdFile("b") });
            T.Eq(0, m.Count, "a visão só muda no Apply");
            T.Eq(4, m.Total, "Total já conta");
            m.Apply();
            T.Eq("a,b,c,d", MdNames(m), "ordenado");
            m.Add(new[] { MdFile("aa") });
            m.Apply();
            T.Eq("a,aa,b,c,d", MdNames(m), "mais um bloco");
            m.SetItems(new[] { MdFile("x") });
            m.Apply();
            T.Eq("x", MdNames(m), "SetItems substitui");
        }

        public static void Model_IndexOf_AfterFilter()
        {
            ListModel m = MdModel(MdFile("alfa"), MdFile("beta"), MdFile("Gama"));
            T.Eq(2, m.IndexOf("gama"), "ignora caixa");
            m.Filter = "a";
            m.Apply();
            T.Eq(3, m.Count, "todos têm a");
            m.Filter = "ga";
            m.Apply();
            T.Eq(0, m.IndexOf("GAMA"), "agora é o primeiro");
            T.Eq(-1, m.IndexOf("alfa"), "fora da visão");
            T.Eq(-1, m.IndexOf(null), "null");
        }

        public static void Model_100k_Apply_Under300ms()
        {
            var rnd = new Random(42);
            var items = new List<Item>(100000);
            for (int i = 0; i < 100000; i++)
            {
                string name = (i % 50 == 0 ? "Pasta " : "Arquivo ") + rnd.Next(1000000) + (i % 50 == 0 ? "" : ".ext" + rnd.Next(20));
                items.Add(MdItem(name, i % 50 == 0, rnd.Next(), rnd.Next(1000), i % 97 == 0 ? ItemFlags.Hidden : ItemFlags.None));
            }
            var m = new ListModel();
            m.SetItems(items);
            m.Apply();   // aquece o JIT
            foreach (SortKey k in new[] { SortKey.Name, SortKey.Size, SortKey.Modified, SortKey.Type })
            {
                m.Key = k;
                long best = Best3(m, items);
                Console.WriteLine("  Apply 100k " + k + ": " + best + " ms");
                T.True(best < 300, "Apply por " + k + " levou " + best + " ms");
            }
            m.Key = SortKey.Name;
            m.Filter = "arquivo 5";
            long filtered = Best3(m, items);
            Console.WriteLine("  Apply 100k com filtro: " + filtered + " ms (" + m.Count + " itens)");
            T.True(m.Count > 0 && m.Count < 100000, "o filtro filtrou");
            T.True(filtered < 300, "Apply com filtro levou " + filtered + " ms");

            // o que fica na thread da interface durante a listagem: intercalar o último bloco já ordenado
            m.Filter = null;
            long merge = long.MaxValue;
            for (int r = 0; r < 3; r++)
            {
                m.Replace(ListModel.Prepare(items.GetRange(0, 90000), SortKey.Name, true, false));
                ListModel.Prepared last = ListModel.Prepare(items.GetRange(90000, 10000), SortKey.Name, true, false);
                var sw = Stopwatch.StartNew();
                m.Merge(last);
                merge = Math.Min(merge, sw.ElapsedMilliseconds);
            }
            Console.WriteLine("  Merge 10k em 90k: " + merge + " ms");
            var prep = Stopwatch.StartNew();
            ListModel.Prepare(items, SortKey.Name, true, false);
            Console.WriteLine("  Prepare 100k (thread da listagem): " + prep.ElapsedMilliseconds + " ms");
            T.Eq(100000, m.Total, "intercalado");
            T.True(merge < 50, "Merge levou " + merge + " ms");
        }

        // O melhor de três: um tropeço do coletor de lixo ou do sistema não reprova a meta. Mede a ordenação inteira
        // (o clique no cabeçalho): a ordem guardada é a oposta da pedida.
        static long Best3(ListModel m, List<Item> items)
        {
            long best = long.MaxValue;
            for (int r = 0; r < 3; r++)
            {
                bool asc = m.Ascending;
                m.Ascending = !asc;
                m.SetItems(items);
                m.Ascending = asc;
                var sw = Stopwatch.StartNew();
                m.Apply();
                sw.Stop();
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            return best;
        }

        public static void Roots_ContainsSystemDrive_WithSpace()
        {
            StTemp();   // os favoritos vêm das configurações: nunca as reais
            IList<RootEntry> roots;
            try { roots = Roots.List(); }
            finally { Settings.Dir = null; }
            RootEntry c = roots.FirstOrDefault(r => r.Kind == RootKind.Fixed && string.Equals(r.Path, @"C:\", StringComparison.OrdinalIgnoreCase));
            T.True(c != null, "C:\\ fixo presente");
            T.True(c.Free > 0 && c.Total >= c.Free, "espaço livre");
            T.True(c.Label.EndsWith("(C:)"), "rótulo: " + c.Label);
            int lastUser = -1, firstDrive = int.MaxValue;
            for (int i = 0; i < roots.Count; i++)
            {
                if (roots[i].Kind == RootKind.UserFolder) lastUser = i;
                if (roots[i].Kind == RootKind.Fixed) firstDrive = Math.Min(firstDrive, i);
            }
            T.True(lastUser < firstDrive, "pastas do usuário antes das unidades");
        }

        public static void Model_UnpairedSurrogate_NameDoesNotThrow()
        {
            ListModel m = MdModel(MdFile("a\uD800b"), MdFile("c"), MdFile("Á"));
            T.Eq(3, m.Count, "os três listados");
            T.Eq(3, m.Total, "Total");
            m.Filter = "a\uD800";
            m.Apply();
            T.Eq("a\uD800b", MdNames(m), "filtro com o mesmo caractere solto");
            m.Filter = "b";
            m.Apply();
            T.Eq("a\uD800b", MdNames(m), "filtro comum acha o nome");
        }

        public static void Model_Name_CaseAndAccentInsensitive()
        {
            ListModel m = MdModel(MdFile("beta"), MdFile("Alfa"), MdFile("ÉCLAIR"), MdFile("delta"), MdFile("Zeta"), MdFile("eclat"));
            T.Eq("Alfa,beta,delta,ÉCLAIR,eclat,Zeta", MdNames(m), "caixa e acento ignorados");
        }

        public static void Model_Name_LeadingZeros_AndLongDigitRuns()
        {
            ListModel m = MdModel(MdFile("a10"), MdFile("a1"), MdFile("a01"), MdFile("a2"), MdFile("a001"));
            T.Eq("a001,a01,a1,a2,a10", MdNames(m), "zeros à esquerda: valor igual desempata pelo nome");
            string n39 = "x" + new string('9', 39), n40 = "x1" + new string('0', 39), n40b = "x1" + new string('0', 38) + "1";
            m = MdModel(MdFile(n40b), MdFile(n39), MdFile(n40));
            T.Eq(n39 + "," + n40 + "," + n40b, MdNames(m), "números de 39 e 40 dígitos, sem estouro");
        }

        public static void Model_Name_EqualAfterFolding_StableOrder()
        {
            ListModel m = MdModel(MdFile("a.txt"), MdFile("A.TXT"), MdFile("Á.txt"));
            string first = MdNames(m);
            T.Eq("A.TXT,a.txt,Á.txt", first, "nomes iguais depois de dobrar: pela comparação exata");
            m = MdModel(MdFile("Á.txt"), MdFile("A.TXT"), MdFile("a.txt"));
            T.Eq(first, MdNames(m), "mesma ordem com a entrada embaralhada");
        }

        public static void Model_EqualSizeOrDate_FallsBackToName_AlsoDescending()
        {
            ListModel m = MdModel(MdItem("c", false, 5, 1, ItemFlags.None), MdItem("a", false, 5, 1, ItemFlags.None),
                MdItem("b", false, 5, 1, ItemFlags.None), MdItem("big", false, 9, 2, ItemFlags.None));
            m.Key = SortKey.Size;
            m.Apply();
            T.Eq("a,b,c,big", MdNames(m), "tamanho igual: nome");
            m.Ascending = false;
            m.Apply();
            T.Eq("big,a,b,c", MdNames(m), "decrescente: o nome continua crescente");
            m.Key = SortKey.Modified;
            m.Apply();
            T.Eq("big,a,b,c", MdNames(m), "data igual: nome");
            m.Key = SortKey.Type;
            m.Apply();
            T.Eq("a,b,big,c", MdNames(m), "tipo igual (sem extensão), decrescente: nome crescente");
        }

        public static void Model_SameSet_AnyInputOrder_SameResult()
        {
            var items = new List<Item>();
            string[] names = { "a1", "A01", "a1.TXT", "á1", "b", "B", "a10", "a2", "x", "X.doc", "x.DOC", "10", "9", "09" };
            for (int i = 0; i < names.Length; i++) items.Add(MdItem(names[i], i % 5 == 0, i % 3, i % 2, ItemFlags.None));
            foreach (SortKey k in new[] { SortKey.Name, SortKey.Size, SortKey.Modified, SortKey.Type })
                foreach (bool asc in new[] { true, false })
                {
                    var m = new ListModel { Key = k, Ascending = asc };
                    m.SetItems(items);
                    m.Apply();
                    string expected = MdNames(m);
                    var rnd = new Random(7);
                    for (int r = 0; r < 20; r++)
                    {
                        var shuffled = items.OrderBy(x => rnd.Next()).ToList();
                        m.SetItems(shuffled);
                        m.Apply();
                        T.Eq(expected, MdNames(m), "ordem de entrada " + r + " chave " + k + (asc ? " asc" : " desc"));
                    }
                }
        }

        // Blocos preparados fora da interface e intercalados dão a mesma lista que ordenar tudo de uma vez.
        public static void Model_MergedChunks_EqualFullSort()
        {
            var rnd = new Random(11);
            var items = new List<Item>();
            for (int i = 0; i < 400; i++)
            {
                // nomes repetidos depois de dobrar, tamanhos e datas iguais, pastas no meio: os empates todos
                string name = (rnd.Next(3) == 0 ? "A" : "a") + rnd.Next(40) + (i % 3 == 0 ? "" : rnd.Next(2) == 0 ? ".txt" : ".DOC") + "_" + i;
                items.Add(MdItem(name, i % 7 == 0, rnd.Next(5), rnd.Next(4), i % 11 == 0 ? ItemFlags.Hidden : ItemFlags.None));
            }
            foreach (bool keep in new[] { false, true })
                foreach (SortKey k in new[] { SortKey.Name, SortKey.Size, SortKey.Modified, SortKey.Type })
                    foreach (bool asc in new[] { true, false })
                    {
                        var full = new ListModel { Key = k, Ascending = asc, KeepOrder = keep };
                        full.SetItems(items);
                        full.Apply();
                        string expected = MdNames(full);
                        var m = new ListModel { Key = k, Ascending = asc, KeepOrder = keep };
                        int at = 0, first = 1;
                        while (at < items.Count)
                        {
                            int n = Math.Min(items.Count - at, 1 + rnd.Next(90));
                            ListModel.Prepared p = ListModel.Prepare(items.GetRange(at, n), k, asc, keep);
                            if (first-- > 0) m.Replace(p); else m.Merge(p);
                            at += n;
                        }
                        string what = "chave " + k + (asc ? " asc" : " desc") + (keep ? " keepOrder" : "");
                        T.Eq(expected, MdNames(m), what);
                        T.Eq(items.Count, m.Total, "Total " + what);
                    }
        }

        // O filtro e os ocultos valem na hora de cada bloco; um cabeçalho clicado no meio reordena tudo na entrega seguinte.
        public static void Model_Merge_UsesCurrentFilter_AndStaleStampResorts()
        {
            var m = new ListModel();
            m.Filter = "b";
            m.Merge(ListModel.Prepare(new[] { MdFile("ab"), MdFile("c"), MdItem("bh", false, 0, 0, ItemFlags.Hidden) }, SortKey.Name, true, false));
            T.Eq("ab", MdNames(m), "filtro e oculto na entrega");
            m.Filter = null;
            m.Key = SortKey.Size;
            m.Ascending = false;
            m.Merge(ListModel.Prepare(new[] { MdItem("big", false, 50, 0, ItemFlags.None), MdItem("b2", false, 2, 0, ItemFlags.None) },
                SortKey.Name, true, false));
            T.Eq("big,b2,ab,c", MdNames(m), "bloco com carimbo antigo: ordenado pela ordem de agora");
            m.Merge(ListModel.Prepare(new[] { MdItem("mid", false, 10, 0, ItemFlags.None) }, SortKey.Size, false, false));
            T.Eq("big,mid,b2,ab,c", MdNames(m), "carimbo certo: intercalado");
        }

        public static void Roots_Favorites_BetweenUserFoldersAndDrives()
        {
            StTemp();
            IList<RootEntry> roots;
            try
            {
                Settings.SetList("favorites", new List<string> { @"Q:\offline\Fotos", @"Q:\outro\Trabalho" });
                roots = Roots.List();
            }
            finally { Settings.Dir = null; }
            int fav = -1, lastUser = -1, firstDrive = int.MaxValue;
            for (int i = 0; i < roots.Count; i++)
            {
                if (roots[i].Kind == RootKind.UserFolder) lastUser = i;
                if (roots[i].Kind == RootKind.Fixed) firstDrive = Math.Min(firstDrive, i);
                if (roots[i].Kind == RootKind.Favorite && fav < 0) fav = i;
            }
            T.True(fav > lastUser && fav + 1 < firstDrive, "favoritos entre as pastas do usuário e as unidades");
            T.Eq(@"Q:\offline\Fotos", roots[fav].Path, "caminho");
            T.Eq("Fotos", roots[fav].Label, "rótulo é a última parte");
            T.Eq("Trabalho", roots[fav + 1].Label, "ordem dos favoritos");
            T.Eq(0L, roots[fav].Total, "sem consultar o disco");
        }
    }
}
