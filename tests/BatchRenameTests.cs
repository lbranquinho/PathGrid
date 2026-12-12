using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime BrTime = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);

        static RenamePlan BrPlan(RenameOptions o, params string[] names)
        {
            return BatchRename.Build(names, null, o, null);
        }

        static string BrNew(RenameOptions o, string name)
        {
            return BrPlan(o, name).Rows[0].New;
        }

        static KeyValuePair<string, string> BrPair(string from, string to)
        {
            return new KeyValuePair<string, string>(from, to);
        }

        static MemLocation BrFolder(params string[] names)
        {
            var m = new MemLocation();
            m.AddDir(@"X:\d");
            for (int i = 0; i < names.Length; i++) m.AddFile(@"X:\d\" + names[i], IoBytes(10 + i, i + 1), BrTime);
            return m;
        }

        static string BrName(ILocation loc, string path)
        {
            Item it = loc.Stat(path);
            return it == null ? null : it.Name;
        }

        // ---- regras ----

        public static void BatchRename_Find_ExtensionStaysOut()
        {
            var o = new RenameOptions { Find = "o", Replace = "0" };
            T.Eq("f0t0.jpg", BrNew(o, "foto.jpg"), "troca todas as ocorrências");
            o = new RenameOptions { Find = "jpg", Replace = "png" };
            RenamePlan p = BrPlan(o, "foto.jpg", "jpg.jpg");
            T.Eq("foto.jpg", p.Rows[0].New, "a extensão fica de fora");
            T.Eq(RenameRowState.Unchanged, p.Rows[0].State, "sem mudança");
            T.Eq("png.jpg", p.Rows[1].New, "só o nome");
            o.IncludeExtension = true;
            T.Eq("foto.png", BrNew(o, "foto.jpg"), "com a caixa marcada, a extensão entra");
            T.Eq(".gitignore", BrNew(new RenameOptions { Suffix = "" }, ".gitignore"), "sem regra nada muda");
            T.Eq("x.gitignore", BrNew(new RenameOptions { Prefix = "x" }, ".gitignore"), "nome que começa com ponto não tem extensão");
        }

        public static void BatchRename_Find_CaseAndLiteral()
        {
            T.Eq("X-X.txt", BrNew(new RenameOptions { Find = "a", Replace = "X" }, "A-a.txt"), "sem diferenciar maiúsculas");
            T.Eq("A-X.txt", BrNew(new RenameOptions { Find = "a", Replace = "X", MatchCase = true }, "A-a.txt"), "diferenciando");
            T.Eq("a$1b.txt", BrNew(new RenameOptions { Find = ".", Replace = "$1" }, "a.b.txt"), "sem expressão regular, ponto e $1 valem como texto");
            T.Eq("ab.txt", BrNew(new RenameOptions { Find = " (1)", Replace = "" }, "ab (1).txt"), "parênteses como texto; troca por nada");
            T.Eq("ab.txt", BrNew(new RenameOptions { Find = "", Replace = "zzz" }, "ab.txt"), "sem o que localizar, nada troca");
        }

        public static void BatchRename_Regex_GroupsAndErrors()
        {
            var o = new RenameOptions { Find = @"^(\d+)-(\w+)$", Replace = "$2_$1", UseRegex = true };
            T.Eq("praia_2024.jpg", BrNew(o, "2024-praia.jpg"), "grupos na troca");
            RenamePlan bad = BrPlan(new RenameOptions { Find = "(", Replace = "x", UseRegex = true }, "a.txt", "b.txt");
            T.True(bad.Error != null && bad.Error.StartsWith(BatchRename.TextBadRegex, StringComparison.Ordinal), "expressão inválida é dita");
            T.True(!bad.CanApply, "não aplica");
            T.Eq("a.txt", bad.Rows[0].New, "as linhas ficam como estão");
            T.Eq(0, bad.Changes + bad.Conflicts, "nada contado");
            T.Eq(bad.Error, BatchRename.Summary(bad), "o resumo é o erro");
            // retrocesso catastrófico: o limite de tempo vira erro, não trava
            RenamePlan slow = BrPlan(new RenameOptions { Find = "^(a+)+$", Replace = "x", UseRegex = true }, new string('a', 40) + "!.txt");
            T.Eq(BatchRename.TextSlowRegex, slow.Error, "expressão lenta demais");
        }

        public static void BatchRename_PrefixSuffix_Folders()
        {
            var o = new RenameOptions { Prefix = "IMG_", Suffix = "_ok" };
            T.Eq("IMG_foto_ok.jpg", BrNew(o, "foto.jpg"), "antes e depois do nome, antes da extensão");
            RenamePlan p = BatchRename.Build(new[] { "v1.0", "v1.0" }, new[] { true, false }, o, null);
            T.Eq("IMG_v1.0_ok", p.Rows[0].New, "pasta: o nome inteiro");
            T.Eq("IMG_v1_ok.0", p.Rows[1].New, "arquivo: a extensão fica");
        }

        public static void BatchRename_Number_FollowsListOrder()
        {
            var o = new RenameOptions { Number = RenameNumber.End, NumberStart = 5, NumberStep = 10, NumberDigits = 3, Suffix = "_" };
            RenamePlan p = BrPlan(o, "z.txt", "a.txt", "m.txt");
            T.Eq("z_005.txt", p.Rows[0].New, "o primeiro da lista leva o início");
            T.Eq("a_015.txt", p.Rows[1].New, "passo");
            T.Eq("m_025.txt", p.Rows[2].New, "na ordem recebida, não na alfabética");
            o = new RenameOptions { Number = RenameNumber.Start, NumberStart = 1, NumberStep = 1, NumberDigits = 2, Prefix = " - " };
            T.Eq("01 - a.txt", BrNew(o, "a.txt"), "no início, antes do prefixo");
            T.Eq("1000", BatchRename.NumberText(1000, 3), "mais dígitos que o pedido: o número inteiro");
            T.Eq("7", BatchRename.NumberText(7, 0), "pelo menos um dígito");
            T.Eq("-07", BatchRename.NumberText(-7, 2), "negativo");
            // um item sem outra mudança também conta na numeração
            o = new RenameOptions { Find = "^.*$", Replace = "Foto ", UseRegex = true, Number = RenameNumber.End, NumberDigits = 2 };
            p = BrPlan(o, "b.jpg", "a.jpg");
            T.Eq("Foto 01.jpg", p.Rows[0].New, "nome novo com número");
            T.Eq("Foto 02.jpg", p.Rows[1].New, "segundo");
        }

        public static void BatchRename_Case()
        {
            T.Eq("minha foto.JPG", BrNew(new RenameOptions { Case = RenameCase.Lower }, "Minha FOTO.JPG"), "minúsculas, extensão de fora");
            T.Eq("MINHA FOTO.jpg", BrNew(new RenameOptions { Case = RenameCase.Upper }, "Minha foto.jpg"), "maiúsculas");
            T.Eq("Férias Em São-Paulo_2.jpg", BrNew(new RenameOptions { Case = RenameCase.Words }, "fÉRIAS em são-paulo_2.jpg"), "cada palavra");
            T.Eq("Relatório final de 2024.txt", BrNew(new RenameOptions { Case = RenameCase.First }, "RELATÓRIO FINAL de 2024.txt"), "só a primeira");
            T.Eq("minha foto.jpg", BrNew(new RenameOptions { Case = RenameCase.Lower, IncludeExtension = true }, "Minha FOTO.JPG"), "com a extensão");
            // o prefixo entra como foi escrito
            T.Eq("IMG_foto.jpg", BrNew(new RenameOptions { Case = RenameCase.Lower, Prefix = "IMG_" }, "FOTO.jpg"), "maiúsculas não mexem no prefixo");
            RenamePlan p = BrPlan(new RenameOptions { Case = RenameCase.Upper }, "a.txt");
            T.Eq(RenameRowState.Ok, p.Rows[0].State, "mudar só a caixa é mudança, não conflito");
            T.True(p.CanApply, "aplica");
        }

        public static void BatchRename_Conflicts_Marked()
        {
            // nome repetido entre os resultados
            RenamePlan p = BrPlan(new RenameOptions { Find = @"\d", Replace = "", UseRegex = true }, "a1.txt", "a2.txt", "b.txt");
            T.Eq(RenameRowState.Conflict, p.Rows[0].State, "repetido 1");
            T.Eq(BatchRename.TextSameName, p.Rows[1].Problem, "repetido 2");
            T.Eq(RenameRowState.Unchanged, p.Rows[2].State, "o que não muda");
            T.Eq(2, p.Conflicts, "dois conflitos");
            T.True(!p.CanApply, "com conflito não aplica");
            // repetido com um item do lote que não muda
            p = BrPlan(new RenameOptions { Find = "^b$", Replace = "a", UseRegex = true }, "a.txt", "b.txt");
            T.Eq(RenameRowState.Unchanged, p.Rows[0].State, "a fica");
            T.Eq(BatchRename.TextSameName, p.Rows[1].Problem, "b não pode virar a");
            // já existe na pasta, fora do lote (sem diferenciar maiúsculas)
            p = BatchRename.Build(new[] { "b.txt", "c.txt" }, null, new RenameOptions { Prefix = "x" }, new[] { "XB.TXT", "b.txt", "c.txt" });
            T.Eq(BatchRename.TextExists, p.Rows[0].Problem, "ocupado por outro item");
            T.Eq(RenameRowState.Ok, p.Rows[1].State, "os nomes do próprio lote não contam como ocupados");
            // caractere proibido, nome reservado, fim com ponto, nome vazio, nome longo
            T.Eq(BatchRename.TextBadChar + "?", BrPlan(new RenameOptions { Suffix = "?" }, "a.txt").Rows[0].Problem, "caractere proibido");
            T.Eq(BatchRename.TextBadChar + ":", BrPlan(new RenameOptions { Prefix = "c:" }, "a.txt").Rows[0].Problem, "dois-pontos");
            T.Eq(BatchRename.TextReserved, BrPlan(new RenameOptions { Find = "a", Replace = "NUL" }, "a.txt").Rows[0].Problem, "NUL.txt é reservado");
            T.Eq(BatchRename.TextReserved, BrPlan(new RenameOptions { Find = "a", Replace = "com1" }, "a.txt").Rows[0].Problem, "com1");
            p = BatchRename.Build(new[] { "pasta" }, new[] { true }, new RenameOptions { Suffix = "." }, null);
            T.Eq(BatchRename.TextEnding, p.Rows[0].Problem, "termina com ponto");
            T.Eq(BatchRename.TextEnding, BrPlan(new RenameOptions { Suffix = " ", IncludeExtension = true }, "a.txt").Rows[0].Problem, "termina com espaço");
            p = BatchRename.Build(new[] { "pasta" }, new[] { true }, new RenameOptions { Find = "pasta", Replace = "" }, null);
            T.Eq(BatchRename.TextEmpty, p.Rows[0].Problem, "nome vazio");
            T.Eq(BatchRename.TextTooLong, BrPlan(new RenameOptions { Prefix = new string('x', 255) }, "a.txt").Rows[0].Problem, "longo demais");
            T.True(BatchRename.NameProblem("ok é isso.txt") == null, "nome bom");
        }

        public static void BatchRename_Swap_IsNotConflict()
        {
            // a numeração troca os dois nomes entre si
            var o = new RenameOptions { Find = "^.*$", Replace = "", UseRegex = true, Number = RenameNumber.End };
            RenamePlan p = BrPlan(o, "2.txt", "1.txt");
            T.Eq("1.txt", p.Rows[0].New, "2 vira 1");
            T.Eq("2.txt", p.Rows[1].New, "1 vira 2");
            T.Eq(0, p.Conflicts, "troca dentro do lote não é conflito");
            T.True(p.CanApply, "aplica");
            T.Eq(2, p.Pairs().Count, "os dois pares");
        }

        public static void BatchRename_Summary_Texts()
        {
            RenamePlan p = BrPlan(new RenameOptions { Find = "a", Replace = "b" }, "a.txt", "c.txt", "d.txt");
            T.Eq("1 item será renomeado; 2 ficam como estão.", BatchRename.Summary(p), "resumo");
            p = BrPlan(new RenameOptions { Find = @"\d", Replace = "", UseRegex = true }, "a1.txt", "a2.txt", "b3.txt");
            T.Eq("2 conflitos; 1 item será renomeado.", BatchRename.Summary(p), "com conflitos");
            p = BrPlan(new RenameOptions(), "a.txt");
            T.True(!p.CanApply, "sem mudança não há o que aplicar");
            T.Eq("12 itens renomeados.", BatchRename.DoneText(12), "fim");
            T.Eq("renomear 1 item", BatchRename.JournalTitle(1), "título do desfazer");
        }

        public static void BatchRename_Build_20000_Fast()
        {
            var names = new string[20000];
            for (int i = 0; i < names.Length; i++) names[i] = "IMG_" + (i * 7) + " férias.jpg";
            var o = new RenameOptions { Find = @"^IMG_(\d+)", Replace = "Foto $1", UseRegex = true, Case = RenameCase.Words, Number = RenameNumber.End, NumberDigits = 5, Suffix = " " };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RenamePlan p = BatchRename.Build(names, null, o, names);
            long ms = clock.ElapsedMilliseconds;
            T.True(p.Error == null, "sem erro: " + p.Error);
            T.Eq(20000, p.Changes, "todos mudam");
            T.Eq("Foto 7 Férias 00002.jpg", p.Rows[1].New, "regras aplicadas");
            T.True(ms < 1000, "a prévia de 20.000 itens cabe numa pausa de digitação: " + ms + " ms");
        }

        // ---- aplicar ----

        public static void BatchRename_Apply_OneJournal_UndoRestoresAll()
        {
            MemLocation m = BrFolder("a.txt", "b.txt", "c.txt");
            m.AddDir(@"X:\d\pasta");
            m.AddFile(@"X:\d\pasta\dentro.txt", IoBytes(5, 9), BrTime);
            byte[] a = m.Read(@"X:\d\a.txt");
            Journal j = BatchRename.Apply(m, @"X:\d", new[] { BrPair("a.txt", "1.txt"), BrPair("b.txt", "2.txt"), BrPair("c.txt", "c.txt"), BrPair("pasta", "nova") });
            T.Eq(3, j.Count, "um passo por item que muda");
            T.Eq("renomear 3 itens", j.Title, "título");
            T.True(IoSame(a, m.Read(@"X:\d\1.txt")), "a virou 1");
            T.True(UnExists(m, @"X:\d\2.txt") && UnExists(m, @"X:\d\c.txt") && UnExists(m, @"X:\d\nova\dentro.txt"), "os outros");
            T.True(!UnExists(m, @"X:\d\a.txt") && !UnExists(m, @"X:\d\pasta"), "os nomes antigos saíram");
            var s = new UndoStack();
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(3, r.Undone, "tudo desfeito de uma vez");
            T.Eq(0, r.SkippedChanged.Count + r.Failed.Count, "nada ficou");
            T.True(IoSame(a, m.Read(@"X:\d\a.txt")), "a voltou");
            T.True(UnExists(m, @"X:\d\b.txt") && UnExists(m, @"X:\d\pasta\dentro.txt") && !UnExists(m, @"X:\d\1.txt") && !UnExists(m, @"X:\d\nova"), "tudo como antes");
            T.Eq(0, s.Count, "o diário saiu da pilha");
        }

        public static void BatchRename_Apply_Swap_UsesIntermediateName()
        {
            MemLocation m = BrFolder("a.txt", "b.txt");
            byte[] a = m.Read(@"X:\d\a.txt"), b = m.Read(@"X:\d\b.txt");
            var probe = new JobProbe(m);
            var steps = new List<string>();
            probe.BeforeRename = (from, to) => steps.Add(PathUtil.Name(from) + ">" + PathUtil.Name(to));
            Journal j = BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "b.txt"), BrPair("b.txt", "a.txt") });
            T.Eq(3, steps.Count, "três passos: um nome intermediário");
            T.True(steps[0].StartsWith("a.txt>a.txt" + Tuning.RenameTempMark, StringComparison.Ordinal), "o primeiro sai do caminho: " + steps[0]);
            T.Eq("b.txt>a.txt", steps[1], "o outro toma o lugar");
            T.True(IoSame(a, m.Read(@"X:\d\b.txt")) && IoSame(b, m.Read(@"X:\d\a.txt")), "os conteúdos trocaram de nome");
            int count = 0;
            m.List(@"X:\d", delegate(IList<Item> chunk) { count += chunk.Count; }, System.Threading.CancellationToken.None);
            T.Eq(2, count, "nenhum nome intermediário ficou");
            var s = new UndoStack();
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(3, r.Undone, "os três passos voltam");
            T.Eq(0, r.SkippedChanged.Count + r.Failed.Count, "sem sobras");
            T.True(IoSame(a, m.Read(@"X:\d\a.txt")) && IoSame(b, m.Read(@"X:\d\b.txt")), "desfeito: cada um com o seu nome");
        }

        public static void BatchRename_Apply_ChainsAndCycles()
        {
            // corrente (d vira e, c vira d), roda de três (1,2,3) e um item que espera a roda (x vira 1)
            MemLocation m = BrFolder("c.txt", "d.txt", "1.txt", "2.txt", "3.txt", "x.txt");
            var before = new Dictionary<string, byte[]>();
            foreach (string n in new[] { "c.txt", "d.txt", "1.txt", "2.txt", "3.txt", "x.txt" }) before[n] = m.Read(@"X:\d\" + n);
            var pairs = new[]
            {
                BrPair("c.txt", "d.txt"), BrPair("d.txt", "e.txt"),
                BrPair("x.txt", "1.txt"), BrPair("1.txt", "2.txt"), BrPair("2.txt", "3.txt"), BrPair("3.txt", "y.txt")
            };
            Journal j = BatchRename.Apply(m, @"X:\d", pairs);
            T.Eq(6, j.Count, "corrente não precisa de nome intermediário");
            foreach (KeyValuePair<string, string> p in pairs)
                T.True(IoSame(before[p.Key], m.Read(@"X:\d\" + p.Value)), p.Key + " virou " + p.Value);
            // agora a roda fechada, com um de fora esperando
            m = BrFolder("1.txt", "2.txt", "3.txt", "x.txt");
            foreach (string n in new[] { "1.txt", "2.txt", "3.txt", "x.txt" }) before[n] = m.Read(@"X:\d\" + n);
            pairs = new[] { BrPair("x.txt", "z.txt"), BrPair("1.txt", "2.txt"), BrPair("2.txt", "3.txt"), BrPair("3.txt", "1.txt") };
            j = BatchRename.Apply(m, @"X:\d", pairs);
            T.Eq(5, j.Count, "a roda de três custa um passo a mais");
            foreach (KeyValuePair<string, string> p in pairs)
                T.True(IoSame(before[p.Key], m.Read(@"X:\d\" + p.Value)), "roda: " + p.Key + " virou " + p.Value);
            var s = new UndoStack();
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(5, r.Undone, "a roda volta inteira");
            foreach (string n in new[] { "1.txt", "2.txt", "3.txt", "x.txt" })
                T.True(IoSame(before[n], m.Read(@"X:\d\" + n)), "de volta: " + n);
            T.True(!UnExists(m, @"X:\d\z.txt"), "z saiu");
        }

        public static void BatchRename_Apply_CycleInAnyOrder()
        {
            // a roda vem fora de ordem, com um item parado no meio da lista
            MemLocation m = BrFolder("a.txt", "b.txt", "w.txt", "livre.txt");
            byte[] a = m.Read(@"X:\d\a.txt"), b = m.Read(@"X:\d\b.txt"), w = m.Read(@"X:\d\w.txt");
            Journal j = BatchRename.Apply(m, @"X:\d", new[] { BrPair("w.txt", "a.txt"), BrPair("livre.txt", "livre.txt"), BrPair("a.txt", "b.txt"), BrPair("b.txt", "w.txt") });
            T.Eq(4, j.Count, "roda de três");
            T.True(IoSame(w, m.Read(@"X:\d\a.txt")) && IoSame(a, m.Read(@"X:\d\b.txt")) && IoSame(b, m.Read(@"X:\d\w.txt")), "cada um no nome novo");
        }

        public static void BatchRename_Apply_CaseOnly()
        {
            MemLocation m = BrFolder("a.txt", "b.txt");
            Journal j = BatchRename.Apply(m, @"X:\d", new[] { BrPair("a.txt", "A.TXT"), BrPair("b.txt", "B.txt") });
            T.Eq(2, j.Count, "direto, sem nome intermediário");
            T.Eq("A.TXT", BrName(m, @"X:\d\a.txt"), "a caixa mudou");
            T.Eq("B.txt", BrName(m, @"X:\d\b.txt"), "a caixa mudou 2");
            var s = new UndoStack();
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(2, r.Undone, "desfeito");
            T.Eq("a.txt", BrName(m, @"X:\d\A.TXT"), "a caixa voltou");
        }

        public static void BatchRename_Apply_CaseOnly_RealDisk_AndSwap()
        {
            string d = T.TempDir();
            File.WriteAllText(Path.Combine(d, "relatório.txt"), "um");
            File.WriteAllText(Path.Combine(d, "b.txt"), "dois");
            File.WriteAllText(Path.Combine(d, "c.txt"), "três");
            FsLocation loc = FsLocation.Instance;
            Journal j = BatchRename.Apply(loc, d, new[] { BrPair("relatório.txt", "RELATÓRIO.TXT"), BrPair("b.txt", "c.txt"), BrPair("c.txt", "b.txt") });
            var names = Directory.GetFiles(d).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            T.Eq("RELATÓRIO.TXT|b.txt|c.txt", string.Join("|", names), "no disco: caixa trocada e nenhum intermediário");
            T.Eq("dois", File.ReadAllText(Path.Combine(d, "c.txt")), "b virou c");
            T.Eq("três", File.ReadAllText(Path.Combine(d, "b.txt")), "c virou b");
            var s = new UndoStack();
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(0, r.SkippedChanged.Count + r.Failed.Count, "desfez sem sobras: " + r.Message);
            names = Directory.GetFiles(d).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            T.Eq("b.txt|c.txt|relatório.txt", string.Join("|", names), "no disco: tudo de volta");
            T.Eq("dois", File.ReadAllText(Path.Combine(d, "b.txt")), "b de volta");
        }

        public static void BatchRename_Apply_FailureMidway_RollsBack()
        {
            MemLocation m = BrFolder("a.txt", "b.txt", "c.txt", "d.txt");
            var probe = new JobProbe(m);
            probe.BeforeRename = (from, to) => { if (PathUtil.Name(from) == "c.txt") throw new UnauthorizedAccessException("Acesso negado."); };
            BatchRenameException got = null;
            try { BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "1.txt"), BrPair("b.txt", "2.txt"), BrPair("c.txt", "3.txt"), BrPair("d.txt", "4.txt") }); }
            catch (BatchRenameException ex) { got = ex; }
            T.True(got != null, "a falha no meio é lançada");
            T.True(got.Left == null, "tudo voltou: nada fica para o desfazer");
            T.True(got.Message.Contains("\"c.txt\"") && got.Message.Contains("Acesso negado") && got.Message.Contains("voltou ao nome anterior"), "explica: " + got.Message);
            foreach (string n in new[] { "a.txt", "b.txt", "c.txt", "d.txt" }) T.True(UnExists(m, @"X:\d\" + n), "ficou como estava: " + n);
            foreach (string n in new[] { "1.txt", "2.txt", "3.txt", "4.txt" }) T.True(!UnExists(m, @"X:\d\" + n), "nome novo desfeito: " + n);
            // falha logo no primeiro: nada tinha sido feito
            probe.BeforeRename = (from, to) => { throw new IOException("em uso"); };
            got = null;
            try { BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "1.txt") }); }
            catch (BatchRenameException ex) { got = ex; }
            T.True(got != null && got.Message.EndsWith(BatchRename.TextNothingChanged, StringComparison.Ordinal), "nada foi alterado: " + (got == null ? "" : got.Message));
        }

        public static void BatchRename_Apply_Failure_InSwap_RollsBackIntermediate()
        {
            MemLocation m = BrFolder("a.txt", "b.txt");
            byte[] a = m.Read(@"X:\d\a.txt"), b = m.Read(@"X:\d\b.txt");
            var probe = new JobProbe(m);
            probe.BeforeRename = (from, to) => { if (PathUtil.Name(from) == "b.txt" && PathUtil.Name(to) == "a.txt") throw new IOException("em uso"); };
            T.Throws<BatchRenameException>(() => BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "b.txt"), BrPair("b.txt", "a.txt") }), "falha no meio da troca");
            T.True(IoSame(a, m.Read(@"X:\d\a.txt")) && IoSame(b, m.Read(@"X:\d\b.txt")), "o que foi para o nome intermediário voltou");
            int count = 0;
            m.List(@"X:\d", delegate(IList<Item> chunk) { count += chunk.Count; }, System.Threading.CancellationToken.None);
            T.Eq(2, count, "sem nome intermediário sobrando");
        }

        public static void BatchRename_Apply_RollbackFails_LeftGoesToUndo()
        {
            MemLocation m = BrFolder("a.txt", "b.txt", "c.txt");
            var probe = new JobProbe(m);
            bool block = true;
            probe.BeforeRename = (from, to) =>
            {
                if (!block) return;
                if (PathUtil.Name(from) == "c.txt") throw new IOException("em uso");
                if (PathUtil.Name(from) == "1.txt") throw new IOException("bloqueado");   // a volta de a
            };
            BatchRenameException got = null;
            try { BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "1.txt"), BrPair("b.txt", "2.txt"), BrPair("c.txt", "3.txt") }); }
            catch (BatchRenameException ex) { got = ex; }
            T.True(got != null && got.Left != null, "o que não voltou vai num diário");
            T.Eq(1, got.Left.Count, "só o passo que não voltou");
            T.True(got.Message.Contains("Ctrl+Z"), "explica como terminar: " + got.Message);
            T.True(UnExists(m, @"X:\d\1.txt") && UnExists(m, @"X:\d\b.txt") && UnExists(m, @"X:\d\c.txt"), "b voltou, a ficou com o nome novo");
            block = false;
            var s = new UndoStack();
            s.Push(got.Left);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(1, r.Undone, "o desfazer termina a volta");
            T.True(UnExists(m, @"X:\d\a.txt") && !UnExists(m, @"X:\d\1.txt"), "a voltou");
        }

        public static void BatchRename_Apply_Rollback_ChecksItemIsStillTheSame()
        {
            // enquanto o lote roda, outro programa troca o arquivo que já tinha ganhado o nome novo: a volta não o leva
            MemLocation m = BrFolder("a.txt", "b.txt", "c.txt");
            m.AddDir(@"X:\d\pasta");
            var probe = new JobProbe(m);
            probe.BeforeRename = (from, to) =>
            {
                if (PathUtil.Name(from) != "c.txt") return;
                m.AddFile(@"X:\d\2.txt", IoBytes(777, 5), BrTime.AddHours(2));   // o que era b, agora com outro conteúdo
                throw new IOException("em uso");
            };
            BatchRenameException got = null;
            try { BatchRename.Apply(probe, @"X:\d", new[] { BrPair("pasta", "nova"), BrPair("a.txt", "1.txt"), BrPair("b.txt", "2.txt"), BrPair("c.txt", "3.txt") }); }
            catch (BatchRenameException ex) { got = ex; }
            T.True(got != null && got.Left != null, "a volta parou e o resto ficou num diário");
            T.Eq(3, got.Left.Count, "o passo que não bateu e os anteriores a ele");
            T.True(got.Message.Contains("\"2.txt\" foi alterado") && got.Message.Contains("Ctrl+Z"), "explica: " + got.Message);
            T.Eq(777, (int)m.Stat(@"X:\d\2.txt").Size, "o arquivo trocado ficou onde estava");
            T.True(!UnExists(m, @"X:\d\b.txt"), "e não ganhou o nome antigo");
            T.True(UnExists(m, @"X:\d\1.txt") && UnExists(m, @"X:\d\nova") && UnExists(m, @"X:\d\c.txt"), "a volta parou ali: os anteriores ficam para o Ctrl+Z");
            var s = new UndoStack();
            s.Push(got.Left);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(2, r.Undone, "o Ctrl+Z volta os que ainda estão como o lote deixou");
            T.Eq(1, r.SkippedChanged.Count, "e deixa o alterado");
            T.True(UnExists(m, @"X:\d\a.txt") && UnExists(m, @"X:\d\pasta") && UnExists(m, @"X:\d\2.txt"), "a e a pasta voltaram; 2 fica");
            // o item que sumiu do nome novo também para a volta
            m = BrFolder("a.txt", "b.txt");
            probe = new JobProbe(m);
            probe.BeforeRename = (from, to) =>
            {
                if (PathUtil.Name(from) != "b.txt") return;
                m.DeletePermanent(@"X:\d\1.txt");
                throw new IOException("em uso");
            };
            got = null;
            try { BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "1.txt"), BrPair("b.txt", "2.txt") }); }
            catch (BatchRenameException ex) { got = ex; }
            T.True(got != null && got.Left != null && got.Left.Count == 1, "sumiu: fica no diário, sem erro de renomear");
        }

        public static void BatchRename_Apply_ChecksBeforeTouching()
        {
            MemLocation m = BrFolder("a.txt", "b.txt", "outro.txt");
            var probe = new JobProbe(m);
            int renames = 0;
            probe.BeforeRename = (from, to) => renames++;
            T.Throws<IOException>(() => BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "x.txt"), BrPair("b.txt", "OUTRO.txt") }), "lugar ocupado por quem não é do lote");
            T.Throws<IOException>(() => BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "x.txt"), BrPair("sumiu.txt", "y.txt") }), "item que não existe mais");
            T.Throws<IOException>(() => BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "x.txt"), BrPair("b.txt", "X.TXT") }), "dois com o mesmo nome");
            T.Throws<ArgumentException>(() => BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "x.txt"), BrPair("b.txt", "a?.txt") }), "caractere proibido");
            T.Throws<ArgumentException>(() => BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "x.txt"), BrPair("b.txt", "nul.txt") }), "nome reservado");
            T.Throws<ArgumentException>(() => BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "x.txt"), BrPair("A.TXT", "y.txt") }), "o mesmo item duas vezes");
            T.Eq(0, renames, "nenhuma recusa mexeu em nada");
            T.True(UnExists(m, @"X:\d\a.txt") && UnExists(m, @"X:\d\b.txt") && !UnExists(m, @"X:\d\x.txt"), "tudo como estava");
            T.Eq(0, BatchRename.Apply(probe, @"X:\d", new[] { BrPair("a.txt", "a.txt") }).Count, "nada a mudar: diário vazio");
        }

        public static void BatchRename_Undo_ChecksNewNameStillThere()
        {
            MemLocation m = BrFolder("a.txt", "b.txt", "c.txt", "d.txt");
            Journal j = BatchRename.Apply(m, @"X:\d", new[] { BrPair("a.txt", "1.txt"), BrPair("b.txt", "2.txt"), BrPair("c.txt", "3.txt"), BrPair("d.txt", "4.txt") });
            // depois: o dono renomeou um, trocou o conteúdo de outro e pôs um arquivo no nome antigo de um terceiro
            m.Rename(@"X:\d\1.txt", @"X:\d\meu.txt");
            m.AddFile(@"X:\d\2.txt", IoBytes(999, 7), BrTime.AddHours(1));
            m.AddFile(@"X:\d\c.txt", IoBytes(3, 3), BrTime);
            var s = new UndoStack();
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(1, r.Undone, "só o que ainda está como a renomeação deixou");
            T.Eq(3, r.SkippedChanged.Count, "os três mexidos ficam como estão");
            T.Eq(0, r.Failed.Count, "sem erro de E/S");
            T.True(UnExists(m, @"X:\d\d.txt") && !UnExists(m, @"X:\d\4.txt"), "d voltou");
            T.True(UnExists(m, @"X:\d\meu.txt") && !UnExists(m, @"X:\d\a.txt"), "o renomeado pelo dono fica");
            T.Eq(999, (int)m.Stat(@"X:\d\2.txt").Size, "o alterado fica com o nome novo");
            T.True(UnExists(m, @"X:\d\3.txt") && m.Stat(@"X:\d\c.txt").Size == 3, "o nome antigo ocupado não é pisado");
            T.True(r.Message.StartsWith("Desfeito em parte", StringComparison.Ordinal), "a mensagem conta: " + r.Message);
        }

        public static void BatchRename_Undo_Swap_OneGone_NothingOverwritten()
        {
            MemLocation m = BrFolder("a.txt", "b.txt");
            byte[] b = m.Read(@"X:\d\b.txt");
            Journal j = BatchRename.Apply(m, @"X:\d", new[] { BrPair("a.txt", "b.txt"), BrPair("b.txt", "a.txt") });
            m.DeletePermanent(@"X:\d\b.txt");   // o que era a (agora b) foi apagado pelo dono
            var s = new UndoStack();
            s.Push(j);
            UndoResult r = UnUndo(s, new CopyQueue(), false);
            T.Eq(0, r.Failed.Count, "sem erro de E/S: " + r.Message);
            T.True(IoSame(b, m.Read(@"X:\d\b.txt")), "o que sobrou voltou ao nome dele");
            T.True(!UnExists(m, @"X:\d\a.txt"), "o apagado não reaparece");
        }

        public static void BatchRename_Apply_Large_Shifts()
        {
            // 2.000 itens numerados de novo, cada um tomando o nome do seguinte: uma corrente só, sem intermediário
            var m = new MemLocation();
            m.AddDir(@"X:\d");
            var pairs = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < 2000; i++)
            {
                m.AddFile(@"X:\d\f" + i + ".txt", new[] { (byte)(i % 251) }, BrTime);
                pairs.Add(BrPair("f" + i + ".txt", "f" + (i + 1) + ".txt"));
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Journal j = BatchRename.Apply(m, @"X:\d", pairs);
            T.Eq(2000, j.Count, "um passo por item");
            T.True(clock.ElapsedMilliseconds < 5000, "sem custo quadrático: " + clock.ElapsedMilliseconds + " ms");
            T.Eq((byte)(1999 % 251), m.Read(@"X:\d\f2000.txt")[0], "o último andou");
            T.True(!UnExists(m, @"X:\d\f0.txt"), "o primeiro nome ficou livre");
        }
    }
}
