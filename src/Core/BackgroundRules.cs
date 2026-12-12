using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    public enum BackgroundEnd { StillWorking, Exit, Pending }

    // Fechar a janela com cópias em andamento e continuar em segundo plano: a janela some, um ícone na área de notificação
    // mostra o andamento, e quando tudo termina o programa avisa e sai. Aqui ficam só as regras e os textos; o ícone e a
    // janela são da interface.
    public static class BackgroundRules
    {
        public const int TipMax = 63;   // o limite do texto de um ícone da área de notificação
        public const string TextButton = "Continuar em segundo plano";
        public const string TextOffer = "Ou continue em segundo plano: a janela some, o ícone do PathGrid na área de notificação mostra o andamento, "
            + "e o programa sai sozinho quando tudo terminar.";
        public const string TextHidden = "O PathGrid continua em segundo plano. Clique no ícone para abrir a janela.";
        public const string BalloonTitle = "PathGrid";
        public const string TextDone = "Tudo terminou. O PathGrid vai sair.";
        public const string TextPending = "Terminou com conflitos ou erros a decidir. Clique para abrir a janela.";
        public const string TextPaused = "Um trabalho está pausado. Clique para abrir a janela.";
        public const string TextIdle = "PathGrid";

        // A oferta só aparece com cópia ou mover ainda rodando (não cancelado): é o que vale a pena esperar sem a janela.
        public static bool CanOffer(CloseState s)
        {
            if (s == null) return false;
            foreach (RunningOp op in s.Running)
                if ((op.Kind == OpKind.Copy || op.Kind == OpKind.Move) && !op.Cancelled) return true;
            return false;
        }

        // A pergunta de fechar, com a oferta no fim.
        public static string AskText(CloseState s)
        {
            return CloseRules.AskText(s) + "\n\n" + TextOffer;
        }

        // O texto do ícone: quanto já foi dos trabalhos que ainda rodam. Nunca passa de TipMax.
        public static string Tip(IList<JobProgress> jobs)
        {
            int active = 0, paused = 0;
            double done = 0, total = 0;   // em double: a soma de muitos trabalhos grandes não estoura
            bool counting = false;
            if (jobs != null)
                foreach (JobProgress p in jobs)
                {
                    if (p == null || (p.State != JobState.Running && p.State != JobState.Queued && p.State != JobState.Paused)) continue;
                    active++;
                    if (p.State == JobState.Paused) paused++;
                    if (p.Counting || p.BytesTotal <= 0) counting = true;
                    done += Math.Max(0, p.BytesDone);
                    total += Math.Max(0, p.BytesTotal);
                }
            if (active == 0) return TextIdle;
            string how = active == 1 ? "1 trabalho" : Format.Count(active) + " trabalhos";
            string text;
            if (paused == active) text = "PathGrid: pausado (" + how + ")";
            else if (counting || total <= 0) text = "PathGrid: copiando (" + how + ")";
            else
            {
                // 100% só com tudo terminado: enquanto roda, no máximo 99
                long percent = Math.Min(99, (long)(done / total * 100));
                text = "PathGrid: " + percent + "% (" + how + ")";
            }
            return text.Length <= TipMax ? text : text.Substring(0, TipMax);
        }

        // Há trabalho parado esperando o dono (disco cheio, pausa): avisar uma vez.
        public static bool AnyPaused(IList<JobProgress> jobs)
        {
            if (jobs != null)
                foreach (JobProgress p in jobs)
                    if (p != null && p.State == JobState.Paused) return true;
            return false;
        }

        // Com a janela oculta: o que fazer agora. Com pendências o programa não sai: sair as descartaria sem o dono ver.
        public static BackgroundEnd Next(CloseState s, bool hidden)
        {
            if (!hidden || s == null || s.Busy) return BackgroundEnd.StillWorking;
            return s.Undecided > 0 ? BackgroundEnd.Pending : BackgroundEnd.Exit;
        }

        public static string Balloon(BackgroundEnd end)
        {
            return end == BackgroundEnd.Exit ? TextDone : end == BackgroundEnd.Pending ? TextPending : null;
        }
    }
}
