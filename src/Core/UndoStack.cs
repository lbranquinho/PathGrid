using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PathGrid.Core
{
    public sealed class UndoResult
    {
        public int Undone;
        public IList<string> SkippedChanged;   // ficaram como estão sem erro (alterados pelo dono, lugar de volta ocupado): sem nova tentativa
        public IList<string> Failed = new List<string>();   // erro de E/S: o diário fica na pilha para tentar de novo
        public Job FollowUp;
        public bool NeedsPermanentConfirm;
        public string Message;
    }

    // Os diários das últimas operações, o mais recente em cima. Desfazer só devolve o que a própria operação fez, e só
    // quando o item ainda está como ela o deixou; o resto fica como está e é listado. O que falhou por erro de E/S fica no
    // diário, que continua na pilha: o próximo desfazer confere e tenta só isso. O alterado pelo dono nunca é tentado de novo.
    public sealed class UndoStack
    {
        const string TextNothing = "Nada para desfazer.";
        const string TextDone = "Desfeito: ";
        const string TextGoing = "Desfazendo: ";
        const string TextBusy = "A última operação ainda está em andamento.";

        public static readonly UndoStack Instance = new UndoStack();

        readonly object _lock = new object();
        readonly List<Journal> _stack = new List<Journal>();   // o mais recente no fim
        readonly object _oneAtATime = new object();
        long _pushes;   // contador de Push, sob _lock

        public UndoStack() { }

        // Uma vez por trabalho de volta (desfazer de um mover entre volumes), quando ele termina: o que de fato aconteceu.
        // Na thread que percebeu o fim; uma falha de quem escuta é ignorada.
        public event Action<UndoResult> Settled;

        public void Push(Journal j)
        {
            if (j == null || j.Count == 0) return;
            lock (_lock)
            {
                foreach (Journal there in _stack)
                    if (ReferenceEquals(there, j)) return;
                j.PushedAt = ++_pushes;
                _stack.Add(j);
                if (_stack.Count > Tuning.UndoMax) _stack.RemoveRange(0, _stack.Count - Tuning.UndoMax);
            }
        }

        long Pushes { get { lock (_lock) return _pushes; } }

        // O que um trabalho de volta deixou por fazer: entra abaixo dos diários que chegaram depois que ele começou
        // (after), para o Ctrl+Z seguinte ainda desfazer primeiro o mais recente.
        // true: ele ficou em cima, e o próximo Ctrl+Z é ele.
        bool PushLeft(Journal j, long after)
        {
            if (j == null || j.Count == 0) return false;
            lock (_lock)
            {
                int i = _stack.FindIndex(x => x.PushedAt > after);
                if (i < 0) i = _stack.Count;
                bool top = i == _stack.Count;
                j.PushedAt = after;
                _stack.Insert(i, j);
                if (_stack.Count > Tuning.UndoMax) _stack.RemoveRange(0, _stack.Count - Tuning.UndoMax);
                return top;
            }
        }

        public Journal Peek()
        {
            lock (_lock) return _stack.Count == 0 ? null : _stack[_stack.Count - 1];
        }

        public int Count { get { lock (_lock) return _stack.Count; } }

        // Os trabalhos de volta cujo fim ainda não foi tratado (restaurar os antigos da Lixeira, remover as pastas
        // criadas): mexem no disco depois que a passada voltou, e fechar a janela tem de esperar por eles.
        readonly List<Job> _settling = new List<Job>();
        public IList<Job> Settling { get { lock (_lock) return new List<Job>(_settling); } }

        void MarkSettling(Job job, bool on)
        {
            lock (_lock)
            {
                if (on) _settling.Add(job);
                else _settling.Remove(job);
            }
        }

        void Remove(Journal j)
        {
            lock (_lock)
            {
                int i = _stack.FindIndex(x => ReferenceEquals(x, j));
                if (i >= 0) _stack.RemoveAt(i);
            }
        }

        void RaiseSettled(UndoResult r)
        {
            Action<UndoResult> handlers = Settled;
            if (handlers == null) return;
            foreach (Action<UndoResult> h in handlers.GetInvocationList())
            {
                try { h(r); }
                catch (Exception) { }
            }
        }

        // De qualquer thread, um por vez. Faz E/S: nunca na thread da interface.
        public UndoResult UndoLast(CopyQueue queue, bool allowPermanentDelete)
        {
            if (queue == null) throw new ArgumentNullException("queue");
            return UndoLast(queue.Enqueue, allowPermanentDelete);
        }

        // start começa o trabalho de volta (mover entre volumes) e o devolve; null quando ele não pôde começar, e então
        // os arquivos ficam onde estão. Os comandos passam o próprio Start, que acompanha o trabalho como os outros.
        public UndoResult UndoLast(Func<JobSpec, Job> start, bool allowPermanentDelete)
        {
            if (start == null) throw new ArgumentNullException("start");
            lock (_oneAtATime)
            {
                Journal j = Peek();
                if (j == null) return new UndoResult { SkippedChanged = new List<string>(), Message = TextNothing };
                IList<JournalEntry> entries = j.BeginUndo();
                if (entries == null) return new UndoResult { SkippedChanged = new List<string>(), Message = TextBusy };
                bool ended = false;
                List<JournalEntry> keep = null, failed = null;
                IList<JournalEntry> leftBefore = j.LeftByUndo;   // não null: este diário é o resto de um desfazer
                try
                {
                    string title = leftBefore != null && !j.Title.StartsWith(TextLeftOf, StringComparison.Ordinal)
                        ? TextLeftOf + j.Title : j.Title;
                    var run = new UndoRun(this, j, entries, title, allowPermanentDelete, leftBefore);
                    run.Plan();
                    if (run.NeedsPermanentDelete && !allowPermanentDelete)
                        return new UndoResult { SkippedChanged = new List<string>(), NeedsPermanentConfirm = true };
                    ended = true;   // daqui em diante o diário sai da pilha, a não ser que fique o que falhou por E/S
                    run.Execute(start);
                    if (!run.ToRetry(entries, out keep, out failed)) return run.Result(false);
                    var now = new List<JournalEntry>();
                    foreach (JournalEntry e in failed) now.Add(j.OriginalOf(e));
                    if (leftBefore != null && SameEntries(Except(leftBefore, run.HandedOff, j), now))
                    {
                        // Tentou de novo e falhou igual: não prende a pilha. O diário sai, e o próximo Ctrl+Z desfaz a
                        // operação anterior.
                        keep = null;
                        return run.GaveUp(Count > 1);
                    }
                    return run.Result(true);
                }
                finally
                {
                    if (keep != null) j.EndUndo(keep, failed);
                    else
                    {
                        if (ended) Remove(j);
                        j.EndUndo(ended);
                    }
                }
            }
        }

        // a sem as entradas de verdade por trás das cópias em handed (o que foi para o trabalho de volta, que decide sobre
        // elas no fim dele).
        static List<JournalEntry> Except(IList<JournalEntry> a, IList<JournalEntry> handed, Journal j)
        {
            var skip = new HashSet<JournalEntry>();
            foreach (JournalEntry e in handed) skip.Add(j.OriginalOf(e));
            var rest = new List<JournalEntry>();
            foreach (JournalEntry e in a)
                if (!skip.Contains(e)) rest.Add(e);
            return rest;
        }

        static bool SameEntries(IList<JournalEntry> a, IList<JournalEntry> b)
        {
            if (a.Count != b.Count) return false;
            var set = new HashSet<JournalEntry>(a);
            foreach (JournalEntry e in b)
                if (!set.Contains(e)) return false;
            return true;
        }

        // ---- mensagens ----
        const string TextLeftOf = "o que faltou de ";

        // " (motivo)" ou " (motivo; e mais N erros)"; "" sem motivo.
        static string Why(string reason, int others)
        {
            if (string.IsNullOrEmpty(reason)) return "";
            string text = reason.Trim().TrimEnd('.');
            if (others == 1) text += "; e mais 1 erro";
            else if (others > 1) text += "; e mais " + Format.Count(others) + " erros";
            return " (" + text + ")";
        }

        // A nova tentativa falhou igual e o diário saiu da pilha. more: há uma operação anterior na pilha.
        internal static string GiveUpText(int failed, string reason, int others, bool more)
        {
            string text = failed == 1
                ? "Não foi possível desfazer 1 item de novo; ele fica como está"
                : "Não foi possível desfazer " + Format.Count(failed) + " itens de novo; eles ficam como estão";
            text += Why(reason, others) + ".";
            if (more) text += " O próximo Ctrl+Z desfaz a operação anterior.";
            return text;
        }
        // "Desfeito em parte: " e as partes que houver, separadas por "; ". reason: o primeiro erro de E/S, entre
        // parênteses, e others quantos outros erros houve; kept: quantos ficaram na pilha para tentar de novo, e onTop se
        // o diário deles é o próximo Ctrl+Z.
        // oldGone: desfeitos cuja versão anterior já não estava na Lixeira para voltar.
        static string Message(string done, int changed, int oldGone, int failed, string reason, int others, int kept, bool onTop)
        {
            if (changed + oldGone + failed == 0) return done;
            var parts = new List<string>();
            if (changed == 1) parts.Add("1 item foi alterado depois e ficou como está");
            else if (changed > 1) parts.Add(Format.Count(changed) + " itens foram alterados depois e ficaram como estão");
            if (oldGone == 1) parts.Add("a versão anterior de 1 item já não estava na Lixeira");
            else if (oldGone > 1) parts.Add("a versão anterior de " + Format.Count(oldGone) + " itens já não estava na Lixeira");
            string why = Why(reason, others);
            if (failed == 1) parts.Add("1 item não pôde ser desfeito" + why);
            else if (failed > 1) parts.Add(Format.Count(failed) + " itens não puderam ser desfeitos" + why);
            string text = "Desfeito em parte: " + string.Join("; ", parts) + ".";
            string them = kept == 1 ? "esse item" : "esses itens";
            if (kept > 0 && onTop) text += " Ctrl+Z de novo tenta " + them + ".";
            else if (kept > 0) text += " Ctrl+Z tenta " + them + " de novo depois de desfazer o que foi feito depois.";
            return text;
        }

        // ---- um desfazer ----
        // Changed: o item mudou depois (o dono mexeu, o lugar de volta está ocupado, o item já saiu da Lixeira) e fica
        // como está, sem nova tentativa. Failed: erro de E/S (Reason diz qual); a entrada (ou Retry) fica no diário para o
        // próximo desfazer.
        enum StepState { Pending, Done, Changed, Nothing, Failed }

        sealed class Step
        {
            public JournalEntry E;
            public StepState State;
            public string Reason;      // Failed: a mensagem do erro
            public JournalEntry Retry; // Failed com parte já desfeita: o que falta, no lugar de E (o antigo que ficou na Lixeira)
            public bool OldGone;       // Done, mas o antigo que ele substituiu já não estava na Lixeira
            public bool Remove;      // Created/Replaced: o arquivo sai (Lixeira ou de vez)
            public bool Permanent;   // onde não há Lixeira
            public bool Pair;        // Moved entre volumes: vai no trabalho de volta
        }

        sealed class UndoRun
        {
            readonly UndoStack _owner;
            readonly ILocation _loc;
            readonly string _title;
            readonly bool _allowPermanent;
            readonly List<Step> _steps = new List<Step>();   // na ordem inversa do diário
            readonly HashSet<string> _removing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Só no planejamento dos Renamed: onde um passo anterior deste desfazer deixa um item, e de onde tira.
            readonly HashSet<string> _arrived = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly HashSet<string> _vacated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly bool _newFolder;   // o diário é só a pasta criada por "nova pasta"
            readonly Journal _journal;
            readonly IList<JournalEntry> _leftBefore;   // o que falhou no desfazer anterior deste diário; null: nenhum
            Job _followUp;

            public bool NeedsPermanentDelete;
            // As cópias entregues ao trabalho de volta que começou: é ele que decide sobre elas, no fim.
            public readonly List<JournalEntry> HandedOff = new List<JournalEntry>();

            public UndoRun(UndoStack owner, Journal journal, IList<JournalEntry> entries, string title, bool allowPermanent,
                IList<JournalEntry> leftBefore)
            {
                _owner = owner;
                _journal = journal;
                _loc = journal.Location;
                _title = title;
                _allowPermanent = allowPermanent;
                _leftBefore = leftBefore;
                for (int i = entries.Count - 1; i >= 0; i--) _steps.Add(new Step { E = entries[i] });
                _newFolder = journal.NewFolder && entries.Count == 1 && entries[0].Kind == JournalKind.CreatedDir;
            }

            // Confere cada entrada sem mudar nada. Primeiro os arquivos que vão sair: o lugar que um deles ocupa conta como
            // livre para o que volta para lá (o antigo da Lixeira, o movido de volta). As pastas criadas ficam para o fim.
            public void Plan()
            {
                foreach (bool removals in new[] { true, false })
                {
                    foreach (Step s in _steps)
                    {
                        bool isRemoval = s.E.Kind == JournalKind.Created || s.E.Kind == JournalKind.Replaced;
                        if (isRemoval != removals) continue;
                        try { PlanOne(s); }
                        catch (Exception ex) { Fail(s, ex); }   // não deu para conferir: fica como está, e tenta de novo depois
                        if (!s.Remove || s.State != StepState.Pending) continue;
                        _removing.Add(s.E.Path);
                        if (s.Permanent) NeedsPermanentDelete = true;
                    }
                }
                if (_newFolder)
                {
                    Step s = _steps[0];
                    try
                    {
                        Item it = Stat(s.E.Path);
                        if (it != null && it.IsDir && !IsEmpty(_loc, s.E.Path) && !_loc.CanRecycle(s.E.Path)) NeedsPermanentDelete = true;
                    }
                    catch (Exception) { }   // a remoção no fim vai falhar do mesmo jeito, e a pasta fica
                }
            }

            void PlanOne(Step s)
            {
                JournalEntry e = s.E;
                Item it;
                switch (e.Kind)
                {
                    case JournalKind.Created:
                    case JournalKind.Replaced:
                        it = Stat(e.Path);
                        if (it == null && e.Kind == JournalKind.Created) { s.State = StepState.Nothing; return; }
                        if (it == null || it.IsDir || !AsLeft(e, it)) { s.State = StepState.Changed; return; }
                        s.Remove = true;
                        s.Permanent = !_loc.CanRecycle(e.Path);
                        return;
                    case JournalKind.Recycled:
                        if (string.IsNullOrEmpty(e.RecycleToken) || !Free(e.Path)) s.State = StepState.Changed;
                        return;
                    case JournalKind.Renamed:
                    case JournalKind.Moved:
                        // Renomear em lote: os passos dependem uns dos outros (a troca de a com b passa por um nome
                        // intermediário). O item que um passo anterior deste desfazer traz para cá conta como presente,
                        // e o lugar que um passo anterior esvazia conta como livre.
                        bool renamed = e.Kind == JournalKind.Renamed;
                        bool arrives = renamed && _arrived.Contains(e.Path);
                        it = null;
                        if (!arrives)
                        {
                            if (!(renamed && _vacated.Contains(e.Path))) it = Stat(e.Path);
                            if (it == null || !AsLeft(e, it)) { s.State = StepState.Changed; return; }
                        }
                        // Trocar só a caixa das letras: o "ocupado" em From é o próprio item.
                        bool self = string.Equals(e.Path, e.From, StringComparison.OrdinalIgnoreCase);
                        bool free = renamed && _arrived.Contains(e.From) ? false : renamed && _vacated.Contains(e.From) ? true : Free(e.From);
                        if (!self && !free) { s.State = StepState.Changed; return; }
                        if (renamed)
                        {
                            _vacated.Add(e.Path);
                            _arrived.Remove(e.Path);
                            _arrived.Add(e.From);
                            _vacated.Remove(e.From);
                        }
                        if (e.Kind == JournalKind.Moved && !_loc.SameVolume(e.Path, e.From))
                        {
                            if (it.IsDir) { s.State = StepState.Changed; return; }   // o trabalho de volta só leva arquivos
                            s.Pair = true;
                        }
                        return;
                    case JournalKind.RemovedDir:
                        it = Stat(e.Path);
                        if (it != null) s.State = it.IsDir ? StepState.Nothing : StepState.Changed;
                        return;
                    default:   // CreatedDir: no fim
                        return;
                }
            }

            // Livre, ou ocupado por um arquivo que este desfazer remove antes.
            bool Free(string path)
            {
                return _removing.Contains(path) || Stat(path) == null;
            }

            Item Stat(string path) { return _loc.Stat(path); }

            // Com a impressão digital (tamanho e data depois da gravação), o item tem de ter a mesma.
            static bool AsLeft(JournalEntry e, Item it)
            {
                if (e.ModifiedUtc == default(DateTime)) return true;
                if (it.IsDir || it.Size != e.Size) return false;
                return Math.Abs((it.ModifiedUtc - e.ModifiedUtc).TotalSeconds) <= Tuning.IdenticalToleranceSeconds;
            }

            public void Execute(Func<JobSpec, Job> start)
            {
                Exception stopped = null;
                try
                {
                    RecreateRemovedDirs();
                    RemoveFiles();
                    PutBack();
                    var pairs = new List<Step>();
                    foreach (Step s in _steps)
                        if (s.Pair && s.State == StepState.Pending) pairs.Add(s);
                    if (pairs.Count > 0) StartFollowUp(start, pairs);
                    else RemoveCreatedDirs(_loc, CreatedDirs(), _newFolder, _allowPermanent);
                }
                catch (Exception ex)
                {
                    // O que já foi desfeito fica desfeito; o resto é listado, e fica para a próxima vez.
                    stopped = ex;
                }
                foreach (Step s in _steps)
                {
                    if (s.State != StepState.Pending || s.E.Kind == JournalKind.CreatedDir) continue;
                    if (stopped != null) Fail(s, stopped);
                    else s.State = StepState.Changed;
                }
            }

            // Com algum item Failed (true): keep, o que volta ao diário, na ordem dele: as que falharam (ou o que falta
            // delas) e as pastas criadas que não saíram (só saem vazias, e podem ficar vazias quando o que falhou sair);
            // failed, só as que falharam. false: o diário sai da pilha.
            public bool ToRetry(IList<JournalEntry> entries, out List<JournalEntry> keep, out List<JournalEntry> failed)
            {
                keep = null;
                failed = null;
                var byEntry = new Dictionary<JournalEntry, Step>();
                foreach (Step s in _steps) byEntry[s.E] = s;
                var k = new List<JournalEntry>();
                var f = new List<JournalEntry>();
                foreach (JournalEntry e in entries)
                {
                    Step s;
                    if (!byEntry.TryGetValue(e, out s)) continue;
                    if (s.State == StepState.Failed)
                    {
                        JournalEntry left = s.Retry ?? s.E;
                        k.Add(left);
                        f.Add(left);
                    }
                    else if (e.Kind == JournalKind.CreatedDir && s.State != StepState.Done) k.Add(e);
                }
                if (f.Count == 0) return false;
                keep = k;
                failed = f;
                return true;
            }

            // As pastas da origem que o mover removeu voltam antes dos arquivos: a de fora primeiro (o diário tem a de
            // dentro primeiro, e os passos estão na ordem inversa).
            void RecreateRemovedDirs()
            {
                foreach (Step s in _steps)
                {
                    if (s.E.Kind != JournalKind.RemovedDir || s.State != StepState.Pending) continue;
                    s.State = Try(s, delegate { _loc.CreateDir(s.E.Path); });
                }
            }

            // Os arquivos que a operação criou ou pôs no lugar de outro: para a Lixeira numa chamada só; de vez onde não há.
            void RemoveFiles()
            {
                var binned = new List<Step>();
                foreach (Step s in _steps)
                {
                    if (!s.Remove || s.State != StepState.Pending) continue;
                    if (!s.Permanent) { binned.Add(s); continue; }
                    s.State = Try(s, delegate { _loc.DeletePermanent(s.E.Path); });
                }
                if (binned.Count == 0) return;
                var paths = new List<string>();
                foreach (Step s in binned) paths.Add(s.E.Path);
                IList<string> results = null;
                string why = "não foi para a Lixeira";
                try { results = _loc.Recycle(paths); }
                catch (Exception ex) { why = ex.Message; }
                for (int i = 0; i < binned.Count; i++)
                {
                    Step s = binned[i];
                    bool gone;
                    if (results != null && i < results.Count) gone = results[i] != RecycleBin.NotDeleted;
                    else
                    {
                        // A chamada falhou: o que saiu do lugar saiu; o que ficou, fica.
                        try { gone = Stat(s.E.Path) == null; }
                        catch (Exception) { gone = false; }
                    }
                    if (gone) s.State = StepState.Done;
                    else
                    {
                        s.State = StepState.Failed;
                        s.Reason = why;
                    }
                }
            }

            // O resto, na ordem inversa do diário. O que volta para um lugar que este desfazer acabou de liberar só vai se
            // a remoção de lá deu certo: senão Restore e Rename encontram o lugar ocupado e o item fica.
            void PutBack()
            {
                foreach (Step s in _steps)
                {
                    JournalEntry e = s.E;
                    switch (e.Kind)
                    {
                        case JournalKind.Replaced:
                            // O novo já saiu; o antigo volta pelo token, se havia um.
                            if (s.State == StepState.Done) RestoreOld(s);
                            break;
                        case JournalKind.Recycled:
                            if (s.State == StepState.Pending) s.State = TryRestore(s, e.RecycleToken, e.Path);
                            break;
                        case JournalKind.Renamed:
                            if (s.State == StepState.Pending) s.State = Try(s, delegate { _loc.Rename(e.Path, e.From); });
                            break;
                        case JournalKind.Moved:
                            if (s.State != StepState.Pending || s.Pair) break;
                            s.State = Try(s, delegate
                            {
                                string parent = PathUtil.Parent(e.From);
                                if (parent != "" && Stat(parent) == null) _loc.CreateDir(parent);
                                _loc.Rename(e.Path, e.From);
                            });
                            if (s.State == StepState.Done) RestoreOld(s);
                            break;
                    }
                }
            }

            // O novo saiu (ou o movido voltou); o antigo que ele substituiu volta da Lixeira. Se não voltar por erro de
            // E/S, o que falta é só isso: uma entrada Recycled, que o próximo desfazer confere (lugar livre) e tenta.
            void RestoreOld(Step s)
            {
                JournalEntry e = s.E;
                if (string.IsNullOrEmpty(e.RecycleToken)) return;
                var old = new Step { E = new JournalEntry { Kind = JournalKind.Recycled, Path = e.Path, RecycleToken = e.RecycleToken } };
                StepState r = TryRestore(old, e.RecycleToken, e.Path);
                if (r == StepState.Done) return;
                if (r == StepState.Changed)
                {
                    s.OldGone = true;   // a primeira metade foi feita: conta como desfeito, e a mensagem diz o que faltou
                    return;
                }
                s.State = StepState.Failed;
                s.Reason = TextOldInBin + old.Reason;
                s.Retry = old.E;
            }

            StepState TryRestore(Step s, string token, string path)
            {
                string reason;
                StepState r = RestoreFromBin(_loc, token, path, out reason);
                if (r == StepState.Failed)
                {
                    s.State = StepState.Failed;
                    s.Reason = reason;
                }
                return r;
            }

            List<Step> CreatedDirs()
            {
                var dirs = new List<Step>();
                foreach (Step s in _steps)
                    if (s.E.Kind == JournalKind.CreatedDir) dirs.Add(s);
                return dirs;
            }

            // Os arquivos movidos entre volumes voltam por um trabalho de mover da fila. Quando ele termina, cada um que
            // voltou de fato tem o seu antigo restaurado, e as pastas que o mover original criou saem se ficaram vazias.
            void StartFollowUp(Func<JobSpec, Job> start, List<Step> pairs)
            {
                var spec = new JobSpec
                {
                    Kind = JobKind.Move, Source = _loc, Dest = _loc, Policy = ConflictPolicy.Skip,
                    Pairs = new List<KeyValuePair<string, string>>()
                };
                foreach (Step s in pairs) spec.Pairs.Add(new KeyValuePair<string, string>(s.E.Path, s.E.From));
                var back = new FollowUp(_owner, _journal, _title, pairs, CreatedDirs(), _leftBefore);
                Job job = start(spec);
                if (job != null) _owner.MarkSettling(job, true);   // até o fim ser tratado (FollowUp.Settle)
                if (job == null)
                {
                    // não começou: nada saiu do lugar, e o próximo desfazer tenta de novo
                    foreach (Step s in pairs)
                    {
                        s.State = StepState.Failed;
                        s.Reason = "o trabalho de volta não começou";
                    }
                    return;
                }
                foreach (Step s in pairs) s.State = StepState.Done;
                foreach (Step s in CreatedDirs()) s.State = StepState.Nothing;
                foreach (Step s in pairs) HandedOff.Add(s.E);
                foreach (Step s in CreatedDirs()) HandedOff.Add(s.E);
                _followUp = job;
                back.Watch(job);
            }

            public UndoResult Result(bool kept)
            {
                int undone = 0, changed = 0, oldGone = 0, others;
                var listed = new List<string>();
                var failed = new List<string>();
                string reason = FailedReasons(failed, out others);
                foreach (Step s in _steps)
                {
                    if (s.State == StepState.Done)
                    {
                        undone++;
                        if (s.OldGone) oldGone++;
                    }
                    else if (s.State == StepState.Changed) { changed++; listed.Add(s.E.Path); }
                }
                string done = (_followUp != null ? TextGoing : TextDone) + _title;
                return new UndoResult
                {
                    Undone = undone, SkippedChanged = listed, Failed = failed, FollowUp = _followUp,
                    Message = Message(done, changed, oldGone, failed.Count, reason, others, kept ? failed.Count : 0, true)
                };
            }

            // A nova tentativa falhou igual: o resultado diz o que ficou, e que o diário saiu da pilha.
            public UndoResult GaveUp(bool more)
            {
                int others;
                var failed = new List<string>();
                string reason = FailedReasons(failed, out others);
                return new UndoResult
                {
                    SkippedChanged = new List<string>(), Failed = failed,
                    Message = GiveUpText(failed.Count, reason, others, more)
                };
            }

            // Os caminhos que falharam; o primeiro motivo, e quantos falharam por outro motivo.
            string FailedReasons(List<string> paths, out int others)
            {
                string first = null;
                others = 0;
                foreach (Step s in _steps)
                {
                    if (s.State != StepState.Failed) continue;
                    paths.Add(s.E.Path);
                    if (first == null) first = s.Reason;
                    else if (!string.Equals(first, s.Reason, StringComparison.Ordinal)) others++;
                }
                return first;
            }
        }

        const string TextOldInBin = "a versão anterior ficou na Lixeira: ";

        // Restore: o item que já não está na Lixeira (o dono tirou ou esvaziou) é Changed; mas "não encontrado" com a
        // unidade fora do ar é falha (o item continua lá), assim como qualquer outro erro.
        static StepState RestoreFromBin(ILocation loc, string token, string path, out string reason)
        {
            reason = null;
            try
            {
                loc.Restore(token, path);
                return StepState.Done;
            }
            catch (FileNotFoundException ex)
            {
                bool online;
                try { online = loc.IsOnline(path); }
                catch (Exception) { online = false; }
                if (online) return StepState.Changed;
                reason = ex.Message;
                return StepState.Failed;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return StepState.Failed;
            }
        }

        // Erro de E/S na ação: Failed, com o motivo guardado em s (quando há um passo).
        static StepState Try(Step s, Action a)
        {
            try
            {
                a();
                return StepState.Done;
            }
            catch (Exception ex)
            {
                if (s != null) Fail(s, ex);
                return StepState.Failed;
            }
        }

        static void Fail(Step s, Exception ex)
        {
            s.State = StepState.Failed;
            s.Reason = ex.Message;
        }

        static bool IsEmpty(ILocation loc, string dir)
        {
            bool any = false;
            loc.List(dir, delegate(IList<Item> chunk) { if (chunk.Count > 0) any = true; }, CancellationToken.None);
            return !any;
        }

        // A mais funda primeiro. Só sai a pasta vazia, e sem recursão; com algo dentro, fica, a não ser a pasta que
        // é o diário inteiro ("nova pasta"): essa vai para a Lixeira com o conteúdo, ou de vez onde não há Lixeira, e só
        // com a remoção definitiva permitida por quem chamou.
        static void RemoveCreatedDirs(ILocation loc, List<Step> dirs, bool newFolder, bool allowPermanent)
        {
            dirs.Sort((a, b) => b.E.Path.Length.CompareTo(a.E.Path.Length));
            foreach (Step s in dirs)
            {
                string path = s.E.Path;
                try
                {
                    Item it = loc.Stat(path);
                    if (it == null || !it.IsDir) { s.State = StepState.Nothing; continue; }
                    if (IsEmpty(loc, path))
                    {
                        loc.RemoveEmptyDir(path);
                        s.State = loc.Stat(path) == null ? StepState.Done : StepState.Nothing;
                    }
                    else if (!newFolder) s.State = StepState.Nothing;   // as que têm algo dentro ficam
                    else if (loc.CanRecycle(path))
                    {
                        if (loc.Recycle(new[] { path })[0] != RecycleBin.NotDeleted) s.State = StepState.Done;
                        else
                        {
                            s.State = StepState.Failed;
                            s.Reason = "não foi para a Lixeira";
                        }
                    }
                    else if (allowPermanent)
                    {
                        loc.DeletePermanent(path);
                        s.State = StepState.Done;
                    }
                    else s.State = StepState.Changed;   // ganhou conteúdo depois da conferência: não se apaga de vez sem confirmação
                }
                catch (Exception ex) { Fail(s, ex); }
            }
        }

        // O fim do trabalho de volta, tratado uma vez: restaura os antigos dos pares que voltaram, remove as pastas que o
        // mover original criou e ficaram vazias, e avisa Settled com o que aconteceu.
        sealed class FollowUp
        {
            readonly UndoStack _owner;
            readonly ILocation _loc;
            readonly string _title;
            readonly Dictionary<string, JournalEntry> _pairs = new Dictionary<string, JournalEntry>(StringComparer.OrdinalIgnoreCase);
            readonly List<JournalEntry> _createdDirs = new List<JournalEntry>();
            readonly object _sync = new object();
            readonly long _startedAt;   // Push mais recente quando o desfazer começou
            // A entrada de verdade por trás de cada cópia recebida, e o que falhou no desfazer anterior entre elas: para
            // saber, no fim, se a nova tentativa avançou.
            readonly Dictionary<JournalEntry, JournalEntry> _original = new Dictionary<JournalEntry, JournalEntry>();
            readonly List<JournalEntry> _leftBefore;   // null: o diário não era resto de um desfazer
            bool _settled;

            public FollowUp(UndoStack owner, Journal journal, string title, List<Step> pairs, List<Step> createdDirs,
                IList<JournalEntry> leftBefore)
            {
                _owner = owner;
                _startedAt = owner.Pushes;
                _loc = journal.Location;
                _title = title;
                foreach (Step s in pairs) _pairs[s.E.Path] = s.E;
                foreach (Step s in createdDirs) _createdDirs.Add(s.E);
                foreach (Step s in pairs) _original[s.E] = journal.OriginalOf(s.E);
                foreach (Step s in createdDirs) _original[s.E] = journal.OriginalOf(s.E);
                if (leftBefore != null)
                {
                    var mine = new HashSet<JournalEntry>(_original.Values);
                    _leftBefore = new List<JournalEntry>();
                    foreach (JournalEntry e in leftBefore)
                        if (mine.Contains(e)) _leftBefore.Add(e);
                }
            }

            JournalEntry Original(JournalEntry e)
            {
                JournalEntry o;
                return _original.TryGetValue(e, out o) ? o : e;
            }

            public void Watch(Job job)
            {
                job.StateChanged += delegate { OnState(job); };
                OnState(job);   // pode ter terminado antes de alguém escutar
            }

            void OnState(Job job)
            {
                JobState state = job.Snapshot().State;
                if (state == JobState.Finished) Settle(job);   // na thread do trabalho, com a passada já encerrada
                else if (state == JobState.Cancelled)
                {
                    // Avisado por quem cancelou, com a passada talvez ainda rodando: espera por ela em outra thread.
                    Starter.Shared.Run(delegate { Settle(job); });   // cancelar vem da interface: ela não enfileira no pool
                }
            }

            void Settle(Job job)
            {
                lock (_sync)
                {
                    if (_settled) return;
                    _settled = true;
                }
                try
                {
                    UndoResult r;
                    try { r = Outcome(job); }
                    catch (Exception ex)
                    {
                        // na thread do pool, uma exceção encerraria o processo: fica registrada e o fim conta como falha
                        Log.Error("Desfazer", ex);
                        r = Unsettled(job, ex);
                    }
                    _owner.RaiseSettled(r);
                }
                finally { _owner.MarkSettling(job, false); }
            }

            UndoResult Unsettled(Job job, Exception ex)
            {
                var failed = new List<string>(_pairs.Keys);
                return new UndoResult
                {
                    SkippedChanged = new List<string>(), Failed = failed, FollowUp = job,
                    Message = Message(TextDone + _title, 0, 0, failed.Count, ex.Message, 0, 0, false)
                };
            }

            UndoResult Outcome(Job job)
            {
                int back = 0, oldGone = 0, failed = 0, others = 0;
                var listed = new List<string>();
                var io = new List<string>();   // falhou por erro de E/S, com o motivo
                var left = new List<JournalEntry>();   // o que o próximo Ctrl+Z tenta de novo
                var leftFailed = new List<JournalEntry>();   // os de left que falharam por E/S
                string reason = null;
                var waiting = new Dictionary<string, JournalEntry>(_pairs, StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (JournalEntry moved in job.Journal.CopyAfterPasses())
                    {
                        // No trabalho de volta, From é onde o arquivo estava depois do mover original.
                        JournalEntry original;
                        if (moved.Kind != JournalKind.Moved || moved.From == null || !waiting.TryGetValue(moved.From, out original)) continue;
                        waiting.Remove(moved.From);
                        back++;
                        if (string.IsNullOrEmpty(original.RecycleToken)) continue;
                        // Como no caminho direto (RestoreOld): já fora da Lixeira, desfeito e dito; erro, falha com o
                        // motivo e uma entrada Recycled para o próximo Ctrl+Z.
                        string why;
                        StepState r = RestoreFromBin(_loc, original.RecycleToken, original.Path, out why);
                        if (r == StepState.Changed) oldGone++;
                        else if (r == StepState.Failed)
                        {
                            Io(io, original.Path, TextOldInBin + why, ref reason, ref others);
                            var retry = new JournalEntry { Kind = JournalKind.Recycled, Path = original.Path, RecycleToken = original.RecycleToken };
                            left.Add(retry);
                            leftFailed.Add(retry);
                        }
                    }
                }
                catch (Exception) { }   // o que não foi conferido conta abaixo como não desfeito
                // Os pares que não voltaram: o arquivo ficou onde o mover o deixou. Com erro no trabalho de volta, é falha
                // de E/S, com o motivo; sem erro (o lugar de origem estava ocupado), fica como está.
                var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (ItemError err in job.PendingErrors)
                    if (err.Source != null && !errors.ContainsKey(err.Source.Path)) errors[err.Source.Path] = err.Message;
                foreach (KeyValuePair<string, JournalEntry> pair in waiting)
                {
                    string message;
                    if (errors.TryGetValue(pair.Key, out message))
                    {
                        Io(io, pair.Key, message, ref reason, ref others);
                        left.Add(pair.Value);   // o par volta a ser tentado, com a conferência de sempre
                        leftFailed.Add(pair.Value);
                    }
                    else
                    {
                        failed++;
                        listed.Add(pair.Key);
                    }
                }
                // As pastas que o mover criou saem só vazias: depois dos pares que voltaram, e de novo com o resto.
                try
                {
                    var dirs = new List<Step>();
                    foreach (JournalEntry e in _createdDirs) dirs.Add(new Step { E = e });
                    RemoveCreatedDirs(_loc, dirs, false, false);
                    foreach (Step s in dirs)
                    {
                        if (s.State == StepState.Failed) Io(io, s.E.Path, s.Reason, ref reason, ref others);
                        if (s.State != StepState.Done && left.Count > 0)
                        {
                            left.Add(s.E);
                            if (s.State == StepState.Failed) leftFailed.Add(s.E);
                        }
                    }
                }
                catch (Exception) { }
                bool kept = io.Count > 0 && left.Count > 0, onTop = false;
                var now = new List<JournalEntry>();
                foreach (JournalEntry e in leftFailed) now.Add(Original(e));
                if (kept && _leftBefore != null && _leftBefore.Count > 0 && SameEntries(_leftBefore, now))
                {
                    // Tentou de novo e falhou igual: como no caminho direto, desiste, e nada volta para a pilha.
                    return new UndoResult
                    {
                        Undone = back, SkippedChanged = listed, Failed = io, FollowUp = job,
                        Message = GiveUpText(io.Count, reason, others, _owner.Count > 0)
                    };
                }
                if (kept)
                {
                    var j = new Journal(_title.StartsWith(TextLeftOf, StringComparison.Ordinal) ? _title : TextLeftOf + _title, _loc);
                    foreach (JournalEntry e in left) j.Add(e);
                    j.MarkLeftByUndo(leftFailed);
                    onTop = _owner.PushLeft(j, _startedAt);
                }
                return new UndoResult
                {
                    Undone = back, SkippedChanged = listed, Failed = io, FollowUp = job,
                    Message = Message(TextDone + _title, 0, oldGone, failed + io.Count, reason, others, kept ? io.Count : 0, onTop)
                };
            }

            static void Io(List<string> io, string path, string message, ref string reason, ref int others)
            {
                io.Add(path);
                if (reason == null) reason = message;
                else if (!string.Equals(reason, message, StringComparison.Ordinal)) others++;
            }
        }
    }
}
