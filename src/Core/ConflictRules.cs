using System;

namespace PathGrid.Core
{
    public enum JobKind { Copy, Move, Delete }
    public enum ConflictPolicy { AskAtEnd, Skip, Replace, KeepBoth }
    public enum ConflictChoice { Replace, Skip, KeepBoth, ReplaceIfNewer }
    public enum Decision { Copy, SkipIdentical, Conflict, Skip, Replace, KeepBoth }

    public static class ConflictRules
    {
        public static bool Identical(Item source, Item existing)
        {
            if (source.IsDir || existing.IsDir) return false;
            if (source.Size != existing.Size) return false;
            double diff = Math.Abs((source.ModifiedUtc - existing.ModifiedUtc).TotalSeconds);
            return diff <= Tuning.IdenticalToleranceSeconds;
        }

        public static Decision Decide(Item source, Item existing, JobKind kind, ConflictPolicy policy)
        {
            if (kind == JobKind.Delete) throw new ArgumentException("Excluir nao tem regra de conflito.", "kind");
            if (existing == null) return Decision.Copy;
            if (source.IsDir != existing.IsDir) return Decision.Conflict;
            if (source.IsDir) return Decision.Copy; // pastas se mesclam
            // Mover nunca pula por suposicao: pular apagaria a origem.
            if (kind == JobKind.Copy && Identical(source, existing)) return Decision.SkipIdentical;
            switch (policy)
            {
                case ConflictPolicy.Skip: return Decision.Skip;
                case ConflictPolicy.Replace: return Decision.Replace;
                case ConflictPolicy.KeepBoth: return Decision.KeepBoth;
                default: return Decision.Conflict;
            }
        }

        public static Decision Apply(ConflictChoice choice, Item source, Item existing)
        {
            switch (choice)
            {
                case ConflictChoice.Replace: return Decision.Replace;
                case ConflictChoice.KeepBoth: return Decision.KeepBoth;
                case ConflictChoice.ReplaceIfNewer:
                    // sem existente não há o que comparar: a cópia vale (o motor só chama com conflito de verdade)
                    return existing == null || source.ModifiedUtc > existing.ModifiedUtc ? Decision.Replace : Decision.Skip;
                default: return Decision.Skip;
            }
        }
    }
}
