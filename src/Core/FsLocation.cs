using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PathGrid.Core
{
    // O sistema de arquivos de verdade. Caminhos de entrada e de saída ficam na forma visível; só as chamadas nativas usam o prefixo longo.
    public sealed class FsLocation : ILocation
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
            string parent = PathUtil.Parent(path);
            if (parent != "") CreateDir(parent);
            if (!Native.CreateDirectoryW(LP(path), IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                if (code == Native.ERROR_ALREADY_EXISTS)
                {
                    it = Stat(path);
                    if (it != null && it.IsDir) return;   // outro processo criou no meio do caminho
                }
                throw Native.Error(code, path);
            }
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
            uint attrs, tag;
            if (!ReadNow(path, out attrs, out tag)) return;
            // Um arquivo só sai numa chamada única, sem pausa no meio: não há o que prender.
            if ((attrs & Native.FILE_ATTRIBUTE_DIRECTORY) == 0 || tag != 0)
            {
                DeleteEntry(path, attrs, tag, checkpoint, deleted);
                return;
            }
            // Uma pasta pode levar tempo e ser pausada. Enquanto isso, o caminho até ela precisa continuar levando ao
            // mesmo lugar: as pastas acima ficam abertas sem FILE_SHARE_DELETE (ninguém as renomeia nem apaga), e a
            // pasta de verdade onde o item está é conferida de novo, de tempos em tempos e depois de cada pausa. Isso
            // pega o que um handle não segura: junção redirecionada no lugar, unidade de subst ou de rede trocada.
            string parent = PathUtil.Parent(path);
            string place = PlaceOf(parent);
            if (place == null) throw new IOException(TextPlaceUnknown + " (" + parent + ")");
            List<SafeFileHandle> ancestors = HoldAncestors(path);
            try
            {
                int last = Environment.TickCount;
                Action safeCheckpoint = delegate
                {
                    if (checkpoint != null) checkpoint();
                    if (unchecked(Environment.TickCount - last) < Tuning.PlaceRecheckMs) return;
                    SamePlace(parent, place);
                    last = Environment.TickCount;
                };
                SamePlace(parent, place);   // depois de prender: nada mudou entre olhar e prender
                if (ReadNow(path, out attrs, out tag)) DeleteEntry(path, attrs, tag, safeCheckpoint, deleted);
            }
            finally
            {
                for (int i = ancestors.Count - 1; i >= 0; i--) ancestors[i].Dispose();
            }
        }

        const string TextPlaceUnknown = "Não foi possível confirmar onde a pasta fica; nada foi apagado.";
        const string TextPlaceChanged = "O caminho passou a levar a outro lugar durante a exclusão; nada mais foi apagado.";

        // Onde a pasta fica de verdade, seguindo junções e unidades: a identidade dela e, no sistema de arquivos que
        // não informa identidade, o caminho final. null: não deu para saber.
        string PlaceOf(string dir)
        {
            string id = FileId(dir);
            if (id != null) return "id:" + id;
            string real = RealPath(dir);
            return real == null ? null : "path:" + real.ToUpperInvariant();
        }

        void SamePlace(string dir, string place)
        {
            string now = PlaceOf(dir);
            if (now == null) throw new IOException(TextPlaceUnknown.Replace("nada foi", "nada mais foi") + " (" + dir + ")");
            if (!string.Equals(now, place, StringComparison.Ordinal)) throw new IOException(TextPlaceChanged + " (" + dir + ")");
        }

        // As pastas acima do item, abertas até o fim. Com direito de listar e sem FILE_SHARE_DELETE, o Windows recusa
        // renomear ou apagar cada uma delas (um handle só de atributos não entra nessa conta). A que não deixar abrir
        // assim fica só conferida por SamePlace.
        static List<SafeFileHandle> HoldAncestors(string path)
        {
            var handles = new List<SafeFileHandle>();
            for (string p = PathUtil.Parent(path); p != ""; p = PathUtil.Parent(p))
            {
                SafeFileHandle h = Native.CreateFileW(LP(p), Native.FILE_LIST_DIRECTORY | Native.FILE_READ_ATTRIBUTES,
                    Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
                    Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                if (h.IsInvalid) h.Dispose();
                else handles.Add(h);
            }
            return handles;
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
                    Native.SetFileAttributesW(lp, attrs);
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
                    if (info.nFileIndexHigh == 0 && info.nFileIndexLow == 0) return null;
                    return info.dwVolumeSerialNumber.ToString("X8") + ":" + info.nFileIndexHigh.ToString("X8") + info.nFileIndexLow.ToString("X8");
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

        // deleted só é chamado para o que esta chamada de fato apagou (o que já tinha sumido não conta).
        static void DeleteEntry(string path, uint attrs, uint tag, Action checkpoint, Action<string> deleted)
        {
            string lp = LP(path);
            if ((attrs & Native.FILE_ATTRIBUTE_DIRECTORY) == 0)
            {
                ClearReadOnly(lp, attrs, path);
                if (Native.DeleteFileW(lp)) Deleted(deleted, path);
                else ThrowUnlessGone(path);
                return;
            }

            if (MayDescend(attrs, tag))
            {
                if (DeleteHeldDir(path, lp, checkpoint, deleted)) return;
                // Entre a leitura e a abertura virou outra coisa (link, arquivo): decide de novo com o que é agora.
                if (!ReadNow(path, out attrs, out tag)) return;
                if ((attrs & Native.FILE_ATTRIBUTE_DIRECTORY) != 0 && MayDescend(attrs, tag))
                    throw new IOException("A pasta mudou durante a exclusão. (" + path + ")");
                DeleteEntry(path, attrs, tag, checkpoint, deleted);
                return;
            }

            // Link de pasta: remove só o link. O atributo só é mexido se o link recusar sair por estar somente leitura.
            if (Native.RemoveDirectoryW(lp))
            {
                Deleted(deleted, path);
                return;
            }
            int code = Marshal.GetLastWin32Error();
            if (code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND) return;
            if (code != Native.ERROR_ACCESS_DENIED || (attrs & Native.FILE_ATTRIBUTE_READONLY) == 0) throw Native.Error(code, path);
            ClearReadOnly(lp, attrs, path);
            if (Native.RemoveDirectoryW(lp)) Deleted(deleted, path);
            else ThrowUnlessGone(path);
        }

        // A pasta é aberta sem FILE_SHARE_DELETE e fica aberta enquanto o que há nela sai (pausas incluídas): ninguém a
        // renomeia nem põe um link no lugar dela, e os caminhos dos filhos, que passam por ela, continuam levando a ela.
        // Apagar os filhos não precisa desse compartilhamento. O handle abre o próprio item (OPEN_REPARSE_POINT) e é ele que
        // diz se é pasta e não link; no fim ela sai pelo próprio handle, então o que estiver no lugar dela não é tocado.
        // false: aberto, não é uma pasta que se percorre (virou link ou arquivo); nada foi mexido.
        static bool DeleteHeldDir(string path, string lp, Action checkpoint, Action<string> deleted)
        {
            using (SafeFileHandle h = Native.CreateFileW(lp, Native.DELETE | Native.FILE_READ_ATTRIBUTES,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (h.IsInvalid)
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code == Native.ERROR_SHARING_VIOLATION)
                        throw new IOException("A pasta está em uso por outro programa. (" + path + ")", unchecked((int)0x80070020));
                    if (GoneAtOpen(code, path)) return true;   // sumiu: nada a fazer
                }
                Native.FILE_ATTRIBUTE_TAG_INFO info;
                if (!Native.GetFileInformationByHandleEx(h, Native.FileAttributeTagInfo, out info, Marshal.SizeOf(typeof(Native.FILE_ATTRIBUTE_TAG_INFO))))
                    throw Native.LastError(path);
                uint attrs = info.FileAttributes;
                uint tag = (attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 ? info.ReparseTag : 0;
                if ((attrs & Native.FILE_ATTRIBUTE_DIRECTORY) == 0 || !MayDescend(attrs, tag)) return false;

                ClearReadOnly(lp, attrs, path);
                try
                {
                    // Presa, ela não some: um "não encontrada" aqui é a unidade que saiu, e vai como erro.
                    var names = new List<string>();
                    Enumerate(path, CancellationToken.None, delegate(Native.WIN32_FIND_DATAW d) { names.Add(d.cFileName); });
                    foreach (string name in names)
                    {
                        if (checkpoint != null) checkpoint();   // pausa e cancelamento entre um item e outro
                        // Relido agora, não o da listagem: durante uma pausa uma subpasta pode ter virado junção, e uma
                        // junção nunca é percorrida.
                        string child = PathUtil.Combine(path, name);
                        uint ca, ct;
                        if (ReadNow(child, out ca, out ct)) DeleteEntry(child, ca, ct, checkpoint, deleted);
                    }
                    RemoveByHandle(h, path);
                }
                catch
                {
                    // Parou dentro dela (cancelada ou com erro): a pasta volta a ser somente leitura, se era.
                    if ((attrs & Native.FILE_ATTRIBUTE_READONLY) != 0) Native.SetFileAttributesW(lp, attrs & AttrMask.Settable);
                    throw;
                }
            }
            Deleted(deleted, path);   // sai quando o último handle fecha
            return true;
        }

        // Sai do nome na hora (POSIX), mesmo que outro programa a tenha aberta compartilhando a exclusão (uma janela, um
        // vigia, o antivírus); senão ela ficaria "exclusão pendente" com o nome, e a pasta de cima não sairia por não
        // estar vazia. Onde o sistema de arquivos não aceita, vale a exclusão comum, no fechar do último handle.
        static void RemoveByHandle(SafeFileHandle h, string path)
        {
            uint flags = Native.FILE_DISPOSITION_FLAG_DELETE | Native.FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
                | Native.FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
            if (Native.SetFileInformationByHandle(h, Native.FileDispositionInfoEx, ref flags, 4)) return;
            int code = Marshal.GetLastWin32Error();
            if (code != Native.ERROR_INVALID_PARAMETER && code != Native.ERROR_NOT_SUPPORTED && code != Native.ERROR_INVALID_FUNCTION)
                throw Native.Error(code, path);
            byte remove = 1;
            if (!Native.SetFileInformationByHandle(h, Native.FileDispositionInfo, ref remove, 1)) throw Native.LastError(path);
        }

        // A pasta não abriu. true: não existe mais, com a unidade no ar. "Não encontrada" com a unidade fora do ar, ou
        // qualquer outro erro, lança: a unidade que saiu vai pelo caminho de unidade fora do ar, não como "já sumiu".
        internal static bool GoneAtOpen(int code, string path)
        {
            bool notFound = code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND;
            if (notFound && Instance.IsOnline(path)) return true;
            throw Native.Error(code, path);
        }

        static void Deleted(Action<string> deleted, string path)
        {
            if (deleted != null) deleted(path);
        }

        // Só entra em pasta comum ou em reparse que não seja apelido (ex.: marcador de nuvem).
        // Junção, link simbólico e qualquer outro "name surrogate" nunca são percorridos; marca desconhecida também não.
        static bool MayDescend(uint attrs, uint tag)
        {
            if ((attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) == 0) return true;
            return tag != 0 && (tag & 0x20000000) == 0;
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
            return FsWriter.Open(finalPath, sizeHint >= Tuning.LargeFile);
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
