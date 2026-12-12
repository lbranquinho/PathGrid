using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace PathGrid.Core
{
    public enum JobState { Queued, Running, Paused, WaitingDevice, Finished, Cancelled }

    public sealed class JobSpec
    {
        public JobKind Kind;
        public ILocation Source, Dest;
        public List<string> SourcePaths;
        public string DestDir;
        public ConflictPolicy Policy;
        public bool Verify;
        public bool Permanent;
        public List<KeyValuePair<string, string>> Pairs;   // origem → destino exatos (Tarefa 10); null no uso normal
        public bool PairsAnyKind;   // os pares podem ser pastas (a repetição como administrador); sem isto, só arquivos
        // Compactar: as origens viram este arquivo ZIP dentro de DestDir (Kind = Copy, sem pares). null no uso normal.
        public string ZipName;
        public string Label;        // o lado esquerdo do título, no lugar de "<1º item> +N" (extrair: o nome do ZIP); null no uso normal
        public string Verb;         // o verbo do diário, no lugar de "copiar " (ZipRules.VerbCompress, VerbExtract); null no uso normal
    }

    public sealed class Conflict
    {
        public Item Source, Existing;
        public string DestPath;
        internal string Top;   // a raiz do trabalho de onde o item veio (mover: as pastas acima dele saem depois dele)
    }

    public sealed class ItemError
    {
        public Item Source;   // null: erro interno da passada, não de um item
        public string DestPath, Message;
        public bool AccessDenied;

        // O que RetryErrors recoloca.
        internal ErrorRetry Retry;
        internal bool FileOnly;       // Root: a raiz era um par de caminhos exatos
        internal string Top;          // a raiz do trabalho de onde o item veio
        internal JournalEntry Copy;   // SourceLeft: a entrada da cópia que já está no destino
    }

    // Root: o item volta como uma raiz, para o mesmo destino (excluir: volta a ser excluído). SourceLeft: a cópia está
    // completa e falta só apagar a origem. EmptyDir: a pasta da origem que um mover esvaziou e não saiu. Notice: aviso
    // sobre um arquivo que ficou fora do lugar, que repetir não resolve; fica na lista.
    enum ErrorRetry { Root, SourceLeft, EmptyDir, Notice }

    public sealed class JobProgress
    {
        public JobState State;
        public bool Counting;
        public long FilesDone, FilesTotal, BytesDone, BytesTotal;
        public double SpeedNow, SpeedAvg, EtaSeconds;
        public string CurrentName, Warning;
        public int Identical, Conflicts, Errors, SkippedLinks;
        public long Copied;             // arquivos de fato transferidos
        public double ElapsedSeconds;   // tempo rodando, sem contar pausas
        public long Purged;             // excluir de vez: itens de fato apagados, os de dentro das pastas também
        public IList<string> Incomplete;   // excluir de vez, parado dentro de pastas: elas, que ficaram no disco com o resto; null: nenhuma
        public IList<string> TempsLeft = new string[0];   // temporários que o dispositivo não deixou apagar
        public bool Stopping;           // cancelado com a passada ainda terminando (apagando o temporário, por exemplo)
    }

    // Um trabalho: copiar, mover ou excluir. Na cópia, a origem é percorrida por um Scanner enquanto os primeiros arquivos
    // já são copiados; conflitos e erros ficam separados para o fim e o trabalho segue. Mover dentro do mesmo volume só
    // renomeia; entre volumes, copia e apaga a origem de cada arquivo depois que a cópia dele está completa no destino.
    // Nenhum caminho daqui perde ou estraga um arquivo: o que não pôde ser tratado vira erro daquele item, e fica onde estava.
    public sealed class Job
    {
        const string TextInside = "O destino fica dentro da origem.";
        const string TextRelationUnknown = "Não foi possível confirmar que o destino fica fora da origem; a pasta não foi tocada.";
        const string TextFolderInTheWay = "Já existe uma pasta com o nome deste arquivo.";
        const string TextFileInTheWay = "Já existe um arquivo com o nome desta pasta.";
        const string TextTooBig = "Não cabe no espaço livre do destino.";
        const string TextDiskFull = "Disco de destino cheio.";
        const string TextNoSpace = "Não há espaço suficiente no destino.";
        const string TextDeviceGone = "Dispositivo desconectado. Aguardando voltar.";
        const string TextInternal = "Erro interno: ";
        const string TextSameItem = "Origem e destino são o mesmo arquivo.";
        const string TextNoBin = "Este local não tem Lixeira.";
        const string TextNotBinned = "Não foi possível enviar para a Lixeira.";
        const string TextOldAside = " O arquivo antigo ficou com o nome ";
        const string TextOldLeft = "Movido, mas o arquivo antigo ficou ao lado com o nome ";
        const string TextSourceLeft = "Copiado, mas não foi possível apagar a origem: ";
        const string TextSourceChanged = "no lugar dela há agora outro arquivo, ou ela mudou depois de copiada.";
        const string TextSourceUnconfirmed = "este lugar não informa a identidade do arquivo, e sem ela não dá para confirmar que a origem ainda é o arquivo copiado.";
        const string TextPlaceUnknown = "Não foi possível confirmar onde a pasta fica; nada foi apagado.";
        const int DiskFull = unchecked((int)0x80070070), HandleDiskFull = unchecked((int)0x80070027);
        const int NotSameDevice = unchecked((int)0x80070011), DirNotEmpty = unchecked((int)0x80070091);

        readonly JobSpec _spec;
        readonly Journal _journal;
        readonly string _title;
        readonly PauseGate _gate = new PauseGate();
        readonly CancellationTokenSource _cancel = new CancellationTokenSource();   // o Cancel de quem usa; vale para o trabalho todo
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly SpeedMeter _speed = new SpeedMeter();
        readonly DeviceWait _devices;
        readonly bool _elevatable;   // os erros de acesso negado podem ser refeitos como administrador (não num ZIP)

        // Estado e listas pendentes, sempre sob _sync. O cadeado nunca fica preso durante E/S nem durante um aviso de
        // StateChanged, então Snapshot nunca espera por ele mais que um instante.
        readonly object _sync = new object();
        readonly List<Conflict> _conflicts = new List<Conflict>();
        readonly List<ItemError> _errors = new List<ItemError>();
        readonly List<string> _writing = new List<string>();   // destinos com o temporário aberto agora (ver Writing)
        readonly Dictionary<string, string> _writingTemps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> _tempsLeft = new List<string>();  // temporários que nem o Abort conseguiu apagar (ver TempsLeft)
        // Os mesmos, por destino, cada um com a identidade que o gravador leu ao criá-lo (null: desconhecida).
        readonly Dictionary<string, List<KeyValuePair<string, string>>> _leftByDest = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _writingIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // destino -> identidade do temporário aberto
        // Mover entre volumes: a identidade do arquivo lido, das origens que não saíram (para a nova tentativa).
        readonly Dictionary<string, string> _sourceIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Excluir de vez: onde cada pasta de origem ficava de verdade quando o trabalho a viu pela primeira vez.
        readonly Dictionary<string, string> _deletePlaces = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<ScanRoot> _work = new List<ScanRoot>();   // raízes à espera da próxima passada
        List<ItemError> _sourcesLeft = new List<ItemError>();   // mover: cópias completas cuja origem falta apagar
        List<ItemError> _dirsLeft = new List<ItemError>();      // mover: pastas da origem que esvaziaram e não saíram
        // Conflitos decididos (Resolve) à espera da próxima passada, por origem e destino. Uma decisão nova para o mesmo
        // item troca a anterior.
        readonly Dictionary<string, Decided> _decided = new Dictionary<string, Decided>(StringComparer.OrdinalIgnoreCase);
        JobState _state = JobState.Queued;
        bool _inPass, _done, _cancelled, _paused, _waiting;
        string _warning;           // motivo da pausa que o próprio trabalho fez
        long _runMs, _runSince;    // tempo em Running: o acumulado e o começo do trecho atual
        bool _diskFull;            // o destino já encheu uma vez neste trabalho

        // Progresso: só Interlocked e volatile, para Snapshot ler sem esperar ninguém.
        long _filesDone, _bytesDone, _copied, _transferred;
        long _rootsTotal;   // raízes tratadas sem contagem (renomear, excluir): entram em FilesTotal uma a uma
        int _identical, _skippedLinks;
        long _purged;                    // excluir de vez: itens apagados, a vida toda do trabalho
        readonly List<string> _incomplete = new List<string>();   // excluir de vez: raízes que pararam com parte já apagada (também o cadeado)
        volatile bool _counting;
        volatile string _currentName;
        volatile Scanner _scanner;

        // Só valem durante uma passada.
        // As decisões que a passada aplica, sem mudar até o fim dela (as threads de cópia leem sem cadeado), e o que dela e
        // do que foi recolocado já foi tratado (sob _sync): cancelada a passada, o resto volta para as listas.
        Dictionary<string, Decided> _passDecided;
        HashSet<string> _settled;
        HashSet<ItemError> _settledErrors;
        HashSet<string> _settledRoots;
        // Cópia: por raiz, as entradas recebidas e ainda não tratadas, e as raízes já percorridas até o fim (sob _flight).
        // Mover: as raízes terminadas só contam depois de as pastas que esvaziaram saírem (_rootsFinished).
        Dictionary<ScanRoot, int> _rootOpen;
        HashSet<ScanRoot> _rootScanned;
        List<ScanRoot> _rootsFinished;
        // Mover no mesmo volume: pastas mescladas com filhos que foram pela cópia. Contam depois que a cópia termina.
        readonly List<ScanRoot> _mergeWaiting = new List<ScanRoot>();
        CancellationTokenSource _pass;   // cancelada pelo Cancel de quem usa ou por uma falha interna
        CancellationToken _ct;
        bool _parallel;
        volatile bool _readAhead;        // a origem é SSD: arquivo grande é lido com vários pedidos à frente
        SemaphoreSlim _slots;           // uma vaga por arquivo em andamento
        BlockingCollection<ScanEntry> _small;
        List<Thread> _workers;
        string _ensuredDir, _spaceProbe;
        long _free;                      // estimativa do espaço livre no destino
        volatile bool _freeKnown;
        Exception _threadFailure;
        // Mover: pastas da origem cujo conteúdo foi levado, na ordem em que foram tratadas. Saem no fim, se esvaziaram.
        // Cada uma com a raiz do trabalho de onde veio.
        readonly List<KeyValuePair<string, string>> _movedDirs = new List<KeyValuePair<string, string>>();    // entre volumes: a pasta vem antes do que há dentro dela
        readonly List<KeyValuePair<string, string>> _mergedDirs = new List<KeyValuePair<string, string>>();   // mesmo volume, com um filho que foi pela cópia: a de dentro vem antes
        // Por pasta de destino: as identidades dela e das pastas acima dela (ver DestSafetyProblem).
        readonly Dictionary<string, HashSet<string>> _aboveDest = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        // Entradas que saíram da fila e ainda não terminaram, e quantas já saíram: o fim da contagem precisa enxergar
        // também os arquivos que estão a caminho de uma thread de cópia.
        readonly List<ScanEntry> _flight = new List<ScanEntry>();
        long _taken;

        public Job(JobSpec spec)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            bool delete = spec.Kind == JobKind.Delete, pairs = spec.Pairs != null;
            // Excluir só tem origem. Com pares, SourcePaths e DestDir não valem.
            bool complete = spec.Source != null && (delete
                ? spec.SourcePaths != null && !pairs
                : spec.Dest != null && (pairs || (spec.SourcePaths != null && !string.IsNullOrEmpty(spec.DestDir))));
            if (!complete) throw new ArgumentException("Faltam a origem ou o destino.", "spec");
            bool zip = spec.ZipName != null;
            if (zip && (spec.Kind != JobKind.Copy || pairs || spec.ZipName.Length == 0))
                throw new ArgumentException("Compactar é uma cópia sem pares, com o nome do ZIP.", "spec");
            _elevatable = !zip && !(spec.Source is ZipLocation);
            _spec = spec;
            _devices = new DeviceWait(spec.Source, spec.Dest, delegate(bool waiting) { Change(delegate { _waiting = waiting; }); });
            if (pairs)
            {
                foreach (KeyValuePair<string, string> pair in spec.Pairs)
                    _work.Add(new ScanRoot { SourcePath = pair.Key, DestPath = pair.Value, FileOnly = !spec.PairsAnyKind });
            }
            else
            {
                foreach (string path in spec.SourcePaths)
                    _work.Add(new ScanRoot { SourcePath = path, DestPath = delete ? null : PathUtil.Combine(spec.DestDir, DestName(path)) });
            }
            int n = _work.Count;
            string verb = spec.Verb ?? (delete ? "excluir " : spec.Kind == JobKind.Move ? "mover " : "copiar ");
            // Os caminhos do diário de quem exclui são da origem.
            _journal = new Journal(verb + (n == 1 ? "1 item" : Format.Count(n) + " itens"), delete ? spec.Source : spec.Dest);
            string destDir = delete ? null : !pairs ? spec.DestDir : n > 0 ? PathUtil.Parent(_work[0].DestPath) : null;
            _title = zip ? MakeTitle(_work, null, null) + " → " + spec.ZipName : MakeTitle(_work, destDir, spec.Label);
        }

        // O nome que a origem terá no destino. A raiz de uma unidade ("X:\") leva só a letra.
        static string DestName(string sourcePath)
        {
            string name = PathUtil.Name(sourcePath);
            return name.Length >= 2 && name[1] == ':' ? name.Substring(0, 1) : name;
        }

        public JobSpec Spec { get { return _spec; } }
        public Journal Journal { get { return _journal; } }
        public string Title { get { return _title; } }

        public IList<Conflict> PendingConflicts { get { lock (_sync) return new List<Conflict>(_conflicts); } }
        public IList<ItemError> PendingErrors { get { lock (_sync) return new List<ItemError>(_errors); } }

        // Os caminhos finais dos arquivos sendo gravados agora: cada um tem um temporário no disco (ver WritingSnapshot) até a
        // cópia dele voltar. É o que sobra se o processo morrer neste instante.
        public IList<string> Writing { get { lock (_sync) return new List<string>(_writing); } }

        // Pares destino → temporário realmente reservado pelo gravador, na mesma fotografia do estado.
        public IDictionary<string, string> WritingSnapshot
        {
            get { lock (_sync) return new Dictionary<string, string>(_writingTemps, StringComparer.OrdinalIgnoreCase); }
        }

        // Temporários que ficaram no disco porque o dispositivo não deixou apagá-los (sumiu, não responde). Quando este
        // trabalho volta a gravar o mesmo destino, apaga antes a sobra que deixou (ClearLeftTemps) e tira o caminho daqui.
        public IList<string> TempsLeft { get { lock (_sync) return new List<string>(_tempsLeft); } }

        // Alguma decisão dos detalhes (a esperar a passada, ou na passada atual) substitui o que está no destino.
        public bool HasReplaceDecision
        {
            get
            {
                lock (_sync)
                {
                    foreach (Decided d in _decided.Values) if (IsReplace(d.Choice)) return true;
                    if (_passDecided != null) foreach (Decided d in _passDecided.Values) if (IsReplace(d.Choice)) return true;
                    return false;
                }
            }
        }

        static bool IsReplace(ConflictChoice c) { return c == ConflictChoice.Replace || c == ConflictChoice.ReplaceIfNewer; }

        void OnTemp(string temp, bool left)
        {
            lock (_sync)
            {
                _tempsLeft.Remove(temp);
                foreach (List<KeyValuePair<string, string>> list in _leftByDest.Values)
                    list.RemoveAll(x => string.Equals(x.Key, temp, StringComparison.OrdinalIgnoreCase));
                if (!left) return;
                _tempsLeft.Add(temp);
                foreach (KeyValuePair<string, string> w in _writingTemps)
                    if (string.Equals(w.Value, temp, StringComparison.OrdinalIgnoreCase))
                    {
                        List<KeyValuePair<string, string>> list;
                        if (!_leftByDest.TryGetValue(w.Key, out list)) _leftByDest[w.Key] = list = new List<KeyValuePair<string, string>>();
                        string id;
                        _writingIds.TryGetValue(w.Key, out id);
                        list.Add(new KeyValuePair<string, string>(temp, id));
                        break;
                    }
            }
        }

        // Antes de gravar de novo o mesmo destino: apaga os temporários que este trabalho deixou nele quando o
        // dispositivo sumiu. Cada tentativa abre um nome novo, e sem isto um pen drive instável juntaria uma sobra por
        // tentativa. O nome não basta: só sai o arquivo que ainda tem a identidade lida quando este trabalho o criou.
        // Sem identidade, com outro arquivo naquele nome, ou se não sair, nada é tocado e o aviso continua.
        void ClearLeftTemps(string dest)
        {
            var same = _spec.Dest as IIdentityDelete;
            if (same == null) return;
            List<KeyValuePair<string, string>> temps;
            lock (_sync)
            {
                List<KeyValuePair<string, string>> list;
                if (!_leftByDest.TryGetValue(dest, out list) || list.Count == 0) return;
                temps = new List<KeyValuePair<string, string>>(list);
            }
            foreach (KeyValuePair<string, string> temp in temps)
            {
                if (temp.Value == null) continue;
                try
                {
                    if (same.DeleteIfSame(temp.Key, temp.Value, -1)) OnTemp(temp.Key, false);
                }
                catch (Exception) { }   // a cópia segue; a sobra continua avisada
            }
        }

        // Mover entre volumes: apaga a origem só se ela ainda é o arquivo que foi lido (a mesma identidade, com o tamanho
        // copiado). Um arquivo posto no lugar dela depois da cópia fica. Sem identidade (o local não a informa, ou não
        // sabe apagar conferindo), a origem também fica: apagar pelo caminho poderia levar um substituto. O mover vira
        // então uma cópia com erro, e quem decide o que fazer com a origem é o dono.
        void DeleteSource(string path, string id, long size)
        {
            var same = _spec.Source as IIdentityDelete;
            if (same == null || id == null) throw new IOException(TextSourceUnconfirmed);
            if (!same.DeleteIfSame(path, id, size)) throw new IOException(TextSourceChanged);
        }

        // Excluir de vez: a pasta do item tem de continuar onde estava quando o trabalho a viu pela primeira vez. Guardado
        // por pasta, vale para todas as raízes dela e atravessa pausas e novas tentativas.
        string DeletePlaceFor(IIdentityDelete placed, string path)
        {
            string parent = PathUtil.Parent(path), place;
            lock (_deletePlaces)
                if (_deletePlaces.TryGetValue(parent, out place)) return place;
            place = placed.DeletePlace(parent);
            if (place == null) throw new IOException(TextPlaceUnknown);
            lock (_deletePlaces) _deletePlaces[parent] = place;
            return place;
        }

        // Chega com o nome antes de o temporário existir (id null) e de novo com a identidade depois de criado.
        void OnWriting(string finalPath, string tempPath, string id)
        {
            lock (_sync)
            {
                if (!_writing.Contains(finalPath)) _writing.Add(finalPath);
                _writingTemps[finalPath] = tempPath;
                _writingIds[finalPath] = id;
            }
        }

        // Depois de cada mudança de State, na thread que a causou e sem nenhum cadeado do trabalho preso.
        public event Action StateChanged;

        // "<1º item>[ +N] → <dois últimos trechos do destino>". Sem destino (excluir), só o lado esquerdo.
        // label: o lado esquerdo já pronto.
        static string MakeTitle(List<ScanRoot> roots, string destDir, string label)
        {
            int n = roots.Count;
            string left = n == 0 ? "" : PathUtil.Name(roots[0].SourcePath);
            if (n > 1) left += " +" + Format.Count(n - 1);
            if (!string.IsNullOrEmpty(label)) left = label;
            if (string.IsNullOrEmpty(destDir)) return left;
            string parent = PathUtil.Parent(destDir);
            string right = parent == "" ? destDir : PathUtil.Combine(PathUtil.Name(parent), PathUtil.Name(destDir));
            return left + " → " + right;
        }

        // ---- progresso ----
        // Chamado por um temporizador da interface: não toca em dispositivo e não espera a cópia.
        public JobProgress Snapshot()
        {
            var p = new JobProgress();
            long now, runMs, since = 0;
            lock (_sync)
            {
                now = _clock.ElapsedMilliseconds;
                p.State = _state;
                p.Warning = _waiting ? TextDeviceGone : _warning;
                p.Conflicts = _conflicts.Count;
                p.Errors = _errors.Count;
                p.Stopping = _state == JobState.Cancelled && _inPass;
                runMs = _runMs;
                if (_state == JobState.Running)
                {
                    runMs += now - _runSince;
                    since = _runSince;
                }
            }
            p.Counting = _counting;
            // O feito é lido antes do total: o total só cresce, então nunca aparece menor que o feito.
            p.FilesDone = Interlocked.Read(ref _filesDone);
            p.BytesDone = Interlocked.Read(ref _bytesDone);
            p.FilesTotal = Interlocked.Read(ref _rootsTotal);
            Scanner scanner = _scanner;
            if (scanner != null)
            {
                p.FilesTotal += scanner.FilesTotal;
                p.BytesTotal = scanner.BytesTotal;
            }
            if (p.BytesDone > p.BytesTotal) p.BytesDone = p.BytesTotal;   // arquivo que cresceu enquanto era copiado
            if (p.FilesDone > p.FilesTotal) p.FilesDone = p.FilesTotal;   // lido no instante em que uma passada nova zerou a conta
            p.Copied = Interlocked.Read(ref _copied);
            p.Identical = Volatile.Read(ref _identical);
            p.SkippedLinks = Volatile.Read(ref _skippedLinks);
            p.CurrentName = _currentName;
            p.ElapsedSeconds = runMs / 1000.0;
            p.Purged = Interlocked.Read(ref _purged);
            lock (_incomplete) p.Incomplete = _incomplete.Count == 0 ? null : new List<string>(_incomplete);
            lock (_sync) if (_tempsLeft.Count > 0) p.TempsLeft = new List<string>(_tempsLeft);
            p.SpeedNow = _speed.PerSecond(now, since);
            p.SpeedAvg = runMs > 0 ? Interlocked.Read(ref _transferred) * 1000.0 / runMs : 0;
            p.EtaSeconds = p.Counting || p.SpeedNow <= 0 ? -1 : (p.BytesTotal - p.BytesDone) / p.SpeedNow;
            return p;
        }

        // ---- controle ----
        // Antes do primeiro Run também vale: o trabalho fica Paused e Run espera o Resume sem tocar em nada.
        public void Pause()
        {
            Change(delegate
            {
                if (_cancelled || (_done && !_inPass)) return;   // terminado ou cancelado: nada a pausar
                _paused = true;
                _gate.Pause();
            });
        }

        public void Resume()
        {
            Change(delegate
            {
                _paused = false;
                _warning = null;
                _gate.Resume();
            });
        }

        // O arquivo em andamento para no próximo bloco e apaga o seu temporário; o que já terminou fica.
        public void Cancel()
        {
            bool cancel = false;
            Change(delegate
            {
                if (_cancelled || (_done && !_inPass)) return;   // terminado: não há o que cancelar, e as pendências continuam valendo
                _cancelled = true;
                cancel = true;
                if (!_inPass) PutBackUnrun();
            });
            if (cancel) _cancel.Cancel();
        }

        // ---- o que ficou para o fim ----
        // Resolve, RetryErrors e DismissErrors valem sempre que não há passada rodando, também depois de outro Resolve ou
        // RetryErrors que ainda não rodou: as decisões se somam e a próxima passada faz tudo de uma vez. Não tocam em
        // dispositivo: o que recolocam é feito no próximo Run(), com os arquivos como estiverem então.

        // Um conflito decidido: a escolha e o conflito como foi encontrado (o existente de então).
        sealed class Decided
        {
            public Conflict Conflict;
            public ConflictChoice Choice;
        }

        static string DecidedKey(string sourcePath, string destPath)
        {
            return sourcePath + "|" + destPath;
        }

        // Cada item que ainda está em PendingConflicts, ou já decidido e ainda não feito, fica com a escolha para a próxima
        // passada. Decidido de novo, vale a escolha nova.
        public void Resolve(IList<Conflict> items, ConflictChoice choice)
        {
            if (items == null) throw new ArgumentNullException("items");
            var asked = new List<Conflict>(items);
            Change(delegate
            {
                CheckBetweenPasses();
                if (_cancelled) return;
                bool any = false;
                foreach (Conflict c in asked)
                {
                    if (c == null) continue;
                    string key = DecidedKey(c.Source.Path, c.DestPath);
                    Decided was;
                    bool decided = _decided.TryGetValue(key, out was) && ReferenceEquals(was.Conflict, c);
                    if (!decided && !_conflicts.Remove(c)) continue;
                    _decided[key] = new Decided { Conflict = c, Choice = choice };
                    any = true;
                }
                if (any) _done = false;
            });
        }

        // Cada erro pendente sai da lista e volta como trabalho. O erro interno da passada não tem item: sai e não volta.
        public void RetryErrors()
        {
            Change(delegate
            {
                CheckBetweenPasses();
                if (_cancelled) return;
                bool back = false;
                var kept = new List<ItemError>();
                var added = new List<ScanRoot>();
                foreach (ItemError err in _errors)
                {
                    if (err.Source == null) continue;
                    switch (err.Retry)
                    {
                        case ErrorRetry.Notice:
                            kept.Add(err);
                            continue;
                        case ErrorRetry.SourceLeft:
                            _sourcesLeft.Add(err);
                            break;
                        case ErrorRetry.EmptyDir:
                            _dirsLeft.Add(err);
                            break;
                        default:
                            added.Add(new ScanRoot { SourcePath = err.Source.Path, DestPath = err.DestPath, FileOnly = err.FileOnly, Top = err.Top, Retried = err });
                            break;
                    }
                    back = true;
                }
                _errors.Clear();
                _errors.AddRange(kept);
                TakeInFolders(added);
                if (back) _done = false;
            });
        }

        // O resultado de uma repetição como administrador (ver Elevated.cs): cada erro refeito com sucesso sai da lista, e
        // o que a cópia elevada fez no disco entra no diário deste trabalho, para o desfazer. O que não deu fica na lista
        // com o motivo novo. picked e outcomes andam juntos, na mesma ordem. Um erro que já saiu da lista (decidido de
        // outro jeito no meio do caminho) só deixa as entradas do diário.
        public void SettleElevated(IList<ItemError> picked, IList<ElevatedOutcome> outcomes)
        {
            if (picked == null) throw new ArgumentNullException("picked");
            if (outcomes == null) throw new ArgumentNullException("outcomes");
            if (picked.Count != outcomes.Count) throw new ArgumentException("Um resultado por erro.", "outcomes");
            lock (_sync)
            {
                CheckBetweenPasses();
                for (int i = 0; i < picked.Count; i++)
                {
                    ItemError err = picked[i];
                    ElevatedOutcome o = outcomes[i];
                    foreach (JournalEntry e in o.Journal) _journal.Add(e);
                    if (!_errors.Contains(err)) continue;
                    if (o.Ok)
                    {
                        _errors.Remove(err);
                        // a origem saiu: a cópia que já estava no destino passa a ser um mover, como na passada
                        if (err.Retry == ErrorRetry.SourceLeft && err.Copy != null) _journal.Rewrite(err.Copy, JournalKind.Moved, err.Source.Path);
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(o.Message)) err.Message = o.Message;
                        err.AccessDenied = o.AccessDenied;
                    }
                }
            }
        }

        public void DismissErrors()
        {
            lock (_sync)
            {
                CheckBetweenPasses();
                _errors.Clear();
            }
        }

        // Sob _sync.
        void CheckBetweenPasses()
        {
            if (_inPass) throw new InvalidOperationException("O trabalho está numa passada.");
        }

        // Sob _sync. Uma pasta recolocada é percorrida de novo inteira, e o que está dentro dela aparece de novo: os erros
        // recolocados e os conflitos de dentro dela, e a mesma raiz recolocada duas vezes, saem das listas e ficam guardados
        // com ela, para voltar se ela não chegar a rodar. As decisões ficam e valem quando o item for encontrado.
        void TakeInFolders(List<ScanRoot> added)
        {
            var all = new List<ScanRoot>();
            foreach (ScanRoot root in _work)
                if (root.Retried != null) all.Add(root);
            all.AddRange(added);
            var gone = new HashSet<ScanRoot>();
            for (int i = 0; i < all.Count; i++)
            {
                ScanRoot root = all[i];
                if (gone.Contains(root)) continue;
                ScanRoot holder = OuterFolder(all, gone, root.SourcePath);
                if (holder == null)
                    for (int j = 0; j < i && holder == null; j++)
                        if (!gone.Contains(all[j]) && SamePath(all[j].SourcePath, root.SourcePath)) holder = all[j];
                if (holder == null || holder == root) continue;
                holder.TakeIn(root);
                gone.Add(root);
            }
            _work.RemoveAll(root => gone.Contains(root));
            foreach (ScanRoot root in added)
                if (!gone.Contains(root)) _work.Add(root);
            _conflicts.RemoveAll(delegate(Conflict c)
            {
                ScanRoot holder = OuterFolder(all, gone, c.Source.Path);
                if (holder == null) return false;
                holder.TakeIn(c);
                return true;
            });
        }

        // A pasta recolocada mais de fora que contém path (sem ser ele).
        static ScanRoot OuterFolder(List<ScanRoot> roots, HashSet<ScanRoot> gone, string path)
        {
            ScanRoot outer = null;
            foreach (ScanRoot root in roots)
            {
                if (gone.Contains(root) || !root.Retried.Source.IsDir) continue;
                if (!PathUtil.IsSameOrInside(path, root.SourcePath) || SamePath(path, root.SourcePath)) continue;
                if (outer == null || root.SourcePath.Length < outer.SourcePath.Length) outer = root;
            }
            return outer;
        }

        // Dentro de alguma das pastas, sem ser ela.
        static bool InsideAny(string path, List<string> folders)
        {
            foreach (string folder in folders)
                if (PathUtil.IsSameOrInside(path, folder) && !SamePath(path, folder)) return true;
            return false;
        }

        // Sob _sync. Cancelado entre passadas: o que foi recolocado e não rodou volta para as listas como estava.
        void PutBackUnrun()
        {
            foreach (Decided d in _decided.Values) _conflicts.Add(d.Conflict);
            _decided.Clear();
            foreach (ScanRoot root in _work)
                if (root.Retried != null) PutBack(root, null);
            _work.RemoveAll(root => root.Retried != null);
            _errors.AddRange(_sourcesLeft);
            _sourcesLeft.Clear();
            _errors.AddRange(_dirsLeft);
            _dirsLeft.Clear();
        }

        // Sob _sync. O erro recolocado da raiz e o que ela guardou de dentro dela voltam para as listas, cada um uma vez. O
        // que a passada já encontrou de novo (a pasta foi percorrida em parte) já está na lista e não volta repetido.
        void PutBack(ScanRoot root, HashSet<ItemError> back)
        {
            PutBack(root.Retried, back);
            if (root.TakenErrors != null)
                foreach (ItemError err in root.TakenErrors) PutBack(err, back);
            if (root.TakenConflicts != null)
                foreach (Conflict c in root.TakenConflicts)
                    if (!_conflicts.Exists(x => SamePath(x.Source.Path, c.Source.Path) && SamePath(x.DestPath, c.DestPath))) _conflicts.Add(c);
        }

        void PutBack(ItemError err, HashSet<ItemError> back)
        {
            if (back != null && !back.Add(err)) return;
            if (_errors.Exists(x => x.Source != null && x.Retry == err.Retry && SamePath(x.Source.Path, err.Source.Path))) return;
            _errors.Add(err);
        }

        // Sob _sync. Passada cancelada ou interrompida por uma falha interna: o que ela recebeu e não chegou a tratar volta
        // para as listas como estava.
        void PutBackUntreated(List<ScanRoot> roots, List<ItemError> sourcesLeft, List<ItemError> dirsLeft)
        {
            foreach (KeyValuePair<string, Decided> d in _passDecided)
                if (!_settled.Contains(d.Key)) _conflicts.Add(d.Value.Conflict);
            var back = new HashSet<ItemError>();
            foreach (ScanRoot root in roots)
                if (root.Retried != null && !RootSettled(root.SourcePath)) PutBack(root, back);
            foreach (ItemError err in sourcesLeft)
                if (!_settledErrors.Contains(err) && back.Add(err)) _errors.Add(err);
            foreach (ItemError err in dirsLeft)
                if (!_settledErrors.Contains(err) && back.Add(err)) _errors.Add(err);
        }

        // Sob _sync. A raiz, ou outra que a contém e a levou junto (repetida ou dentro dela), foi tratada.
        bool RootSettled(string sourcePath)
        {
            for (string p = sourcePath; p != ""; p = PathUtil.Parent(p))
                if (_settledRoots.Contains(RootKey(p))) return true;
            return false;
        }

        static string RootKey(string sourcePath)
        {
            return sourcePath.TrimEnd('\\');
        }

        // A raiz foi tratada (percorrida, copiada, renomeada, excluída ou com erro).
        void SettleRoot(string sourcePath)
        {
            lock (_sync)
                if (_settledRoots != null) _settledRoots.Add(RootKey(sourcePath));
        }

        // O item decidido foi tratado (copiado, pulado, de novo em conflito ou com erro).
        void Settle(string sourcePath, string destPath)
        {
            lock (_sync)
                if (_settled != null) _settled.Add(DecidedKey(sourcePath, destPath));
        }

        void Settle(ItemError err)
        {
            lock (_sync)
                if (_settledErrors != null) _settledErrors.Add(err);
        }

        // Muda os fatos de que o estado depende e, se o estado mudou, avisa StateChanged depois de soltar o cadeado.
        void Change(Action change)
        {
            bool changed;
            lock (_sync)
            {
                change();
                JobState now = CurrentState();
                changed = now != _state;
                if (changed)
                {
                    long t = _clock.ElapsedMilliseconds;
                    if (_state == JobState.Running) _runMs += t - _runSince;
                    if (now == JobState.Running) _runSince = t;
                    // Saindo de Running ou voltando: a janela da velocidade recomeça vazia. Ao voltar também, porque o
                    // bloco que estava a caminho na hora da pausa ainda é somado depois dela.
                    if (_state == JobState.Running || now == JobState.Running) _speed.Clear();
                    _state = now;
                }
            }
            if (changed) RaiseStateChanged();
        }

        JobState CurrentState()
        {
            if (_cancelled) return JobState.Cancelled;
            if (!_inPass) return _done ? JobState.Finished : _paused ? JobState.Paused : JobState.Queued;
            if (_paused) return JobState.Paused;
            return _waiting ? JobState.WaitingDevice : JobState.Running;
        }

        void RaiseStateChanged()
        {
            Action handlers = StateChanged;
            if (handlers == null) return;
            foreach (Action handler in handlers.GetInvocationList())
            {
                // Quem escuta é a fila e a interface. Uma falha delas não pode interromper uma cópia nem fazer Run() lançar.
                try { handler(); }
                catch (Exception) { }
            }
        }

        // O próprio trabalho pausa e diz por quê; quem usa decide continuar com Resume.
        void PauseItself(string warning)
        {
            Change(delegate
            {
                if (_cancelled) return;
                _paused = true;
                _warning = warning;
                _gate.Pause();
            });
        }

        void Checkpoint()
        {
            _gate.Wait(_ct);
            _ct.ThrowIfCancellationRequested();
        }

        // ---- a passada ----
        // Bloqueia até não haver mais trabalho. Nunca lança: uma exceção inesperada encerra a passada como erro interno.
        public void Run()
        {
            // Fora de _sync: espera um desfazer deste diário terminar. Enquanto a passada escreve, o desfazer não o lê.
            _journal.BeginPass();
            bool passEnded = false;
            try { RunPass(ref passEnded); }
            finally { if (!passEnded) _journal.EndPass(); }
        }

        void RunPass(ref bool passEnded)
        {
            List<ScanRoot> roots = null;
            List<ItemError> sourcesLeft = null, dirsLeft = null;
            Change(delegate
            {
                if (_cancelled || _inPass || _done) return;
                // Os decididos vão como raízes, antes dos recolocados; o que está dentro de uma pasta recolocada vai com
                // ela, e a decisão vale quando o item for encontrado lá.
                var folders = new List<string>();
                foreach (ScanRoot root in _work)
                    if (root.Retried != null && root.Retried.Source.IsDir) folders.Add(root.SourcePath);
                roots = new List<ScanRoot>();
                foreach (Decided d in _decided.Values)
                    if (!InsideAny(d.Conflict.Source.Path, folders))
                        roots.Add(new ScanRoot { SourcePath = d.Conflict.Source.Path, DestPath = d.Conflict.DestPath, FileOnly = true, Top = d.Conflict.Top });
                roots.AddRange(_work);
                _work = new List<ScanRoot>();
                _passDecided = new Dictionary<string, Decided>(_decided, StringComparer.OrdinalIgnoreCase);
                _decided.Clear();
                _settled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _settledErrors = new HashSet<ItemError>();
                _settledRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                sourcesLeft = _sourcesLeft;
                _sourcesLeft = new List<ItemError>();
                dirsLeft = _dirsLeft;
                _dirsLeft = new List<ItemError>();
                _inPass = true;
                _counting = true;
                // Cada passada tem o seu progresso: conta só o que recebeu. Copied, Identical, SkippedLinks e o tempo
                // somam a vida toda do trabalho.
                _scanner = null;
                Interlocked.Exchange(ref _filesDone, 0);
                Interlocked.Exchange(ref _bytesDone, 0);
                Interlocked.Exchange(ref _rootsTotal, 0);
                _diskFull = false;
            });
            if (roots == null) return;

            _threadFailure = null;
            // Numa variável local: um Run() começado logo depois do aviso de Finished cria a sua, e esta não pode descartá-la.
            CancellationTokenSource pass = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
            _pass = pass;
            _ct = pass.Token;
            Exception failure = null;
            try { Pass(roots, sourcesLeft, dirsLeft); }
            catch (Exception ex) { failure = ex; }
            // Nenhuma thread da passada continua rodando: o local que guardava algo aberto (um ZIP) fecha agora.
            EndPassOn(_spec.Source);
            if (!SameLocation) EndPassOn(_spec.Dest);
            // A falha de uma thread de cópia cancela a passada; a causa é ela, não o cancelamento que as outras viram.
            if (_threadFailure != null) failure = _threadFailure;
            else if (failure is OperationCanceledException && _cancel.IsCancellationRequested) failure = null;
            if (failure != null) AddError(null, null, TextInternal + failure.Message, false);

            _currentName = null;
            _counting = false;
            // Nada mais entra no diário: quem ouve o Finished abaixo já pode lê-lo.
            passEnded = true;
            _journal.EndPass();
            Change(delegate
            {
                if (_cancelled || failure != null) PutBackUntreated(roots, sourcesLeft, dirsLeft);
                _passDecided = null;
                _settled = null;
                _settledErrors = null;
                _settledRoots = null;
                _inPass = false;
                _done = true;
                _waiting = false;
                // Passada terminada não está pausada: uma pausa pode chegar quando já não há mais nada a segurar.
                _paused = false;
                _warning = null;
                _gate.Resume();
            });
            pass.Dispose();
        }

        void Pass(List<ScanRoot> roots, List<ItemError> sourcesLeft, List<ItemError> dirsLeft)
        {
            _aboveDest.Clear();
            if (_spec.ZipName != null)
            {
                ZipPass(roots);
                return;
            }
            if (_spec.Kind == JobKind.Copy)
            {
                CopyPass(roots);
                return;
            }
            _counting = false;   // renomear e excluir não contam nada; a contagem só começa se algo for pela cópia
            Checkpoint();        // pausado antes de começar: espera aqui, sem tocar em nenhum dispositivo
            if (_spec.Kind == JobKind.Delete)
            {
                Delete(roots);
                return;
            }
            _mergedDirs.Clear();
            _mergeWaiting.Clear();
            Interlocked.Add(ref _rootsTotal, dirsLeft.Count);
            roots.AddRange(RemoveSources(sourcesLeft));
            List<ScanRoot> toCopy = MoveByRename(_spec.Pairs != null ? roots : WithoutRepeats(roots));
            if (toCopy.Count > 0)
            {
                _counting = true;
                CopyPass(toCopy);
                // As pastas mescladas que esperavam um filho ir pela cópia.
                foreach (KeyValuePair<string, string> dir in _mergedDirs) RemoveIfEmpty(dir.Key, dir.Value);
                foreach (ScanRoot root in _mergeWaiting) SettleRoot(root.SourcePath);
            }
            RemoveHeldDirs(roots, sourcesLeft, dirsLeft);
            Interlocked.Add(ref _filesDone, dirsLeft.Count);
        }

        static void EndPassOn(ILocation loc)
        {
            var ends = loc as IPassEnd;
            if (ends == null) return;
            try { ends.PassEnded(); }
            catch (Exception) { }
        }

        // ---- compactar ----
        // As origens viram um arquivo ZIP em DestDir ("nome (2).zip" se o nome já existe). O ZIP é gravado pelo gravador
        // do destino, num temporário que só ganha o nome final depois de completo e descarregado no disco: cancelado, ou
        // interrompido por uma falha no meio de um arquivo, não fica nada. O item que nem pôde ser aberto (em uso, sem
        // permissão) fica de fora como erro e o ZIP sai com o resto. Os erros daqui são avisos: repetir não os refaz.
        void ZipPass(List<ScanRoot> roots)
        {
            Checkpoint();   // pausado antes de começar: espera aqui, sem tocar em nenhum dispositivo
            List<ScanRoot> toScan = WithoutRepeats(roots);
            if (toScan.Count == 0) return;
            string zipPath = PathUtil.Combine(_spec.DestDir, _spec.ZipName);
            IWriter writer = null;
            BlockWriteStream output = null;
            ZipArchive archive = null;
            Scanner scanner = null;
            bool committed = false;
            try
            {
                Exception failure = Attempt(toScan[0].SourcePath, zipPath, delegate
                {
                    _ensuredDir = null;
                    EnsureDir(_spec.DestDir);
                    zipPath = FreeName(PathUtil.Combine(_spec.DestDir, _spec.ZipName));
                    writer = OpenZipWriter(zipPath);
                });
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
                output = new BlockWriteStream(writer);
                archive = new ZipArchive(output, ZipArchiveMode.Create, true);
                scanner = new Scanner(_spec.Source, toScan, _gate, _ct, Attempt, delegate { _counting = false; });
                _scanner = scanner;
                scanner.Start();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var buffer = new byte[Tuning.ZipCopyBuffer];
                int entries = 0;
                ScanEntry e;
                while (scanner.TryTake(out e))
                {
                    Checkpoint();
                    if (ZipOne(archive, output, e, zipPath, writer.TempPath, names, buffer)) entries++;
                }
                if (scanner.Failure != null) ExceptionDispatchInfo.Capture(scanner.Failure).Throw();
                _ct.ThrowIfCancellationRequested();   // a fila também acaba quando a passada é cancelada
                _currentName = _spec.ZipName;
                if (entries == 0) throw new IOException(ZipRules.TextNothingToZip);
                ZipArchive closing = archive;
                archive = null;
                closing.Dispose();   // grava o índice do ZIP
                output.Finish();
                writer.Close(true);
                // Último ponto em que cancelar ainda não deixa nada: daqui em diante o ZIP ganha o nome.
                _ct.ThrowIfCancellationRequested();
                DateTime now = DateTime.UtcNow;
                writer.Commit(new Item { Name = PathUtil.Name(zipPath), Path = zipPath, ModifiedUtc = now, CreatedUtc = now }, false);
                committed = true;
                OnTemp(writer.TempPath, false);
                var made = new JournalEntry { Kind = JournalKind.Created, Path = zipPath, Size = output.Written, ModifiedUtc = now };
                // O desfazer compara com esta mesma consulta (o destino pode arredondar a data).
                try
                {
                    Item there = _spec.Dest.Stat(zipPath);
                    if (there != null)
                    {
                        made.Size = there.Size;
                        made.ModifiedUtc = there.ModifiedUtc;
                    }
                }
                catch (Exception) { }
                _journal.Add(made);
            }
            catch (Exception ex)
            {
                if (ex is OperationCanceledException && _ct.IsCancellationRequested) throw;
                string why = IsDiskFull(ex) ? TextDiskFull : ex.Message;
                AddError(new Item { Name = PathUtil.Name(zipPath), Path = zipPath }, zipPath,
                    why == ZipRules.TextNothingToZip ? why : ZipRules.TextZipNotMade + why, false, null, false, ErrorRetry.Notice);
            }
            finally
            {
                if (!committed)
                {
                    // Sem ZIP: a contagem para, o que o compactador ainda quiser gravar é descartado e o temporário sai.
                    _pass.Cancel();
                    if (output != null) output.Dead = true;
                    if (archive != null)
                        try { archive.Dispose(); }
                        catch (Exception) { }
                    if (writer != null)
                    {
                        bool left = false;
                        try { writer.Abort(); }
                        catch (Exception) { left = true; }
                        OnTemp(writer.TempPath, left);
                    }
                }
                if (output != null) output.Dispose();
                if (writer != null) writer.Dispose();
                lock (_sync)
                {
                    _writing.Remove(zipPath);
                    _writingTemps.Remove(zipPath);
                    _writingIds.Remove(zipPath);
                }
                if (scanner != null) scanner.Close();
            }
        }

        IWriter OpenZipWriter(string zipPath)
        {
            // O tamanho final não é conhecido; pede o gravador dos arquivos grandes (sem o cache do Windows).
            IWriter w;
            var announcer = _spec.Dest as ITempAnnouncer;
            if (announcer != null) w = announcer.OpenWrite(zipPath, Tuning.LargeFile, delegate(string temp) { OnWriting(zipPath, temp, null); });
            else w = _spec.Dest.OpenWrite(zipPath, Tuning.LargeFile);
            var made = w as IIdentified;
            OnWriting(zipPath, w.TempPath, made == null ? null : made.Id);
            return w;
        }

        // Um item entregue pelo Scanner vai para o ZIP. Devolve true quando entrou. O nome dentro do ZIP fica em
        // e.DestPath: o da raiz é o nome dela, e o de cada item de dentro, o da pasta dele mais "/" e o nome.
        // Uma falha depois de o arquivo começar a ser gravado no ZIP sobe: o ZIP não pode ficar com um arquivo pela metade.
        bool ZipOne(ZipArchive archive, BlockWriteStream output, ScanEntry e, string zipPath, string tempPath, HashSet<string> names, byte[] buffer)
        {
            Item source = e.Source;
            if (e.Error != null)
            {
                // a raiz que não pôde ser consultada, ou a pasta que não pôde ser listada até o fim
                AddError(source, zipPath, ZipRules.TextNotInZip + e.Error.Message, false, null, false, ErrorRetry.Notice);
                return false;
            }
            if ((source.Flags & ItemFlags.DirLink) != 0)
            {
                Interlocked.Increment(ref _skippedLinks);
                return false;
            }
            string name;
            if (e.Parent != null) name = e.Parent.DestPath + "/" + source.Name;
            else
            {
                // duas raízes com o mesmo nome (de pastas diferentes) não viram a mesma entrada
                name = PathUtil.KeepBothName(DestName(source.Path), delegate(string n) { return names.Contains(n); });
                names.Add(name);
            }
            e.DestPath = name;
            if (source.IsDir)
            {
                // a pasta entra mesmo vazia; o conteúdo vem nas entradas seguintes
                ZipArchiveEntry dir = archive.CreateEntry(name + "/");
                dir.LastWriteTime = ZipRules.EntryTime(source.ModifiedUtc);
                return true;
            }

            // O ZIP sendo gravado dentro de uma das pastas que ele mesmo guarda não entra nele.
            if (SameLocation && tempPath != null && SamePath(source.Path, tempPath))
            {
                FileDone(e);
                return false;
            }
            _currentName = source.Name;
            IReader reader = null;
            Exception failure = Attempt(source.Path, zipPath, delegate { reader = _spec.Source.OpenRead(source.Path, source.Size, false, false); });
            if (failure != null)
            {
                FileDone(e);
                AddError(source, zipPath, ZipRules.TextNotInZip + failure.Message, false, null, false, ErrorRetry.Notice);
                return false;
            }
            long counted = 0;
            Stream entry = null;
            Block b = null;
            // O cancelamento chega também a uma leitura presa no dispositivo.
            CancellationTokenRegistration stop = _ct.Register(delegate
            {
                try { reader.Cancel(); }
                catch (Exception) { }
            });
            try
            {
                ZipArchiveEntry file = archive.CreateEntry(name, CompressionLevel.Optimal);
                file.LastWriteTime = ZipRules.EntryTime(source.ModifiedUtc);
                entry = file.Open();
                b = BlockPool.Rent();
                for (;;)
                {
                    Checkpoint();
                    int n = reader.Read(b);
                    if (n <= 0) break;
                    for (int at = 0; at < n; )
                    {
                        int len = Math.Min(buffer.Length, n - at);
                        Marshal.Copy(b.Ptr + at, buffer, 0, len);
                        entry.Write(buffer, 0, len);
                        at += len;
                    }
                    counted += n;
                    Interlocked.Add(ref _bytesDone, n);
                    Interlocked.Add(ref _transferred, n);
                    _speed.Add(n, _clock.ElapsedMilliseconds);
                }
                Stream done = entry;
                entry = null;
                done.Dispose();   // grava o tamanho e o CRC do arquivo
            }
            catch (Exception ex)
            {
                output.Dead = true;
                if (ex is OperationCanceledException || IsDiskFull(ex)) throw;
                throw new IOException("\"" + source.Name + "\": " + ex.Message, ex);
            }
            finally
            {
                stop.Dispose();
                if (b != null) BlockPool.Return(b);
                if (entry != null)
                    try { entry.Dispose(); }
                    catch (Exception) { }
                reader.Dispose();
            }
            Interlocked.Add(ref _bytesDone, source.Size - counted);
            Interlocked.Increment(ref _filesDone);
            e.Done = true;
            Interlocked.Increment(ref _copied);
            return true;
        }

        static string TopOf(ScanRoot root)
        {
            return root.Top ?? root.SourcePath;
        }

        // Mover, numa passada de itens recolocados: as pastas da origem que eles seguravam (as que estão acima de cada um,
        // até a raiz do trabalho de onde ele veio) e as que antes não puderam sair. Saem as que esvaziaram, a mais funda
        // primeiro, pela mesma remoção que só tira pasta vazia.
        void RemoveHeldDirs(List<ScanRoot> roots, List<ItemError> sourcesLeft, List<ItemError> dirsLeft)
        {
            var dirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // pasta → raiz de onde veio
            foreach (ScanRoot root in roots)
                if (root.Top != null) AddAbove(dirs, root.SourcePath, root.Top);
            foreach (ItemError err in sourcesLeft) AddAbove(dirs, err.Source.Path, err.Top);
            foreach (ItemError err in dirsLeft)
            {
                dirs[err.Source.Path] = err.Top;
                AddAbove(dirs, err.Source.Path, err.Top);
            }
            var order = new List<string>(dirs.Keys);
            order.Sort((a, b) => b.Length.CompareTo(a.Length));   // a pasta de dentro tem o caminho mais longo
            var asked = new Dictionary<string, ItemError>(StringComparer.OrdinalIgnoreCase);
            foreach (ItemError err in dirsLeft) asked[err.Source.Path] = err;
            foreach (string dir in order)
            {
                Checkpoint();
                RemoveIfEmpty(dir, dirs[dir]);
                ItemError err;
                if (asked.TryGetValue(dir, out err)) Settle(err);
            }
        }

        // As pastas acima de path que ficam dentro de top. A raiz de uma unidade nunca sai.
        static void AddAbove(Dictionary<string, string> dirs, string path, string top)
        {
            if (top == null) return;
            for (string p = PathUtil.Parent(path); p != "" && PathUtil.Parent(p) != "" && PathUtil.IsSameOrInside(p, top); p = PathUtil.Parent(p))
                dirs[p] = top;
        }

        // Mover: a cópia ficou completa no destino e só a origem não saiu. Ela é apagada agora se ainda é o arquivo que foi
        // copiado e a cópia ainda está lá como foi gravada; então a entrada da cópia no diário passa a dizer Moved. Se algum
        // dos dois mudou, o item volta a ser movido do começo, pelas regras da primeira passada (devolvido aqui).
        List<ScanRoot> RemoveSources(List<ItemError> left)
        {
            var again = new List<ScanRoot>();
            Interlocked.Add(ref _rootsTotal, left.Count);
            foreach (ItemError err in left)
            {
                Checkpoint();
                Item was = err.Source;
                JournalEntry copy = err.Copy;
                _currentName = was.Name;
                bool gone = false, removed = false;
                Exception failure = Attempt(was.Path, copy.Path, delegate
                {
                    Item now = _spec.Source.Stat(was.Path);
                    gone = now == null;
                    if (gone) return;
                    Item there = _spec.Dest.Stat(copy.Path);
                    bool same = !now.IsDir && now.Size == was.Size && now.ModifiedUtc == was.ModifiedUtc
                        && there != null && !there.IsDir && there.Size == copy.Size && there.ModifiedUtc == copy.ModifiedUtc;
                    if (!same) return;
                    string id;
                    lock (_sync) _sourceIds.TryGetValue(was.Path, out id);
                    DeleteSource(was.Path, id, was.Size);
                    lock (_sync) _sourceIds.Remove(was.Path);
                    removed = true;
                });
                if (failure != null)
                    AddError(was, err.DestPath, TextSourceLeft + failure.Message, IsAccessDenied(failure), err.Top, err.FileOnly, ErrorRetry.SourceLeft, copy);
                else if (gone) AddError(was, err.DestPath, Scanner.GoneMessage, false, err.Top, err.FileOnly);
                else if (removed) _journal.Rewrite(copy, JournalKind.Moved, was.Path);
                else
                {
                    // Com o mesmo erro: se a passada parar antes de chegar a ela, ele volta para a lista.
                    again.Add(new ScanRoot { SourcePath = was.Path, DestPath = err.DestPath, FileOnly = err.FileOnly, Top = err.Top, Retried = err });
                    Interlocked.Decrement(ref _rootsTotal);   // passa a ser contado por quem o tratar
                    Settle(err);
                    continue;
                }
                Settle(err);
                Interlocked.Increment(ref _filesDone);
            }
            _currentName = null;
            return again;
        }

        // Copia as raízes; num trabalho de mover, apaga a origem de cada arquivo copiado e, no fim, as pastas que esvaziaram.
        void CopyPass(List<ScanRoot> roots)
        {
            Scanner scanner = null;
            bool move = _spec.Kind == JobKind.Move;
            try
            {
                Checkpoint();   // pausado antes de começar: espera aqui, sem tocar em nenhum dispositivo
                _movedDirs.Clear();
                var toScan = new List<ScanRoot>();
                foreach (ScanRoot root in roots)
                {
                    // Percorrer esta raiz copiaria para dentro dela o que acabou de ser copiado, sem fim.
                    // Pelo texto aqui; pela identidade, só nas pastas, quando o Scanner as encontra (RejectRoot abaixo).
                    if (DestInsideByText(root))
                    {
                        AddError(root.Placeholder(), root.DestPath, TextInside, false, TopOf(root), root.FileOnly);
                        SettleRoot(root.SourcePath);
                    }
                    else toScan.Add(root);
                }
                if (toScan.Count == 0) return;

                // As origens de um trabalho ficam no mesmo dispositivo: a primeira raiz decide o modo de cópia.
                // Ler à frente depende só da origem: um SSD atende vários pedidos ao mesmo tempo; disco mecânico,
                // pendrive e celular recebem um por vez.
                _readAhead = _spec.Source.KindOf(toScan[0].SourcePath) == DeviceKind.Shared;
                _parallel = _readAhead && _spec.Dest.KindOf(toScan[0].DestPath) == DeviceKind.Shared;
                int atOnce = _parallel ? Tuning.SmallParallel : 1;
                _slots = new SemaphoreSlim(atOnce, atOnce);
                _ensuredDir = null;
                lock (_flight)
                {
                    _flight.Clear();
                    _taken = 0;
                    _rootOpen = new Dictionary<ScanRoot, int>();
                    _rootScanned = new HashSet<ScanRoot>();
                    _rootsFinished = move && _spec.Pairs == null ? new List<ScanRoot>() : null;
                }
                _spaceProbe = toScan[0].DestPath;
                _free = ReadFree(_spaceProbe);
                _freeKnown = _free >= 0;

                scanner = new Scanner(_spec.Source, toScan, _gate, _ct, Attempt, CountFinished);
                scanner.RejectRoot = delegate(ScanRoot root) { return DestSafetyProblem(root); };
                _scanner = scanner;
                scanner.Start();
                ScanEntry e;
                ScanRoot current = null;   // as entradas chegam raiz por raiz: a anterior já foi percorrida até o fim
                while (scanner.TryTake(out e))
                {
                    lock (_flight)
                    {
                        _flight.Add(e);
                        _taken++;
                    }
                    if (e.Root != current)
                    {
                        if (current != null) RootScanned(current);
                        current = e.Root;
                    }
                    RootTook(e.Root);
                    Checkpoint();
                    if (!Handle(e))
                    {
                        Landed(e);
                        RootDealt(e.Root);
                    }
                }
                if (scanner.Failure != null) ExceptionDispatchInfo.Capture(scanner.Failure).Throw();
                _ct.ThrowIfCancellationRequested();   // a fila também acaba quando a passada é cancelada
                if (current != null) RootScanned(current);
                if (move && _spec.Pairs == null)
                {
                    // Só com todos os arquivos tratados dá para saber que pastas esvaziaram. Uma thread de cópia que
                    // falhou cancelou a passada: nesse caso nada é removido.
                    FinishWorkers();
                    _ct.ThrowIfCancellationRequested();
                    for (int i = _movedDirs.Count - 1; i >= 0; i--) RemoveIfEmpty(_movedDirs[i].Key, _movedDirs[i].Value);   // a mais funda primeiro
                    List<ScanRoot> finished;
                    lock (_flight) finished = new List<ScanRoot>(_rootsFinished);
                    foreach (ScanRoot root in finished) SettleRoot(root.SourcePath);
                }
            }
            catch
            {
                _pass.Cancel();   // falha ou cancelamento: o que está em andamento para e apaga o seu temporário
                throw;
            }
            finally
            {
                // Qualquer que seja a saída, nenhuma thread da passada continua rodando depois daqui.
                FinishWorkers();
                if (scanner != null) scanner.Close();
                if (_slots != null)
                {
                    _slots.Dispose();
                    _slots = null;
                }
            }
        }

        // Uma raiz conta como tratada quando foi percorrida até o fim e todas as entradas dela foram tratadas. Cancelada ou
        // interrompida a passada antes disso, ela volta para a lista com o que levou (ver PutBackUntreated).
        void RootTook(ScanRoot root)
        {
            lock (_flight)
            {
                int n;
                _rootOpen.TryGetValue(root, out n);
                _rootOpen[root] = n + 1;
            }
        }

        void RootDealt(ScanRoot root)
        {
            bool finished;
            lock (_flight)
            {
                int n = _rootOpen[root] - 1;
                _rootOpen[root] = n;
                finished = n == 0 && _rootScanned.Contains(root);
            }
            if (finished) RootFinished(root);
        }

        void RootScanned(ScanRoot root)
        {
            bool finished;
            lock (_flight)
            {
                _rootScanned.Add(root);
                int n;
                _rootOpen.TryGetValue(root, out n);
                finished = n == 0;
            }
            if (finished) RootFinished(root);
        }

        void RootFinished(ScanRoot root)
        {
            lock (_flight)
                if (_rootsFinished != null)
                {
                    _rootsFinished.Add(root);
                    return;
                }
            SettleRoot(root.SourcePath);
        }

        void FinishWorkers()
        {
            if (_small == null) return;
            _small.CompleteAdding();
            foreach (Thread t in _workers) t.Join();
            _small.Dispose();
            _small = null;
            _workers = null;
        }

        bool SameLocation { get { return ReferenceEquals(_spec.Source, _spec.Dest); } }

        static bool SamePath(string a, string b)
        {
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // O destino da raiz fica dentro dela? Pelo texto dos caminhos e, para o destino alcançado por outro caminho (junção,
        // unidade criada com subst ou mapeada que aponta para dentro da origem), pela identidade: a da origem comparada com
        // a da pasta de destino e a de cada pasta acima dela. "Acima" pelo caminho pedido e também pelo caminho de verdade:
        // a raiz de uma unidade criada com subst não tem pasta acima, e a pasta para onde ela aponta tem.
        string DestSafetyProblem(ScanRoot root)
        {
            if (DestInsideByText(root)) return TextInside;
            if (root.FileOnly) return null;
            // "Não deu para confirmar" com um dispositivo fora do ar não é resposta: espera ele voltar e pergunta de
            // novo (a cópia não segue sem a conferência). Com os dois no ar, vale como recusa.
            string why = null;
            Exception failure = Attempt(root.SourcePath, PathUtil.Parent(root.DestPath), delegate
            {
                lock (_aboveDest) why = DestInsideByIdLocked(root);
                if (why == TextRelationUnknown) throw new IOException(TextRelationUnknown);
            });
            return failure != null ? TextRelationUnknown : why;
        }

        bool DestInsideByText(ScanRoot root)
        {
            return SameLocation && PathUtil.IsSameOrInside(root.DestPath, root.SourcePath) && !SamePath(root.DestPath, root.SourcePath);
        }

        // Só permite copiar uma pasta quando a identidade ou os caminhos finais provam que o destino fica fora dela.
        // Num lugar que não informa nem identidade nem caminho final, a pasta não é copiada (crescimento sem fim).
        // Na cópia só é chamado pelo Scanner, para as raízes que são pastas: milhares de arquivos selecionados não são
        // abertos um a um antes do primeiro byte.
        string DestInsideByIdLocked(ScanRoot root)
        {
            string destDir = PathUtil.Parent(root.DestPath);
            HashSet<string> above;
            bool complete = _aboveDest.TryGetValue(destDir, out above);
            if (!complete)
            {
                above = new HashSet<string>(StringComparer.Ordinal);
                // Uma resposta null pode ser só o dispositivo fora do ar naquele instante: com alguma, o conjunto vale para
                // esta raiz e não é guardado, e a próxima raiz pergunta de novo.
                complete = true;
                string asked = null, real = null;   // a primeira pasta do caminho que existe, e o caminho de verdade dela
                for (string p = destDir; p != ""; p = PathUtil.Parent(p))
                {
                    string id = _spec.Dest.FileId(p);   // null também para a pasta que ainda não existe
                    if (id == null)
                    {
                        complete = false;
                        continue;
                    }
                    above.Add(id);
                    if (asked == null)
                    {
                        asked = p;
                        real = _spec.Dest.RealPath(p);
                        if (real == null) complete = false;
                    }
                }
                if (real != null && !SamePath(real, asked))
                    for (string p = real; p != ""; p = PathUtil.Parent(p))
                    {
                        string id = _spec.Dest.FileId(p);
                        if (id != null) above.Add(id);
                        else complete = false;
                    }
                if (complete) _aboveDest[destDir] = above;
            }
            string source = _spec.Source.FileId(root.SourcePath);
            if (source != null && above.Contains(source)) return TextInside;
            if (complete && source != null) return null;
            // Provedores diferentes ainda podem apontar para o mesmo armazenamento: sem identidade, os caminhos de
            // verdade decidem também entre eles, e sem os dois não se presume que sejam independentes.

            // Sem identidade completa: os caminhos de verdade decidem. A pasta de destino pode ainda não existir; a
            // primeira que existe acima dela responde por ela (o que falta criar fica dentro dessa). Se nenhuma existe,
            // o destino não está dentro de uma origem que existe. Dispositivo que não responde agora segue adiante: o
            // percurso e a gravação esperam por ele ou dizem o que houve.
            string anchor = null;
            try
            {
                for (string p = destDir; p != "" && anchor == null; p = PathUtil.Parent(p))
                    if (_spec.Dest.Stat(p) != null) anchor = p;
            }
            catch (Exception) { return UnknownUnlessNotFolder(root); }
            // Nenhuma pasta acima do destino existe: com o dispositivo no ar, o destino não está dentro de nada que
            // exista. Com ele fora do ar não se sabe (quem chama espera e pergunta de novo).
            if (anchor == null) return _spec.Dest.IsOnline(destDir) ? null : UnknownUnlessNotFolder(root);
            string sourceReal = _spec.Source.RealPath(root.SourcePath);
            string destReal = _spec.Dest.RealPath(anchor);
            if (sourceReal != null && destReal != null)
                return PathUtil.IsSameOrInside(destReal, sourceReal) ? TextInside : null;
            return UnknownUnlessNotFolder(root);
        }

        // A verificação antecipada também passa por aqui antes do Scanner saber se a raiz é arquivo ou pasta. Só uma
        // pasta pode crescer recursivamente; se nem o tipo da origem puder ser lido, não se autoriza a operação.
        string UnknownUnlessNotFolder(ScanRoot root)
        {
            try
            {
                Item item = _spec.Source.Stat(root.SourcePath);
                return item != null && item.IsDir ? TextRelationUnknown : null;
            }
            catch (Exception) { return TextRelationUnknown; }
        }

        // As raízes sem as repetidas e sem as que estão dentro de outra raiz do mesmo trabalho: essas vão com ela.
        static List<ScanRoot> WithoutRepeats(List<ScanRoot> roots)
        {
            var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unique = new List<ScanRoot>();
            foreach (ScanRoot root in roots)
                if (asked.Add(root.SourcePath.TrimEnd('\\'))) unique.Add(root);
            var kept = new List<ScanRoot>();
            foreach (ScanRoot root in unique)
                if (!InsideAnother(root.SourcePath, asked)) kept.Add(root);
            return kept;
        }

        // O que existe em destPath é o próprio item de sourcePath, alcançado por outro caminho (unidade criada com subst,
        // unidade de rede mapeada, junção)? Consultado sempre que o destino existe, antes de qualquer regra e de qualquer
        // ação: substituir "o existente" seria tirar do lugar a própria origem. Identidade desconhecida não afirma nada.
        bool SameItem(string sourcePath, string destPath)
        {
            string source = _spec.Source.FileId(sourcePath);
            if (source == null) return false;
            return string.Equals(source, _spec.Dest.FileId(destPath), StringComparison.Ordinal);
        }

        // Um item por vez, na ordem em que o Scanner entregou. As pastas são criadas aqui mesmo, então toda pasta existe
        // antes de qualquer coisa ser copiada para dentro dela.
        // Devolve true quando o arquivo foi entregue a uma thread de cópia, que passa a responder por ele.
        bool Handle(ScanEntry e)
        {
            if (e.Error != null)
            {
                if (e.Parent == null) AddError(e.Source, e.Root.DestPath, e.Error.Message, IsAccessDenied(e.Error), TopOf(e.Root), e.Root.FileOnly);
                else if (!e.Parent.Failed) AddError(e.Parent.Source, e.Parent.DestPath, e.Error.Message, IsAccessDenied(e.Error), TopOf(e.Root), false);
                return false;
            }
            bool isFile = !e.Source.IsDir;
            if (e.Parent != null && e.Parent.Failed)
            {
                // Erro numa pasta acima: nada abaixo dela é copiado nem vira outro erro.
                e.Failed = true;
                if (isFile) FileDone(e);
                return false;
            }
            if ((e.Source.Flags & ItemFlags.DirLink) != 0)
            {
                Interlocked.Increment(ref _skippedLinks);
                return false;
            }
            if (e.Parent != null) e.DestPath = PathUtil.Combine(e.Parent.DestPath, e.Source.Name);
            else if (!PlaceRoot(e))
            {
                if (isFile) FileDone(e);
                return false;
            }

            if (!isFile)
            {
                MakeDir(e);
                return false;
            }
            _slots.Wait(_ct);
            if (_parallel && e.Source.Size < Tuning.SmallFile)
            {
                // A thread que pegar o arquivo devolve a vaga.
                StartWorker();
                _small.Add(e);
                return true;
            }
            // Arquivo de Tuning.SmallFile ou mais só é copiado aqui: nunca há dois deles em andamento.
            try { CopyOne(e); }
            finally { _slots.Release(); }
            return false;
        }

        void FileDone(ScanEntry e)
        {
            Interlocked.Add(ref _bytesDone, e.Source.Size);
            Interlocked.Increment(ref _filesDone);
            e.Done = true;
        }

        void Landed(ScanEntry e)
        {
            lock (_flight) _flight.Remove(e);
        }

        // Garante a pasta onde a raiz vai ficar e resolve a cópia para a própria pasta, em que o item ganha "nome (2)".
        bool PlaceRoot(ScanEntry e)
        {
            string dest = e.Root.DestPath;
            Exception failure = Attempt(e.Source.Path, dest, delegate
            {
                EnsureDir(PathUtil.Parent(e.Root.DestPath));
                if (SameLocation && SamePath(e.Root.DestPath, e.Source.Path)) dest = FreeName(e.Root.DestPath);
            });
            e.DestPath = dest;
            if (failure == null) return true;
            Fail(e, failure);
            return false;
        }

        // Cria a pasta e as que faltarem acima dela, anotando cada uma no diário.
        void EnsureDir(string dir)
        {
            if (dir == _ensuredDir) return;
            var missing = new List<string>();
            for (string p = dir; p != "" && _spec.Dest.Stat(p) == null; p = PathUtil.Parent(p)) missing.Add(p);
            for (int i = missing.Count - 1; i >= 0; i--)
            {
                _spec.Dest.CreateDir(missing[i]);
                _journal.Add(new JournalEntry { Kind = JournalKind.CreatedDir, Path = missing[i] });
            }
            _ensuredDir = dir;
        }

        // O caminho com o primeiro nome livre na mesma pasta: "nome (2).ext", "nome (3).ext", ...
        string FreeName(string path)
        {
            string dir = PathUtil.Parent(path);
            return PathUtil.Combine(dir, PathUtil.KeepBothName(PathUtil.Name(path), name => _spec.Dest.Stat(PathUtil.Combine(dir, name)) != null));
        }

        void MakeDir(ScanEntry e)
        {
            bool fileThere = false, itself = false;
            Exception failure = Attempt(e.Source.Path, e.DestPath, delegate
            {
                Item existing = _spec.Dest.Stat(e.DestPath);
                fileThere = existing != null && !existing.IsDir;
                // Mover uma pasta para ela mesma é erro da pasta, e cobre tudo o que há dentro. Na cópia a pasta segue,
                // e cada arquivo dela, que também é o próprio destino, é pulado como igual.
                itself = existing != null && _spec.Kind == JobKind.Move && SameItem(e.Source.Path, e.DestPath);
                if (existing != null) return;   // a pasta que já existe recebe o conteúdo (mescla)
                _spec.Dest.CreateDir(e.DestPath);
                _journal.Add(new JournalEntry { Kind = JournalKind.CreatedDir, Path = e.DestPath });
            });
            if (failure != null) Fail(e, failure);
            else if (itself) Fail(e, TextSameItem, false);
            else if (fileThere) Fail(e, TextFileInTheWay, false);
            // Só a pasta que tem lugar no destino pode sair da origem depois, se esvaziar. A raiz de uma unidade nunca sai.
            else if (_spec.Kind == JobKind.Move && PathUtil.Parent(e.Source.Path) != "")
                _movedDirs.Add(new KeyValuePair<string, string>(e.Source.Path, TopOf(e.Root)));
        }

        // ---- arquivos ----
        void StartWorker()
        {
            if (_small == null)
            {
                _small = new BlockingCollection<ScanEntry>();
                _workers = new List<Thread>();
            }
            if (_workers.Count == Tuning.SmallParallel) return;
            var t = new Thread(Work);
            t.IsBackground = true;
            t.Name = "pg-copia";
            _workers.Add(t);
            t.Start();
        }

        void Work()
        {
            foreach (ScanEntry e in _small.GetConsumingEnumerable())
            {
                try
                {
                    CopyOne(e);
                    RootDealt(e.Root);
                }
                catch (OperationCanceledException) { }   // passada cancelada: os que restam na fila saem pelo mesmo caminho
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref _threadFailure, ex, null);
                    _pass.Cancel();
                }
                finally
                {
                    Landed(e);
                    _slots.Release();
                }
            }
        }

        // Trata um arquivo do começo ao fim: copia, pula, separa como conflito ou registra o erro.
        void CopyOne(ScanEntry e)
        {
            Checkpoint();
            Item source = e.Source;
            _currentName = source.Name;
            long counted = 0;   // bytes deste arquivo já somados a BytesDone
            string refused = null;
            bool denied = false;
            JournalEntry left = null;   // a cópia ficou completa e a origem não saiu
            Action<int> onBytes = delegate(int n)
            {
                counted += n;
                Interlocked.Add(ref _bytesDone, n);
                Interlocked.Add(ref _transferred, n);
                _speed.Add(n, _clock.ElapsedMilliseconds);
            };
            Exception failure = Attempt(source.Path, e.DestPath, delegate
            {
                try { refused = CopyOrSkip(e, onBytes, out denied, out left); }
                catch
                {
                    // A tentativa não valeu: o que ela somou ao progresso sai da conta.
                    Interlocked.Add(ref _bytesDone, -counted);
                    counted = 0;
                    throw;
                }
            });
            // Todo arquivo tratado conta inteiro no progresso, qualquer que tenha sido o resultado. O erro vem depois
            // da conta porque pode pausar o trabalho, e quem vê a pausa já encontra os números certos.
            Interlocked.Add(ref _bytesDone, source.Size - counted);
            Interlocked.Increment(ref _filesDone);
            e.Done = true;
            Settle(source.Path, e.DestPath);
            if (failure != null) Fail(e, failure);
            else if (left != null)
            {
                e.Failed = true;
                AddError(e.Source, e.DestPath, refused, denied, TopOf(e.Root), e.Parent == null && e.Root.FileOnly, ErrorRetry.SourceLeft, left);
            }
            else if (refused != null) Fail(e, refused, denied);
        }

        // Uma tentativa. Devolve o motivo quando o arquivo não pode ser copiado sem que isso seja uma falha de E/S
        // (denied: o motivo foi acesso negado).
        string CopyOrSkip(ScanEntry e, Action<int> onBytes, out bool denied, out JournalEntry left)
        {
            denied = false;
            left = null;
            Item source = e.Source;
            string dest = e.DestPath;
            Item existing = _spec.Dest.Stat(dest);
            if (existing != null && SameItem(source.Path, dest))
            {
                // O destino é a própria origem: nada é copiado, substituído ou apagado.
                if (_spec.Kind == JobKind.Move) return TextSameItem;
                Interlocked.Increment(ref _identical);
                return null;
            }
            if (existing != null && existing.IsDir) return TextFolderInTheWay;   // nunca é conflito: uma pasta não é trocada por um arquivo
            Decision decision = DecideFor(e, existing);
            switch (decision)
            {
                case Decision.SkipIdentical:
                    Interlocked.Increment(ref _identical);
                    return null;
                case Decision.Skip:
                    return null;
                case Decision.Conflict:
                    lock (_sync) _conflicts.Add(new Conflict { Source = source, Existing = existing, DestPath = dest, Top = TopOf(e.Root) });
                    return null;
                case Decision.KeepBoth:
                    dest = FreeName(dest);
                    break;
            }
            if (!Fits(source.Size, dest)) return TextTooBig;
            bool move = _spec.Kind == JobKind.Move;
            // Mover: a cópia é descarregada no disco antes de a origem sumir, e a entrada dela fica num diário à parte
            // até se saber se a origem saiu mesmo.
            Journal made = move ? new Journal(null, _spec.Dest) : _journal;
            long written;
            string sourceId = null;
            ClearLeftTemps(dest);
            try
            {
                written = Transfer.CopyFile(_spec.Source, source, _spec.Dest, dest, decision == Decision.Replace, _spec.Verify, move,
                    _gate, _ct, onBytes, made, _readAhead, OnTemp, OnWriting,
                    move ? delegate(string id) { sourceId = id; } : (Action<string>)null,
                    decision == Decision.Replace ? existing : null);
            }
            catch (DestinationChangedException)
            {
                // Outra janela ou outro programa gravou este destino enquanto a cópia andava. Nada foi substituído nem
                // foi para a Lixeira: o item vira conflito, com o que está lá agora, e o dono decide.
                Item now = null;
                try { now = _spec.Dest.Stat(dest); }
                catch (Exception) { }
                lock (_sync) _conflicts.Add(new Conflict { Source = source, Existing = now ?? existing, DestPath = dest, Top = TopOf(e.Root) });
                return null;
            }
            catch
            {
                // A cópia falhou e mesmo assim deixou uma entrada: a do arquivo antigo que ficou na Lixeira.
                if (move) foreach (JournalEntry kept in made.Entries) _journal.Add(kept);
                throw;
            }
            finally
            {
                // CopyFile voltou: o temporário já virou o nome final, ou o gravador já tentou apagá-lo.
                lock (_sync)
                {
                    _writing.Remove(dest);
                    _writingTemps.Remove(dest);
                    _writingIds.Remove(dest);
                }
            }
            Interlocked.Increment(ref _copied);
            Interlocked.Add(ref _free, -written);
            if (!move) return null;

            // A cópia está completa no destino (e conferida, se a conferência está ligada): só agora a origem é apagada.
            // Daqui em diante nada lança nem olha o cancelamento: a entrada da cópia não pode se perder.
            JournalEntry copy = made.Entries[0];
            Exception stayed = null;
            try { DeleteSource(source.Path, sourceId, written); }
            catch (Exception ex) { stayed = ex; }
            lock (_sync)
            {
                if (stayed == null || sourceId == null) _sourceIds.Remove(source.Path);
                else _sourceIds[source.Path] = sourceId;
            }
            if (stayed == null)
            {
                _journal.Add(new JournalEntry
                {
                    Kind = JournalKind.Moved, From = source.Path, Path = copy.Path, RecycleToken = copy.RecycleToken,
                    Size = copy.Size, ModifiedUtc = copy.ModifiedUtc
                });
                return null;
            }
            // A origem ficou: na prática foi uma cópia, e é isso que o diário registra.
            _journal.Add(copy);
            left = copy;
            denied = IsAccessDenied(stayed);
            return TextSourceLeft + stayed.Message;
        }

        // A regra de conflito do item. O item de um conflito decidido no fim (Resolve), como raiz ou dentro de uma pasta
        // recolocada, usa a escolha, aplicada ao que está na origem e no destino agora.
        Decision DecideFor(ScanEntry e, Item existing)
        {
            Decided d = DecisionFor(e.Source.Path, e.DestPath, existing);
            if (d != null) return Apply(d, e.Source, existing);
            return Preset(e.Source, existing, e.DestPath, _spec.Kind);
        }

        // A regra padrão. Substituir como padrão foi aceito para uma pasta com Lixeira; um arquivo cujo caminho não cabe
        // nela seria apagado de vez sem aviso: vira conflito.
        Decision Preset(Item source, Item existing, string destPath, JobKind kind)
        {
            Decision dec = ConflictRules.Decide(source, existing, kind, _spec.Policy);
            if (dec != Decision.Replace || _spec.Policy != ConflictPolicy.Replace) return dec;
            try
            {
                if (_spec.Dest.CanRecycle(destPath) || !_spec.Dest.CanRecycle(PathUtil.Parent(destPath))) return dec;
            }
            catch (Exception) { }
            return Decision.Conflict;
        }

        // A decisão que vale para o item: com o destino ocupado, qualquer uma; com ele livre, só pular (o dono escolheu não
        // levar este item, e isso não depende do que está no destino).
        Decided DecisionFor(string sourcePath, string destPath, Item existing)
        {
            Dictionary<string, Decided> decided = _passDecided;
            Decided d;
            if (decided == null || !decided.TryGetValue(DecidedKey(sourcePath, destPath), out d)) return null;
            return existing != null || d.Choice == ConflictChoice.Skip ? d : null;
        }

        // Substituir vale para o arquivo que o dono viu: se o do destino mudou de tamanho ou de data desde o conflito, o
        // item volta a ser conflito, com o existente de agora. Pular e manter os dois não dependem dele.
        static Decision Apply(Decided d, Item source, Item existing)
        {
            if (d.Choice == ConflictChoice.Skip) return Decision.Skip;
            Item seen = d.Conflict.Existing;
            bool replace = d.Choice == ConflictChoice.Replace || d.Choice == ConflictChoice.ReplaceIfNewer;
            if (replace && seen != null && (existing.Size != seen.Size || existing.ModifiedUtc != seen.ModifiedUtc)) return Decision.Conflict;
            return ConflictRules.Apply(d.Choice, source, existing);
        }

        // O espaço livre não é consultado a cada arquivo: vale a estimativa (o que havia no começo menos o que foi gravado),
        // e só quando ela diz que não cabe é que o destino é consultado de verdade.
        bool Fits(long size, string destPath)
        {
            if (!_freeKnown || size <= Interlocked.Read(ref _free)) return true;
            long free = ReadFree(destPath);
            if (free < 0)
            {
                _freeKnown = false;
                return true;
            }
            Interlocked.Exchange(ref _free, free);
            return size <= free;
        }

        long ReadFree(string path)
        {
            try { return _spec.Dest.FreeSpace(path); }
            catch (Exception) { return -1; }   // sem resposta é o mesmo que desconhecido
        }

        // ---- fim da contagem ----
        // Na thread do Scanner, com a contagem completa e a fila ainda aberta. Se o que falta copiar não cabe no destino,
        // o trabalho pausa e avisa.
        void CountFinished()
        {
            _counting = false;
            Scanner scanner = _scanner;
            long free = ReadFree(_spaceProbe);
            if (free < 0) return;
            long need = scanner.BytesTotal - Interlocked.Read(ref _bytesDone);
            if (need <= free) return;

            // Parece faltar espaço. Antes de pausar, sai da conta o que ainda não foi tratado e não seria gravado de qualquer
            // jeito: repetir uma cópia grande, com quase tudo já no destino, não pode parar aqui.
            var skipped = new List<ScanEntry>();
            long skip = 0;
            foreach (ScanEntry e in Unfinished(scanner))
            {
                _ct.ThrowIfCancellationRequested();
                if (e.Done || e.Error != null || e.Source.IsDir || !WouldSkip(e)) continue;
                skipped.Add(e);
                skip += e.Source.Size;
            }
            // A cópia andou enquanto os arquivos eram conferidos: a conta é feita com os números de agora.
            free = ReadFree(_spaceProbe);
            if (free < 0) return;
            need = scanner.BytesTotal - Interlocked.Read(ref _bytesDone);
            foreach (ScanEntry e in skipped) if (!e.Done) need -= e.Source.Size;
            if (need > free) PauseItself(TextNoSpace);
        }

        // Tudo o que foi contado e ainda não terminou: o que está na fila e o que já saiu dela. Um item que está saindo
        // da fila neste instante não aparece em nenhum dos dois lados; a conta das entradas mostra isso e a leitura é refeita.
        List<ScanEntry> Unfinished(Scanner scanner)
        {
            for (;;)
            {
                _ct.ThrowIfCancellationRequested();
                long before;
                var all = new List<ScanEntry>();
                lock (_flight) before = _taken;
                ScanEntry[] queued = scanner.Queued();
                long after;
                lock (_flight)
                {
                    after = _taken;
                    all.AddRange(_flight);
                }
                if (before == after && queued.Length + after == scanner.Delivered)
                {
                    all.AddRange(queued);
                    return all;
                }
                Thread.Yield();
            }
        }

        // O arquivo da fila não seria gravado (já está lá igual, ou a regra manda pular)? Na dúvida, conta como gravação.
        bool WouldSkip(ScanEntry e)
        {
            string dest = PlannedDest(e);
            if (dest == null) return false;
            try
            {
                Item existing = _spec.Dest.Stat(dest);
                if (existing == null || existing.IsDir) return false;
                Decision decision = DecideFor(e, existing);
                return decision == Decision.SkipIdentical || decision == Decision.Skip;
            }
            catch (Exception) { return false; }   // sem resposta do destino: na dúvida, conta como gravação
        }

        // Onde um item que ainda está na fila vai parar; null quando ainda não dá para saber.
        string PlannedDest(ScanEntry e)
        {
            if (e.DestPath != null) return e.DestPath;
            if (e.Parent == null)
            {
                // Cópia para a própria pasta: a raiz vai ganhar outro nome e tudo abaixo dela será gravado.
                return SameLocation && SamePath(e.Root.DestPath, e.Source.Path) ? null : e.Root.DestPath;
            }
            string parent = PlannedDest(e.Parent);
            return parent == null ? null : PathUtil.Combine(parent, e.Source.Name);
        }

        // ---- mover no mesmo volume ----
        enum RenameResult { Nothing, Moved, Conflict, Merge, Refused, Link, NotSameDevice }

        // Um item a renomear e o que já se sabe dele. O estado atravessa as tentativas de Attempt: se o dispositivo cair
        // com o arquivo antigo do destino já fora do lugar, a tentativa seguinte continua de onde a outra parou.
        sealed class Renaming
        {
            public string SourcePath, Dest;
            public bool FileOnly;            // par de caminhos exatos: a origem tem de ser um arquivo
            public Item Source, Existing;
            public RenameResult Result;
            public string Target;            // o nome final; difere de Dest em "manter os dois"
            public string Message;           // motivo, em Refused
            public List<Item> Children;      // em Merge
            public bool OldOut;              // o arquivo antigo do destino está de lado, com o nome provisório Aside
            public string Aside;
            public string Token;             // a origem entrou e o antigo foi para a Lixeira
            public string Leftover;          // a origem entrou, mas o antigo não saiu do nome provisório: o motivo
            public string Stranded;          // a origem não entrou e o antigo não voltou para o nome dele: a mensagem do item
        }

        // Separa as raízes: as que estão no mesmo volume do destino são renomeadas aqui mesmo, sem contagem; devolve as
        // que precisam ser copiadas.
        List<ScanRoot> MoveByRename(List<ScanRoot> roots)
        {
            var toCopy = new List<ScanRoot>();
            var near = new List<ScanRoot>();
            var memo = new SameVolumeMemo(_spec.Source);
            foreach (ScanRoot root in roots)
            {
                string destSide = _spec.Pairs != null ? root.DestPath : _spec.DestDir;
                // O destino que é a própria origem fica aqui de qualquer jeito, onde nada acontece: pela cópia, a origem
                // ganharia um "nome (2)" ao lado e seria apagada.
                bool here = SameLocation
                    && (SamePath(root.DestPath, root.SourcePath) || memo.Same(root.SourcePath, destSide));
                if (here) near.Add(root);
                else toCopy.Add(root);
            }
            Interlocked.Add(ref _rootsTotal, near.Count);
            foreach (ScanRoot root in near)
            {
                Checkpoint();
                string safety = DestSafetyProblem(root);
                if (safety != null) AddError(root.Placeholder(), root.DestPath, safety, false, TopOf(root), root.FileOnly);
                else
                {
                    int before = toCopy.Count;
                    if (!RenameItem(root.SourcePath, root.DestPath, toCopy, TopOf(root), root.FileOnly))
                    {
                        Interlocked.Decrement(ref _rootsTotal);   // vai pela cópia: passa a ser contada pelos arquivos dela
                        continue;
                    }
                    // Pasta mesclada com filhos que foram pela cópia: só conta quando a cópia deles terminar.
                    if (toCopy.Count > before)
                    {
                        _mergeWaiting.Add(root);
                        Interlocked.Increment(ref _filesDone);
                        continue;
                    }
                }
                SettleRoot(root.SourcePath);
                Interlocked.Increment(ref _filesDone);
            }
            _currentName = null;
            return toCopy;
        }

        // Leva um item para dest renomeando. Pasta sobre pasta mescla: desce um nível e aplica a mesma regra aos filhos.
        // Devolve false quando o item não pôde ser renomeado por estar em outro volume: ele entra em toCopy.
        // top: a raiz do trabalho de onde o item veio.
        bool RenameItem(string sourcePath, string dest, List<ScanRoot> toCopy, string top, bool fileOnly)
        {
            Checkpoint();
            _currentName = PathUtil.Name(sourcePath);
            var r = new Renaming { SourcePath = sourcePath, Dest = dest, FileOnly = fileOnly };
            Exception failure;
            try { failure = Attempt(sourcePath, dest, delegate { RenameOnce(r); }); }
            catch (OperationCanceledException)
            {
                // Cancelado na espera pelo dispositivo, com o antigo fora do nome dele: o aviso de onde ele ficou não some.
                if (r.Stranded != null) AddError(r.Source ?? Placeholder(sourcePath), dest, r.Stranded, false, top, fileOnly, ErrorRetry.Notice);
                throw;
            }
            // O que vai pela cópia ainda não foi tratado: quem o tratar é a cópia.
            if (failure != null || r.Result != RenameResult.NotSameDevice) Settle(sourcePath, dest);
            Item shown = r.Source ?? Placeholder(sourcePath);
            if (failure != null)
            {
                // Com o antigo fora do nome dele, a mensagem diz onde ele ficou: repetir moveria a origem e o aviso sumiria.
                AddError(shown, dest, failure.Message, IsAccessDenied(failure), top, fileOnly, r.Stranded != null ? ErrorRetry.Notice : ErrorRetry.Root);
                return true;
            }
            switch (r.Result)
            {
                case RenameResult.Moved:
                    // Sem tamanho nem data: renomear não mexe no arquivo.
                    _journal.Add(new JournalEntry { Kind = JournalKind.Moved, From = sourcePath, Path = r.Target, RecycleToken = r.Token });
                    Interlocked.Increment(ref _copied);
                    if (r.Leftover != null) AddError(shown, r.Aside, TextOldLeft + PathUtil.Name(r.Aside) + ". " + r.Leftover, false, top, fileOnly, ErrorRetry.Notice);
                    break;
                case RenameResult.Conflict:
                    lock (_sync) _conflicts.Add(new Conflict { Source = r.Source, Existing = r.Existing, DestPath = dest, Top = top });
                    break;
                case RenameResult.Refused:
                    AddError(shown, dest, r.Message, false, top, fileOnly);
                    break;
                case RenameResult.Link:
                    Interlocked.Increment(ref _skippedLinks);
                    break;
                case RenameResult.NotSameDevice:
                    toCopy.Add(new ScanRoot { SourcePath = sourcePath, DestPath = dest, FileOnly = fileOnly, Top = top });
                    return false;
                case RenameResult.Merge:
                    bool waits = false;
                    foreach (Item child in r.Children)
                        if (!RenameItem(child.Path, PathUtil.Combine(dest, child.Name), toCopy, top, false)) waits = true;
                    // Com um filho ainda por copiar, a pasta só pode sair depois da cópia.
                    if (waits) _mergedDirs.Add(new KeyValuePair<string, string>(sourcePath, top));
                    else RemoveIfEmpty(sourcePath, top);
                    break;
            }
            return true;
        }

        // Uma tentativa de renomear. Só toca no que está no destino quando a regra de conflito manda substituir. Nesse caso
        // o arquivo antigo é posto de lado, na mesma pasta, e só sai dela (para a Lixeira, onde há uma) depois que a origem
        // entrou; se a origem não entra, ele volta para o nome dele. Uma substituição que falha nunca perde o antigo.
        void RenameOnce(Renaming r)
        {
            r.Result = RenameResult.Nothing;
            r.Stranded = null;
            if (!r.OldOut)
            {
                r.Source = _spec.Source.Stat(r.SourcePath);
                if (r.Source == null)
                {
                    Refuse(r, Scanner.GoneMessage);
                    return;
                }
                if (SamePath(r.Dest, r.SourcePath)) return;   // mover para a própria pasta: nada a fazer
                if (r.FileOnly && r.Source.IsDir)
                {
                    Refuse(r, Scanner.BadPairMessage);
                    return;
                }
                r.Target = r.Dest;
                r.Existing = _spec.Dest.Stat(r.Dest);
                Decided skip = r.Existing == null ? DecisionFor(r.SourcePath, r.Dest, null) : null;
                if (skip != null) return;   // pular decidido, com o destino livre: a origem fica
                if (r.Existing == null) EnsureDir(PathUtil.Parent(r.Dest));
                else if (SameItem(r.SourcePath, r.Dest))
                {
                    Refuse(r, TextSameItem);   // arquivo ou pasta: a pasta não é mesclada com ela mesma
                    return;
                }
                else if (r.Source.IsDir != r.Existing.IsDir)
                {
                    Refuse(r, r.Source.IsDir ? TextFileInTheWay : TextFolderInTheWay);
                    return;
                }
                else if (r.Source.IsDir)
                {
                    // Um link de pasta nunca é mesclado: os filhos que ele mostra são do alvo, e sairiam de lá.
                    if ((r.Source.Flags & ItemFlags.DirLink) != 0) r.Result = RenameResult.Link;
                    else
                    {
                        r.Children = ListAll(r.SourcePath);
                        r.Result = RenameResult.Merge;
                    }
                    return;
                }
                else
                {
                    Decided d = DecisionFor(r.SourcePath, r.Dest, r.Existing);
                    Decision decision = d != null ? Apply(d, r.Source, r.Existing) : Preset(r.Source, r.Existing, r.Dest, JobKind.Move);
                    switch (decision)
                    {
                        case Decision.Replace:
                            string aside = FreeAside(r.Dest, false);
                            _spec.Dest.Rename(r.Dest, aside);
                            r.Aside = aside;
                            r.OldOut = true;
                            break;
                        case Decision.KeepBoth:
                            r.Target = FreeName(r.Dest);
                            break;
                        case Decision.Conflict:
                            r.Result = RenameResult.Conflict;
                            return;
                        default:   // pular: a origem fica
                            return;
                    }
                }
            }

            try { _spec.Source.Rename(r.SourcePath, r.Target); }
            catch (Exception ex)
            {
                if (!PutOldBack(r))
                {
                    string where = TextOldAside + PathUtil.Name(r.Aside) + ".";
                    r.Stranded = ex.Message + where;
                    if (ex is UnauthorizedAccessException) throw new UnauthorizedAccessException(ex.Message + where, ex);
                    throw new IOException(ex.Message + where, ex);
                }
                // Uma junção no caminho pode enganar SameVolume: o item vai pelo método de cópia.
                if (ex is IOException && ex.HResult == NotSameDevice)
                {
                    r.Result = RenameResult.NotSameDevice;
                    return;
                }
                throw;
            }
            r.Result = RenameResult.Moved;
            if (r.Aside == null) return;
            // A origem já está no lugar: só agora o antigo, que estava de lado, sai da pasta. Quem diz se há Lixeira é o
            // destino, não o nome provisório. Onde há, o antigo nunca é apagado de vez: se a Lixeira não o levar, por
            // qualquer motivo, ele fica onde está e o item avisa com que nome.
            try
            {
                if (!_spec.Dest.CanRecycle(r.Dest))
                {
                    _spec.Dest.DeletePermanent(r.Aside);
                    return;
                }
                if (!_spec.Dest.CanRecycle(r.Aside))
                {
                    // O nome provisório deixou o caminho maior do que a Lixeira aceita: ele troca por um nome curto.
                    string shorter = FreeAside(r.Dest, true);
                    if (_spec.Dest.CanRecycle(shorter))
                    {
                        _spec.Dest.Rename(r.Aside, shorter);
                        r.Aside = shorter;
                    }
                }
                string sent = _spec.Dest.CanRecycle(r.Aside) ? _spec.Dest.Recycle(new List<string> { r.Aside })[0] : RecycleBin.NotDeleted;
                if (sent == RecycleBin.NotDeleted) r.Leftover = TextNotBinned;
                else r.Token = sent;   // null: apagado sem passar pela Lixeira, como o usuário aceitou
            }
            catch (Exception ex) { r.Leftover = ex.Message; }
        }

        // O primeiro nome posto de lado (PathUtil.Aside, ou ShortAside quando short) que não existe no destino: um antigo
        // que ficou de outra vez continua onde está.
        string FreeAside(string dest, bool shortName)
        {
            for (int n = 1; ; n++)
            {
                string candidate = shortName ? PathUtil.ShortAside(dest, n) : PathUtil.Aside(dest, n);
                if (_spec.Dest.Stat(candidate) == null) return candidate;
            }
        }

        static void Refuse(Renaming r, string message)
        {
            r.Result = RenameResult.Refused;
            r.Message = message;
        }

        // Devolve o arquivo antigo ao nome dele. false quando não conseguiu: ele continua na pasta, com o nome provisório.
        bool PutOldBack(Renaming r)
        {
            if (!r.OldOut) return true;
            try { _spec.Dest.Rename(r.Aside, r.Dest); }
            catch (Exception) { return false; }
            r.OldOut = false;
            r.Aside = null;
            return true;
        }

        List<Item> ListAll(string dir)
        {
            var items = new List<Item>();
            _spec.Source.List(dir, delegate(IList<Item> chunk) { items.AddRange(chunk); }, _ct);
            return items;
        }

        // Remove uma pasta da origem cujo conteúdo foi movido, se ela ficou vazia. Nunca pelo apagar recursivo: quem diz
        // se está vazia é a própria remoção, no instante em que acontece. O que ficou dentro (um arquivo com erro ou em
        // conflito, um link pulado, um arquivo que outro programa acabou de criar) segura a pasta e as que estão acima
        // dela, e isso não é erro.
        void RemoveIfEmpty(string dir, string top)
        {
            bool removed = false;
            Exception failure = Attempt(dir, null, delegate
            {
                if (_spec.Source.Stat(dir) == null) return;   // já não existe: não foi este trabalho que a removeu
                try
                {
                    _spec.Source.RemoveEmptyDir(dir);
                    removed = true;
                }
                catch (IOException ex)
                {
                    if (ex.HResult != DirNotEmpty) throw;
                }
            });
            if (failure != null) AddError(Placeholder(dir), null, failure.Message, IsAccessDenied(failure), top, false, ErrorRetry.EmptyDir);
            // Para o desfazer poder recriar a pasta vazia.
            else if (removed) _journal.Add(new JournalEntry { Kind = JournalKind.RemovedDir, Path = dir });
        }

        static Item Placeholder(string path)
        {
            return new Item { Name = PathUtil.Name(path), Path = path };
        }

        void Incomplete(string root, bool add)
        {
            lock (_incomplete)
            {
                int i = _incomplete.FindIndex(x => string.Equals(x, root, StringComparison.OrdinalIgnoreCase));
                if (add && i < 0) _incomplete.Add(root);
                else if (!add && i >= 0) _incomplete.RemoveAt(i);
            }
        }

        // ---- excluir ----
        // Sem contagem: o total é o número de raízes. A pausa e o cancelamento valem entre uma raiz e outra; de vez,
        // também entre um item e outro de dentro de uma pasta; na Lixeira, entre um lote e outro.
        void Delete(List<ScanRoot> roots)
        {
            Interlocked.Add(ref _rootsTotal, roots.Count);
            if (!_spec.Permanent)
            {
                Recycle(roots);
                return;
            }
            foreach (ScanRoot root in roots)
            {
                Checkpoint();
                string path = root.SourcePath;
                _currentName = PathUtil.Name(path);
                bool started = false;
                Exception failure;
                try
                {
                    failure = Attempt(path, null, delegate
                    {
                        Action<string> gone = delegate
                        {
                            started = true;
                            Interlocked.Increment(ref _purged);
                        };
                        var placed = _spec.Source as IIdentityDelete;
                        if (placed != null) placed.DeletePermanent(path, DeletePlaceFor(placed, path), Checkpoint, gone);
                        else _spec.Source.DeletePermanent(path, Checkpoint, gone);
                    });
                }
                catch (OperationCanceledException)
                {
                    // Parou dentro da pasta: o que saiu não volta (não há Lixeira nem diário), e ela fica no disco com o
                    // resto. Não conta como excluída; o fim diz qual ficou incompleta.
                    if (started) Incomplete(path, true);
                    throw;
                }
                // Falhou no meio da pasta: o que saiu não volta, e ela fica incompleta. Uma nova tentativa que termina limpa.
                if (failure != null && started) Incomplete(path, true);
                else if (failure == null) Incomplete(path, false);
                if (failure != null) AddError(Placeholder(path), null, failure.Message, IsAccessDenied(failure));
                SettleRoot(path);
                Interlocked.Increment(ref _filesDone);
            }
        }

        void Recycle(List<ScanRoot> roots)
        {
            // A Lixeira recusa a lista inteira se ela tiver um caminho que não existe, o mesmo caminho duas vezes ou um
            // caminho dentro de outro: esses saem antes. O repetido e o que está dentro de outra raiz vão com ela.
            var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unique = new List<string>();
            foreach (ScanRoot root in roots)
            {
                if (asked.Add(root.SourcePath.TrimEnd('\\'))) unique.Add(root.SourcePath);
                else Interlocked.Increment(ref _filesDone);   // vai com a primeira: tratada junto com ela
            }
            var batch = new List<string>(Tuning.RecycleBatch);
            foreach (string each in unique)
            {
                Checkpoint();
                string path = each;
                _currentName = PathUtil.Name(path);
                if (InsideAnother(path, asked))
                {
                    // Vai com a raiz que a contém: conta quando ela contar.
                    Interlocked.Increment(ref _filesDone);
                    continue;
                }
                Item item = null;
                bool hasBin = false;
                Exception failure = Attempt(path, null, delegate
                {
                    item = _spec.Source.Stat(path);
                    hasBin = item != null && _spec.Source.CanRecycle(path);
                });
                if (failure == null && hasBin)
                {
                    batch.Add(path);
                    if (batch.Count < Tuning.RecycleBatch) continue;
                    SendToBin(batch);
                    batch = new List<string>(Tuning.RecycleBatch);
                    continue;
                }
                if (failure != null) AddError(Placeholder(path), null, failure.Message, IsAccessDenied(failure));
                else if (item == null) AddError(Placeholder(path), null, Scanner.GoneMessage, false);
                else AddError(item, null, TextNoBin, false);   // sem Lixeira, nada é apagado: excluir de vez tem de ser pedido
                SettleRoot(path);
                Interlocked.Increment(ref _filesDone);
            }
            if (batch.Count > 0) SendToBin(batch);
        }

        static bool InsideAnother(string path, HashSet<string> asked)
        {
            for (string p = PathUtil.Parent(path); p != ""; p = PathUtil.Parent(p))
                if (asked.Contains(p.TrimEnd('\\'))) return true;
            return false;
        }

        // Um lote. Uma chamada pode demorar e não tem como ser interrompida.
        void SendToBin(List<string> batch)
        {
            Checkpoint();
            IList<string> results = null;
            Exception failure = Attempt(batch[0], null, delegate { results = _spec.Source.Recycle(batch); });
            if (failure == null)
            {
                for (int i = 0; i < batch.Count; i++) Binned(batch[i], results[i]);
                return;
            }
            // A lista foi recusada (um item sumiu depois da consulta, por exemplo): cada item vai sozinho, e a falha
            // passa a ser só de quem a causou.
            foreach (string each in batch)
            {
                Checkpoint();
                string path = each, result = null;
                bool gone = false;
                failure = Attempt(path, null, delegate
                {
                    gone = _spec.Source.Stat(path) == null;
                    if (!gone) result = _spec.Source.Recycle(new List<string> { path })[0];
                });
                if (failure == null && !gone)
                {
                    Binned(path, result);
                    continue;
                }
                if (failure != null) AddError(Placeholder(path), null, failure.Message, IsAccessDenied(failure));
                else AddError(Placeholder(path), null, Scanner.GoneMessage, false);
                SettleRoot(path);
                Interlocked.Increment(ref _filesDone);
            }
        }

        // O resultado de um item: o token vai para o diário; "" é o item que continua no disco; null é o item apagado
        // sem passar pela Lixeira, que não tem como ser desfeito e por isso não entra no diário.
        void Binned(string path, string result)
        {
            if (result == RecycleBin.NotDeleted) AddError(Placeholder(path), null, TextNotBinned, false);
            else if (result != null) _journal.Add(new JournalEntry { Kind = JournalKind.Recycled, Path = path, RecycleToken = result });
            SettleRoot(path);   // cada item ao voltar da Lixeira: um cancelamento entre um e outro não devolve os que já foram
            Interlocked.Increment(ref _filesDone);
        }

        // ---- falhas ----
        Exception Attempt(string sourcePath, string destPath, Action action)
        {
            return _devices.Attempt(sourcePath, destPath, action, _ct);
        }

        // Uma falha ao tratar o item vira erro dele. Disco cheio também pausa o trabalho, só na primeira vez: sem a pausa,
        // cada arquivo que falta viraria mais um erro.
        void Fail(ScanEntry e, Exception ex)
        {
            bool full = false;
            for (Exception x = ex; x != null; x = x.InnerException)
                if (IsDiskFull(x)) full = true;
            // A mensagem vai como veio (a cópia pode ter posto nela que o arquivo antigo ficou na Lixeira), menos a de
            // disco cheio, que ganha o texto do programa.
            Fail(e, IsDiskFull(ex) ? TextDiskFull : ex.Message, IsAccessDenied(ex));
            if (!full) return;
            bool first;
            lock (_sync)
            {
                first = !_diskFull;
                _diskFull = true;
            }
            if (first) PauseItself(TextDiskFull);
        }

        // Numa pasta, o erro cobre tudo o que está abaixo dela.
        void Fail(ScanEntry e, string message, bool accessDenied)
        {
            e.Failed = true;
            AddError(e.Source, e.DestPath, message, accessDenied, TopOf(e.Root), e.Parent == null && e.Root.FileOnly);
        }

        // top, fileOnly, retry e copy dizem o que RetryErrors recoloca (ver ItemError). Excluir não usa top.
        void AddError(Item source, string destPath, string message, bool accessDenied, string top = null, bool fileOnly = false,
                      ErrorRetry retry = ErrorRetry.Root, JournalEntry copy = null)
        {
            var err = new ItemError
            {
                Source = source, DestPath = destPath, Message = message, AccessDenied = accessDenied && _elevatable,
                Retry = retry, FileOnly = fileOnly, Top = top, Copy = copy
            };
            lock (_sync)
            {
                _errors.Add(err);
                if (source != null && _settled != null) _settled.Add(DecidedKey(source.Path, destPath));
            }
        }

        static bool IsDiskFull(Exception ex)
        {
            return ex.HResult == DiskFull || ex.HResult == HandleDiskFull;
        }

        // A cópia às vezes embrulha a falha original em outra: vale o que estiver em qualquer nível.
        static bool IsAccessDenied(Exception ex)
        {
            for (Exception x = ex; x != null; x = x.InnerException)
                if (x is UnauthorizedAccessException) return true;
            return false;
        }
    }
}
