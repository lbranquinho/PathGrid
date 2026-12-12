using PathGrid.Core;
using PathGrid.Shell;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Os comandos de arquivo das teclas e da barra. Chamados na thread da interface; o que toca o disco ou o shell roda em
    // outra thread e volta com BeginInvoke. A lógica que dá para testar fica em Core (CommandRules, OpTracker, SerialWork).
    public static partial class Commands
    {
        const string TextNoBinTitle = "Excluir definitivamente";
        const string TextUndoNoBin = "Este local não tem Lixeira. Apagar de vez o que foi copiado?";
        const string TextUndoDeclined = "Nada foi desfeito.";
        const string TextRenaming = "Renomeação em andamento. Repita o comando depois dela.";
        const string TextNotShown = "O item em foco não aparece na lista.";

        // Padrões salvos, lidos uma vez ao abrir (Settings.Get pode esperar a gravação em disco).
        static bool _verifyDefault;
        static ConflictPolicy _conflictDefault = ConflictPolicy.AskAtEnd;
        static List<string> _favorites = new List<string>();
        static bool _favoritesUnread;   // as configurações não abriram: a lista em memória não é a que está gravada

        static MainForm _form;
        static int _uiThread = -1;
        static bool _undoing;
        // O desfazer mexendo no disco (da chamada a UndoLast até ela voltar), e o título do que ele desfaz: para fechar.
        static volatile bool _undoRunning;
        static string _undoTitle;
        // Renomear e nova pasta mexendo no disco, fora da fila: para fechar.
        static readonly List<RunningOp> Quick = new List<RunningOp>();
        static int _pending;     // idas e voltas deste arquivo a caminho (thread da interface)
        static readonly HashSet<string> Checking = new HashSet<string>();   // comandos esperando a consulta à Lixeira

        // Operações começadas aqui que ainda não terminaram de vez: desfazer espera por elas.
        static readonly OpTracker Ops = new OpTracker();
        // Os fins (diário no desfazer, registro, mensagem) são tratados um de cada vez, na ordem em que aconteceram.
        static readonly SerialWork Ends = new SerialWork();

        static readonly object DismissSync = new object();
        static readonly List<Job> ToDismiss = new List<Job>();   // instantâneos terminados limpos, à espera de Run() voltar

        // Para o condutor de teste: o último trabalho criado, a última mensagem e se ainda há algo a caminho.
        internal static Job LastJob;
        internal static string LastMessage;
        internal static string LastShellInfo;
        internal static int Started;   // trabalhos enfileirados por Start
        internal static bool Busy { get { return _pending > 0 || Ends.Pending > 0; } }

        // Uma vez, ao criar a janela, na thread da interface.
        public static void Attach(MainForm f)
        {
            _form = f;
            _uiThread = Thread.CurrentThread.ManagedThreadId;
            Ends.Failed = delegate(Exception ex) { Log.Error("Fim de operação", ex); };
            _verifyDefault = CommandRules.ParseVerify(Settings.Get("verifyDefault", ""));
            _conflictDefault = CommandRules.ParsePolicy(Settings.Get("conflictDefault", ""));
            _favorites = FavoriteRules.Clean(Settings.GetList("favorites"));
            _favoritesUnread = !Settings.Recover();
            CopyQueue.Instance.Changed += OnQueueChanged;
            UndoStack.Instance.Settled += OnUndoSettled;
            AttachCompare(f);
        }

        // "Usar como padrão" das opções de cópia: vale já nos próximos comandos e é gravado fora da thread da interface.
        internal static void SaveDefaults(ConflictPolicy policy, bool verify)
        {
            _conflictDefault = policy;
            _verifyDefault = verify;
            SettingsWriter.Set("conflictDefault", CopyOptionsRules.PolicySetting(policy));
            SettingsWriter.Set("verifyDefault", CopyOptionsRules.VerifySetting(verify));
        }

        public static void Detach(MainForm f)
        {
            if (_form != f) return;
            CopyQueue.Instance.Changed -= OnQueueChanged;
            UndoStack.Instance.Settled -= OnUndoSettled;
            DetachCompare();
            _form = null;
        }

        // Com a caixa do nome aberta (ou a resposta dela a caminho), o comando não pega a seleção: a confirmação pela
        // perda do foco já foi pedida e rodaria no meio dele.
        static bool RenameInProgress(MainForm f)
        {
            if (!f.LeftPane.Renaming && !f.RightPane.Renaming) return false;
            Say(f, TextRenaming);
            return true;
        }

        // ------------------------------------------------------------ copiar e mover

        public static void CopyToOther(MainForm f, bool withOptions) { Transfer(f, JobKind.Copy, withOptions); }

        public static void MoveToOther(MainForm f, bool withOptions) { Transfer(f, JobKind.Move, withOptions); }

        static void Transfer(MainForm f, JobKind kind, bool withOptions)
        {
            if (RenameInProgress(f) || RefusedWhileClosing(f)) return;
            string key = kind == JobKind.Move ? "move" : "copy";
            if (Checking.Contains(key)) return;   // repetição da tecla enquanto o mesmo comando consulta o destino
            UiTrace.Begin("comando " + key);
            try
            {
                Pane src = f.Active, dst = f.Other;
                UiTrace.Begin("seleção");
                IList<Item> sel = src.Selection;
                UiTrace.End();
                string why = CommandRules.CheckTransfer(src.CurrentPath, sel.Count, dst.CurrentPath, dst.Navigating);
                if (why == null && dst.InSearch) why = SearchRules.TextOtherIsResults;
                if (why == null) why = SameNamesInResults(src, sel);
                if (why != null) { Say(f, why); return; }
                why = DeviceRules.CheckTransfer(kind == JobKind.Move, src.CurrentPath, dst.CurrentPath);
                if (why != null) { Say(f, why); return; }
                // os padrões entram antes do diálogo de opções: o que se escolher nele vale
                UiTrace.Begin("JobSpec (" + sel.Count + " itens)");
                var spec = new JobSpec
                {
                    Kind = kind, Source = src.Provider, Dest = dst.Provider, SourcePaths = Paths(sel),
                    DestDir = dst.CurrentPath, Policy = _conflictDefault, Verify = _verifyDefault
                };
                UiTrace.End();
                Launch(f, key, spec, withOptions, null);
            }
            finally { UiTrace.End(); }
        }

        // Copiar ou mover com os padrões salvos já na especificação. key: o nome em Checking enquanto o destino é
        // consultado. started roda no fim, sempre: true se o trabalho entrou na fila, false se não entrou (opções
        // canceladas, janela fechando).
        static void Launch(MainForm f, string key, JobSpec spec, bool withOptions, Action<bool> started)
        {
            Action go = delegate
            {
                Job job = null;
                if (!RefusedWhileClosing(f) && (!withOptions || Dialogs.CopyOptions(f, spec)))
                {
                    // gravando num aparelho não há temporário para reler: a conferência sai, e isso é dito
                    bool unverified = spec.Verify && !DeviceRules.CanVerify(spec.DestDir);
                    if (unverified) spec.Verify = false;
                    job = Start(f, spec);
                    if (job != null && unverified) Say(f, DeviceRules.TextNoVerify);
                }
                if (started != null) started(job != null);
            };
            if (!CommandRules.NeedsRecycleCheck(spec.Policy)) { go(); return; }
            // Substituir como padrão só onde há Lixeira; perguntar isso toca o destino
            _pending++;
            Checking.Add(key);
            ILocation dest = spec.Dest;
            string dir = spec.DestDir;
            Starter.Shared.Run(delegate
            {
                bool can = false;
                try { can = dest.CanRecycle(dir); }
                catch (Exception) { }
                Post(f, delegate
                {
                    _pending--;
                    Checking.Remove(key);
                    spec.Policy = CommandRules.DefaultPolicy(spec.Policy, can);
                    go();
                });
            });
        }

        // ------------------------------------------------------------ área de transferência e arrastar

        // Uma fila só, na ordem das teclas: um Ctrl+V logo depois de um Ctrl+C (ou Ctrl+X) sempre vê o resultado dele, ou
        // a falha dele. Um pedido que passa de Tuning.ClipboardTimeoutMs é abandonado e solta as travas do comando.
        static readonly StaQueue Clip = new StaQueue(Tuning.ClipboardTimeoutMs)
        {
            Failed = delegate(Exception ex) { Log.Error("Área de transferência", ex); }
        };
        static uint? _lastPastedCut;   // número de sequência da área no último recorte colado (thread da interface)

        // Ctrl+C / Ctrl+X: a seleção do painel ativo vai para a área de transferência no formato do Explorer. Os itens
        // recortados não mudam de aparência; o mover acontece no colar.
        public static void ClipboardCopy(MainForm f, bool cut)
        {
            if (RenameInProgress(f)) return;
            Pane p = f.Active;
            IList<Item> sel = p.Selection;
            string why = CommandRules.CheckSelection(p.CurrentPath, sel.Count);
            if (why == null) why = DeviceRules.CheckClipboard(p.CurrentPath);
            if (why == null) why = SameNamesInResults(p, sel);
            if (why != null) { Say(f, why); return; }
            List<string> paths = Paths(sel);
            _pending++;
            Clip.Post(delegate(StaQueue.Ticket t)
            {
                string message;
                try
                {
                    ClipboardFiles.Set(paths, cut, t);
                    message = CommandRules.ClipboardResult(cut, paths.Count);
                }
                catch (ClipboardBusyException) { message = CommandRules.TextClipboardBusy; }
                catch (Exception ex) { message = ClipboardFailed(ex, CommandRules.TextClipboardWriteFailed); }
                if (!t.Complete()) return;   // o tempo esgotou e a mensagem já foi dada
                Post(f, delegate
                {
                    _pending--;
                    Say(f, message);
                });
            }, delegate
            {
                Post(f, delegate
                {
                    _pending--;
                    Say(f, CommandRules.TextClipboardTimeout);
                });
            });
        }

        // Ctrl+V: copia, ou move se a área diz recortar, para a pasta do painel ativo. Depois de colar um recorte, a área é
        // esvaziada (se ninguém gravou nela no meio do caminho). A trava "paste" vale até a limpeza terminar, e o mesmo
        // recorte não é colado duas vezes.
        public static void Paste(MainForm f)
        {
            PasteInto(f, null);
        }

        // Colar pelo menu de botão direito de uma pasta: dentro dela. dir null = a pasta do painel ativo.
        public static void PasteInto(MainForm f, string dir)
        {
            if (RenameInProgress(f)) return;
            if (Checking.Contains("paste")) return;   // Ctrl+V repetido enquanto o colar anterior não terminou
            Pane p = f.Active;
            if (dir == null && RefusedInResults(f, p)) return;   // os resultados da busca não são uma pasta
            if (dir == null) dir = p.CurrentPath;
            string why = CommandRules.CheckPaste(dir, p.Navigating);
            if (why != null) { Say(f, why); return; }
            ILocation loc = DeviceRules.LocationOf(dir);
            _pending++;
            Checking.Add("paste");
            Clip.Post(delegate(StaQueue.Ticket t)
            {
                IList<string> paths = null;
                bool cut = false;
                string error = null;
                uint seq = 0;
                try
                {
                    if (!ClipboardFiles.TryGet(out paths, out cut, out seq)) error = CommandRules.TextNothingToPaste;
                }
                catch (ClipboardBusyException) { error = CommandRules.TextClipboardBusy; }
                catch (Exception ex) { error = ClipboardFailed(ex, CommandRules.TextClipboardReadFailed); }
                if (!t.Complete()) return;
                Post(f, delegate { Pasted(f, loc, dir, paths, cut, seq, error); });
            }, delegate
            {
                Post(f, delegate { EndPaste(f, CommandRules.TextClipboardTimeout); });
            });
        }

        // Thread da interface, com a trava "paste" e o _pending do colar ainda tomados.
        static void Pasted(MainForm f, ILocation loc, string dir, IList<string> paths, bool cut, uint seq, string error)
        {
            if (error == null && CommandRules.CutAlreadyPasted(cut, seq, _lastPastedCut)) error = CommandRules.TextNothingToPaste;
            if (error != null) { EndPaste(f, error); return; }
            if (cut && !CommandRules.PasteEmptiesClipboard(true, paths, dir))
            {
                EndPaste(f, null);   // recorte na pasta onde já está: nada a mover, a área fica como estava
                return;
            }
            string refused = DeviceRules.CheckTransfer(cut, paths[0], dir);
            if (refused != null) { EndPaste(f, refused); return; }
            var spec = new JobSpec
            {
                Kind = cut ? JobKind.Move : JobKind.Copy, Source = DeviceRules.LocationOf(paths[0]), Dest = loc, SourcePaths = new List<string>(paths),
                DestDir = dir, Policy = _conflictDefault, Verify = _verifyDefault
            };
            Launch(f, "paste-dest", spec, false, delegate(bool started)
            {
                // sem trabalho, o recorte continua na área para colar de novo
                if (CommandRules.PasteClearsClipboard(started, cut))
                {
                    _lastPastedCut = seq;
                    ClearClipboard(f, seq);
                }
                else EndPaste(f, null);
            });
        }

        static void EndPaste(MainForm f, string message)
        {
            _pending--;
            Checking.Remove("paste");
            if (message != null) Say(f, message);
        }

        // Termina o colar de um recorte (solta a trava quando a limpeza volta ou desiste).
        static void ClearClipboard(MainForm f, uint seq)
        {
            Clip.Post(delegate(StaQueue.Ticket t)
            {
                try { ClipboardFiles.ClearIf(seq); }
                catch (ClipboardBusyException) { }   // presa por outro programa: o recorte fica lá, mas _lastPastedCut o barra
                catch (Exception ex) { Log.Error("Área de transferência", ex); }
                if (t.Complete()) Post(f, delegate { EndPaste(f, null); });
            }, delegate
            {
                Post(f, delegate { EndPaste(f, null); });
            });
        }

        // O detalhe do sistema (pode vir em outra língua) vai para o registro; a tela mostra o texto do programa.
        static string ClipboardFailed(Exception ex, string text)
        {
            Log.Error("Área de transferência", ex);
            return text;
        }

        static int _drops;

        // Soltar arquivos num painel (vindos dele mesmo, do outro ou de outro programa). move já vem decidido pelas teclas
        // e pelas raízes. Mover para a pasta onde os itens já estão não faz nada.
        public static void Drop(MainForm f, Pane target, string targetDir, IList<string> paths, bool move)
        {
            if (paths == null || paths.Count == 0 || string.IsNullOrEmpty(targetDir)) return;
            if (RenameInProgress(f)) return;
            if (CommandRules.DropIsNoOp(move, paths, targetDir)) return;
            string repeated = RepeatedDropName(paths);
            if (repeated != null) { Say(f, SearchRules.TextSameNames(repeated)); return; }
            string refused = DeviceRules.CheckTransfer(move, paths[0], targetDir);
            if (refused != null) { Say(f, refused); return; }
            var spec = new JobSpec
            {
                Kind = move ? JobKind.Move : JobKind.Copy, Source = DeviceRules.LocationOf(paths[0]), Dest = DeviceRules.LocationOf(targetDir),
                SourcePaths = new List<string>(paths), DestDir = targetDir, Policy = _conflictDefault, Verify = _verifyDefault
            };
            // cada soltura tem o seu nome: uma segunda não espera nem some por causa da primeira
            Launch(f, "drop" + (++_drops), spec, false, null);
        }


        // Enfileira a especificação como veio. Cada vez que o trabalho termina (de novo, depois de conflitos resolvidos),
        // o diário vai para o desfazer e o fim para o registro, na ordem dos fins.
        public static Job Start(MainForm f, JobSpec spec)
        {
            return Start(f, spec, false);
        }

        // followUp: o trabalho de volta de um desfazer (vem da thread do desfazer). Ele segura o desfazer até o fim ser
        // tratado, e o diário dele não entra na pilha: desfazer de novo não refaz o mover. Os outros seguram o desfazer
        // só se forem instantâneos; quem diz é IsInstant, fora da thread da interface (pergunta o volume de cada origem).
        static Job Start(MainForm f, JobSpec spec, bool followUp)
        {
            if (f.ClosingForCopies)
            {
                Say(f, MainForm.TextClosing);
                return null;
            }
            UiTrace.Begin("Start");
            try { return StartNow(f, spec, followUp); }
            finally { UiTrace.End(); }   // a medição fecha mesmo se algo lançar
        }

        static Job StartNow(MainForm f, JobSpec spec, bool followUp)
        {
            UiTrace.Begin("Enqueue");
            Job job;
            try { job = CopyQueue.Instance.Enqueue(spec); }
            finally { UiTrace.End(); }
            Interlocked.Increment(ref Started);
            UiTrace.Begin("Ops.Track");
            try { Ops.Track(job); }
            finally { UiTrace.End(); }
            LastJob = job;
            if (!followUp)
                Starter.Shared.Run(delegate
                {
                    bool instant;
                    try { instant = InstantOps.IsInstant(spec); }
                    catch (Exception) { return; }   // sem resposta: continua segurando até o fim
                    if (!instant) Ops.Background(job);
                });
            JobEnd.Watch(job, delegate(Job j)
            {
                // na thread do trabalho (ou na da interface, se terminou antes de escutar); o resto toca o disco
                Ends.Post(delegate { Ended(f, j, followUp); });
            });
            return job;
        }

        // Em Ends, fora da thread da interface.
        static void Ended(MainForm f, Job j, bool followUp)
        {
            try
            {
                if (!followUp) UndoStack.Instance.Push(j.Journal);
                Log.JobDone(j);
            }
            finally { Ops.Settled(j); }
            // um painel com resultados de busca não se relê sozinho: o que a operação tirou do lugar sai da lista
            Post(f, delegate
            {
                if (f.IsDisposed) return;
                foreach (Pane pane in f.AllPanes()) pane.SearchPrune();   // as abas de trás também
            });
            if (followUp) return;
            ExtractCancelled(f, j);
            bool instant;
            try { instant = InstantOps.IsInstant(j.Spec); }
            catch (Exception) { instant = false; }
            if (!instant) return;
            JobProgress p = j.Snapshot();
            bool cancelled = p.State == JobState.Cancelled;
            Say(f, CommandRules.InstantResult(j.Spec.Kind, cancelled, j.Spec.SourcePaths.Count, p.Conflicts, p.Errors));
            if (cancelled || p.Conflicts > 0 || p.Errors > 0) return;   // fica na fila para ver ou decidir
            lock (DismissSync) ToDismiss.Add(j);
            TryDismiss();
        }

        // A fila só solta o trabalho depois que Run() volta; até lá, tenta de novo a cada mudança da fila.
        static void TryDismiss()
        {
            List<Job> jobs;
            lock (DismissSync)
            {
                if (ToDismiss.Count == 0) return;
                jobs = new List<Job>(ToDismiss);
            }
            foreach (Job j in jobs) CopyQueue.Instance.Dismiss(j);
            IList<Job> left = CopyQueue.Instance.Jobs;
            lock (DismissSync)
                foreach (Job j in jobs)
                    if (!left.Contains(j)) ToDismiss.Remove(j);
        }

        // Thread da fila: volta logo e nunca espera a fila.
        static void OnQueueChanged()
        {
            TryDismiss();
        }

        // ------------------------------------------------------------ fechar

        // O que ainda mexe no disco e o que ficou por decidir, para a janela fechar. De qualquer thread, sem esperar
        // nada: só cadeados curtos. Os pedidos à Lixeira e à área de transferência a caminho não contam (não mudam
        // arquivos; o comando que viria depois deles é recusado com a janela fechando).
        // A janela esperando para fechar: nada novo começa, nem um diálogo que levaria a algo novo.
        internal static bool RefusedWhileClosing(MainForm f)
        {
            if (f == null || !f.ClosingForCopies) return false;
            Say(f, MainForm.TextClosing);
            return true;
        }

        internal static bool Closing { get { MainForm f = _form; return f != null && f.ClosingForCopies; } }

        internal static CloseState CloseInventory()
        {
            List<RunningOp> quick;
            lock (Quick) quick = new List<RunningOp>(Quick);
            quick.AddRange(ElevatedRetry.RunningOps());
            return CloseRules.Inventory(CopyQueue.Instance, _undoRunning ? (_undoTitle ?? "") : null, quick, Ends.Pending,
                UndoStack.Instance.Settling);
        }

        // ------------------------------------------------------------ repetir como administrador

        // Quem inicia a cópia elevada. O condutor de teste troca por um que recusa, ou que roda sem elevar.
        internal static ElevatedRetry.Launcher ElevatedLauncher = ElevatedRetry.LaunchElevated;

        // Os erros de acesso negado do trabalho, refeitos por uma cópia elevada deste executável. Volta na hora: null
        // quando começou, ou o motivo de não começar. done recebe, na thread da interface, o que dizer ao dono; a mensagem
        // também vai para a linha de estado, porque a janela de detalhes pode já ter fechado.
        internal static string RetryAsAdmin(Job job, Action<string> done)
        {
            MainForm f = _form;
            if (f == null || Closing) return MainForm.TextClosing;
            if (!ElevatedRetry.TryBegin(job)) return ElevatedRetry.TextBusy;
            string exe = Application.ExecutablePath;
            ElevatedRetry.Launcher launch = ElevatedLauncher;
            _pending++;
            Starter.Shared.Run(delegate
            {
                string said = ElevatedRetry.Run(job, exe, Path.GetTempPath(), launch);
                Post(f, delegate
                {
                    _pending--;
                    Say(f, said);
                    if (done != null) done(said);
                });
            });
            return null;
        }

        // ------------------------------------------------------------ ZIP

        // "Compactar para arquivo ZIP": a seleção do painel ativo vira um ZIP na mesma pasta ("nome (2).zip" se o nome já
        // existe; consultar isso toca o disco). O trabalho vai para a fila como os outros.
        public static void Compress(MainForm f)
        {
            if (RenameInProgress(f) || RefusedWhileClosing(f)) return;
            if (Checking.Contains("zip")) return;   // o mesmo comando ainda consulta a pasta
            Pane p = f.Active;
            if (RefusedInResults(f, p)) return;
            IList<Item> sel = p.Selection;
            string why = CommandRules.CheckSelection(p.CurrentPath, sel.Count);
            if (why == null && DevicePath.Is(p.CurrentPath)) why = ZipRules.TextNotOnDevice;
            if (why != null) { Say(f, why); return; }
            string folder = p.CurrentPath;
            ILocation loc = p.Provider;
            List<string> paths = Paths(sel);
            string wanted = ZipRules.ArchiveName(sel[0].Name ?? PathUtil.Name(sel[0].Path), sel[0].IsDir, sel.Count, folder);
            _pending++;
            Checking.Add("zip");
            Starter.Shared.Run(delegate
            {
                string name = wanted, error = null;
                try { name = PathUtil.KeepBothName(wanted, delegate(string n) { return loc.Stat(PathUtil.Combine(folder, n)) != null; }); }
                catch (Exception ex) { error = ZipRules.TextCannotCheckFolder + ex.Message; }
                Post(f, delegate
                {
                    _pending--;
                    Checking.Remove("zip");
                    if (error != null) { Say(f, error); return; }
                    Start(f, new JobSpec
                    {
                        Kind = JobKind.Copy, Source = loc, Dest = loc, SourcePaths = paths, DestDir = folder,
                        ZipName = name, Verb = ZipRules.VerbCompress
                    });
                });
            });
        }

        static int _unzips;

        // "Extrair aqui" e "Extrair para pasta": cada .zip selecionado é aberto e conferido fora da thread da interface
        // (ZipLocation.Open recusa o que não é seguro extrair) e vira uma cópia de dentro dele para a pasta aberta, ou
        // para uma pasta com o nome dele. Os conflitos seguem a regra das cópias.
        public static void Extract(MainForm f, bool toFolder)
        {
            if (RenameInProgress(f) || RefusedWhileClosing(f)) return;
            if (Checking.Contains("unzip")) return;   // o mesmo comando ainda abre os ZIPs
            Pane p = f.Active;
            if (RefusedInResults(f, p)) return;
            IList<Item> sel = p.Selection;
            string why = CommandRules.CheckSelection(p.CurrentPath, sel.Count);
            if (why == null && DevicePath.Is(p.CurrentPath)) why = ZipRules.TextNotOnDevice;
            if (why == null && !ZipRules.IsZipSelection(sel)) why = ZipRules.TextPickZip;
            if (why != null) { Say(f, why); return; }
            string folder = p.CurrentPath;
            ILocation loc = p.Provider;
            List<string> zips = Paths(sel);
            _pending++;
            Checking.Add("unzip");
            Starter.Shared.Run(delegate
            {
                var opened = new List<ZipLocation>();
                var refused = new List<string>();
                foreach (string zip in zips)
                {
                    string said = null;
                    try
                    {
                        ZipLocation z = ZipLocation.Open(zip);
                        if (z.TopLevel.Count == 0) said = ZipRules.TextEmpty;
                        else opened.Add(z);
                    }
                    catch (ZipRefusedException ex) { said = ex.Message; }
                    catch (Exception ex)
                    {
                        Log.Error("ZIP", ex);
                        said = ZipRules.TextCannotOpen + ex.Message;
                    }
                    if (said != null) refused.Add(zips.Count > 1 ? PathUtil.Name(zip) + ": " + said : said);
                }
                Post(f, delegate
                {
                    _pending--;
                    Checking.Remove("unzip");
                    foreach (ZipLocation z in opened)
                    {
                        string name = PathUtil.Name(z.ZipPath);
                        var spec = new JobSpec
                        {
                            Kind = JobKind.Copy, Source = z, Dest = loc, SourcePaths = z.TopLevel,
                            DestDir = toFolder ? PathUtil.Combine(folder, ZipRules.FolderName(name)) : folder,
                            Policy = _conflictDefault, Verify = _verifyDefault, Label = name, Verb = ZipRules.VerbExtract
                        };
                        Launch(f, "unzip" + (++_unzips), spec, false, null);
                    }
                    // depois dos trabalhos: as recusas, todas, são o que fica na linha de estado
                    if (refused.Count > 0) Say(f, ZipRules.JoinRefusals(refused));
                });
            });
        }

        // Em Ends, fora da thread da interface. Uma extração cancelada com algo já no disco: o dono escolhe se fica.
        // "Remover" é o desfazer do diário dela (o que entrou sai; o que foi substituído volta), e só vale enquanto ele
        // é o do topo da pilha.
        static void ExtractCancelled(MainForm f, Job j)
        {
            if (!(j.Spec.Source is ZipLocation) || j.Snapshot().State != JobState.Cancelled) return;
            int files, dirs;
            ZipRules.CountExtracted(j.Journal.CopyAfterPasses(), out files, out dirs);   // espera a passada parar de escrever
            if (files + dirs == 0) return;
            Post(f, delegate
            {
                if (f.IsDisposed || f.ClosingForCopies) return;
                if (!Dialogs.Confirm(f, ZipRules.TextExtractCancelledTitle, ZipRules.KeepQuestion(files, dirs), ZipRules.TextRemove, ZipRules.TextKeep)) return;
                if (!ReferenceEquals(UndoStack.Instance.Peek(), j.Journal)) { Say(f, ZipRules.TextRemoveLater); return; }
                Undo(f);
            });
        }

        // ------------------------------------------------------------ excluir

        public static void Delete(MainForm f, bool permanent)
        {
            if (RenameInProgress(f) || RefusedWhileClosing(f)) return;
            if (Checking.Contains("delete")) return;   // Del repetido enquanto a consulta à Lixeira não voltou
            Pane p = f.Active;
            IList<Item> sel = p.Selection;
            string why = CommandRules.CheckSelection(p.CurrentPath, sel.Count);
            if (why == null) why = DeviceRules.CheckDelete(p.CurrentPath);
            if (why != null) { Say(f, why); return; }
            List<string> paths = Paths(sel);
            var names = new List<string>();
            foreach (Item it in sel) names.Add(it.Name ?? PathUtil.Name(it.Path));
            ILocation loc = p.Provider;
            Action permanently = delegate
            {
                if (RefusedWhileClosing(f) || !Dialogs.Confirm(f, TextNoBinTitle, CommandRules.DeleteConfirmText(names), "Excluir")) return;
                Start(f, new JobSpec { Kind = JobKind.Delete, Source = loc, SourcePaths = paths, Permanent = true });
            };
            if (permanent) { permanently(); return; }
            _pending++;
            Checking.Add("delete");
            Starter.Shared.Run(delegate
            {
                bool can = false;
                try { can = loc.CanRecycle(paths[0]); }
                catch (Exception) { }
                Post(f, delegate
                {
                    _pending--;
                    Checking.Remove("delete");
                    // sem Lixeira: pergunta como na exclusão definitiva
                    if (!can) { permanently(); return; }
                    Start(f, new JobSpec { Kind = JobKind.Delete, Source = loc, SourcePaths = paths, Permanent = false });
                });
            });
        }

        // ------------------------------------------------------------ desfazer

        public static void Undo(MainForm f)
        {
            if (RenameInProgress(f)) return;
            if (f.ClosingForCopies) { Say(f, MainForm.TextClosing); return; }
            string blocked = CommandRules.UndoBlocked(_undoing, Ops.HoldsUndo, Checking.Count > 0);
            if (blocked != null) { Say(f, blocked); return; }
            _undoing = true;
            _pending++;
            RunUndo(f, false);
        }

        static void RunUndo(MainForm f, bool allowPermanent)
        {
            Journal top = UndoStack.Instance.Peek();
            _undoTitle = top != null ? top.Title : "";
            _undoRunning = true;
            Starter.Deep.Run(delegate   // pode apagar de vez uma pasta funda: thread com a pilha de Tuning
            {
                UndoResult r;
                try { r = UndoStack.Instance.UndoLast(delegate(JobSpec spec) { return Start(f, spec, true); }, allowPermanent); }
                catch (Exception ex)
                {
                    Log.Error("Desfazer", ex);
                    r = new UndoResult { Message = "Não foi possível desfazer: " + ex.Message };
                }
                finally { _undoRunning = false; }
                Post(f, delegate
                {
                    string message = r.Message;
                    if (r.NeedsPermanentConfirm && !allowPermanent)
                    {
                        // fechando: nada novo é apagado; o diário continua na pilha
                        if (!f.ClosingForCopies && Dialogs.Confirm(f, "Desfazer", TextUndoNoBin, "Apagar")) { RunUndo(f, true); return; }
                        message = TextUndoDeclined;
                    }
                    _undoing = false;
                    _pending--;
                    // com FollowUp, o trabalho de volta já está na fila e o resultado chega por Settled
                    Say(f, message);
                });
            });
        }

        static void OnUndoSettled(UndoResult r)
        {
            MainForm f = _form;
            if (f != null && r != null) Say(f, r.Message);
        }

        // ------------------------------------------------------------ renomear e nova pasta

        // F2: com um item, edita o nome na própria linha; com vários selecionados, abre o diálogo de renomear em lote.
        public static void Rename(MainForm f)
        {
            if (RenameInProgress(f) || RefusedWhileClosing(f)) return;
            Pane p = f.Active;
            if (p.CurrentPath.Length == 0) { Say(f, CommandRules.TextNotInComputer); return; }
            if (RefusedInResults(f, p)) return;
            IList<Item> sel = p.Selection;
            if (sel.Count > 1) { RenameMany(f, p, sel); return; }
            Item it = p.List.FocusedItemOrNull;
            if (it == null) { Say(f, CommandRules.TextPickItems); return; }
            EditName(f, p, it.Path);
        }

        static void EditName(MainForm f, Pane p, string path)
        {
            bool open = p.BeginRename(path, delegate(string newName)
            {
                RenameTo(f, p, path, newName, delegate(string error)
                {
                    if (error != null) p.RenameFailed();
                    else p.EndRename();
                });
            });
            if (!open) Say(f, TextNotShown);
        }

        // done recebe null quando deu certo, ou a mensagem (já mostrada na barra de estado).
        internal static void RenameTo(MainForm f, Pane p, string path, string newName, Action<string> done)
        {
            if (f.ClosingForCopies)
            {
                Say(f, MainForm.TextClosing);
                if (done != null) done(MainForm.TextClosing);
                return;
            }
            _pending++;
            ILocation loc = p.Provider;
            string folder = p.CurrentPath;
            var op = new object();
            Ops.Begin(op);
            RunningOp quick = CloseRules.RenameOp(newName);
            lock (Quick) Quick.Add(quick);
            Starter.Shared.Run(delegate
            {
                string error = null, target = null;
                try
                {
                    Journal j = InstantOps.Rename(loc, path, newName);
                    target = j.Entries[0].Path;
                    Ends.Post(delegate
                    {
                        try { UndoStack.Instance.Push(j); }
                        finally { Ops.End(op); }
                    });
                }
                catch (ArgumentException ex) { error = ex.Message; }
                catch (IOException ex) { error = ex.Message; }
                catch (UnauthorizedAccessException ex) { error = ex.Message; }
                catch (Exception ex)
                {
                    Log.Error("Renomear", ex);
                    error = "Não foi possível renomear: " + ex.Message;
                }
                finally { lock (Quick) Quick.Remove(quick); }
                if (error != null) Ops.End(op);
                Post(f, delegate
                {
                    _pending--;
                    if (error != null) Say(f, error);
                    if (done != null) done(error);
                    if (error == null && SameFolder(p.CurrentPath, folder)) p.ReloadSelect(target, null);
                });
            });
        }

        // Renomear em lote: o diálogo devolve os pares e eles são aplicados de uma vez, fora da thread da interface, com
        // um diário só (um Ctrl+Z volta tudo). Se parar no meio, o que já foi feito volta e a linha de estado explica.
        static void RenameMany(MainForm f, Pane p, IList<Item> sel)
        {
            string folder = p.CurrentPath;
            foreach (Item it in sel)
                if (!SameFolder(PathUtil.Parent(it.Path), folder)) { Say(f, BatchRename.TextNeedFolder); return; }
            var others = new List<string>(p.List.Model.Count);
            for (int i = 0; i < p.List.Model.Count; i++) others.Add(p.List.Model[i].Name);
            List<KeyValuePair<string, string>> pairs = Dialogs.BatchRename(f, sel, others);
            if (!p.List.Focused) p.List.Focus();
            if (pairs == null || pairs.Count == 0) return;
            RenamePairs(f, p, folder, pairs, null);
        }

        // done recebe null quando deu certo, ou a mensagem (já mostrada na barra de estado).
        internal static void RenamePairs(MainForm f, Pane p, string folder, List<KeyValuePair<string, string>> pairs, Action<string> done)
        {
            if (f.ClosingForCopies)
            {
                Say(f, MainForm.TextClosing);
                if (done != null) done(MainForm.TextClosing);
                return;
            }
            _pending++;
            ILocation loc = p.Provider;
            var op = new object();
            Ops.Begin(op);
            RunningOp quick = CloseRules.RenameOp(Format.Count(pairs.Count) + " itens");
            lock (Quick) Quick.Add(quick);
            Starter.Shared.Run(delegate
            {
                string error = null;
                Journal journal = null;
                try { journal = BatchRename.Apply(loc, folder, pairs); }
                catch (BatchRenameException ex)
                {
                    error = ex.Message;
                    journal = ex.Left;   // o que não voltou ao nome anterior: o desfazer tenta depois
                }
                catch (ArgumentException ex) { error = ex.Message; }
                catch (IOException ex) { error = ex.Message; }
                catch (UnauthorizedAccessException ex) { error = ex.Message; }
                catch (Exception ex)
                {
                    Log.Error("Renomear em lote", ex);
                    error = "Não foi possível renomear: " + ex.Message;
                }
                finally { lock (Quick) Quick.Remove(quick); }
                if (journal != null && journal.Count > 0)
                    Ends.Post(delegate
                    {
                        try { UndoStack.Instance.Push(journal); }
                        finally { Ops.End(op); }
                    });
                else Ops.End(op);
                Post(f, delegate
                {
                    _pending--;
                    Say(f, error ?? BatchRename.DoneText(pairs.Count));
                    if (done != null) done(error);
                    if (!SameFolder(p.CurrentPath, folder)) return;
                    // os renomeados continuam selecionados, agora pelo nome novo
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (error == null)
                        foreach (KeyValuePair<string, string> pair in pairs) names.Add(pair.Value);
                    p.ReloadSelect(null, error != null ? null : (Action)delegate { p.List.SelectNames(names); });
                });
            });
        }

        public static void NewFolder(MainForm f)
        {
            if (RenameInProgress(f) || RefusedWhileClosing(f)) return;
            Pane p = f.Active;
            if (RefusedInResults(f, p)) return;
            string why = CommandRules.CheckNewFolder(p.CurrentPath);
            if (why == null) why = DeviceRules.CheckNewFolder(p.CurrentPath);
            if (why != null) { Say(f, why); return; }
            CreateFolder(f, p, "Nova pasta", true, null);
        }

        // edit: entra na edição do nome da pasta criada. done recebe o caminho criado, ou null (a mensagem já foi mostrada).
        internal static void CreateFolder(MainForm f, Pane p, string name, bool edit, Action<string> done)
        {
            if (f.ClosingForCopies)
            {
                Say(f, MainForm.TextClosing);
                if (done != null) done(null);
                return;
            }
            _pending++;
            ILocation loc = p.Provider;
            string folder = p.CurrentPath;
            var op = new object();
            Ops.Begin(op);
            RunningOp quick = CloseRules.NewFolderOp(folder);
            lock (Quick) Quick.Add(quick);
            Starter.Shared.Run(delegate
            {
                string error = null, created = null;
                try
                {
                    Journal j = InstantOps.NewFolder(loc, folder, name);
                    created = j.Entries[0].Path;
                    Ends.Post(delegate
                    {
                        try { UndoStack.Instance.Push(j); }
                        finally { Ops.End(op); }
                    });
                }
                catch (ArgumentException ex) { error = ex.Message; }
                catch (Exception ex)
                {
                    Log.Error("Nova pasta", ex);
                    error = "Não foi possível criar a pasta: " + ex.Message;
                }
                finally { lock (Quick) Quick.Remove(quick); }
                if (error != null) Ops.End(op);
                Post(f, delegate
                {
                    _pending--;
                    if (error != null) Say(f, error);
                    if (done != null) done(created);
                    if (created == null || !SameFolder(p.CurrentPath, folder)) return;
                    p.ReloadSelect(created, edit ? (Action)delegate { EditName(f, p, created); } : null);
                });
            });
        }

        // ------------------------------------------------------------ abrir e propriedades

        // Pasta (ou link de sistema para pasta) navega; atalho para pasta navega para o alvo; o resto abre com o programa
        // padrão do Windows, fora da thread da interface.
        public static void Open(MainForm f, Item item)
        {
            if (item == null) return;
            Pane p = f.Active;
            if (p.CurrentPath.Length == 0 || item.IsDir) { p.Navigate(item.Path); return; }
            if (RefusedWhileClosing(f)) return;   // o programa do arquivo abriria com a janela saindo
            string refused = DeviceRules.CheckOpenFile(item.Path);
            if (refused != null) { Say(f, refused); return; }
            string path = item.Path, name = item.Name ?? PathUtil.Name(item.Path);
            if (CommandRules.TooLongToOpen(path)) { Say(f, CommandRules.TextTooLong(name)); return; }
            ILocation loc = p.Provider;
            OnSta(delegate
            {
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string target = ShellOpen.LinkTarget(path);
                    Item st = null;
                    if (target != null)
                        try { st = loc.Stat(target); }
                        catch (Exception) { }
                    if (st != null && st.IsDir)
                    {
                        Post(f, delegate { p.Navigate(target); });
                        return;
                    }
                }
                try { ShellOpen.Open(path); }
                catch (Exception ex) { Say(f, CommandRules.OpenFailed(name, ex.Message)); }
            });
        }

        // Alt+Enter: a janela de propriedades do Windows para o item em foco. A thread STA que a pede fica tratando as
        // mensagens da janela enquanto ela estiver aberta, se o shell a criou nela.
        public static void Properties(MainForm f)
        {
            if (RefusedWhileClosing(f)) return;
            Pane p = f.Active;
            Item it = p.List.FocusedItemOrNull;
            if (it == null) { Say(f, CommandRules.TextPickItems); return; }
            string path = it.Path, name = it.Name ?? PathUtil.Name(it.Path);
            string refused = DeviceRules.CheckProperties(path);
            if (refused != null) { Say(f, refused); return; }
            if (CommandRules.TooLongToOpen(path)) { Say(f, CommandRules.TextTooLong(name)); return; }
            OnSta(delegate
            {
                try
                {
                    int own = ShellOpen.Properties(path);
                    LastShellInfo = own > 0 ? "janela na thread do comando (" + own + "), mensagens tratadas até fechar"
                        : "janela aberta pelo shell em outra thread";
                }
                catch (Exception ex)
                {
                    LastShellInfo = "falhou";
                    Say(f, CommandRules.PropertiesFailed(name, ex.Message));
                }
            });
        }

        // Adianta a carga das extensões do menu do Windows (ver ShellMenu.Warm), com um item qualquer do disco.
        internal static void WarmShellMenu(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            OnSta(delegate { ShellMenu.Warm(path); });
        }

        // O shell espera uma thread STA. Uma por pedido (a janela de propriedades trata mensagens até fechar), iniciada
        // pela thread do lançador: criar thread pode demorar segundos com uma movida grande, e a interface não espera.
        static void OnSta(Action a)
        {
            var t = new Thread(delegate()
            {
                try { a(); }
                catch (Exception ex) { Log.Error("Shell", ex); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Name = "pg-shell";
            Starter.Serial.Run(delegate { t.Start(); });
        }

        // ------------------------------------------------------------ favoritos

        // A lista em memória (lida uma vez ao abrir), na ordem em que foram acrescentados.
        public static event Action FavoritesChanged;   // na thread da interface, depois de adicionar ou remover

        public static IList<string> Favorites { get { return _favorites.AsReadOnly(); } }

        // Ctrl+D: a pasta do painel ativo vai para o fim dos favoritos. Este Computador aparece com ela depois de relido.
        public static void AddFavorite(MainForm f)
        {
            Pane p = f.Active;
            string message;
            if (!FavoritesKnown(f)) return;
            List<string> next = FavoriteRules.Add(_favorites, p.CurrentPath, p.Navigating, out message);
            if (next != null) SaveFavorites(next);
            Say(f, message);
        }

        public static void RemoveFavorite(MainForm f, string path)
        {
            string message;
            if (!FavoritesKnown(f)) return;
            List<string> next = FavoriteRules.Remove(_favorites, path, out message);
            if (next == null) return;
            SaveFavorites(next);
            Say(f, message);
        }

        // Se as configurações não abriram quando a janela foi criada, a lista em memória partiu do vazio: gravá-la apagaria
        // os favoritos salvos. Lê de novo agora; se ainda não abrir, não muda nada e avisa.
        static bool FavoritesKnown(MainForm f)
        {
            if (!_favoritesUnread) return true;
            if (!Settings.Recover())
            {
                Say(f, FavoriteRules.TextUnread);
                return false;
            }
            _favorites = FavoriteRules.Clean(Settings.GetList("favorites"));
            _favoritesUnread = false;
            return true;
        }

        static void SaveFavorites(List<string> list)
        {
            _favorites = list;
            SettingsWriter.SetList("favorites", list);
            Action changed = FavoritesChanged;
            if (changed != null) changed();
        }

        // ------------------------------------------------------------ busca

        // Ctrl+F e o menu Mais: abre a caixa da busca do painel ativo.
        public static void Search(MainForm f)
        {
            if (RenameInProgress(f)) return;
            f.Active.BeginSearch();
        }

        // Ctrl+Enter e o menu Mais, nos resultados da busca: vai para a pasta do item, com ele selecionado.
        public static void ShowInFolder(MainForm f)
        {
            if (RenameInProgress(f)) return;
            Pane p = f.Active;
            if (!p.InSearch) { Say(f, SearchRules.TextPickOne); return; }
            p.ShowInFolder();
        }

        // O que precisa de uma pasta só (colar, nova pasta, renomear, compactar) não vale na lista de resultados.
        static bool RefusedInResults(MainForm f, Pane p)
        {
            if (!p.InSearch) return false;
            Say(f, SearchRules.TextNotInResults);
            return true;
        }

        // Copiar ou mover resultados de pastas diferentes com o mesmo nome para uma pasta só: recusado, com o nome.
        static string SameNamesInResults(Pane src, IList<Item> sel)
        {
            if (!src.InSearch) return null;
            string name = SearchRules.RepeatedName(sel);
            return name == null ? null : SearchRules.TextSameNames(name);
        }

        // O mesmo para o que é solto num painel (arrastado dos resultados, ou de outro programa).
        static string RepeatedDropName(IList<string> paths)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                string name = PathUtil.Name(path ?? "");
                if (!string.IsNullOrEmpty(name) && !seen.Add(name)) return name;
            }
            return null;
        }

        // ------------------------------------------------------------ apoio

        static List<string> Paths(IList<Item> items)
        {
            var list = new List<string>(items.Count);
            foreach (Item it in items) list.Add(it.Path);
            return list;
        }

#if DEV
        internal static List<string> PathsForTest(IList<Item> items) { return Paths(items); }
#endif

        static bool SameFolder(string a, string b)
        {
            return string.Equals((a ?? "").TrimEnd('\\'), (b ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // De qualquer thread. Fora da thread da interface só posta: não pergunta nada à janela, que pode estar fechando.
        static void Say(MainForm f, string message)
        {
            if (Thread.CurrentThread.ManagedThreadId != _uiThread) { Post(f, delegate { Say(f, message); }); return; }
            if (f.IsDisposed || !f.IsHandleCreated) return;
            LastMessage = message;
            f.Status(message);
        }

        static void Post(Control c, Action a)
        {
            try { c.BeginInvoke(a); }
            catch (InvalidOperationException) { }   // a janela fechou no meio do caminho
        }
    }
}
