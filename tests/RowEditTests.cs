using PathGrid.Core;
using System.Collections.Generic;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // Aplica as edições numa lista de linhas com marca de seleção, como o controle faz: inserir e apagar deslocam.
        static string ReApply(string[] before, bool[] sel, List<RowEdits.Op> ops)
        {
            var rows = new List<string>();
            for (int i = 0; i < before.Length; i++) rows.Add(sel[i] ? before[i].ToUpperInvariant() : before[i]);
            foreach (RowEdits.Op op in ops)
            {
                if (op.Insert) rows.Insert(op.Row, "+");
                else rows.RemoveAt(op.Row);
            }
            return string.Join(",", rows);
        }

        static string Rn(string s) { return s; }

        public static void RowEdits_InsertDelete_ShiftsSelection()
        {
            string[] a = { "a", "b", "c", "d", "e" };
            string[] b = { "a", "bb", "c", "e", "f" };   // b sai, bb entra, d sai, f entra no fim
            List<RowEdits.Op> ops = RowEdits.Compute(a, b, Rn, 10);
            T.True(ops != null, "só entradas e saídas");
            T.Eq(4, ops.Count, "quatro mudanças");
            // c e e selecionados antes: continuam marcados nas linhas novas; os que entram vêm sem marca
            T.Eq("a,+,C,E,+", ReApply(a, new[] { false, true, true, false, true }, ops), "a seleção acompanha os nomes");
        }

        public static void RowEdits_Same_NoOps_CaseInsensitive()
        {
            List<RowEdits.Op> ops = RowEdits.Compute(new[] { "A", "b" }, new[] { "a", "B" }, Rn, 10);
            T.True(ops != null && ops.Count == 0, "mesmos nomes: nada a fazer");
        }

        public static void RowEdits_Reorder_Or_TooMany_Null()
        {
            T.True(RowEdits.Compute(new[] { "a", "b", "c" }, new[] { "c", "b", "a" }, Rn, 10) == null, "outra ordem");
            T.True(RowEdits.Compute(new[] { "a", "b" }, new[] { "b", "a" }, Rn, 10) == null, "troca");
            T.True(RowEdits.Compute(new[] { "a" }, new[] { "a", "b", "c", "d" }, Rn, 2) == null, "mudanças demais");
            List<RowEdits.Op> all = RowEdits.Compute(new string[0], new[] { "x", "y" }, Rn, 2);
            T.True(all != null && all.Count == 2 && all[0].Insert && all[0].Row == 0 && all[1].Row == 1, "lista vazia: só entradas");
            List<RowEdits.Op> gone = RowEdits.Compute(new[] { "x", "y" }, new string[0], Rn, 2);
            T.True(gone != null && gone.Count == 2 && !gone[0].Insert && gone[0].Row == 0 && gone[1].Row == 0, "tudo sai: sempre a linha 0");
        }

        // Para onde foi a linha do topo (ou a que ficou no lugar dela).
        public static void RowEdits_MapRow()
        {
            string[] a = { "a", "b", "c", "d" };
            string[] b = { "x", "a", "c", "d" };
            List<RowEdits.Op> ops = RowEdits.Compute(a, b, Rn, 10);
            T.Eq(1, RowEdits.MapRow(ops, 0), "a desceu uma");
            T.Eq(2, RowEdits.MapRow(ops, 1), "b saiu: fica a que tomou o lugar (c)");
            T.Eq(3, RowEdits.MapRow(ops, 3), "d");
        }

        // A diferença de tamanho já passa do máximo: nem compara nem monta os dicionários.
        public static void RowEdits_CountGapOverMax_NullAtOnce()
        {
            var before = new List<string>();
            for (int i = 0; i < 1000; i++) before.Add("n" + i);
            var after = new List<string> { "x" };
            after.AddRange(before.GetRange(0, 900));
            int calls = 0;
            List<RowEdits.Op> ops = RowEdits.Compute(before, after, delegate(string n) { calls++; return n; }, 64);
            T.True(ops == null, "mudanças demais");
            T.Eq(0, calls, "nenhum nome lido");
        }

        // Uma operação falhou no meio: a lista que o controle mostra é a de antes com as primeiras aplicadas.
        public static void RowEdits_Partial_IsBeforeWithFirstOps()
        {
            string[] a = { "a", "b", "c", "d" };
            string[] b = { "x", "a", "c", "d", "y" };
            List<RowEdits.Op> ops = RowEdits.Compute(a, b, Rn, 10);
            T.Eq("a,b,c,d", string.Join(",", RowEdits.Partial(a, b, ops, 0)), "nenhuma");
            T.Eq("x,a,b,c,d", string.Join(",", RowEdits.Partial(a, b, ops, 1)), "entrou x");
            T.Eq("x,a,c,d", string.Join(",", RowEdits.Partial(a, b, ops, 2)), "saiu b");
            T.Eq(string.Join(",", b), string.Join(",", RowEdits.Partial(a, b, ops, ops.Count)), "todas: a lista nova");
        }
    }
}
