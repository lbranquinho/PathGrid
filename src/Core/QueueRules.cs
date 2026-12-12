using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PathGrid.Core
{
    [Flags]
    public enum RowButtons { None = 0, Pause = 1, Resume = 2, Continue = 4, Cancel = 8, Up = 16, Down = 32, StartNow = 64, Details = 128, Dismiss = 256 }

    // O que uma linha do painel da fila mostra. Cheia: Head + Title, barra (Progress >= 0) com Count, e Info embaixo.
    // Compacta: Head é o resumo e Title vem depois dele.
    public sealed class QueueRow
    {
        public JobState State;
        public bool Compact;
        public string Head, Title;
        public string Count;        // "412 de ~1.900"; null sem total conhecido
        public double Progress;     // 0..1; -1 sem barra
        public string Info;         // 2ª linha; "" vazia
        public bool InfoWarn;       // Info em P.Warn
        // Para a linha com barra, que mostra os números em destaque: os pedaços de Info em separado. Speed e Eta só
        // rodando (null sem valor); Size é "4,2 GB de 9,8 GB" (null sem total em bytes); Rest é Info sem Speed e Eta.
        // Size fica fora de Key: anda junto com a barra e a velocidade, que já estão lá.
        public string Speed, Eta, Size, Rest;
        public bool Pending;        // terminou com conflitos ou erros: Detalhes destacado
        public RowButtons Buttons;
        public string Key;          // muda quando o desenho da linha muda
    }

    // Os textos e os botões de cada linha da fila e quais linhas terminadas saem sozinhas. Sem interface, para os testes.
    public static class QueueRules
    {
        const string Sep = " · ";

        // first/last: a posição na lista da fila (o primeiro não sobe, o último não desce).
        public static QueueRow Row(JobKind kind, string title, JobProgress p, string blockedOn, bool first, bool last)
        {
            return Row(kind, null, title, p, blockedOn, first, last);
        }

        // verb: o verbo do trabalho (JobSpec.Verb), quando ele tem um: compactar e extrair são cópias com outro nome.
        // null ou um verbo que a fila não conhece: o texto sai do tipo do trabalho.
        public static QueueRow Row(JobKind kind, string verb, string title, JobProgress p, string blockedOn, bool first, bool last)
        {
            var r = new QueueRow { State = p.State, Title = title ?? "", Progress = -1, Info = "" };
            bool ended = p.State == JobState.Finished || p.State == JobState.Cancelled;
            r.Pending = ended && (p.Conflicts > 0 || p.Errors > 0);
            if (p.Stopping)
            {
                // cancelado, mas a passada ainda está terminando (apagando o temporário): não parece terminado
                r.Head = TextStopping;
                r.Key = MakeKey(r);
                return r;
            }
            if (ended)
            {
                r.Buttons = RowButtons.Details | RowButtons.Dismiss;
                if (p.State == JobState.Cancelled)
                {
                    // interrompido: velocidade e tempo não dizem nada; só o que ficou feito e o que ficou pendente
                    r.Compact = true;
                    var parts = new List<string> { kind == JobKind.Delete && p.Purged > 0 ? PurgedText(p.Purged, p.Incomplete) : DoneText(kind, verb, p) };
                    AddCounters(parts, p.Identical, p.Conflicts, p.Errors);
                    r.Head = "Cancelado: " + string.Join(Sep, parts);
                }
                else if (r.Pending)
                {
                    r.Head = PendingHead(p.Conflicts, p.Errors);
                    r.Info = Summary(kind, verb, p);
                    // excluir de vez que falhou no meio de uma pasta: o que já saiu de vez e qual ficou incompleta
                    if (kind == JobKind.Delete && p.Incomplete != null) r.Info = PurgedText(p.Purged, p.Incomplete) + Sep + r.Info;
                }
                else
                {
                    r.Compact = true;
                    r.Head = "Concluído: " + Summary(kind, verb, p);
                }
                if (p.TempsLeft.Count > 0)
                {
                    // o dispositivo não deixou apagar o temporário: o dono precisa saber onde está
                    r.Compact = false;
                    r.Info = TempsLeftText(p.TempsLeft) + (r.Info != "" ? Sep + r.Info : "");
                    r.InfoWarn = true;
                }
                r.Key = MakeKey(r);
                return r;
            }

            r.Head = DoingText(kind, verb);
            r.Progress = p.BytesTotal > 0 ? Fraction(p.BytesDone, p.BytesTotal) : p.FilesTotal > 0 ? Fraction(p.FilesDone, p.FilesTotal) : 0;
            if (p.FilesTotal > 0) r.Count = Format.Count(p.FilesDone) + " de " + (p.Counting ? "~" : "") + Format.Count(p.FilesTotal);
            if (p.BytesTotal > 0) r.Size = Format.Size(p.BytesDone) + " de " + (p.Counting ? "~" : "") + Format.Size(p.BytesTotal);

            var info = new List<string>();
            var rest = new List<string>();
            switch (p.State)
            {
                case JobState.Running:
                    // aviso de um trabalho que segue rodando (ex.: tentando de novo um arquivo): na cor do aviso, antes
                    if (!string.IsNullOrEmpty(p.Warning))
                    {
                        info.Add(p.Warning);
                        rest.Add(p.Warning);
                        r.InfoWarn = true;
                    }
                    string speed = SpeedLine(p);
                    if (speed != "") info.Add(speed);
                    if (SpeedShown(p)) r.Speed = Format.Speed(p.SpeedNow);
                    if (EtaShown(p)) r.Eta = Format.Eta(p.EtaSeconds);
                    if (p.Counting) rest.Add("(ajustando)");
                    r.Buttons = RowButtons.Pause | RowButtons.Cancel;
                    break;
                case JobState.Queued:
                    info.Add("Na fila" + (blockedOn != null ? " (espera " + blockedOn + ")" : ""));
                    r.Progress = -1;   // nada andou: sem trilho vazio
                    r.Buttons = RowButtons.Pause | RowButtons.Cancel | RowButtons.StartNow;
                    if (!first) r.Buttons |= RowButtons.Up;
                    if (!last) r.Buttons |= RowButtons.Down;
                    break;
                case JobState.Paused:
                    // pausado pelo próprio trabalho (disco cheio, por exemplo): o motivo, e Continuar
                    bool self = !string.IsNullOrEmpty(p.Warning);
                    info.Add(self ? p.Warning : "Pausado");
                    r.InfoWarn = self;
                    r.Buttons = (self ? RowButtons.Continue : RowButtons.Resume) | RowButtons.Cancel;
                    break;
                case JobState.WaitingDevice:
                    info.Add("Aguardando o dispositivo");
                    r.InfoWarn = true;
                    r.Buttons = RowButtons.Pause | RowButtons.Cancel;
                    break;
            }
            AddCounters(info, p.Identical, p.Conflicts, p.Errors);
            r.Info = string.Join(Sep, info);
            if (p.State == JobState.Running)
            {
                AddCounters(rest, p.Identical, p.Conflicts, p.Errors);
                r.Rest = string.Join(Sep, rest);
            }
            else r.Rest = r.Info;
            r.Key = MakeKey(r);
            return r;
        }

        static bool SpeedShown(JobProgress p) { return p.SpeedNow > 0 && !double.IsInfinity(p.SpeedNow); }
        // infinito, NaN ou absurdo (velocidade quase zero): melhor nenhum tempo do que um errado
        static bool EtaShown(JobProgress p) { return p.EtaSeconds >= 0 && p.EtaSeconds <= Tuning.QueueEtaMaxSeconds; }

        public const string TextStopping = "Cancelando…";

        public static string TempsLeftText(IList<string> temps)
        {
            if (temps.Count == 1) return "Ficou um arquivo temporário em " + temps[0] + "; pode apagá-lo.";
            return "Ficaram " + Format.Count(temps.Count) + " arquivos temporários (o primeiro em " + temps[0] + "); pode apagá-los.";
        }

        // Velocidade e tempo que falta, só rodando e só quando fazem sentido; "(ajustando)" enquanto o total ainda cresce.
        static string SpeedLine(JobProgress p)
        {
            var parts = new List<string>();
            if (SpeedShown(p)) parts.Add(Format.Speed(p.SpeedNow));
            if (EtaShown(p)) parts.Add(Format.Eta(p.EtaSeconds));
            string s = string.Join(Sep, parts);
            if (p.Counting) s = s == "" ? "(ajustando)" : s + " (ajustando)";
            return s;
        }

        static void AddCounters(List<string> parts, int identical, int conflicts, int errors)
        {
            if (identical > 0) parts.Add("iguais: " + Format.Count(identical));
            if (conflicts > 0) parts.Add("conflitos: " + Format.Count(conflicts));
            if (errors > 0) parts.Add("erros: " + Format.Count(errors));
        }

        // "1.900 copiados · iguais: 120 · 34 MB/s · 4 min".
        static string Summary(JobKind kind, string verb, JobProgress p)
        {
            var parts = new List<string> { DoneText(kind, verb, p) };
            if (p.Identical > 0) parts.Add("iguais: " + Format.Count(p.Identical));
            if (p.SpeedAvg > 0 && !double.IsInfinity(p.SpeedAvg)) parts.Add(Format.Speed(p.SpeedAvg));
            if (p.ElapsedSeconds >= 1) parts.Add(Format.Eta(p.ElapsedSeconds).TrimStart('~'));
            return string.Join(Sep, parts);
        }

        // Excluir de vez, cancelado ou com erro no meio de uma pasta: o que já saiu e não volta, e a pasta em que parou.
        // Até Tuning.IncompleteNamesShown pastas pelo nome; as outras, contadas.
        public static string PurgedText(long purged, IList<string> incomplete)
        {
            string text = purged == 1 ? "1 item já foi apagado de forma definitiva"
                : Format.Count(purged) + " itens já foram apagados de forma definitiva";
            if (incomplete == null || incomplete.Count == 0) return text;
            if (incomplete.Count == 1) return text + "; " + PathUtil.Name(incomplete[0]) + " ficou incompleta";
            var names = new List<string>();
            int shown = Math.Min(incomplete.Count, Tuning.IncompleteNamesShown);
            for (int i = 0; i < shown; i++) names.Add(PathUtil.Name(incomplete[i]));
            int more = incomplete.Count - shown;
            string list = more == 0
                ? string.Join(", ", names.GetRange(0, names.Count - 1)) + " e " + names[names.Count - 1]
                : string.Join(", ", names) + " e mais " + (more == 1 ? "1 pasta" : Format.Count(more) + " pastas");
            return text + "; " + list + " ficaram incompletas";
        }

        // O que o trabalho está fazendo: "Compactando", "Extraindo"; sem verbo próprio, pelo tipo.
        static string DoingText(JobKind kind, string verb)
        {
            if (verb == ZipRules.VerbCompress) return "Compactando";
            if (verb == ZipRules.VerbExtract) return "Extraindo";
            return kind == JobKind.Delete ? "Excluindo" : kind == JobKind.Move ? "Movendo" : "Copiando";
        }

        static string DoneText(JobKind kind, string verb, JobProgress p)
        {
            long done = Done(kind, p);
            string word = verb == ZipRules.VerbCompress ? "compactado" : verb == ZipRules.VerbExtract ? "extraído"
                : kind == JobKind.Delete ? "excluído" : kind == JobKind.Move ? "movido" : "copiado";
            return Format.Count(done) + " " + word + (done == 1 ? "" : "s");
        }

        // Copiar: os arquivos de fato transferidos. Mover no mesmo volume só renomeia e não passa por Copied; excluir também
        // não: os itens tratados menos os que ficaram (iguais, conflitos, erros).
        internal static long Done(JobKind kind, JobProgress p)
        {
            if (kind == JobKind.Copy) return p.Copied;
            long left = p.FilesDone - p.Identical - p.Conflicts - p.Errors;
            return Math.Max(p.Copied, Math.Max(0, left));
        }

        // "Concluído com 3 conflitos e 1 erro".
        public static string PendingHead(int conflicts, int errors)
        {
            var parts = new List<string>();
            if (conflicts > 0) parts.Add(Format.Count(conflicts) + (conflicts == 1 ? " conflito" : " conflitos"));
            if (errors > 0) parts.Add(Format.Count(errors) + (errors == 1 ? " erro" : " erros"));
            return "Concluído com " + string.Join(" e ", parts);
        }

        // Terminado sem nada a decidir nem a avisar: sai com "Limpar concluídos" e conta para o limite das compactas.
        public static bool Clearable(JobProgress p)
        {
            return (p.State == JobState.Finished || p.State == JobState.Cancelled) && p.Conflicts == 0 && p.Errors == 0
                && !p.Stopping && p.TempsLeft.Count == 0;   // ainda terminando, ou com um temporário a avisar: fica
        }

        // cleanEnds[i]: a ordem do fim da linha i (maior = mais recente), ou -1 se ela não é uma terminada limpa. Devolve
        // os índices das limpas além das keep mais recentes.
        public static List<int> Overflow(IList<long> cleanEnds, int keep)
        {
            var clean = new List<int>();
            for (int i = 0; i < cleanEnds.Count; i++)
                if (cleanEnds[i] >= 0) clean.Add(i);
            clean.Sort(delegate(int a, int b) { return cleanEnds[b].CompareTo(cleanEnds[a]); });
            return clean.Count <= keep ? new List<int>() : clean.GetRange(keep, clean.Count - keep);
        }

        static double Fraction(long done, long total)
        {
            if (total <= 0) return 0;
            return Math.Max(0, Math.Min(1, (double)done / total));
        }

        static string MakeKey(QueueRow r)
        {
            var sb = new StringBuilder();
            sb.Append((int)r.State).Append(r.Compact ? 'c' : 'f').Append('|').Append(r.Head).Append('|').Append(r.Title).Append('|').Append(r.Count)
                .Append('|').Append(r.Progress < 0 ? -1 : (int)Math.Floor(r.Progress * 1000)).Append('|').Append(r.Info)
                .Append('|').Append(r.InfoWarn).Append('|').Append(r.Pending).Append('|').Append((int)r.Buttons);
            return sb.ToString();
        }
    }
}
