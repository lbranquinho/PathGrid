using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PathGrid.Core
{
    // Leitor e gravador do sistema de arquivos de verdade. Os dois trabalham direto no Block.Ptr pelo handle nativo,
    // e o mesmo código serve à E/S comum e à E/S sem cache (FILE_FLAG_NO_BUFFERING).
    internal static class FsIo
    {
        // Cópia lê e grava sempre em sequência; "unbuffered" tira o cache do Windows do caminho.
        public static uint OpenFlags(bool unbuffered)
        {
            return Native.FILE_FLAG_SEQUENTIAL_SCAN | (unbuffered ? Native.FILE_FLAG_NO_BUFFERING : 0);
        }
    }

    // Dois modos. O comum lê direto no bloco de quem chama, um pedido por vez. O "à frente" (arquivo grande vindo de SSD)
    // mantém até Tuning.ReadAheadRequests pedidos de Tuning.Block em andamento num handle overlapped, sempre na ordem do
    // arquivo, e copia cada pedido pronto para o bloco de quem chama: um SSD só entrega a velocidade toda com vários pedidos
    // ao mesmo tempo. Os buffers do modo à frente são do próprio leitor e voltam ao sistema no Dispose.
    internal sealed unsafe class FsReader : IReader, IIdentified
    {
        // A identidade do arquivo aberto (o alvo, se o caminho era um link). null depois de fechado ou sem índice.
        public string Id
        {
            get
            {
                lock (_cancelLock)
                {
                    if (_disposed || _h.IsClosed) return null;
                    return FsLocation.IdOf(_h);
                }
            }
        }

        const int ERROR_IO_PENDING = 997;
        const int ERROR_OPERATION_ABORTED = 995;
        static int _aheadBuffersLive;

        readonly SafeFileHandle _h;
        readonly string _path;
        readonly bool _unbuffered;
        long _pos;
        bool _eof;
        Exception _failed;

        // Modo à frente: um anel de pedidos. _head é o próximo a entregar; cada pedido lê Tuning.Block a partir de _offset[i].
        readonly bool _ahead;
        IntPtr[] _buf;
        NativeOverlapped*[] _ov;
        ManualResetEvent[] _done;
        long[] _offset;
        bool[] _pending;      // o sistema ainda está com o buffer
        bool[] _issued;       // há um resultado a recolher neste lugar
        int[] _issueError;    // o pedido falhou já ao ser feito (0: não)
        int _head, _headGot, _headUsed;
        bool _headTaken;      // o pedido de _head já foi recolhido e está sendo entregue
        bool _endSeen;        // um pedido voltou incompleto: é o fim, nada mais é pedido
        long _next;           // a posição do próximo pedido

        // Cancel pode vir de outra thread; o lock só protege o handle de ser usado depois do Dispose.
        readonly object _cancelLock = new object();
        volatile bool _cancelled;
        Timer _cancelAgain;
        bool _disposed;

        FsReader(SafeFileHandle h, string path, bool unbuffered, bool ahead)
        {
            _h = h;
            _path = path;
            _unbuffered = unbuffered;
            _ahead = ahead;
        }

        internal bool ReadsAhead { get { return _ahead; } }
        // Buffers do modo à frente existentes agora, somados de todos os leitores (para os testes).
        internal static int AheadBuffersLive { get { return Volatile.Read(ref _aheadBuffersLive); } }

        public static FsReader Open(string path, bool unbuffered)
        {
            return Open(path, unbuffered, false);
        }

        // readAhead vale só sem cache.
        public static FsReader Open(string path, bool unbuffered, bool readAhead)
        {
            bool ahead = readAhead && unbuffered;
            string lp = PathUtil.Long(path);
            uint flags = FsIo.OpenFlags(unbuffered) | (ahead ? Native.FILE_FLAG_OVERLAPPED : 0);
            uint share = Native.FILE_SHARE_READ | Native.FILE_SHARE_DELETE;
            SafeFileHandle h = Native.CreateFileW(lp, Native.GENERIC_READ, share, IntPtr.Zero, Native.OPEN_EXISTING, flags, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int code = Marshal.GetLastWin32Error();
                if (code == Native.ERROR_SHARING_VIOLATION)
                {
                    // Outro programa mantém o arquivo aberto para gravação (um log, por exemplo): lê mesmo assim, como o CopyFile.
                    // Quem abriu sem compartilhar nada continua barrando, e o erro sobe.
                    h = Native.CreateFileW(lp, Native.GENERIC_READ, share | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, flags, IntPtr.Zero);
                    if (h.IsInvalid) code = Marshal.GetLastWin32Error();
                }
                if (h.IsInvalid) throw Native.Error(code, path);
            }
            var r = new FsReader(h, path, unbuffered, ahead);
            if (ahead)
            {
                try { r.StartAhead(); }
                catch
                {
                    r.Dispose();
                    throw;
                }
            }
            return r;
        }

        // Enche o bloco; só o último bloco do arquivo vem incompleto. Depois de uma falha, toda leitura seguinte falha de
        // novo: devolver 0 pareceria fim de arquivo, e a cópia sairia cortada.
        public int Read(Block b)
        {
            if (_failed != null) throw _failed;
            try
            {
                ThrowIfCancelled();
                return _ahead ? ReadAhead(b) : ReadDirect(b);
            }
            catch (Exception ex)
            {
                // Depois do Cancel, a leitura interrompida (ERROR_OPERATION_ABORTED) é cancelamento, não erro do arquivo.
                if (!_cancelled || ex is OperationCanceledException)
                {
                    _failed = ex;
                    throw;
                }
                _failed = new OperationCanceledException("Leitura cancelada. (" + _path + ")", ex);
                throw _failed;
            }
        }

        void ThrowIfCancelled()
        {
            if (_cancelled) throw new OperationCanceledException("Leitura cancelada. (" + _path + ")");
        }

        // CancelIoEx sem OVERLAPPED cancela tudo o que este processo tem em andamento neste handle, de qualquer thread:
        // os pedidos à frente e também o ReadFile síncrono preso no dispositivo. Cancelar é um pedido ao driver; o que
        // não pode ser cancelado termina quando o dispositivo responder.
        public void Cancel()
        {
            lock (_cancelLock)
            {
                if (_disposed) return;
                _cancelled = true;
                Native.CancelIoEx(_h, IntPtr.Zero);
                // A thread que lê pode estar entre conferir _cancelled e entrar no ReadFile, fora do alcance deste
                // CancelIoEx: o pedido é repetido até o Dispose.
                if (_cancelAgain == null) _cancelAgain = new Timer(CancelAgain, null, Tuning.CancelRetryMs, Tuning.CancelRetryMs);
            }
        }

        void CancelAgain(object state)
        {
            lock (_cancelLock)
            {
                if (!_disposed) Native.CancelIoEx(_h, IntPtr.Zero);
            }
        }

        int ReadDirect(Block b)
        {
            int filled = 0;
            while (!_eof && filled < b.Capacity)
            {
                ThrowIfCancelled();
                uint got;
                if (!Native.ReadFile(_h, b.Ptr + filled, (uint)(b.Capacity - filled), out got, IntPtr.Zero))
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code != Native.ERROR_HANDLE_EOF) throw Native.Error(code, _path);
                    got = 0;
                }
                if (got == 0) { _eof = true; break; }
                filled += (int)got;
                _pos += got;

                // Sem cache, a leitura seguinte teria de começar num múltiplo do setor. Uma leitura que para fora dele
                // só é aceita como fim do arquivo se o tamanho confirmar; senão é erro, nunca um arquivo cortado em silêncio.
                if (_unbuffered && filled < b.Capacity && filled % Tuning.SectorAlign != 0)
                {
                    long size;
                    if (!Native.GetFileSizeEx(_h, out size)) throw Native.LastError(_path);
                    if (_pos < size) throw new IOException("Leitura incompleta do arquivo. (" + _path + ")");
                    _eof = true;
                }
            }
            b.Count = filled;
            return filled;
        }

        // ---- modo à frente ----
        void StartAhead()
        {
            int k = Tuning.ReadAheadRequests;
            _buf = new IntPtr[k];
            _ov = new NativeOverlapped*[k];
            _done = new ManualResetEvent[k];
            _offset = new long[k];
            _pending = new bool[k];
            _issued = new bool[k];
            _issueError = new int[k];
            for (int i = 0; i < k; i++)
            {
                _buf[i] = PageMemory.Alloc(Tuning.Block);
                Interlocked.Increment(ref _aheadBuffersLive);
                _done[i] = new ManualResetEvent(false);
                _ov[i] = (NativeOverlapped*)Marshal.AllocHGlobal(sizeof(NativeOverlapped));
                *_ov[i] = new NativeOverlapped();
            }
            for (int i = 0; i < k; i++) Issue(i);
        }

        // Pede o próximo trecho do arquivo no lugar i. Uma falha aqui fica guardada e sobe quando este lugar for entregue,
        // para que tudo o que vem antes no arquivo seja entregue antes dela.
        void Issue(int i)
        {
            _offset[i] = _next;
            _next += Tuning.Block;
            NativeOverlapped* ov = _ov[i];
            *ov = new NativeOverlapped();
            ov->OffsetLow = (int)(_offset[i] & 0xFFFFFFFF);
            ov->OffsetHigh = (int)(_offset[i] >> 32);
            ov->EventHandle = _done[i].SafeWaitHandle.DangerousGetHandle();
            _issued[i] = true;
            _issueError[i] = 0;
            if (_cancelled)
            {
                _issueError[i] = ERROR_OPERATION_ABORTED;   // cancelado: nenhum pedido novo
                return;
            }
            uint got;
            if (Native.ReadFile(_h, _buf[i], (uint)Tuning.Block, out got, (IntPtr)ov))
            {
                _pending[i] = true;   // terminou na hora; o resultado é recolhido do mesmo jeito
                return;
            }
            int code = Marshal.GetLastWin32Error();
            if (code == ERROR_IO_PENDING) _pending[i] = true;
            else _issueError[i] = code;
        }

        // Espera o pedido do lugar i e devolve quantos bytes ele trouxe (0: depois do fim).
        int Collect(int i)
        {
            _issued[i] = false;
            int code = _issueError[i];
            if (_pending[i])
            {
                uint got;
                bool ok = Native.GetOverlappedResult(_h, (IntPtr)_ov[i], out got, true);
                _pending[i] = false;
                if (ok) return (int)got;
                code = Marshal.GetLastWin32Error();
            }
            if (code == Native.ERROR_HANDLE_EOF) return 0;
            throw Native.Error(code, _path);
        }

        int ReadAhead(Block b)
        {
            int filled = 0;
            while (!_eof && filled < b.Capacity)
            {
                if (!_headTaken)
                {
                    if (!_issued[_head])
                    {
                        _eof = true;
                        break;
                    }
                    _headGot = Collect(_head);
                    _headUsed = 0;
                    _headTaken = true;
                    if (_headGot < Tuning.Block)
                    {
                        // Um pedido incompleto é o fim do arquivo. Os pedidos seguintes já foram feitos mais adiante: se o
                        // arquivo for maior que isto (cresceu, ou a leitura parou antes), é erro, nunca um arquivo cortado.
                        _endSeen = true;
                        long size;
                        if (!Native.GetFileSizeEx(_h, out size)) throw Native.LastError(_path);
                        if (_offset[_head] + _headGot < size) throw new IOException("Leitura incompleta do arquivo. (" + _path + ")");
                    }
                }
                int n = Math.Min(_headGot - _headUsed, b.Capacity - filled);
                if (n > 0)
                {
                    Buffer.MemoryCopy((byte*)_buf[_head] + _headUsed, (byte*)b.Ptr + filled, b.Capacity - filled, n);
                    filled += n;
                    _headUsed += n;
                    _pos += n;
                }
                if (_headUsed == _headGot)
                {
                    _headTaken = false;
                    if (_endSeen)
                    {
                        _eof = true;
                        break;
                    }
                    Issue(_head);
                    _head = (_head + 1) % _buf.Length;
                }
            }
            b.Count = filled;
            return filled;
        }

        // Nenhum buffer volta ao sistema enquanto o sistema ainda pode gravar nele: os pedidos em andamento são cancelados
        // e esperados antes.
        void StopAhead()
        {
            if (_buf == null) return;
            bool any = false;
            for (int i = 0; i < _buf.Length; i++) if (_pending[i]) any = true;
            if (any) Native.CancelIoEx(_h, IntPtr.Zero);
            for (int i = 0; i < _buf.Length; i++)
            {
                if (_pending[i] && _ov[i] != null)
                {
                    uint got;
                    Native.GetOverlappedResult(_h, (IntPtr)_ov[i], out got, true);
                    _pending[i] = false;
                }
            }
            for (int i = 0; i < _buf.Length; i++)
            {
                if (_buf[i] != IntPtr.Zero)
                {
                    PageMemory.Free(_buf[i]);
                    _buf[i] = IntPtr.Zero;
                    Interlocked.Decrement(ref _aheadBuffersLive);
                }
                if (_ov[i] != null)
                {
                    Marshal.FreeHGlobal((IntPtr)_ov[i]);
                    _ov[i] = null;
                }
                if (_done[i] != null)
                {
                    _done[i].Dispose();
                    _done[i] = null;
                }
            }
        }

        // Quem chama só solta o leitor depois que nenhuma thread está mais em Read. StopAhead espera cada pedido
        // em andamento terminar ou ser confirmado cancelado antes de devolver os buffers.
        public void Dispose()
        {
            lock (_cancelLock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_cancelAgain != null) _cancelAgain.Dispose();
            }
            try { StopAhead(); }
            finally { _h.Dispose(); }
        }
    }

    // Grava num nome temporário e só dá o nome final no Commit. O handle fica aberto de OpenWrite até Commit ou Abort:
    // datas, atributos, troca de nome e exclusão são feitos por ele, sem reabrir o arquivo (uma abertura por arquivo copiado).
    internal sealed class FsWriter : IWriter, IIdentified
    {
        // A identidade do temporário, lida do handle que o criou: é por ela que uma sobra é reconhecida depois.
        public string Id { get { return _id; } }
        string _id;

        const uint Settable = AttrMask.Settable;
        static readonly int BasicInfoSize = Marshal.SizeOf(typeof(Native.FILE_BASIC_INFO));

        readonly SafeFileHandle _h;
        readonly string _final, _temp;
        readonly bool _unbuffered;
        long _length;      // bytes de dados gravados, sem o arredondamento do último bloco
        bool _padded;      // sem cache: o último bloco foi gravado arredondado até o setor e o corte ainda não foi feito
        bool _closed;      // não aceita mais Write
        bool _flushed;
        bool _failed;      // uma gravação ou o Close falhou: o conteúdo não é confiável e Commit recusa
        bool _attrsSet;    // o temporário já recebeu atributos da origem (pode estar somente leitura)
        bool _finished;    // Commit ou Abort concluído

        FsWriter(SafeFileHandle h, string finalPath, string temp, bool unbuffered)
        {
            _h = h;
            _final = finalPath;
            _temp = temp;
            _unbuffered = unbuffered;
        }

        public string TempPath { get { return _temp; } }

        // reserving (pode ser null): recebe cada nome de temporário antes de o arquivo ser criado.
        public static FsWriter Open(string finalPath, bool unbuffered, Action<string> reserving)
        {
            uint flags = Native.FILE_ATTRIBUTE_NORMAL | FsIo.OpenFlags(unbuffered);
            // O nome do temporário já não é o mesmo para o mesmo destino: quem impede dois gravadores do mesmo arquivo
            // é esta lista, até o gravador terminar (Commit ou Abort).
            string key = PathUtil.Long(finalPath);
            lock (Targets)
                if (!Targets.Add(key)) throw Native.Error(Native.ERROR_SHARING_VIOLATION, finalPath);
            try
            {
                for (int attempt = 0; attempt < 32; attempt++)
                {
                    string temp = PathUtil.UniqueTemp(finalPath, Guid.NewGuid().ToString("N"));
                    if (reserving != null) reserving(temp);
                    TempRegistry.Opening(temp);   // anotado antes de existir: uma queda não deixa sobra desconhecida
                    SafeFileHandle h = Create(PathUtil.Long(temp), flags);
                    if (!h.IsInvalid) return new FsWriter(h, finalPath, temp, unbuffered) { _key = key, _id = FsLocation.IdOf(h) };
                    int code = Marshal.GetLastWin32Error();
                    h.Dispose();
                    TempRegistry.Cancel(temp);   // o nome não foi criado por este gravador
                    // O nome já existe: pode ser um arquivo legítimo ou sobra de uma queda. Nunca o altera; tenta outro nome.
                    if (code == Native.ERROR_FILE_EXISTS || code == Native.ERROR_ALREADY_EXISTS) continue;
                    throw Native.Error(code, finalPath);
                }
                throw new IOException("Não foi possível reservar um nome temporário exclusivo. (" + finalPath + ")");
            }
            catch
            {
                lock (Targets) Targets.Remove(key);
                throw;
            }
        }

        // Destinos com gravador em andamento neste processo (caminho na forma longa, sem diferenciar maiúsculas).
        static readonly HashSet<string> Targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string _key;

        void Release()
        {
            string key = _key;
            if (key == null) return;
            _key = null;
            lock (Targets) Targets.Remove(key);
        }

        // Compartilha só leitura: enquanto este handle existir, ninguém de fora grava no temporário, nem o apaga ou
        // renomeia; a releitura da conferência continua podendo abrir.
        // DELETE é o direito que a troca de nome e a exclusão pelo handle exigem.
        static SafeFileHandle Create(string lp, uint flags)
        {
            return Native.CreateFileW(lp, Native.GENERIC_WRITE | Native.DELETE, Native.FILE_SHARE_READ, IntPtr.Zero,
                Native.CREATE_NEW, flags, IntPtr.Zero);
        }

        public void Write(Block b)
        {
            if (_closed) throw new ObjectDisposedException("FsWriter");
            if (b.Count == 0) return;
            try
            {
                // Depois de um bloco arredondado a posição do arquivo já passou do fim dos dados: outro bloco ficaria no lugar errado.
                if (_padded) throw new IOException("Gravação sem cache: só o último bloco pode ser incompleto. (" + _final + ")");
                int count = b.Count;
                if (_unbuffered && count % Tuning.SectorAlign != 0)
                {
                    count += Tuning.SectorAlign - count % Tuning.SectorAlign;
                    if (count > b.Capacity) throw new IOException("Bloco sem espaço para arredondar até o setor. (" + _final + ")");
                    Zero(b.Ptr + b.Count, count - b.Count);
                    _padded = true;
                }
                WriteAll(b.Ptr, count);
                _length += b.Count;
            }
            catch
            {
                _failed = true;
                throw;
            }
        }

        public void Close(bool flush)
        {
            if (_h.IsClosed) return;
            _closed = true;
            try
            {
                if (_padded)
                {
                    // Corta o arredondamento do último bloco. O tamanho vai por valor e não pela posição do arquivo:
                    // um handle sem cache não aceita posição fora do múltiplo do setor.
                    long length = _length;
                    if (!Native.SetFileInformationByHandle(_h, Native.FileEndOfFileInfo, ref length, sizeof(long))) throw Native.LastError(_final);
                    _padded = false;
                }
                if (flush && !_flushed)
                {
                    if (!Native.FlushFileBuffers(_h)) throw Native.LastError(_final);
                    _flushed = true;
                }
            }
            catch
            {
                _failed = true;
                throw;
            }
        }

        public void Commit(Item source, bool replaceExisting)
        {
            if (_finished || _h.IsClosed) throw new ObjectDisposedException("FsWriter");
            Close(false);
            if (_failed) throw new IOException("A gravação falhou antes do fim; o arquivo não está completo. (" + _final + ")");
            long created = ApplyMetadata(source);
            Rename(replaceExisting);
            TempRegistry.Finished(_temp, false);
            KeepCreationTime(created);
            _h.Dispose();
            Release();
        }

        public void Abort()
        {
            if (_finished) return;
            _closed = true;
            bool deleted = false, handleFailed = false;
            if (!_h.IsClosed)
            {
                // Pelo próprio handle, que já tem o direito de apagar: não depende de reabrir o temporário pelo caminho.
                if (_attrsSet)
                {
                    var normal = new Native.FILE_BASIC_INFO();
                    normal.FileAttributes = Native.FILE_ATTRIBUTE_NORMAL;   // somente leitura não deixa apagar
                    Native.SetFileInformationByHandle(_h, Native.FileBasicInfo, ref normal, BasicInfoSize);
                }
                byte delete = 1;
                deleted = Native.SetFileInformationByHandle(_h, Native.FileDispositionInfo, ref delete, 1);
                handleFailed = !deleted;
                _h.Dispose();
            }
            Release();   // falhe ou não o apagar, este gravador acabou: outro pode gravar o mesmo destino
            if (!deleted)
            {
                try { DeleteByPath(handleFailed); }
                catch
                {
                    TempRegistry.Finished(_temp, true);   // ficou no disco: a próxima abertura tenta de novo
                    throw;
                }
            }
            TempRegistry.Finished(_temp, false);
            _finished = true;
        }

        // Soltar o gravador sem Commit nem Abort só fecha o handle; o temporário fica para o Abort.
        public void Dispose()
        {
            _closed = true;
            _h.Dispose();
            if (!_finished) TempRegistry.Finished(_temp, true);   // sem Commit nem Abort concluído, o temporário ainda está lá
            Release();   // o temporário fica para o Abort, mas outro gravador já pode abrir o mesmo destino
        }

        // Datas e atributos da origem, ainda no nome temporário. Devolve a data de criação aplicada (0 = nenhuma).
        long ApplyMetadata(Item source)
        {
            if (source == null) return 0;
            var info = new Native.FILE_BASIC_INFO();
            info.CreationTime = Native.ToFileTime(source.CreatedUtc);
            info.LastWriteTime = Native.ToFileTime(source.ModifiedUtc);
            const uint copied = Native.FILE_ATTRIBUTE_READONLY | Native.FILE_ATTRIBUTE_HIDDEN;
            uint wanted = 0;
            if ((source.Flags & ItemFlags.ReadOnly) != 0) wanted |= Native.FILE_ATTRIBUTE_READONLY;
            if ((source.Flags & ItemFlags.Hidden) != 0) wanted |= Native.FILE_ATTRIBUTE_HIDDEN;
            if (wanted != 0 || _attrsSet)
            {
                // troca só os dois atributos copiados; os outros (os herdados da pasta, por exemplo) ficam como estão
                Native.FILE_BASIC_INFO current;
                if (!Native.GetFileInformationByHandleEx(_h, Native.FileBasicInfo, out current, BasicInfoSize)) throw Native.LastError(_final);
                info.FileAttributes = (current.FileAttributes & Settable & ~copied) | wanted;
                if (info.FileAttributes == 0) info.FileAttributes = Native.FILE_ATTRIBUTE_NORMAL;
            }
            if (info.CreationTime == 0 && info.LastWriteTime == 0 && info.FileAttributes == 0) return 0;
            if (!Native.SetFileInformationByHandle(_h, Native.FileBasicInfo, ref info, BasicInfoSize)) throw Native.LastError(_final);
            if (wanted != 0) _attrsSet = true;
            return info.CreationTime;
        }

        // O NTFS dá a um nome recém-criado a data de criação do arquivo de mesmo nome que saiu da pasta instantes antes
        // (apagado, renomeado ou mandado para a Lixeira). Se a troca de nome mexeu na data aplicada, ela é aplicada de novo.
        // O arquivo já está completo e com o nome final: o que falhar aqui não desfaz a gravação nem vira erro do Commit.
        void KeepCreationTime(long created)
        {
            if (created == 0) return;
            Native.FILE_BASIC_INFO now;
            if (!Native.GetFileInformationByHandleEx(_h, Native.FileBasicInfo, out now, BasicInfoSize)) return;
            if (now.CreationTime == created) return;
            var fix = new Native.FILE_BASIC_INFO();
            fix.CreationTime = created;   // os outros campos, em zero, ficam como estão
            Native.SetFileInformationByHandle(_h, Native.FileBasicInfo, ref fix, BasicInfoSize);
        }

        // Dá o nome final. Se falhar, o temporário continua como estava, para o Abort.
        void Rename(bool replaceExisting)
        {
            string target = PathUtil.Long(_final);
            uint restore = Native.INVALID_FILE_ATTRIBUTES;   // atributos do existente, quando o somente leitura dele foi tirado
            if (replaceExisting)
            {
                uint attrs = Native.GetFileAttributesW(target);
                if (attrs != Native.INVALID_FILE_ATTRIBUTES)
                {
                    if ((attrs & Native.FILE_ATTRIBUTE_DIRECTORY) != 0) throw Native.Error(Native.ERROR_ALREADY_EXISTS, _final);   // nunca substitui uma pasta
                    if ((attrs & Native.FILE_ATTRIBUTE_READONLY) != 0)
                    {
                        FsLocation.ClearReadOnly(target, attrs, _final);
                        restore = attrs & Settable;
                    }
                }
            }
            int code;
            if (RenameByHandle(target, replaceExisting, out code))
            {
                _finished = true;   // a partir daqui o handle é o arquivo final: Abort não pode mais apagar
                return;
            }
            // não foi substituído: volta a ser somente leitura. Se nem isso der, fica registrado; o erro que sai é o da troca.
            if (restore != Native.INVALID_FILE_ATTRIBUTES && !Native.SetFileAttributesW(target, restore))
                Log.Info("Gravação", "o atributo somente leitura não pôde ser devolvido (erro " + Marshal.GetLastWin32Error() + "): " + _final);
            throw Native.Error(code, _final);
        }

        // A mesma operação do MoveFileExW, feita pelo handle já aberto (o MoveFileExW abriria o temporário de novo).
        // FILE_RENAME_INFO: ReplaceIfExists, RootDirectory (zero), FileNameLength (em bytes) e o nome terminado em zero.
        bool RenameByHandle(string target, bool replaceExisting, out int error)
        {
            int nameOffset = 2 * IntPtr.Size + 4;
            int nameBytes = target.Length * 2;
            int size = nameOffset + nameBytes + 2;
            IntPtr info = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteIntPtr(info, 0, IntPtr.Zero);
                Marshal.WriteByte(info, 0, (byte)(replaceExisting ? 1 : 0));
                Marshal.WriteIntPtr(info, IntPtr.Size, IntPtr.Zero);
                Marshal.WriteInt32(info, 2 * IntPtr.Size, nameBytes);
                Marshal.Copy(target.ToCharArray(), 0, info + nameOffset, target.Length);
                Marshal.WriteInt16(info, nameOffset + nameBytes, 0);
                bool ok = Native.SetFileInformationByHandle(_h, Native.FileRenameInfo, info, size);
                error = ok ? 0 : Marshal.GetLastWin32Error();
                return ok;
            }
            finally { Marshal.FreeHGlobal(info); }
        }

        // Para o gravador que já foi solto por Dispose, ou se o sistema de arquivos não apagar pelo handle.
        void DeleteByPath(bool handleFailed)
        {
            string lp = PathUtil.Long(_temp);
            if (_attrsSet) Native.SetFileAttributesW(lp, Native.FILE_ATTRIBUTE_NORMAL);
            if (Native.DeleteFileW(lp)) return;
            int code = Marshal.GetLastWin32Error();
            if (NotFoundMeansDeleted(handleFailed, code)) return;
            throw Native.Error(code, _temp);
        }

        // "Não encontrado" ao apagar pelo caminho só quer dizer que o temporário saiu quando não houve handle a tentar.
        // Se o apagar pelo próprio handle falhou, o caminho não encontrado é a unidade que sumiu (pen drive puxado): o
        // temporário continua lá e volta com ela, e quem chamou precisa saber.
        internal static bool NotFoundMeansDeleted(bool handleDeleteFailed, int code)
        {
            return !handleDeleteFailed && (code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND);
        }

        void WriteAll(IntPtr p, int count)
        {
            int done = 0;
            while (done < count)
            {
                uint written;
                if (!Native.WriteFile(_h, p + done, (uint)(count - done), out written, IntPtr.Zero)) throw Native.LastError(_final);
                if (written == 0) throw Native.Error(Native.ERROR_WRITE_FAULT, _final);
                done += (int)written;
            }
        }

        static unsafe void Zero(IntPtr p, int count)
        {
            byte* q = (byte*)p;
            for (int i = 0; i < count; i++) q[i] = 0;
        }
    }
}
