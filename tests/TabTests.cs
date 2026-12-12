using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static string TabNames(TabList<string> t)
        {
            var parts = new List<string>();
            for (int i = 0; i < t.Count; i++) parts.Add(i == t.Active ? "[" + t[i] + "]" : t[i]);
            return string.Join(" ", parts);
        }

        static TabList<string> TabsOf(string names, int active)
        {
            var t = new TabList<string>();
            t.Reset(names.Split(' '), active);
            return t;
        }

        // ------------------------------------------------------------ título

        public static void Tabs_Title_FolderDriveComputerAndSearch()
        {
            T.Eq("Este Computador", TabRules.Title("", false), "vazio é Este Computador");
            T.Eq("Este Computador", TabRules.Title(null, false), "nulo também");
            T.Eq("C:", TabRules.Title(@"C:\", false), "a raiz mostra a unidade");
            T.Eq("Fotos de viagem", TabRules.Title(@"C:\Dados\Fotos de viagem", false), "o nome da pasta");
            T.Eq("Fotos", TabRules.Title(@"C:\Dados\Fotos\", false), "barra no fim não muda o nome");
            T.Eq("compartilhado", TabRules.Title(@"\\servidor\compartilhado", false), "rede: o compartilhamento");
            T.Eq(DevicePath.RootLabel, TabRules.Title(DevicePath.Root, false), "a lista de aparelhos");
            T.Eq("Busca: Fotos", TabRules.Title(@"C:\Dados\Fotos", true), "resultados de busca");
            T.Eq(@"C:\Dados\Fotos", TabRules.Tip(@"C:\Dados\Fotos"), "a dica é o caminho inteiro");
            T.Eq("Este Computador", TabRules.Tip(""), "a dica de Este Computador");
        }

        // ------------------------------------------------------------ configurações

        public static void Tabs_Encode_RoundTrip()
        {
            var cases = new[]
            {
                new TabInfo { Path = @"C:\Dados\Fotos", Key = SortKey.Modified, Ascending = false, Focus = @"C:\Dados\Fotos\praia.jpg" },
                new TabInfo { Path = "", Key = SortKey.Name, Ascending = true, Focus = null },
                new TabInfo { Path = @"C:\Fotos", Key = SortKey.Modified, Ascending = false, Focus = @"C:\Fotos\a.jpg", View = ViewMode.Large },
                new TabInfo { Path = @"C:\Fotos|x", Key = SortKey.Type, Ascending = true, Focus = null, View = ViewMode.Medium },
                new TabInfo { Path = @"D:\50% de desconto", Key = SortKey.Size, Ascending = true, Focus = @"D:\50% de desconto\a%7Cb.txt" },
                new TabInfo { Path = @"aparelho:\Celular|estranho\DCIM", Key = SortKey.Type, Ascending = false, Focus = "" },
                new TabInfo { Path = @"C:\Ação\Çedilha ñ 日本", Key = SortKey.Name, Ascending = false, Focus = null },
            };
            foreach (TabInfo t in cases)
            {
                string line = TabRules.Encode(t);
                TabInfo back = TabRules.Decode(line);
                T.True(back != null, "lê o que escreveu: " + line);
                T.Eq(t.Path, back.Path, "pasta de " + line);
                T.Eq(t.Key, back.Key, "ordem de " + line);
                T.Eq(t.Ascending, back.Ascending, "sentido de " + line);
                T.Eq(t.Focus, back.Focus, "foco de " + line);
                T.Eq(t.View, back.View, "modo de " + line);
            }
            T.Eq(@"M-|C:\a|C:\a\b.txt", TabRules.Encode(new TabInfo { Path = @"C:\a", Key = SortKey.Modified, Ascending = false, Focus = @"C:\a\b.txt" }), "a forma gravada");
            T.Eq("N+|", TabRules.Encode(new TabInfo()), "Este Computador, sem foco");
            T.Eq(@"N+G|C:\a", TabRules.Encode(new TabInfo { Path = @"C:\a", View = ViewMode.Large }), "ícones grandes: a letra depois do sentido");
            T.Eq(@"S-M|C:\a|C:\a\b", TabRules.Encode(new TabInfo { Path = @"C:\a", Key = SortKey.Size, Ascending = false, Focus = @"C:\a\b", View = ViewMode.Medium }), "ícones médios, com foco");
        }

        public static void Tabs_Decode_RejectsWhatIsNotATab()
        {
            foreach (string bad in new[] { null, "", "N+", "X+|C:\\a", "N*|C:\\a", "N|C:\\a", "N+|a|b|c", "N+|C:\\a%zz", "N+|C:\\a|foco%", "qualquer coisa", "N+X|C:\\a", "N+D|C:\\a", "N+g|C:\\a", "N+GG|C:\\a", "G+|C:\\a" })
                T.True(TabRules.Decode(bad) == null, "não é uma aba: " + (bad ?? "(nulo)"));
            TabInfo t = TabRules.Decode("S+|");
            T.True(t != null && t.Path == "" && t.Focus == null && t.Key == SortKey.Size && t.Ascending, "Este Computador por tamanho");
            T.Eq(ViewMode.Details, t.View, "linha das versões sem miniaturas: detalhes");
            TabInfo g = TabRules.Decode(@"M-G|C:\Fotos");
            T.True(g != null && g.View == ViewMode.Large && g.Key == SortKey.Modified && !g.Ascending && g.Path == @"C:\Fotos", "ícones grandes por data");
            T.Eq(ViewMode.Medium, TabRules.Decode("N+M|").View, "ícones médios em Este Computador (guardado; a lista fica em detalhes)");
            TabInfo copy = g.Clone();
            T.Eq(ViewMode.Large, copy.View, "a cópia leva o modo");
        }

        public static void Tabs_DecodeAll_SkipsBadLinesAndStopsAtMax()
        {
            var saved = new List<string> { @"N+|C:\a", "lixo", @"M-|C:\b", null, @"T+|C:\c", @"N+|C:\d" };
            List<TabInfo> tabs = TabRules.DecodeAll(saved, 3);
            T.Eq(3, tabs.Count, "três no máximo, sem as linhas ruins");
            T.Eq(@"C:\a", tabs[0].Path, "primeira");
            T.Eq(@"C:\b", tabs[1].Path, "segunda");
            T.Eq(@"C:\c", tabs[2].Path, "terceira");
            T.Eq(0, TabRules.DecodeAll(null, 5).Count, "nada salvo");
            T.Eq(0, TabRules.DecodeAll(new List<string> { "x", "y" }, 5).Count, "só linhas ruins");
            List<string> lines = TabRules.EncodeAll(tabs);
            T.Eq(3, lines.Count, "uma linha por aba");
            T.Eq(@"M-|C:\b", lines[1], "a mesma linha de volta");
        }

        public static void Tabs_ParseActive_ClampsToList()
        {
            T.Eq(2, TabRules.ParseActive("2", 3), "dentro da lista");
            T.Eq(0, TabRules.ParseActive("3", 3), "fora: a primeira");
            T.Eq(0, TabRules.ParseActive("-1", 3), "negativo: a primeira");
            T.Eq(0, TabRules.ParseActive("", 3), "vazio");
            T.Eq(0, TabRules.ParseActive(null, 3), "nulo");
            T.Eq(0, TabRules.ParseActive("dois", 3), "texto");
            T.Eq(0, TabRules.ParseActive("0", 0), "lista vazia");
        }

        // As abas passam pelas configurações de verdade (settings.json) e voltam iguais, com a da frente.
        public static void Tabs_Settings_SaveAndRestore()
        {
            string d = StTemp();
            try
            {
                var tabs = new List<TabInfo>
                {
                    new TabInfo { Path = @"C:\Dados", Key = SortKey.Name, Ascending = true, Focus = @"C:\Dados\a.txt" },
                    new TabInfo { Path = "", Key = SortKey.Name, Ascending = true },
                    new TabInfo { Path = @"D:\Fotos de viagem\2024 | praia", Key = SortKey.Modified, Ascending = false },
                };
                Settings.SetList("leftTabs", TabRules.EncodeAll(tabs));
                Settings.Set("leftTab", "2");
                Settings.Dir = d;   // descarta a memória: o que vier, vem do disco
                List<TabInfo> back = TabRules.DecodeAll(Settings.GetList("leftTabs"), Tuning.TabsMax);
                T.Eq(3, back.Count, "as três voltaram");
                T.Eq(@"C:\Dados\a.txt", back[0].Focus, "foco da primeira");
                T.Eq("", back[1].Path, "Este Computador");
                T.Eq(@"D:\Fotos de viagem\2024 | praia", back[2].Path, "caminho com barra vertical");
                T.Eq(SortKey.Modified, back[2].Key, "ordem da terceira");
                T.True(!back[2].Ascending, "decrescente");
                T.Eq(2, TabRules.ParseActive(Settings.Get("leftTab", ""), back.Count), "a da frente");
                T.Eq(0, TabRules.DecodeAll(Settings.GetList("rightTabs"), Tuning.TabsMax).Count, "o outro lado nunca foi gravado");
            }
            finally { Settings.Dir = null; }
        }

        // A aba salva aponta para uma pasta que sumiu: vale a pasta acima que existir; sem nenhuma, Este Computador.
        public static void Tabs_Restore_MissingFolderFallsBack()
        {
            string root = T.TempDir();
            string deep = Path.Combine(root, "a", "b", "c");
            Directory.CreateDirectory(Path.Combine(root, "a"));
            TabInfo saved = TabRules.Decode(TabRules.Encode(new TabInfo { Path = deep }));
            T.Eq(Path.Combine(root, "a"), PathUtil.NearestExisting(FsLocation.Instance, saved.Path), "sobe até a pasta que existe");
            string gone = null;
            for (char c = 'Z'; c >= 'D' && gone == null; c--)
                if (c != 'G' && !Directory.Exists(c + @":\")) gone = c + @":\pasta\que\sumiu";
            if (gone != null) T.Eq("", PathUtil.NearestExisting(FsLocation.Instance, gone), "unidade que não existe: Este Computador");
        }

        public static void Tabs_CheckNew_RefusesAtMax()
        {
            T.True(TabRules.CheckNew(1) == null, "uma aba: pode abrir outra");
            T.True(TabRules.CheckNew(Tuning.TabsMax - 1) == null, "a última vaga");
            T.Eq(TabRules.TextTooMany, TabRules.CheckNew(Tuning.TabsMax), "no limite, recusa e diz por quê");
            T.True(TabRules.TextTooMany.Contains(Tuning.TabsMax.ToString()), "a mensagem diz o limite");
        }

        // ------------------------------------------------------------ a lista de abas

        public static void Tabs_List_NewTabGoesAfterActiveAndComesToFront()
        {
            var t = new TabList<string>();
            T.True(t.Current == null && t.Active == -1 && !t.CanClose, "vazia");
            t.Insert("a", 0, false);
            T.Eq("[a]", TabNames(t), "a primeira é sempre a da frente");
            t.InsertAfterActive("b");
            t.InsertAfterActive("c");
            T.Eq("a b [c]", TabNames(t), "cada nova depois da da frente");
            t.Select(0);
            t.InsertAfterActive("d");
            T.Eq("a [d] b c", TabNames(t), "no meio da faixa, logo depois da da frente");
            T.Eq(4, t.Insert("e", 99, false), "lugar fora da faixa: no fim");
            T.Eq("a [d] b c e", TabNames(t), "sem ativar, a da frente continua");
            t.Insert("f", 0, false);
            T.Eq("f a [d] b c e", TabNames(t), "entrando antes da da frente, ela continua sendo a mesma aba");
            T.Throws<ArgumentNullException>(delegate { t.Insert(null, 0, true); }, "aba nula");
        }

        public static void Tabs_List_CloseActiveShowsNextOrPrevious()
        {
            TabList<string> t = TabsOf("a b c d", 1);
            T.Eq("b", t.Close(1), "devolve a fechada");
            T.Eq("a [c] d", TabNames(t), "a seguinte toma o lugar");
            t.Select(2);
            T.Eq("d", t.Close(2), "a última da faixa");
            T.Eq("a [c]", TabNames(t), "fechando a última da faixa, vale a anterior");
        }

        public static void Tabs_List_CloseOtherKeepsActive()
        {
            TabList<string> t = TabsOf("a b c d", 2);
            t.Close(0);
            T.Eq("b [c] d", TabNames(t), "fechar antes da da frente não troca a da frente");
            t.Close(2);
            T.Eq("b [c]", TabNames(t), "fechar depois também não");
            T.True(t.Close(5) == null && t.Close(-1) == null, "aba que não existe");
            T.Eq("b [c]", TabNames(t), "nada mudou");
        }

        public static void Tabs_List_LastTabNeverCloses()
        {
            TabList<string> t = TabsOf("a b", 0);
            T.True(t.CanClose, "duas: pode fechar");
            T.Eq("a", t.Close(0), "fecha uma");
            T.True(!t.CanClose, "uma só: não fecha");
            T.True(t.Close(0) == null, "Ctrl+W na única aba não faz nada");
            T.Eq("[b]", TabNames(t), "o painel não fica vazio");
        }

        public static void Tabs_List_CloseOthers()
        {
            TabList<string> t = TabsOf("a b c d", 0);
            List<string> closed = t.CloseOthers(2);
            T.Eq("a b d", string.Join(" ", closed), "as fechadas, na ordem da faixa");
            T.Eq("[c]", TabNames(t), "a que ficou vem para a frente");
            T.Eq(0, t.CloseOthers(0).Count, "com uma só, nada a fechar");
            T.Eq(0, t.CloseOthers(7).Count, "aba que não existe");
            T.Eq("[c]", TabNames(t), "nada mudou");
        }

        public static void Tabs_List_MoveKeepsTheSameTabInFront()
        {
            TabList<string> t = TabsOf("a b c d", 1);
            T.True(t.Move(1, 3), "a da frente vai para o fim");
            T.Eq("a c d [b]", TabNames(t), "continua na frente, noutro lugar");
            T.True(t.Move(0, 2), "outra aba passa por cima");
            T.Eq("c d a [b]", TabNames(t), "a da frente não muda");
            T.True(t.Move(3, 0), "de volta ao começo");
            T.Eq("[b] c d a", TabNames(t), "no começo");
            T.True(t.Move(2, 0), "uma de trás passa para antes da da frente");
            T.Eq("d [b] c a", TabNames(t), "a da frente é a mesma aba");
            T.True(!t.Move(1, 1) && !t.Move(-1, 2) && !t.Move(0, 4), "movimentos que não existem");
            T.Eq("d [b] c a", TabNames(t), "nada mudou");
        }

        public static void Tabs_List_NextAndPreviousWrapAround()
        {
            TabList<string> t = TabsOf("a b c", 2);
            T.Eq(0, t.Neighbor(1), "depois da última vem a primeira");
            T.Eq(1, t.Neighbor(-1), "a anterior");
            t.Select(0);
            T.Eq(2, t.Neighbor(-1), "antes da primeira vem a última");
            T.Eq(1, t.Neighbor(1), "a seguinte");
            TabList<string> one = TabsOf("a", 0);
            T.Eq(0, one.Neighbor(1), "com uma só, ela mesma");
            T.True(!one.Select(one.Neighbor(1)), "e não há troca");
            T.True(!t.Select(9) && !t.Select(-1) && !t.Select(0), "fora da faixa, ou a que já está na frente");
            T.True(t.Select(1), "troca de verdade");
            T.Eq("a [b] c", TabNames(t), "a escolhida");
        }

        public static void Tabs_List_Reset()
        {
            var t = new TabList<string>();
            t.Reset(new[] { "a", "b", "c" }, 1);
            T.Eq("a [b] c", TabNames(t), "as salvas, com a da frente");
            t.Reset(new[] { "x", "y" }, 9);
            T.Eq("[x] y", TabNames(t), "índice fora da lista: a primeira");
            T.Eq(1, t.IndexOf("y"), "IndexOf");
            T.Throws<ArgumentException>(delegate { t.Reset(new string[0], 0); }, "sem abas não pode");
        }

        // ------------------------------------------------------------ abas fechadas

        public static void Tabs_Closed_ReopensLastFirstAtItsPlace()
        {
            var c = new ClosedTabs<string>(10);
            int at;
            T.True(c.Pop(out at) == null && at == -1, "nada fechado");
            c.Push("a", 0);
            c.Push("b", 3);
            T.Eq(2, c.Count, "duas");
            T.Eq("b", c.Pop(out at), "a última fechada volta primeiro");
            T.Eq(3, at, "no lugar em que estava");
            T.Eq("a", c.Pop(out at), "depois a anterior");
            T.Eq(0, at, "no lugar dela");
            T.Eq(0, c.Count, "vazia de novo");
        }

        public static void Tabs_Closed_KeepsAtMostMax()
        {
            var c = new ClosedTabs<string>(3);
            T.True(c.Push("a", 0) == null && c.Push("b", 1) == null && c.Push("c", 2) == null, "cabem três");
            T.Eq("a", c.Push("d", 3), "a mais velha sai e é devolvida");
            T.Eq(3, c.Count, "limite");
            int at;
            T.Eq("d", c.Pop(out at), "a mais nova");
            T.Eq("c", c.Pop(out at), "depois c");
            T.Eq("b", c.Pop(out at), "depois b");
            T.True(c.Pop(out at) == null, "a não está mais");
            T.Throws<ArgumentNullException>(delegate { c.Push(null, 0); }, "aba nula");
        }

        // Fechar e reabrir pela lista e pela pilha juntas: a aba volta para o lugar de antes e fica na frente.
        public static void Tabs_CloseThenReopen_RestoresPlace()
        {
            TabList<string> t = TabsOf("a b c d", 3);
            var closed = new ClosedTabs<string>(Tuning.TabsClosedMax);
            closed.Push(t.Close(1), 1);
            T.Eq("a c [d]", TabNames(t), "b fechada");
            closed.Push(t.Close(0), 0);
            T.Eq("c [d]", TabNames(t), "a fechada");
            int at;
            string back = closed.Pop(out at);
            t.Insert(back, at, true);
            T.Eq("[a] c d", TabNames(t), "a volta ao começo");
            back = closed.Pop(out at);
            t.Insert(back, at, true);
            T.Eq("a [b] c d", TabNames(t), "b volta ao segundo lugar");
            // fechou outras e a faixa encolheu: o lugar guardado passa do fim
            closed.Push("z", 7);
            t.Insert(closed.Pop(out at), at, true);
            T.Eq("a b c d [z]", TabNames(t), "lugar além do fim: no fim");
        }

        // ------------------------------------------------------------ a faixa

        public static void Tabs_Width_SharesSpaceBetweenMinAndMax()
        {
            T.Eq(200, TabRules.TabWidth(2, 1000, 96, 200), "sobrando espaço, a largura máxima");
            T.Eq(125, TabRules.TabWidth(8, 1000, 96, 200), "dividem o espaço por igual");
            T.Eq(96, TabRules.TabWidth(20, 1000, 96, 200), "abas demais: a mínima (a faixa rola)");
            T.Eq(200, TabRules.TabWidth(0, 1000, 96, 200), "sem abas");
            T.Eq(96, TabRules.TabWidth(3, 0, 96, 200), "sem espaço");
            T.Eq(1, TabRules.TabWidth(5, 3, 0, 0), "mínimo nunca abaixo de 1");
        }

        public static void Tabs_Scroll_KeepsActiveInView()
        {
            // 10 abas de 100 em 400 de espaço: até 600 escondidos
            T.Eq(0, TabRules.Scroll(10, 100, 400, 0, 0), "a primeira já aparece");
            T.Eq(0, TabRules.Scroll(10, 100, 400, 3, 0), "a quarta cabe sem rolar");
            T.Eq(100, TabRules.Scroll(10, 100, 400, 4, 0), "a quinta: rola o mínimo para ela entrar");
            T.Eq(600, TabRules.Scroll(10, 100, 400, 9, 0), "a última: o fim da faixa");
            T.Eq(200, TabRules.Scroll(10, 100, 400, 2, 600), "voltando: a aba encosta na esquerda");
            T.Eq(300, TabRules.Scroll(10, 100, 400, 5, 300), "já à vista: não mexe");
            T.Eq(600, TabRules.Scroll(10, 100, 400, 9, 5000), "rolagem além do fim é aparada");
            T.Eq(0, TabRules.Scroll(10, 100, 400, 1, -50), "nem antes do começo");
            T.Eq(0, TabRules.Scroll(3, 100, 400, 2, 250), "tudo cabe: sem rolagem");
            T.Eq(100, TabRules.Scroll(9, 100, 400, -1, 100), "sem aba da frente: fica onde está");
            // uma aba fechou e sobrou espaço vazio no fim: a faixa encosta
            T.Eq(500, TabRules.Scroll(9, 100, 400, 8, 600), "não fica buraco depois da última");
        }

        public static void Tabs_IndexAt_FindsTabUnderCursor()
        {
            T.Eq(0, TabRules.IndexAt(0, 0, 100, 4), "começo da primeira");
            T.Eq(0, TabRules.IndexAt(99, 0, 100, 4), "fim da primeira");
            T.Eq(1, TabRules.IndexAt(100, 0, 100, 4), "começo da segunda");
            T.Eq(3, TabRules.IndexAt(399, 0, 100, 4), "a última");
            T.Eq(-1, TabRules.IndexAt(400, 0, 100, 4), "depois da última");
            T.Eq(-1, TabRules.IndexAt(-1, 0, 100, 4), "antes da faixa");
            T.Eq(2, TabRules.IndexAt(50, 200, 100, 4), "com a faixa rolada");
            T.Eq(-1, TabRules.IndexAt(50, 0, 0, 4), "largura zero");
            T.Eq(-1, TabRules.IndexAt(50, 0, 100, 0), "sem abas");
        }

        public static void Tabs_DragTarget_SwapsOnlyPastTheMiddle()
        {
            // 5 abas de 100; arrastando a segunda (lugar 1)
            T.Eq(1, TabRules.DragTarget(150, 0, 100, 5, 1), "em cima dela mesma");
            T.Eq(1, TabRules.DragTarget(249, 0, 100, 5, 1), "antes do meio da vizinha: fica");
            T.Eq(2, TabRules.DragTarget(250, 0, 100, 5, 1), "passou do meio da vizinha: troca");
            T.Eq(4, TabRules.DragTarget(900, 0, 100, 5, 1), "além do fim: a última");
            T.Eq(1, TabRules.DragTarget(50, 0, 100, 5, 1), "do meio da anterior para lá: ainda fica");
            T.Eq(0, TabRules.DragTarget(49, 0, 100, 5, 1), "passou do meio da anterior: troca");
            T.Eq(0, TabRules.DragTarget(-500, 0, 100, 5, 1), "antes do começo: a primeira");
            T.Eq(3, TabRules.DragTarget(150, 200, 100, 5, 1), "com a faixa rolada");
            // depois da troca, o mesmo ponto não desfaz a troca (a aba não fica pulando)
            T.Eq(2, TabRules.DragTarget(250, 0, 100, 5, 2), "estável depois de trocar para a direita");
            T.Eq(0, TabRules.DragTarget(49, 0, 100, 5, 0), "estável depois de trocar para a esquerda");
            T.Eq(1, TabRules.DragTarget(250, 0, 0, 5, 1), "largura zero: fica");
            T.Eq(7, TabRules.DragTarget(250, 0, 100, 5, 7), "aba que não existe: fica");
        }

        // Arrastar pela faixa, passo a passo, com a lista: cada troca leva a aba um lugar e ela continua na frente.
        public static void Tabs_Drag_ReordersStepByStep()
        {
            TabList<string> t = TabsOf("a b c d", 0);
            int from = 0;
            for (int x = 50; x <= 390; x += 10)
            {
                int to = TabRules.DragTarget(x, 0, 100, t.Count, from);
                if (to != from && t.Move(from, to)) from = to;
            }
            T.Eq("b c d [a]", TabNames(t), "a primeira foi arrastada até o fim");
            for (int x = 390; x >= 160; x -= 10)
            {
                int to = TabRules.DragTarget(x, 0, 100, t.Count, from);
                if (to != from && t.Move(from, to)) from = to;
            }
            T.Eq("b c [a] d", TabNames(t), "e de volta um lugar");
        }

        public static void Tabs_CrossDropIndex_PlaceInOtherPane()
        {
            // 3 abas de 100 na faixa do outro painel
            T.Eq(0, TabRules.CrossDropIndex(10, 0, 100, 3, true), "antes do meio da primeira: no começo");
            T.Eq(1, TabRules.CrossDropIndex(50, 0, 100, 3, true), "do meio da primeira em diante: depois dela");
            T.Eq(1, TabRules.CrossDropIndex(149, 0, 100, 3, true), "antes do meio da segunda");
            T.Eq(2, TabRules.CrossDropIndex(150, 0, 100, 3, true), "depois da segunda");
            T.Eq(3, TabRules.CrossDropIndex(900, 0, 100, 3, true), "além das abas: no fim");
            T.Eq(0, TabRules.CrossDropIndex(-400, 0, 100, 3, true), "antes da faixa: no começo");
            T.Eq(3, TabRules.CrossDropIndex(60, 200, 100, 3, true), "com a faixa rolada");
            T.Eq(1, TabRules.CrossDropIndex(10, 0, 100, 1, false), "faixa escondida (uma aba só): no fim");
            T.Eq(0, TabRules.CrossDropIndex(10, 0, 0, 0, true), "sem abas");
        }

        public static void Tabs_CheckMoveToOther_LastTabStaysAndLimit()
        {
            T.Eq(TabRules.TextLastTabStays, TabRules.CheckMoveToOther(1, 3), "a única aba não sai do painel");
            T.True(TabRules.CheckMoveToOther(2, 1) == null, "com duas, uma pode ir");
            T.Eq(TabRules.TextTooMany, TabRules.CheckMoveToOther(5, Tuning.TabsMax), "o outro painel está cheio");
            T.True(TabRules.CheckMoveToOther(5, Tuning.TabsMax - 1) == null, "a última vaga do outro");
        }

        public static void Tabs_HoverSwitches_AfterStandingStill()
        {
            T.True(!TabRules.HoverSwitches(2, 0, Tuning.TabHoverSwitchMs - 1), "antes do tempo, não troca");
            T.True(TabRules.HoverSwitches(2, 0, Tuning.TabHoverSwitchMs), "parado o tempo todo, a aba vem para a frente");
            T.True(!TabRules.HoverSwitches(0, 0, 5000), "a que já está na frente não troca");
            T.True(!TabRules.HoverSwitches(-1, 0, 5000), "fora das abas");
            T.Eq(600, Tuning.TabHoverSwitchMs, "o tempo pedido");
        }

        public static void Tabs_CanDropOn_NotOnSearchResults()
        {
            T.True(TabRules.CanDropOn(@"C:\Dados", false, false), "uma pasta");
            T.True(!TabRules.CanDropOn(@"C:\Dados", true, false), "resultados de busca não são uma pasta");
            T.True(!TabRules.CanDropOn(@"C:\Dados", false, true), "a aba ainda está indo para outra pasta");
            T.True(!TabRules.CanDropOn("", false, false), "Este Computador");
            T.True(!TabRules.CanDropOn(null, false, false), "sem pasta");
        }

        // ------------------------------------------------------------ histórico e o que a aba guarda

        public static void Tabs_History_CloneIsIndependent()
        {
            var h = new NavHistory(50);
            h.Go(@"C:\a", null);
            h.Go(@"C:\a\b", @"C:\a\b");
            h.Go(@"C:\a\b\c", @"C:\a\b\x.txt");
            h.Back(null);
            NavHistory copy = h.Clone();
            T.Eq(3, copy.Count, "as mesmas entradas");
            T.Eq(@"C:\a\b", copy.Current, "na mesma posição");
            T.True(copy.CanBack && copy.CanForward, "com o que há para trás e para a frente");
            T.Eq(@"C:\a", copy.Back(null).Path, "a cópia volta");
            T.Eq(@"C:\a\b", copy.CurrentEntry.Focus, "com o foco lembrado");
            T.Eq(@"C:\a\b", h.Current, "o original não andou");
            copy.Go(@"D:\outra", null);
            T.Eq(2, copy.Count, "a cópia segue outro caminho");
            T.Eq(3, h.Count, "o original continua com as três");
            T.Eq(@"C:\a\b\c", h.Forward(null).Path, "e ainda avança");
            // o limite vale na cópia
            var small = new NavHistory(2);
            small.Go(@"C:\1", null);
            small.Go(@"C:\2", null);
            NavHistory c2 = small.Clone();
            c2.Go(@"C:\3", null);
            T.Eq(2, c2.Count, "o limite da cópia é o do original");
            T.Eq(0, new NavHistory(5).Clone().Count, "cópia de um histórico vazio");
        }

        public static void Tabs_Info_CloneIsIndependent()
        {
            var a = new TabInfo { Path = @"C:\a", Key = SortKey.Size, Ascending = false, Focus = @"C:\a\x" };
            TabInfo b = a.Clone();
            b.Path = @"C:\b";
            b.Focus = null;
            b.Key = SortKey.Name;
            b.Ascending = true;
            T.True(a.Path == @"C:\a" && a.Focus == @"C:\a\x" && a.Key == SortKey.Size && !a.Ascending, "o original não muda");
            var d = new TabInfo();
            T.True(d.Path == "" && d.Key == SortKey.Name && d.Ascending && d.Focus == null, "padrão: Este Computador, por nome");
        }
    }
}
