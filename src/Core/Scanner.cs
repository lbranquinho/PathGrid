using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PathGrid.Core
{
    // Uma raiz do trabalho: um item da origem e o caminho exato que ele terá no destino.
    sealed class ScanRoot
    {
        public string SourcePath, DestPath;
        public bool FileOnly;   // par de caminhos exatos: a origem tem de ser um arquivo
        // Recolocada por Job.Resolve ou Job.RetryErrors. Top: a raiz do trabalho de onde o item veio; null numa raiz do
        // próprio pedido. Retried: o erro que RetryErrors recolocou (volta para a lista se o trabalho for cancelado antes).
        public string Top;
        public ItemError Retried;
        // Pasta recolocada: os erros recolocados e os conflitos de dentro dela que ela leva (ver Job.TakeInFolders).
        public List<ItemError> TakenErrors;
        public List<Conflict> TakenConflicts;

        public void TakeIn(ScanRoot inner)
        {
            if (TakenErrors == null) TakenErrors = new List<ItemError>();
            TakenErrors.Add(inner.Retried);
            if (inner.TakenErrors != null) TakenErrors.AddRange(inner.TakenErrors);
            if (inner.TakenConflicts != null)
            {
                if (TakenConflicts == null) TakenConflicts = new List<Conflict>();
                TakenConflicts.AddRange(inner.TakenConflicts);
            }
        }

        public void TakeIn(Conflict c)
        {
            if (TakenConflicts == null) TakenConflicts = new List<Conflict>();
            TakenConflicts.Add(c);
        }

        // Para o erro de uma raiz que não chegou a ser consultada: só nome e caminho.
        public Item Placeholder()
        {
            return new Item { Name = PathUtil.Name(SourcePath), Path = SourcePath };
        }
    }

    // O que o Scanner entrega ao trabalho.
    sealed class ScanEntry
    {
        public ScanRoot Root;
        public Item Source;
        public ScanEntry Parent;   // a pasta da origem onde o item está; null numa raiz

        // Diferente de null, a entrada não é um item a copiar, e sim um aviso: com Parent null, a raiz não pôde ser
        // consultada (ou não existe mais); senão, a pasta Parent não pôde ser listada até o fim.
        public Exception Error;

        // Preenchidos pelo trabalho, na thread que distribui os itens.
        public string DestPath;
        public bool Failed;           // pasta com erro, nela ou acima dela: nada abaixo é copiado
        public volatile bool Done;    // arquivo já tratado: o tamanho dele já está no progresso
    }

    // Percorre as raízes numa thread própria e entrega os itens numa fila sem limite, na ordem em que os encontra:
    // a pasta sempre antes do que está dentro dela. Só olha a origem; o que fazer com cada item é decisão do trabalho.
    sealed class Scanner
    {
        public const string GoneMessage = "O item de origem não existe mais.";
        public const string BadPairMessage = "Par inválido.";

        readonly ILocation _source;
        readonly IList<ScanRoot> _roots;
        readonly PauseGate _gate;
        readonly CancellationToken _ct;
        readonly Func<string, string, Action, Exception> _attempt;
        readonly Action _counted;
        readonly BlockingCollection<ScanEntry> _queue = new BlockingCollection<ScanEntry>();
        // Nomes já entregues da pasta que está sendo listada. Se o dispositivo cair no meio, a listagem recomeça do início
        // e estes não são entregues de novo.
        readonly HashSet<string> _delivered = new HashSet<string>(StringComparer.Ordinal);
        Thread _thread;
        long _files, _bytes, _deliveredCount;
        volatile Exception _failure;

        // attempt(origem, destino, ação): roda a ação, repetindo enquanto a falha for de dispositivo fora do ar; devolve
        // null ou a falha que sobrou. counted: chamado nesta thread quando a contagem termina, antes de a fila fechar.
        public Scanner(ILocation source, IList<ScanRoot> roots, PauseGate gate, CancellationToken ct,
                       Func<string, string, Action, Exception> attempt, Action counted)
        {
            _source = source;
            _roots = roots;
            _gate = gate;
            _ct = ct;
            _attempt = attempt;
            _counted = counted;
        }

        // Para cada raiz que é pasta, antes de entregá-la: um texto recusa a raiz (entregue como erro, sem percorrer).
        public Func<ScanRoot, string> RejectRoot;

        // Só arquivos contam. Sobem antes de os itens entrarem na fila.
        public long FilesTotal { get { return Interlocked.Read(ref _files); } }
        public long BytesTotal { get { return Interlocked.Read(ref _bytes); } }

        // Falha inesperada da thread de contagem; a fila fecha e quem consome decide o que fazer.
        public Exception Failure { get { return _failure; } }

        // Quantas entradas já entraram na fila, avisos incluídos.
        public long Delivered { get { return Interlocked.Read(ref _deliveredCount); } }

        public void Start()
        {
            _thread = new Thread(Run);
            _thread.IsBackground = true;
            _thread.Name = "pg-contagem";
            _thread.Start();
        }

        // Espera o próximo item. Devolve false quando a contagem terminou e a fila esvaziou.
        public bool TryTake(out ScanEntry entry)
        {
            return _queue.TryTake(out entry, Timeout.Infinite, _ct);
        }

        // Cópia do que está na fila neste momento.
        public ScanEntry[] Queued()
        {
            return _queue.ToArray();
        }

        // Espera a thread terminar. Os totais continuam valendo depois.
        public void Close()
        {
            if (_thread != null) _thread.Join();
            _queue.Dispose();
        }

        void Run()
        {
            try
            {
                Walk();
                _counted();
            }
            catch (Exception ex)
            {
                if (!(ex is OperationCanceledException && _ct.IsCancellationRequested)) _failure = ex;
            }
            finally { _queue.CompleteAdding(); }
        }

        void Enqueue(ScanEntry entry)
        {
            _queue.Add(entry);
            Interlocked.Increment(ref _deliveredCount);
        }

        void Checkpoint()
        {
            _gate.Wait(_ct);
            _ct.ThrowIfCancellationRequested();
        }

        void Walk()
        {
            var pending = new Stack<ScanEntry>();   // pastas já entregues, ainda por listar
            var found = new List<ScanEntry>();
            foreach (ScanRoot root in _roots)
            {
                Checkpoint();
                ScanEntry top = DeliverRoot(root);
                if (top != null) pending.Push(top);
                while (pending.Count > 0)
                {
                    ScanEntry dir = pending.Pop();
                    found.Clear();
                    ListDir(dir, found);
                    for (int i = found.Count - 1; i >= 0; i--) pending.Push(found[i]);   // na ordem da listagem
                }
            }
        }

        // Entrega a raiz e a devolve se for uma pasta a percorrer.
        ScanEntry DeliverRoot(ScanRoot root)
        {
            Item item = null;
            Exception failure = _attempt(root.SourcePath, root.DestPath, delegate { item = _source.Stat(root.SourcePath); });
            if (failure == null && item == null) failure = new FileNotFoundException(GoneMessage);
            if (failure == null && root.FileOnly && item.IsDir) failure = new IOException(BadPairMessage);
            if (failure != null)
            {
                Enqueue(new ScanEntry { Root = root, Source = root.Placeholder(), Error = failure });
                return null;
            }
            if (item.IsDir)
            {
                Func<ScanRoot, string> reject = RejectRoot;
                string why = reject == null ? null : reject(root);
                if (why != null)
                {
                    Enqueue(new ScanEntry { Root = root, Source = root.Placeholder(), Error = new IOException(why) });
                    return null;
                }
            }
            else
            {
                Interlocked.Increment(ref _files);
                Interlocked.Add(ref _bytes, item.Size);
            }
            var entry = new ScanEntry { Root = root, Source = item };
            Enqueue(entry);
            return Walkable(item) ? entry : null;
        }

        // Link de pasta (junção, link simbólico) é entregue, para o trabalho contar como pulado, mas nunca é percorrido.
        static bool Walkable(Item item)
        {
            return item.IsDir && (item.Flags & ItemFlags.DirLink) == 0;
        }

        // Entrega o conteúdo de dir, bloco a bloco como a listagem produz, e junta em subdirs as pastas a percorrer.
        void ListDir(ScanEntry dir, List<ScanEntry> subdirs)
        {
            _delivered.Clear();
            Exception failure = _attempt(dir.Source.Path, dir.Root.DestPath, delegate
            {
                _source.List(dir.Source.Path, delegate(IList<Item> chunk)
                {
                    Checkpoint();
                    var entries = new List<ScanEntry>(chunk.Count);
                    long files = 0, bytes = 0;
                    foreach (Item item in chunk)
                    {
                        if (!_delivered.Add(item.Name)) continue;
                        var entry = new ScanEntry { Root = dir.Root, Source = item, Parent = dir };
                        entries.Add(entry);
                        if (Walkable(item)) subdirs.Add(entry);
                        if (item.IsDir) continue;
                        files++;
                        bytes += item.Size;
                    }
                    // Os totais sobem antes de os itens entrarem na fila: o que já foi feito nunca passa do total.
                    Interlocked.Add(ref _files, files);
                    Interlocked.Add(ref _bytes, bytes);
                    foreach (ScanEntry entry in entries) Enqueue(entry);
                }, _ct);
            });
            // O que foi entregue antes da falha continua valendo; o erro é da pasta.
            if (failure != null) Enqueue(new ScanEntry { Root = dir.Root, Source = dir.Source, Parent = dir, Error = failure });
        }
    }
}
