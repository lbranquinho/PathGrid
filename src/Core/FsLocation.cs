using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PathGrid.Core
{
    // O sistema de arquivos de verdade. Caminhos de entrada e de saída ficam na forma visível; só as chamadas nativas usam o prefixo longo.
    public sealed class FsLocation : ILocation, IIdentityDelete, ITempAnnouncer
    {
        public static readonly FsLocation Instance = new FsLocation();

        FsLocation() { }

        // ---- listar e consultar ----
        public void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct)
        {
            var chunk = new List<Item>(Tuning.ListChunk);
            Enumerate(dir, ct, delegate(Native.WIN32_FIND_DATAW d)
            {
                Item it = ToItem(null, d.cFileName, d.dwFileAttributes, d.dwReserved0,
                    d.nFileSizeHigh, d.nFileSizeLow, d.ftLastWriteTime, d.ftCreationTime);
                it.Dir = dir;   // o caminho sai de dir + nome quando pedido (Item.Path)
                chunk.Add(it);
                if (chunk.Count == Tuning.ListChunk)
                {
                    onChunk(chunk);
                    chunk = new List<Item>(Tuning.ListChunk);
                }
            });
            if (chunk.Count > 0) onChunk(chunk);
        }

        public Item Stat(string path)
        {
            Native.WIN32_FILE_ATTRIBUTE_DATA a;
            if (!Native.GetFileAttributesExW(LP(path), 0, out a))
            {
                int code = Marshal.GetLastWin32Error();
                if (code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND) return null;
                throw Native.Error(code, path);
            }
            uint tag = (a.dwFileAttributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 ? ReparseTag(path) : 0;
            return ToItem(path, PathUtil.Name(path), a.dwFileAttributes, tag, a.nFileSizeHigh, a.nFileSizeLow,
                a.ftLastWriteTime, a.ftCreationTime);
        }

        // ---- operações de pasta ----
        public void CreateDir(string path)
        {
            Item it = Stat(path);
            if (it != null)
            {
                if (it.IsDir) return;
                throw Native.Error(Native.ERROR_ALREADY_EXISTS, path);
            }
            // Sobe até a primeira pasta que existe e cria de cima para baixo. Sem recursão: um caminho de milhares de
            // níveis não pode depender do tamanho da pilha de quem chama.
            var missing = new List<string>();   // de dentro para fora
            for (string p = path; ; )
            {
                missing.Add(p);
                string parent = PathUtil.Parent(p);
                if (parent == "") break;
                it = Stat(parent);
                if (it != null)
                {
                    if (it.IsDir) break;
                    throw Native.Error(Native.ERROR_ALREADY_EXISTS, parent);
                }
                p = parent;
            }
            for (int i = missing.Count - 1; i >= 0; i--) CreateOne(missing[i]);
        }

        static void CreateOne(string path)
        {
            if (Native.CreateDirectoryW(LP(path), IntPtr.Zero)) return;
            int code = Marshal.GetLastWin32Error();
            if (code == Native.ERROR_ALREADY_EXISTS)
            {
                Item it = Instance.Stat(path);
                if (it != null && it.IsDir) return;   // outro processo criou no meio do caminho
            }
            throw Native.Error(code, path);
        }

        // Sem flags: nunca substitui o destino e nunca vira cópia entre volumes.
        public void Rename(string path, string newPath)
        {
            if (!Native.MoveFileExW(LP(path), LP(newPath), 0))
            {
                int code = Marshal.GetLastWin32Error();
                throw Native.Error(code, code == Native.ERROR_ALREADY_EXISTS ? newPath : path);
            }
        }

        public void DeletePermanent(string path)
        {
            DeletePermanent(path, null, null);
        }

        public void DeletePermanent(string path, Action checkpoint, Action<string> deleted)
        {
            if (PathUtil.Parent(path) == "") throw new IOException("Não é possível apagar a raiz de uma unidade. (" + path + ")");
            FsDelete.Delete(path, null, checkpoint, deleted);
        }

        // ---- apagar conferindo (IIdentityDelete) ----
        public bool DeleteIfSame(string path, string id, long size)
        {
            if (PathUtil.Parent(path) == "") throw new IOException("Não é possível apagar a raiz de uma unidade. (" + path + ")");
            return FsDelete.DeleteIfSame(path, id, size);
        }

        public string DeletePlace(string dir)
        {
            try { return FsDelete.Place(dir); }
            catch (Exception) { return null; }
        }

        public void DeletePermanent(string path, string place, Action checkpoint, Action<string> deleted)
        {
            if (PathUtil.Parent(path) == "") throw new IOException("Não é possível apagar a raiz de uma unidade. (" + path + ")");
            FsDelete.Delete(path, place, checkpoint, deleted);
        }

        // A identidade pelo handle, no formato de FileId. null: o sistema de arquivos não informa o índice.
        internal static string IdOf(SafeFileHandle h)
        {
            Native.BY_HANDLE_FILE_INFORMATION info;
            return Native.GetFileInformationByHandle(h, out info) ? IdOf(info) : null;
        }

        internal static string IdOf(Native.BY_HANDLE_FILE_INFORMATION info)
        {
            if (info.nFileIndexHigh == 0 && info.nFileIndexLow == 0) return null;
            return info.dwVolumeSerialNumber.ToString("X8") + ":" + info.nFileIndexHigh.ToString("X8") + info.nFileIndexLow.ToString("X8");
        }

        // Atributos e marca de reparse lidos agora. false: o item não existe mais.
        static bool ReadNow(string path, out uint attrs, out uint tag)
        {
            tag = 0;
            attrs = Native.GetFileAttributesW(LP(path));
            if (attrs == Native.INVALID_FILE_ATTRIBUTES)
            {
                int code = Marshal.GetLastWin32Error();
                if (code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND) return false;
                throw Native.Error(code, path);
            }
            if ((attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0) tag = ReparseTag(path);
            return true;
        }

        // Sem recursão: quem decide se a pasta está vazia é o próprio sistema, na hora de remover.
        public void RemoveEmptyDir(string path)
        {
            if (PathUtil.Parent(path) == "") throw new IOException("Não é possível apagar a raiz de uma unidade. (" + path + ")");
            string lp = LP(path);
            if (Native.RemoveDirectoryW(lp)) return;
            int code = Marshal.GetLastWin32Error();
            if (code == Native.ERROR_ACCESS_DENIED)
            {
                // Pasta somente leitura não sai. Sem o atributo, tenta de novo; se ainda assim ficar, o atributo volta.
                uint attrs = Native.GetFileAttributesW(lp);
                bool readOnlyDir = attrs != Native.INVALID_FILE_ATTRIBUTES
                    && (attrs & Native.FILE_ATTRIBUTE_DIRECTORY) != 0 && (attrs & Native.FILE_ATTRIBUTE_READONLY) != 0;
                if (readOnlyDir)
                {
                    ClearReadOnly(lp, attrs, path);
                    if (Native.RemoveDirectoryW(lp)) return;
                    code = Marshal.GetLastWin32Error();
                    if (!Native.SetFileAttributesW(lp, attrs))
                        Log.Info("Exclusão", "o atributo somente leitura não pôde ser devolvido (erro " + Marshal.GetLastWin32Error() + "): " + path);
                }
            }
            if (code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND) return;
            throw Native.Error(code, path);
        }

        // Número de série do volume e índice do arquivo: os mesmos por qualquer caminho que chegue ao item.
        // O item é aberto sem nenhum direito de acesso: nada é lido, e um arquivo só na nuvem não é baixado.
        public string FileId(string path)
        {
            try
            {
                using (SafeFileHandle h = Native.CreateFileW(LP(path), 0,
                    Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE, IntPtr.Zero, Native.OPEN_EXISTING,
                    Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    Native.BY_HANDLE_FILE_INFORMATION info;
                    if (!Native.GetFileInformationByHandle(h, out info)) return null;
                    // Há sistemas de arquivos de rede que não informam o índice: sem ele não há identidade.
                    return IdOf(info);
                }
            }
            catch (Exception) { return null; }
        }

        // Aberto como em FileId, sem nenhum direito de acesso.
        public string RealPath(string path)
        {
            try
            {
                using (SafeFileHandle h = Native.CreateFileW(LP(path), 0,
                    Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE, IntPtr.Zero, Native.OPEN_EXISTING,
                    Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    var name = new System.Text.StringBuilder(512);
                    uint n = Native.GetFinalPathNameByHandleW(h, name, (uint)name.Capacity, 0);
                    if (n >= name.Capacity)
                    {
                        name = new System.Text.StringBuilder((int)n + 1);
                        n = Native.GetFinalPathNameByHandleW(h, name, (uint)name.Capacity, 0);
                    }
                    if (n == 0 || n >= name.Capacity) return null;
                    string real = name.ToString();
                    if (real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + real.Substring(8);
                    if (real.StartsWith(@"\\?\", StringComparison.Ordinal)) return real.Substring(4);
                    return real;
                }
            }
            catch (Exception) { return null; }
        }

        // A pasta não abriu. true: não existe mais, com a unidade no ar. "Não encontrada" com a unidade fora do ar, ou
        // qualquer outro erro, lança: a unidade que saiu vai pelo caminho de unidade fora do ar, não como "já sumiu".
        internal static bool GoneAtOpen(int code, string path)
        {
            bool notFound = code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND;
            if (notFound && Instance.IsOnline(path)) return true;
            throw Native.Error(code, path);
        }

        internal static void ClearReadOnly(string lp, uint attrs, string path)
        {
            if ((attrs & Native.FILE_ATTRIBUTE_READONLY) == 0) return;
            uint keep = attrs & AttrMask.Settable & ~Native.FILE_ATTRIBUTE_READONLY;
            if (!Native.SetFileAttributesW(lp, keep == 0 ? Native.FILE_ATTRIBUTE_NORMAL : keep)) ThrowUnlessGone(path);
        }

        static void ThrowUnlessGone(string path)
        {
            int code = Marshal.GetLastWin32Error();
            if (code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND) return;
            throw Native.Error(code, path);
        }

        // ---- volume e disponibilidade ----
        public long FreeSpace(string path)
        {
            try
            {
                string p = PathUtil.NearestExisting(this, path);
                if (p == "") return -1;
                Item it = Stat(p);
                if (it != null && !it.IsDir) p = PathUtil.Parent(p);
                string lp = LP(p);
                if (!lp.EndsWith("\\")) lp += "\\";
                ulong avail, total, free;
                if (!Native.GetDiskFreeSpaceExW(lp, out avail, out total, out free)) return -1;
                return (long)avail;
            }
            catch (Exception) { return -1; }
        }

        public bool SameVolume(string a, string b)
        {
            string va = VolumeId(a), vb = VolumeId(b);
            return va != null && vb != null && string.Equals(va, vb, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsOnline(string path)
        {
            string root = TextRoot(path);
            if (root == null) return false;
            return Native.GetFileAttributesW(LP(root)) != Native.INVALID_FILE_ATTRIBUTES;
        }

        // ---- ler e gravar ----
        // sizeHint só escolhe o modo de abertura: a partir de Tuning.LargeFile, sem o cache do Windows.
        // O tamanho de verdade é o que o leitor encontra e o que o gravador recebe.
        // Leitura à frente: só arquivo grande de uma cópia (a conferência relê sem ela) e só quando quem pede sabe que a
        // origem é SSD.
        public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false)
        {
            bool large = sizeHint >= Tuning.LargeFile;
            return FsReader.Open(path, noCache || large, readAhead && large && !noCache);
        }

        public IWriter OpenWrite(string finalPath, long sizeHint)
        {
            return FsWriter.Open(finalPath, sizeHint >= Tuning.LargeFile, null);
        }

        public IWriter OpenWrite(string finalPath, long sizeHint, Action<string> reserving)
        {
            return FsWriter.Open(finalPath, sizeHint >= Tuning.LargeFile, reserving);
        }

        // ---- Lixeira e dispositivo ----
        public bool CanRecycle(string path) { return RecycleBin.Supported(path); }
        public IList<string> Recycle(IList<string> paths) { return RecycleBin.Send(paths); }
        public void Restore(string token, string originalPath) { RecycleBin.Restore(token, originalPath); }
        public string VolumeOf(string path) { return Disks.VolumePath(path); }
        public string DeviceKey(string path) { return Disks.Key(path); }

        public DeviceKind KindOf(string path)
        {
            return Disks.Classify(Disks.ForPath(path), Disks.Key(path).StartsWith("net:", StringComparison.OrdinalIgnoreCase));
        }

        // ---- internos ----
        static string LP(string path)
        {
            if (path != null && path.Length == 2 && path[1] == ':') path += "\\";
            return PathUtil.Long(path);
        }

        // Chama each para cada entrada de dir, sem "." e "..". Pasta que não abre lança.
        static void Enumerate(string dir, CancellationToken ct, Action<Native.WIN32_FIND_DATAW> each)
        {
            ct.ThrowIfCancellationRequested();
            Native.WIN32_FIND_DATAW d;
            IntPtr h = Native.FindFirstFileExW(LP(PathUtil.Combine(dir, "*")), Native.FindExInfoBasic, out d,
                Native.FindExSearchNameMatch, IntPtr.Zero, Native.FIND_FIRST_EX_LARGE_FETCH);
            if (h == Native.INVALID_HANDLE_VALUE)
            {
                int code = Marshal.GetLastWin32Error();
                // Raiz vazia não tem "." nem "..": a busca volta "não encontrado" com a pasta existindo.
                if (code == Native.ERROR_FILE_NOT_FOUND)
                {
                    uint attrs = Native.GetFileAttributesW(LP(dir));
                    if (attrs != Native.INVALID_FILE_ATTRIBUTES && (attrs & Native.FILE_ATTRIBUTE_DIRECTORY) != 0) return;
                    code = Native.ERROR_PATH_NOT_FOUND;
                }
                throw Native.Error(code, dir);
            }
            try
            {
                do
                {
                    ct.ThrowIfCancellationRequested();
                    if (d.cFileName == "." || d.cFileName == "..") continue;
                    each(d);
                }
                while (Native.FindNextFileW(h, out d));
                int code = Marshal.GetLastWin32Error();
                if (code != Native.ERROR_NO_MORE_FILES) throw Native.Error(code, dir);
            }
            finally { Native.FindClose(h); }
        }

        // Marca de reparse do próprio item (não do alvo).
        static uint ReparseTag(string path)
        {
            string p = path.TrimEnd('\\');
            if (PathUtil.Parent(p) == "") return 0;   // raiz
            Native.WIN32_FIND_DATAW d;
            IntPtr h = Native.FindFirstFileExW(LP(p), Native.FindExInfoBasic, out d, Native.FindExSearchNameMatch, IntPtr.Zero, 0);
            if (h == Native.INVALID_HANDLE_VALUE) return 0;
            Native.FindClose(h);
            return (d.dwFileAttributes & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 ? d.dwReserved0 : 0;
        }

        internal static ItemFlags FlagsOf(uint attrs, uint tag)
        {
            ItemFlags f = ItemFlags.None;
            bool dir = (attrs & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
            if (dir) f |= ItemFlags.Directory;
            if ((attrs & Native.FILE_ATTRIBUTE_HIDDEN) != 0) f |= ItemFlags.Hidden;
            if ((attrs & Native.FILE_ATTRIBUTE_SYSTEM) != 0) f |= ItemFlags.System;
            if ((attrs & Native.FILE_ATTRIBUTE_READONLY) != 0) f |= ItemFlags.ReadOnly;
            if ((attrs & AttrMask.CloudOnly) != 0) f |= ItemFlags.CloudOnly;
            if (dir && (attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0
                && (tag == Native.IO_REPARSE_TAG_MOUNT_POINT || tag == Native.IO_REPARSE_TAG_SYMLINK))
                f |= ItemFlags.DirLink;
            return f;
        }

        static Item ToItem(string path, string name, uint attrs, uint tag, uint sizeHigh, uint sizeLow,
            System.Runtime.InteropServices.ComTypes.FILETIME modified, System.Runtime.InteropServices.ComTypes.FILETIME created)
        {
            ItemFlags f = FlagsOf(attrs, tag);
            bool dir = (f & ItemFlags.Directory) != 0;
            return new Item
            {
                Name = name,
                Path = path,
                Size = dir ? 0 : (long)(((ulong)sizeHigh << 32) | sizeLow),
                ModifiedUtc = Native.ToUtc(modified),
                CreatedUtc = Native.ToUtc(created),
                Flags = f
            };
        }

        // "X:\" ou "\\servidor\pasta\"; null se o caminho não tem raiz reconhecível.
        static string TextRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (path.Length >= 2 && path[1] == ':') return char.ToUpperInvariant(path[0]) + ":\\";
            if (path.StartsWith(@"\\") && !path.StartsWith(@"\\?\"))
            {
                string[] parts = path.Substring(2).Split('\\');
                if (parts.Length < 2 || parts[0] == "" || parts[1] == "") return null;
                return @"\\" + parts[0] + "\\" + parts[1] + "\\";
            }
            return null;
        }

        // Identidade do volume: GUID do volume local (pela pasta existente mais próxima, por causa de pontos de montagem);
        // para UNC, o próprio \\servidor\pasta, sem tocar a rede.
        string VolumeId(string path)
        {
            string root = TextRoot(path);
            if (root == null || root.StartsWith(@"\\")) return root;
            string existing;
            try { existing = PathUtil.NearestExisting(this, path); }
            catch (Exception) { existing = ""; }
            if (existing == "") return root;

            var buf = new char[32768];
            if (!Native.GetVolumePathNameW(LP(existing), buf, buf.Length)) return root;
            string mount = new string(buf, 0, Array.IndexOf(buf, '\0'));
            if (mount.StartsWith(@"\\?\")) mount = mount.Substring(4);
            if (!mount.EndsWith("\\")) mount += "\\";

            var guid = new char[64];
            if (Native.GetVolumeNameForVolumeMountPointW(mount, guid, guid.Length))
                return new string(guid, 0, Array.IndexOf(guid, '\0'));
            return mount;
        }
    }
}
