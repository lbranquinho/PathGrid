using PathGrid.Core;
using System;
using System.Collections.Generic;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static Item ThumbItem(string dir, string name, long size, long ticks, ItemFlags flags)
        {
            return new Item { Dir = dir, Name = name, Size = size, ModifiedUtc = new DateTime(ticks, DateTimeKind.Utc), Flags = flags };
        }

        static string ThumbJoin(IList<string> keys) { return string.Join(",", keys); }

        // ------------------------------------------------------------ modos de exibição

        public static void View_Letters_RoundTripAndUnknown()
        {
            foreach (ViewMode m in new[] { ViewMode.Details, ViewMode.Medium, ViewMode.Large })
            {
                ViewMode back;
                T.True(ViewRules.FromLetter(ViewRules.Letter(m), out back), "lê a letra de " + m);
                T.Eq(m, back, "a mesma de volta");
            }
            ViewMode x;
            T.True(!ViewRules.FromLetter('X', out x) && x == ViewMode.Details, "letra desconhecida: detalhes, e diz que não leu");
            T.True(!ViewRules.FromLetter('g', out x), "minúscula não é a letra");
            T.Eq("Ícones grandes", ViewRules.Text(ViewMode.Large), "nome do modo grande");
            T.Eq("Ícones médios", ViewRules.Text(ViewMode.Medium), "nome do modo médio");
            T.Eq("Detalhes", ViewRules.Text(ViewMode.Details), "nome dos detalhes");
        }

        public static void View_ImagePx_FollowsScaleAndCaps()
        {
            T.Eq(0, ViewRules.ImagePx(ViewMode.Details, 1f), "detalhes não tem miniatura");
            T.Eq(Tuning.ThumbLargePx, ViewRules.ImagePx(ViewMode.Large, 1f), "grande a 100%");
            T.Eq(Tuning.ThumbMediumPx, ViewRules.ImagePx(ViewMode.Medium, 1f), "médio a 100%");
            T.Eq(Tuning.ThumbLargePx * 3 / 2, ViewRules.ImagePx(ViewMode.Large, 1.5f), "grande a 150%");
            T.Eq(Tuning.ThumbMediumPx * 2, ViewRules.ImagePx(ViewMode.Medium, 2f), "médio a 200%");
            T.Eq(Tuning.ThumbMaxPx, ViewRules.ImagePx(ViewMode.Large, 50f), "escala absurda fica no teto");
            T.Eq(Tuning.ThumbLargePx, ViewRules.ImagePx(ViewMode.Large, 0f), "escala inválida vale 100%");
            T.True(ViewRules.ImagePx(ViewMode.Large, 1f) > ViewRules.ImagePx(ViewMode.Medium, 1f), "grande é maior que médio");
        }

        public static void View_TileSize_HoldsImageAndLabel()
        {
            foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f, 3f })
                foreach (ViewMode m in new[] { ViewMode.Medium, ViewMode.Large })
                {
                    int w, h, px = ViewRules.ImagePx(m, scale);
                    ViewRules.TileSize(m, scale, out w, out h);
                    T.True(w >= px + 2 * (int)Math.Round(Tuning.TilePad * scale), "a miniatura cabe na largura (" + m + " a " + scale + ")");
                    T.True(h >= px + (int)Math.Round(Tuning.TileLabelHeight * scale), "a miniatura e o nome cabem na altura (" + m + " a " + scale + ")");
                }
            int lw, lh, mw, mh;
            ViewRules.TileSize(ViewMode.Large, 1f, out lw, out lh);
            ViewRules.TileSize(ViewMode.Medium, 1f, out mw, out mh);
            T.Eq(Tuning.TileLargeWidth, lw, "largura do quadro grande a 100%");
            T.Eq(Tuning.TileMediumWidth, mw, "largura do quadro médio a 100%");
            T.True(lh > mh, "o quadro grande é mais alto");
        }

        public static void View_Kind_DecidesWithoutDisk()
        {
            const string d = @"C:\Fotos";
            T.Eq(ThumbKind.Thumbnail, ViewRules.Kind(ThumbItem(d, "praia.JPG", 10, 5, ItemFlags.None)), "imagem pede miniatura");
            T.Eq(ThumbKind.Thumbnail, ViewRules.Kind(ThumbItem(d, "filme.mp4", 10, 5, ItemFlags.None)), "vídeo pede miniatura");
            T.Eq(ThumbKind.Thumbnail, ViewRules.Kind(ThumbItem(d, "sem extensao", 10, 5, ItemFlags.None)), "tipo qualquer pergunta ao Windows");
            T.Eq(ThumbKind.Thumbnail, ViewRules.Kind(ThumbItem(d, "oculta.png", 10, 5, ItemFlags.Hidden)), "oculto também");
            T.Eq(ThumbKind.OwnIcon, ViewRules.Kind(ThumbItem(d, "Programa.EXE", 10, 5, ItemFlags.None)), "programa mostra o ícone dele");
            T.Eq(ThumbKind.OwnIcon, ViewRules.Kind(ThumbItem(d, "marca.ico", 10, 5, ItemFlags.None)), "ícone mostra a si mesmo");
            T.Eq(ThumbKind.None, ViewRules.Kind(ThumbItem(d, "Viagem", 0, 5, ItemFlags.Directory)), "pasta fica com o ícone de pasta");
            T.Eq(ThumbKind.None, ViewRules.Kind(ThumbItem(d, "pasta.jpg", 0, 5, ItemFlags.Directory)), "pasta com nome de imagem continua pasta");
            T.Eq(ThumbKind.None, ViewRules.Kind(ThumbItem(d, "nuvem.jpg", 10, 5, ItemFlags.CloudOnly)), "só na nuvem: pedir baixaria o arquivo");
            T.Eq(ThumbKind.None, ViewRules.Kind(ThumbItem(d, "atalho.lnk", 10, 5, ItemFlags.None)), "atalho não vai atrás do alvo");
            T.Eq(ThumbKind.None, ViewRules.Kind(ThumbItem(d, "site.url", 10, 5, ItemFlags.None)), "atalho da internet também não");
            T.Eq(ThumbKind.None, ViewRules.Kind(ThumbItem(DevicePath.Root + @"\Celular\DCIM", "foto.jpg", 10, 5, ItemFlags.None)), "item de aparelho não é um arquivo do disco");
            T.Eq(ThumbKind.None, ViewRules.Kind(null), "nulo");
            T.Eq(ThumbKind.None, ViewRules.Kind(new Item { Name = "solto.jpg" }), "sem caminho");
            T.Eq(ThumbKind.OwnIcon, ViewRules.KindOfName("prog.v2.exe"), "vale a última extensão do nome");
            T.Eq(ThumbKind.Thumbnail, ViewRules.KindOfName("foto.exe.png"), "um .exe no meio do nome não engana");
            T.Eq(ThumbKind.Thumbnail, ViewRules.KindOfName(null), "nome nulo: pergunta ao Windows (que dirá que não há)");
        }

        public static void View_PageTop_WholeRowsWithinTheList()
        {
            T.Eq(72, ViewRules.PageTop(0, true, 8, 100, 908, 100000), "nove fileiras inteiras de oito cabem em 908");
            T.Eq(288, ViewRules.PageTop(360, false, 8, 100, 908, 100000), "para cima, a mesma distância");
            T.Eq(0, ViewRules.PageTop(40, false, 8, 100, 908, 100000), "não passa do primeiro item");
            T.Eq(99999, ViewRules.PageTop(99960, true, 8, 100, 908, 100000), "não passa do último item");
            T.Eq(6, ViewRules.PageTop(0, true, 6, 148, 100, 1000), "lista mais baixa que um quadro: anda uma fileira");
            T.Eq(4, ViewRules.PageTop(0, true, 8, 100, 908, 5), "poucos itens: o último");
            T.Eq(-1, ViewRules.PageTop(0, true, 8, 100, 908, 0), "lista vazia: nada a rolar");
            T.Eq(-1, ViewRules.PageTop(0, true, 0, 100, 908, 10), "grade ainda sem colunas: nada a rolar");
            T.Eq(-1, ViewRules.PageTop(0, true, 8, 0, 908, 10), "quadro sem altura: nada a rolar");
            T.Eq(2147483646, ViewRules.PageTop(2147483000, true, 4096, 1, 100000, 2147483647), "a conta não estoura com números enormes");
        }

        public static void View_BelowForTop_RowBelowTheFold()
        {
            // 908 de altura e fileiras de 100: com a fileira do item no alto aparecem dez (a décima em parte); o item pedido
            // antes está duas fileiras depois da nona, fora da vista ou no pé dela
            T.Eq(360 + 8 * 11, ViewRules.BelowForTop(360, 8, 100, 908, 100000), "onze fileiras adiante");
            T.Eq(99999, ViewRules.BelowForTop(99990, 8, 100, 908, 100000), "perto do fim: o último item");
            T.Eq(4, ViewRules.BelowForTop(0, 8, 100, 908, 5), "poucos itens: o último");
            T.Eq(-1, ViewRules.BelowForTop(0, 8, 100, 908, 0), "lista vazia");
            T.Eq(7, ViewRules.BelowForTop(7, 0, 100, 908, 10), "grade ainda sem colunas: o próprio item");
            T.Eq(9, ViewRules.BelowForTop(50, 8, 0, 908, 10), "índice fora da lista: o último");
            T.Eq(2147483646, ViewRules.BelowForTop(2147483000, 4096, 1, 100000, 2147483647), "a conta não estoura com números enormes");
        }

        public static void View_VisibleRange_RowsOnScreen()
        {
            int f, e;
            ViewRules.VisibleRange(0, 100, 6, 450, 1000, out f, out e);
            T.Eq(0, f, "no topo começa no primeiro");
            T.Eq(30, e, "cinco fileiras (a quinta pela metade) de seis");
            ViewRules.VisibleRange(-250, 100, 6, 450, 1000, out f, out e);
            T.Eq(12, f, "rolado duas fileiras e meia: a terceira ainda aparece");
            T.Eq(42, e, "até a fileira que termina em 700");
            ViewRules.VisibleRange(-200, 100, 6, 400, 1000, out f, out e);
            T.Eq(12, f, "rolado em fileiras inteiras");
            T.Eq(36, e, "quatro fileiras exatas");
            ViewRules.VisibleRange(-9900, 100, 6, 450, 598, out f, out e);
            T.Eq(594, f, "na última fileira");
            T.Eq(598, e, "o fim é a quantidade de itens");
            ViewRules.VisibleRange(0, 100, 6, 450, 4, out f, out e);
            T.Eq(0, f, "poucos itens: do primeiro");
            T.Eq(4, e, "ao último");
            ViewRules.VisibleRange(-100000, 100, 6, 450, 20, out f, out e);
            T.True(f == 0 && e == 0, "rolado além do fim: nada");
            ViewRules.VisibleRange(500, 100, 6, 450, 20, out f, out e);
            T.True(f == 0 && e == 0, "a grade começa abaixo da área visível: nada");
            ViewRules.VisibleRange(0, 0, 6, 450, 20, out f, out e);
            T.True(f == 0 && e == 0, "altura de fileira inválida: nada");
            ViewRules.VisibleRange(0, 100, 0, 450, 20, out f, out e);
            T.True(f == 0 && e == 0, "sem colunas: nada");
            ViewRules.VisibleRange(-150 * 3333, 150, 6, 900, 20000, out f, out e);
            T.Eq(3333 * 6, f, "20.000 itens: a conta é direta, pela fileira");
            T.Eq(Math.Min(20000, (3333 + 6) * 6), e, "seis fileiras à vista");
        }

        // ------------------------------------------------------------ a chave da miniatura

        public static void Thumb_Key_ChangesWithFileSizeDateAndPx()
        {
            var a = new ThumbKey(@"C:\Fotos\praia.jpg", 1000, 50, 96);
            T.True(a.Equals(new ThumbKey(@"c:\fotos\PRAIA.JPG", 1000, 50, 96)), "o mesmo arquivo, sem diferenciar maiúsculas");
            T.Eq(a.GetHashCode(), new ThumbKey(@"c:\fotos\PRAIA.JPG", 1000, 50, 96).GetHashCode(), "e o mesmo código");
            T.True(!a.Equals(new ThumbKey(@"C:\Fotos\praia.jpg", 1001, 50, 96)), "mudou o tamanho: outra miniatura");
            T.True(!a.Equals(new ThumbKey(@"C:\Fotos\praia.jpg", 1000, 51, 96)), "mudou a data: outra miniatura");
            T.True(!a.Equals(new ThumbKey(@"C:\Fotos\praia.jpg", 1000, 50, 144)), "mudou o lado (modo ou DPI): outra miniatura");
            T.True(!a.Equals(new ThumbKey(@"C:\Fotos\praia2.jpg", 1000, 50, 96)), "outro arquivo com o mesmo tamanho e data");
            T.True(new ThumbKey(null, 1, 2, 3).Equals(new ThumbKey("", 1, 2, 3)), "caminho nulo vale vazio");
            T.True(a.Equals((object)new ThumbKey(@"C:\Fotos\praia.jpg", 1000, 50, 96)) && !a.Equals("texto"), "Equals(object)");
        }

        // A linha da lista virtual não entra na chave: dois itens diferentes na mesma linha (depois de ordenar ou rolar)
        // nunca dividem miniatura, e o mesmo item em outra linha acha a dele.
        public static void Thumb_Key_IsTheFileNotTheRow()
        {
            Item a = ThumbItem(@"C:\Fotos", "a.jpg", 10, 100, ItemFlags.None), b = ThumbItem(@"C:\Fotos", "b.jpg", 10, 100, ItemFlags.None);
            var cache = new ThumbCache<string>(1 << 20, null);
            var rows = new[] { a, b };
            cache.Put(ThumbKey.Of(rows[0], 96), "imagem de a", 100);
            rows = new[] { b, a };   // a ordem inverteu: a linha 0 agora é b
            string got;
            T.True(!cache.TryGet(ThumbKey.Of(rows[0], 96), out got), "a linha 0 agora mostra b, que não tem miniatura guardada");
            T.True(cache.TryGet(ThumbKey.Of(rows[1], 96), out got) && got == "imagem de a", "a, na linha 1, continua com a dele");
            // o arquivo foi regravado (outra data): a miniatura antiga não serve
            Item a2 = ThumbItem(@"C:\Fotos", "a.jpg", 10, 101, ItemFlags.None);
            T.True(!cache.TryGet(ThumbKey.Of(a2, 96), out got), "a.jpg regravado pede miniatura nova");
            // a tela mudou de escala: o lado em pixels muda e a guardada não serve
            T.True(!cache.TryGet(ThumbKey.Of(a, ViewRules.ImagePx(ViewMode.Large, 1.5f)), out got), "outro DPI pede miniatura nova");
            T.True(cache.TryGet(ThumbKey.Of(a, ViewRules.ImagePx(ViewMode.Large, 1f)), out got), "no DPI de antes ela ainda vale");
        }

        // ------------------------------------------------------------ o que fica guardado

        static ThumbKey TK(string name) { return new ThumbKey(@"C:\f\" + name, 1, 1, 96); }

        public static void Thumb_Cache_EvictsLeastRecentlyUsedWithinBudget()
        {
            var dropped = new List<string>();
            var c = new ThumbCache<string>(300, dropped.Add);
            c.Put(TK("a"), "A", 100);
            c.Put(TK("b"), "B", 100);
            c.Put(TK("c"), "C", 100);
            T.Eq(3, c.Count, "três cabem");
            T.Eq(300L, c.Bytes, "no teto");
            string v;
            T.True(c.TryGet(TK("a"), out v) && v == "A", "a foi usada agora");
            c.Put(TK("d"), "D", 100);
            T.Eq("B", string.Join(",", dropped), "sai b, a menos usada (a foi lida depois)");
            T.True(!c.Contains(TK("b")) && c.Contains(TK("a")) && c.Contains(TK("c")) && c.Contains(TK("d")), "ficam a, c e d");
            c.Put(TK("e"), "E", 250);
            T.Eq("B,C,A,D", string.Join(",", dropped), "uma grande tira várias, das menos usadas para as mais");
            T.Eq(1, c.Count, "fica só a grande");
            T.Eq(250L, c.Bytes, "com o tamanho dela");
            c.Put(TK("f"), "F", 1000);
            T.True(c.Contains(TK("f")) && c.Count == 1, "a que acabou de entrar fica, mesmo sozinha acima do teto");
            T.Eq(300L, c.MaxBytes, "o teto não mudou");
        }

        public static void Thumb_Cache_RemembersNoThumbnailAndReplaces()
        {
            var dropped = new List<string>();
            var c = new ThumbCache<string>(1000, dropped.Add);
            string v;
            T.True(!c.TryGet(TK("x"), out v) && v == null, "desconhecida: não sabe");
            c.Put(TK("x"), null, 16);
            T.True(c.TryGet(TK("x"), out v) && v == null, "sem miniatura é uma resposta guardada (não pergunta de novo)");
            T.Eq(16L, c.Bytes, "e ocupa o custo da entrada");
            c.Put(TK("x"), "X", 200);
            T.True(c.TryGet(TK("x"), out v) && v == "X", "a resposta nova troca a antiga");
            T.Eq(200L, c.Bytes, "com o tamanho novo");
            T.Eq(0, dropped.Count, "trocar um 'sem miniatura' não descarta nada");
            c.Put(TK("x"), "X2", 300);
            T.Eq("X", string.Join(",", dropped), "trocar uma imagem descarta a antiga");
            c.Put(TK("x"), "X2", 300);
            T.Eq("X", string.Join(",", dropped), "guardar a mesma imagem de novo não a descarta");
            T.Eq(1, c.Count, "uma entrada só");
            c.Put(TK("neg"), "N", -5);
            T.Eq(300L, c.Bytes, "tamanho negativo conta zero");
        }

        public static void Thumb_Cache_TrimAndClearReleaseEverythingDropped()
        {
            var dropped = new List<string>();
            var c = new ThumbCache<string>(10000, dropped.Add);
            for (int i = 0; i < 10; i++) c.Put(TK("f" + i), "I" + i, 100);
            c.Put(TK("sem"), null, 10);
            string v;
            c.TryGet(TK("f0"), out v);   // a mais antiga volta a ser a mais usada
            c.Trim(150);
            T.Eq(2, c.Count, "a aba escondida fica só com o que cabe no teto menor");
            T.True(c.Contains(TK("f0")) && c.Contains(TK("sem")), "ficam as usadas por último");
            T.Eq(9, dropped.Count, "as outras nove imagens foram soltas");
            T.Eq(10000L, c.MaxBytes, "Trim não muda o teto");
            c.Put(TK("nova"), "N", 100);
            T.Eq(3, c.Count, "depois de voltar, o cache cresce de novo até o teto");
            c.Clear();
            T.Eq(0, c.Count, "ao sair da pasta ou fechar a aba, nada fica");
            T.Eq(0L, c.Bytes, "zero bytes");
            T.Eq(11, dropped.Count, "todas as imagens passaram pelo descarte, cada uma uma vez (o 'sem miniatura' não tem o que soltar)");
            c.Clear();
            T.Eq(11, dropped.Count, "limpar vazio não descarta de novo");
            var plain = new ThumbCache<string>(10, null);
            plain.Put(TK("a"), "A", 100);
            plain.Put(TK("b"), "B", 100);
            T.Eq(1, plain.Count, "sem rotina de descarte também funciona");
        }

        // ------------------------------------------------------------ a fila

        static ThumbQueue<string> NewQueue(int parallel, int timeout)
        {
            return new ThumbQueue<string>(parallel, timeout, StringComparer.OrdinalIgnoreCase);
        }

        // Começa tudo o que a fila deixar; begin: as extrações "começam de verdade" nesse instante (o prazo conta daí).
        static List<string> StartAll(ThumbQueue<string> q, long begin, List<int> tickets)
        {
            return StartAll(q, begin, tickets, null);
        }

        static List<string> StartAll(ThumbQueue<string> q, long begin, List<int> tickets, Func<string, int, bool> admit)
        {
            var started = new List<string>();
            string k;
            int t;
            while (q.TryStart(admit, out k, out t))
            {
                started.Add(k);
                if (tickets != null) tickets.Add(t);
                if (begin >= 0) T.True(q.Began(t, begin), "começou: " + k);
            }
            return started;
        }

        public static void Thumb_Queue_VisibleOrderAndConcurrencyLimit()
        {
            ThumbQueue<string> q = NewQueue(3, 1000);
            T.True(q.Idle, "nasce parada");
            q.SetWanted(new[] { "a", "b", "c", "d", "e" });
            var tickets = new List<int>();
            T.Eq("a,b,c", ThumbJoin(StartAll(q, 0, tickets)), "começa pela ordem da tela, até o limite");
            T.Eq(3, q.Running, "três ao mesmo tempo");
            T.Eq(2, q.Pending, "duas esperam");
            T.True(!q.Idle, "ocupada");
            T.True(q.Finish(tickets[1]), "b voltou no prazo: vale");
            T.Eq("d", ThumbJoin(StartAll(q, 10, tickets)), "abriu uma vaga: entra a próxima");
            T.True(q.Finish(tickets[0]) && q.Finish(tickets[2]) && q.Finish(tickets[3]), "as outras voltam");
            T.Eq("e", ThumbJoin(StartAll(q, 20, tickets)), "a última");
            T.True(q.Finish(tickets[4]), "volta");
            T.True(q.Idle && q.Running == 0 && q.Pending == 0, "tudo terminou");
            T.True(!q.Finish(tickets[4]), "o mesmo bilhete duas vezes não vale");
            T.True(!q.Finish(9999), "bilhete desconhecido não vale");
            T.True(!q.Began(9999, 0), "nem começa");
            ThumbQueue<string> one = NewQueue(0, 0);
            one.SetWanted(new[] { "a", "b" });
            T.Eq("a", ThumbJoin(StartAll(one, 0, null)), "limites inválidos viram o mínimo: uma por vez");
        }

        public static void Thumb_Queue_ScrollDropsWhatLeftTheScreen()
        {
            ThumbQueue<string> q = NewQueue(2, 1000);
            q.SetWanted(new[] { "a", "b", "c", "d", "e", "f" });
            var tickets = new List<int>();
            T.Eq("a,b", ThumbJoin(StartAll(q, 0, tickets)), "as duas primeiras da tela");
            // rolou: agora a tela mostra e..h (b continua a caminho e não é pedida de novo)
            q.SetWanted(new[] { "e", "f", "B", "g", "h", "g" });
            T.Eq(4, q.Pending, "c e d saíram da tela e da fila; b já está a caminho (sem diferenciar maiúsculas); g repetida conta uma vez");
            T.True(q.Finish(tickets[0]), "a, que saiu da tela, termina e vale (fica guardada)");
            T.True(q.Finish(tickets[1]), "b também");
            T.Eq("e,f", ThumbJoin(StartAll(q, 5, tickets)), "as próximas são as da tela de agora, na ordem dela");
            q.SetWanted(new string[0]);
            T.Eq(0, q.Pending, "tela sem nada a pedir: fila vazia");
            T.Eq(2, q.Running, "as que já começaram continuam");
            q.SetWanted(null);
            T.Eq(0, q.Pending, "nulo vale vazio");
        }

        public static void Thumb_Queue_TimeoutCountsFromRealStartAndDiscardsLateResult()
        {
            ThumbQueue<string> q = NewQueue(2, 1000);
            q.SetWanted(new[] { "lenta", "b", "c", "d" });
            var tickets = new List<int>();
            T.Eq("lenta,b", ThumbJoin(StartAll(q, -1, tickets)), "duas entregues às threads, ainda sem começar");
            T.Eq(0, q.Expire(999999).Count, "esperar uma thread livre não gasta o prazo: quem não começou não vence");
            T.True(q.Began(tickets[0], 0) && q.Began(tickets[1], 0), "as duas começam no instante 0");
            T.True(q.Finish(tickets[1]), "b volta logo");
            T.Eq("c", ThumbJoin(StartAll(q, 100, tickets)), "c entra no lugar");
            T.Eq(0, q.Expire(999).Count, "antes do prazo ninguém venceu");
            T.Eq("lenta", ThumbJoin(q.Expire(1000)), "no prazo, a lenta vence (c começou depois e ainda tem tempo)");
            T.Eq(1, q.Running, "só c conta na concorrência");
            T.Eq(0, q.Expire(1050).Count, "a mesma não vence duas vezes");
            T.Eq("d", ThumbJoin(StartAll(q, 1050, tickets)), "a vaga dela foi liberada: d começa");
            T.True(!q.Began(tickets[0], 2000), "a vencida não recomeça");
            T.True(!q.Finish(tickets[0]), "quando a lenta enfim volta, o resultado é jogado fora");
            q.SetWanted(new[] { "lenta" });
            T.Eq(1, q.Pending, "a fila não guarda rancor: quem lembra que ela falhou é o cache (um 'sem miniatura')");
        }

        // Quem aceita ou recusa é o grupo de threads: a recusada fica na fila, na ordem, e as seguintes são tentadas.
        public static void Thumb_Queue_RefusedKeyStaysPendingAndOthersGo()
        {
            ThumbQueue<string> q = NewQueue(3, 1000);
            q.SetWanted(new[] { "ocupada", "b", "c", "d" });
            var asked = new List<string>();
            Func<string, int, bool> admit = delegate(string k, int t) { asked.Add(k); return k != "ocupada"; };
            var tickets = new List<int>();
            T.Eq("b,c,d", ThumbJoin(StartAll(q, 0, tickets, admit)), "a chave que ainda roda num pedido anterior é pulada; as outras começam");
            T.Eq(1, q.Pending, "a recusada continua esperando");
            T.Eq(3, q.Running, "três a caminho");
            T.True(q.Finish(tickets[0]), "b volta");
            T.Eq(0, StartAll(q, 10, tickets, admit).Count, "ainda recusada: nada começa, e a vaga fica livre");
            T.Eq(2, q.Running, "a recusa não gasta vaga");
            T.Eq("ocupada", ThumbJoin(StartAll(q, 20, tickets)), "quando o pedido anterior volta, ela entra");
            T.True(q.Finish(tickets[3]), "e o resultado dela vale");
            // presas demais no programa: tudo é recusado, nada se perde
            ThumbQueue<string> all = NewQueue(3, 1000);
            all.SetWanted(new[] { "a", "b" });
            T.Eq(0, StartAll(all, 0, null, delegate(string k, int t) { return false; }).Count, "tudo recusado");
            T.True(all.Pending == 2 && all.Running == 0 && !all.Idle, "as duas continuam na fila");
            T.Eq(0, StartAll(all, 0, null, delegate(string k, int t) { throw new InvalidOperationException("falha ao entregar"); }).Count, "falha ao entregar conta como recusa");
            T.Eq(2, all.Pending, "e nada some da fila");
            T.Eq("a,b", ThumbJoin(StartAll(all, 0, null)), "liberado, a fila anda na ordem");
        }

        // Trocar de pasta começa do zero: as extrações da pasta anterior, mesmo presas para sempre, não gastam as vagas
        // da nova, e isso quantas vezes for.
        public static void Thumb_Queue_CancelStartsFromZeroEveryTime()
        {
            ThumbQueue<string> q = NewQueue(2, 1000);
            var never = new List<int>();   // bilhetes que nunca voltam
            for (int folder = 0; folder < 10; folder++)
            {
                q.SetWanted(new[] { "a" + folder, "b" + folder, "c" + folder });
                T.Eq(2, StartAll(q, folder * 10, never).Count, "na pasta " + folder + " as duas vagas estão livres");
                q.Cancel();   // saiu da pasta com as duas ainda presas
                T.True(q.Idle && q.Pending == 0 && q.Running == 0, "depois de sair, nada conta");
                T.Eq(0, q.Expire(long.MaxValue / 2).Count, "cancelada não vence prazo");
            }
            T.Eq(20, never.Count, "vinte extrações ficaram para trás");
            q.SetWanted(new[] { "nova1", "nova2" });
            var fresh = new List<int>();
            T.Eq("nova1,nova2", ThumbJoin(StartAll(q, 500, fresh)), "e a aba continua gerando miniaturas");
            T.True(!q.Finish(never[0]) && !q.Finish(never[19]), "o que voltar das pastas antigas não vale");
            T.Eq(2, q.Running, "e não mexe na conta da pasta atual");
            T.True(q.Finish(fresh[0]) && q.Finish(fresh[1]), "as novas valem");
            // cancelada antes de a thread pegar: não há o que extrair
            q.SetWanted(new[] { "x" });
            var late = new List<int>();
            StartAll(q, -1, late);
            q.Cancel();
            T.True(!q.Began(late[0], 600), "a thread vê que foi cancelada e não pede nada ao Windows");
            T.True(!q.Finish(late[0]), "e a entrega dela não vale");
            q.Cancel();
            T.True(q.Idle, "cancelar sem nada a caminho não deixa resto");
        }

        // Muitas threads pedindo e devolvendo ao mesmo tempo: a conta fecha e o limite nunca é passado.
        public static void Thumb_Queue_ThreadSafe_NeverExceedsLimit()
        {
            ThumbQueue<int> q = new ThumbQueue<int>(3, 60000, null);
            var keys = new List<int>();
            for (int i = 0; i < 2000; i++) keys.Add(i);
            q.SetWanted(keys);
            int running = 0, worst = 0, done = 0;
            var threads = new List<System.Threading.Thread>();
            for (int n = 0; n < 8; n++)
            {
                var t = new System.Threading.Thread(delegate()
                {
                    int key, ticket;
                    while (true)
                    {
                        if (!q.TryStart(null, out key, out ticket))
                        {
                            if (q.Pending == 0) return;
                            System.Threading.Thread.Yield();
                            continue;
                        }
                        q.Began(ticket, 0);
                        int now = System.Threading.Interlocked.Increment(ref running);
                        int seen;
                        do { seen = worst; } while (now > seen && System.Threading.Interlocked.CompareExchange(ref worst, now, seen) != seen);
                        System.Threading.Interlocked.Decrement(ref running);
                        if (q.Finish(ticket)) System.Threading.Interlocked.Increment(ref done);
                    }
                });
                threads.Add(t);
                t.Start();
            }
            foreach (System.Threading.Thread t in threads) T.True(t.Join(30000), "as threads terminam");
            T.Eq(2000, done, "cada pedido foi extraído uma vez e valeu");
            T.True(worst <= 3, "nunca mais que o limite ao mesmo tempo: " + worst);
            T.True(q.Idle, "no fim, nada pendente");
        }

        // ------------------------------------------------------------ o grupo de threads STA

        static bool PoolWait(Func<bool> cond)
        {
            // cond é chamada uma vez por volta (pode ter efeito, como entregar um trabalho)
            for (int i = 0; i < 1000; i++)
            {
                if (cond()) return true;
                System.Threading.Thread.Sleep(5);
            }
            return false;
        }

        public static void StaPool_RunsOnOwnStaThreads_UpToTheLimit()
        {
            var pool = new StaPool<string>(2, 4, 60000, 60000, "teste-sta", StringComparer.OrdinalIgnoreCase, null);
            int caller = System.Threading.Thread.CurrentThread.ManagedThreadId;
            var gate = new System.Threading.ManualResetEvent(false);
            int inside = 0, worst = 0, done = 0, sta = 0, own = 0, poolThreads = 0;
            for (int i = 0; i < 6; i++)
            {
                T.True(pool.TryPost("k" + i, delegate
                {
                    int now = System.Threading.Interlocked.Increment(ref inside);
                    int seen;
                    do { seen = worst; } while (now > seen && System.Threading.Interlocked.CompareExchange(ref worst, now, seen) != seen);
                    if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA) System.Threading.Interlocked.Increment(ref sta);
                    if (System.Threading.Thread.CurrentThread.ManagedThreadId != caller) System.Threading.Interlocked.Increment(ref own);
                    if (System.Threading.Thread.CurrentThread.IsThreadPoolThread) System.Threading.Interlocked.Increment(ref poolThreads);
                    gate.WaitOne(20000);
                    System.Threading.Interlocked.Decrement(ref inside);
                    System.Threading.Interlocked.Increment(ref done);
                }), "o trabalho " + i + " entra");
            }
            T.True(PoolWait(delegate { return pool.Running == 2; }), "dois rodam");
            T.Eq(4, pool.Queued, "quatro esperam");
            T.Eq(2, pool.Threads, "duas threads");
            gate.Set();
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref done) == 6 && pool.Running == 0; }), "todos terminam");
            T.Eq(2, worst, "nunca mais que o limite ao mesmo tempo");
            T.Eq(6, sta, "todos em thread STA (o shell pede)");
            T.Eq(6, own, "nenhum na thread de quem pediu");
            T.Eq(0, poolThreads, "nenhum no pool do .NET");
            T.Eq(0, pool.Stuck, "nenhuma presa");
            T.True(!pool.TryPost("nulo", null), "trabalho nulo não entra");
        }

        public static void StaPool_SameKeyNeverRunsTwiceAtOnce()
        {
            var pool = new StaPool<string>(3, 4, 60000, 60000, "teste-sta", StringComparer.OrdinalIgnoreCase, null);
            var gate = new System.Threading.ManualResetEvent(false);
            int ran = 0;
            Action work = delegate { System.Threading.Interlocked.Increment(ref ran); gate.WaitOne(20000); };
            T.True(pool.TryPost(@"C:\f\a.jpg", work), "a primeira entra");
            T.True(!pool.TryPost(@"c:\F\A.JPG", work), "a mesma chave (sem diferenciar maiúsculas) é recusada enquanto a primeira não volta");
            T.True(pool.TryPost(@"C:\f\b.jpg", work), "outra chave entra");
            T.True(PoolWait(delegate { return pool.Running == 2; }), "duas rodam");
            T.True(!pool.TryPost(@"C:\f\a.jpg", work), "rodando, continua recusada");
            gate.Set();
            T.True(PoolWait(delegate { return pool.Running == 0 && pool.Queued == 0; }), "voltam");
            T.Eq(2, ran, "cada chave rodou uma vez");
            gate.Reset();
            T.True(PoolWait(delegate { return pool.TryPost(@"C:\f\a.jpg", work); }), "depois de voltar, a chave pode entrar de novo");
            gate.Set();
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref ran) == 3; }), "e roda");
            // um trabalho que lança não derruba a thread nem prende a chave
            var bad = new StaPool<string>(1, 1, 60000, 60000, "teste-sta", null, null);
            int after = 0;
            T.True(bad.TryPost("x", delegate { throw new InvalidOperationException("falha de propósito, do teste"); }), "o que lança entra");
            T.True(PoolWait(delegate { return bad.TryPost("x", delegate { System.Threading.Interlocked.Increment(ref after); }); }), "a chave é liberada depois da falha");
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref after) == 1; }), "e o seguinte roda");
        }

        // A conta de presas é do grupo: sobe quando o prazo passa, segura os pedidos novos no teto, e desce quando a
        // chamada volta. Um trabalho lento não segura os outros.
        public static void StaPool_StuckIsGlobalBlocksAtCapAndRecoversWhenTheCallReturns()
        {
            long now = 0;
            Func<long> clock = delegate { return System.Threading.Interlocked.Read(ref now); };
            var pool = new StaPool<string>(2, 2, 1000, 60000, "teste-sta", null, clock);
            var stuckGate = new System.Threading.ManualResetEvent(false);
            int fast = 0;
            Action hang = delegate { stuckGate.WaitOne(30000); };
            Action quick = delegate { System.Threading.Interlocked.Increment(ref fast); };
            T.True(pool.TryPost("presa1", hang) && pool.TryPost("presa2", hang), "duas chamadas que não voltam ocupam as duas threads");
            T.True(PoolWait(delegate { return pool.Running == 2; }), "as duas rodam");
            T.True(pool.TryPost("espera", quick), "uma terceira entra na fila");
            System.Threading.Thread.Sleep(50);
            T.Eq(0, fast, "e fica esperando: não há thread livre");
            System.Threading.Interlocked.Exchange(ref now, 999);
            pool.Sweep();
            T.Eq(0, pool.Stuck, "antes do prazo ninguém é dado como preso");
            System.Threading.Interlocked.Exchange(ref now, 1000);
            pool.Sweep();
            T.Eq(2, pool.Stuck, "no prazo, as duas viram presas");
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref fast) == 1; }), "outra thread nasce no lugar e a que esperava roda");
            T.True(!pool.TryPost("nova", quick), "com o teto de presas atingido, nada novo entra (as threads não se acumulam)");
            T.True(!pool.TryPost("presa1", quick), "nem a mesma chave presa");
            stuckGate.Set();   // as chamadas presas enfim voltam
            T.True(PoolWait(delegate { return pool.Stuck == 0; }), "a conta de presas desce quando as chamadas voltam");
            T.True(pool.TryPost("nova", quick), "e o grupo volta a aceitar: não fica travado para sempre");
            T.True(pool.TryPost("presa1", quick), "a chave que estava presa também");
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref fast) == 3; }), "e os dois rodam");
            T.True(PoolWait(delegate { return pool.Threads <= 2; }), "sem passar do limite de threads");
            // TryPost também confere os prazos: mesmo sem ninguém chamar Sweep, a presa é notada
            var lone = new StaPool<string>(1, 3, 1000, 60000, "teste-sta", null, clock);
            var g2 = new System.Threading.ManualResetEvent(false);
            int ok = 0;
            T.True(lone.TryPost("presa", delegate { g2.WaitOne(30000); }), "uma presa na única thread");
            T.True(PoolWait(delegate { return lone.Running == 1; }), "rodando");
            System.Threading.Interlocked.Exchange(ref now, 5000);
            T.True(lone.TryPost("outra", delegate { System.Threading.Interlocked.Increment(ref ok); }), "o pedido seguinte entra");
            T.Eq(1, lone.Stuck, "e a presa foi contada ali");
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref ok) == 1; }), "a outra roda numa thread nova, sem esperar a presa");
            g2.Set();
            T.True(PoolWait(delegate { return lone.Stuck == 0; }), "a presa volta e sai da conta");
        }

        public static void StaPool_IdleThreadsExitAndComeBack()
        {
            var pool = new StaPool<int>(2, 2, 60000, 30, "teste-sta", null, null);
            int ran = 0;
            T.True(pool.TryPost(1, delegate { System.Threading.Interlocked.Increment(ref ran); }), "um trabalho");
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref ran) == 1; }), "roda");
            T.True(PoolWait(delegate { return pool.Threads == 0; }), "sem trabalho, a thread termina");
            T.True(pool.TryPost(2, delegate { System.Threading.Interlocked.Increment(ref ran); }), "outro trabalho depois");
            T.True(PoolWait(delegate { return System.Threading.Thread.VolatileRead(ref ran) == 2; }), "uma thread nova o roda");
        }

        // ------------------------------------------------------------ ícones grandes de tipo

        public static void TypeIcons_ManyExtensionsShareOneImagePerSystemIcon()
        {
            var cache = new TypeIconCache<string>(4096, 512);
            string img;
            int launches = 0;
            for (int i = 1; i <= 999; i++)
            {
                string ext = i.ToString("000");
                T.True(!cache.TryGet(ext, 96, out img), "desconhecida: " + ext);
                if (cache.Request(ext, 96)) launches++;
                cache.Request(ext, 96);   // a pintura pede de novo a cada quadro: não repete na fila
            }
            T.Eq(1, launches, "999 extensões na tela: um trabalho só é lançado");
            T.Eq(999, cache.Pending, "cada extensão entra uma vez na fila");
            int loaded = 0;
            string e;
            int px;
            while (cache.Take(out e, out px))
            {
                const int index = 7;   // todas usam o mesmo ícone do sistema (arquivo sem programa associado)
                string made = null;
                if (!cache.HasImage(index, px)) { made = "imagem do ícone 7 em " + px; loaded++; }
                T.True(cache.Put(e, px, index, made) == null, "nada sobra");
            }
            T.Eq(1, loaded, "a imagem é carregada uma vez, não 999");
            T.Eq(1, cache.Images, "uma imagem guardada");
            T.Eq(999, cache.Extensions, "999 ligações extensão → índice (só números)");
            T.True(cache.TryGet("001", 96, out img) && cache.TryGet("999", 96, out img) && img == "imagem do ícone 7 em 96", "todas mostram a mesma imagem");
            T.True(!cache.TryGet("001", 48, out img), "outro tamanho é outro pedido");
            T.True(cache.Request("001", 48), "terminado o lote, o pedido seguinte lança outro trabalho");
            T.True(cache.Take(out e, out px) && e == "001" && px == 48, "com o pedido");
            cache.Put(e, px, 7, "imagem do ícone 7 em 48");
            T.True(!cache.Take(out e, out px), "fim da fila");
            T.Eq(2, cache.Images, "duas imagens: o mesmo ícone em dois tamanhos");
            T.True(cache.TryGet("500", 48, out img) && img == "imagem do ícone 7 em 48", "as outras extensões aproveitam o tamanho novo sem pedir");
        }

        public static void TypeIcons_NoIconSpareAndRetryAfterFailedLaunch()
        {
            var cache = new TypeIconCache<string>(100, 100);
            string img, e;
            int px;
            T.True(cache.Request("xyz", 96), "primeiro pedido lança");
            cache.DrainFailed();   // o trabalho não pôde ser lançado (presas demais)
            T.True(cache.Request("xyz", 96), "o pedido seguinte tenta lançar de novo");
            T.Eq(1, cache.Pending, "sem repetir na fila");
            T.True(cache.Take(out e, out px), "o trabalho pega");
            T.Eq("solta", cache.Put(e, px, TypeIconCache<string>.NoIcon, "solta"), "sem ícone: a imagem que veio é devolvida para soltar");
            T.True(cache.TryGet("xyz", 96, out img) && img == null, "sem ícone é uma resposta guardada");
            T.True(cache.HasImage(TypeIconCache<string>.NoIcon, 96), "e não há imagem a carregar para ela");
            T.True(!cache.Take(out e, out px), "fim");
            cache.Put("a", 96, 3, "A");
            T.Eq("B", cache.Put("b", 96, 3, "B"), "duas cargas do mesmo ícone: a segunda sobra e é devolvida para soltar");
            T.True(cache.TryGet("b", 96, out img) && img == "A", "vale a primeira");
            T.True(cache.Put("c", 96, 3, "A") == null, "a mesma imagem não é devolvida como sobra");
            cache.Put("nula", 96, 9, null);
            T.True(cache.TryGet("nula", 96, out img) && img == null, "o sistema não deu a imagem: resposta guardada, sem pedir de novo");
            T.True(!cache.TryGet(null, 96, out img), "extensão nula vale vazia, e é desconhecida");
        }

        public static void TypeIcons_CapsKeepMemoryBounded()
        {
            var cache = new TypeIconCache<string>(10, 4);
            string img;
            for (int i = 0; i < 1000; i++)
            {
                cache.Put("e" + i, 96, i, "I" + i);   // cada extensão com o seu ícone
                T.True(cache.Images <= 4, "imagens no teto: " + cache.Images);
                T.True(cache.Extensions <= 10, "extensões no teto: " + cache.Extensions);
            }
            T.True(cache.TryGet("e999", 96, out img) && img == "I999", "a mais nova está lá");
            T.True(!cache.TryGet("e0", 96, out img), "as antigas saíram e voltam a ser pedidas se aparecerem");
            var many = new TypeIconCache<string>(10, 100);
            for (int i = 0; i < 1000; i++)
            {
                many.Put("x" + i, 96, 1, i == 0 ? "UM" : null);   // mil extensões, um ícone
                T.True(many.Extensions <= 10, "extensões no teto mesmo com um ícone só");
            }
            T.Eq(1, many.Images, "e a imagem continua uma");
            T.True(many.TryGet("x999", 96, out img) && img == "UM", "valendo para a mais nova");
        }
    }
}
