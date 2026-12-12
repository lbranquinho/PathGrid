using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace PathGrid.Core
{
    // A Lixeira do Windows. Quem envia é o shell (SHFileOperationW); restaurar é mexer direto no par de arquivos que o
    // Windows guarda em <unidade>:\$Recycle.Bin\<SID>\ para cada item: $R... (o item) e $I... (de onde ele veio).
    public static class RecycleBin
    {
        // Resultado de Send para um item que continua no disco.
        public const string NotDeleted = "";

        // Dona da pergunta do Windows ("apagar de vez?"). A janela principal preenche ao abrir; com zero, a pergunta
        // abre sem dona e pode ficar atrás do programa.
        public static IntPtr OwnerWindow;

        const int MaxPath = 259;   // o shell não trabalha com caminho maior que isto

        // Só para testes: chamado depois de cada chamada ao Windows; pode lançar.
        internal static Action AfterShellCall;
        const string BinFolder = "$Recycle.Bin";

        // Nunca lança: na dúvida, o lugar não tem Lixeira.
        public static bool Supported(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || path.Length > MaxPath) return false;
                string root = DriveRoot(path);
                if (root == null || Native.GetDriveTypeW(PathUtil.Long(root)) != Native.DRIVE_FIXED) return false;
                uint attrs = Native.GetFileAttributesW(PathUtil.Long(root + BinFolder));
                return attrs != Native.INVALID_FILE_ATTRIBUTES && (attrs & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
            }
            catch (Exception) { return false; }
        }

        // Um resultado por caminho, na mesma ordem: o token (caminho do $R), null (apagado sem ir para a Lixeira,
        // porque o usuário aceitou o aviso do próprio Windows) ou NotDeleted (continua no disco).
        public static IList<string> Send(IList<string> paths)
        {
            CheckSendable(paths);
            var result = new List<string>(new string[paths.Count]);
            if (paths.Count == 0) return result;

            // Os $I que cada Lixeira envolvida já tinha. Só conta como desta chamada um $I que não estava lá e que foi criado
            // a partir de agora; sem a lista, excluir o mesmo caminho duas vezes em seguida confundiria os dois tokens.
            string sid = UserSid();
            var seen = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string p in paths)
            {
                string bin = DriveRoot(p) + BinFolder + "\\" + sid;
                if (seen.ContainsKey(bin)) continue;
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Item info in InfoFiles(bin)) names.Add(info.Name);
                seen[bin] = names;
            }
            DateTime since = DateTime.UtcNow.AddSeconds(-Tuning.RecycleScanMarginSeconds);

            var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // caminho original → $R
            var pending = new List<int>();
            for (int i = 0; i < paths.Count; i++) pending.Add(i);

            // O Windows para no primeiro item que falha e nem tenta os seguintes. Por isso, depois de cada chamada, o primeiro
            // que continua no disco é a falha de verdade e os que vêm depois dele vão de novo, até todos terem sido tentados.
            // Cada rodada resolve pelo menos um item, então o laço acaba.
            try
            {
                while (pending.Count > 0)
                {
                    var batch = new List<string>(pending.Count);
                    foreach (int i in pending) batch.Add(paths[i]);
                    ShellDelete(batch);
                    Action hook = AfterShellCall;
                    if (hook != null) hook();
                    CollectTokens(seen, since, tokens);

                    // O código de retorno do shell não diz o que houve com cada item; quem diz é a Lixeira e o disco.
                    var untried = new List<int>();
                    bool failed = false;
                    foreach (int i in pending)
                    {
                        string token;
                        if (tokens.TryGetValue(MatchKey(paths[i]), out token)) result[i] = token;
                        else if (Gone(paths[i])) result[i] = null;
                        else if (!failed) { result[i] = NotDeleted; failed = true; }
                        else untried.Add(i);
                    }
                    pending = untried;
                }
            }
            catch (Exception)
            {
                // Daqui não sai exceção: o Windows já foi chamado, e os itens que foram para a Lixeira perderiam os tokens.
                // As rodadas param e o resultado dos que faltam sai do que a Lixeira e o disco mostram agora; o que
                // continua no disco, tentado ou não, é NotDeleted.
                try { CollectTokens(seen, since, tokens); }
                catch (Exception) { }
                foreach (int i in pending)
                {
                    string token;
                    if (tokens.TryGetValue(MatchKey(paths[i]), out token)) result[i] = token;
                    else result[i] = Gone(paths[i]) ? null : NotDeleted;
                }
            }
            return result;
        }

        // Tira o item da Lixeira e o põe de volta em originalPath. Se algo falhar antes da troca de nome, ele continua na Lixeira.
        public static void Restore(string token, string originalPath)
        {
            if (!IsToken(token)) throw new ArgumentException("Não é um item da Lixeira. (" + token + ")", "token");
            if (string.IsNullOrEmpty(originalPath)) throw new ArgumentException("Falta o caminho original.", "originalPath");
            // O $I diz de onde o item saiu: com ele presente, um token trocado não devolve o item com o nome de outro.
            string recorded = ReadOriginalPath(InfoPath(token));
            // Valem também os nomes postos de lado do próprio arquivo (PathUtil.Aside e ShortAside): ao substituir no mesmo
            // volume, o antigo sai do nome dele antes de ir para a Lixeira, e volta com o nome de verdade.
            if (recorded != null && !string.Equals(MatchKey(recorded), MatchKey(originalPath), StringComparison.OrdinalIgnoreCase)
                && !PathUtil.IsAsideOf(MatchKey(recorded), MatchKey(originalPath)))
                throw new ArgumentException("Este item da Lixeira não saiu deste lugar. (" + originalPath + ")", "originalPath");
            if (!Gone(originalPath)) throw Native.Error(Native.ERROR_ALREADY_EXISTS, originalPath);
            if (Gone(token)) throw Native.Error(Native.ERROR_FILE_NOT_FOUND, token);

            string parent = PathUtil.Parent(originalPath);
            if (parent != "") FsLocation.Instance.CreateDir(parent);
            FsLocation.Instance.Rename(token, originalPath);
            // O item já voltou: um $I que não saia é só uma entrada vazia na Lixeira, não motivo para falhar.
            Native.DeleteFileW(PathUtil.Long(InfoPath(token)));
        }

        // Tudo o que faz Send recusar a lista inteira, antes de tocar em qualquer item.
        internal static void CheckSendable(IList<string> paths)
        {
            if (paths == null) throw new ArgumentNullException("paths");
            foreach (string p in paths)
            {
                if (!Supported(p)) throw new NotSupportedException("Este local não tem Lixeira. (" + p + ")");
                if (PathUtil.Parent(p) == "") throw new IOException("Não é possível apagar a raiz de uma unidade. (" + p + ")");
                if (Gone(p)) throw Native.Error(Native.ERROR_FILE_NOT_FOUND, p);
            }
        }

        // Lê os $I que apareceram desde a última leitura e guarda, por caminho original, o $R de cada um.
        static void CollectTokens(Dictionary<string, HashSet<string>> seen, DateTime since, Dictionary<string, string> tokens)
        {
            foreach (KeyValuePair<string, HashSet<string>> bin in seen)
            {
                foreach (Item info in InfoFiles(bin.Key))
                {
                    if (info.CreatedUtc < since || !bin.Value.Add(info.Name)) continue;
                    string original = ReadOriginalPath(info.Path);
                    string r = PathUtil.Combine(bin.Key, "$R" + info.Name.Substring(2));
                    if (original != null && !Gone(r)) tokens[MatchKey(original)] = r;
                }
            }
        }

        // Uma chamada só para a lista inteira, numa thread STA própria: o shell exige STA e quem chama Send são threads de trabalho.
        static void ShellDelete(IList<string> paths)
        {
            var list = new StringBuilder();
            foreach (string p in paths) list.Append(p).Append('\0');
            string from = list.ToString();   // o nulo que fecha a lista é o terminador que StringToHGlobalUni acrescenta
            Exception error = null;

            var t = new Thread(delegate()
            {
                IntPtr mem = IntPtr.Zero;
                try
                {
                    mem = Marshal.StringToHGlobalUni(from);
                    var op = new Native.SHFILEOPSTRUCTW();
                    op.hwnd = OwnerWindow;
                    op.wFunc = Native.FO_DELETE;
                    op.pFrom = mem;
                    // WANTNUKEWARNING: se um item não cabe na Lixeira, o Windows pergunta em vez de apagar de vez calado.
                    op.fFlags = Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_NOERRORUI
                        | Native.FOF_WANTNUKEWARNING;
                    Native.SHFileOperationW(ref op);
                }
                catch (Exception ex) { error = ex; }
                finally { if (mem != IntPtr.Zero) Marshal.FreeHGlobal(mem); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (error != null) throw new IOException("A chamada à Lixeira do Windows falhou: " + error.Message, error);
        }

        // Os arquivos $I de uma pasta de Lixeira. A pasta do usuário só passa a existir na primeira exclusão dele naquela unidade.
        static List<Item> InfoFiles(string bin)
        {
            var found = new List<Item>();
            try
            {
                FsLocation.Instance.List(bin, delegate(IList<Item> chunk)
                {
                    foreach (Item it in chunk)
                        if (!it.IsDir && it.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) found.Add(it);
                }, CancellationToken.None);
            }
            catch (DirectoryNotFoundException) { }
            return found;
        }

        // Caminho original gravado num $I: versão (8 bytes), tamanho (8), data da exclusão (8) e o caminho em UTF-16,
        // que na versão 1 ocupa 520 bytes fixos e na versão 2 vem depois de 4 bytes com a quantidade de caracteres.
        // null se o arquivo não pôde ser lido ou não tem esse formato.
        internal static string ReadOriginalPath(string infoPath)
        {
            Block b = BlockPool.Rent();
            try
            {
                int n;
                using (IReader r = FsLocation.Instance.OpenRead(infoPath, 0, false)) n = r.Read(b);
                if (n < 24) return null;
                long version = Marshal.ReadInt64(b.Ptr, 0);
                int start, chars;
                if (version == 1) { start = 24; chars = 260; }
                else if (version == 2 && n >= 28) { start = 28; chars = Marshal.ReadInt32(b.Ptr, 24); }
                else return null;
                if (chars <= 0) return null;
                chars = Math.Min(chars, (n - start) / 2);
                string s = Marshal.PtrToStringUni(b.Ptr + start, chars);
                int end = s.IndexOf('\0');
                if (end >= 0) s = s.Substring(0, end);
                return s == "" ? null : s;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            finally { BlockPool.Return(b); }
        }

        // Um token é um item $R dentro de <raiz>\$Recycle.Bin\<SID>\.
        static bool IsToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            // "." e ".." no meio fariam o caminho parecer da Lixeira e levar a outro lugar
            foreach (string part in token.Split('\\', '/'))
                if (part == "." || part == "..") return false;
            string bin = PathUtil.Parent(PathUtil.Parent(token));
            string root = PathUtil.Parent(bin);
            return PathUtil.Name(token).StartsWith("$R", StringComparison.OrdinalIgnoreCase)
                && string.Equals(PathUtil.Name(bin), BinFolder, StringComparison.OrdinalIgnoreCase)
                && root != "" && PathUtil.Parent(root) == "";
        }

        static string InfoPath(string token)
        {
            return PathUtil.Combine(PathUtil.Parent(token), "$I" + PathUtil.Name(token).Substring(2));
        }

        // "X:\" de um caminho com letra de unidade; null para rede, caminho relativo ou com prefixo.
        static string DriveRoot(string path)
        {
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\') return null;
            char c = char.ToUpperInvariant(path[0]);
            return c >= 'A' && c <= 'Z' ? c + ":\\" : null;
        }

        static string UserSid()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return id.User.Value;
        }

        // O $I guarda o caminho sem barra no fim (a comparação sem diferenciar maiúsculas fica por conta do dicionário).
        static string MatchKey(string path)
        {
            return path.TrimEnd('\\');
        }

        // Só "sumiu" com a confirmação do sistema de arquivos; erro ao consultar conta como "ainda está lá".
        static bool Gone(string path)
        {
            if (Native.GetFileAttributesW(PathUtil.Long(path)) != Native.INVALID_FILE_ATTRIBUTES) return false;
            int code = Marshal.GetLastWin32Error();
            return code == Native.ERROR_FILE_NOT_FOUND || code == Native.ERROR_PATH_NOT_FOUND;
        }
    }
}
