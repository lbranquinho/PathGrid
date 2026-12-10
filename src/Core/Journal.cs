using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    // RemovedDir: pasta da origem que um mover esvaziou e removeu (Path = a pasta).
    public enum JournalKind { Created, CreatedDir, Replaced, Moved, Renamed, Recycled, RemovedDir }

    public sealed class JournalEntry
    {
        public JournalKind Kind;
        public string Path, From, RecycleToken;
        public long Size;
        public DateTime ModifiedUtc;
    }

    // O que uma operação fez, item por item, na ordem em que fez. É o que o desfazer lê depois.
    // Itens pulados não entram aqui: são só contados no progresso do trabalho.
    public sealed class Journal
    {
        readonly string _title;
        readonly ILocation _location;
        readonly List<JournalEntry> _entries = new List<JournalEntry>();   // também o cadeado de tudo abaixo
        int _passes;     // passadas do trabalho em andamento: escrevem aqui
        bool _undoing;   // um desfazer está usando este diário
        Dictionary<JournalEntry, JournalEntry> _undoCopies;   // durante um desfazer: cópia entregue -> a entrada de verdade
        List<JournalEntry> _leftByUndo;   // o que falhou por E/S no último desfazer e ficou aqui; null: nenhum

        public Journal(string title, ILocation location)
        {
            _title = title;
            _location = location;
        }

        public string Title { get { return _title; } }
        public ILocation Location { get { return _location; } }   // onde ficam os caminhos das entradas

        // Diário do comando "nova pasta": desfazer leva a pasta com o que foi posto nela depois. Uma cópia de uma pasta
        // vazia também tem uma pasta criada só, e não é isso.
        public bool NewFolder;

        // A ordem de entrada na pilha do desfazer (UndoStack): o resto de um trabalho de volta entra abaixo dos que
        // chegaram depois que ele começou.
        internal long PushedAt;

        // Cópia do momento: quem lê não vê entradas chegando de outra thread no meio da leitura.
        public IList<JournalEntry> Entries { get { lock (_entries) return new List<JournalEntry>(_entries); } }

        public int Count { get { lock (_entries) return _entries.Count; } }

        public void Add(JournalEntry e)
        {
            if (e == null) throw new ArgumentNullException("e");
            lock (_entries) _entries.Add(e);
        }

        // Um diário novo, feito com o que um desfazer deixou por fazer (o trabalho de volta): failed é o que falhou, para o
        // próximo desfazer saber se avançou, como depois de EndUndo(keep, failed).
        internal void MarkLeftByUndo(IList<JournalEntry> failed)
        {
            lock (_entries) _leftByUndo = new List<JournalEntry>(failed);
        }

        public void Clear()
        {
            lock (_entries) _entries.Clear();
        }

        // Uma entrada que já está no diário muda de tipo (a cópia cuja origem saiu depois passa a ser Moved). Sob o
        // cadeado: quem copia as entradas nunca vê a troca pela metade.
        public void Rewrite(JournalEntry e, JournalKind kind, string from)
        {
            lock (_entries)
            {
                e.From = from;
                e.Kind = kind;
            }
        }

        // O trabalho, em volta de cada passada. BeginPass espera um desfazer deste diário terminar: o que a passada fizer
        // depois é uma operação nova, que o desfazer de agora não pode apagar ao esvaziar o diário.
        public void BeginPass()
        {
            lock (_entries)
            {
                while (_undoing) Monitor.Wait(_entries);
                _passes++;
                _leftByUndo = null;   // o diário volta a ser de uma operação em andamento, não um resto de desfazer
            }
        }

        public void EndPass()
        {
            lock (_entries)
            {
                _passes--;
                Monitor.PulseAll(_entries);
            }
        }

        // Para o desfazer: uma cópia das entradas, que nenhuma passada muda enquanto ele não chamar EndUndo. null, sem
        // reservar nada, quando uma passada está escrevendo ou outro desfazer já está com o diário.
        public IList<JournalEntry> BeginUndo()
        {
            lock (_entries)
            {
                if (_passes > 0 || _undoing) return null;
                _undoing = true;
                List<JournalEntry> copy = CopyEntries();
                _undoCopies = new Dictionary<JournalEntry, JournalEntry>();
                for (int i = 0; i < copy.Count; i++) _undoCopies[copy[i]] = _entries[i];
                return copy;
            }
        }

        // O que o último desfazer deixou aqui por erro de E/S (as entradas de verdade); null quando este diário não é um
        // resto de desfazer.
        public IList<JournalEntry> LeftByUndo
        {
            get { lock (_entries) return _leftByUndo == null ? null : new List<JournalEntry>(_leftByUndo); }
        }

        // Durante um desfazer: a entrada de verdade por trás de uma cópia entregue por BeginUndo. Outra entrada (nova,
        // feita pelo desfazer) volta como veio.
        public JournalEntry OriginalOf(JournalEntry e)
        {
            lock (_entries)
            {
                JournalEntry original;
                if (e != null && _undoCopies != null && _undoCopies.TryGetValue(e, out original)) return original;
                return e;
            }
        }

        // clear: o desfazer terminou e o diário fica vazio.
        public void EndUndo(bool clear)
        {
            lock (_entries)
            {
                if (clear)
                {
                    _entries.Clear();
                    _leftByUndo = null;
                }
                _undoCopies = null;
                _undoing = false;
                Monitor.PulseAll(_entries);
            }
        }

        // O desfazer terminou com itens que falharam por erro de E/S: o diário fica só com o que falta desfazer, na ordem
        // dele. Ficam as entradas de verdade, nunca as cópias: uma passada que repete os erros do trabalho ainda reescreve
        // a dela (Rewrite), e o próximo desfazer tem de ver isso. keep e failed podem trazer cópias de BeginUndo ou
        // entradas novas; failed é o que falhou, para o próximo desfazer saber se avançou.
        public void EndUndo(IList<JournalEntry> keep, IList<JournalEntry> failed)
        {
            if (keep == null) throw new ArgumentNullException("keep");
            if (failed == null) throw new ArgumentNullException("failed");
            lock (_entries)
            {
                var given = _undoCopies != null ? new HashSet<JournalEntry>(_undoCopies.Values) : new HashSet<JournalEntry>();
                var list = new List<JournalEntry>();
                foreach (JournalEntry e in keep) list.Add(Original(e));
                foreach (JournalEntry e in _entries)
                    if (!given.Contains(e)) list.Add(e);   // chegou depois de BeginUndo: fica
                _entries.Clear();
                _entries.AddRange(list);
                _leftByUndo = new List<JournalEntry>();
                foreach (JournalEntry e in failed) _leftByUndo.Add(Original(e));
                _undoCopies = null;
                _undoing = false;
                Monitor.PulseAll(_entries);
            }
        }

        JournalEntry Original(JournalEntry e)
        {
            JournalEntry original;
            return _undoCopies != null && _undoCopies.TryGetValue(e, out original) ? original : e;
        }

        // Uma cópia das entradas depois que as passadas em andamento terminarem.
        public IList<JournalEntry> CopyAfterPasses()
        {
            lock (_entries)
            {
                while (_passes > 0) Monitor.Wait(_entries);
                return CopyEntries();
            }
        }

        List<JournalEntry> CopyEntries()
        {
            var copy = new List<JournalEntry>(_entries.Count);
            foreach (JournalEntry e in _entries)
                copy.Add(new JournalEntry { Kind = e.Kind, Path = e.Path, From = e.From, RecycleToken = e.RecycleToken, Size = e.Size, ModifiedUtc = e.ModifiedUtc });
            return copy;
        }
    }
}
