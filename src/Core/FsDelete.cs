using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PathGrid.Core
{
    // Excluir de vez no disco, sempre por handles. O caminho só é lido uma vez, para abrir a pasta onde o item está;
    // dali em diante cada item é aberto pelo nome a partir do handle da pasta que o contém, e sai pelo próprio handle.
    // Trocar uma junção, uma unidade de subst ou uma pasta de cima no meio do trabalho (ou de uma pausa) não desvia
    // nada: o que é apagado é o que estava naquela pasta, não o que o caminho passou a apontar.
    internal static unsafe class FsDelete
    {
        const uint SYNCHRONIZE = 0x00100000;
        const uint FILE_WRITE_ATTRIBUTES = 0x100;
        const uint FILE_OPEN = 1;
        const uint FILE_SYNCHRONOUS_IO_NONALERT = 0x20;
        const uint FILE_OPEN_FOR_BACKUP_INTENT = 0x4000;
        const uint FILE_OPEN_REPARSE_POINT = 0x200000;
        const uint OBJ_CASE_INSENSITIVE = 0x40;
        const uint ShareAll = Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE;
        const uint ShareHold = Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE;   // ninguém renomeia nem apaga o que está preso
        const int FileIdBothDirectoryInfo = 10, FileIdBothDirectoryRestartInfo = 11;

        internal const string TextPlaceUnknown = "Não foi possível confirmar onde a pasta fica; nada foi apagado.";
        internal const string TextPlaceChanged = "O caminho passou a levar a outro lugar; nada foi apagado ali.";

        // place: onde a pasta do item ficava quando o trabalho começou (ver Place); null não confere.
        public static void Delete(string path, string place, Action checkpoint, Action<string> deleted)
        {
            string parent = PathUtil.Parent(path);
            using (SafeFileHandle dir = OpenParent(parent, path))
            {
                if (dir == null) return;   // a pasta onde ele estava não existe mais
                if (place != null) SamePlace(dir, place, parent);
                DeleteChild(dir, PathUtil.Name(path), path, checkpoint, deleted);
            }
        }

        // Apaga o item do caminho só se ele for o da identidade (FsLocation.IdOf) e, com size >= 0, tiver esse tamanho.
        // Um link é reconhecido pelo alvo, que foi o que o leitor abriu; sai só o link. false: ali há outro item, e
        // nada foi tocado. true: saiu, ou já não existia.
        public static bool DeleteIfSame(string path, string id, long size)
        {
            string parent = PathUtil.Parent(path), name = PathUtil.Name(path);
            using (SafeFileHandle dir = OpenParent(parent, path))
            {
                if (dir == null) return true;
                int error;
                using (SafeFileHandle h = OpenChild(dir, name, Native.DELETE | Native.FILE_READ_ATTRIBUTES, ShareAll, true, out error))
                {
                    if (h == null) { OpenFailed(error, path); return true; }
                    uint attrs, tag;
                    ReadAttrs(h, path, out attrs, out tag);
                    if ((attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 && !Walkable(attrs, tag))
                    {
                        using (SafeFileHandle target = OpenChild(dir, name, Native.FILE_READ_ATTRIBUTES, ShareAll, false, out error))
                            if (target == null || !string.Equals(FsLocation.IdOf(target), id, StringComparison.Ordinal)) return false;
                    }
                    else
                    {
                        Native.BY_HANDLE_FILE_INFORMATION info;
                        if (!Native.GetFileInformationByHandle(h, out info)) throw Native.LastError(path);
                        if (!string.Equals(FsLocation.IdOf(info), id, StringComparison.Ordinal)) return false;
                        if (size >= 0 && (((long)info.nFileSizeHigh << 32) | info.nFileSizeLow) != size) return false;
                    }
                    Remove(dir, name, h, attrs, path);
                }
            }
            return true;
        }

        // Onde a pasta fica de verdade, seguindo junções e unidades: a identidade dela e, no sistema de arquivos que
        // não informa identidade, o caminho final. null: não deu para saber.
        public static string Place(string dir)
        {
            using (SafeFileHandle h = Native.CreateFileW(LP(dir), Native.FILE_READ_ATTRIBUTES, ShareAll, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                return h.IsInvalid ? null : PlaceOf(h);
        }

        static string PlaceOf(SafeFileHandle h)
        {
            string id = FsLocation.IdOf(h);
            if (id != null) return "id:" + id;
            var name = new System.Text.StringBuilder(1024);
            uint n = Native.GetFinalPathNameByHandleW(h, name, (uint)name.Capacity, 0);
            if (n >= name.Capacity)
            {
                name = new System.Text.StringBuilder((int)n + 1);
                n = Native.GetFinalPathNameByHandleW(h, name, (uint)name.Capacity, 0);
            }
            return n == 0 || n >= name.Capacity ? null : "path:" + name.ToString().ToUpperInvariant();
        }

        static void SamePlace(SafeFileHandle dir, string place, string parent)
        {
            string now = PlaceOf(dir);
            if (now == null) throw new IOException(TextPlaceUnknown + " (" + parent + ")");
            if (!string.Equals(now, place, StringComparison.Ordinal)) throw new IOException(TextPlaceChanged + " (" + parent + ")");
        }

        // A pasta onde o item está, pelo caminho (junções e unidades seguidas agora, uma vez). Fica presa enquanto o item
        // sai; se outro programa já a tem aberta de um jeito que não deixa prender, ou se ela não deixa listar, abre
        // assim mesmo: o que importa é que os nomes de dentro passam a ser procurados nela, não no caminho.
        // null: não existe mais, com a unidade no ar.
        static SafeFileHandle OpenParent(string parent, string path)
        {
            string lp = LP(parent);
            const uint list = Native.FILE_LIST_DIRECTORY | Native.FILE_READ_ATTRIBUTES;
            int code;
            SafeFileHandle h = OpenDir(lp, list, ShareHold, out code);
            if (h == null && code == Native.ERROR_SHARING_VIOLATION) h = OpenDir(lp, list, ShareAll, out code);
            if (h == null && code == Native.ERROR_ACCESS_DENIED) h = OpenDir(lp, Native.FILE_READ_ATTRIBUTES, ShareAll, out code);
            if (h != null) return h;
            FsLocation.GoneAtOpen(code, path);   // lança, a não ser que tenha sumido com a unidade no ar
            return null;
        }

        static SafeFileHandle OpenDir(string lp, uint access, uint share, out int code)
        {
            SafeFileHandle h = Native.CreateFileW(lp, access | SYNCHRONIZE, share, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            code = 0;
            if (!h.IsInvalid) return h;
            code = Marshal.GetLastWin32Error();
            h.Dispose();
            return null;
        }

        // deleted só é chamado para o que esta chamada de fato apagou (o que já tinha sumido não conta).
        // Sem recursão: as pastas abertas ficam numa lista, da de cima para a de dentro, e a árvore pode ter os milhares
        // de níveis que o caminho mais longo do Windows permite sem depender da pilha de quem chama.
        static void DeleteChild(SafeFileHandle dir, string name, string path, Action checkpoint, Action<string> deleted)
        {
            var open = new List<OpenFolder>();
            try
            {
                OpenFolder top = Enter(dir, name, path, deleted);
                if (top != null) open.Add(top);
                while (open.Count > 0)
                {
                    OpenFolder cur = open[open.Count - 1];
                    if (cur.Next < cur.Names.Count)
                    {
                        string child = cur.Names[cur.Next++];
                        if (checkpoint != null) checkpoint();   // pausa e cancelamento entre um item e outro
                        OpenFolder sub = Enter(cur.Handle, child, PathUtil.Combine(cur.Path, child), deleted);
                        if (sub != null) open.Add(sub);
                        continue;
                    }
                    RemoveEmptied(cur.Parent, cur.Name, cur.Handle, cur.Attrs, cur.Path);
                    open.RemoveAt(open.Count - 1);
                    cur.Handle.Dispose();
                    if (deleted != null) deleted(cur.Path);   // sai quando o último handle fecha
                }
            }
            finally
            {
                // Parou no meio (erro, pausa cancelada): solta as pastas presas, da de dentro para a de cima.
                for (int i = open.Count - 1; i >= 0; i--) open[i].Handle.Dispose();
            }
        }

        // Uma pasta que está sendo esvaziada: presa pelo handle, com os nomes de dentro que ainda faltam.
        sealed class OpenFolder
        {
            public SafeFileHandle Parent;   // a pasta onde ela está; de quem chamou ou do nível de cima, que fecha depois
            public SafeFileHandle Handle;
            public string Name, Path;
            public uint Attrs;
            public List<string> Names;
            public int Next;
        }

        // Arquivo ou link: sai na hora, e devolve null. Pasta comum: devolve-a aberta e presa, para quem chamou esvaziar
        // e remover. null também para o que já tinha sumido.
        static OpenFolder Enter(SafeFileHandle dir, string name, string path, Action<string> deleted)
        {
            int error;
            uint attrs, tag;
            using (SafeFileHandle h = OpenChild(dir, name, Native.DELETE | Native.FILE_READ_ATTRIBUTES, ShareAll, true, out error))
            {
                if (h == null)
                {
                    if (error == Native.ERROR_SHARING_VIOLATION && IsDir(dir, name)) throw InUse(path);
                    OpenFailed(error, path);
                    return null;
                }
                ReadAttrs(h, path, out attrs, out tag);
                if (!Walkable(attrs, tag))
                {
                    // Arquivo, ou link (junção, link simbólico): sai o próprio item, nunca o alvo.
                    Remove(dir, name, h, attrs, path);
                    if (deleted != null) deleted(path);
                    return null;
                }
            }
            // Pasta comum: aberta de novo, agora presa (sem FILE_SHARE_DELETE) e com direito de listar, enquanto o que há
            // nela sai (pausas incluídas). É este handle que diz o que ela é; se virou outra coisa, sai como tal.
            SafeFileHandle held = OpenChild(dir, name, Native.DELETE | Native.FILE_READ_ATTRIBUTES | Native.FILE_LIST_DIRECTORY,
                ShareHold, true, out error);
            if (held == null)
            {
                if (error == Native.ERROR_SHARING_VIOLATION) throw InUse(path);
                OpenFailed(error, path);
                return null;
            }
            try
            {
                ReadAttrs(held, path, out attrs, out tag);
                var f = new OpenFolder { Parent = dir, Handle = held, Name = name, Path = path, Attrs = attrs };
                f.Names = Walkable(attrs, tag) ? Names(held, path) : new List<string>();
                return f;
            }
            catch
            {
                held.Dispose();
                throw;
            }
        }

        // A pasta que acabou de ser esvaziada. Um filho que outro programa ainda tem aberto (o antivírus lendo o arquivo
        // recém-gravado) pode levar um instante para sair do nome; "não está vazia" espera por isso um pouco, sem apagar
        // mais nada, antes de valer como erro.
        static void RemoveEmptied(SafeFileHandle dir, string name, SafeFileHandle h, uint attrs, string path)
        {
            const int ERROR_DIR_NOT_EMPTY = 145;
            for (int wait = 25; ; wait *= 2)
            {
                try
                {
                    Remove(dir, name, h, attrs, path);
                    return;
                }
                catch (IOException e)
                {
                    if ((e.HResult & 0xFFFF) != ERROR_DIR_NOT_EMPTY || wait > 400) throw;
                }
                System.Threading.Thread.Sleep(wait);
            }
        }

        static IOException InUse(string path)
        {
            return new IOException("A pasta está em uso por outro programa. (" + path + ")", unchecked((int)0x80070020));
        }

        // Só os atributos: abre mesmo com o item em uso por outro programa.
        static bool IsDir(SafeFileHandle dir, string name)
        {
            int error;
            using (SafeFileHandle h = OpenChild(dir, name, Native.FILE_READ_ATTRIBUTES, ShareAll, true, out error))
            {
                Native.FILE_ATTRIBUTE_TAG_INFO info;
                return h != null && Native.GetFileInformationByHandleEx(h, Native.FileAttributeTagInfo, out info,
                    Marshal.SizeOf(typeof(Native.FILE_ATTRIBUTE_TAG_INFO))) && (info.FileAttributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
            }
        }

        // Só entra em pasta comum ou em reparse que não seja apelido (ex.: marcador de nuvem).
        // Junção, link simbólico e qualquer outro "name surrogate" nunca são percorridos; marca desconhecida também não.
        static bool Walkable(uint attrs, uint tag)
        {
            if ((attrs & Native.FILE_ATTRIBUTE_DIRECTORY) == 0) return false;
            if ((attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) == 0) return true;
            return tag != 0 && (tag & 0x20000000) == 0;
        }

        static void ReadAttrs(SafeFileHandle h, string path, out uint attrs, out uint tag)
        {
            Native.FILE_ATTRIBUTE_TAG_INFO info;
            if (!Native.GetFileInformationByHandleEx(h, Native.FileAttributeTagInfo, out info, Marshal.SizeOf(typeof(Native.FILE_ATTRIBUTE_TAG_INFO))))
                throw Native.LastError(path);
            attrs = info.FileAttributes;
            tag = (attrs & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 ? info.ReparseTag : 0;
        }

        // Sai do nome na hora (POSIX), mesmo somente leitura e mesmo que outro programa o tenha aberto compartilhando a
        // exclusão; senão ficaria "exclusão pendente" com o nome, e a pasta de cima não sairia por não estar vazia. Onde o
        // sistema de arquivos não aceita, vale a exclusão comum, no fechar do último handle, tirando antes o somente leitura.
        static void Remove(SafeFileHandle dir, string name, SafeFileHandle h, uint attrs, string path)
        {
            uint flags = Native.FILE_DISPOSITION_FLAG_DELETE | Native.FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
                | Native.FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
            if (Native.SetFileInformationByHandle(h, Native.FileDispositionInfoEx, ref flags, 4)) return;
            int code = Marshal.GetLastWin32Error();
            if (code != Native.ERROR_INVALID_PARAMETER && code != Native.ERROR_NOT_SUPPORTED && code != Native.ERROR_INVALID_FUNCTION)
                throw Native.Error(code, path);
            byte remove = 1;
            if (Native.SetFileInformationByHandle(h, Native.FileDispositionInfo, ref remove, 1)) return;
            code = Marshal.GetLastWin32Error();
            if (code != Native.ERROR_ACCESS_DENIED || (attrs & Native.FILE_ATTRIBUTE_READONLY) == 0) throw Native.Error(code, path);
            SetAttrs(dir, name, attrs & AttrMask.Settable & ~Native.FILE_ATTRIBUTE_READONLY, path);
            if (Native.SetFileInformationByHandle(h, Native.FileDispositionInfo, ref remove, 1)) return;
            code = Marshal.GetLastWin32Error();
            try { SetAttrs(dir, name, attrs & AttrMask.Settable, path); }   // não saiu: volta a ser somente leitura
            catch (IOException) { }
            throw Native.Error(code, path);
        }

        static void SetAttrs(SafeFileHandle dir, string name, uint attrs, string path)
        {
            int error;
            using (SafeFileHandle w = OpenChild(dir, name, FILE_WRITE_ATTRIBUTES | Native.FILE_READ_ATTRIBUTES, ShareAll, true, out error))
            {
                if (w == null) throw Native.Error(error, path);
                var info = new Native.FILE_BASIC_INFO();   // datas em zero: ficam como estão
                info.FileAttributes = attrs == 0 ? Native.FILE_ATTRIBUTE_NORMAL : attrs;
                if (!Native.SetFileInformationByHandle(w, Native.FileBasicInfo, ref info, Marshal.SizeOf(typeof(Native.FILE_BASIC_INFO))))
                    throw Native.LastError(path);
            }
        }

        // O item não abriu. "Não encontrado" com a unidade no ar: já tinha sumido, nada a fazer. Qualquer outra coisa lança.
        static void OpenFailed(int error, string path)
        {
            FsLocation.GoneAtOpen(error, path);
        }

        // Abre name dentro de dir, pelo handle de dir. reparse: abre o próprio item, não o alvo de um link.
        // null: não abriu, e error traz o código do Windows.
        static SafeFileHandle OpenChild(SafeFileHandle dir, string name, uint access, uint share, bool reparse, out int error)
        {
            error = 0;
            bool held = false;
            try
            {
                dir.DangerousAddRef(ref held);
                fixed (char* p = name)
                {
                    var us = new Native.UNICODE_STRING();
                    us.Length = us.MaximumLength = (ushort)(name.Length * 2);
                    us.Buffer = (IntPtr)p;
                    var oa = new Native.OBJECT_ATTRIBUTES();
                    oa.Length = Marshal.SizeOf(typeof(Native.OBJECT_ATTRIBUTES));
                    oa.RootDirectory = dir.DangerousGetHandle();
                    oa.ObjectName = (IntPtr)(&us);
                    oa.Attributes = OBJ_CASE_INSENSITIVE;
                    IntPtr raw;
                    Native.IO_STATUS_BLOCK io;
                    int status = Native.NtCreateFile(out raw, access | SYNCHRONIZE, ref oa, out io, IntPtr.Zero, 0, share, FILE_OPEN,
                        FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_FOR_BACKUP_INTENT | (reparse ? FILE_OPEN_REPARSE_POINT : 0), IntPtr.Zero, 0);
                    if (status < 0)
                    {
                        error = Native.RtlNtStatusToDosError(status);
                        return null;
                    }
                    return new SafeFileHandle(raw, true);
                }
            }
            finally
            {
                if (held) dir.DangerousRelease();
            }
        }

        // Os nomes de dentro da pasta, lidos pelo handle dela, sem "." e "..".
        static List<string> Names(SafeFileHandle dir, string path)
        {
            var names = new List<string>();
            var buffer = new byte[64 * 1024];
            int cls = FileIdBothDirectoryRestartInfo;
            fixed (byte* b = buffer)
                for (;;)
                {
                    if (!Native.GetFileInformationByHandleEx(dir, cls, (IntPtr)b, buffer.Length))
                    {
                        int code = Marshal.GetLastWin32Error();
                        if (code == Native.ERROR_NO_MORE_FILES || (code == Native.ERROR_FILE_NOT_FOUND && names.Count == 0)) break;
                        throw Native.Error(code, path);
                    }
                    cls = FileIdBothDirectoryInfo;
                    for (byte* e = b; ; )
                    {
                        uint next = *(uint*)e;
                        int length = (int)(*(uint*)(e + 60) / 2);
                        string name = new string((char*)(e + 104), 0, length);
                        if (name != "." && name != "..") names.Add(name);
                        if (next == 0) break;
                        e += next;
                    }
                }
            return names;
        }

        static string LP(string path)
        {
            if (path != null && path.Length == 2 && path[1] == ':') path += "\\";
            return PathUtil.Long(path);
        }
    }
}
