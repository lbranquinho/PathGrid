#if DEV
using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PathGrid.App
{
    // Aparelho de mentira do condutor de teste (/aparelho=<pasta>[:leitura][:lento]): uma pasta do disco aparece como o
    // armazenamento de um celular, atrás da mesma interface que o WPD atende. Serve para ver a janela funcionando sem
    // celular ligado. :leitura recusa gravar, como o iPhone; :lento demora em cada consulta, como um aparelho de verdade.
    sealed class DevDevice : IDeviceBackend
    {
        const string Id = "aparelho-de-teste";
        readonly string _root;
        readonly bool _readOnly;
        readonly int _delayMs;

        public DevDevice(string folder, bool readOnly, bool slow)
        {
            _root = Path.GetFullPath(folder).TrimEnd('\\');
            _readOnly = readOnly;
            _delayMs = slow ? 20 : 0;
        }

        void Check(string device)
        {
            if (device != Id || !Directory.Exists(_root)) throw new DeviceGoneException();
        }

        void Writable()
        {
            if (_readOnly) throw new IOException(DeviceRules.TextRefused);
        }

        public IList<DeviceInfo> Devices()
        {
            var list = new List<DeviceInfo>();
            if (Directory.Exists(_root)) list.Add(new DeviceInfo { Id = Id, Name = "Celular de teste" });
            return list;
        }

        public IList<string> ChildIds(string device, string parentId)
        {
            Check(device);
            if (parentId == null) return new List<string> { _root };
            return new List<string>(Directory.GetFileSystemEntries(parentId));
        }

        public DeviceObject Describe(string device, string objectId)
        {
            Check(device);
            if (_delayMs > 0) Thread.Sleep(_delayMs);
            if (objectId == _root) return new DeviceObject { Id = objectId, Name = "Armazenamento interno", IsDir = true };
            if (Directory.Exists(objectId))
                return new DeviceObject { Id = objectId, Name = Path.GetFileName(objectId), IsDir = true, ModifiedUtc = Directory.GetLastWriteTimeUtc(objectId) };
            var f = new FileInfo(objectId);
            if (!f.Exists) return null;
            return new DeviceObject { Id = objectId, Name = f.Name, Size = f.Length, ModifiedUtc = f.LastWriteTimeUtc, CreatedUtc = f.CreationTimeUtc };
        }

        public IDeviceStream OpenRead(string device, string objectId)
        {
            Check(device);
            return new Reader(new FileStream(objectId, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        }

        sealed class Reader : IDeviceStream
        {
            readonly FileStream _file;
            readonly byte[] _buffer = new byte[Tuning.DeviceReadChunk];
            volatile bool _cancelled;

            public Reader(FileStream file) { _file = file; }

            public int Read(IntPtr buffer, int count)
            {
                if (_cancelled) throw new OperationCanceledException();
                int n = _file.Read(_buffer, 0, Math.Min(count, _buffer.Length));
                if (n > 0) Marshal.Copy(_buffer, 0, buffer, n);
                return n;
            }

            public void Cancel() { _cancelled = true; }
            public void Dispose() { _file.Dispose(); }
        }

        public string CreateFolder(string device, string parentId, string name)
        {
            Check(device);
            Writable();
            if (parentId == null) throw new IOException(DeviceRules.TextNoFolderHere);
            string path = Path.Combine(parentId, name);
            Directory.CreateDirectory(path);
            return path;
        }

        public IDeviceSink Create(string device, string parentId, string name, long size)
        {
            Check(device);
            Writable();
            if (parentId == null) throw new IOException(DeviceRules.TextNotHere);
            return new Sink(Path.Combine(parentId, name), size);
        }

        // Como no aparelho: nada aparece na pasta antes do Commit.
        sealed class Sink : IDeviceSink
        {
            readonly string _path;
            readonly long _size;
            readonly MemoryStream _data = new MemoryStream();

            public Sink(string path, long size) { _path = path; _size = size; }

            public void Write(IntPtr buffer, int count)
            {
                var part = new byte[count];
                Marshal.Copy(buffer, part, 0, count);
                _data.Write(part, 0, count);
            }

            public string Commit()
            {
                if (_data.Length != _size) throw new IOException("tamanho declarado " + _size + ", recebido " + _data.Length);
                File.WriteAllBytes(_path, _data.ToArray());
                return _path;
            }

            public void Abort() { }
            public void Dispose() { _data.Dispose(); }
        }

        public void Delete(string device, string objectId)
        {
            Check(device);
            Writable();
            if (Directory.Exists(objectId)) Directory.Delete(objectId, false);
            else File.Delete(objectId);
        }

        public void Rename(string device, string objectId, string newName)
        {
            Check(device);
            Writable();
            string target = Path.Combine(Path.GetDirectoryName(objectId), newName);
            if (Directory.Exists(objectId)) Directory.Move(objectId, target);
            else File.Move(objectId, target);
        }

        public long FreeSpace(string device, string storageId)
        {
            Check(device);
            try { return new DriveInfo(Path.GetPathRoot(_root)).AvailableFreeSpace; }
            catch (Exception) { return -1; }
        }
    }
}
#endif
