using PathGrid.Core;
using System;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static readonly DateTime RulesT0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        static Item RFile(long size, int secs)
        {
            return new Item { Name = "a.txt", Size = size, ModifiedUtc = RulesT0.AddSeconds(secs), Flags = ItemFlags.None };
        }

        static Item RDir()
        {
            return new Item { Name = "a.txt", Flags = ItemFlags.Directory, ModifiedUtc = RulesT0 };
        }

        public static void Rules_Identical_SameSizeWithin2s()
        {
            T.True(ConflictRules.Identical(RFile(10, 0), RFile(10, 2)), "+2 s");
            T.True(ConflictRules.Identical(RFile(10, 2), RFile(10, 0)), "-2 s");
            T.True(!ConflictRules.Identical(RFile(10, 0), RFile(10, 3)), "+3 s");
            T.True(!ConflictRules.Identical(RFile(10, 0), RFile(11, 0)), "tamanho diferente");
            T.True(!ConflictRules.Identical(RDir(), RDir()), "pastas nao sao identicas");
        }

        public static void Rules_NoExisting_Copies()
        {
            T.Eq(Decision.Copy, ConflictRules.Decide(RFile(1, 0), null, JobKind.Copy, ConflictPolicy.AskAtEnd), "copiar");
            T.Eq(Decision.Copy, ConflictRules.Decide(RFile(1, 0), null, JobKind.Move, ConflictPolicy.Skip), "mover");
        }

        public static void Rules_AskAtEnd_Copy_IdenticalSkipped_DifferentConflict()
        {
            T.Eq(Decision.SkipIdentical, ConflictRules.Decide(RFile(5, 0), RFile(5, 1), JobKind.Copy, ConflictPolicy.AskAtEnd), "identico");
            T.Eq(Decision.Conflict, ConflictRules.Decide(RFile(5, 0), RFile(6, 0), JobKind.Copy, ConflictPolicy.AskAtEnd), "tamanho");
            T.Eq(Decision.Conflict, ConflictRules.Decide(RFile(5, 0), RFile(5, 60), JobKind.Copy, ConflictPolicy.AskAtEnd), "data");
        }

        public static void Rules_AskAtEnd_Move_IdenticalIsConflict()
        {
            T.Eq(Decision.Conflict, ConflictRules.Decide(RFile(5, 0), RFile(5, 0), JobKind.Move, ConflictPolicy.AskAtEnd), "mover nunca pula por suposicao");
        }

        public static void Rules_Policies()
        {
            Item src = RFile(5, 0), other = RFile(6, 0);
            T.Eq(Decision.Skip,     ConflictRules.Decide(src, other, JobKind.Copy, ConflictPolicy.Skip), "pular");
            T.Eq(Decision.Replace,  ConflictRules.Decide(src, other, JobKind.Copy, ConflictPolicy.Replace), "substituir");
            T.Eq(Decision.KeepBoth, ConflictRules.Decide(src, other, JobKind.Copy, ConflictPolicy.KeepBoth), "manter os dois");
        }

        public static void Rules_Policy_Replace_IdenticalStillSkipped_OnCopy()
        {
            T.Eq(Decision.SkipIdentical, ConflictRules.Decide(RFile(5, 0), RFile(5, 0), JobKind.Copy, ConflictPolicy.Replace), "substituir");
            T.Eq(Decision.SkipIdentical, ConflictRules.Decide(RFile(5, 0), RFile(5, 0), JobKind.Copy, ConflictPolicy.KeepBoth), "manter os dois");
            T.Eq(Decision.Replace, ConflictRules.Decide(RFile(5, 0), RFile(5, 0), JobKind.Move, ConflictPolicy.Replace), "mover substitui");
        }

        public static void Rules_Apply_ReplaceIfNewer()
        {
            T.Eq(Decision.Replace, ConflictRules.Apply(ConflictChoice.ReplaceIfNewer, RFile(5, 10), RFile(5, 0)), "mais nova");
            T.Eq(Decision.Skip, ConflictRules.Apply(ConflictChoice.ReplaceIfNewer, RFile(5, -10), RFile(5, 0)), "mais velha");
            T.Eq(Decision.Skip, ConflictRules.Apply(ConflictChoice.ReplaceIfNewer, RFile(5, 0), RFile(5, 0)), "igual");
            T.Eq(Decision.Replace, ConflictRules.Apply(ConflictChoice.ReplaceIfNewer, RFile(5, 0), null), "o existente sumiu: não lança");
            T.Eq(Decision.Replace, ConflictRules.Apply(ConflictChoice.Replace, RFile(5, -10), RFile(5, 0)), "substituir");
            T.Eq(Decision.Skip, ConflictRules.Apply(ConflictChoice.Skip, RFile(5, 10), RFile(5, 0)), "pular");
            T.Eq(Decision.KeepBoth, ConflictRules.Apply(ConflictChoice.KeepBoth, RFile(5, 10), RFile(5, 0)), "manter");
        }

        public static void Rules_FileVersusFolder_IsConflict()
        {
            ConflictPolicy[] policies = { ConflictPolicy.AskAtEnd, ConflictPolicy.Skip, ConflictPolicy.Replace, ConflictPolicy.KeepBoth };
            foreach (ConflictPolicy p in policies)
            {
                T.Eq(Decision.Conflict, ConflictRules.Decide(RFile(1, 0), RDir(), JobKind.Copy, p), "arquivo sobre pasta " + p);
                T.Eq(Decision.Conflict, ConflictRules.Decide(RDir(), RFile(1, 0), JobKind.Move, p), "pasta sobre arquivo " + p);
            }
        }

        public static void Rules_FolderOnFolder_Merges()
        {
            T.Eq(Decision.Copy, ConflictRules.Decide(RDir(), RDir(), JobKind.Copy, ConflictPolicy.Skip), "copia");
            T.Eq(Decision.Copy, ConflictRules.Decide(RDir(), RDir(), JobKind.Move, ConflictPolicy.AskAtEnd), "move");
        }

        public static void Rules_Delete_Throws()
        {
            T.Throws<ArgumentException>(delegate { ConflictRules.Decide(RFile(1, 0), RFile(2, 0), JobKind.Delete, ConflictPolicy.AskAtEnd); }, "delete");
        }
    }
}
