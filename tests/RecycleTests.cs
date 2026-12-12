using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace PathGrid.Tests
{
    // Estes testes usam a Lixeira de verdade da unidade do %TEMP%. Todos terminam em RecycleCleanup, que tira de lá
    // só as entradas cujo caminho original está dentro da pasta temporária do próprio teste.
    public static partial class Cases
    {
        static string RecycleBinDir(string path)
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return Path.Combine(Path.GetPathRoot(path), "$Recycle.Bin", id.User.Value);
        }

        static string RecycleInfoPath(string token)
        {
            return Path.Combine(Path.GetDirectoryName(token), "$I" + Path.GetFileName(token).Substring(2));
        }

        // O nome da pasta de teste tem um GUID: uma entrada da Lixeira que cita esse caminho foi criada por este teste.
        static void RecycleCleanup(string testDir)
        {
            string bin = RecycleBinDir(testDir);
            if (!Directory.Exists(bin)) return;
            DateTime since = Directory.GetCreationTimeUtc(testDir).AddSeconds(-2);
            foreach (FileInfo info in new DirectoryInfo(bin).GetFiles("$I*"))
            {
                if (info.CreationTimeUtc < since) continue;
                string text;
                try { text = Encoding.Unicode.GetString(File.ReadAllBytes(info.FullName)); }
                catch (IOException) { continue; }
                if (text.IndexOf(testDir + "\\", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string r = Path.Combine(bin, "$R" + info.Name.Substring(2));
                if (Directory.Exists(r)) Directory.Delete(r, true);
                else File.Delete(r);
                File.Delete(info.FullName);
            }
        }

        static void RecycleAssertToken(string token, string original, string msg)
        {
            T.True(!string.IsNullOrEmpty(token), msg + ": veio um token");
            T.True(Path.GetFileName(token).StartsWith("$R"), msg + ": o token é um item $R");
            T.Eq(RecycleBinDir(original).ToUpperInvariant(), Path.GetDirectoryName(token).ToUpperInvariant(), msg + ": dentro de $Recycle.Bin\\<SID>");
            T.True(File.Exists(token) || Directory.Exists(token), msg + ": o $R existe");
            T.True(File.Exists(RecycleInfoPath(token)), msg + ": o $I existe");
            T.True(!File.Exists(original) && !Directory.Exists(original), msg + ": saiu do lugar");
        }

        public static void Recycle_SendThenRestore_File()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.txt");
            File.WriteAllText(f, "abc");
            try
            {
                IList<string> tokens = RecycleBin.Send(new List<string> { f });
                T.Eq(1, tokens.Count, "um resultado por caminho");
                RecycleAssertToken(tokens[0], f, "arquivo");
                T.True(File.Exists(tokens[0]), "o $R de um arquivo é arquivo");

                RecycleBin.Restore(tokens[0], f);
                T.Eq("abc", File.ReadAllText(f), "conteúdo de volta");
                T.True(!File.Exists(tokens[0]), "o $R saiu da Lixeira");
                T.True(!File.Exists(RecycleInfoPath(tokens[0])), "o $I foi apagado");
            }
            finally { RecycleCleanup(d); }
        }

        // Passa por FsLocation, que é por onde o resto do programa chega à Lixeira.
        public static void Recycle_SendThenRestore_Folder()
        {
            string d = T.TempDir();
            string p = Path.Combine(d, "pasta");
            Directory.CreateDirectory(Path.Combine(p, "sub"));
            File.WriteAllText(Path.Combine(p, "a.txt"), "um");
            File.WriteAllText(Path.Combine(p, "sub", "b.txt"), "dois");
            try
            {
                T.True(FsLocation.Instance.CanRecycle(p), "pasta no disco do %TEMP% tem Lixeira");
                IList<string> tokens = FsLocation.Instance.Recycle(new List<string> { p });
                T.Eq(1, tokens.Count, "um resultado por caminho");
                RecycleAssertToken(tokens[0], p, "pasta");
                T.True(Directory.Exists(tokens[0]), "o $R de uma pasta é pasta");

                FsLocation.Instance.Restore(tokens[0], p);
                T.Eq("um", File.ReadAllText(Path.Combine(p, "a.txt")), "arquivo da pasta");
                T.Eq("dois", File.ReadAllText(Path.Combine(p, "sub", "b.txt")), "arquivo da subpasta");
                T.Eq(2, Directory.GetFiles(p, "*", SearchOption.AllDirectories).Length, "só os 2 arquivos");
                T.Eq(1, Directory.GetDirectories(p, "*", SearchOption.AllDirectories).Length, "só a subpasta");
                T.True(!Directory.Exists(tokens[0]), "o $R saiu da Lixeira");
                T.True(!File.Exists(RecycleInfoPath(tokens[0])), "o $I foi apagado");
            }
            finally { RecycleCleanup(d); }
        }

        public static void Recycle_Restore_OriginalOccupied_Throws()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.txt");
            File.WriteAllText(f, "antigo");
            try
            {
                string token = RecycleBin.Send(new List<string> { f })[0];
                RecycleAssertToken(token, f, "arquivo");
                File.WriteAllText(f, "novo");

                T.Throws<IOException>(() => RecycleBin.Restore(token, f), "original ocupado");
                T.Eq("novo", File.ReadAllText(f), "o que ocupa o lugar não foi tocado");
                T.Eq("antigo", File.ReadAllText(token), "o item continua na Lixeira");
                T.True(File.Exists(RecycleInfoPath(token)), "com o $I dele");
            }
            finally { RecycleCleanup(d); }
        }

        // Token de um item com o caminho de outro: nada se move, para um item nunca voltar com o nome de outro.
        public static void Recycle_Restore_TokenOfAnotherPath_Throws()
        {
            string d = T.TempDir();
            string a = Path.Combine(d, "a.txt"), b = Path.Combine(d, "b.txt"), outro = Path.Combine(d, "outro.txt");
            File.WriteAllText(a, "do a");
            File.WriteAllText(b, "do b");
            try
            {
                IList<string> t = RecycleBin.Send(new List<string> { a, b });
                RecycleAssertToken(t[0], a, "a");
                RecycleAssertToken(t[1], b, "b");

                T.Throws<ArgumentException>(() => RecycleBin.Restore(t[0], b), "token do a com o caminho do b");
                T.Throws<ArgumentException>(() => RecycleBin.Restore(t[0], outro), "token do a com um caminho qualquer");
                T.True(!File.Exists(a) && !File.Exists(b) && !File.Exists(outro), "nada voltou");
                T.Eq("do a", File.ReadAllText(t[0]), "o item continua na Lixeira");
                T.True(File.Exists(RecycleInfoPath(t[0])), "com o $I dele");

                RecycleBin.Restore(t[0], a.ToUpperInvariant());   // caixa diferente é o mesmo caminho
                T.Eq("do a", File.ReadAllText(a), "a de volta");
                RecycleBin.Restore(t[1], b);
                T.Eq("do b", File.ReadAllText(b), "b de volta");
            }
            finally { RecycleCleanup(d); }
        }

        // Sem o $I não há o que conferir: o item volta para onde quem chamou disser.
        public static void Recycle_Restore_WithoutInfoFile_StillRestores()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.txt");
            string content = "só deste teste " + Path.GetFileName(d);
            File.WriteAllText(f, content);
            string token = null;
            try
            {
                token = RecycleBin.Send(new List<string> { f })[0];
                RecycleAssertToken(token, f, "arquivo");
                string info = RecycleInfoPath(token);
                T.True(Encoding.Unicode.GetString(File.ReadAllBytes(info)).IndexOf(d + "\\", StringComparison.OrdinalIgnoreCase) >= 0, "o $I é o deste teste");
                File.Delete(info);

                RecycleBin.Restore(token, f);
                T.Eq(content, File.ReadAllText(f), "conteúdo de volta");
                T.True(!File.Exists(token), "o $R saiu da Lixeira");
            }
            finally
            {
                // Sem o $I, RecycleCleanup não acha a entrada: o $R só é apagado se o conteúdo provar que é o deste teste.
                if (!string.IsNullOrEmpty(token) && File.Exists(token) && File.ReadAllText(token) == content) File.Delete(token);
                RecycleCleanup(d);
            }
        }

        public static void Recycle_Restore_RecreatesMissingParent()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "x", "y", "a.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllText(f, "abc");
            try
            {
                string token = RecycleBin.Send(new List<string> { f })[0];
                RecycleAssertToken(token, f, "arquivo");
                Directory.Delete(Path.Combine(d, "x"), true);

                RecycleBin.Restore(token, f);
                T.Eq("abc", File.ReadAllText(f), "voltou, com as pastas recriadas");
            }
            finally { RecycleCleanup(d); }
        }

        public static void Recycle_Restore_BadToken_Throws()
        {
            string d = T.TempDir();
            string solto = Path.Combine(d, "$RABCDEF.txt"), comum = Path.Combine(d, "comum.txt"), destino = Path.Combine(d, "destino.txt");
            File.WriteAllText(solto, "x");
            File.WriteAllText(comum, "y");

            T.Throws<ArgumentException>(() => RecycleBin.Restore(null, destino), "token nulo (apagado sem Lixeira)");
            T.Throws<ArgumentException>(() => RecycleBin.Restore(RecycleBin.NotDeleted, destino), "token vazio (não excluído)");
            T.Throws<ArgumentException>(() => RecycleBin.Restore(comum, destino), "arquivo qualquer");
            T.Throws<ArgumentException>(() => RecycleBin.Restore(solto, destino), "$R fora de uma Lixeira");
            T.Throws<ArgumentException>(() => RecycleBin.Restore(@"$Recycle.Bin\S-1-5-18\$R-teste-nao-existe.txt", destino), "sem a raiz da unidade");
            T.Throws<ArgumentException>(() => RecycleBin.Restore(Path.Combine(RecycleBinDir(d), @"..\..\$Recycle.Bin\S-1-5-18\$R-teste-nao-existe.txt"), destino), "com .. no meio");
            T.Throws<ArgumentException>(() => RecycleBin.Restore(Path.GetPathRoot(d) + @"$Recycle.Bin\..\$R-teste-nao-existe.txt", destino), "com .. no lugar do usuário");
            // nome que o Windows nunca daria a uma entrada de verdade
            T.Throws<ArgumentException>(() => RecycleBin.Restore(Path.Combine(RecycleBinDir(d), "$I-teste-nao-existe.txt"), destino), "$I não é token");
            T.True(File.Exists(solto) && File.Exists(comum) && !File.Exists(destino), "nada foi movido");
        }

        // Arquivos montados à mão na pasta temporária, nos dois formatos de $I que o Windows já usou.
        public static void Recycle_InfoFile_ReadsBothVersions()
        {
            string d = T.TempDir();
            string original = @"C:\Pasta de Teste\ação.txt";
            var head = new byte[24];   // versão, tamanho e data: só a versão importa aqui

            var v1 = new byte[24 + 520];
            v1[0] = 1;
            Encoding.Unicode.GetBytes(original).CopyTo(v1, 24);
            File.WriteAllBytes(Path.Combine(d, "v1"), v1);

            var v2 = new List<byte>(head);
            v2[0] = 2;
            v2.AddRange(BitConverter.GetBytes(original.Length + 1));
            v2.AddRange(Encoding.Unicode.GetBytes(original + "\0"));
            File.WriteAllBytes(Path.Combine(d, "v2"), v2.ToArray());

            var v3 = (byte[])v1.Clone();
            v3[0] = 3;
            File.WriteAllBytes(Path.Combine(d, "v3"), v3);
            File.WriteAllBytes(Path.Combine(d, "curto"), new byte[] { 2, 0, 0, 0 });
            File.WriteAllBytes(Path.Combine(d, "vazio"), new byte[0]);

            T.Eq(original, RecycleBin.ReadOriginalPath(Path.Combine(d, "v1")), "versão 1: 520 bytes fixos");
            T.Eq(original, RecycleBin.ReadOriginalPath(Path.Combine(d, "v2")), "versão 2: contagem e texto");
            T.Eq(null, RecycleBin.ReadOriginalPath(Path.Combine(d, "v3")), "versão desconhecida");
            T.Eq(null, RecycleBin.ReadOriginalPath(Path.Combine(d, "curto")), "arquivo cortado");
            T.Eq(null, RecycleBin.ReadOriginalPath(Path.Combine(d, "vazio")), "arquivo vazio");
            T.Eq(null, RecycleBin.ReadOriginalPath(Path.Combine(d, "nao-existe")), "arquivo que sumiu");
        }

        public static void Recycle_Supported_LongPath_False()
        {
            string d = T.TempDir();
            string no259 = d + "\\" + new string('a', 259 - d.Length - 1);
            T.Eq(259, no259.Length, "preparo");
            T.True(RecycleBin.Supported(no259), "259 caracteres ainda cabe");
            T.True(!RecycleBin.Supported(no259 + "a"), "260 caracteres não cabe");
            T.True(!RecycleBin.Supported(d + "\\" + new string('a', 200) + "\\" + new string('b', 200)), "caminho longo");
        }

        public static void Recycle_Supported_OnlyFixedDriveWithBin()
        {
            string d = T.TempDir();
            T.True(RecycleBin.Supported(Path.Combine(d, "a.txt")), "disco fixo com $Recycle.Bin");
            T.True(RecycleBin.Supported(Path.Combine(d, "ainda-nao-existe", "a.txt")), "não depende de o item existir");
            T.True(!RecycleBin.Supported(@"\\servidor\pasta\a.txt"), "rede");
            T.True(!RecycleBin.Supported(null), "nulo");
            T.True(!RecycleBin.Supported(""), "vazio");
            T.True(!RecycleBin.Supported("a.txt"), "sem unidade");

            var used = new List<string>(Environment.GetLogicalDrives());
            for (char c = 'Z'; c >= 'D'; c--)
            {
                if (used.Contains(c + ":\\")) continue;
                T.True(!RecycleBin.Supported(c + ":\\a.txt"), "unidade que não existe");
                break;
            }
        }

        public static void Recycle_Send_Unsupported_ThrowsAndTouchesNothing()
        {
            string d = T.TempDir();
            string f = Path.Combine(d, "a.txt");
            File.WriteAllText(f, "abc");
            string longo = d + "\\" + new string('a', 300);
            try
            {
                T.Throws<NotSupportedException>(() => RecycleBin.Send(new List<string> { f, longo }), "caminho longo na lista");
                T.Throws<NotSupportedException>(() => RecycleBin.Send(new List<string> { f, @"\\servidor\pasta\a.txt" }), "rede na lista");
                T.Throws<FileNotFoundException>(() => RecycleBin.Send(new List<string> { f, Path.Combine(d, "nao-existe.txt") }), "item que não existe");
                T.Eq("abc", File.ReadAllText(f), "o item bom da lista não foi tocado");
                T.Eq(0, RecycleBin.Send(new List<string>()).Count, "lista vazia");
            }
            finally { RecycleCleanup(d); }
        }

        // Só a verificação: a raiz de uma unidade de verdade nunca é entregue ao Windows para excluir.
        public static void Recycle_Send_DriveRoot_Refused()
        {
            string root = Path.GetPathRoot(T.TempDir());
            T.Throws<IOException>(() => RecycleBin.CheckSendable(new List<string> { root }), "raiz da unidade");
        }

        public static void Recycle_Send_LockedFile_NotDeleted()
        {
            string d = T.TempDir();
            var paths = new List<string> { Path.Combine(d, "antes.txt"), Path.Combine(d, "preso.txt"), Path.Combine(d, "depois.txt") };
            foreach (string p in paths) File.WriteAllText(p, Path.GetFileName(p));
            try
            {
                IList<string> t;
                using (new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.None))
                    t = RecycleBin.Send(paths);
                T.Eq(3, t.Count, "um resultado por caminho");
                T.Eq(RecycleBin.NotDeleted, t[1], "o arquivo em uso continua no disco");
                T.Eq("preso.txt", File.ReadAllText(paths[1]), "intacto");

                // O Windows para no item que falha; o que vinha depois dele tem de ir para a Lixeira mesmo assim.
                foreach (int i in new[] { 0, 2 })
                {
                    RecycleAssertToken(t[i], paths[i], "item " + i);
                    RecycleBin.Restore(t[i], paths[i]);
                    T.Eq(Path.GetFileName(paths[i]), File.ReadAllText(paths[i]), "conteúdo do item " + i);
                }
            }
            finally { RecycleCleanup(d); }
        }

        // Várias falhas na mesma lista, duas seguidas e uma no fim: cada item é tentado, e só os presos ficam.
        public static void Recycle_Send_TriesEveryItemAfterEachFailure()
        {
            string d = T.TempDir();
            string[] names = { "a.txt", "preso1.txt", "b.txt", "preso2.txt", "preso3.txt", "c.txt", "preso4.txt" };
            var paths = new List<string>();
            foreach (string n in names)
            {
                paths.Add(Path.Combine(d, n));
                File.WriteAllText(Path.Combine(d, n), n);
            }
            var locks = new List<FileStream>();
            try
            {
                IList<string> t;
                try
                {
                    foreach (string p in paths)
                        if (Path.GetFileName(p).StartsWith("preso")) locks.Add(new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None));
                    t = RecycleBin.Send(paths);
                }
                finally { foreach (FileStream s in locks) s.Dispose(); }

                T.Eq(names.Length, t.Count, "um resultado por caminho");
                for (int i = 0; i < names.Length; i++)
                {
                    if (names[i].StartsWith("preso"))
                    {
                        T.Eq(RecycleBin.NotDeleted, t[i], names[i] + " continua no disco");
                        T.Eq(names[i], File.ReadAllText(paths[i]), names[i] + " intacto");
                    }
                    else
                    {
                        RecycleAssertToken(t[i], paths[i], names[i]);
                        T.Eq(names[i], File.ReadAllText(t[i]), "o token de " + names[i] + " é o dele");
                    }
                }
            }
            finally { RecycleCleanup(d); }
        }

        // Uma pasta que não pode ir inteira não vai pela metade: o desfazer não saberia devolver meia pasta.
        public static void Recycle_Send_FolderWithLockedFile_StaysWhole()
        {
            string d = T.TempDir();
            string p = Path.Combine(d, "pasta");
            Directory.CreateDirectory(Path.Combine(p, "sub"));
            File.WriteAllText(Path.Combine(p, "livre.txt"), "livre");
            File.WriteAllText(Path.Combine(p, "sub", "outro.txt"), "outro");
            File.WriteAllText(Path.Combine(p, "preso.txt"), "preso");
            try
            {
                IList<string> t;
                using (new FileStream(Path.Combine(p, "preso.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                    t = RecycleBin.Send(new List<string> { p });
                T.Eq(RecycleBin.NotDeleted, t[0], "a pasta continua no disco");
                T.Eq("livre", File.ReadAllText(Path.Combine(p, "livre.txt")), "arquivo livre ficou");
                T.Eq("outro", File.ReadAllText(Path.Combine(p, "sub", "outro.txt")), "subpasta ficou");
                T.Eq("preso", File.ReadAllText(Path.Combine(p, "preso.txt")), "arquivo em uso ficou");
            }
            finally { RecycleCleanup(d); }
        }

        // Supported aceita até 259 caracteres: o envio tem de funcionar nesse limite.
        public static void Recycle_SendThenRestore_Path259()
        {
            string d = T.TempDir();
            string f = d + "\\" + new string('x', 259 - d.Length - 1 - 4) + ".txt";
            T.Eq(259, f.Length, "preparo");
            File.WriteAllText(f, "no limite");
            try
            {
                string token = RecycleBin.Send(new List<string> { f })[0];
                RecycleAssertToken(token, f, "arquivo");
                RecycleBin.Restore(token, f);
                T.Eq("no limite", File.ReadAllText(f), "conteúdo de volta");
            }
            finally { RecycleCleanup(d); }
        }

        // O Windows grava no $I o caminho do jeito dele; o que foi pedido com outra caixa ou com barra no fim tem de ser achado.
        public static void Recycle_Send_OtherCaseAndTrailingSeparator_StillMatches()
        {
            string d = T.TempDir();
            string p = Path.Combine(d, "Pasta.Com.Ponto");
            Directory.CreateDirectory(p);
            File.WriteAllText(Path.Combine(p, "a.txt"), "abc");
            try
            {
                string token = RecycleBin.Send(new List<string> { p.ToUpperInvariant() + "\\" })[0];
                RecycleAssertToken(token, p, "pasta");
                RecycleBin.Restore(token, p);
                T.Eq("abc", File.ReadAllText(Path.Combine(p, "a.txt")), "conteúdo de volta");
            }
            finally { RecycleCleanup(d); }
        }

        public static void Recycle_TwoFilesSameName_DistinctTokens()
        {
            string d = T.TempDir();
            string a = Path.Combine(d, "a", "igual.txt"), b = Path.Combine(d, "b", "igual.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(a));
            Directory.CreateDirectory(Path.GetDirectoryName(b));
            File.WriteAllText(a, "da pasta a");
            File.WriteAllText(b, "da pasta b");
            try
            {
                // mesmo nome em pastas diferentes, numa chamada só
                IList<string> t = RecycleBin.Send(new List<string> { a, b });
                RecycleAssertToken(t[0], a, "a");
                RecycleAssertToken(t[1], b, "b");
                T.True(t[0] != t[1], "tokens diferentes");

                // o mesmo caminho recriado e excluído várias vezes em seguida: cada exclusão tem o token dela, não o de uma anterior
                var all = new List<string> { t[0], t[1] };
                for (int v = 2; v <= 6; v++)
                {
                    File.WriteAllText(a, "versão " + v);
                    string tv = RecycleBin.Send(new List<string> { a })[0];
                    RecycleAssertToken(tv, a, "versão " + v);
                    T.Eq("versão " + v, File.ReadAllText(tv), "o token é o da versão " + v);
                    all.Add(tv);
                }
                T.Eq(7, new HashSet<string>(all, StringComparer.OrdinalIgnoreCase).Count, "sete exclusões, sete tokens");

                for (int v = 6; v >= 2; v--)
                {
                    RecycleBin.Restore(all[v], a);
                    T.Eq("versão " + v, File.ReadAllText(a), "exclusão da versão " + v + " desfeita");
                    File.Delete(a);
                }
                RecycleBin.Restore(t[0], a);
                T.Eq("da pasta a", File.ReadAllText(a), "primeira exclusão desfeita");
                RecycleBin.Restore(t[1], b);
                T.Eq("da pasta b", File.ReadAllText(b), "a outra pasta");
            }
            finally { RecycleCleanup(d); }
        }

        public static void Recycle_Batch_100Files_TokensInOrder()
        {
            string d = T.TempDir();
            // fora da ordem alfabética e da ordem de criação, para um token trocado aparecer
            var paths = new List<string>();
            for (int i = 0; i < 100; i++) File.WriteAllText(Path.Combine(d, "f" + i + ".txt"), "conteúdo " + i);
            for (int i = 0; i < 100; i++) paths.Add(Path.Combine(d, "f" + (i * 37 % 100) + ".txt"));
            try
            {
                IList<string> tokens = RecycleBin.Send(paths);
                T.Eq(100, tokens.Count, "um resultado por caminho");
                var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < 100; i++)
                {
                    RecycleAssertToken(tokens[i], paths[i], "item " + i);
                    T.True(distinct.Add(tokens[i]), "token repetido no item " + i);
                }
                for (int i = 0; i < 100; i++)
                {
                    RecycleBin.Restore(tokens[i], paths[i]);
                    T.Eq("conteúdo " + (i * 37 % 100), File.ReadAllText(paths[i]), "conteúdo do item " + i);
                }
                T.Eq(100, Directory.GetFiles(d).Length, "os 100 de volta");
            }
            finally { RecycleCleanup(d); }
        }

        // Depois que o Windows foi chamado, Send não lança mais: os itens que já estão na Lixeira perderiam os tokens.
        public static void Recycle_Send_FailureAfterShellCall_KeepsTokens()
        {
            string d = T.TempDir();
            string a = Path.Combine(d, "a.txt"), b = Path.Combine(d, "b.txt"), preso = Path.Combine(d, "preso.txt"), c = Path.Combine(d, "c.txt");
            foreach (string p in new[] { a, b, preso, c }) File.WriteAllText(p, Path.GetFileName(p));
            try
            {
                int calls = 0;
                RecycleBin.AfterShellCall = () => { calls++; throw new IOException("falha ao ler a Lixeira"); };
                IList<string> t = RecycleBin.Send(new List<string> { a, b });
                T.Eq(1, calls, "uma chamada ao Windows");
                T.Eq(2, t.Count, "um resultado por caminho");
                RecycleAssertToken(t[0], a, "a");
                RecycleAssertToken(t[1], b, "b");
                RecycleBin.AfterShellCall = null;
                RecycleBin.Restore(t[0], a);
                RecycleBin.Restore(t[1], b);
                T.Eq("a.txt", File.ReadAllText(a), "a de volta");
                T.Eq("b.txt", File.ReadAllText(b), "b de volta");

                // A falha vem na primeira rodada, com um item preso no meio: as rodadas param. O que foi tem token; o preso e
                // o que nem chegou a ser tentado continuam no disco.
                calls = 0;
                RecycleBin.AfterShellCall = () => { calls++; throw new InvalidOperationException("falha inesperada"); };
                using (new FileStream(preso, FileMode.Open, FileAccess.Read, FileShare.None))
                    t = RecycleBin.Send(new List<string> { a, preso, c });
                RecycleBin.AfterShellCall = null;
                T.Eq(1, calls, "as rodadas pararam na primeira");
                RecycleAssertToken(t[0], a, "a, antes do preso");
                T.Eq(RecycleBin.NotDeleted, t[1], "o preso continua no disco");
                T.Eq(RecycleBin.NotDeleted, t[2], "o que não foi tentado continua no disco");
                T.Eq("preso.txt", File.ReadAllText(preso), "preso intacto");
                T.Eq("c.txt", File.ReadAllText(c), "c intacto");
                RecycleBin.Restore(t[0], a);
                T.Eq("a.txt", File.ReadAllText(a), "a de volta outra vez");
            }
            finally
            {
                RecycleBin.AfterShellCall = null;
                RecycleCleanup(d);
            }
        }

        // O antigo posto de lado ao substituir vai para a Lixeira com o nome provisório e volta com o nome de verdade.
        public static void Recycle_Restore_AsideName_RestoresToRealName()
        {
            string d = T.TempDir();
            string real = Path.Combine(d, "a.txt"), aside = PathUtil.Aside(real, 2);   // com número: o primeiro estava ocupado
            File.WriteAllText(aside, "antigo");
            try
            {
                string token = RecycleBin.Send(new List<string> { aside })[0];
                RecycleAssertToken(token, aside, "provisório");
                T.Throws<ArgumentException>(() => RecycleBin.Restore(token, Path.Combine(d, "outro.txt")), "outro nome continua recusado");
                RecycleBin.Restore(token, real);
                T.Eq("antigo", File.ReadAllText(real), "voltou com o nome de verdade");
                T.True(!File.Exists(aside) && !File.Exists(token), "sem sobras");
            }
            finally { RecycleCleanup(d); }
        }
    }
}
