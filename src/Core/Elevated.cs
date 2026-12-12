using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace PathGrid.Core
{
    // "Repetir como administrador": os itens que falharam com acesso negado são refeitos por uma cópia elevada do próprio
    // executável (o Windows pergunta pelo UAC). O pedido vai num arquivo temporário e descreve só aquele trabalho; a
    // cópia elevada executa, grava o resultado num arquivo ao lado e sai. Sem serviço e sem tarefa agendada.

    // Um item do pedido. Op: copy, move, recycle, delete (de vez), removeSource (a cópia já está no destino e falta só
    // apagar a origem) ou removeDir (a pasta da origem que um mover esvaziou).
    public sealed class ElevatedItem
    {
        public const string Copy = "copy", Move = "move", Recycle = "recycle", Delete = "delete", RemoveSource = "removeSource", RemoveDir = "removeDir";

        public string Op, Source, Dest;
        // removeSource: a origem e a cópia como eram quando a cópia terminou; só com as duas iguais a isto a origem sai.
        public long Size, DestSize;
        public long ModifiedTicks, DestModifiedTicks;
    }

    public sealed class ElevatedRequest
    {
        public ConflictPolicy Policy;
        public bool Verify;
        public readonly List<ElevatedItem> Items = new List<ElevatedItem>();

        public string ToJson()
        {
            var items = new List<object>();
            foreach (ElevatedItem it in Items)
                items.Add(new Dictionary<string, object>
                {
                    { "op", it.Op }, { "source", it.Source }, { "dest", it.Dest },
                    { "size", ElevatedJson.Num(it.Size) }, { "destSize", ElevatedJson.Num(it.DestSize) },
                    { "modified", ElevatedJson.Num(it.ModifiedTicks) }, { "destModified", ElevatedJson.Num(it.DestModifiedTicks) }
                });
            return ElevatedJson.Write(new Dictionary<string, object> { { "policy", Policy.ToString() }, { "verify", Verify }, { "items", items } });
        }

        // Lança FormatException se o texto não é um pedido.
        public static ElevatedRequest FromJson(string json)
        {
            if (json != null && json.Length > Tuning.ElevatedJsonMaxBytes) throw new FormatException("pedido grande demais");
            IDictionary<string, object> doc = ElevatedJson.Read(json);
            var r = new ElevatedRequest();
            ConflictPolicy policy;
            // TryParse aceita um número qualquer ("7"): só vale um valor que a enumeração tem
            if (!Enum.TryParse(ElevatedJson.Str(doc, "policy"), out policy) || !Enum.IsDefined(typeof(ConflictPolicy), policy))
                throw new FormatException("regra de conflito desconhecida");
            r.Policy = policy;
            r.Verify = doc.ContainsKey("verify") && doc["verify"] is bool && (bool)doc["verify"];
            List<IDictionary<string, object>> items = ElevatedJson.List(doc, "items");
            if (items.Count > Tuning.ElevatedItemsMax) throw new FormatException("itens demais no pedido");
            foreach (IDictionary<string, object> d in items)
            {
                var it = new ElevatedItem
                {
                    Op = ElevatedJson.Str(d, "op"), Source = ElevatedJson.Str(d, "source"), Dest = ElevatedJson.Str(d, "dest"),
                    Size = ElevatedJson.Long(d, "size"), DestSize = ElevatedJson.Long(d, "destSize"),
                    ModifiedTicks = ElevatedJson.Long(d, "modified"), DestModifiedTicks = ElevatedJson.Long(d, "destModified")
                };
                if (string.IsNullOrEmpty(it.Source)) throw new FormatException("item sem origem");
                if (it.Source.Length > Tuning.ElevatedPathMax || (it.Dest != null && it.Dest.Length > Tuning.ElevatedPathMax))
                    throw new FormatException("caminho longo demais");
                switch (it.Op)
                {
                    case ElevatedItem.Copy:
                    case ElevatedItem.Move:
                    case ElevatedItem.RemoveSource:
                        if (string.IsNullOrEmpty(it.Dest)) throw new FormatException("item sem destino");
                        break;
                    case ElevatedItem.Recycle:
                    case ElevatedItem.Delete:
                    case ElevatedItem.RemoveDir:
                        break;
                    default: throw new FormatException("operação desconhecida: " + it.Op);
                }
                r.Items.Add(it);
            }
            return r;
        }
    }

    // O que aconteceu com um item do pedido. Journal: o que a cópia elevada fez no disco, para o desfazer do trabalho.
    public sealed class ElevatedOutcome
    {
        public bool Ok;
        public string Message;      // o motivo, quando não deu
        public bool AccessDenied;   // nem como administrador
        public readonly List<JournalEntry> Journal = new List<JournalEntry>();
    }

    public sealed class ElevatedResult
    {
        public string Failure;   // o pedido inteiro não rodou (arquivo alterado, ilegível); null: rodou, e Items diz o resto
        public readonly List<ElevatedOutcome> Items = new List<ElevatedOutcome>();

        public string ToJson()
        {
            var items = new List<object>();
            foreach (ElevatedOutcome o in Items)
            {
                var journal = new List<object>();
                foreach (JournalEntry e in o.Journal)
                    journal.Add(new Dictionary<string, object>
                    {
                        { "kind", e.Kind.ToString() }, { "path", e.Path }, { "from", e.From }, { "token", e.RecycleToken },
                        { "size", ElevatedJson.Num(e.Size) }, { "modified", ElevatedJson.Num(e.ModifiedUtc.Ticks) }
                    });
                items.Add(new Dictionary<string, object> { { "ok", o.Ok }, { "message", o.Message }, { "denied", o.AccessDenied }, { "journal", journal } });
            }
            return ElevatedJson.Write(new Dictionary<string, object> { { "failure", Failure }, { "items", items } });
        }

        public static ElevatedResult FromJson(string json)
        {
            IDictionary<string, object> doc = ElevatedJson.Read(json);
            var r = new ElevatedResult { Failure = ElevatedJson.Str(doc, "failure") };
            foreach (IDictionary<string, object> d in ElevatedJson.List(doc, "items"))
            {
                var o = new ElevatedOutcome
                {
                    Ok = d.ContainsKey("ok") && d["ok"] is bool && (bool)d["ok"],
                    Message = ElevatedJson.Str(d, "message"),
                    AccessDenied = d.ContainsKey("denied") && d["denied"] is bool && (bool)d["denied"]
                };
                foreach (IDictionary<string, object> j in ElevatedJson.List(d, "journal"))
                {
                    JournalKind kind;
                    if (!Enum.TryParse(ElevatedJson.Str(j, "kind"), out kind) || !Enum.IsDefined(typeof(JournalKind), kind))
                        throw new FormatException("entrada de diário desconhecida");
                    o.Journal.Add(new JournalEntry
                    {
                        Kind = kind, Path = ElevatedJson.Str(j, "path"), From = ElevatedJson.Str(j, "from"), RecycleToken = ElevatedJson.Str(j, "token"),
                        Size = ElevatedJson.Long(j, "size"), ModifiedUtc = new DateTime(ElevatedJson.Long(j, "modified"), DateTimeKind.Utc)
                    });
                }
                r.Items.Add(o);
            }
            return r;
        }
    }

    // JSON do pedido e do retorno. Os números de 64 bits vão como texto: nenhum leitor os arredonda.
    static class ElevatedJson
    {
        public static string Num(long v) { return v.ToString(CultureInfo.InvariantCulture); }

        public static string Write(object doc)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(doc);
        }

        public static IDictionary<string, object> Read(string json)
        {
            object o;
            try { o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json ?? ""); }
            catch (Exception ex) { throw new FormatException("não é JSON: " + ex.Message); }
            var doc = o as IDictionary<string, object>;
            if (doc == null) throw new FormatException("não é um objeto");
            return doc;
        }

        public static string Str(IDictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) ? v as string : null;
        }

        public static long Long(IDictionary<string, object> d, string key)
        {
            long v;
            string s = Str(d, key);
            if (s == null) return 0;
            if (!long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) throw new FormatException("número inválido em " + key);
            return v;
        }

        public static List<IDictionary<string, object>> List(IDictionary<string, object> d, string key)
        {
            var list = new List<IDictionary<string, object>>();
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return list;
            var items = v as object[];
            if (items == null) throw new FormatException(key + " não é uma lista");
            foreach (object o in items)
            {
                var one = o as IDictionary<string, object>;
                if (one == null) throw new FormatException("item de " + key + " não é um objeto");
                list.Add(one);
            }
            return list;
        }
    }

    // O lado elevado: executa o pedido. Sem interface e sem configurações; só o disco.
    public static class ElevatedWork
    {
        public const string ResultSuffix = ".result", CancelSuffix = ".cancel";
        public const string TextTampered = "O pedido foi alterado depois de criado; nada foi feito.";
        public const string TextUnreadable = "O pedido não pôde ser lido; nada foi feito: ";
        public const string TextCancelled = "Cancelado antes de terminar.";
        public const string TextConflict = "Já existe um item com este nome no destino. Use Tentar de novo para decidir o que fazer com ele.";
        public const string TextChanged = "A origem ou a cópia mudou desde que a cópia terminou; a origem não foi apagada. Use Tentar de novo.";

        public static string Sha256(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                var sb = new StringBuilder();
                foreach (byte b in sha.ComputeHash(data)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        // O processo elevado grava ao lado do pedido, numa pasta em que qualquer programa do usuário escreve. Antes de ler
        // ou gravar o que for: o pedido tem de estar exatamente na pasta temporária, com o nome que o programa dá
        // (PathGrid-admin-<32 hex>.json), e não pode ser um link (ponto de nova análise). null: serve; senão TextTampered.
        public static string CheckRequestFile(string requestFile)
        {
            try
            {
                if (string.IsNullOrEmpty(requestFile)) return TextTampered;
                string full = Path.GetFullPath(requestFile);
                string dir = Path.GetDirectoryName(full), temp = Path.GetFullPath(Path.GetTempPath());
                if (dir == null || !string.Equals(dir.TrimEnd('\\'), temp.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return TextTampered;
                string name = Path.GetFileName(full);
                const string prefix = "PathGrid-admin-", suffix = ".json";
                if (name.Length != prefix.Length + 32 + suffix.Length || !name.StartsWith(prefix, StringComparison.Ordinal)
                    || !name.EndsWith(suffix, StringComparison.Ordinal)) return TextTampered;
                for (int i = prefix.Length; i < prefix.Length + 32; i++)
                {
                    char c = name[i];
                    if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return TextTampered;
                }
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return TextTampered;
                return null;
            }
            catch (Exception) { return TextTampered; }
        }

        // Lê o pedido de requestFile, confere que é o mesmo que o programa gravou (sha256), executa e grava o resultado em
        // requestFile + ".result" (por um arquivo ao lado: quem lê nunca vê o resultado pela metade). Enquanto roda, um
        // arquivo requestFile + ".cancel" manda parar. true: o resultado foi gravado (mesmo que diga que falhou). Um pedido
        // fora do lugar (CheckRequestFile), ou com o arquivo de resultado já existindo (alguém o plantou), não roda e não
        // grava nada: false.
        public static bool RunFile(string requestFile, string sha256, ILocation source, ILocation dest)
        {
            if (CheckRequestFile(requestFile) != null) return false;
            string final = requestFile + ResultSuffix, tmp = final + ".tmp";
            try { if (File.Exists(final) || File.Exists(tmp)) return false; }
            catch (Exception) { return false; }
            ElevatedResult result;
            try
            {
                if (new FileInfo(requestFile).Length > Tuning.ElevatedJsonMaxBytes) throw new FormatException("pedido grande demais");
                byte[] raw = File.ReadAllBytes(requestFile);
                if (!string.Equals(Sha256(raw), sha256, StringComparison.OrdinalIgnoreCase)) result = new ElevatedResult { Failure = TextTampered };
                else
                {
                    ElevatedRequest request = ElevatedRequest.FromJson(new UTF8Encoding(false).GetString(raw));
                    string cancel = requestFile + CancelSuffix;
                    result = Run(request, source, dest, delegate { return File.Exists(cancel); });
                }
            }
            catch (Exception ex) { result = new ElevatedResult { Failure = TextUnreadable + ex.Message }; }
            bool created = false;
            try
            {
                // CreateNew: nunca grava por cima de um arquivo (ou link) que já esteja lá
                byte[] bytes = new UTF8Encoding(false).GetBytes(result.ToJson());
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    fs.Write(bytes, 0, bytes.Length);
                }
                File.Move(tmp, final);   // falha se o resultado apareceu no meio do caminho
                return true;
            }
            catch (Exception)
            {
                if (created)
                    try { File.Delete(tmp); }
                    catch (Exception) { }
                return false;
            }
        }

        // Um resultado por item, na mesma ordem. Nunca lança.
        public static ElevatedResult Run(ElevatedRequest request, ILocation source, ILocation dest, Func<bool> cancelled)
        {
            var result = new ElevatedResult();
            foreach (ElevatedItem it in request.Items)
            {
                ElevatedOutcome o;
                if (cancelled != null && cancelled()) o = new ElevatedOutcome { Message = TextCancelled };
                else
                {
                    try { o = RunItem(request, it, source, dest, cancelled); }
                    catch (Exception ex) { o = new ElevatedOutcome { Message = ex.Message, AccessDenied = IsAccessDenied(ex) }; }
                }
                result.Items.Add(o);
            }
            return result;
        }

        static ElevatedOutcome RunItem(ElevatedRequest request, ElevatedItem it, ILocation source, ILocation dest, Func<bool> cancelled)
        {
            switch (it.Op)
            {
                case ElevatedItem.Copy:
                case ElevatedItem.Move:
                    return RunJob(new JobSpec
                    {
                        Kind = it.Op == ElevatedItem.Move ? JobKind.Move : JobKind.Copy, Source = source, Dest = dest,
                        Pairs = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(it.Source, it.Dest) }, PairsAnyKind = true,
                        Policy = request.Policy, Verify = request.Verify
                    }, cancelled);
                case ElevatedItem.Recycle:
                case ElevatedItem.Delete:
                    return RunJob(new JobSpec
                    {
                        Kind = JobKind.Delete, Source = source, SourcePaths = new List<string> { it.Source }, Permanent = it.Op == ElevatedItem.Delete
                    }, cancelled);
                case ElevatedItem.RemoveSource:
                    {
                        Item now = source.Stat(it.Source);
                        if (now == null) return new ElevatedOutcome { Message = Scanner.GoneMessage };
                        Item there = dest.Stat(it.Dest);
                        bool same = !now.IsDir && now.Size == it.Size && now.ModifiedUtc.Ticks == it.ModifiedTicks
                            && there != null && !there.IsDir && there.Size == it.DestSize && there.ModifiedUtc.Ticks == it.DestModifiedTicks;
                        if (!same) return new ElevatedOutcome { Message = TextChanged };
                        source.DeletePermanent(it.Source);
                        return new ElevatedOutcome { Ok = true };
                    }
                case ElevatedItem.RemoveDir:
                    source.RemoveEmptyDir(it.Source);
                    return new ElevatedOutcome { Ok = true };
                default:
                    return new ElevatedOutcome { Message = "operação desconhecida: " + it.Op };
            }
        }

        // Um trabalho de um item só, pelo mesmo motor da fila (tudo ou nada, conferência, Lixeira). Um trabalho que se pausa
        // sozinho (disco cheio) é cancelado: aqui não há ninguém para mandar continuar.
        static ElevatedOutcome RunJob(JobSpec spec, Func<bool> cancelled)
        {
            var job = new Job(spec);
            var done = new ManualResetEventSlim(false);
            string paused = null;
            Starter.Deep.Run(delegate
            {
                try { job.Run(); }
                finally { done.Set(); }
            });
            while (!done.Wait(Tuning.ElevatedPollMs))
            {
                if (cancelled != null && cancelled()) job.Cancel();
                else
                {
                    JobProgress now = job.Snapshot();
                    if (now.State == JobState.Paused)
                    {
                        paused = string.IsNullOrEmpty(now.Warning) ? TextCancelled : now.Warning;
                        job.Cancel();
                    }
                }
            }
            var o = new ElevatedOutcome();
            o.Journal.AddRange(job.Journal.Entries);
            JobProgress p = job.Snapshot();
            IList<ItemError> errors = job.PendingErrors;
            if (errors.Count > 0)
            {
                o.Message = errors[0].Message + (errors.Count > 1 ? " (e mais " + Format.Count(errors.Count - 1) + (errors.Count == 2 ? " erro)" : " erros)") : "");
                foreach (ItemError e in errors) if (e.AccessDenied) o.AccessDenied = true;
            }
            else if (p.State == JobState.Cancelled) o.Message = paused ?? TextCancelled;
            else if (job.PendingConflicts.Count > 0) o.Message = TextConflict;
            else o.Ok = true;
            return o;
        }

        static bool IsAccessDenied(Exception ex)
        {
            for (Exception x = ex; x != null; x = x.InnerException)
                if (x is UnauthorizedAccessException) return true;
            return false;
        }
    }

    // O lado de quem pede: escolhe os erros, grava o pedido, inicia a cópia elevada, espera e aplica o resultado ao trabalho.
    public static class ElevatedRetry
    {
        public const string Arg = "/elevated";
        public const string TextLabel = "Repetir como administrador";
        public const string TextRunning = "Repetindo como administrador. O Windows pode pedir a sua confirmação.";
        public const string TextBusy = "Este trabalho está sendo repetido como administrador. Espere terminar.";
        public const string TextRefused = "A permissão de administrador não foi dada. Nada foi alterado, e os erros continuam na lista.";
        public const string TextLaunchFailed = "Não foi possível iniciar como administrador; os erros continuam na lista: ";
        public const string TextNoResult = "A repetição como administrador terminou sem dizer o resultado; os erros continuam na lista. Use Tentar de novo para conferir o que falta.";
        public const string TextDone = "Repetido como administrador.";
        const int ErrorCancelledByUser = 1223;   // ERROR_CANCELLED: o dono recusou no UAC

        // Inicia exe elevado com o pedido e espera ele sair. Lança Win32Exception quando o Windows não inicia (1223: o
        // dono recusou). Os testes trocam por um que roda o pedido aqui mesmo, ou que recusa.
        public delegate void Launcher(string exe, string requestFile, string sha256);

        sealed class Running
        {
            public Job Job;
            public string RequestFile;   // null até o pedido ser gravado
        }

        static readonly List<Running> Active = new List<Running>();

        // Os erros que uma cópia elevada pode refazer: acesso negado, de um item, e que repetir resolve.
        public static List<ItemError> Pick(IList<ItemError> errors)
        {
            var picked = new List<ItemError>();
            if (errors != null)
                foreach (ItemError e in errors)
                    if (e != null && e.AccessDenied && e.Source != null && e.Retry != ErrorRetry.Notice) picked.Add(e);
            return picked;
        }

        // O botão vale entre passadas, com algum erro de acesso negado, e sem outra repetição elevada deste trabalho.
        public static bool CanOffer(JobState state, IList<ItemError> errors, bool busy)
        {
            return !busy && (state == JobState.Finished || state == JobState.Queued) && Pick(errors).Count > 0;
        }

        public static ElevatedRequest Build(JobSpec spec, IList<ItemError> picked)
        {
            var r = new ElevatedRequest { Policy = spec.Policy, Verify = spec.Verify };
            foreach (ItemError e in picked)
            {
                var it = new ElevatedItem { Source = e.Source.Path, Dest = e.DestPath };
                if (e.Retry == ErrorRetry.SourceLeft)
                {
                    it.Op = ElevatedItem.RemoveSource;
                    it.Dest = e.Copy.Path;
                    it.Size = e.Source.Size;
                    it.ModifiedTicks = e.Source.ModifiedUtc.Ticks;
                    it.DestSize = e.Copy.Size;
                    it.DestModifiedTicks = e.Copy.ModifiedUtc.Ticks;
                }
                else if (e.Retry == ErrorRetry.EmptyDir) it.Op = ElevatedItem.RemoveDir;
                else if (spec.Kind == JobKind.Delete) it.Op = spec.Permanent ? ElevatedItem.Delete : ElevatedItem.Recycle;
                else it.Op = spec.Kind == JobKind.Move ? ElevatedItem.Move : ElevatedItem.Copy;
                r.Items.Add(it);
            }
            return r;
        }

        public static bool IsBusy(Job job)
        {
            lock (Active)
                foreach (Running r in Active) if (r.Job == job) return true;
            return false;
        }

        // Marca o trabalho como em repetição elevada. false: já estava. Quem recebe true chama Run em seguida.
        public static bool TryBegin(Job job)
        {
            if (job == null) throw new ArgumentNullException("job");
            lock (Active)
            {
                foreach (Running r in Active) if (r.Job == job) return false;
                Active.Add(new Running { Job = job });
                return true;
            }
        }

        // Para fechar a janela: o que está sendo refeito como administrador agora.
        public static List<RunningOp> RunningOps()
        {
            var ops = new List<RunningOp>();
            lock (Active)
                foreach (Running r in Active) ops.Add(new RunningOp { Kind = OpKind.Elevated, Title = r.Job.Title });
            return ops;
        }

        // Pede a cada cópia elevada em andamento que pare (pelo arquivo que ela vigia). Não espera.
        public static void CancelAll()
        {
            var files = new List<string>();
            lock (Active)
                foreach (Running r in Active) if (r.RequestFile != null) files.Add(r.RequestFile);
            foreach (string f in files)
                try { File.WriteAllText(f + ElevatedWork.CancelSuffix, ""); }
                catch (Exception) { }
        }

        // O Windows inicia o executável elevado (pergunta do UAC) e esta chamada espera ele terminar.
        public static void LaunchElevated(string exe, string requestFile, string sha256)
        {
            var psi = new ProcessStartInfo(exe, Arg + " \"" + requestFile + "\" " + sha256) { UseShellExecute = true, Verb = "runas" };
            using (Process p = Process.Start(psi))
                if (p != null) p.WaitForExit();
        }

        // Depois de TryBegin, fora da thread da interface: bloqueia até a cópia elevada terminar. Devolve o que dizer ao
        // dono: TextDone quando todos os erros escolhidos saíram, ou o motivo de não terem saído. Nunca lança. Enquanto
        // roda, o diário do trabalho fica reservado como numa passada: um desfazer espera, e não apaga a cópia de um
        // arquivo cuja origem está sendo removida.
        public static string Run(Job job, string exe, string tempDir, Launcher launch)
        {
            string file = null;
            bool inPass = false;
            try
            {
                List<ItemError> picked = Pick(job.PendingErrors);
                if (picked.Count == 0) return TextDone;
                byte[] raw = new UTF8Encoding(false).GetBytes(Build(job.Spec, picked).ToJson());
                file = Path.Combine(tempDir, "PathGrid-admin-" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllBytes(file, raw);
                lock (Active)
                    foreach (Running r in Active) if (r.Job == job) r.RequestFile = file;
                job.Journal.BeginPass();
                inPass = true;
                try { launch(exe, file, ElevatedWork.Sha256(raw)); }
                catch (Win32Exception ex)
                {
                    return ex.NativeErrorCode == ErrorCancelledByUser ? TextRefused : TextLaunchFailed + ex.Message;
                }
                ElevatedResult result;
                try { result = ElevatedResult.FromJson(File.ReadAllText(file + ElevatedWork.ResultSuffix, Encoding.UTF8)); }
                catch (Exception) { return TextNoResult; }
                if (result.Failure != null) return result.Failure;
                if (result.Items.Count != picked.Count) return TextNoResult;
                // Uma passada que começou no meio do caminho (uma decisão tomada antes do pedido voltou à fila): o resultado
                // espera ela acabar. O que ela tiver recolocado já saiu da lista, e só o diário recebe o que foi feito.
                for (;;)
                {
                    try { job.SettleElevated(picked, result.Items); break; }
                    catch (InvalidOperationException) { Thread.Sleep(Tuning.ElevatedPollMs); }
                }
                int left = 0;
                string first = null;
                foreach (ElevatedOutcome o in result.Items)
                    if (!o.Ok)
                    {
                        left++;
                        if (first == null) first = o.Message;
                    }
                if (left == 0) return TextDone;
                return (left == 1 ? "1 item continua com erro" : Format.Count(left) + " itens continuam com erro") + ", mesmo como administrador: " + first;
            }
            catch (Exception ex) { return TextLaunchFailed + ex.Message; }
            finally
            {
                if (inPass) job.Journal.EndPass();
                lock (Active) Active.RemoveAll(delegate(Running r) { return r.Job == job; });
                if (file != null)
                    foreach (string f in new[] { file, file + ElevatedWork.ResultSuffix, file + ElevatedWork.ResultSuffix + ".tmp", file + ElevatedWork.CancelSuffix })
                        try { File.Delete(f); }
                        catch (Exception) { }
            }
        }
    }
}
