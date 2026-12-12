using PathGrid.Core;
using System;
using System.Collections.Generic;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static CloseState BgState(params RunningOp[] ops)
        {
            var s = new CloseState();
            s.Running.AddRange(ops);
            return s;
        }

        public static void Background_Offer_OnlyWithCopyOrMoveStillRunning()
        {
            T.True(BackgroundRules.CanOffer(BgState(new RunningOp { Kind = OpKind.Copy, Title = "a" })), "cópia rodando");
            T.True(BackgroundRules.CanOffer(BgState(new RunningOp { Kind = OpKind.Undo, Title = "u" }, new RunningOp { Kind = OpKind.Move, Title = "m" })), "mover no meio de outras");
            T.True(!BackgroundRules.CanOffer(BgState(new RunningOp { Kind = OpKind.Copy, Title = "a", Cancelled = true })), "cópia já cancelada não");
            T.True(!BackgroundRules.CanOffer(BgState(new RunningOp { Kind = OpKind.DeletePermanent, Title = "d" })), "só exclusão não");
            T.True(!BackgroundRules.CanOffer(BgState(new RunningOp { Kind = OpKind.Rename, Title = "r" })), "só renomear não");
            T.True(!BackgroundRules.CanOffer(new CloseState { Undecided = 2 }), "só pendências não");
            T.True(!BackgroundRules.CanOffer(new CloseState()) && !BackgroundRules.CanOffer(null), "nada rodando não");
            CloseState s = BgState(new RunningOp { Kind = OpKind.Copy, Title = "Copiar 3 itens" });
            string ask = BackgroundRules.AskText(s);
            T.True(ask.StartsWith(CloseRules.AskText(s), StringComparison.Ordinal), "a pergunta de sempre vem primeiro");
            T.True(ask.EndsWith(BackgroundRules.TextOffer, StringComparison.Ordinal), "e a oferta no fim");
        }

        public static void Background_Tip_ProgressOfActiveJobs_FitsTheIcon()
        {
            T.Eq("PathGrid", BackgroundRules.Tip(null), "sem trabalhos");
            T.Eq("PathGrid", BackgroundRules.Tip(new List<JobProgress> { new JobProgress { State = JobState.Finished, BytesDone = 5, BytesTotal = 5 } }), "só terminados");
            var one = new JobProgress { State = JobState.Running, BytesDone = 420, BytesTotal = 1000 };
            T.Eq("PathGrid: 42% (1 trabalho)", BackgroundRules.Tip(new List<JobProgress> { one }), "um trabalho");
            var two = new List<JobProgress>
            {
                one, new JobProgress { State = JobState.Queued, BytesDone = 0, BytesTotal = 3000 },
                new JobProgress { State = JobState.Finished, BytesDone = 9000, BytesTotal = 9000 }, new JobProgress { State = JobState.Cancelled, BytesTotal = 9000 }, null
            };
            T.Eq("PathGrid: 10% (2 trabalhos)", BackgroundRules.Tip(two), "soma só os que ainda rodam");
            T.Eq("PathGrid: 99% (1 trabalho)", BackgroundRules.Tip(new List<JobProgress> { new JobProgress { State = JobState.Running, BytesDone = 1000, BytesTotal = 1000 } }),
                "100% só depois de terminar");
            T.Eq("PathGrid: copiando (1 trabalho)", BackgroundRules.Tip(new List<JobProgress> { new JobProgress { State = JobState.Running, Counting = true, BytesDone = 5, BytesTotal = 10 } }),
                "ainda contando: sem porcentagem");
            T.Eq("PathGrid: copiando (1 trabalho)", BackgroundRules.Tip(new List<JobProgress> { new JobProgress { State = JobState.Queued } }), "total desconhecido");
            T.Eq("PathGrid: pausado (1 trabalho)", BackgroundRules.Tip(new List<JobProgress> { new JobProgress { State = JobState.Paused, BytesDone = 1, BytesTotal = 2 } }), "tudo pausado");
            var many = new List<JobProgress>();
            for (int i = 0; i < 1234567; i += 1000) many.Add(new JobProgress { State = JobState.Running, BytesDone = long.MaxValue / 4000, BytesTotal = long.MaxValue / 2000 });
            string tip = BackgroundRules.Tip(many);
            T.True(tip.Length <= BackgroundRules.TipMax, "cabe no ícone: " + tip.Length);
            T.Eq("PathGrid: 50% (1.235 trabalhos)", tip, "números grandes não estouram");
            T.True(BackgroundRules.AnyPaused(new List<JobProgress> { one, new JobProgress { State = JobState.Paused } }) && !BackgroundRules.AnyPaused(two) && !BackgroundRules.AnyPaused(null), "AnyPaused");
        }

        public static void Background_End_ExitsOnlyHiddenIdleAndClean()
        {
            CloseState busy = BgState(new RunningOp { Kind = OpKind.Copy, Title = "a" });
            T.Eq(BackgroundEnd.StillWorking, BackgroundRules.Next(busy, true), "ainda copiando");
            T.Eq(BackgroundEnd.StillWorking, BackgroundRules.Next(new CloseState { Recording = 1 }, true), "o fim ainda por registrar");
            T.Eq(BackgroundEnd.Exit, BackgroundRules.Next(new CloseState(), true), "tudo terminou limpo e a janela está oculta: sai");
            T.Eq(BackgroundEnd.StillWorking, BackgroundRules.Next(new CloseState(), false), "com a janela aberta nunca sai sozinho");
            T.Eq(BackgroundEnd.Pending, BackgroundRules.Next(new CloseState { Undecided = 1 }, true), "com pendências não sai: avisa");
            T.Eq(BackgroundEnd.StillWorking, BackgroundRules.Next(new CloseState { Undecided = 1 }, false), "com a janela aberta, nada");
            T.Eq(BackgroundRules.TextDone, BackgroundRules.Balloon(BackgroundEnd.Exit), "o balão do fim");
            T.Eq(BackgroundRules.TextPending, BackgroundRules.Balloon(BackgroundEnd.Pending), "o balão das pendências");
            T.True(BackgroundRules.Balloon(BackgroundEnd.StillWorking) == null, "rodando, sem balão");
        }
    }
}
