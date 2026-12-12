using PathGrid.Core;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static List<Item> FsListAll(string dir)
        {
            var all = new List<Item>();
            FsLocation.Instance.List(dir, chunk => all.AddRange(chunk), CancellationToken.None);
            return all;
        }

        static Item FsFind(List<Item> items, string name)
        {
            foreach (Item it in items) if (it.Name == name) return it;
            return null;
        }

        static void MakeJunction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit();
                T.Eq(0, p.ExitCode, "mklink /J");
            }
        }

        public static void Fs_List_ReturnsItemsInChunks()
        {
            string d = T.TempDir();
            for (int i = 0; i < 1300; i++) File.Create(Path.Combine(d, "f" + i + ".txt")).Dispose();
            int total = 0, chunks = 0, biggest = 0;
            FsLocation.Instance.List(d, chunk =>
            {
                chunks++;
                total += chunk.Count;
                if (chunk.Count > biggest) biggest = chunk.Count;
            }, CancellationToken.None);
            T.Eq(1300, total, "soma dos blocos");
            T.True(biggest <= Tuning.ListChunk, "nenhum bloco maior que ListChunk");
            T.True(chunks >= 3, "veio em blocos");
            T.Eq(d + "\\f7.txt", FsFind(FsListAll(d), "f7.txt").Path, "Path visível, sem prefixo longo");
        }

        public static void Fs_List_SetsFlags()
        {
            string d = T.TempDir();
            Directory.CreateDirectory(Path.Combine(d, "sub"));
            File.WriteAllText(Path.Combine(d, "oculto.txt"), "x");
            File.SetAttributes(Path.Combine(d, "oculto.txt"), FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(d, "leitura.txt"), "x");
            File.SetAttributes(Path.Combine(d, "leitura.txt"), FileAttributes.ReadOnly);
            File.WriteAllText(Path.Combine(d, "normal.txt"), "abc");
            try
            {
                List<Item> all = FsListAll(d);
                T.Eq(4, all.Count, "sem . e ..");
                T.Eq(ItemFlags.Directory, FsFind(all, "sub").Flags, "pasta");
                T.Eq(ItemFlags.Hidden, FsFind(all, "oculto.txt").Flags, "oculto");
                T.Eq(ItemFlags.ReadOnly, FsFind(all, "leitura.txt").Flags, "somente leitura");
                T.Eq(ItemFlags.None, FsFind(all, "normal.txt").Flags, "normal");
                T.Eq(3L, FsFind(all, "normal.txt").Size, "tamanho");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        public static void Fs_List_JunctionIsDirLink()
        {
            string d = T.TempDir();
            string target = Path.Combine(d, "alvo"), link = Path.Combine(d, "link");
            Directory.CreateDirectory(target);
            MakeJunction(link, target);
            Item it = FsFind(FsListAll(d), "link");
            T.Eq(ItemFlags.Directory | ItemFlags.DirLink, it.Flags, "junção");
            T.Eq(ItemFlags.Directory | ItemFlags.DirLink, FsLocation.Instance.Stat(link).Flags, "Stat da junção");
            FsLocation.Instance.DeletePermanent(link);
        }

        public static void Fs_List_MissingFolder_Throws()
        {
            string d = T.TempDir();
            T.Throws<DirectoryNotFoundException>(() => FsListAll(Path.Combine(d, "nada")), "pasta inexistente");
            int calls = 0;
            FsLocation.Instance.List(d, chunk => calls++, CancellationToken.None);
            T.Eq(0, calls, "pasta vazia não chama onChunk");
            File.WriteAllText(Path.Combine(d, "a"), "x");
            var cts = new CancellationTokenSource(); cts.Cancel();
            T.Throws<OperationCanceledException>(() => FsLocation.Instance.List(d, chunk => { }, cts.Token), "cancelado");
        }

        public static void Fs_Stat_Missing_ReturnsNull()
        {
            string d = T.TempDir();
            T.True(FsLocation.Instance.Stat(Path.Combine(d, "nada")) == null, "arquivo inexistente");
            T.True(FsLocation.Instance.Stat(Path.Combine(d, @"nada\mais")) == null, "pai inexistente");
        }

        public static void Fs_Stat_File_SizeAndTimes()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "cinco.bin");
            File.WriteAllBytes(f, new byte[] { 1, 2, 3, 4, 5 });
            var when = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(f, when);
            Item it = FsLocation.Instance.Stat(f);
            T.Eq(5L, it.Size, "tamanho");
            T.Eq(when, it.ModifiedUtc, "data de modificação");
            T.Eq(DateTimeKind.Utc, it.ModifiedUtc.Kind, "UTC");
            T.Eq("cinco.bin", it.Name, "nome");
            T.Eq(f, it.Path, "caminho");
            T.Eq(ItemFlags.None, it.Flags, "marcas");
            Item root = FsLocation.Instance.Stat(Path.GetPathRoot(d));
            T.True(root != null && root.IsDir, "raiz da unidade");
        }

        public static void Fs_LongPath_CreateListDelete()
        {
            string d = T.TempDir();
            string top = Path.Combine(d, "longo");
            string deep = top;
            while (deep.Length < 400) deep += "\\" + new string('p', 40);
            FsLocation.Instance.CreateDir(deep);
            T.True(FsLocation.Instance.Stat(deep).IsDir, "pasta funda criada");
            FsLocation.Instance.CreateDir(deep);   // já existe: não falha
            string f = Path.Combine(d, "arq.txt");
            File.WriteAllText(f, "conteudo");
            FsLocation.Instance.Rename(f, deep + "\\arq.txt");
            List<Item> all = FsListAll(deep);
            T.Eq(1, all.Count, "um item");
            T.Eq(deep + "\\arq.txt", all[0].Path, "caminho longo sem prefixo");
            T.Eq(8L, all[0].Size, "tamanho");
            FsLocation.Instance.DeletePermanent(top);
            T.True(FsLocation.Instance.Stat(top) == null, "árvore removida");
        }

        public static void Fs_NameWithTrailingDotAndUnicode()
        {
            string d = T.TempDir();
            string pasta = Path.Combine(d, "relatório. ");
            try
            {
                FsLocation.Instance.CreateDir(pasta);
                File.WriteAllText(Path.Combine(d, "日本語.txt"), "x");
                List<Item> all = FsListAll(d);
                T.True(FsFind(all, "relatório. ") != null && FsFind(all, "relatório. ").IsDir, "pasta com ponto e espaço no fim");
                T.True(FsFind(all, "日本語.txt") != null, "nome unicode");
                FsLocation.Instance.Rename(pasta, Path.Combine(d, "relatório 2. "));
                FsLocation.Instance.Rename(Path.Combine(d, "日本語.txt"), Path.Combine(d, "日本語 2.txt"));
                all = FsListAll(d);
                T.True(FsFind(all, "relatório 2. ") != null && FsFind(all, "relatório. ") == null, "pasta renomeada");
                T.True(FsFind(all, "日本語 2.txt") != null && FsFind(all, "日本語.txt") == null, "arquivo renomeado");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        public static void Fs_Rename_ToExisting_Throws()
        {
            string d = T.TempDir();
            string a = Path.Combine(d, "a.txt"), b = Path.Combine(d, "b.txt");
            File.WriteAllText(a, "AAA");
            File.WriteAllText(b, "BB");
            T.Throws<IOException>(() => FsLocation.Instance.Rename(a, b), "destino existe");
            T.Eq("AAA", File.ReadAllText(a), "origem intacta");
            T.Eq("BB", File.ReadAllText(b), "destino intacto");
            Directory.CreateDirectory(Path.Combine(d, "p"));
            T.Throws<IOException>(() => FsLocation.Instance.Rename(a, Path.Combine(d, "p")), "pasta com o nome");
            T.Eq("AAA", File.ReadAllText(a), "origem intacta 2");
        }

        public static void Fs_Rename_CaseOnly_Works()
        {
            string d = T.TempDir();
            File.WriteAllText(Path.Combine(d, "a.txt"), "x");
            FsLocation.Instance.Rename(Path.Combine(d, "a.txt"), Path.Combine(d, "A.TXT"));
            List<Item> all = FsListAll(d);
            T.Eq(1, all.Count, "um item");
            T.Eq("A.TXT", all[0].Name, "nome com caixa nova");
        }

        public static void Fs_CreateDir_OverFile_Throws()
        {
            string d = T.TempDir();
            File.WriteAllText(Path.Combine(d, "f"), "x");
            T.Throws<IOException>(() => FsLocation.Instance.CreateDir(Path.Combine(d, "f")), "arquivo com o nome");
            T.Eq("x", File.ReadAllText(Path.Combine(d, "f")), "arquivo intacto");
        }

        public static void Fs_DeletePermanent_ReadOnlyFile_Deleted()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "ro.txt");
            File.WriteAllText(f, "x");
            File.SetAttributes(f, FileAttributes.ReadOnly);
            FsLocation.Instance.DeletePermanent(f);
            T.True(!File.Exists(f), "apagado");
            FsLocation.Instance.DeletePermanent(f);   // inexistente: nada acontece
        }

        public static void Fs_DeletePermanent_TreeWithReadOnly_Deleted()
        {
            string d = T.TempDir();
            string top = Path.Combine(d, "arvore");
            string sub = Path.Combine(top, @"a\b");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(sub, "ro.txt"), "x");
            File.SetAttributes(Path.Combine(sub, "ro.txt"), FileAttributes.ReadOnly);
            File.WriteAllText(Path.Combine(top, "h.txt"), "x");
            File.SetAttributes(Path.Combine(top, "h.txt"), FileAttributes.Hidden | FileAttributes.ReadOnly);
            new DirectoryInfo(sub).Attributes |= FileAttributes.ReadOnly;
            FsLocation.Instance.DeletePermanent(top);
            T.True(!Directory.Exists(top), "árvore apagada");
            T.True(Directory.Exists(d), "pai continua");
        }

        public static void Fs_DeletePermanent_Junction_KeepsTargetContent()
        {
            string d = T.TempDir();
            string target = Path.Combine(d, "alvo");
            Directory.CreateDirectory(Path.Combine(target, "dentro"));
            File.WriteAllText(Path.Combine(target, "a.txt"), "x");
            File.WriteAllText(Path.Combine(target, @"dentro\b.txt"), "y");
            File.SetAttributes(Path.Combine(target, "a.txt"), FileAttributes.ReadOnly);

            string link = Path.Combine(d, "link");
            MakeJunction(link, target);
            FsLocation.Instance.DeletePermanent(link);
            T.True(FsLocation.Instance.Stat(link) == null, "junção removida");
            T.True(File.Exists(Path.Combine(target, "a.txt")) && File.Exists(Path.Combine(target, @"dentro\b.txt")), "conteúdo do alvo intacto");

            // junção dentro de uma árvore apagada: some só o link
            string tree = Path.Combine(d, "arvore");
            Directory.CreateDirectory(tree);
            File.WriteAllText(Path.Combine(tree, "c.txt"), "z");
            MakeJunction(Path.Combine(tree, "link"), target);
            FsLocation.Instance.DeletePermanent(tree);
            T.True(!Directory.Exists(tree), "árvore apagada");
            T.True(File.Exists(Path.Combine(target, "a.txt")) && File.Exists(Path.Combine(target, @"dentro\b.txt")), "alvo intacto após apagar a árvore");
            T.True((File.GetAttributes(Path.Combine(target, "a.txt")) & FileAttributes.ReadOnly) != 0, "atributo do alvo intacto");
            FsLocation.Instance.DeletePermanent(d);
        }

        // Uma subpasta vira junção para fora durante a pausa (entre a listagem da pasta e a descida nela): sai só o link,
        // e o que há no alvo fica.
        public static void Fs_DeletePermanent_SubfolderSwappedForJunctionDuringPause_TargetSurvives()
        {
            string d = T.TempDir();
            string fora = Path.Combine(d, "fora");
            Directory.CreateDirectory(fora);
            File.WriteAllText(Path.Combine(fora, "o1.txt"), "1");
            File.WriteAllText(Path.Combine(fora, "o2.txt"), "2");
            string tree = Path.Combine(d, "arvore");
            string sub = Path.Combine(tree, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(sub, "s.txt"), "s");
            File.WriteAllText(Path.Combine(tree, "z.txt"), "z");
            bool swapped = false;
            FsLocation.Instance.DeletePermanent(tree, delegate
            {
                if (swapped) return;
                swapped = true;   // a primeira pausa: a árvore já foi listada, nada dela saiu ainda
                Directory.Delete(sub, true);
                MakeJunction(sub, fora);
            }, null);
            T.True(swapped, "a troca aconteceu");
            T.True(!Directory.Exists(tree), "a árvore saiu");
            T.True(File.Exists(Path.Combine(fora, "o1.txt")) && File.Exists(Path.Combine(fora, "o2.txt")), "o alvo da junção ficou inteiro");
            FsLocation.Instance.DeletePermanent(d);
        }

        // A pasta que está sendo percorrida, e a de cima, ficam presas enquanto isso (pausas incluídas): renomear qualquer
        // uma delas para pôr uma junção no lugar falha, e o que há fora não é tocado, mesmo com os mesmos nomes.
        public static void Fs_DeletePermanent_FolderBeingWalked_CannotBeSwapped()
        {
            string d = T.TempDir();
            string fora = Path.Combine(d, "fora");
            Directory.CreateDirectory(fora);
            File.WriteAllText(Path.Combine(fora, "b.txt"), "de fora");
            File.WriteAllText(Path.Combine(fora, "c.txt"), "de fora");
            string tree = Path.Combine(d, "arvore");
            string sub = Path.Combine(tree, "sub");
            Directory.CreateDirectory(sub);
            foreach (string n in new[] { "a.txt", "b.txt", "c.txt" }) File.WriteAllText(Path.Combine(sub, n), n);
            File.WriteAllText(Path.Combine(tree, "z.txt"), "z");
            bool inside = false, tried = false;
            var refused = new List<string>();
            FsLocation.Instance.DeletePermanent(tree, delegate
            {
                if (!inside || tried) return;
                tried = true;   // a pausa no meio de sub: a.txt já saiu
                foreach (string dir in new[] { sub, tree })
                {
                    try { Directory.Move(dir, dir + "-velha"); }
                    catch (Exception) { refused.Add(PathUtil.Name(dir)); continue; }
                    MakeJunction(dir, fora);
                }
            }, delegate(string p) { if (p.EndsWith(@"sub\a.txt")) inside = true; });
            T.True(tried, "a pausa dentro de sub aconteceu");
            T.Eq("sub|arvore", string.Join("|", refused), "as duas pastas presas recusaram a troca");
            T.True(!Directory.Exists(tree), "a árvore saiu inteira");
            T.Eq("de fora", File.ReadAllText(Path.Combine(fora, "b.txt")), "fora: b.txt intacto");
            T.Eq("de fora", File.ReadAllText(Path.Combine(fora, "c.txt")), "fora: c.txt intacto");
            FsLocation.Instance.DeletePermanent(d);
        }

        // Parou dentro de uma pasta somente leitura (cancelado ou com erro): ela volta a ser somente leitura.
        public static void Fs_DeletePermanent_StoppedInsideReadOnlyFolder_GetsReadOnlyBack()
        {
            string d = T.TempDir();
            string ro = Path.Combine(d, "ro");
            Directory.CreateDirectory(ro);
            for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(ro, "f" + i + ".txt"), "x");
            File.SetAttributes(ro, FileAttributes.Directory | FileAttributes.ReadOnly);
            try
            {
                int calls = 0;
                T.Throws<OperationCanceledException>(() => FsLocation.Instance.DeletePermanent(ro, delegate
                {
                    if (++calls == 3) throw new OperationCanceledException();
                }, null), "cancelado");
                T.True((File.GetAttributes(ro) & FileAttributes.ReadOnly) != 0, "cancelado: somente leitura de novo");
                T.Eq(2, Directory.GetFiles(ro).Length, "dois saíram, dois ficaram");

                using (new FileStream(Path.Combine(ro, "f3.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    T.Throws<IOException>(() => FsLocation.Instance.DeletePermanent(ro), "com erro");
                T.True((File.GetAttributes(ro) & FileAttributes.ReadOnly) != 0, "com erro: somente leitura de novo");
                T.Eq(1, Directory.GetFiles(ro).Length, "só o preso ficou");
            }
            finally
            {
                if (Directory.Exists(ro)) File.SetAttributes(ro, FileAttributes.Directory);
                FsLocation.Instance.DeletePermanent(d);
            }
        }

        // Com a exclusão de uma pasta em andamento (ou pausada), ninguém renomeia a pasta onde ela está nem as de cima.
        public static void Fs_DeletePermanent_AncestorsCannotBeRenamedMeanwhile()
        {
            string d = T.TempDir();
            string top = Path.Combine(d, "top"), mid = Path.Combine(top, "mid"), alvo = Path.Combine(mid, "alvo");
            Directory.CreateDirectory(alvo);
            for (int i = 0; i < 3; i++) File.WriteAllText(Path.Combine(alvo, "f" + i + ".txt"), "x");
            try
            {
                bool tried = false;
                FsLocation.Instance.DeletePermanent(alvo, delegate
                {
                    if (tried) return;
                    tried = true;
                    T.Throws<IOException>(() => Directory.Move(mid, Path.Combine(top, "mid2")), "renomear a pasta onde o item está");
                    T.Throws<IOException>(() => Directory.Move(top, Path.Combine(d, "top2")), "renomear a pasta de cima");
                }, null);
                T.True(tried, "o ponto de pausa foi chamado");
                T.True(!Directory.Exists(alvo), "a pasta saiu");
                Directory.Move(mid, Path.Combine(top, "mid2"));   // terminou: as pastas de cima estão soltas
                T.True(Directory.Exists(Path.Combine(top, "mid2")), "depois do fim, renomeia");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        // O caminho passa por uma junção e ela é apontada para outro lugar durante uma pausa: a exclusão continua na
        // pasta onde começou (os itens são abertos a partir do handle dela), e o lugar novo não perde nada.
        public static void Fs_DeletePermanent_JunctionRetargetedMeanwhile_NewPlaceUntouched()
        {
            string d = T.TempDir();
            string a = Path.Combine(d, "a"), b = Path.Combine(d, "b"), elo = Path.Combine(d, "elo");
            foreach (string lado in new[] { a, b })
            {
                Directory.CreateDirectory(Path.Combine(lado, "alvo", "sub"));
                for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(lado, "alvo", "f" + i + ".txt"), "x");
                File.WriteAllText(Path.Combine(lado, "alvo", "sub", "g.txt"), "x");
                File.WriteAllText(Path.Combine(lado, "solto.txt"), "x");
            }
            MakeJunction(elo, a);
            try
            {
                int calls = 0;
                bool swapped = false;
                FsLocation.Instance.DeletePermanent(Path.Combine(elo, "alvo"), delegate
                {
                    if (++calls != 2) return;
                    Directory.Delete(elo);   // só o link
                    MakeJunction(elo, b);
                    swapped = true;
                }, null);
                T.True(swapped, "a junção foi trocada no meio");
                T.Eq(5, Directory.GetFiles(Path.Combine(b, "alvo")).Length, "o lugar novo não perdeu arquivo");
                T.True(File.Exists(Path.Combine(b, "alvo", "sub", "g.txt")), "nem o que há nas subpastas dele");
                T.True(!Directory.Exists(Path.Combine(a, "alvo")), "a pasta escolhida saiu inteira de onde estava");

                // Arquivo solto: o nome é procurado na pasta aberta no começo, e é dela que ele sai.
                FsLocation.Instance.DeletePermanent(Path.Combine(elo, "solto.txt"));
                T.True(!File.Exists(Path.Combine(b, "solto.txt")) && File.Exists(Path.Combine(a, "solto.txt")), "pelo caminho de agora, sai o de b");

                // Com o lugar guardado no começo do trabalho, a raiz seguinte não é procurada no lugar novo.
                string place = FsLocation.Instance.DeletePlace(elo);
                Directory.Delete(elo);
                MakeJunction(elo, a);
                T.Throws<IOException>(() => FsLocation.Instance.DeletePermanent(Path.Combine(elo, "solto.txt"), place, null, null), "o caminho leva a outro lugar");
                T.True(File.Exists(Path.Combine(a, "solto.txt")), "nada saiu do lugar novo");
            }
            finally
            {
                if (Directory.Exists(elo)) Directory.Delete(elo);
                FsLocation.Instance.DeletePermanent(d);
            }
        }

        // Links e somente leitura: sai o link, nunca o alvo; arquivo e pasta somente leitura saem.
        public static void Fs_DeletePermanent_ByHandle_LinksAndReadOnly()
        {
            string d = T.TempDir();
            string alvo = Path.Combine(d, "alvo"), raiz = Path.Combine(d, "raiz"), elo = Path.Combine(raiz, "elo");
            Directory.CreateDirectory(alvo);
            File.WriteAllText(Path.Combine(alvo, "fica.txt"), "x");
            Directory.CreateDirectory(Path.Combine(raiz, "ro"));
            string ro = Path.Combine(raiz, "ro", "r.txt");
            File.WriteAllText(ro, "x");
            File.SetAttributes(ro, FileAttributes.ReadOnly);
            File.SetAttributes(Path.Combine(raiz, "ro"), FileAttributes.Directory | FileAttributes.ReadOnly);
            MakeJunction(elo, alvo);
            try
            {
                var gone = new List<string>();
                FsLocation.Instance.DeletePermanent(raiz, null, gone.Add);
                T.True(!Directory.Exists(raiz), "a pasta saiu");
                T.True(File.Exists(Path.Combine(alvo, "fica.txt")), "o alvo da junção ficou");
                T.Eq(4, gone.Count, "junção, arquivo, pasta somente leitura e a raiz: " + string.Join("|", gone));
                T.Eq(raiz, gone[gone.Count - 1], "a raiz por último");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        // Apagar conferindo a identidade: outro arquivo no mesmo nome não sai.
        public static void Fs_DeleteIfSame_OnlyTheSameFile()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.bin");
            try
            {
                File.WriteAllBytes(f, new byte[10]);
                string id = FsLocation.Instance.FileId(f);
                T.True(id != null, "o disco informa a identidade");
                T.True(!FsLocation.Instance.DeleteIfSame(f, id, 11), "tamanho diferente: fica");
                File.Move(f, f + ".velho");
                File.WriteAllBytes(f, new byte[10]);   // outro arquivo, mesmo nome e tamanho
                T.True(!FsLocation.Instance.DeleteIfSame(f, id, 10), "outro arquivo no lugar: fica");
                T.True(File.Exists(f), "o substituto não foi tocado");
                File.Delete(f);
                File.Move(f + ".velho", f);
                T.True(FsLocation.Instance.DeleteIfSame(f, id, 10), "o mesmo arquivo: sai");
                T.True(!File.Exists(f), "saiu");
                T.True(FsLocation.Instance.DeleteIfSame(f, id, 10), "o que já não existe conta como saído");
            }
            finally { FsLocation.Instance.DeletePermanent(d); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle h, ref long created, ref long accessed, ref long written);

        public static void Fs_ExtremeTimestamp_ListAndStatSucceed()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "futuro.bin");
            File.WriteAllText(f, "x");
            File.WriteAllText(Path.Combine(d, "normal.txt"), "y");
            using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.ReadWrite))
            {
                long t = 0x7000000000000000;
                T.True(SetFileTime(fs.SafeFileHandle, ref t, ref t, ref t), "SetFileTime");
            }
            Item it = FsLocation.Instance.Stat(f);
            T.Eq(DateTime.MaxValue, it.ModifiedUtc, "modificação limitada ao máximo");
            T.Eq(DateTime.MaxValue, it.CreatedUtc, "criação limitada ao máximo");
            T.Eq(DateTimeKind.Utc, it.ModifiedUtc.Kind, "UTC");
            List<Item> all = FsListAll(d);
            T.Eq(2, all.Count, "a listagem não aborta");
            T.Eq(DateTime.MaxValue, FsFind(all, "futuro.bin").ModifiedUtc, "List também limita");
        }

        public static void Fs_FreeSpace_Positive_And_SameVolume()
        {
            string d = T.TempDir();
            T.True(FsLocation.Instance.FreeSpace(d) > 0, "espaço livre");
            T.True(FsLocation.Instance.FreeSpace(Path.Combine(d, @"nao\existe")) > 0, "espaço livre de destino inexistente");
            T.True(FsLocation.Instance.SameVolume(Path.Combine(d, "a"), Path.Combine(d, "b")), "mesmo volume");
            T.True(FsLocation.Instance.SameVolume(d, Path.GetPathRoot(d)), "pasta e raiz");
            T.True(!FsLocation.Instance.SameVolume(@"\\srv1\share\a", @"\\srv2\share\a"), "UNC diferentes");
            T.True(FsLocation.Instance.IsOnline(d), "online");
        }

        public static void Fs_RemoveEmptyDir_OnlyWhenEmpty()
        {
            string d = T.TempDir();
            FsLocation fs = FsLocation.Instance;
            string cheia = Path.Combine(d, "cheia"), vazia = Path.Combine(d, "vazia"), travada = Path.Combine(d, "travada");
            string cheiaTravada = Path.Combine(d, "cheiatravada");
            Directory.CreateDirectory(Path.Combine(cheia, "sub"));
            File.WriteAllText(Path.Combine(cheia, @"sub\a.txt"), "abc");
            Directory.CreateDirectory(vazia);
            Directory.CreateDirectory(travada);
            Directory.CreateDirectory(cheiaTravada);
            File.WriteAllText(Path.Combine(cheiaTravada, "b.txt"), "def");
            File.SetAttributes(travada, FileAttributes.Directory | FileAttributes.ReadOnly);
            File.SetAttributes(cheiaTravada, FileAttributes.Directory | FileAttributes.ReadOnly);
            try
            {
                fs.RemoveEmptyDir(vazia);
                T.True(!Directory.Exists(vazia), "a vazia sai");
                fs.RemoveEmptyDir(travada);
                T.True(!Directory.Exists(travada), "a vazia somente leitura também");
                fs.RemoveEmptyDir(vazia);   // já não existe: não é falha

                foreach (string full in new[] { cheia, cheiaTravada })
                {
                    try
                    {
                        fs.RemoveEmptyDir(full);
                        T.True(false, "pasta com conteúdo deveria lançar: " + full);
                    }
                    catch (IOException ex) { T.Eq(unchecked((int)0x80070091), ex.HResult, "ERROR_DIR_NOT_EMPTY: " + full); }
                }
                T.Eq("abc", File.ReadAllText(Path.Combine(cheia, @"sub\a.txt")), "o conteúdo fica");
                T.Eq("def", File.ReadAllText(Path.Combine(cheiaTravada, "b.txt")), "o conteúdo da somente leitura fica");
                T.True((File.GetAttributes(cheiaTravada) & FileAttributes.ReadOnly) != 0, "e ela continua somente leitura");
                T.Throws<IOException>(() => fs.RemoveEmptyDir(Path.Combine(cheia, @"sub\a.txt")), "um arquivo não é pasta");
                T.True(File.Exists(Path.Combine(cheia, @"sub\a.txt")), "e o arquivo fica");
                T.Throws<IOException>(() => fs.RemoveEmptyDir(Path.GetPathRoot(d)), "a raiz da unidade nunca");
            }
            finally
            {
                if (Directory.Exists(cheiaTravada)) File.SetAttributes(cheiaTravada, FileAttributes.Directory);
            }
        }

        public static void Fs_FileId_SameItemByAnyPath()
        {
            string d = T.TempDir();
            FsLocation fs = FsLocation.Instance;
            string real = Path.Combine(d, "real"), link = Path.Combine(d, "elo");
            Directory.CreateDirectory(Path.Combine(real, "sub"));
            File.WriteAllText(Path.Combine(real, "a.txt"), "abc");
            File.WriteAllText(Path.Combine(real, "b.txt"), "abc");
            MakeJunction(link, real);
            try
            {
                string a = fs.FileId(Path.Combine(real, "a.txt"));
                T.True(!string.IsNullOrEmpty(a), "um arquivo tem identidade");
                T.Eq(a, fs.FileId(Path.Combine(real, "A.TXT")), "a caixa das letras não muda a identidade");
                T.Eq(a, fs.FileId(Path.Combine(link, "a.txt")), "pela junção é o mesmo arquivo");
                T.True(a != fs.FileId(Path.Combine(real, "b.txt")), "outro arquivo, com o mesmo conteúdo, é outro");
                string sub = fs.FileId(Path.Combine(real, "sub"));
                T.True(!string.IsNullOrEmpty(sub), "uma pasta tem identidade");
                T.Eq(sub, fs.FileId(Path.Combine(link, "sub")), "pela junção é a mesma pasta");
                T.Eq(fs.FileId(real), fs.FileId(link), "a junção e o alvo dela são a mesma pasta");
                T.True(fs.FileId(Path.Combine(real, "nada.txt")) == null, "o que não existe não tem identidade");

                // A identidade acompanha o arquivo quando ele muda de nome, e não lê o conteúdo: funciona com o arquivo aberto.
                using (var held = new FileStream(Path.Combine(real, "b.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    T.True(fs.FileId(Path.Combine(real, "b.txt")) != null, "arquivo aberto com exclusividade por outro");
                File.Move(Path.Combine(real, "a.txt"), Path.Combine(real, "c.txt"));
                T.Eq(a, fs.FileId(Path.Combine(real, "c.txt")), "renomeado, continua o mesmo");
            }
            finally
            {
                if (Directory.Exists(link)) Directory.Delete(link);   // só a junção
            }
        }

        // ---- revisão, rodada 3 ----
        static SafeFileHandle FsHoldDir(string dir, uint share)
        {
            SafeFileHandle h = Native.CreateFileW(PathUtil.Long(dir), Native.GENERIC_READ, share, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            T.True(!h.IsInvalid, "a pasta abriu: " + dir);
            return h;
        }

        // Outro programa com a subpasta aberta, compartilhando a exclusão (uma janela, um vigia): ela sai do nome na hora,
        // e a pasta de cima sai também.
        public static void Fs_DeletePermanent_SubfolderOpenWithShareDelete_TreeStillGoes()
        {
            string d = T.TempDir();
            string tree = Path.Combine(d, "arvore");
            string sub = Path.Combine(tree, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(sub, "a.txt"), "a");
            File.WriteAllText(Path.Combine(tree, "b.txt"), "b");
            using (FsHoldDir(sub, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE))
            {
                FsLocation.Instance.DeletePermanent(tree);
                T.True(!Directory.Exists(tree), "a árvore saiu inteira, com a subpasta ainda aberta");
            }
            FsLocation.Instance.DeletePermanent(d);
        }

        // Outro programa com a pasta aberta sem compartilhar a exclusão: nada de dentro sai, nada é contado, ela não fica
        // incompleta, e o erro diz que ela está em uso.
        public static void Fs_DeletePermanent_FolderInUse_NothingGoesAndSaysInUse()
        {
            string d = T.TempDir();
            string tree = Path.Combine(d, "presa");
            Directory.CreateDirectory(Path.Combine(tree, "sub"));
            File.WriteAllText(Path.Combine(tree, "a.txt"), "a");
            File.WriteAllText(Path.Combine(tree, @"sub\b.txt"), "b");
            Job job;
            using (FsHoldDir(tree, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE))
                job = JobRunToEnd(JobDelete(FsLocation.Instance, true, tree));
            JobProgress p = job.Snapshot();
            T.True(File.Exists(Path.Combine(tree, "a.txt")) && File.Exists(Path.Combine(tree, @"sub\b.txt")), "nada saiu");
            T.Eq(0L, p.Purged, "nada contado");
            T.True(p.Incomplete == null, "não ficou incompleta");
            T.Eq(1, p.Errors, "um erro");
            T.Eq("A pasta está em uso por outro programa. (" + tree + ")", job.PendingErrors[0].Message, "a mensagem");
            FsLocation.Instance.DeletePermanent(d);
        }

        [DllImport("kernel32.dll")]
        static extern void GetCurrentThreadStackLimits(out IntPtr low, out IntPtr high);

        // Árvore funda: a exclusão desce dois quadros por nível, na thread do trabalho. Pela fila, como no programa, essa
        // thread tem a pilha de Tuning, e uma árvore de milhares de níveis sai inteira.
        public static void Fs_DeletePermanent_DeepTree_JobThreadHasTheStack()
        {
            var m = new MemLocation();
            string p = @"X:\funda";
            for (int i = 0; i < 3000; i++, p += @"\a") m.AddDir(p);
            long stack = 0;
            var spy = new SpyLocation(m);
            spy.BeforeDelete = delegate
            {
                IntPtr low, high;
                GetCurrentThreadStackLimits(out low, out high);
                stack = high.ToInt64() - low.ToInt64();
            };
            var q = new CopyQueue();
            Job job = q.Enqueue(JobDelete(spy, true, @"X:\funda"));
            T.True(q.WaitIdle(60000), "a fila esvaziou");
            JobProgress s = job.Snapshot();
            T.Eq(0, s.Errors, "sem erro");
            T.Eq(3000L, s.Purged, "todos os níveis");
            T.True(m.Stat(@"X:\funda") == null, "a árvore saiu");
            T.True(stack >= Tuning.JobStackBytes, "a pilha da thread do trabalho: " + stack);
        }

        // ---- revisão, rodada 4 ----
        // A pasta não abriu por "não encontrada": com a unidade no ar, sumiu (nada a fazer); com a unidade fora, é erro,
        // e quem chamou trata como unidade fora do ar.
        public static void Fs_DeletePermanent_NotFoundAtOpen_GoneOnlyIfOnline()
        {
            string d = T.TempDir();
            T.True(FsLocation.GoneAtOpen(Native.ERROR_PATH_NOT_FOUND, Path.Combine(d, "sumiu")), "no ar: sumiu");
            string free = null;
            for (char c = 'Z'; c >= 'D' && free == null; c--)
                if (!Directory.Exists(c + @":\")) free = c + @":\pasta\sub";
            T.True(free != null, "uma letra livre");
            T.Throws<DirectoryNotFoundException>(() => FsLocation.GoneAtOpen(Native.ERROR_PATH_NOT_FOUND, free), "fora do ar: erro");
            T.Throws<IOException>(() => FsLocation.GoneAtOpen(Native.ERROR_WRITE_FAULT, Path.Combine(d, "x")), "outro erro: lança");
        }

        // ---- pendências da fase 1 ----
        // Árvore de milhares de níveis no disco, numa thread de pilha pequena: criar a pasta do fundo e apagar a árvore de
        // vez não descem um quadro por nível. Com recursão, uma thread comum estourava a pilha e o processo fechava sem aviso.
        public static void Fs_DeepTree_CreateAndDelete_SmallStack()
        {
            const int levels = 3000;
            string d = T.TempDir();
            string top = Path.Combine(d, "funda");
            var sb = new System.Text.StringBuilder(top);
            for (int i = 0; i < levels; i++) sb.Append(@"\a");
            string deep = sb.ToString();
            Exception failed = null;
            bool created = false;
            int gone = 0, checks = 0;
            string last = null;
            var t = new Thread(delegate()
            {
                try
                {
                    FsLocation.Instance.CreateDir(deep);
                    Item it = FsLocation.Instance.Stat(deep);
                    created = it != null && it.IsDir;
                    FsLocation.Instance.CreateDir(deep);   // já existe: nada acontece
                    using (FsWriterProbe(deep)) { }
                    FsLocation.Instance.DeletePermanent(top, delegate { checks++; }, delegate(string p) { gone++; last = p; });
                }
                catch (Exception ex) { failed = ex; }
            }, 128 * 1024);
            try
            {
                t.Start();
                T.True(t.Join(300000), "terminou");
                T.True(failed == null, "sem erro: " + failed);
                T.True(created, "a pasta do fundo foi criada");
                T.True(!Directory.Exists(top), "a árvore saiu");
                T.Eq(levels + 2, gone, "cada pasta e o arquivo do fundo avisados");
                T.Eq(levels + 1, checks, "uma parada possível antes de cada item de dentro");
                T.Eq(top, last, "a de cima sai por último");
            }
            finally
            {
                if (t.Join(0) && Directory.Exists(top)) FsLocation.Instance.DeletePermanent(top);
            }
        }

        // Um arquivo dentro da pasta, criado pelo caminho longo.
        static FileStream FsWriterProbe(string dir)
        {
            SafeFileHandle h = Native.CreateFileW(PathUtil.Long(Path.Combine(dir, "f.txt")), Native.GENERIC_WRITE, 0, IntPtr.Zero,
                Native.CREATE_NEW, 0, IntPtr.Zero);
            T.True(!h.IsInvalid, "arquivo do fundo criado");
            return new FileStream(h, FileAccess.Write);
        }

        // Um nome de arquivo no meio do caminho: criar a pasta de dentro falha dizendo qual é, sem criar nada.
        public static void Fs_CreateDir_FileInTheMiddle_Throws()
        {
            string d = T.TempDir();
            File.WriteAllText(Path.Combine(d, "f"), "x");
            T.Throws<IOException>(() => FsLocation.Instance.CreateDir(Path.Combine(d, @"f\a\b")), "arquivo no meio");
            T.Eq("x", File.ReadAllText(Path.Combine(d, "f")), "arquivo intacto");
            FsLocation.Instance.CreateDir(Path.Combine(d, @"n1\n2\n3"));
            T.True(Directory.Exists(Path.Combine(d, @"n1\n2\n3")), "vários níveis de uma vez");
        }
    }
}
