using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace PathGrid.Tests
{
    // Provedor em memória: todos os testes do motor rodam contra ele, nunca contra o disco.
    // Caminhos no estilo X:\a\b, sem diferenciar maiúsculas; a raiz são os 3 primeiros caracteres.
    public sealed class MemLocation : ILocation, IIdentityDelete
    {
        const int DiskFull = unchecked((int)0x80070070), DirNotEmpty = unchecked((int)0x80070091);
        static readonly DateTime DefaultTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        static long _nodeSeq;

        sealed class Node
        {
            public readonly long Id = Interlocked.Increment(ref _nodeSeq);   // a identidade do item: acompanha o nó quando ele muda de nome
            public string Path;
            public bool IsDir;
            public byte[] Data = new byte[0];
            public int Len;
            public DateTime Modified = DefaultTime, Created = DefaultTime;
            public ItemFlags Flags;
        }

        sealed class RecEntry { public string Rel; public Node N; }
        sealed class Recycled { public string Original; public List<RecEntry> Entries = new List<RecEntry>(); }

        readonly object _lock = new object();
        readonly Dictionary<string, Node> _nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Recycled> _recycled = new Dictionary<string, Recycled>();
        readonly Dictionary<string, DeviceKind> _kinds = new Dictionary<string, DeviceKind>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, bool> _offline = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, long> _capacity = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _failRead = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _failList = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _corrupt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _openTemps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _failDelete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<KeyValuePair<string, string>> _aliases = new List<KeyValuePair<string, string>>();
        readonly HashSet<string> _keepOnRecycle = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int _writeCount, _openWriters, _maxWriters, _tokenSeq, _cloudReads, _flushedCloses, _renameNotSameDevice;

        public bool FreeSpaceUnknown;
        public bool RecycleSupported = true;
        public int RecycleMaxPath = int.MaxValue;   // como a Lixeira de verdade, que não aceita caminho maior que 259
        public int ListDelayMs;
        public int WriteDelayMs;
        // Fechados, seguram toda gravação (WriteGate) ou toda consulta a DeviceKey (DeviceKeyGate) até abrirem: os testes
        // da fila mantêm um trabalho rodando, ou a classificação pendente, pelo tempo que precisarem.
        public ManualResetEventSlim WriteGate;
        public ManualResetEventSlim DeviceKeyGate;
        int _deviceKeyCalls;
        public int DeviceKeyCalls { get { return Volatile.Read(ref _deviceKeyCalls); } }

        public int WriteCount { get { lock (_lock) return _writeCount; } }
        public int MaxConcurrentWrites { get { lock (_lock) return _maxWriters; } }
        public int CloudReads { get { lock (_lock) return _cloudReads; } }   // OpenRead em arquivo CloudOnly
        readonly HashSet<string> _readAheadPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Os caminhos abertos com OpenRead pedindo leitura à frente.
        public bool ReadAheadAsked(string path) { lock (_lock) return _readAheadPaths.Contains(Norm(path)); }
        public int ReadAheadCount { get { lock (_lock) return _readAheadPaths.Count; } }
        public int RecycledCount { get { lock (_lock) return _recycled.Count; } }
        public void EmptyRecycleBin() { lock (_lock) _recycled.Clear(); }   // o dono esvaziou a Lixeira
        public int FlushedCloses { get { lock (_lock) return _flushedCloses; } }   // gravadores fechados com flush == true

        // ---- configuração por raiz e ganchos de falha ----
        public void SetKind(string root, DeviceKind kind) { lock (_lock) _kinds[RootOf(root)] = kind; }
        public void SetOffline(string root, bool offline) { lock (_lock) _offline[RootOf(root)] = offline; }

        // A unidade sumiu de vez (pen drive puxado): fora do ar, e quem procura um caminho ouve "não encontrado".
        readonly HashSet<string> _gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public void SetGone(string root, bool gone)
        {
            lock (_lock)
            {
                _offline[RootOf(root)] = gone;
                if (gone) _gone.Add(RootOf(root));
                else _gone.Remove(RootOf(root));
            }
        }
        public void SetCapacity(string root, long bytes) { lock (_lock) _capacity[RootOf(root)] = bytes; }
        public void FailRead(string path) { lock (_lock) _failRead.Add(Norm(path)); }
        public void FailList(string path) { lock (_lock) _failList.Add(Norm(path)); }               // List desta pasta lança (sem permissão)
        public void ClearFailRead(string path) { lock (_lock) _failRead.Remove(Norm(path)); }
        public void CorruptWrite(string path) { lock (_lock) _corrupt.Add(Norm(path)); }
        public void FailDelete(string path) { lock (_lock) _failDelete.Add(Norm(path)); }          // DeletePermanent deste caminho lança
        public void ClearFailDelete(string path) { lock (_lock) _failDelete.Remove(Norm(path)); }
        public void KeepOnRecycle(string path) { lock (_lock) _keepOnRecycle.Add(Norm(path)); }   // Recycle devolve "" e o item fica
        // Os próximos "times" Rename falham como o Windows falha entre volumes (ERROR_NOT_SAME_DEVICE).
        public void RenameNotSameDevice(int times) { lock (_lock) _renameNotSameDevice = times; }

        // Outro nome para uma pasta, como uma unidade criada com subst: todo caminho em "alias" chega aos itens de "target".
        // SameVolume, KindOf e IsOnline olham só o texto do caminho, então um alias em outra letra parece outro volume.
        // Os itens devolvidos por Stat e List trazem o caminho de verdade, não o do alias.
        public void Alias(string alias, string target)
        {
            lock (_lock) _aliases.Add(new KeyValuePair<string, string>(Plain(alias), Plain(target)));
        }

        // ---- montagem do cenário ----
        // Soma (OR) as marcas ao item. Pasta com DirLink se comporta como junção: List mostra o que está
        // guardado sob ela, mas Delete/Recycle/Rename tratam o link como folha e deixam esse conteúdo (o "alvo").
        public void SetFlags(string path, ItemFlags flags)
        {
            lock (_lock)
            {
                Node n;
                if (!_nodes.TryGetValue(Norm(path), out n)) throw new FileNotFoundException(path);
                n.Flags |= flags;
            }
        }

        public void AddDir(string path) { lock (_lock) EnsureDir(Norm(path)); }

        public void AddFile(string path, byte[] data, DateTime mUtc)
        {
            lock (_lock)
            {
                string p = Norm(path);
                EnsureDir(PathUtil.Parent(p));
                Node n;
                if (_nodes.TryGetValue(p, out n) && n.IsDir) throw new IOException("é uma pasta: " + p);
                _nodes[p] = new Node { Path = p, Data = (byte[])data.Clone(), Len = data.Length, Modified = mUtc, Created = mUtc };
            }
        }

        public byte[] Read(string path)
        {
            lock (_lock)
            {
                Node n;
                if (!_nodes.TryGetValue(Norm(path), out n) || n.IsDir) throw new FileNotFoundException(path);
                var r = new byte[n.Len];
                Array.Copy(n.Data, r, n.Len);
                return r;
            }
        }

        // ---- ILocation ----
        public void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct)
        {
            if (ListDelayMs > 0) ct.WaitHandle.WaitOne(ListDelayMs);
            ct.ThrowIfCancellationRequested();
            List<Item> all;
            lock (_lock)
            {
                string d = Norm(dir);
                CheckOnline(d);
                Node dn;
                if (!_nodes.TryGetValue(d, out dn) || !dn.IsDir) throw new DirectoryNotFoundException(dir);
                if (_failList.Contains(d)) throw new UnauthorizedAccessException(dir);
                string prefix = d.EndsWith("\\") ? d : d + "\\";
                all = _nodes.Values
                    .Where(n => n.Path.Length > prefix.Length && n.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                && n.Path.IndexOf('\\', prefix.Length) < 0)
                    .OrderBy(n => n.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(ToItem).ToList();
            }
            for (int i = 0; i < all.Count; i += Tuning.ListChunk)
            {
                ct.ThrowIfCancellationRequested();
                onChunk(all.GetRange(i, Math.Min(Tuning.ListChunk, all.Count - i)));
            }
        }

        public Item Stat(string path)
        {
            lock (_lock)
            {
                string p = Norm(path);
                CheckOnline(p);
                Node n;
                return _nodes.TryGetValue(p, out n) ? ToItem(n) : null;
            }
        }

        public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false)
        {
            lock (_lock)
            {
                string p = Norm(path);
                CheckOnline(p);
                Node n;
                if (!_nodes.TryGetValue(p, out n) || n.IsDir) throw new FileNotFoundException(path);
                if ((n.Flags & ItemFlags.CloudOnly) != 0) _cloudReads++;
                if (readAhead) _readAheadPaths.Add(p);
                return new MemReader(this, p, n.Data, n.Len) { Id = "mem:" + n.Id };
            }
        }

        // true: cada gravador abre um nome novo, como o gravador de disco; false: o nome antigo, um por destino.
        public bool UniqueTemps;

        public IWriter OpenWrite(string finalPath, long sizeHint)
        {
            lock (_lock)
            {
                string p = Norm(finalPath);
                CheckOnline(p);
                Node parent, existing;
                string par = PathUtil.Parent(p);
                if (!_nodes.TryGetValue(par, out parent) || !parent.IsDir) throw new DirectoryNotFoundException(par);
                if (_nodes.TryGetValue(p, out existing) && existing.IsDir) throw new IOException("é uma pasta: " + p);
                string temp = UniqueTemps ? PathUtil.UniqueTemp(p, Guid.NewGuid().ToString("N")) : p + Tuning.TempSuffix;
                if (_openTemps.Contains(temp)) throw new IOException("temporário em uso por outro gravador: " + temp);
                _openTemps.Add(temp);
                var made = new Node { Path = temp, Modified = DateTime.UtcNow, Created = DateTime.UtcNow };
                _nodes[temp] = made;
                _openWriters++;
                if (_openWriters > _maxWriters) _maxWriters = _openWriters;
                return new MemWriter(this, p, temp) { Id = "mem:" + made.Id };
            }
        }

        public void CreateDir(string path)
        {
            lock (_lock)
            {
                string p = Norm(path);
                CheckOnline(p);
                EnsureDir(p);
            }
        }

        public void Rename(string path, string newPath)
        {
            lock (_lock)
            {
                string from = Norm(path), to = Norm(newPath);
                CheckOnline(from); CheckOnline(to);
                if (_renameNotSameDevice > 0)
                {
                    _renameNotSameDevice--;
                    throw new IOException("não é o mesmo dispositivo", unchecked((int)0x80070011));
                }
                if (!RootOf(from).Equals(RootOf(to), StringComparison.OrdinalIgnoreCase)) throw new IOException("volumes diferentes");
                if (!_nodes.ContainsKey(from)) throw new FileNotFoundException(path);
                bool caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly)
                {
                    if (_nodes.ContainsKey(to)) throw new IOException("destino já existe: " + to);
                    if (PathUtil.IsSameOrInside(to, from)) throw new IOException("pasta dentro dela mesma");
                    Node parent;
                    if (!_nodes.TryGetValue(PathUtil.Parent(to), out parent) || !parent.IsDir) throw new DirectoryNotFoundException(to);
                }
                var moving = Subtree(from);
                foreach (var n in moving) _nodes.Remove(n.Path);
                foreach (var n in moving)
                {
                    n.Path = to + n.Path.Substring(from.Length);
                    _nodes[n.Path] = n;
                }
            }
        }

        public void DeletePermanent(string path) { DeletePermanent(path, null, null); }

        // IIdentityDelete, como o disco: a identidade é a do nó.
        public bool DeleteIfSame(string path, string id, long size)
        {
            string p;
            lock (_lock)
            {
                p = Norm(path);
                CheckOnline(p);
                Node n;
                if (!_nodes.TryGetValue(p, out n)) return true;
                if ("mem:" + n.Id != id) return false;
                if (size >= 0 && !n.IsDir && n.Len != size) return false;
            }
            DeleteNode(p, null, null);
            return true;
        }

        public string DeletePlace(string dir)
        {
            lock (_lock)
            {
                string p = Norm(dir);
                bool off;
                if (_offline.TryGetValue(RootOf(p), out off) && off) return null;
                Node n;
                return _nodes.TryGetValue(p, out n) ? "mem:" + n.Id : "path:" + p.ToUpperInvariant();
            }
        }

        public void DeletePermanent(string path, string place, Action checkpoint, Action<string> deleted)
        {
            string now = DeletePlace(PathUtil.Parent(path));
            if (place != null && now != place) throw new IOException("O caminho passou a levar a outro lugar; nada foi apagado ali.");
            DeletePermanent(path, checkpoint, deleted);
        }

        // Como o disco: a pasta é percorrida em ordem de nome, checkpoint antes de cada item de dentro dela, e cada item
        // sai na sua vez (a pasta depois do que há nela). Um link de pasta é folha: sai só ele.
        // Diferente do disco, a pasta percorrida não fica presa: Alias vale só para o caminho pedido, resolvido uma vez no
        // começo (Norm); os filhos já saem com o caminho de verdade e nunca passam por um alias nem por um link (DirLink é
        // só uma marca). Então trocar uma pasta durante a pausa não leva a exclusão para fora dela.
        public void DeletePermanent(string path, Action checkpoint, Action<string> deleted)
        {
            string p;
            lock (_lock) p = Norm(path);
            DeleteNode(p, checkpoint, deleted);
        }

        void DeleteNode(string p, Action checkpoint, Action<string> deleted)
        {
            var kids = new List<string>();
            lock (_lock)
            {
                CheckOnline(p);
                if (_failDelete.Contains(p)) throw new IOException("falha ao apagar: " + p);
                Node n;
                if (!_nodes.TryGetValue(p, out n)) return;
                // Filhos diretos sem calcular o pai de cada chave: uma árvore de milhares de níveis continua rápida.
                string prefix = p.EndsWith("\\") ? p : p + "\\";
                if (n.IsDir && (n.Flags & ItemFlags.DirLink) == 0)
                    kids = _nodes.Keys.Where(k => k.Length > prefix.Length && k.IndexOf('\\', prefix.Length) < 0
                            && k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            }
            foreach (string kid in kids)
            {
                if (checkpoint != null) checkpoint();
                DeleteNode(kid, checkpoint, deleted);
            }
            lock (_lock)
            {
                if (!_nodes.Remove(p)) return;
            }
            if (deleted != null) deleted(p);
        }

        public void RemoveEmptyDir(string path)
        {
            lock (_lock)
            {
                string p = Norm(path);
                CheckOnline(p);
                Node n;
                if (!_nodes.TryGetValue(p, out n)) return;
                if (!n.IsDir) throw new IOException("não é uma pasta: " + p);
                // Subtree trata um link de pasta como folha: o que está guardado sob ele é do alvo e não conta.
                if (Subtree(p).Count > 1) throw new IOException("a pasta não está vazia: " + p, DirNotEmpty);
                _nodes.Remove(n.Path);
            }
        }

        public string RealPath(string path)
        {
            lock (_lock)
            {
                string p = Norm(path);
                bool off;
                if (_offline.TryGetValue(RootOf(p), out off) && off) return null;
                return _nodes.ContainsKey(p) ? p : null;
            }
        }

        // Os caminhos perguntados a FileId, na ordem.
        readonly List<string> FileIdAsked = new List<string>();
        public List<string> FileIdAskedCopy() { lock (_lock) return new List<string>(FileIdAsked); }

        public string FileId(string path)
        {
            lock (_lock)
            {
                string p = Norm(path);
                FileIdAsked.Add(p);
                bool off;
                if (_offline.TryGetValue(RootOf(p), out off) && off) return null;   // sem resposta: identidade desconhecida
                Node n;
                return _nodes.TryGetValue(p, out n) ? "mem:" + n.Id : null;
            }
        }

        // CanRecycle, KindOf, DeviceKey e SameVolume são consultas de classificação: respondem mesmo com a raiz fora do ar (a fila precisa delas).
        public bool CanRecycle(string path) { return RecycleSupported && Plain(path).Length <= RecycleMaxPath; }

        public IList<string> Recycle(IList<string> paths)
        {
            lock (_lock)
            {
                var norm = paths.Select(Norm).ToList();
                foreach (string p in norm)
                {
                    CheckOnline(p);
                    if (!_nodes.ContainsKey(p)) throw new FileNotFoundException(p);
                }
                var tokens = new List<string>();
                foreach (string p in norm)
                {
                    if (_keepOnRecycle.Contains(p)) { tokens.Add(RecycleBin.NotDeleted); continue; }
                    var nodes = Subtree(p);
                    foreach (var n in nodes) _nodes.Remove(n.Path);
                    if (!RecycleSupported) { tokens.Add(null); continue; }
                    var rec = new Recycled { Original = p };
                    foreach (var n in nodes) rec.Entries.Add(new RecEntry { Rel = n.Path.Substring(p.Length), N = n });
                    string token = "recycle:" + (++_tokenSeq);
                    _recycled[token] = rec;
                    tokens.Add(token);
                }
                return tokens;
            }
        }

        public void Restore(string token, string originalPath)
        {
            lock (_lock)
            {
                string p = Norm(originalPath);
                CheckOnline(p);
                Recycled rec;
                if (token == null || !_recycled.TryGetValue(token, out rec)) throw new FileNotFoundException("token desconhecido");   // como a Lixeira de verdade
                // Como a Lixeira de verdade: o item só volta para o lugar de onde saiu, ou para o nome de verdade se saiu
                // com o nome provisório (o antigo posto de lado ao substituir).
                if (!string.Equals(rec.Original, p, StringComparison.OrdinalIgnoreCase) && !PathUtil.IsAsideOf(rec.Original, p))
                    throw new ArgumentException("este item não saiu deste lugar: " + p);
                if (_nodes.ContainsKey(p)) throw new IOException("destino ocupado: " + p);
                EnsureDir(PathUtil.Parent(p));
                foreach (var e in rec.Entries)
                {
                    e.N.Path = p + e.Rel;
                    _nodes[e.N.Path] = e.N;
                }
                _recycled.Remove(token);
            }
        }

        public long FreeSpace(string path)
        {
            lock (_lock)
            {
                string root = RootOf(path);
                CheckOnline(root);
                long cap;
                if (FreeSpaceUnknown || !_capacity.TryGetValue(root, out cap)) return -1;
                return Math.Max(0, cap - Used(root));
            }
        }

        public bool SameVolume(string a, string b) { return RootOf(a) == RootOf(b); }
        // Outro dispositivo montado numa pasta (como um volume montado em D:\fotos\cartao): o que está dentro dela é do
        // dispositivo de deviceRoot (DeviceKey e KindOf), e VolumeOf devolve a própria pasta. Como no Windows, a pasta
        // do ponto de montagem é um link de pasta (DirLink): a cópia não a percorre. A pasta tem de existir.
        public void Mount(string folder, string deviceRoot)
        {
            lock (_lock) _mounts.Add(new KeyValuePair<string, string>(Plain(folder).TrimEnd('\\'), RootOf(deviceRoot)));
            SetFlags(folder, ItemFlags.DirLink);
        }
        readonly List<KeyValuePair<string, string>> _mounts = new List<KeyValuePair<string, string>>();

        // A montagem mais funda que contém o caminho, ou null.
        KeyValuePair<string, string>? MountOf(string path)
        {
            lock (_lock)
            {
                string p = Plain(path);
                KeyValuePair<string, string>? best = null;
                foreach (KeyValuePair<string, string> m in _mounts)
                    if (PathUtil.IsSameOrInside(p, m.Key) && (best == null || m.Key.Length > best.Value.Key.Length)) best = m;
                return best;
            }
        }

        public string VolumeOf(string path)
        {
            KeyValuePair<string, string>? m = MountOf(path);
            return m != null ? m.Value.Key + "\\" : RootOf(path);
        }

        public string DeviceKey(string path)
        {
            Interlocked.Increment(ref _deviceKeyCalls);
            ManualResetEventSlim gate = DeviceKeyGate;
            if (gate != null) gate.Wait();
            KeyValuePair<string, string>? m = MountOf(path);
            return m != null ? m.Value.Value : RootOf(path);
        }

        public DeviceKind KindOf(string path)
        {
            KeyValuePair<string, string>? m = MountOf(path);
            lock (_lock)
            {
                DeviceKind k;
                return _kinds.TryGetValue(m != null ? m.Value.Value : RootOf(path), out k) ? k : DeviceKind.Shared;
            }
        }

        public bool IsOnline(string path)
        {
            lock (_lock)
            {
                bool off;
                return !(_offline.TryGetValue(RootOf(path), out off) && off);
            }
        }

        // ---- internos (sempre com _lock) ----
        static string RootOf(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("caminho vazio");
            string r = path.Length >= 3 ? path.Substring(0, 3) : (path.Length == 2 ? path + "\\" : path);
            return r.ToUpperInvariant();
        }

        string Norm(string path)
        {
            string p = Plain(path);
            foreach (KeyValuePair<string, string> a in _aliases)
            {
                if (!PathUtil.IsSameOrInside(p, a.Key)) continue;
                return Plain(a.Value.TrimEnd('\\') + "\\" + p.Substring(a.Key.TrimEnd('\\').Length).TrimStart('\\'));
            }
            return p;
        }

        static string Plain(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("caminho vazio");
            string p = path.Replace('/', '\\');
            if (p.Length > 3) p = p.TrimEnd('\\');
            else if (p.Length == 2 && p[1] == ':') p += "\\";
            return p;
        }

        void CheckOnline(string path)
        {
            bool off;
            if (_gone.Contains(RootOf(path))) throw new DirectoryNotFoundException("unidade não encontrada: " + RootOf(path));
            if (_offline.TryGetValue(RootOf(path), out off) && off) throw new IOException("volume fora do ar: " + RootOf(path));
        }

        void EnsureDir(string p)
        {
            if (string.IsNullOrEmpty(p)) return;
            Node n;
            if (_nodes.TryGetValue(p, out n))
            {
                if (!n.IsDir) throw new IOException("já existe um arquivo: " + p);
                return;
            }
            EnsureDir(PathUtil.Parent(p));
            _nodes[p] = new Node { Path = p, IsDir = true, Flags = ItemFlags.Directory };
        }

        List<Node> Subtree(string p)
        {
            string prefix = p.EndsWith("\\") ? p : p + "\\";
            var all = _nodes.Values.Where(n => string.Equals(n.Path, p, StringComparison.OrdinalIgnoreCase)
                || n.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            // DirLink é folha: o que está guardado sob o link fica onde está.
            var links = all.Where(n => (n.Flags & ItemFlags.DirLink) != 0).Select(n => n.Path + "\\").ToList();
            return all.Where(n => !links.Any(l => n.Path.StartsWith(l, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        long Used(string root)
        {
            long sum = 0;
            foreach (var n in _nodes.Values)
                if (!n.IsDir && RootOf(n.Path) == root) sum += n.Len;
            foreach (var r in _recycled.Values)
                if (RootOf(r.Original) == root)
                    foreach (var e in r.Entries) if (!e.N.IsDir) sum += e.N.Len;
            return sum;
        }

        static Item ToItem(Node n)
        {
            return new Item
            {
                Name = PathUtil.Name(n.Path), Path = n.Path, Size = n.IsDir ? 0 : n.Len,
                ModifiedUtc = n.Modified, CreatedUtc = n.Created, Flags = n.Flags
            };
        }

        sealed class MemReader : IReader, IIdentified
        {
            public string Id { get; set; }
            readonly MemLocation _m; readonly string _path; readonly byte[] _data; readonly int _len; int _pos;
            volatile bool _cancelled;
            public MemReader(MemLocation m, string path, byte[] data, int len) { _m = m; _path = path; _data = data; _len = len; }

            public void Cancel() { _cancelled = true; }

            public int Read(Block b)
            {
                if (_cancelled) throw new OperationCanceledException("leitura cancelada: " + _path);
                lock (_m._lock)
                {
                    _m.CheckOnline(_path);
                    if (_m._failRead.Contains(_path)) throw new IOException("falha de leitura: " + _path);
                }
                int n = Math.Min(b.Capacity, _len - _pos);
                if (n > 0) Marshal.Copy(_data, _pos, b.Ptr, n);
                _pos += n;
                b.Count = n;
                return n;
            }

            public void Dispose() { }
        }

        sealed class MemWriter : IWriter, IIdentified
        {
            public string Id { get; set; }
            readonly MemLocation _m; readonly string _final, _temp;
            bool _open = true, _done;
            public MemWriter(MemLocation m, string final, string temp) { _m = m; _final = final; _temp = temp; }

            public string TempPath { get { return _temp; } }

            public void Write(Block b)
            {
                ManualResetEventSlim gate = _m.WriteGate;
                if (gate != null) gate.Wait();
                if (_m.WriteDelayMs > 0) Thread.Sleep(_m.WriteDelayMs);
                lock (_m._lock)
                {
                    if (!_open) throw new ObjectDisposedException("writer");
                    _m.CheckOnline(_temp);
                    Node n;
                    if (!_m._nodes.TryGetValue(_temp, out n)) throw new IOException("temporário sumiu: " + _temp);
                    string root = RootOf(_temp);
                    long cap;
                    if (_m._capacity.TryGetValue(root, out cap) && _m.Used(root) + b.Count > cap)
                        throw new IOException("disco cheio", DiskFull);
                    if (n.Len + b.Count > n.Data.Length)
                        Array.Resize(ref n.Data, Math.Max(n.Len + b.Count, n.Data.Length * 2));
                    Marshal.Copy(b.Ptr, n.Data, n.Len, b.Count);
                    n.Len += b.Count;
                }
            }

            // Em memória não há o que descarregar: o flush só é contado.
            public void Close(bool flush)
            {
                lock (_m._lock)
                {
                    if (!_open) return;
                    _open = false;
                    if (flush) _m._flushedCloses++;
                    _m._openWriters--;
                    _m._openTemps.Remove(_temp);
                    Node n;
                    if (_m._corrupt.Contains(_final) && _m._nodes.TryGetValue(_temp, out n) && n.Len > 0)
                        n.Data[n.Len / 2] ^= 0xFF;
                }
            }

            public void Commit(Item source, bool replaceExisting)
            {
                Close(false);
                lock (_m._lock)
                {
                    _m.CheckOnline(_final);
                    Node n, old;
                    if (!_m._nodes.TryGetValue(_temp, out n)) throw new IOException("temporário sumiu: " + _temp);
                    if (_m._nodes.TryGetValue(_final, out old))
                    {
                        if (old.IsDir || !replaceExisting) throw new IOException("destino já existe: " + _final);
                        _m._nodes.Remove(_final);
                    }
                    _m._nodes.Remove(_temp);
                    n.Path = _final;
                    if (source != null)
                    {
                        n.Modified = source.ModifiedUtc;
                        n.Created = source.CreatedUtc;
                        n.Flags = source.Flags & (ItemFlags.ReadOnly | ItemFlags.Hidden);
                    }
                    _m._nodes[_final] = n;
                    _m._writeCount++;
                    _done = true;
                }
            }

            // Fora do ar (erro do dispositivo), nem apagar o temporário dá: ele fica. Com a unidade sumida, o apagar pelo
            // handle falha e o apagar pelo caminho diz "não encontrado": a mesma decisão do gravador de disco.
            public void Abort()
            {
                Close(false);
                lock (_m._lock)
                {
                    if (_m._gone.Contains(RootOf(_temp)))
                    {
                        // o temporário continua no pen drive: só a regra decide se quem chamou fica sabendo
                        if (FsWriter.NotFoundMeansDeleted(true, Native.ERROR_PATH_NOT_FOUND)) { _done = true; return; }
                        throw new IOException("o temporário não pôde ser apagado, a unidade sumiu: " + _temp);
                    }
                    _m.CheckOnline(_temp);
                    _m._nodes.Remove(_temp);
                    _done = true;
                }
            }

            // Como um handle de arquivo: soltar o gravador fecha, mas não apaga o temporário.
            public void Dispose() { Close(false); }
        }
    }
}
