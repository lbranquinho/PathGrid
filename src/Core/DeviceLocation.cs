using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PathGrid.Core
{
    // Um celular (ou câmera) ligado por cabo, visto como um local: lista, lê, cria pasta e grava quando o aparelho deixa.
    // O aparelho só conhece identificadores de objeto; os caminhos daqui são pelos nomes, e cada pasta listada guarda o
    // nome → identificador. Dois objetos com o mesmo nome na mesma pasta (o aparelho permite) aparecem como "nome" e
    // "nome (2)", sempre na mesma ordem (a dos identificadores).
    // O que o aparelho não tem: identidade de arquivo, Lixeira, renomear e data exata na gravação. Por isso mover fica
    // desligado para aparelhos (DeviceRules.TextNoMove).
    // Um aparelho que sai não é esperado de volta (IsOnline é sempre true): cada item que faltava termina com o erro.
    public sealed class DeviceLocation : ILocation
    {
        static readonly object InstanceSync = new object();
        static DeviceLocation _instance;

        // O dos aparelhos de verdade (WPD).
        public static DeviceLocation Instance
        {
            get
            {
                lock (InstanceSync)
                {
                    if (_instance == null) _instance = new DeviceLocation(new WpdBackend());
                    return _instance;
                }
            }
        }

#if DEV
        // O condutor de teste troca os aparelhos de verdade por um de mentira, antes de a janela abrir.
        internal static void Use(IDeviceBackend backend)
        {
            lock (InstanceSync) _instance = new DeviceLocation(backend);
        }
#endif

        sealed class Entry
        {
            public string Id;
            public Item Item;   // o molde; quem pede recebe uma cópia
        }

        sealed class Dir
        {
            public readonly Dictionary<string, Entry> ByName = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            public readonly List<Entry> Order = new List<Entry>();
            public int Tick;
        }

        sealed class Target
        {
            public DeviceInfo Device;
            public string Id;     // null: o próprio aparelho
            public Item Item;
        }

        readonly IDeviceBackend _backend;
        readonly object _sync = new object();
        readonly Dictionary<string, Dir> _dirs = new Dictionary<string, Dir>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, DeviceInfo> _devices;   // pelo trecho do caminho; null: ainda não lidos
        string _deviceIds = "";

        public DeviceLocation(IDeviceBackend backend)
        {
            if (backend == null) throw new ArgumentNullException("backend");
            _backend = backend;
        }

        // ---- aparelhos ----

        // Os aparelhos ligados agora: o trecho do caminho de cada um e o nome. Dois com o mesmo nome viram "nome" e
        // "nome (2)". Lê de novo a cada chamada.
        public IList<KeyValuePair<string, DeviceInfo>> Devices()
        {
            var list = new List<DeviceInfo>(_backend.Devices() ?? new DeviceInfo[0]);
            list.Sort(delegate(DeviceInfo a, DeviceInfo b) { return string.CompareOrdinal(a.Id, b.Id); });
            var map = new Dictionary<string, DeviceInfo>(StringComparer.OrdinalIgnoreCase);
            var order = new List<KeyValuePair<string, DeviceInfo>>();
            var ids = new System.Text.StringBuilder();
            foreach (DeviceInfo d in list)
            {
                string name = string.IsNullOrEmpty(d.Name) ? "Aparelho" : d.Name;
                string segment = PathUtil.KeepBothName(DevicePath.SafeName(name), map.ContainsKey);
                map[segment] = d;
                order.Add(new KeyValuePair<string, DeviceInfo>(segment, d));
                ids.Append(d.Id).Append('\n');
            }
            lock (_sync)
            {
                // Mudou o conjunto (um aparelho saiu, ou saiu e voltou): os identificadores guardados não valem mais.
                if (ids.ToString() != _deviceIds) _dirs.Clear();
                _deviceIds = ids.ToString();
                _devices = map;
            }
            return order;
        }

        DeviceInfo FindDevice(string segment)
        {
            DeviceInfo d;
            lock (_sync)
                if (_devices != null && _devices.TryGetValue(segment, out d)) return d;
            Devices();
            lock (_sync) return _devices != null && _devices.TryGetValue(segment, out d) ? d : null;
        }

        // O aparelho saiu: nada guardado vale mais.
        void Forget()
        {
            lock (_sync)
            {
                _dirs.Clear();
                _devices = null;
                _deviceIds = "";
            }
        }

        // Uma falha de quem fala com o aparelho. Se pela regra única (DeviceRules.IsGone) o aparelho sumiu, nada
        // guardado vale mais e o erro que segue é sempre DeviceGoneException; qualquer outra falha segue como veio.
        void Lost(IOException ex)
        {
            if (!DeviceRules.IsGone(ex)) return;
            Forget();
            if (!(ex is DeviceGoneException)) throw new DeviceGoneException();
        }

        T Ask<T>(Func<T> call)
        {
            try { return call(); }
            catch (IOException ex)
            {
                Lost(ex);
                throw;
            }
        }

        void ForgetDir(string dirPath)
        {
            lock (_sync) _dirs.Remove(DevicePath.Clean(dirPath));
        }

        // Uma operação sobre o objeto de um caminho. O identificador vem da listagem guardada da pasta, que pode ter
        // envelhecido (alguém mexeu no aparelho por fora): se o nome não está nela, ou se o aparelho diz que o objeto
        // não existe, a pasta é esquecida, o caminho é resolvido de novo uma vez e a operação se repete. op recebe
        // null quando o caminho não existe.
        T OnObject<T>(string path, Func<Target, T> op)
        {
            Target t = Resolve(path, CancellationToken.None, true);
            try { return op(t); }
            catch (IOException ex)
            {
                if (t == null || t.Id == null || !DeviceRules.IsNotFound(ex)) throw;
            }
            ForgetDir(PathUtil.Parent(DevicePath.Clean(path)));
            return op(Resolve(path, CancellationToken.None, true));
        }

        // ---- nome → identificador ----

        static Item DirItem(string name, string path)
        {
            return new Item { Name = name, Path = path, Flags = ItemFlags.Directory };
        }

        static Item Copy(Item mold)
        {
            return new Item { Name = mold.Name, Size = mold.Size, ModifiedUtc = mold.ModifiedUtc, CreatedUtc = mold.CreatedUtc, Flags = mold.Flags };
        }

        // O objeto do caminho, ou null se não existe. Nunca para a raiz "aparelho:". Lança DeviceGoneException para um
        // caminho de dentro de um aparelho que não está ligado.
        Target Resolve(string path, CancellationToken ct)
        {
            return Resolve(path, ct, false);
        }

        // fresh: um nome que não está na listagem guardada faz a pasta ser lida de novo, por mais nova que ela seja.
        Target Resolve(string path, CancellationToken ct, bool fresh)
        {
            string clean = DevicePath.Clean(path);
            string[] parts = DevicePath.Parts(clean);
            if (parts.Length == 0) return null;
            DeviceInfo device = FindDevice(parts[0]);
            // O aparelho não está ligado: ele mesmo "não existe"; o que fica dentro dele não pode ser consultado, e o
            // erro diz isso (é o que aparece em cada item de um trabalho quando o cabo sai).
            if (device == null)
            {
                if (parts.Length == 1) return null;
                throw new DeviceGoneException();
            }
            if (parts.Length == 1) return new Target { Device = device, Item = DirItem(parts[0], DevicePath.Of(parts[0])) };

            string parent = PathUtil.Parent(clean), name = parts[parts.Length - 1];
            Dir dir;
            lock (_sync) _dirs.TryGetValue(parent, out dir);
            bool justRead = dir == null;
            if (dir == null) dir = ReadDir(parent, ct, null);
            if (dir == null) return null;
            Entry e;
            if (!dir.ByName.TryGetValue(name, out e))
            {
                // A listagem guardada pode ser velha: o item pode ter chegado depois dela.
                if (justRead) return null;
                if (!fresh && unchecked(Environment.TickCount - dir.Tick) < Tuning.DeviceCacheMs) return null;
                dir = ReadDir(parent, ct, null);
                if (dir == null || !dir.ByName.TryGetValue(name, out e)) return null;
            }
            Item item = Copy(e.Item);
            item.Path = clean;
            return new Target { Device = device, Id = e.Id, Item = item };
        }

        // Lê a pasta no aparelho e guarda. null: a pasta não existe (ou é um arquivo). each recebe cada item, na ordem.
        Dir ReadDir(string dirPath, CancellationToken ct, Action<Item> each)
        {
            string clean = DevicePath.Clean(dirPath);
            Target t = Resolve(clean, ct);
            if (t == null || !t.Item.IsDir) return null;
            string device = t.Device.Id;
            IList<string> found;
            try { found = Ask(() => _backend.ChildIds(device, t.Id)); }
            catch (IOException ex)
            {
                // o identificador guardado desta pasta ficou velho: resolve de novo uma vez
                if (t.Id == null || !DeviceRules.IsNotFound(ex)) throw;
                ForgetDir(PathUtil.Parent(clean));
                Target again = Resolve(clean, ct, true);
                if (again == null || !again.Item.IsDir) return null;
                t = again;
                found = Ask(() => _backend.ChildIds(device, again.Id));
            }
            var ids = new List<string>(found ?? new string[0]);
            ids.Sort(string.CompareOrdinal);   // a mesma ordem a cada leitura: "nome (2)" é sempre o mesmo objeto
            var dir = new Dir();
            foreach (string id in ids)
            {
                ct.ThrowIfCancellationRequested();
                DeviceObject o = Ask(() => _backend.Describe(device, id));
                if (o == null) continue;   // saiu entre a lista e a consulta
                string name = PathUtil.KeepBothName(DevicePath.SafeName(o.Name), dir.ByName.ContainsKey);
                var mold = new Item
                {
                    Name = name, Size = o.IsDir ? 0 : Math.Max(0, o.Size), ModifiedUtc = o.ModifiedUtc, CreatedUtc = o.CreatedUtc,
                    Flags = o.IsDir ? ItemFlags.Directory : ItemFlags.None
                };
                var e = new Entry { Id = id, Item = mold };
                dir.ByName[name] = e;
                dir.Order.Add(e);
                if (each != null)
                {
                    Item item = Copy(mold);
                    item.Dir = clean;
                    each(item);
                }
            }
            dir.Tick = Environment.TickCount;
            lock (_sync)
            {
                if (_dirs.Count >= Tuning.DeviceCacheDirs && !_dirs.ContainsKey(clean)) _dirs.Clear();
                _dirs[clean] = dir;
            }
            return dir;
        }

        // Este local acabou de criar o item: a listagem guardada da pasta dele passa a tê-lo.
        void Added(string path, string id, long size, bool isDir)
        {
            string clean = DevicePath.Clean(path), parent = PathUtil.Parent(clean), name = PathUtil.Name(clean);
            lock (_sync)
            {
                Dir dir;
                if (!_dirs.TryGetValue(parent, out dir)) return;
                if (id == null || dir.ByName.ContainsKey(name))
                {
                    _dirs.Remove(parent);   // não dá para saber qual é qual: a próxima consulta lê de novo
                    return;
                }
                DateTime now = DateTime.UtcNow;
                var e = new Entry
                {
                    Id = id,
                    Item = new Item { Name = name, Size = size, ModifiedUtc = now, CreatedUtc = now, Flags = isDir ? ItemFlags.Directory : ItemFlags.None }
                };
                dir.ByName[name] = e;
                dir.Order.Add(e);
                dir.Tick = Environment.TickCount;   // a pasta acabou de ser mexida por aqui: a listagem guardada está em dia
            }
        }

        void Removed(string path)
        {
            string clean = DevicePath.Clean(path), parent = PathUtil.Parent(clean), name = PathUtil.Name(clean);
            lock (_sync)
            {
                _dirs.Remove(clean);
                Dir dir;
                Entry e;
                if (_dirs.TryGetValue(parent, out dir) && dir.ByName.TryGetValue(name, out e))
                {
                    dir.ByName.Remove(name);
                    dir.Order.Remove(e);
                }
            }
        }

        // ---- listar e consultar ----

        public void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = new List<Item>();
            if (DevicePath.IsRoot(dir))
            {
                foreach (KeyValuePair<string, DeviceInfo> d in Ask(() => Devices()))
                    chunk.Add(new Item { Name = d.Key, Dir = DevicePath.Root, Flags = ItemFlags.Directory });
                if (chunk.Count > 0) onChunk(chunk);
                return;
            }
            // Cada item custa uma consulta ao aparelho: o que já chegou é entregue de tempos em tempos.
            int last = Environment.TickCount;
            Dir read = ReadDir(dir, ct, delegate(Item it)
            {
                chunk.Add(it);
                int now = Environment.TickCount;
                if (chunk.Count < Tuning.ListChunk && unchecked(now - last) < Tuning.DeviceListFlushMs) return;
                onChunk(chunk);
                chunk = new List<Item>();
                last = now;
            });
            if (read == null) throw new DirectoryNotFoundException("A pasta não existe no aparelho. (" + dir + ")");
            if (chunk.Count > 0) onChunk(chunk);
        }

        public Item Stat(string path)
        {
            if (!DevicePath.Is(path)) return null;
            if (DevicePath.IsRoot(path)) return DirItem(DevicePath.RootLabel, DevicePath.Root);
            string[] valid;
            if (!DevicePath.TryParts(path, out valid)) return null;   // caminho que não é de aparelho nenhum: não existe
            Target t = Resolve(path, CancellationToken.None);
            return t == null ? null : t.Item;
        }

        // ---- ler ----

        public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false)
        {
            return OnObject<IReader>(path, delegate(Target t)
            {
                if (t == null) throw new FileNotFoundException("O arquivo não existe no aparelho. (" + path + ")", path);
                if (t.Item.IsDir) throw new IOException("É uma pasta. (" + path + ")");
                return new Reader(Ask(() => _backend.OpenRead(t.Device.Id, t.Id)), this);
            });
        }

        sealed class Reader : IReader
        {
            readonly IDeviceStream _stream;
            readonly DeviceLocation _owner;
            volatile bool _cancelled;
            int _disposed;

            public Reader(IDeviceStream stream, DeviceLocation owner)
            {
                _stream = stream;
                _owner = owner;
            }

            // O bloco sai cheio, menos o último: o gravador sem cache do disco só aceita o último incompleto.
            public int Read(Block b)
            {
                int filled = 0;
                while (filled < b.Capacity)
                {
                    if (_cancelled) throw new OperationCanceledException();
                    int n;
                    try { n = _stream.Read(b.Ptr + filled, b.Capacity - filled); }
                    catch (IOException ex)
                    {
                        _owner.Lost(ex);
                        throw;
                    }
                    if (n <= 0) break;
                    filled += n;
                }
                b.Count = filled;
                return filled;
            }

            public void Cancel()
            {
                _cancelled = true;
                if (Thread.VolatileRead(ref _disposed) == 0) _stream.Cancel();
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                try { _stream.Dispose(); }
                catch (Exception) { }   // o aparelho já saiu: não há o que fechar
            }
        }

        // ---- gravar ----

        // O objeto só nasce no aparelho com o Commit: não existe temporário visível, e uma gravação interrompida não
        // deixa nada. O aparelho quer o tamanho antes do primeiro byte: sizeHint é o tamanho, e se o que chegar for
        // diferente a gravação é desfeita.
        public IWriter OpenWrite(string finalPath, long sizeHint)
        {
            if (DevicePath.Parts(finalPath).Length < 3) throw new IOException(DeviceRules.TextNotHere);
            return new Writer(this, DevicePath.Clean(finalPath), Math.Max(0, sizeHint));
        }

        sealed class Writer : IWriter
        {
            readonly DeviceLocation _owner;
            readonly string _final;
            readonly long _size;
            IDeviceSink _sink;
            long _written;
            bool _done;

            public Writer(DeviceLocation owner, string finalPath, long size)
            {
                _owner = owner;
                _final = finalPath;
                _size = size;
            }

            public string TempPath { get { return _final; } }

            void Open()
            {
                if (_sink != null) return;
                string parent = PathUtil.Parent(_final);
                _sink = _owner.OnObject<IDeviceSink>(parent, delegate(Target dir)
                {
                    if (dir == null || !dir.Item.IsDir) throw new DirectoryNotFoundException("A pasta não existe no aparelho. (" + parent + ")");
                    return _owner.Ask(() => _owner._backend.Create(dir.Device.Id, dir.Id, PathUtil.Name(_final), _size));
                });
            }

            public void Write(Block b)
            {
                if (_done) throw new ObjectDisposedException("DeviceLocation.Writer");
                Open();
                _owner.Ask(delegate { _sink.Write(b.Ptr, b.Count); return 0; });
                _written += b.Count;
            }

            public void Close(bool flush) { }

            public void Commit(Item source, bool replaceExisting)
            {
                if (_done) throw new ObjectDisposedException("DeviceLocation.Writer");
                if (_owner.Stat(_final) != null)
                {
                    if (replaceExisting) throw new IOException(DeviceRules.TextNoReplace);
                    throw Native.Error(Native.ERROR_ALREADY_EXISTS, _final);
                }
                Open();   // arquivo de 0 bytes: nenhum Write chegou
                if (_written != _size)
                {
                    Abort();   // já: o que foi enviado é desfeito antes de o erro subir
                    throw new IOException("O arquivo mudou de tamanho durante a cópia e não foi gravado no aparelho. (" + _final + ")");
                }
                string id = _owner.Ask(() => _sink.Commit());
                _done = true;
                _owner.Added(_final, id, _written, false);
            }

            public void Abort()
            {
                if (_done) return;
                _done = true;
                // Sem Commit o objeto não existe no aparelho: mesmo que o aparelho já tenha saído, nada fica para trás.
                if (_sink != null)
                    try { _sink.Abort(); }
                    catch (Exception) { }
            }

            public void Dispose()
            {
                try { Abort(); }
                catch (Exception) { }
                if (_sink != null)
                    try { _sink.Dispose(); }
                    catch (Exception) { }
            }
        }

        public void CreateDir(string path)
        {
            string clean = DevicePath.Clean(path);
            Item it = Stat(clean);
            if (it != null)
            {
                if (it.IsDir) return;
                throw Native.Error(Native.ERROR_ALREADY_EXISTS, clean);
            }
            if (DevicePath.Parts(clean).Length < 3) throw new IOException(DeviceRules.TextNoFolderHere);
            string parent = PathUtil.Parent(clean);
            CreateDir(parent);
            string id = OnObject<string>(parent, delegate(Target dir)
            {
                if (dir == null) throw new DirectoryNotFoundException("A pasta não existe no aparelho. (" + parent + ")");
                return Ask(() => _backend.CreateFolder(dir.Device.Id, dir.Id, PathUtil.Name(clean)));
            });
            Added(clean, id, 0, true);
        }

        // Só o nome, na mesma pasta. Falha se newPath existe; trocar só a caixa das letras pode.
        public void Rename(string path, string newPath)
        {
            string from = DevicePath.Clean(path), to = DevicePath.Clean(newPath);
            if (DevicePath.Parts(from).Length < 3) throw new IOException(DeviceRules.TextNoRenameHere);
            if (!string.Equals(PathUtil.Parent(from), PathUtil.Parent(to), StringComparison.OrdinalIgnoreCase))
                throw new IOException(DeviceRules.TextNoMove);
            bool caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
            OnObject<int>(from, delegate(Target t)
            {
                if (t == null) throw new FileNotFoundException("O item não existe no aparelho. (" + from + ")", from);
                if (!caseOnly && Stat(to) != null) throw Native.Error(Native.ERROR_ALREADY_EXISTS, to);
                return Ask(delegate { _backend.Rename(t.Device.Id, t.Id, PathUtil.Name(to)); return 0; });
            });
            lock (_sync) _dirs.Clear();   // os caminhos guardados abaixo do nome antigo não valem mais
        }

        // ---- apagar (só o desfazer de uma cópia para o aparelho chega aqui; o comando Excluir fica desligado) ----

        public void DeletePermanent(string path)
        {
            DeletePermanent(path, null, null);
        }

        public void DeletePermanent(string path, Action checkpoint, Action<string> deleted)
        {
            string clean = DevicePath.Clean(path);
            if (DevicePath.Parts(clean).Length < 3) throw new IOException(DeviceRules.TextStorageStays);
            Target t = Resolve(clean, CancellationToken.None);
            if (t == null) return;
            if (t.Item.IsDir)
            {
                Dir dir = ReadDir(clean, CancellationToken.None, null);
                if (dir != null)
                    foreach (Entry e in new List<Entry>(dir.Order))
                    {
                        if (checkpoint != null) checkpoint();
                        DeletePermanent(PathUtil.Combine(clean, e.Item.Name), checkpoint, deleted);
                    }
            }
            try { Ask(delegate { _backend.Delete(t.Device.Id, t.Id); return 0; }); }
            catch (IOException ex)
            {
                // identificador velho: resolve de novo uma vez; se o item já não existe, não há o que apagar
                if (!DeviceRules.IsNotFound(ex)) throw;
                ForgetDir(PathUtil.Parent(clean));
                Target again = Resolve(clean, CancellationToken.None, true);
                if (again != null) Ask(delegate { _backend.Delete(again.Device.Id, again.Id); return 0; });
            }
            Removed(clean);
            if (deleted != null) deleted(clean);
        }

        public void RemoveEmptyDir(string path)
        {
            string clean = DevicePath.Clean(path);
            if (DevicePath.Parts(clean).Length < 3) throw new IOException(DeviceRules.TextStorageStays);
            Target t = Resolve(clean, CancellationToken.None);
            if (t == null) return;
            Dir dir = ReadDir(clean, CancellationToken.None, null);
            if (dir == null) throw new IOException("Não é uma pasta. (" + clean + ")");
            if (dir.Order.Count > 0) throw new IOException("A pasta não está vazia. (" + clean + ")", unchecked((int)0x80070091));
            Ask(delegate { _backend.Delete(t.Device.Id, t.Id); return 0; });
            Removed(clean);
        }

        // ---- o que o aparelho não tem ----

        public string FileId(string path) { return null; }
        public bool CanRecycle(string path) { return false; }
        public void Restore(string token, string originalPath) { throw new IOException("O aparelho não tem Lixeira."); }

        public IList<string> Recycle(IList<string> paths)
        {
            var list = new List<string>();
            foreach (string p in paths) list.Add(RecycleBin.NotDeleted);
            return list;
        }

        // Um caminho de aparelho não tem outro caminho que chegue ao mesmo lugar: ele é o caminho de verdade. Sem falar
        // com o aparelho.
        public string RealPath(string path)
        {
            return DevicePath.Is(path) ? DevicePath.Clean(path) : null;
        }

        // ---- volume e dispositivo (pelo texto do caminho, sem falar com o aparelho) ----

        public long FreeSpace(string path)
        {
            try
            {
                string[] parts = DevicePath.Parts(path);
                if (parts.Length < 2) return -1;
                Target storage = Resolve(PathUtil.Combine(DevicePath.Of(parts[0]), parts[1]), CancellationToken.None);
                return storage == null ? -1 : Ask(() => _backend.FreeSpace(storage.Device.Id, storage.Id));
            }
            catch (Exception) { return -1; }
        }

        // Nunca "o mesmo volume": mover dentro do aparelho não vira um renomear.
        public bool SameVolume(string a, string b) { return false; }

        public string VolumeOf(string path)
        {
            string[] parts;
            DevicePath.TryParts(path, out parts);
            return parts.Length == 0 ? null : DevicePath.Of(parts[0]);
        }

        public string DeviceKey(string path)
        {
            string[] parts;
            DevicePath.TryParts(path, out parts);
            return parts.Length == 0 ? null : "aparelho:" + parts[0].ToUpperInvariant();
        }

        // Um trabalho por vez em cada aparelho: ele atende um pedido de cada vez.
        public DeviceKind KindOf(string path) { return DeviceKind.Exclusive; }

        // Sempre true: um aparelho que saiu não é esperado de volta (ao voltar, os objetos têm outros identificadores e
        // o iPhone pede "Confiar" de novo). A ação que falhou termina com o erro do aparelho.
        public bool IsOnline(string path) { return true; }
    }
}
