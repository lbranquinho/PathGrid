using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime SrTime = new DateTime(2024, 5, 2, 10, 0, 0, DateTimeKind.Utc);
        const string SrRoot = @"M:\busca";

        // ---- apoio ----

        static SearchPattern SrPattern(string text)
        {
            string error;
            SearchPattern p = SearchPattern.Parse(text, out error);
            T.True(p != null, "o texto serve: " + text + " (" + error + ")");
            return p;
        }

        static void SrFile(MemLocation m, string relative)
        {
            m.AddFile(SrRoot + "\\" + relative, new byte[] { 1 }, SrTime);
        }

        // Roda a busca inteira e devolve os caminhos achados, a partir da pasta da busca, em ordem alfabética.
        static List<string> SrRun(ILocation loc, string root, string text, bool hidden, SearchProgress progress)
        {
            var found = new List<string>();
            FolderSearch.Run(loc, root, SrPattern(text), hidden, progress, delegate(IList<Item> hits)
            {
                T.True(hits.Count > 0, "nunca um grupo vazio");
                foreach (Item it in hits) found.Add(it.Path.Substring(root.Length + 1));
            }, null, CancellationToken.None);
            found.Sort(StringComparer.Ordinal);
            return found;
        }

        static string SrJoin(List<string> found) { return string.Join("|", found); }

        // ---- o que se procura ----

        public static void Search_Pattern_Contains_IgnoresCaseAndAccents()
        {
            SearchPattern p = SrPattern("relatorio");
            T.True(!p.Wildcards, "sem coringa: contém");
            T.True(p.Matches("Relatório final.docx"), "maiúscula e acento no nome");
            T.True(p.Matches("meu-RELATORIO.txt"), "no meio do nome");
            T.True(!p.Matches("relato.txt"), "só parte do texto não basta");
            SearchPattern accented = SrPattern("AÇÃO");
            T.True(accented.Matches("acao.txt"), "acento e maiúscula no que se procura");
            T.True(accented.Matches("Reação química.pdf"), "contém, com acento dos dois lados");
            T.True(SrPattern("  foto ").Matches("Foto1.jpg"), "os espaços das pontas não contam");
            T.Eq("foto", SrPattern("  foto ").Text, "o texto guardado é o digitado sem as pontas");
            T.True(SrPattern(".txt").Matches("a.TXT"), "a extensão também é parte do nome");
            T.True(!p.Matches(""), "nome vazio");
            T.True(!p.Matches(null), "nome nulo");
        }

        public static void Search_Pattern_Wildcards_MatchWholeName()
        {
            T.True(SrPattern("*.txt").Wildcards, "com coringa");
            T.True(SrPattern("*.txt").Matches("notas.TXT"), "*.txt");
            T.True(!SrPattern("*.txt").Matches("notas.txt.bak"), "o nome inteiro tem de casar");
            T.True(SrPattern("rel*").Matches("Relatório.docx"), "começa com");
            T.True(!SrPattern("rel*").Matches("o relatório.docx"), "rel* não é contém");
            T.True(SrPattern("foto?.jpg").Matches("foto1.jpg"), "? vale um caractere");
            T.True(!SrPattern("foto?.jpg").Matches("foto10.jpg"), "? não vale dois");
            T.True(!SrPattern("foto?.jpg").Matches("foto.jpg"), "? não vale nenhum");
            T.True(SrPattern("a*b*c").Matches("aXXbYYc"), "dois asteriscos");
            T.True(SrPattern("a*b*c").Matches("abc"), "asterisco vale vazio");
            T.True(!SrPattern("a*b*c").Matches("aXXbYY"), "falta o fim");
            T.True(SrPattern("*").Matches("qualquer coisa"), "* casa tudo");
            T.True(SrPattern("?").Matches("x"), "? sozinho");
            T.True(!SrPattern("?").Matches("xy"), "? sozinho não casa dois");
            T.True(SrPattern("**a**").Matches("banana"), "asteriscos seguidos");
        }

        public static void Search_Pattern_Wildcards_IgnoreCaseAndAccents()
        {
            T.True(SrPattern("CORA??O*").Matches("coração partido.mp3"), "? casa a letra acentuada como uma só");
            T.True(SrPattern("*ção.pdf").Matches("Apresentacao.PDF"), "acento no molde, nome sem acento");
            T.True(SrPattern("á*").Matches("Agua.txt"), "acento só no molde");
        }

        // Como no Windows: "*.*" casa também o nome sem ponto, e "nome.*" casa "nome".
        public static void Search_Pattern_DotStar_MatchesNamesWithoutExtension()
        {
            T.True(SrPattern("*.*").Matches("LEIAME"), "*.* casa nome sem extensão");
            T.True(SrPattern("*.*").Matches("a.b"), "*.* casa nome com extensão");
            T.True(SrPattern("leiame.*").Matches("Leiame"), "nome.* casa o nome sem extensão");
            T.True(SrPattern("leiame.*").Matches("leiame.md"), "nome.* casa o nome com extensão");
            T.True(!SrPattern("leiame.*").Matches("leiame2"), "nome.* não casa outro nome");
        }

        // Um molde cheio de asteriscos contra um nome longo que quase casa não pode demorar (sem recursão).
        public static void Search_Pattern_ManyStars_IsFast()
        {
            SearchPattern p = SrPattern("*a*a*a*a*a*a*a*a*a*a*b");
            string name = new string('a', 250);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 200; i++) T.True(!p.Matches(name), "não casa");
            T.True(sw.ElapsedMilliseconds < 2000, "200 nomes de 250 letras em " + sw.ElapsedMilliseconds + " ms");
        }

        public static void Search_Pattern_Rejects_EmptyAndForbidden()
        {
            string error;
            T.True(SearchPattern.Parse("", out error) == null, "vazio");
            T.Eq(SearchRules.TextEmpty, error, "motivo do vazio");
            T.True(SearchPattern.Parse("   ", out error) == null, "só espaços");
            T.Eq(SearchRules.TextEmpty, error, "motivo de só espaços");
            T.True(SearchPattern.Parse(null, out error) == null, "nulo");
            foreach (string bad in new[] { @"a\b", "a/b", "c:", "a\"b", "a<b", "a>b", "a|b" })
            {
                T.True(SearchPattern.Parse(bad, out error) == null, "recusa " + bad);
                T.Eq(SearchRules.TextBadChars, error, "motivo de " + bad);
            }
            T.True(SearchPattern.Parse("a.b (1) [x] #1 & ç", out error) != null, "o resto dos sinais vale");
            T.Eq(null, error, "sem motivo quando serve");
        }

        // ---- a busca ----

        public static void Search_Run_FindsFilesAndFolders_InSubfolders()
        {
            var m = new MemLocation();
            SrFile(m, "nota.txt");
            SrFile(m, "outro.doc");
            SrFile(m, @"a\Nota fiscal.pdf");
            SrFile(m, @"a\b\c\anotação.txt");
            SrFile(m, @"a\b\vazio.bin");
            m.AddDir(SrRoot + @"\z\Notas");            // uma pasta também é resultado
            SrFile(m, @"z\Notas\dentro.txt");
            var p = new SearchProgress();
            List<string> found = SrRun(m, SrRoot, "nota", false, p);
            T.Eq(@"a\Nota fiscal.pdf|a\b\c\anotação.txt|nota.txt|z\Notas", SrJoin(found), "achados em todos os níveis");
            T.Eq(4, p.Matches, "contagem de resultados");
            T.Eq(6, p.FoldersSeen, "pastas vistas: a raiz, a, a\\b, a\\b\\c, z, z\\Notas");
            T.Eq(0, p.FoldersSkipped, "nenhuma pulada");
            T.True(!p.Truncated, "não parou no limite");
        }

        public static void Search_Run_Wildcards_FromRoot()
        {
            var m = new MemLocation();
            SrFile(m, "a.txt");
            SrFile(m, @"x\b.TXT");
            SrFile(m, @"x\b.txt.bak");
            SrFile(m, @"x\y\c.md");
            T.Eq(@"a.txt|x\b.TXT", SrJoin(SrRun(m, SrRoot, "*.txt", false, new SearchProgress())), "*.txt");
            T.Eq(@"x\b.TXT|x\b.txt.bak", SrJoin(SrRun(m, SrRoot, "b.*", false, new SearchProgress())), "b.*");
            T.Eq("", SrJoin(SrRun(m, SrRoot, "nada*", false, new SearchProgress())), "nenhum resultado não é erro");
        }

        // Junção e link simbólico de pasta: aparecem como resultado, mas o que há dentro não é percorrido.
        public static void Search_Run_DoesNotFollowDirLinks()
        {
            var m = new MemLocation();
            SrFile(m, @"real\alvo.txt");
            SrFile(m, @"link-alvo\alvo.txt");
            SrFile(m, @"link-alvo\fundo\alvo.txt");
            m.SetFlags(SrRoot + @"\link-alvo", ItemFlags.DirLink);
            var p = new SearchProgress();
            List<string> found = SrRun(m, SrRoot, "alvo", false, p);
            T.Eq(@"link-alvo|real\alvo.txt", SrJoin(found), "o link é achado pelo nome; o conteúdo dele não");
            T.Eq(2, p.FoldersSeen, "só a raiz e a pasta de verdade foram listadas");
            T.Eq(0, p.FoldersSkipped, "link não é pasta pulada");
        }

        // Pasta sem permissão: pulada e contada; o resto da busca continua.
        public static void Search_Run_UnreadableFolder_IsSkippedAndCounted()
        {
            var m = new MemLocation();
            SrFile(m, @"antes\doc.txt");
            SrFile(m, @"fechada\doc.txt");
            SrFile(m, @"fechada\sub\doc.txt");
            SrFile(m, @"depois\doc.txt");
            SrFile(m, @"depois\outra-fechada\doc.txt");
            m.FailList(SrRoot + @"\fechada");
            m.FailList(SrRoot + @"\depois\outra-fechada");
            var p = new SearchProgress();
            List<string> found = SrRun(m, SrRoot, "doc", false, p);
            T.Eq(@"antes\doc.txt|depois\doc.txt", SrJoin(found), "o que dava para ler foi achado");
            T.Eq(2, p.FoldersSkipped, "duas puladas");
            T.Eq(3, p.FoldersSeen, "a raiz, antes e depois");
            IList<string> skipped = p.SkippedPaths;
            T.Eq(2, skipped.Count, "as puladas ficam guardadas");
            T.True(skipped[0].StartsWith(SrRoot + @"\", StringComparison.OrdinalIgnoreCase), "com o caminho: " + skipped[0]);
        }

        public static void Search_Run_UnreadableRoot_IsSkippedNotThrown()
        {
            var m = new MemLocation();
            SrFile(m, "doc.txt");
            m.FailList(SrRoot);
            var p = new SearchProgress();
            T.Eq("", SrJoin(SrRun(m, SrRoot, "doc", false, p)), "nada achado");
            T.Eq(1, p.FoldersSkipped, "a própria pasta da busca conta como pulada");
            T.Eq(0, p.FoldersSeen, "nenhuma vista");
            var gone = new SearchProgress();
            T.Eq("", SrJoin(SrRun(m, @"M:\nao-existe", "doc", false, gone)), "pasta que não existe");
            T.Eq(1, gone.FoldersSkipped, "também é pulada, sem lançar");
        }

        // Os ocultos seguem o filtro do painel: fora dele, não são resultado e as pastas ocultas não são percorridas.
        public static void Search_Run_Hidden_FollowsFilter()
        {
            var m = new MemLocation();
            SrFile(m, "visto.log");
            SrFile(m, "oculto.log");
            SrFile(m, @"sistema\dentro.log");
            SrFile(m, @"normal\dentro.log");
            m.SetFlags(SrRoot + @"\oculto.log", ItemFlags.Hidden);
            m.SetFlags(SrRoot + @"\sistema", ItemFlags.System);
            var off = new SearchProgress();
            T.Eq(@"normal\dentro.log|visto.log", SrJoin(SrRun(m, SrRoot, "*.log", false, off)), "sem os ocultos");
            T.Eq(2, off.FoldersSeen, "a pasta de sistema não foi percorrida");
            T.Eq(0, off.FoldersSkipped, "e não conta como pulada");
            var on = new SearchProgress();
            T.Eq(@"normal\dentro.log|oculto.log|sistema\dentro.log|visto.log", SrJoin(SrRun(m, SrRoot, "*.log", true, on)), "com os ocultos");
            T.Eq(3, on.FoldersSeen, "todas percorridas");
        }

        // O temporário de uma cópia em andamento é tratado como oculto, como na lista do painel.
        public static void Search_Run_TempNames_AreHidden()
        {
            var m = new MemLocation();
            string temp = "video.mp4.~pg-" + Guid.NewGuid().ToString("N") + ".tmp";
            T.True(PathUtil.IsTempName(temp), "nome de temporário: " + temp);
            SrFile(m, temp);
            SrFile(m, "video.mp4");
            T.Eq("video.mp4", SrJoin(SrRun(m, SrRoot, "video", false, new SearchProgress())), "o temporário fica fora");
            var hits = new List<Item>();
            FolderSearch.Run(m, SrRoot, SrPattern("video"), true, new SearchProgress(),
                delegate(IList<Item> h) { hits.AddRange(h); }, null, CancellationToken.None);
            T.Eq(2, hits.Count, "com os ocultos à vista ele aparece");
            foreach (Item it in hits)
                if (it.Name == temp) T.True((it.Flags & ItemFlags.Hidden) != 0, "marcado como oculto");
        }

        public static void Search_Run_Cancel_ThrowsAndKeepsWhatWasFound()
        {
            var m = new MemLocation();
            for (int i = 0; i < 20; i++) SrFile(m, "p" + i.ToString("00") + @"\achado.txt");
            var cts = new CancellationTokenSource();
            var p = new SearchProgress();
            int got = 0;
            T.Throws<OperationCanceledException>(delegate
            {
                FolderSearch.Run(m, SrRoot, SrPattern("achado"), false, p,
                    delegate(IList<Item> hits) { got += hits.Count; if (got == 3) cts.Cancel(); }, null, cts.Token);
            }, "cancelada no meio");
            T.Eq(3, got, "parou logo depois do cancelamento");
            T.Eq(3, p.Matches, "o que foi entregue continua contado");
            T.True(p.FoldersSeen < 21, "não percorreu tudo: " + p.FoldersSeen);
            T.Eq(0, p.FoldersSkipped, "cancelar não vira pasta pulada");
            var before = new CancellationTokenSource();
            before.Cancel();
            T.Throws<OperationCanceledException>(delegate
            {
                FolderSearch.Run(m, SrRoot, SrPattern("achado"), false, new SearchProgress(), null, null, before.Token);
            }, "já cancelada ao começar");
        }

        // tick roda uma vez por pasta, achando ou não: é ele que solta os resultados juntados e mostra o andamento.
        public static void Search_Run_Tick_OncePerFolder()
        {
            var m = new MemLocation();
            SrFile(m, @"a\x.txt");
            SrFile(m, @"b\y.txt");
            m.AddDir(SrRoot + @"\vazia");
            m.FailList(SrRoot + @"\b");
            int ticks = 0;
            var p = new SearchProgress();
            FolderSearch.Run(m, SrRoot, SrPattern("nada-casa"), false, p, null, delegate { ticks++; }, CancellationToken.None);
            T.Eq(4, ticks, "raiz, a, b (pulada) e vazia");
            T.Eq(3, p.FoldersSeen, "vistas");
            T.Eq(1, p.FoldersSkipped, "pulada");
        }

        // Um erro lançado por quem recebe os achados (found) ou o andamento (tick) é falha da busca: sai dela como veio e
        // não vira "pasta pulada". Só a falha da listagem conta como pulada.
        public static void Search_Run_CallbackErrors_FailTheSearch_NotSkipped()
        {
            var m = new MemLocation();
            SrFile(m, @"a\achado.txt");
            SrFile(m, @"b\achado.txt");
            m.FailList(SrRoot + @"\fechada-antes");
            m.AddDir(SrRoot + @"\fechada-antes");
            var p = new SearchProgress();
            int calls = 0;
            T.Throws<InvalidOperationException>(delegate
            {
                FolderSearch.Run(m, SrRoot, SrPattern("achado"), false, p,
                    delegate(IList<Item> hits) { calls++; throw new InvalidOperationException("erro de quem recebe"); }, null, CancellationToken.None);
            }, "o erro de found sai da busca");
            T.Eq(1, calls, "a busca parou no primeiro erro");
            T.Eq(0, p.FoldersSkipped, "não foi contado como pasta pulada");
            T.Eq(0, p.SkippedPaths.Count, "nem guardado entre as puladas");

            var q = new SearchProgress();
            int ticks = 0;
            T.Throws<ArgumentException>(delegate
            {
                FolderSearch.Run(m, SrRoot, SrPattern("achado"), false, q, null,
                    delegate { ticks++; if (ticks == 2) throw new ArgumentException("erro do andamento"); }, CancellationToken.None);
            }, "o erro de tick sai da busca");
            T.Eq(2, ticks, "parou no erro");
            T.Eq(0, q.FoldersSkipped, "também não é pasta pulada");

            // a falha da listagem continua sendo pulada, com found funcionando
            var r = new SearchProgress();
            T.Eq(@"a\achado.txt|b\achado.txt", SrJoin(SrRun(m, SrRoot, "achado", false, r)), "os achados");
            T.Eq(1, r.FoldersSkipped, "a pasta que não lista é a única pulada");

            // cancelar de dentro de found continua sendo cancelamento
            var cts = new CancellationTokenSource();
            T.Throws<OperationCanceledException>(delegate
            {
                FolderSearch.Run(m, SrRoot, SrPattern("achado"), false, new SearchProgress(),
                    delegate(IList<Item> hits) { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); }, null, cts.Token);
            }, "cancelamento lançado por found");
        }

        // No limite de resultados a busca para e diz que parou; nada além do limite é entregue.
        public static void Search_Run_Limit_StopsAndFlags()
        {
            // mais itens que o limite, numa pasta só e numa segunda que não chega a ser vista
            int total = Tuning.SearchMaxResults + 500;
            var big = new BigFolder(SrRoot, total);
            var p = new SearchProgress();
            int got = 0, ticks = 0;
            FolderSearch.Run(big, SrRoot, SrPattern("item"), false, p, delegate(IList<Item> hits) { got += hits.Count; },
                delegate { ticks++; }, CancellationToken.None);
            T.Eq(Tuning.SearchMaxResults, got, "entregou exatamente o limite");
            T.Eq(Tuning.SearchMaxResults, p.Matches, "contou o limite");
            T.True(p.Truncated, "avisou que parou no limite");
            T.Eq(1, big.Listed, "a segunda pasta não foi listada");
            T.Eq(1, ticks, "o andamento foi avisado ao parar");
        }

        // Um local só com List: a pasta da busca tem "count" arquivos e uma subpasta com mais um.
        sealed class BigFolder : ILocation
        {
            readonly string _root;
            readonly int _count;
            public int Listed;

            public BigFolder(string root, int count) { _root = root; _count = count; }

            public void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct)
            {
                Listed++;
                if (!string.Equals(dir, _root, StringComparison.OrdinalIgnoreCase))
                {
                    onChunk(new List<Item> { new Item { Name = "item-fundo", Dir = dir } });
                    return;
                }
                onChunk(new List<Item> { new Item { Name = "sub", Dir = dir, Flags = ItemFlags.Directory } });
                var chunk = new List<Item>(Tuning.ListChunk);
                for (int i = 0; i < _count; i++)
                {
                    chunk.Add(new Item { Name = "item" + i, Dir = dir });
                    if (chunk.Count < Tuning.ListChunk) continue;
                    onChunk(chunk);
                    chunk = new List<Item>(Tuning.ListChunk);
                }
                if (chunk.Count > 0) onChunk(chunk);
            }

            public Item Stat(string path) { throw new NotSupportedException(); }
            public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false) { throw new NotSupportedException(); }
            public IWriter OpenWrite(string finalPath, long sizeHint) { throw new NotSupportedException(); }
            public void CreateDir(string path) { throw new NotSupportedException(); }
            public void Rename(string path, string newPath) { throw new NotSupportedException(); }
            public void DeletePermanent(string path) { throw new NotSupportedException(); }
            public void DeletePermanent(string path, Action checkpoint, Action<string> deleted) { throw new NotSupportedException(); }
            public void RemoveEmptyDir(string path) { throw new NotSupportedException(); }
            public string FileId(string path) { return null; }
            public string RealPath(string path) { return null; }
            public bool CanRecycle(string path) { return false; }
            public IList<string> Recycle(IList<string> paths) { throw new NotSupportedException(); }
            public void Restore(string token, string originalPath) { throw new NotSupportedException(); }
            public long FreeSpace(string path) { return -1; }
            public bool SameVolume(string a, string b) { return true; }
            public string VolumeOf(string path) { return null; }
            public string DeviceKey(string path) { return null; }
            public DeviceKind KindOf(string path) { return default(DeviceKind); }
            public bool IsOnline(string path) { return true; }
        }

        // No disco de verdade: uma junção que aponta para a própria pasta da busca não vira laço, e um resultado num
        // caminho com mais de 260 caracteres é achado.
        public static void Search_Fs_JunctionLoop_AndLongPath()
        {
            // dentro da pasta do projeto (bin), não na pasta temporária do sistema
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "busca-teste-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string link = Path.Combine(root, "volta");
            FsLocation fs = FsLocation.Instance;
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "sub"));
                File.WriteAllText(Path.Combine(root, "sub", "Agulha.txt"), "x");
                File.WriteAllText(Path.Combine(root, "palha.txt"), "x");
                string deep = Path.Combine(root, "fundo");
                while (deep.Length < 300) deep += "\\" + new string('p', 40);
                fs.CreateDir(deep + @"\agulha-funda");
                T.True((deep + @"\agulha-funda").Length > 260, "caminho longo de verdade");
                MakeJunction(link, root);
                var p = new SearchProgress();
                List<string> found = SrRun(fs, root, "agulha", false, p);
                T.Eq(2, found.Count, "cada um uma vez só (a junção não foi percorrida): " + SrJoin(found));
                T.True(found.Contains(@"sub\Agulha.txt"), "o arquivo");
                T.True(found.Exists(delegate(string f) { return f.EndsWith(@"\agulha-funda", StringComparison.Ordinal); }), "a pasta no caminho longo");
                T.Eq(0, p.FoldersSkipped, "nada pulado");
                var all = new SearchProgress();
                List<string> links = SrRun(fs, root, "volta", false, all);
                T.Eq("volta", SrJoin(links), "a junção aparece como resultado");
            }
            finally
            {
                // a junção sai primeiro, como folha, para a limpeza nunca descer por ela
                try { if (fs.Stat(link) != null) fs.DeletePermanent(link); } catch (Exception) { }
                try { if (fs.Stat(root) != null) fs.DeletePermanent(root); } catch (Exception) { }
            }
            T.True(!Directory.Exists(root), "a pasta de teste foi apagada");
        }

        // ---- textos e contas ----

        public static void Search_Rules_Status_Texts()
        {
            T.Eq("Buscando \u201Cfoto\u201D\u2026 0 resultados · 0 pastas vistas · 0 puladas",
                SearchRules.Status("foto", SearchState.Running, 0, 0, 0, false), "começando");
            T.Eq("Buscando \u201C*.txt\u201D\u2026 1 resultado · 1 pasta vista · 1 pulada",
                SearchRules.Status("*.txt", SearchState.Running, 1, 1, 1, false), "singular");
            T.Eq("Busca por \u201Cfoto\u201D concluída: 12 resultados · 1.340 pastas vistas · 2 puladas",
                SearchRules.Status("foto", SearchState.Done, 12, 1340, 2, false), "concluída");
            T.Eq("Busca por \u201Cfoto\u201D cancelada: 3 resultados · 7 pastas vistas · 0 puladas",
                SearchRules.Status("foto", SearchState.Cancelled, 3, 7, 0, false), "cancelada");
            T.True(SearchRules.Status("a", SearchState.Done, Tuning.SearchMaxResults, 5, 0, true).StartsWith("Busca por \u201Ca\u201D parou no limite: ", StringComparison.Ordinal),
                "parou no limite");
            var p = new SearchProgress();
            T.Eq(SearchRules.Status("x", SearchState.Running, 0, 0, 0, false), SearchRules.Status("x", SearchState.Running, p), "a partir do andamento");
        }

        public static void Search_Rules_RelativeFolder()
        {
            T.Eq(SearchRules.TextHere, SearchRules.RelativeFolder(@"D:\Fotos", @"D:\Fotos"), "a própria pasta");
            T.Eq(SearchRules.TextHere, SearchRules.RelativeFolder(@"D:\Fotos", @"d:\fotos\"), "sem diferenciar maiúsculas nem a barra do fim");
            T.Eq(@"2021\Praia", SearchRules.RelativeFolder(@"D:\Fotos", @"D:\Fotos\2021\Praia"), "subpasta");
            T.Eq("2021", SearchRules.RelativeFolder(@"D:\", @"D:\2021"), "busca na raiz da unidade");
            T.Eq(@"D:\Fotos2\x", SearchRules.RelativeFolder(@"D:\Fotos", @"D:\Fotos2\x"), "nome que só começa igual não é subpasta");
            T.Eq(@"E:\outro", SearchRules.RelativeFolder(@"D:\Fotos", @"E:\outro"), "fora da pasta: inteiro");
            var listed = new Item { Name = "a.txt", Dir = @"D:\Fotos\2021" };
            T.Eq(@"D:\Fotos\2021", SearchRules.FolderOf(listed), "item de listagem: a pasta guardada");
            var stored = new Item { Name = "a.txt", Path = @"D:\Fotos\2022\a.txt" };
            T.Eq(@"D:\Fotos\2022", SearchRules.FolderOf(stored), "item com o caminho inteiro");
        }

        public static void Search_Rules_RepeatedName()
        {
            var a = new Item { Name = "nota.txt", Dir = @"D:\a" };
            var b = new Item { Name = "NOTA.TXT", Dir = @"D:\b" };
            var c = new Item { Name = "outro.txt", Dir = @"D:\b" };
            T.Eq(null, SearchRules.RepeatedName(new List<Item> { a, c }), "nomes diferentes");
            T.Eq("NOTA.TXT", SearchRules.RepeatedName(new List<Item> { a, c, b }), "o mesmo nome em pastas diferentes, sem diferenciar maiúsculas");
            T.Eq(null, SearchRules.RepeatedName(new List<Item>()), "vazio");
            T.Eq(null, SearchRules.RepeatedName(null), "nulo");
            T.True(SearchRules.TextSameNames("nota.txt").Contains("nota.txt"), "a mensagem diz o nome");
        }

        // Nos resultados a coluna "Tipo" vira "Pasta": a chave Type ordena pela pasta do item, com o nome desempatando.
        public static void Search_Model_FolderAsType_SortsByFolder()
        {
            var items = new List<Item>
            {
                new Item { Name = "b.txt", Dir = @"D:\r\zeta" },
                new Item { Name = "a.txt", Dir = @"D:\r\Álbum" },
                new Item { Name = "c.txt", Dir = @"D:\r" },
                new Item { Name = "a.txt", Dir = @"D:\r\zeta" },
                new Item { Name = "pasta", Dir = @"D:\r\zeta", Flags = ItemFlags.Directory }
            };
            var m = new ListModel { Key = SortKey.Type, Ascending = true };
            m.Merge(ListModel.Prepare(items, SortKey.Type, true, false, true));
            var order = new List<string>();
            for (int i = 0; i < m.Count; i++) order.Add(SearchRules.RelativeFolder(@"D:\r", SearchRules.FolderOf(m[i])) + "/" + m[i].Name);
            T.Eq("zeta/pasta|" + SearchRules.TextHere + "/c.txt|Álbum/a.txt|zeta/a.txt|zeta/b.txt", string.Join("|", order), "pastas primeiro; depois por pasta e nome");
            // dois resultados com o mesmo nome continuam sendo dois itens
            m.Key = SortKey.Name;
            m.Apply();
            T.Eq(5, m.Count, "nenhum some ao ordenar por nome");
            T.Eq("a.txt", m[1].Name, "os dois a.txt ficam juntos");
            T.Eq("a.txt", m[2].Name, "os dois a.txt ficam juntos");
            T.True(!ReferenceEquals(m[1], m[2]), "e são itens diferentes");
        }
    }
}
