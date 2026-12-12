using PathGrid.Core;
using System;
using System.Collections.Generic;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static JobProgress Prog(JobState state)
        {
            return new JobProgress { State = state, EtaSeconds = -1 };
        }

        // ---- linha cheia de um trabalho rodando ----

        public static void QRow_Running_TextsBarAndCount()
        {
            JobProgress p = Prog(JobState.Running);
            p.FilesDone = 412; p.FilesTotal = 1900;
            p.BytesDone = 250; p.BytesTotal = 1000;
            p.SpeedNow = 34 * 1024 * 1024; p.EtaSeconds = 6000;
            p.Identical = 120; p.Conflicts = 3;
            QueueRow r = QueueRules.Row(JobKind.Copy, "fotos → D:\\Backup", p, null, true, true);
            T.True(!r.Compact, "cheia");
            T.Eq("Copiando", r.Head, "verbo");
            T.Eq("fotos → D:\\Backup", r.Title, "título");
            T.Eq("412 de 1.900", r.Count, "contagem pt-BR");
            T.Eq(0.25, r.Progress, "barra por bytes");
            T.Eq("34 MB/s · ~1h40 · iguais: 120 · conflitos: 3", r.Info, "2ª linha só com o que passa de zero");
            T.True(!r.InfoWarn, "sem aviso");
            T.Eq(RowButtons.Pause | RowButtons.Cancel, r.Buttons, "pausar e cancelar");
        }

        public static void QRow_Running_WhileCounting()
        {
            JobProgress p = Prog(JobState.Running);
            p.Counting = true;
            p.FilesDone = 412; p.FilesTotal = 1900;
            p.SpeedNow = 34 * 1024 * 1024;
            p.Errors = 2;
            QueueRow r = QueueRules.Row(JobKind.Move, "a → b", p, null, true, true);
            T.Eq("Movendo", r.Head, "verbo de mover");
            T.Eq("412 de ~1.900", r.Count, "total ainda crescendo");
            T.Eq(412.0 / 1900, r.Progress, "sem bytes conhecidos: por arquivos");
            T.Eq("34 MB/s (ajustando) · erros: 2", r.Info, "ajustando antes dos contadores");
        }

        public static void QRow_Progress_ByFilesWhileNoBytes()
        {
            JobProgress p = Prog(JobState.Running);
            p.FilesDone = 1; p.FilesTotal = 4;
            QueueRow r = QueueRules.Row(JobKind.Delete, "x", p, null, true, true);
            T.Eq("Excluindo", r.Head, "verbo de excluir");
            T.Eq(0.25, r.Progress, "por arquivos enquanto BytesTotal é zero");
            p.FilesTotal = 0; p.FilesDone = 0;
            r = QueueRules.Row(JobKind.Delete, "x", p, null, true, true);
            T.Eq(0.0, r.Progress, "nada conhecido");
            T.Eq(null, r.Count, "sem total, sem contagem");
        }

        public static void QRow_SpeedLine_CountingAndHidden()
        {
            JobProgress p = Prog(JobState.Running);
            p.Counting = true;
            p.SpeedNow = 34 * 1024 * 1024;
            p.EtaSeconds = -1;
            T.Eq("34 MB/s (ajustando)", QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Info, "contando: sem tempo, ajustando");
            p.EtaSeconds = 90;
            T.Eq("34 MB/s · ~2 min (ajustando)", QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Info, "com tempo");
            p.Counting = false;
            p.SpeedNow = 0;
            p.EtaSeconds = 90;
            T.Eq("~2 min", QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Info, "velocidade zero some");
            p.EtaSeconds = -1;
            p.Identical = 5;
            T.Eq("iguais: 5", QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Info, "só contadores");
        }

        // ---- estados ----

        public static void QRow_Queued_ButtonsAndBlocked()
        {
            JobProgress p = Prog(JobState.Queued);
            p.SpeedNow = 10; p.EtaSeconds = 30;   // não vale fora de Running
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, @"F:\", false, false);
            T.Eq("Na fila (espera F:\\)", r.Info, "esperando o dispositivo de outro trabalho");
            T.Eq(RowButtons.Pause | RowButtons.Cancel | RowButtons.Up | RowButtons.Down | RowButtons.StartNow, r.Buttons, "enfileirado");
            r = QueueRules.Row(JobKind.Copy, "t", p, null, true, false);
            T.Eq("Na fila", r.Info, "sem bloqueio");
            T.Eq(RowButtons.Pause | RowButtons.Cancel | RowButtons.Down | RowButtons.StartNow, r.Buttons, "o primeiro não sobe");
            r = QueueRules.Row(JobKind.Copy, "t", p, null, false, true);
            T.Eq(RowButtons.Pause | RowButtons.Cancel | RowButtons.Up | RowButtons.StartNow, r.Buttons, "o último não desce");
        }

        public static void QRow_Paused_ByUserAndBySelf()
        {
            JobProgress p = Prog(JobState.Paused);
            p.FilesDone = 3; p.FilesTotal = 10; p.Errors = 1;
            p.SpeedNow = 10; p.EtaSeconds = 30;
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.Eq("Pausado · erros: 1", r.Info, "pausado por quem usa");
            T.True(!r.InfoWarn, "sem aviso");
            T.Eq(RowButtons.Resume | RowButtons.Cancel, r.Buttons, "retomar e cancelar");
            p.Warning = "Disco de destino cheio.";
            r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.Eq("Disco de destino cheio. · erros: 1", r.Info, "o motivo da pausa");
            T.True(r.InfoWarn, "em aviso");
            T.Eq(RowButtons.Continue | RowButtons.Cancel, r.Buttons, "Continuar");
        }

        public static void QRow_WaitingDevice()
        {
            JobProgress p = Prog(JobState.WaitingDevice);
            p.Warning = "Dispositivo desconectado. Aguardando voltar.";
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.Eq("Aguardando o dispositivo", r.Info, "estado");
            T.True(r.InfoWarn, "em aviso");
            T.Eq(RowButtons.Pause | RowButtons.Cancel, r.Buttons, "pausar e cancelar");
        }

        // ---- terminados ----

        public static void QRow_Finished_Compact()
        {
            JobProgress p = Prog(JobState.Finished);
            p.Copied = 1900; p.Identical = 120; p.FilesDone = 2020; p.FilesTotal = 2020;
            p.SpeedAvg = 34 * 1024 * 1024; p.ElapsedSeconds = 240;
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.True(r.Compact, "compacta");
            T.Eq("Concluído: 1.900 copiados · iguais: 120 · 34 MB/s · 4 min", r.Head, "resumo");
            T.Eq(RowButtons.Details | RowButtons.Dismiss, r.Buttons, "detalhes e dispensar");
            T.True(!r.Pending, "nada pendente");
            T.True(QueueRules.Clearable(p), "limpa sai com Limpar concluídos");
            p.ElapsedSeconds = 0.4;
            p.SpeedAvg = 0;
            p.Identical = 0;
            T.Eq("Concluído: 1.900 copiados", QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Head, "rápido: sem tempo nem velocidade");
        }

        public static void QRow_Finished_DoneCountByKind()
        {
            JobProgress p = Prog(JobState.Finished);
            p.FilesDone = 10; p.FilesTotal = 10; p.Copied = 0; p.Identical = 1;
            T.Eq("Concluído: 9 movidos", QueueRules.Row(JobKind.Move, "t", p, null, true, true).Head.Split('·')[0].Trim(), "mover no mesmo volume não conta em Copied");
            p.Identical = 0;
            T.Eq("Concluído: 1 excluído", ShortHead(JobKind.Delete, 1, 1), "singular");
            T.Eq("Concluído: 10 excluídos", ShortHead(JobKind.Delete, 10, 10), "plural");
            T.Eq("Concluído: 1 copiado", QueueRules.Row(JobKind.Copy, "t", Copied(1), null, true, true).Head, "cópia singular");
        }

        static string ShortHead(JobKind kind, long done, long total)
        {
            JobProgress p = Prog(JobState.Finished);
            p.FilesDone = done; p.FilesTotal = total;
            return QueueRules.Row(kind, "t", p, null, true, true).Head;
        }

        static JobProgress Copied(long n)
        {
            JobProgress p = Prog(JobState.Finished);
            p.Copied = n; p.FilesDone = n; p.FilesTotal = n;
            return p;
        }

        public static void QRow_Finished_WithPending_FullRow()
        {
            JobProgress p = Prog(JobState.Finished);
            p.Copied = 1900; p.Identical = 120; p.Conflicts = 3; p.Errors = 1;
            p.SpeedAvg = 34 * 1024 * 1024; p.ElapsedSeconds = 240;
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.True(!r.Compact, "cheia");
            T.True(r.Pending, "pendente");
            T.Eq("Concluído com 3 conflitos e 1 erro", r.Head, "o que falta");
            T.Eq("1.900 copiados · iguais: 120 · 34 MB/s · 4 min", r.Info, "resumo embaixo");
            T.Eq(RowButtons.Details | RowButtons.Dismiss, r.Buttons, "detalhes e dispensar");
            T.Eq(-1.0, r.Progress, "sem barra");
            T.True(!QueueRules.Clearable(p), "não sai com Limpar concluídos");
            T.Eq("Concluído com 1 conflito", QueueRules.PendingHead(1, 0), "só conflito");
            T.Eq("Concluído com 2 erros", QueueRules.PendingHead(0, 2), "só erros");
            T.Eq("Concluído com 1.200 conflitos e 2 erros", QueueRules.PendingHead(1200, 2), "milhar");
        }

        public static void QRow_Cancelled_Compact()
        {
            JobProgress p = Prog(JobState.Cancelled);
            p.Copied = 412; p.FilesDone = 412; p.FilesTotal = 1900; p.SpeedAvg = 1000; p.ElapsedSeconds = 30;
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.True(r.Compact, "compacta");
            T.Eq("Cancelado: 412 copiados", r.Head, "cancelado");
            T.True(QueueRules.Clearable(p), "limpo");
            p.Errors = 1;
            r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.Eq("Cancelado: 412 copiados · erros: 1", r.Head, "com erro");
            T.True(r.Pending, "pendente: Detalhes destacado");
            T.True(!QueueRules.Clearable(p), "fica");
        }

        // ---- o que sai sozinho ----

        public static void QRow_Overflow_KeepsMostRecentClean()
        {
            // ordem do fim de cada linha; -1: não é uma compacta limpa (rodando ou com pendência)
            var ends = new List<long> { 1, -1, 7, 3, 2, 9, 5, 4, -1, 8 };
            List<int> drop = QueueRules.Overflow(ends, 5);
            drop.Sort();
            T.Eq("0,3,4", string.Join(",", drop), "ficam as 5 mais recentes (9, 8, 7, 5, 4)");
            T.Eq(0, QueueRules.Overflow(new List<long> { 1, 2, -1 }, 5).Count, "poucas: nada sai");
        }

        public static void QRow_Key_ChangesWithVisibleContent()
        {
            JobProgress p = Prog(JobState.Running);
            p.FilesDone = 1; p.FilesTotal = 1000; p.BytesDone = 1; p.BytesTotal = 100000;
            string a = QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Key;
            p.BytesDone = 2;   // menos de um milésimo da barra: o desenho não muda
            T.Eq(a, QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Key, "mesmo desenho");
            p.FilesDone = 2;
            T.True(a != QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Key, "a contagem mudou");
        }

        // ---- o verbo do trabalho (ZIP) ----

        public static void QRow_Verb_ZipJobsUseTheirOwnVerb()
        {
            JobProgress p = Prog(JobState.Running);
            p.FilesDone = 2; p.FilesTotal = 8;
            T.Eq("Compactando", QueueRules.Row(JobKind.Copy, ZipRules.VerbCompress, "fotos → fotos.zip", p, null, true, true).Head, "compactar, rodando");
            T.Eq("Extraindo", QueueRules.Row(JobKind.Copy, ZipRules.VerbExtract, "fotos.zip → D:\\x", p, null, true, true).Head, "extrair, rodando");

            p = Copied(1900);
            p.Identical = 120; p.SpeedAvg = 34 * 1024 * 1024; p.ElapsedSeconds = 240;
            T.Eq("Concluído: 1.900 compactados · iguais: 120 · 34 MB/s · 4 min",
                QueueRules.Row(JobKind.Copy, ZipRules.VerbCompress, "t", p, null, true, true).Head, "compactar, concluído");
            T.Eq("Concluído: 1.900 extraídos · iguais: 120 · 34 MB/s · 4 min",
                QueueRules.Row(JobKind.Copy, ZipRules.VerbExtract, "t", p, null, true, true).Head, "extrair, concluído");
            T.Eq("Concluído: 1 compactado", QueueRules.Row(JobKind.Copy, ZipRules.VerbCompress, "t", Copied(1), null, true, true).Head, "singular");
            T.Eq("Concluído: 1 extraído", QueueRules.Row(JobKind.Copy, ZipRules.VerbExtract, "t", Copied(1), null, true, true).Head, "singular");

            p = Copied(7);
            p.Conflicts = 2;
            QueueRow r = QueueRules.Row(JobKind.Copy, ZipRules.VerbExtract, "t", p, null, true, true);
            T.Eq("Concluído com 2 conflitos", r.Head, "pendências: o cabeçalho não muda");
            T.Eq("7 extraídos", r.Info, "o resumo embaixo");

            p = Prog(JobState.Cancelled);
            p.Copied = 3; p.FilesDone = 3; p.FilesTotal = 8; p.Errors = 1;
            T.Eq("Cancelado: 3 extraídos · erros: 1", QueueRules.Row(JobKind.Copy, ZipRules.VerbExtract, "t", p, null, true, true).Head, "extrair, cancelado");
            T.Eq("Cancelado: 3 compactados · erros: 1", QueueRules.Row(JobKind.Copy, ZipRules.VerbCompress, "t", p, null, true, true).Head, "compactar, cancelado");
        }

        public static void QRow_Verb_NullOrUnknownFallsBackToKind()
        {
            JobProgress run = Prog(JobState.Running);
            run.FilesDone = 2; run.FilesTotal = 8; run.SpeedNow = 34 * 1024 * 1024; run.EtaSeconds = 90;
            JobProgress end = Copied(5);
            foreach (JobKind kind in new[] { JobKind.Copy, JobKind.Move, JobKind.Delete })
                foreach (string verb in new[] { null, "", "copiar ", "outro " })
                {
                    QueueRow a = QueueRules.Row(kind, "t", run, null, true, true), b = QueueRules.Row(kind, verb, "t", run, null, true, true);
                    T.Eq(a.Head, b.Head, "rodando: " + kind + " com verbo \"" + verb + "\"");
                    T.Eq(a.Key, b.Key, "a mesma linha");
                    T.Eq(QueueRules.Row(kind, "t", end, null, true, true).Head, QueueRules.Row(kind, verb, "t", end, null, true, true).Head,
                        "concluído: " + kind + " com verbo \"" + verb + "\"");
                }
            T.Eq("Copiando", QueueRules.Row(JobKind.Copy, null, "t", run, null, true, true).Head, "cópia comum");
            // o verbo do ZIP não muda o que não é texto
            QueueRow c = QueueRules.Row(JobKind.Copy, "t", run, null, true, true), z = QueueRules.Row(JobKind.Copy, ZipRules.VerbCompress, "t", run, null, true, true);
            T.Eq(c.Info, z.Info, "2ª linha");
            T.Eq(c.Progress, z.Progress, "barra");
            T.Eq(c.Buttons, z.Buttons, "botões");
            T.True(c.Key != z.Key, "o verbo entra na chave pelo cabeçalho");
        }

        // ---- revisão, rodada 1 ----

        public static void QRow_Eta_InfiniteOrHugeHidden()
        {
            JobProgress p = Prog(JobState.Running);
            p.SpeedNow = 34 * 1024 * 1024;
            foreach (double eta in new[] { double.PositiveInfinity, double.NaN, 1e30, Tuning.QueueEtaMaxSeconds + 1 })
            {
                p.EtaSeconds = eta;
                T.Eq("34 MB/s", QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Info, "sem tempo para " + eta);
            }
            p.EtaSeconds = Tuning.QueueEtaMaxSeconds;
            T.Eq("34 MB/s · ~100h00", QueueRules.Row(JobKind.Copy, "t", p, null, true, true).Info, "o maior tempo ainda mostrado");
        }

        public static void QRow_Queued_NoBar()
        {
            JobProgress p = Prog(JobState.Queued);
            p.FilesTotal = 10; p.BytesTotal = 100;
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.Eq(-1.0, r.Progress, "na fila: sem barra");
        }

        public static void QRow_Running_WithWarning()
        {
            JobProgress p = Prog(JobState.Running);
            p.SpeedNow = 34 * 1024 * 1024;
            p.Warning = "Tentando de novo: o dispositivo não respondeu.";
            QueueRow r = QueueRules.Row(JobKind.Copy, "t", p, null, true, true);
            T.Eq("Tentando de novo: o dispositivo não respondeu. · 34 MB/s", r.Info, "o aviso, antes da velocidade");
            T.True(r.InfoWarn, "na cor do aviso");
            T.Eq(RowButtons.Pause | RowButtons.Cancel, r.Buttons, "continua com pausar e cancelar");
        }
    }
}
