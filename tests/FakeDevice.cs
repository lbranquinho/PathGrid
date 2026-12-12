using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PathGrid.Tests
{
    // Um celular de mentira, na memória, atrás da mesma interface que o WPD de verdade atende. Os objetos têm
    // identificador e nome como no aparelho: o nome pode repetir na mesma pasta e ter caracteres que o Windows proíbe.
    sealed class FakeDevice : IDeviceBackend
    {
        public sealed class Obj
        {
            public string Id, Parent, Name;
            public bool IsDir;
            public byte[] Data;
            public DateTime Modified;
        }

        public const string DeviceId = @"\\?\usb#vid_0000&pid_0000#teste#{6ac27878-a6fa-4155-ba85-f98f491d4f33}";
        public string DeviceName = "Celular de Teste";
        public readonly List<Obj> Objects = new List<Obj>();
        readonly object _sync = new object();
        int _next;

        public volatile bool Plugged = true;
        public bool ReadOnly;                 // como o iPhone: criar, renomear e apagar são recusados
        public long PullAfterBytes = -1;      // depois de tantos bytes lidos (somando tudo), o aparelho sai
        public int ReadChunk = 64 * 1024;
        public long BytesRead;
        public int Enumerations, OpenStreams, OpenSinks;
        public ManualResetEventSlim ReadGate; // não nulo e fechado: a leitura fica presa até abrir (ou cancelar)
        public Exception ReadFailure;         // não nulo: toda leitura falha com ela (o driver informando um erro)
        public int SinksCreated;

        public string AddDir(string parent, string name)
        {
            return Add(parent, name, null, true, DateTime.MinValue);
        }

        public string AddFile(string parent, string name, byte[] data, DateTime modifiedUtc)
        {
            return Add(parent, name, data, false, modifiedUtc);
        }

        // id fixo: para montar a mesma pasta em outra ordem de chegada
        public string AddFile(string id, string parent, string name, byte[] data, DateTime modifiedUtc)
        {
            lock (_sync) Objects.Add(new Obj { Id = id, Parent = parent, Name = name, Data = data, Modified = modifiedUtc });
            return id;
        }

        string Add(string parent, string name, byte[] data, bool dir, DateTime modifiedUtc)
        {
            lock (_sync)
            {
                string id = "o" + (++_next).ToString("X4");
                Objects.Add(new Obj { Id = id, Parent = parent, Name = name, Data = data, IsDir = dir, Modified = modifiedUtc });
                return id;
            }
        }

        public Obj Find(string id)
        {
            lock (_sync) return Objects.Find(o => o.Id == id);
        }

        public Obj FindByName(string parent, string name)
        {
            lock (_sync) return Objects.Find(o => o.Parent == parent && o.Name == name);
        }

        // Alguém apagou no próprio aparelho: o objeto e o que há dentro dele somem.
        public void RemoveOutside(string id)
        {
            lock (_sync) Objects.RemoveAll(o => o.Id == id || o.Parent == id);
        }

        public int CountIn(string parent)
        {
            lock (_sync) return Objects.FindAll(o => o.Parent == parent).Count;
        }

        void Check(string device)
        {
            if (!Plugged || device != DeviceId) throw new DeviceGoneException();
        }

        void Writable()
        {
            if (ReadOnly) throw new IOException(DeviceRules.TextRefused);
        }

        public IList<DeviceInfo> Devices()
        {
            var list = new List<DeviceInfo>();
            if (Plugged) list.Add(new DeviceInfo { Id = DeviceId, Name = DeviceName });
            return list;
        }

        public IList<string> ChildIds(string device, string parentId)
        {
            Check(device);
            Interlocked.Increment(ref Enumerations);
            if (parentId != null && Find(parentId) == null) throw new FileNotFoundException("objeto inexistente: " + parentId);
            var ids = new List<string>();
            lock (_sync)
                for (int i = Objects.Count - 1; i >= 0; i--)   // de trás para a frente: a ordem do aparelho não é a dos nomes
                    if (Objects[i].Parent == parentId) ids.Add(Objects[i].Id);
            return ids;
        }

        public DeviceObject Describe(string device, string objectId)
        {
            Check(device);
            Obj o = Find(objectId);
            if (o == null) return null;
            return new DeviceObject
            {
                Id = o.Id, Name = o.Name, IsDir = o.IsDir, Size = o.Data == null ? 0 : o.Data.Length,
                ModifiedUtc = o.Modified, CreatedUtc = o.Modified
            };
        }

        public IDeviceStream OpenRead(string device, string objectId)
        {
            Check(device);
            Obj o = Find(objectId);
            if (o == null || o.IsDir) throw new FileNotFoundException("objeto inexistente: " + objectId);
            Interlocked.Increment(ref OpenStreams);
            return new Stream(this, o.Data ?? new byte[0]);
        }

        sealed class Stream : IDeviceStream
        {
            readonly FakeDevice _d;
            readonly byte[] _data;
            int _at, _closed;
            volatile bool _cancelled;

            public Stream(FakeDevice d, byte[] data) { _d = d; _data = data; }

            public int Read(IntPtr buffer, int count)
            {
                ManualResetEventSlim gate = _d.ReadGate;
                while (gate != null && !gate.IsSet && !_cancelled) gate.Wait(10);
                if (_cancelled) throw new OperationCanceledException();
                if (_d.ReadFailure != null) throw _d.ReadFailure;
                if (!_d.Plugged) throw new DeviceGoneException();
                int n = Math.Min(Math.Min(count, _d.ReadChunk), _data.Length - _at);
                if (_d.PullAfterBytes >= 0 && Interlocked.Read(ref _d.BytesRead) + n > _d.PullAfterBytes)
                {
                    _d.Plugged = false;   // o cabo saiu no meio deste arquivo
                    throw new DeviceGoneException();
                }
                if (n <= 0) return 0;
                Marshal.Copy(_data, _at, buffer, n);
                _at += n;
                Interlocked.Add(ref _d.BytesRead, n);
                return n;
            }

            public void Cancel() { _cancelled = true; }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _closed, 1) == 0) Interlocked.Decrement(ref _d.OpenStreams);
            }
        }

        public string CreateFolder(string device, string parentId, string name)
        {
            Check(device);
            Writable();
            if (parentId == null) throw new IOException(DeviceRules.TextNoFolderHere);
            if (Find(parentId) == null) throw new FileNotFoundException("objeto inexistente: " + parentId);
            return AddDir(parentId, name);
        }

        public IDeviceSink Create(string device, string parentId, string name, long size)
        {
            Check(device);
            Writable();
            if (parentId == null) throw new IOException(DeviceRules.TextNotHere);
            if (Find(parentId) == null) throw new FileNotFoundException("objeto inexistente: " + parentId);
            Interlocked.Increment(ref OpenSinks);
            Interlocked.Increment(ref SinksCreated);
            return new Sink(this, parentId, name, size);
        }

        sealed class Sink : IDeviceSink
        {
            readonly FakeDevice _d;
            readonly string _parent, _name;
            readonly long _size;
            readonly MemoryStream _data = new MemoryStream();
            int _closed;

            public Sink(FakeDevice d, string parent, string name, long size) { _d = d; _parent = parent; _name = name; _size = size; }

            public void Write(IntPtr buffer, int count)
            {
                if (!_d.Plugged) throw new DeviceGoneException();
                var part = new byte[count];
                Marshal.Copy(buffer, part, 0, count);
                _data.Write(part, 0, count);
            }

            public string Commit()
            {
                if (!_d.Plugged) throw new DeviceGoneException();
                if (_data.Length != _size) throw new IOException("tamanho declarado " + _size + ", recebido " + _data.Length);
                string id = _d.AddFile(_parent, _name, _data.ToArray(), DateTime.UtcNow);
                Dispose();
                return id;
            }

            public void Abort() { Dispose(); }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _closed, 1) == 0) Interlocked.Decrement(ref _d.OpenSinks);
            }
        }

        public void Delete(string device, string objectId)
        {
            Check(device);
            Writable();
            lock (_sync)
            {
                if (Objects.Exists(o => o.Parent == objectId)) throw new IOException("a pasta não está vazia");
                if (Objects.RemoveAll(o => o.Id == objectId) == 0) throw new FileNotFoundException("objeto inexistente: " + objectId);
            }
        }

        public void Rename(string device, string objectId, string newName)
        {
            Check(device);
            Writable();
            Obj o = Find(objectId);
            if (o == null) throw new FileNotFoundException("objeto inexistente: " + objectId);
            o.Name = newName;
        }

        public long FreeSpace(string device, string storageId)
        {
            Check(device);
            return 123456789;
        }
    }
}
