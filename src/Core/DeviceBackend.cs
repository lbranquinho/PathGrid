using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace PathGrid.Core
{
    public sealed class DeviceInfo
    {
        public string Id;     // o identificador que o sistema dá ao aparelho; nunca aparece na tela
        public string Name;   // o nome que o aparelho informa ("Apple iPhone")
    }

    public sealed class DeviceObject
    {
        public string Id, Name;
        public bool IsDir;
        public long Size;
        public DateTime ModifiedUtc, CreatedUtc;
    }

    // O aparelho saiu (cabo tirado, tela bloqueada no meio): nada do que estava aberto nele vale mais.
    public sealed class DeviceGoneException : IOException
    {
        public DeviceGoneException() : base(DeviceRules.TextGone) { }
    }

    // Leitura de um objeto do aparelho, do começo ao fim.
    public interface IDeviceStream : IDisposable
    {
        int Read(IntPtr buffer, int count);   // até count bytes; 0 = fim
        void Cancel();                        // de outra thread: a leitura em andamento e as seguintes terminam logo
    }

    // Gravação de um objeto novo. O objeto só passa a existir no aparelho com Commit.
    public interface IDeviceSink : IDisposable
    {
        void Write(IntPtr buffer, int count);
        string Commit();   // devolve o identificador do objeto criado
        void Abort();
    }

    // A parte que conversa com o aparelho (no programa, o WPD do Windows; nos testes, um aparelho de mentira).
    // parentId null = o próprio aparelho, cujos filhos são os armazenamentos. Tudo aqui pode demorar e lança IOException.
    public interface IDeviceBackend
    {
        IList<DeviceInfo> Devices();
        IList<string> ChildIds(string device, string parentId);
        DeviceObject Describe(string device, string objectId);   // null: o objeto não existe mais
        IDeviceStream OpenRead(string device, string objectId);
        string CreateFolder(string device, string parentId, string name);
        IDeviceSink Create(string device, string parentId, string name, long size);
        void Delete(string device, string objectId);             // um objeto; pasta só vazia
        void Rename(string device, string objectId, string newName);   // na mesma pasta
        long FreeSpace(string device, string storageId);         // -1 = desconhecido
    }

    // Caminhos de aparelho: "aparelho:\<aparelho>\<armazenamento>\<pasta>\<arquivo>", pelos nomes que aparecem na tela.
    // Nenhuma regra de letra de unidade ou de rede de PathUtil pega um caminho assim; Parent e Name funcionam nele.
    public static class DevicePath
    {
        public const string Root = "aparelho:";
        public const string RootLabel = "Aparelhos";

        public static bool Is(string path)
        {
            if (path == null || !path.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) return false;
            return path.Length == Root.Length || path[Root.Length] == '\\';
        }

        // "aparelho:" sozinho: a pasta que lista os aparelhos ligados.
        public static bool IsRoot(string path)
        {
            return Is(path) && path.TrimEnd('\\').Length == Root.Length;
        }

        // Os trechos depois de "aparelho:": [aparelho, armazenamento, pasta, ...]. Vazio para a raiz.
        // Um caminho com trecho ".", ".." ou vazio no meio não é de aparelho nenhum: IOException(TextBadPath).
        public static string[] Parts(string path)
        {
            string[] parts;
            if (!TryParts(path, out parts)) throw new IOException(DeviceRules.TextBadPath);
            return parts;
        }

        // false: o caminho é de aparelho mas tem trecho ".", ".." ou vazio no meio (parts fica vazio).
        public static bool TryParts(string path, out string[] parts)
        {
            parts = new string[0];
            if (!Is(path)) return true;
            string rest = path.Substring(Root.Length).TrimEnd('\\');
            if (rest.Length == 0) return true;
            string[] all = rest.Substring(1).Split('\\');   // rest começa com a barra depois de "aparelho:"
            foreach (string p in all)
                if (p.Length == 0 || p == "." || p == "..") return false;
            parts = all;
            return true;
        }

        public static string Of(string deviceSegment)
        {
            return Root + "\\" + deviceSegment;
        }

        // O caminho sem barra no fim e com o prefixo na caixa padrão.
        public static string Clean(string path)
        {
            string p = (path ?? "").TrimEnd('\\');
            return p.Length < Root.Length ? p : Root + p.Substring(Root.Length);
        }

        // O nome que o aparelho informa, na forma que o Windows aceita: os caracteres proibidos viram "_", ponto e
        // espaço saem do fim, um nome de dispositivo ("CON", "nul.txt") ganha "_" na frente. Vazio vira "_".
        public static string SafeName(string raw)
        {
            var sb = new System.Text.StringBuilder(raw ?? "");
            for (int i = 0; i < sb.Length; i++)
            {
                char c = sb[i];
                if (c < ' ' || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    sb[i] = '_';
            }
            string name = sb.ToString().TrimEnd(' ', '.');
            if (name.Length == 0) return "_";
            if (name.Length > 240)
            {
                string stem, ext;
                PathUtil.SplitExt(name, out stem, out ext);
                if (ext.Length > 16) { stem = name; ext = ""; }
                int keep = Math.Min(stem.Length, 240 - ext.Length);
                if (keep > 0 && keep < stem.Length && char.IsHighSurrogate(stem[keep - 1])) keep--;   // não corta um par ao meio
                name = stem.Substring(0, keep).TrimEnd(' ', '.') + ext;
                if (name.Length == 0) return "_";
            }
            return InstantOps.IsDeviceName(name) ? "_" + name : name;
        }
    }

    // O que os comandos podem e não podem fazer num aparelho, com o motivo que vai para a tela. Sem aparelho e sem
    // interface, para os testes alcançarem.
    public static class DeviceRules
    {
        public const string TextGone = "O aparelho foi desconectado.";
        public const string TextNoAnswer = "O aparelho não respondeu.";
        public const string TextRefused = "O aparelho recusou a operação (ele pode estar bloqueado ou só deixar ler).";
        public const string TextNoMove = "Mover não funciona com aparelhos: o aparelho não informa a identidade dos arquivos, e sem ela a origem não pode ser apagada com segurança. Copie e apague depois no aparelho.";
        public const string TextNoDelete = "Excluir não funciona em aparelhos por aqui: não há Lixeira nem desfazer. Apague no próprio aparelho.";
        public const string TextNoRenameHere = "O aparelho e o armazenamento dele não podem ser renomeados por aqui.";
        public const string TextNoOpen = "Copie o arquivo para o computador para abrir.";
        public const string TextNoClipboard = "A área de transferência não leva arquivos de um aparelho. Use copiar para o outro painel (F5).";
        public const string TextNoProperties = "O Windows não mostra propriedades de um item de aparelho por aqui.";
        public const string TextNoReplace = "O aparelho não deixa substituir um arquivo. Apague o antigo no aparelho ou escolha manter os dois.";
        public const string TextNoVerify = "Aparelho: a cópia segue sem a conferência (o arquivo só aparece no aparelho depois de gravado).";
        public const string TextNoFolderHere = "Não é possível criar uma pasta aqui. Entre no armazenamento do aparelho.";
        public const string TextNotHere = "Não é possível gravar aqui. Entre numa pasta do armazenamento do aparelho.";
        public const string TextStorageStays = "O armazenamento de um aparelho não pode ser apagado.";
        public const string TextPickDevice = "Escolha um aparelho e uma pasta dele.";
        public const string TextBadPath = "Este caminho de aparelho não é válido.";
        public const string TextEmptyDevice = "O aparelho não mostrou nada. Desbloqueie a tela e, no iPhone, toque em \"Confiar\" (ou \"Permitir\"); depois recarregue com Ctrl+R.";

        // Copiar ou mover entre dois lugares. null: pode seguir.
        public static string CheckTransfer(bool move, string sourcePath, string destDir)
        {
            bool from = DevicePath.Is(sourcePath), to = DevicePath.Is(destDir);
            if (!from && !to) return null;
            string[] parts;
            if ((to && !DevicePath.TryParts(destDir, out parts)) || (from && !DevicePath.TryParts(sourcePath, out parts))) return TextBadPath;
            if (move) return TextNoMove;
            if (to && DevicePath.Parts(destDir).Length < 2) return DevicePath.IsRoot(destDir) ? TextPickDevice : TextNotHere;
            return null;
        }

        // Os comandos que mexem no item onde ele está, ou que o entregam ao Windows. null: pode seguir.
        public static string CheckDelete(string path) { return DevicePath.Is(path) ? TextNoDelete : null; }
        public static string CheckOpenFile(string path) { return DevicePath.Is(path) ? TextNoOpen : null; }
        public static string CheckClipboard(string path) { return DevicePath.Is(path) ? TextNoClipboard : null; }
        public static string CheckProperties(string path) { return DevicePath.Is(path) ? TextNoProperties : null; }

        public static string CheckNewFolder(string dir)
        {
            if (!DevicePath.Is(dir)) return null;
            string[] parts;
            if (!DevicePath.TryParts(dir, out parts)) return TextBadPath;
            return parts.Length < 2 ? TextNoFolderHere : null;
        }

        // A regra única de "o aparelho sumiu": a exceção própria, ou uma falha com um dos resultados que o Windows dá
        // para dispositivo removido ou não conectado (também quando o backend a entrega como IOException). Quem fala
        // com o aparelho (WpdBackend.Run e a sessão dele, DeviceLocation.Ask e a leitura) decide por aqui.
        const int HrDeviceNotConnected = unchecked((int)0x8007048F);   // ERROR_DEVICE_NOT_CONNECTED
        const int HrDeviceRemoved = unchecked((int)0x80070651);        // ERROR_DEVICE_REMOVED
        const int HrDevNotExist = unchecked((int)0x80070037);          // ERROR_DEV_NOT_EXIST
        const int HrWpdNotOpen = unchecked((int)0x802A0002);           // E_WPD_DEVICE_NOT_OPEN

        public static bool IsGone(Exception ex)
        {
            if (ex == null) return false;
            if (ex is DeviceGoneException) return true;
            int hr = ex.HResult;
            return hr == HrDeviceNotConnected || hr == HrDeviceRemoved || hr == HrDevNotExist || hr == HrWpdNotOpen;
        }

        // "O objeto não existe (mais)": o identificador guardado ficou velho.
        const int HrFileNotFound = unchecked((int)0x80070002), HrPathNotFound = unchecked((int)0x80070003),
            HrNotFound = unchecked((int)0x80070490), HrWpdNotAttached = unchecked((int)0x802A0004);

        public static bool IsNotFound(Exception ex)
        {
            if (ex == null || IsGone(ex)) return false;
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return true;
            int hr = ex.HResult;
            return hr == HrFileNotFound || hr == HrPathNotFound || hr == HrNotFound || hr == HrWpdNotAttached;
        }

        // O Windows anuncia todo volume de disco removível (pendrive, SSD USB, cartão: protocolo MSC) também como
        // aparelho WPD. Quem faz isso é o enumerador WpdBusEnum, e ele fica no começo do identificador:
        // "\\?\swd#wpdbusenum#..." (o de hoje) ou "\\?\wpdbusenumroot#..." (o antigo). Esses já aparecem em Unidades,
        // com letra, e não entram na lista de aparelhos. Celular e câmera (MTP/PTP) vêm pelo barramento de verdade
        // ("\\?\usb#vid_..."). Decide só pelo texto, sem abrir o aparelho.
        public static bool IsDiskVolume(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;
            string id = deviceId;
            if (id.StartsWith(@"\\?\", StringComparison.Ordinal) || id.StartsWith(@"\\.\", StringComparison.Ordinal)) id = id.Substring(4);
            return id.StartsWith("swd#wpdbusenum#", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("wpdbusenumroot#", StringComparison.OrdinalIgnoreCase);
        }

        // A conferência relê o temporário antes de ele ganhar o nome final; no aparelho não há temporário para reler.
        public static bool CanVerify(string destDir) { return !DevicePath.Is(destDir); }

        // O local que responde por um caminho.
        public static ILocation LocationOf(string path)
        {
            return DevicePath.Is(path) ? (ILocation)DeviceLocation.Instance : FsLocation.Instance;
        }
    }

    // Uma thread só para falar com os aparelhos, com uma fila de pedidos: o COM do WPD quer sempre o mesmo tipo de
    // apartamento, e o aparelho atende um pedido de cada vez. Quem pede espera a resposta, mas não para sempre: passado o
    // prazo, ou com o cancelamento, o pedido é abandonado (a thread o termina quando o aparelho soltar, e o resultado é
    // descartado). Nunca chamar da thread da interface.
    public sealed class DeviceThread
    {
        sealed class Request
        {
            public Func<object> Run;
            public object Result;
            public Exception Error;
            public int State;   // 0 esperando ou rodando, 1 pronto, 2 abandonado por quem pediu
        }

        readonly object _sync = new object();
        readonly Queue<Request> _queue = new Queue<Request>();
        Thread _thread;

        // cancelled (pode ser null): consultado enquanto espera; true abandona o pedido com OperationCanceledException.
        public T Call<T>(Func<T> work, int timeoutMs, Func<bool> cancelled)
        {
            if (Thread.CurrentThread == _thread) return work();   // já na thread dos aparelhos (limpeza de um pedido abandonado)
            var r = new Request { Run = delegate { return work(); } };
            lock (_sync)
            {
                _queue.Enqueue(r);
                if (_thread == null) Start();
                Monitor.PulseAll(_sync);
            }
            int start = Environment.TickCount;
            lock (r)
            {
                while (r.State == 0)
                {
                    if (cancelled != null && cancelled())
                    {
                        r.State = 2;
                        throw new OperationCanceledException();
                    }
                    int left = timeoutMs - unchecked(Environment.TickCount - start);
                    if (left <= 0)
                    {
                        r.State = 2;
                        throw new IOException(DeviceRules.TextNoAnswer);
                    }
                    Monitor.Wait(r, Math.Min(left, Tuning.DeviceWaitSliceMs));
                }
            }
            if (r.Error != null) ExceptionDispatchInfo.Capture(r.Error).Throw();
            return (T)r.Result;
        }

        // Sem esperar o resultado (fechar um fluxo): o pedido entra na fila e quem pediu segue.
        public void Post(Action work)
        {
            if (Thread.CurrentThread == _thread) { work(); return; }
            var r = new Request { Run = delegate { work(); return null; } };
            lock (_sync)
            {
                _queue.Enqueue(r);
                if (_thread == null) Start();
                Monitor.PulseAll(_sync);
            }
        }

        // Com _sync tomado. MTA: os objetos do WPD (versão de thread livre) são chamados sem bomba de mensagens.
        void Start()
        {
            var t = new Thread(Loop);
            t.SetApartmentState(ApartmentState.MTA);
            t.IsBackground = true;
            t.Name = "pg-aparelho";
            _thread = t;
            t.Start();
        }

        void Loop()
        {
            for (;;)
            {
                Request r;
                lock (_sync)
                {
                    while (_queue.Count == 0) Monitor.Wait(_sync);
                    r = _queue.Dequeue();
                }
                lock (r) if (r.State == 2) continue;   // abandonado antes de começar
                object result = null;
                Exception error = null;
                try { result = r.Run(); }
                catch (Exception ex) { error = ex; }
                bool abandoned;
                lock (r)
                {
                    abandoned = r.State == 2;
                    if (!abandoned)
                    {
                        r.Result = result;
                        r.Error = error;
                        r.State = 1;
                        Monitor.PulseAll(r);
                    }
                }
                // Ninguém vai receber: o que o pedido abriu (um fluxo do aparelho) é fechado aqui.
                var left = abandoned ? result as IDisposable : null;
                if (left != null)
                    try { left.Dispose(); }
                    catch (Exception) { }
            }
        }
    }
}
