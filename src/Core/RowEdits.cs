using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    // De uma lista mostrada para a próxima, quando a ordem relativa não mudou: só linhas que entram e que saem. A lista
    // virtual do Windows desloca a seleção e o foco a cada linha inserida ou apagada, então a seleção acompanha os nomes
    // sem remarcar linha por linha. Nomes comparados sem caixa, como no resto da lista.
    public static class RowEdits
    {
        public struct Op
        {
            public bool Insert;   // false: apagar
            public int Row;       // a linha no momento da operação, com as anteriores já feitas
        }

        // null: a ordem mudou ou são mais de max mudanças.
        public static List<Op> Compute<T>(IList<T> before, IList<T> after, Func<T, string> name, int max)
        {
            // cada linha a mais ou a menos é uma operação: passou do máximo, nem compara
            if (Math.Abs(before.Count - after.Count) > max) return null;
            var ops = new List<Op>();
            Dictionary<string, int> inAfter = null;
            HashSet<string> inBefore = null;
            int i = 0, j = 0;
            while (i < before.Count || j < after.Count)
            {
                string a = i < before.Count ? name(before[i]) ?? "" : null;
                string b = j < after.Count ? name(after[j]) ?? "" : null;
                if (a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) { i++; j++; continue; }
                if (ops.Count >= max) return null;
                if (a == null) { ops.Add(new Op { Insert = true, Row = j++ }); continue; }
                if (b == null) { ops.Add(new Op { Insert = false, Row = j }); i++; continue; }
                if (inAfter == null)
                {
                    // só na primeira diferença: listas iguais não pagam os dicionários
                    inAfter = new Dictionary<string, int>(after.Count, StringComparer.OrdinalIgnoreCase);
                    for (int k = 0; k < after.Count; k++) inAfter[name(after[k]) ?? ""] = k;
                    inBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int k = 0; k < before.Count; k++) inBefore.Add(name(before[k]) ?? "");
                }
                int at;
                if (!inAfter.TryGetValue(a, out at)) { ops.Add(new Op { Insert = false, Row = j }); i++; continue; }
                if (at < j || inBefore.Contains(b)) return null;   // mudou de lugar
                ops.Add(new Op { Insert = true, Row = j++ });
            }
            return ops;
        }

        // A lista como fica depois das primeiras done operações (as linhas que entram vêm de after): o que o controle
        // mostra quando uma operação falhou no meio.
        public static List<T> Partial<T>(IList<T> before, IList<T> after, List<Op> ops, int done)
        {
            var list = new List<T>(before);
            for (int k = 0; k < done && k < ops.Count; k++)
            {
                Op op = ops[k];
                if (op.Insert) list.Insert(op.Row, after[op.Row]);
                else list.RemoveAt(op.Row);
            }
            return list;
        }

        // Onde fica, depois das operações, a linha que estava em row (se ela saiu, a que tomou o lugar).
        public static int MapRow(List<Op> ops, int row)
        {
            foreach (Op op in ops)
            {
                if (op.Insert) { if (op.Row <= row) row++; }
                else if (op.Row < row) row--;
            }
            return row;
        }
    }
}
