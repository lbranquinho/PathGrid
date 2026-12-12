using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime CmpTime = new DateTime(2024, 3, 9, 14, 30, 20, DateTimeKind.Utc);
        const string CmpLeft = @"M:\esq", CmpRight = @"M:\dir";

        // ---- apoio ----

        static Item CmpFile(string name, long size, DateTime utc, ItemFlags flags = ItemFlags.None)
        {
            return new Item { Name = name, Path = @"X:\" + name, Size = size, ModifiedUtc = utc, Flags = flags };
        }

        static Item CmpDir(string name, ItemFlags flags = ItemFlags.None)
        {
            return new Item { Name = name, Path = @"X:\" + name, ModifiedUtc = CmpTime, Flags = flags | ItemFlags.Directory };
        }

        static CompareRow CmpRow(CompareResult r, string name)
        {
            CompareRow found = null;
            foreach (CompareRow row in r.Rows)
                if (string.Equals(row.Name, name, StringComparison.Ordinal))
                {
                    T.True(found == null, "uma linha só para " + name);
                    found = row;
                }
            T.True(found != null, "há uma linha para " + name);
            return found;
        }

        static byte[] CmpBytes(string text) { return Encoding.UTF8.GetBytes(text); }

        static MemLocation CmpMem()
        {
            var m = new MemLocation();
            m.AddDir(CmpLeft);
            m.AddDir(CmpRight);
            return m;
        }

        static CompareResult CmpRun(MemLocation m, CompareOptions o)
        {
            return FolderCompare.Run(m, CmpLeft, m, CmpRight, o, CancellationToken.None, new CompareProgress());
        }

        static List<Item> CmpList(ILocation loc, string dir)
        {
            var all = new List<Item>();
            loc.List(dir, delegate(IList<Item> chunk) { all.AddRange(chunk); }, CancellationToken.None);
            return all;
        }

        // ---- nome, tamanho e data ----

        public static void Compare_Match_EveryState()
        {
            var left = new List<Item>
            {
                CmpFile("igual.txt", 10, CmpTime), CmpFile("tamanho.txt", 10, CmpTime), CmpFile("novo-aqui.txt", 10, CmpTime.AddMinutes(5)),
                CmpFile("velho-aqui.txt", 10, CmpTime), CmpFile("so-esquerda.txt", 1, CmpTime), CmpDir("sub"), CmpDir("pasta-ou-arquivo"),
                CmpDir("so-esquerda-pasta")
            };
            var right = new List<Item>
            {
                CmpFile("igual.txt", 10, CmpTime), CmpFile("tamanho.txt", 11, CmpTime), CmpFile("novo-aqui.txt", 10, CmpTime),
                CmpFile("velho-aqui.txt", 12, CmpTime.AddHours(1)), CmpFile("so-direita.txt", 1, CmpTime), CmpDir("sub"),
                CmpFile("pasta-ou-arquivo", 3, CmpTime)
            };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            T.Eq(CompareState.Same, CmpRow(r, "igual.txt").State, "mesmo tamanho e data");
            T.Eq(CompareState.Different, CmpRow(r, "tamanho.txt").State, "tamanho diferente");
            T.Eq(CompareWhy.Size, CmpRow(r, "tamanho.txt").Why, "motivo: tamanho");
            T.Eq(CompareWhy.LeftNewer, CmpRow(r, "novo-aqui.txt").Why, "mais novo à esquerda");
            T.Eq(CompareState.Different, CmpRow(r, "novo-aqui.txt").State, "data diferente");
            T.Eq(CompareWhy.RightNewer, CmpRow(r, "velho-aqui.txt").Why, "tamanho e data diferentes: vale a data");
            T.Eq(CompareState.OnlyLeft, CmpRow(r, "so-esquerda.txt").State, "só à esquerda");
            T.Eq(CompareState.OnlyLeft, CmpRow(r, "so-esquerda-pasta").State, "pasta só à esquerda");
            T.Eq(CompareState.OnlyRight, CmpRow(r, "so-direita.txt").State, "só à direita");
            T.Eq(CompareState.Folder, CmpRow(r, "sub").State, "subpasta dos dois lados");
            T.Eq(CompareState.Different, CmpRow(r, "pasta-ou-arquivo").State, "pasta de um lado, arquivo do outro");
            T.Eq(CompareWhy.Kind, CmpRow(r, "pasta-ou-arquivo").Why, "motivo: tipo");
            T.Eq(1, r.Same, "iguais");
            T.Eq(4, r.Different, "diferentes");
            T.Eq(2, r.OnlyLeft, "só à esquerda");
            T.Eq(1, r.OnlyRight, "só à direita");
            T.Eq(1, r.Folders, "pastas");
            T.Eq(0, r.NotCompared, "não comparados");
            T.Eq(9, r.Rows.Count, "uma linha por nome");
        }

        public static void Compare_Names_IgnoreCase()
        {
            CompareResult r = FolderCompare.Match(
                new List<Item> { CmpFile("Relatório.TXT", 5, CmpTime) },
                new List<Item> { CmpFile("relatório.txt", 5, CmpTime) }, new CompareOptions());
            T.Eq(1, r.Rows.Count, "um par");
            T.Eq(CompareState.Same, r.Rows[0].State, "o nome casa sem diferenciar maiúsculas");
            // cada painel acha a linha pelo nome como ele o mostra
            T.True(r.Find(true, CmpFile("Relatório.TXT", 5, CmpTime)) != null, "esquerda");
            T.True(r.Find(false, CmpFile("relatório.txt", 5, CmpTime)) != null, "direita");
        }

        public static void Compare_Date_ToleranceOfTwoSeconds()
        {
            T.Eq(2, Tuning.CompareDateToleranceSeconds, "a folga pedida");
            T.True(FolderCompare.SameDate(CmpTime, CmpTime.AddSeconds(2), false), "2 s: iguais");
            T.True(FolderCompare.SameDate(CmpTime.AddSeconds(2), CmpTime, false), "2 s para o outro lado: iguais");
            T.True(!FolderCompare.SameDate(CmpTime, CmpTime.AddSeconds(2).AddMilliseconds(1), false), "pouco mais de 2 s: diferentes");
            T.True(!FolderCompare.SameDate(CmpTime, CmpTime.AddSeconds(3), false), "3 s: diferentes");
            CompareResult r = FolderCompare.Match(
                new List<Item> { CmpFile("a", 5, CmpTime), CmpFile("b", 5, CmpTime) },
                new List<Item> { CmpFile("a", 5, CmpTime.AddSeconds(-2)), CmpFile("b", 5, CmpTime.AddSeconds(-3)) }, new CompareOptions());
            T.Eq(CompareState.Same, CmpRow(r, "a").State, "2 s de diferença: igual");
            T.Eq(CompareState.Different, CmpRow(r, "b").State, "3 s de diferença: diferente");
            T.Eq(CompareWhy.LeftNewer, CmpRow(r, "b").Why, "o da esquerda é o mais novo");
        }

        public static void Compare_Date_WholeHours_OnlyWithOption()
        {
            DateTime t = CmpTime;
            T.True(!FolderCompare.SameDate(t, t.AddHours(1), false), "sem a opção, 1 h é diferença");
            T.True(FolderCompare.SameDate(t, t.AddHours(1), true), "1 h exata");
            T.True(FolderCompare.SameDate(t, t.AddHours(-3), true), "3 h para trás");
            T.True(FolderCompare.SameDate(t, t.AddHours(1).AddSeconds(2), true), "1 h e 2 s: a folga do FAT continua valendo");
            T.True(FolderCompare.SameDate(t, t.AddHours(1).AddSeconds(-2), true), "1 h menos 2 s");
            T.True(!FolderCompare.SameDate(t, t.AddHours(1).AddSeconds(3), true), "1 h e 3 s: não é hora inteira");
            T.True(!FolderCompare.SameDate(t, t.AddMinutes(30), true), "30 min: não é hora inteira");
            T.True(!FolderCompare.SameDate(t, t.AddMinutes(90), true), "1 h 30: não é hora inteira");
            T.True(FolderCompare.SameDate(t, t.AddHours(Tuning.CompareHourShiftMaxHours), true), "o máximo de horas");
            T.True(!FolderCompare.SameDate(t, t.AddHours(Tuning.CompareHourShiftMaxHours + 1), true), "além do máximo: diferença de verdade");

            var left = new List<Item> { CmpFile("a", 5, t), CmpFile("b", 5, t) };
            var right = new List<Item> { CmpFile("a", 5, t.AddHours(1)), CmpFile("b", 5, t.AddMinutes(61)) };
            CompareResult off = FolderCompare.Match(left, right, new CompareOptions());
            T.Eq(CompareState.Different, CmpRow(off, "a").State, "sem a opção: diferente");
            CompareResult on = FolderCompare.Match(left, right, new CompareOptions { IgnoreHourShift = true });
            T.Eq(CompareState.Same, CmpRow(on, "a").State, "com a opção: 1 h exata é igual");
            T.Eq(CompareState.Different, CmpRow(on, "b").State, "com a opção: 61 min continua diferente");
        }

        // ---- ocultos e nomes repetidos ----

        public static void Compare_Hidden_FollowsTheFilter()
        {
            var left = new List<Item>
            {
                CmpFile("oculto-dos-dois", 5, CmpTime, ItemFlags.Hidden), CmpFile("oculto-so-aqui", 5, CmpTime, ItemFlags.Hidden),
                CmpFile("oculto-ali", 5, CmpTime), CmpFile("sistema", 5, CmpTime, ItemFlags.System), CmpFile("normal", 5, CmpTime)
            };
            var right = new List<Item>
            {
                CmpFile("oculto-dos-dois", 9, CmpTime, ItemFlags.Hidden), CmpFile("oculto-ali", 5, CmpTime, ItemFlags.Hidden),
                CmpFile("normal", 5, CmpTime), CmpFile("oculto-so-ali", 5, CmpTime, ItemFlags.Hidden | ItemFlags.System)
            };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions { ShowHidden = false });
            T.Eq(2, r.Rows.Count, "ocultos ficam fora: sobram o normal e o que tem o par oculto");
            T.Eq(CompareState.Same, CmpRow(r, "normal").State, "normal");
            // o par existe, escondido: nem "só aqui" nem "igual"
            T.Eq(CompareState.NotCompared, CmpRow(r, "oculto-ali").State, "par oculto: não comparado");
            T.Eq(CompareWhy.HiddenPair, CmpRow(r, "oculto-ali").Why, "motivo: par oculto");
            T.Eq(1, r.Same, "iguais");
            T.Eq(0, r.Different, "diferentes");
            T.Eq(0, r.OnlyLeft + r.OnlyRight, "nenhum só de um lado");
            T.Eq(1, r.NotCompared, "não comparados");
            T.Eq(5, r.HiddenSkipped, "ocultos deixados de fora");

            CompareResult all = FolderCompare.Match(left, right, new CompareOptions { ShowHidden = true });
            T.Eq(6, all.Rows.Count, "com os ocultos à mostra, todos entram");
            T.Eq(CompareState.Different, CmpRow(all, "oculto-dos-dois").State, "ocultos dos dois lados são comparados");
            T.Eq(CompareState.Same, CmpRow(all, "oculto-ali").State, "o par oculto é comparado");
            T.Eq(CompareState.OnlyLeft, CmpRow(all, "oculto-so-aqui").State, "só à esquerda");
            T.Eq(CompareState.OnlyLeft, CmpRow(all, "sistema").State, "de sistema, só à esquerda");
            T.Eq(CompareState.OnlyRight, CmpRow(all, "oculto-so-ali").State, "só à direita");
            T.Eq(0, all.HiddenSkipped, "nenhum fica de fora");
        }

        public static void Compare_NamesDifferingOnlyInCase_NotCompared()
        {
            // pasta que diferencia maiúsculas: dois nomes do mesmo lado casariam com o mesmo par
            var left = new List<Item> { CmpFile("Nota.txt", 5, CmpTime), CmpFile("nota.txt", 5, CmpTime), CmpFile("ok", 1, CmpTime) };
            var right = new List<Item> { CmpFile("NOTA.TXT", 5, CmpTime), CmpFile("ok", 1, CmpTime) };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            T.Eq(1, r.Same, "o que tem par certo é comparado");
            T.Eq(3, r.NotCompared, "os três nomes repetidos: não comparados");
            foreach (CompareRow row in r.Rows)
                if (row.Name != "ok")
                {
                    T.Eq(CompareState.NotCompared, row.State, row.Name);
                    T.Eq(CompareWhy.DuplicateName, row.Why, "motivo de " + row.Name);
                }
            T.True(r.Find(true, left[0]) != null && r.Find(true, left[1]) != null && !ReferenceEquals(r.Find(true, left[0]), r.Find(true, left[1])),
                "cada nome tem a sua linha");
        }

        // ---- conteúdo ----

        public static void Compare_Content_DecidesForSameSize()
        {
            MemLocation m = CmpMem();
            m.AddFile(CmpLeft + @"\igual.txt", CmpBytes("conteúdo"), CmpTime);
            m.AddFile(CmpRight + @"\igual.txt", CmpBytes("conteúdo"), CmpTime);
            m.AddFile(CmpLeft + @"\mesma-data.bin", CmpBytes("abcdef"), CmpTime);
            m.AddFile(CmpRight + @"\mesma-data.bin", CmpBytes("abcdeX"), CmpTime);
            m.AddFile(CmpLeft + @"\outra-data.bin", CmpBytes("iguais"), CmpTime);
            m.AddFile(CmpRight + @"\outra-data.bin", CmpBytes("iguais"), CmpTime.AddDays(3));
            m.AddFile(CmpLeft + @"\mudou.bin", CmpBytes("antes!"), CmpTime);
            m.AddFile(CmpRight + @"\mudou.bin", CmpBytes("depois"), CmpTime.AddDays(1));

            CompareResult plain = CmpRun(m, new CompareOptions());
            T.Eq(CompareState.Same, CmpRow(plain, "mesma-data.bin").State, "sem a opção, tamanho e data iguais bastam");
            T.Eq(CompareState.Different, CmpRow(plain, "outra-data.bin").State, "sem a opção, a data diferente é diferença");
            T.True(!plain.Content, "resultado por tamanho e data");

            var progress = new CompareProgress();
            CompareResult r = FolderCompare.Run(m, CmpLeft, m, CmpRight, new CompareOptions { Content = true }, CancellationToken.None, progress);
            T.True(r.Content, "resultado por conteúdo");
            T.Eq(CompareState.Same, CmpRow(r, "igual.txt").State, "mesmo conteúdo");
            T.Eq(CompareState.Different, CmpRow(r, "mesma-data.bin").State, "mesmo tamanho e data, um byte diferente");
            T.Eq(CompareWhy.Content, CmpRow(r, "mesma-data.bin").Why, "motivo: conteúdo");
            T.Eq(CompareState.Same, CmpRow(r, "outra-data.bin").State, "mesmo conteúdo com outra data: igual");
            T.Eq(CompareState.Different, CmpRow(r, "mudou.bin").State, "conteúdo e data diferentes");
            T.Eq(CompareWhy.RightNewer, CmpRow(r, "mudou.bin").Why, "o da direita é o mais novo");
            T.Eq(2, r.Same, "iguais");
            T.Eq(2, r.Different, "diferentes");
            T.Eq(4, progress.FilesTotal, "pares lidos");
            T.Eq(4, progress.FilesDone, "todos terminados");
            T.Eq(progress.BytesTotal, progress.BytesDone, "todos os bytes lidos");
            T.Eq(0, r.Pending.Count, "nada fica pendente");
        }

        public static void Compare_Content_ReadFailure_IsNotComparedNeverSame()
        {
            MemLocation m = CmpMem();
            m.AddFile(CmpLeft + @"\preso.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpRight + @"\preso.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpLeft + @"\preso-ali.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpRight + @"\preso-ali.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpLeft + @"\bom.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpRight + @"\bom.bin", CmpBytes("12345"), CmpTime);
            m.FailRead(CmpLeft + @"\preso.bin");
            m.FailRead(CmpRight + @"\preso-ali.bin");
            int blocks = BlockPool.Outstanding;
            CompareResult r = CmpRun(m, new CompareOptions { Content = true });
            foreach (string name in new[] { "preso.bin", "preso-ali.bin" })
            {
                CompareRow row = CmpRow(r, name);
                T.Eq(CompareState.NotCompared, row.State, name + ": a leitura falhou");
                T.Eq(CompareWhy.ReadFailed, row.Why, "motivo de " + name);
                T.True(!string.IsNullOrEmpty(row.Error), "o erro da leitura fica guardado");
            }
            T.Eq(CompareState.Same, CmpRow(r, "bom.bin").State, "a falha de um não atrapalha os outros");
            T.Eq(1, r.Same, "iguais");
            T.Eq(2, r.NotCompared, "não comparados");
            T.Eq(blocks, BlockPool.Outstanding, "nenhum bloco ficou para trás");
            T.True(r.Summary().Contains("2 não comparados"), "o resumo conta os não comparados: " + r.Summary());
        }

        public static void Compare_Content_ReadsOnlyWhatNeedsReading()
        {
            MemLocation m = CmpMem();
            // tamanhos diferentes e arquivos vazios não são lidos: com a leitura falhando, o resultado é o mesmo
            m.AddFile(CmpLeft + @"\tamanho.bin", CmpBytes("123"), CmpTime);
            m.AddFile(CmpRight + @"\tamanho.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpLeft + @"\vazio.txt", new byte[0], CmpTime);
            m.AddFile(CmpRight + @"\vazio.txt", new byte[0], CmpTime.AddDays(2));
            m.AddFile(CmpLeft + @"\so-aqui.bin", CmpBytes("123"), CmpTime);
            foreach (string p in new[] { CmpLeft + @"\tamanho.bin", CmpRight + @"\tamanho.bin", CmpLeft + @"\vazio.txt", CmpRight + @"\vazio.txt", CmpLeft + @"\so-aqui.bin" })
                m.FailRead(p);
            var progress = new CompareProgress();
            CompareResult r = FolderCompare.Run(m, CmpLeft, m, CmpRight, new CompareOptions { Content = true }, CancellationToken.None, progress);
            T.Eq(CompareState.Different, CmpRow(r, "tamanho.bin").State, "tamanhos diferentes: diferente sem ler");
            T.Eq(CompareWhy.Size, CmpRow(r, "tamanho.bin").Why, "motivo: tamanho");
            T.Eq(CompareState.Same, CmpRow(r, "vazio.txt").State, "dois vazios: iguais sem ler");
            T.Eq(CompareState.OnlyLeft, CmpRow(r, "so-aqui.bin").State, "só de um lado: nada a ler");
            T.Eq(0, progress.FilesTotal, "nenhum arquivo lido");
            T.Eq(0, r.NotCompared, "nenhum não comparado");
        }

        public static void Compare_Content_CloudOnly_IsNotDownloaded()
        {
            MemLocation m = CmpMem();
            m.AddFile(CmpLeft + @"\nuvem.docx", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpRight + @"\nuvem.docx", CmpBytes("12345"), CmpTime);
            m.SetFlags(CmpRight + @"\nuvem.docx", ItemFlags.CloudOnly);
            CompareResult r = CmpRun(m, new CompareOptions { Content = true });
            T.Eq(CompareState.NotCompared, CmpRow(r, "nuvem.docx").State, "só na nuvem: não comparado pelo conteúdo");
            T.Eq(CompareWhy.CloudOnly, CmpRow(r, "nuvem.docx").Why, "motivo: só na nuvem");
            T.Eq(0, m.CloudReads, "o arquivo da nuvem não foi aberto");
            CompareResult plain = CmpRun(m, new CompareOptions());
            T.Eq(CompareState.Same, CmpRow(plain, "nuvem.docx").State, "por tamanho e data, o da nuvem é comparado sem abrir");
            T.Eq(0, m.CloudReads, "continua sem abrir");
        }

        // ---- Run: o que não dá para comparar ----

        public static void Compare_Run_RefusesSameFolderAndNoFolder()
        {
            MemLocation m = CmpMem();
            T.Eq(FolderCompare.TextNeedsFolders, FolderCompare.CheckFolders("", CmpRight), "Este Computador à esquerda");
            T.Eq(FolderCompare.TextNeedsFolders, FolderCompare.CheckFolders(CmpLeft, null), "nada à direita");
            T.Eq(FolderCompare.TextSameFolder, FolderCompare.CheckFolders(CmpLeft, @"m:\ESQ\"), "a mesma pasta, escrita de outro jeito");
            T.Eq(null, FolderCompare.CheckFolders(CmpLeft, CmpRight), "duas pastas");
            T.Throws<CompareException>(delegate { FolderCompare.Run(m, CmpLeft, m, CmpLeft, null, CancellationToken.None, null); }, "mesma pasta");
            T.Throws<CompareException>(delegate { FolderCompare.Run(m, "", m, CmpRight, null, CancellationToken.None, null); }, "sem pasta");
            // outro caminho para a mesma pasta (junção, subst): a identidade é a mesma
            m.Alias(@"M:\atalho", CmpLeft);
            string a = m.FileId(@"M:\atalho"), b = m.FileId(CmpLeft);
            if (a != null && a == b)
                T.Throws<CompareException>(delegate { FolderCompare.Run(m, @"M:\atalho", m, CmpLeft, null, CancellationToken.None, null); }, "mesma pasta por outro caminho");
            // pasta que não abre: o erro da listagem sobe, não vira "tudo só de um lado"
            bool threw = false;
            try { FolderCompare.Run(m, CmpLeft, m, @"M:\nao-existe", null, CancellationToken.None, null); }
            catch (CompareException) { }
            catch (Exception) { threw = true; }
            T.True(threw, "pasta que não existe: a listagem lança");
        }

        public static void Compare_Run_Cancel_ThrowsAndLeavesNoBlock()
        {
            MemLocation m = CmpMem();
            m.AddFile(CmpLeft + @"\a.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpRight + @"\a.bin", CmpBytes("12345"), CmpTime);
            int blocks = BlockPool.Outstanding;
            var cts = new CancellationTokenSource();
            cts.Cancel();
            T.Throws<OperationCanceledException>(delegate
            {
                FolderCompare.Run(m, CmpLeft, m, CmpRight, new CompareOptions { Content = true }, cts.Token, null);
            }, "cancelado antes de começar");
            // cancelado no meio da leitura do conteúdo: a leitura cancelada não vira "não comparado"
            Item it = m.Stat(CmpLeft + @"\a.bin");
            long n;
            T.Throws<OperationCanceledException>(delegate { FolderCompare.HashFile(m, it, cts.Token, null, out n); }, "leitura cancelada");
            T.Eq(blocks, BlockPool.Outstanding, "nenhum bloco ficou para trás");
        }

        public static void Compare_Hash_MatchesXxHashOfTheBytes()
        {
            MemLocation m = CmpMem();
            var data = new byte[3 * Tuning.Block + 123];   // mais de um bloco de leitura
            new Random(7).NextBytes(data);
            m.AddFile(CmpLeft + @"\grande.bin", data, CmpTime);
            long n;
            ulong h = FolderCompare.HashFile(m, m.Stat(CmpLeft + @"\grande.bin"), CancellationToken.None, null, out n);
            T.Eq(data.Length, n, "bytes lidos");
            T.Eq(XxHash64.Of(data), h, "o resumo é o XXH64 do arquivo inteiro");
        }

        // ---- textos ----

        public static void Compare_Summary_CountsAndPlurals()
        {
            var left = new List<Item> { CmpFile("a", 1, CmpTime), CmpFile("b", 1, CmpTime), CmpFile("c", 1, CmpTime), CmpFile("e", 1, CmpTime) };
            var right = new List<Item> { CmpFile("a", 1, CmpTime), CmpFile("b", 2, CmpTime), CmpFile("c", 3, CmpTime), CmpFile("d", 1, CmpTime) };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            T.Eq("Comparação por tamanho e data: 1 igual · 2 diferentes · 1 só à esquerda · 1 só à direita", r.Summary(), "resumo");
            T.Eq("2 diferentes, 1 só aqui", r.SideNote(true), "nota do painel esquerdo");
            T.Eq("2 diferentes, 1 só aqui", r.SideNote(false), "nota do painel direito");

            // zeros aparecem nas quatro contagens pedidas; pastas e não comparados só quando há
            CompareResult same = FolderCompare.Match(new List<Item> { CmpFile("a", 1, CmpTime), CmpDir("p") },
                new List<Item> { CmpFile("a", 1, CmpTime), CmpDir("p") }, new CompareOptions());
            T.Eq("Comparação por tamanho e data: 1 igual · 0 diferentes · 0 só à esquerda · 0 só à direita · 1 pasta", same.Summary(), "resumo sem diferenças");
            T.Eq(FolderCompare.TextNoDifferences, same.SideNote(true), "nota sem diferenças");

            CompareResult content = FolderCompare.Match(new List<Item>(), new List<Item>(), new CompareOptions { Content = true });
            T.True(content.Summary().StartsWith(FolderCompare.TextSummaryContent, StringComparison.Ordinal), "o resumo diz que foi por conteúdo");
            T.Eq("1.234 iguais", FolderCompare.Plural(1234, "igual", "iguais"), "milhar com ponto");
        }

        public static void Compare_Label_PerSide()
        {
            var left = new List<Item> { CmpFile("novo", 1, CmpTime.AddHours(2)), CmpFile("igual", 1, CmpTime), CmpFile("so", 1, CmpTime), CmpDir("p"), CmpFile("t", 1, CmpTime) };
            var right = new List<Item> { CmpFile("novo", 1, CmpTime), CmpFile("igual", 1, CmpTime), CmpDir("p"), CmpFile("t", 2, CmpTime) };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            T.Eq("diferente · mais novo", FolderCompare.Label(CmpRow(r, "novo"), true), "o mais novo, visto da esquerda");
            T.Eq("diferente · mais antigo", FolderCompare.Label(CmpRow(r, "novo"), false), "o mesmo par, visto da direita");
            T.Eq("igual", FolderCompare.Label(CmpRow(r, "igual"), true), "igual");
            T.Eq("só aqui", FolderCompare.Label(CmpRow(r, "so"), true), "só de um lado");
            T.Eq("pasta", FolderCompare.Label(CmpRow(r, "p"), false), "pasta");
            T.Eq("diferente · tamanho", FolderCompare.Label(CmpRow(r, "t"), true), "tamanho");
            T.Eq("não comparado · leitura falhou", FolderCompare.Label(new CompareRow { State = CompareState.NotCompared, Why = CompareWhy.ReadFailed }, true), "leitura");
            T.Eq("", FolderCompare.Label(null, true), "sem linha, sem marca");
        }

        public static void Compare_ProgressAndSelectedTexts()
        {
            T.Eq(FolderCompare.TextListing, FolderCompare.ProgressText(new CompareProgress()), "ainda listando");
            var p = new CompareProgress();
            p.Start(340, 3L << 30);
            p.FileDone();
            p.AddBytes(1L << 30);
            T.Eq("Comparando o conteúdo: 1 de 340 arquivos (1,0 GB de 3,0 GB)… Esc cancela", FolderCompare.ProgressText(p), "andamento");
            T.Eq(FolderCompare.TextNothingToSelect, FolderCompare.SelectedText(0, 0), "nada a selecionar");
            T.True(FolderCompare.SelectedText(3, 1).StartsWith("Selecionados para copiar: 3 à esquerda e 1 à direita.", StringComparison.Ordinal), "selecionados");
        }

        // ---- selecionar os diferentes ----

        public static void Compare_NamesToSelect_DifferentAndOnlyOfEachSide()
        {
            var left = new List<Item> { CmpFile("igual", 1, CmpTime), CmpFile("dif", 1, CmpTime), CmpFile("Só-Esq", 1, CmpTime), CmpDir("p"), CmpDir("pasta-esq") };
            var right = new List<Item> { CmpFile("igual", 1, CmpTime), CmpFile("DIF", 2, CmpTime), CmpFile("só-dir", 1, CmpTime), CmpDir("p") };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            HashSet<string> l = r.NamesToSelect(true), d = r.NamesToSelect(false);
            T.Eq(3, l.Count, "esquerda: o diferente e os dois só de lá");
            T.True(l.Contains("dif") && l.Contains("Só-Esq") && l.Contains("pasta-esq"), "os nomes como o painel esquerdo os mostra");
            T.Eq(2, d.Count, "direita: o diferente e o só de lá");
            T.True(d.Contains("DIF") && d.Contains("só-dir"), "os nomes como o painel direito os mostra");
            T.True(!l.Contains("igual") && !l.Contains("p") && !d.Contains("igual") && !d.Contains("p"), "iguais e pastas dos dois lados ficam fora");
        }

        // ---- o que muda depois da comparação ----

        public static void Compare_Find_ChangedItemLosesTheMark()
        {
            Item a = CmpFile("a", 5, CmpTime);
            CompareResult r = FolderCompare.Match(new List<Item> { a, CmpDir("p") }, new List<Item> { CmpFile("a", 5, CmpTime), CmpDir("p") }, new CompareOptions());
            T.True(r.Find(true, a) != null, "o item como estava tem marca");
            T.True(r.Find(true, CmpFile("a", 6, CmpTime)) == null, "tamanho mudou: sem marca (nunca 'igual' de antes)");
            T.True(r.Find(true, CmpFile("a", 5, CmpTime.AddSeconds(1))) == null, "data mudou: sem marca");
            T.True(r.Find(true, CmpDir("a")) == null, "virou pasta: sem marca");
            T.True(r.Find(true, CmpFile("novo", 5, CmpTime)) == null, "item que não entrou na comparação: sem marca");
            T.True(r.Find(true, null) == null, "nulo");
            // a data de uma pasta muda quando algo muda dentro dela: a marca "pasta" continua valendo
            Item p = CmpDir("p");
            p.ModifiedUtc = CmpTime.AddDays(1);
            T.True(r.Find(false, p) != null, "pasta com outra data continua marcada");
        }

        public static void Compare_Refresh_MarksWhatChangedOnEitherSide()
        {
            var left = new List<Item> { CmpFile("a", 5, CmpTime), CmpFile("b", 5, CmpTime), CmpFile("so-esq", 1, CmpTime), CmpFile(".oculto", 1, CmpTime, ItemFlags.Hidden) };
            var right = new List<Item> { CmpFile("a", 5, CmpTime), CmpFile("b", 5, CmpTime), CmpFile("so-dir", 1, CmpTime) };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            r.Refresh(true, left);
            r.Refresh(false, right);
            T.Eq(0, r.ChangedSince, "nada mudou (o oculto deixado de fora não conta como novo)");
            T.True(!r.Summary().Contains("mud"), "resumo sem aviso");

            // "a" mudou à direita: a marca some dos dois lados, mesmo com o item da esquerda intacto
            var right2 = new List<Item> { CmpFile("a", 9, CmpTime.AddMinutes(1)), CmpFile("b", 5, CmpTime), CmpFile("so-dir", 1, CmpTime) };
            r.Refresh(false, right2);
            T.True(r.Find(true, left[0]) == null, "esquerda: 'a' não é mais mostrado como igual");
            T.True(r.Find(false, right2[0]) == null, "direita: 'a' sem marca");
            T.True(r.Find(true, left[1]) != null, "'b' continua marcado");
            T.Eq(1, r.ChangedSince, "um item mudou");
            T.True(r.Summary().EndsWith("1 item mudou" + FolderCompare.TextChangedSince, StringComparison.Ordinal), "o resumo avisa: " + r.Summary());
            T.True(!r.NamesToSelect(true).Contains("a"), "linha velha não entra na seleção");

            // voltou a ser o que era: a marca volta
            r.Refresh(false, right);
            T.True(r.Find(true, left[0]) != null, "de volta ao que era: marcado de novo");
            T.Eq(0, r.ChangedSince, "nada mudou");

            // "so-esq" foi copiado para a direita: deixou de ser "só aqui"
            var right3 = new List<Item>(right) { CmpFile("SO-ESQ", 1, CmpTime) };
            r.Refresh(false, right3);
            T.True(r.Find(true, left[2]) == null, "o que apareceu do outro lado perde a marca de 'só aqui'");
            T.Eq(1, r.ChangedSince, "um nome mudou: a linha velha e o item que apareceu são o mesmo nome, contado uma vez");
            r.Refresh(false, new List<Item>(right3) { CmpFile("outro-novo", 1, CmpTime) });
            T.Eq(2, r.ChangedSince, "mais um item novo, sem linha");
            T.True(r.Summary().Contains("2 itens mudaram"), "plural: " + r.Summary());

            // "b" sumiu da esquerda
            r.Refresh(false, right);
            r.Refresh(true, new List<Item> { left[0], left[2], left[3] });
            T.True(r.Find(false, right[1]) == null, "o par de quem sumiu perde a marca de 'igual'");
            T.Eq(1, r.ChangedSince, "um item mudou");
            T.Eq("1 só aqui", r.SideNote(true), "a nota do painel não conta linhas velhas");
        }

        // ---- no disco de verdade ----

        public static void Compare_RealDisk_SizeDateAndContent()
        {
            string root = T.TempDir();
            string l = Path.Combine(root, "esquerda"), d = Path.Combine(root, "direita");
            Directory.CreateDirectory(Path.Combine(l, "subpasta"));
            Directory.CreateDirectory(Path.Combine(d, "subpasta"));
            File.WriteAllText(Path.Combine(l, "subpasta", "dentro.txt"), "não é olhado");
            var big = new byte[2 * Tuning.Block + 77];
            new Random(11).NextBytes(big);
            var big2 = (byte[])big.Clone();
            big2[big2.Length - 1] ^= 1;   // o último byte
            Action<string, string, byte[], DateTime> put = delegate(string dir, string name, byte[] data, DateTime utc)
            {
                string p = Path.Combine(dir, name);
                File.WriteAllBytes(p, data);
                File.SetLastWriteTimeUtc(p, utc);
            };
            put(l, "relatório.txt", CmpBytes("igual"), CmpTime);
            put(d, "relatório.txt", CmpBytes("igual"), CmpTime.AddSeconds(2));
            put(l, "grande.bin", big, CmpTime);
            put(d, "grande.bin", big2, CmpTime);
            put(l, "só-esquerda.txt", CmpBytes("x"), CmpTime);
            put(d, "só-direita.txt", CmpBytes("y"), CmpTime);
            put(l, "tamanho.txt", CmpBytes("um"), CmpTime);
            put(d, "tamanho.txt", CmpBytes("dois"), CmpTime);
            put(l, "oculto.txt", CmpBytes("x"), CmpTime);
            File.SetAttributes(Path.Combine(l, "oculto.txt"), FileAttributes.Hidden);

            FsLocation fs = FsLocation.Instance;
            CompareResult plain = FolderCompare.Run(fs, l, fs, d, new CompareOptions(), CancellationToken.None, null);
            T.Eq("Comparação por tamanho e data: 2 iguais · 1 diferente · 1 só à esquerda · 1 só à direita · 1 pasta", plain.Summary(), "por tamanho e data");
            T.Eq(CompareState.Same, CmpRow(plain, "grande.bin").State, "mesmo tamanho e data: igual sem ler");
            T.Eq(CompareState.Folder, CmpRow(plain, "subpasta").State, "subpasta dos dois lados, sem olhar dentro");

            int blocks = BlockPool.Outstanding;
            CompareResult content = FolderCompare.Run(fs, l, fs, d, new CompareOptions { Content = true, ShowHidden = true }, CancellationToken.None, new CompareProgress());
            T.Eq("Comparação por conteúdo: 1 igual · 2 diferentes · 2 só à esquerda · 1 só à direita · 1 pasta", content.Summary(), "por conteúdo, com os ocultos");
            T.Eq(CompareWhy.Content, CmpRow(content, "grande.bin").Why, "um byte diferente no fim de um arquivo de mais de um bloco");
            T.Eq(CompareState.OnlyLeft, CmpRow(content, "oculto.txt").State, "o oculto entra com os ocultos à mostra");
            T.Eq(blocks, BlockPool.Outstanding, "nenhum bloco ficou para trás");

            // o painel mostra os itens da própria listagem: as marcas casam com eles
            foreach (Item it in CmpList(fs, l)) T.True(content.Find(true, it) != null, "marca para " + it.Name);
            content.Refresh(true, CmpList(fs, l));
            content.Refresh(false, CmpList(fs, d));
            T.Eq(0, content.ChangedSince, "nada mudou no disco");
            // um arquivo aberto sem compartilhamento não pode ser lido: não comparado, nunca igual
            put(l, "preso.bin", CmpBytes("12345"), CmpTime);
            put(d, "preso.bin", CmpBytes("12345"), CmpTime);
            using (new FileStream(Path.Combine(d, "preso.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                CompareResult locked = FolderCompare.Run(fs, l, fs, d, new CompareOptions { Content = true }, CancellationToken.None, null);
                T.Eq(CompareState.NotCompared, CmpRow(locked, "preso.bin").State, "arquivo preso por outro programa");
                T.Eq(CompareWhy.ReadFailed, CmpRow(locked, "preso.bin").Why, "motivo: a leitura falhou");
            }
        }

        public static void Compare_TwentyThousandItems_OneRowPerName()
        {
            var left = new List<Item>(20000);
            var right = new List<Item>(20000);
            for (int i = 0; i < 20000; i++)
            {
                left.Add(CmpFile("arquivo" + i + ".dat", i, CmpTime));
                if (i % 4 != 0) right.Add(CmpFile("ARQUIVO" + i + ".dat", i % 10 == 1 ? i + 1 : i, CmpTime));
            }
            right.Add(CmpFile("extra.dat", 1, CmpTime));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            r.Refresh(true, left);
            r.Refresh(false, right);
            T.Eq(20001, r.Rows.Count, "linhas");
            T.Eq(5000, r.OnlyLeft, "só à esquerda");
            T.Eq(1, r.OnlyRight, "só à direita");
            T.Eq(r.Same + r.Different, 15000, "pares");
            T.Eq(0, r.ChangedSince, "nada mudou");
            T.True(clock.ElapsedMilliseconds < 5000, "20.000 itens em " + clock.ElapsedMilliseconds + " ms");
        }

        // ---- correções da revisão ----

        public static void Compare_Hidden_DoNotMakeVisibleNamesAmbiguous()
        {
            // dois ocultos que só diferem em maiúsculas, escondidos, não tornam repetido o nome de um item à vista
            var left = new List<Item> { CmpFile("arquivo.txt", 5, CmpTime), CmpFile("ARQUIVO.txt", 7, CmpTime, ItemFlags.Hidden) };
            var right = new List<Item> { CmpFile("arquivo.txt", 5, CmpTime) };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions { ShowHidden = false });
            T.Eq(1, r.Rows.Count, "o oculto fica fora");
            T.Eq(CompareState.Same, r.Rows[0].State, "o par à vista é comparado");
            T.Eq(1, r.HiddenSkipped, "um oculto deixado de fora");

            var left2 = new List<Item> { CmpFile("a.txt", 5, CmpTime, ItemFlags.Hidden), CmpFile("A.TXT", 5, CmpTime, ItemFlags.Hidden) };
            CompareResult r2 = FolderCompare.Match(left2, new List<Item> { CmpFile("a.txt", 5, CmpTime) }, new CompareOptions { ShowHidden = false });
            T.Eq(1, r2.Rows.Count, "uma linha: o item à vista da direita");
            T.Eq(CompareWhy.HiddenPair, r2.Rows[0].Why, "o par está oculto: não comparado por isso, não por nome repetido");
            T.Eq(1, r2.HiddenSkipped, "o outro oculto fica de fora");

            // com os ocultos à mostra a ambiguidade é de verdade
            CompareResult all = FolderCompare.Match(left, right, new CompareOptions { ShowHidden = true });
            T.Eq(CompareState.Same, CmpRow(all, "arquivo.txt").State, "o nome exato casa");
            T.Eq(CompareWhy.DuplicateName, CmpRow(all, "ARQUIVO.txt").Why, "o outro, sem par exato, não é comparado");
        }

        public static void Compare_CaseSensitiveFolder_PairsByExactName()
        {
            // pasta que diferencia maiúsculas dos dois lados: cada nome casa com o mesmo nome, letra por letra
            var left = new List<Item> { CmpFile("Arquivo.txt", 5, CmpTime), CmpFile("arquivo.txt", 8, CmpTime) };
            var right = new List<Item> { CmpFile("arquivo.txt", 8, CmpTime), CmpFile("Arquivo.txt", 6, CmpTime) };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions());
            T.Eq(2, r.Rows.Count, "dois pares");
            T.Eq(CompareState.Different, CmpRow(r, "Arquivo.txt").State, "Arquivo.txt com Arquivo.txt");
            T.Eq(CompareState.Same, CmpRow(r, "arquivo.txt").State, "arquivo.txt com arquivo.txt");
            T.Eq(0, r.NotCompared, "nenhum fica sem comparar");
            T.True(ReferenceEquals(r.Find(true, left[1]), r.Find(false, right[0])), "os dois painéis chegam à mesma linha");
        }

        public static void Compare_Content_FileChangedWhileReading_IsNotCompared()
        {
            Func<MemLocation> make = delegate
            {
                MemLocation mem = CmpMem();
                foreach (string n in new[] { "a.bin", "b.bin", "c.bin", "d.bin" })
                {
                    mem.AddFile(CmpLeft + "\\" + n, CmpBytes("1234567890"), CmpTime);
                    mem.AddFile(CmpRight + "\\" + n, CmpBytes("1234567890"), CmpTime);
                }
                return mem;
            };
            MemLocation m = make();
            CompareResult r = FolderCompare.Match(CmpList(m, CmpLeft), CmpList(m, CmpRight), new CompareOptions { Content = true });
            T.Eq(4, r.Pending.Count, "quatro pares a ler");
            // depois da listagem e antes da leitura:
            // a: os dois lados truncados do mesmo jeito (o resumo do que sobrou é igual)
            m.AddFile(CmpLeft + @"\a.bin", CmpBytes("12345"), CmpTime);
            m.AddFile(CmpRight + @"\a.bin", CmpBytes("12345"), CmpTime);
            // b: um lado trocado por outro arquivo do mesmo tamanho, com outra data
            m.AddFile(CmpRight + @"\b.bin", CmpBytes("abcdefghij"), CmpTime.AddMinutes(1));
            // c: um lado regravado com o mesmo conteúdo e outra data: o resumo bate, mas já não é o item listado
            m.AddFile(CmpLeft + @"\c.bin", CmpBytes("1234567890"), CmpTime.AddMinutes(1));
            FolderCompare.ReadContent(r, m, m, new CompareOptions { Content = true }, CancellationToken.None, null);
            r.Count();
            foreach (string n in new[] { "a.bin", "b.bin", "c.bin" })
            {
                T.Eq(CompareState.NotCompared, CmpRow(r, n).State, n + ": mudou depois da listagem");
                T.Eq(CompareWhy.ChangedInRead, CmpRow(r, n).Why, "motivo de " + n);
            }
            T.Eq(CompareState.Same, CmpRow(r, "d.bin").State, "o que não mudou é comparado");
            T.Eq("não comparado · mudou durante a leitura", FolderCompare.Label(CmpRow(r, "a.bin"), true), "a marca");
            T.Eq(3, r.NotCompared, "não comparados");

            // sumiu depois de lido (o Stat de depois não o encontra)
            MemLocation m2 = make();
            CompareResult r2 = FolderCompare.Match(CmpList(m2, CmpLeft), CmpList(m2, CmpRight), new CompareOptions { Content = true });
            Item gone = CmpRow(r2, "a.bin").Right;
            CmpRow(r2, "a.bin").Right = new Item { Name = gone.Name, Path = gone.Path, Size = gone.Size, ModifiedUtc = gone.ModifiedUtc.AddSeconds(5) };
            FolderCompare.ReadContent(r2, m2, m2, new CompareOptions { Content = true }, CancellationToken.None, null);
            T.Eq(CompareWhy.ChangedInRead, CmpRow(r2, "a.bin").Why, "a data de agora não é a da listagem");
            T.Eq(CompareState.Same, CmpRow(r2, "b.bin").State, "os outros seguem");
        }

        public static void Compare_Refresh_HiddenFlagsAndCaseRename()
        {
            var left = new List<Item> { CmpFile("a", 5, CmpTime), CmpFile("config.ini", 1, CmpTime, ItemFlags.Hidden), CmpFile("Nome.txt", 2, CmpTime) };
            var right = new List<Item> { CmpFile("a", 5, CmpTime), CmpFile("Nome.txt", 2, CmpTime) };
            CompareResult r = FolderCompare.Match(left, right, new CompareOptions { ShowHidden = false });
            r.Refresh(true, left);
            r.Refresh(false, right);
            T.Eq(0, r.ChangedSince, "nada mudou");

            // o oculto deixado de fora ficou à vista: é um item que a comparação não viu
            var shown = new List<Item> { left[0], CmpFile("config.ini", 1, CmpTime), left[2] };
            r.Refresh(true, shown);
            T.Eq(1, r.ChangedSince, "o que deixou de ser oculto conta como mudança");
            T.True(r.Find(true, shown[1]) == null, "e não tem marca");
            r.Refresh(true, left);
            T.Eq(0, r.ChangedSince, "oculto de novo: nada mudou");

            // um item comparado passou a oculto: o "igual" do par não vale mais com os ocultos escondidos
            var hidden = new List<Item> { CmpFile("a", 5, CmpTime, ItemFlags.Hidden), left[1], left[2] };
            r.Refresh(true, hidden);
            T.True(r.Find(false, right[0]) == null, "o par do que ficou oculto perde a marca");
            T.Eq(1, r.ChangedSince, "um item mudou");
            r.Refresh(true, left);

            // mudou só as maiúsculas do nome: um nome mudou, contado uma vez
            var renamed = new List<Item> { left[0], left[1], CmpFile("NOME.TXT", 2, CmpTime) };
            r.Refresh(true, renamed);
            T.Eq(1, r.ChangedSince, "renomear só as maiúsculas conta uma mudança, não duas");
            T.True(r.Find(false, right[1]) == null, "a linha do nome antigo não é mais mostrada");

            // com os ocultos à mostra, virar oculto não muda o que a comparação disse
            CompareResult all = FolderCompare.Match(left, right, new CompareOptions { ShowHidden = true });
            all.Refresh(true, hidden);
            all.Refresh(false, right);
            T.Eq(0, all.ChangedSince, "com os ocultos à mostra, o atributo não importa");
        }
    }
}
