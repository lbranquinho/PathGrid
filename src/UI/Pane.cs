using PathGrid.Core;
using PathGrid.Shell;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace PathGrid.UI
{
    // Um dos dois painéis: barra de endereço, lista de arquivos, caixa de filtro e linha de estado. Navega com histórico,
    // mostra "Este Computador" (CurrentPath == "") e se atualiza sozinho quando a pasta muda no disco.
    // A thread da interface só desenha: listar, Stat, espaço livre, unidades, USB e o vigia da pasta rodam em threads de
    // trabalho. Cada carga tem um número (_gen); o que volta de uma carga que já não é a atual é descartado.
    public sealed class Pane : Panel, IThemed
    {
        public event Action Activated;   // ganhou o foco
        public event Action Loaded;      // terminou de listar (na thread da interface, depois do último redesenho)
        public event Action FolderChanged;   // começou a ir para outra pasta (não uma recarga da mesma)


        readonly AddressBar _address;
        readonly FileList _list;
        readonly FilterBar _filter;
        readonly PaneStatus _status;
        readonly Timer _statusTimer = new Timer { Interval = Tuning.StatusDelayMs };
        readonly Timer _refreshTimer = new Timer();

        string _path = "";
        int _gen;
        CancellationTokenSource _cts;
        bool _loading, _refreshing, _highlighted;
        long _free = -1;
        Dictionary<Item, RootEntry> _roots;      // null fora de "Este Computador"
        NavHistory _hist = new NavHistory(Tuning.HistoryMax);   // trocado só por Open, antes da primeira carga
        string _pendingSelect;                   // o que a carga em andamento vai selecionar ao terminar
        Action _afterLoad;                       // ReloadSelect: roda quando a carga em andamento terminar

        // edição do nome no lugar
        NameEditor _editor;
        string _editPath, _editName;             // _editPath null: sem edição
        Action<string> _editCommit;
        bool _editBusy;                          // o nome novo foi entregue e a resposta ainda não chegou

        // atualização automática
        Watch _watch;
        string _watchPath;
        int _fsSignal;
        bool _refreshPending;
        int _lastLoadMs;
        int _deliverMs;                          // o que a interface gastou para mostrar a carga atual

        // selo USB
        string _usbRoot;
        int _usbGen;

#if DEV
        public bool MeasureM5;     // a próxima navegação mede a meta M5
        Stopwatch _clock;          // só enquanto mede
        long _firstPaintMs = -1;
#endif

        public Pane()
        {
            BackColor = Theme.P.Address;
            DoubleBuffered = true;
            Padding = new Padding(0, Theme.S(2), 0, 0);   // a linha do painel ativo

            _list = new FileList { Dock = DockStyle.Fill };
            _address = new AddressBar { Dock = DockStyle.Top };
            _filter = new FilterBar { Dock = DockStyle.Bottom, Visible = false };
            _searchBar = new SearchBar { Dock = DockStyle.Top, Visible = false };
            _status = new PaneStatus { Dock = DockStyle.Bottom };
            // ordem importa no encaixe: o que preenche o meio entra primeiro; o último fica mais na borda
            Controls.Add(_list);
            Controls.Add(_searchBar);   // abaixo da barra de endereço
            Controls.Add(_address);
            Controls.Add(_filter);
            Controls.Add(_status);

            _address.NavigateRequested += NavigateText;
            _address.BackClicked += Back;
            _address.ForwardClicked += Forward;
            _address.UpClicked += Up;
            _address.EditClosed += delegate { _list.Focus(); };
            _address.Path = "";
            UpdateButtons();

            _list.ItemActivated += OnItemActivated;
            _list.KeyPress += OnListKeyPress;
            _list.SelectedIndexChanged += delegate { StatusSoon(); };
            _list.VirtualItemsSelectionRangeChanged += delegate { StatusSoon(); };
            _list.KeyUp += delegate { StatusSoon(); };
            _list.MouseUp += delegate { StatusSoon(); };
            _list.MenuRequested += ShowMenu;
            _list.AllowDrop = true;
            _list.DragEnter += OnDragEnter;
            _list.DragOver += OnDragOver;
            _list.DragLeave += delegate { EndDrop(); };
            _list.DragDrop += OnDragDrop;
            _statusTimer.Tick += delegate { _statusTimer.Stop(); UpdateStatus(); };

            _filter.Box.TextChanged += delegate { ApplyFilter(); };
            _status.MouseDown += delegate { _list.Focus(); };
            _refreshTimer.Tick += OnRefreshTick;
            _searchBar.Box.Confirm = delegate { StartSearch(_searchBar.Box.Text); };
            _searchBar.Box.Cancel = SearchEscape;
            _searchBar.CloseClicked = CloseSearch;
            _searchTimer.Tick += delegate { UpdateSearchLine(); };
            _list.SortChanged += delegate { if (_search != null) _search.Order = CurrentOrder(); };
            UpdateStatus();
        }

        // ------------------------------------------------------------ API

        public string CurrentPath { get { return _path; } }
        // O local que responde pela pasta do painel: o disco, ou um aparelho (celular) quando o caminho é de aparelho.
        public ILocation Provider { get { return DeviceRules.LocationOf(_path); } }
        public FileList List { get { return _list; } }
        public IList<Item> Selection { get { return _list.SelectedItemsList; } }
        public bool IsLoading { get { return _loading; } }
        // Indo para outra pasta (não uma recarga da mesma): CurrentPath ainda pode não existir.
        public bool Navigating { get { return _loading && !_refreshing; } }

        // Mostra itens ocultos e de sistema (e os temporários do próprio programa).
        public bool ShowHidden
        {
            get { return _list.Model.ShowHidden; }
            set
            {
                if (_list.Model.ShowHidden == value) return;
                UiTrace.Begin("ocultos");
                _list.Model.ShowHidden = value;
                _address.ShowHidden = value;
                _list.Model.Apply();
                _list.Reload();
                UpdateStatus();
                UiTrace.End();
                // a busca segue o filtro de ocultos (pastas ocultas não são percorridas): refaz com o de agora
                if (_search != null) StartSearch(_search.Pattern.Text);
            }
        }

        // A linha azul do painel ativo; quem decide é a MainForm.
        internal bool Highlighted
        {
            get { return _highlighted; }
            set
            {
                if (_highlighted == value) return;
                _highlighted = value;
                _list.ActiveLook = value;
                _status.Active = value;   // o rodapé é do mesmo cartão da lista
                Invalidate(new Rectangle(0, 0, Width, Padding.Top));
            }
        }

        // Assíncrono. "" = Este Computador. Um arquivo abre a pasta dele com o arquivo selecionado.
        public void Navigate(string path)
        {
            Go(Clean(path), null);
        }

        // ------------------------------------------------------------ abas

        // Dentro de um PaneHost a linha do painel ativo é desenhada por ele, acima da faixa de abas.
        internal bool Hosted
        {
            set { Padding = value ? Padding.Empty : new Padding(0, Theme.S(2), 0, 0); }
        }

        internal NavHistory History { get { return _hist; } }

        // A primeira carga de uma aba: a pasta, a ordem da lista e o item em foco de info. history (pode ser null): o
        // histórico de uma aba duplicada ou reaberta, já parado na pasta de info.
        internal void Open(TabInfo info, NavHistory history)
        {
            if (IsDisposed || info == null) return;
            _list.Model.Key = info.Key;
            _list.Model.Ascending = info.Ascending;
            _list.Mode = info.View;
            string path = Clean(info.Path);
            if (history != null && history.Current != null && SamePath(history.Current, path)) _hist = history;
            else _hist.Go(path, null);
            Load(path, null, false);
            _focusOnLoad = info.Focus;   // depois de Load: só esta carga o usa
            _focusOnLoadPath = path;
        }

        string _focusOnLoad, _focusOnLoadPath;   // Open: o item que ganha o foco (sem seleção) quando a pasta listar

        // A aba foi para trás de outra: o vigia da pasta é solto. Ele segura a pasta aberta, e uma aba escondida num
        // pen drive impediria o "Ejetar" do Windows sem o dono ver por quê. A busca e a listagem em andamento seguem.
        bool _parked;

        internal void Park()
        {
            if (_parked) return;
            _parked = true;
            _list.ThumbsPaused = true;   // escondida, não extrai miniaturas e solta quase todas as que guardava
            StopWatcher();
            _refreshPending = false;
            _refreshTimer.Stop();
        }

        // A aba voltou para a frente: relê a pasta (o que mudou enquanto estava escondida), mantendo seleção, foco e
        // rolagem, e a releitura abre o vigia de novo. Nos resultados de busca não há vigia nem o que reler.
        internal void Unpark()
        {
            if (!_parked) return;
            _parked = false;
            _list.ThumbsPaused = false;
            if (IsDisposed || _search != null) return;
            if (_loading) { _refreshPending = true; return; }   // a carga em andamento não abriu vigia: relê ao terminar
            Load(_path, null, true);
        }

#if DEV
        internal bool WatchingForTest { get { return _watch != null; } }
#endif

        // ------------------------------------------------------------ ejetar

        // O que este painel ainda tem rodando no disco (a listagem ou a busca), e os vigias de todos os painéis que estão
        // sendo fechados: quem solta uma unidade para o Windows ejetar espera por eles, com prazo.
        readonly WorkGate _diskWork = new WorkGate();
        internal static readonly WorkGate WatchClosing = new WorkGate();
        internal WorkGate DiskWork { get { return _diskWork; } }
        bool _ejected;   // a unidade foi solta a pedido do Windows e o desfecho ainda não chegou

        // O Windows vai remover a unidade desta pasta: o painel solta tudo o que segura nela. O vigia fecha, as
        // miniaturas a caminho são canceladas, a busca rodando para (o que já chegou fica na lista) e a listagem em
        // andamento é abandonada. A lista fica na tela como está até o desfecho.
        internal void ReleaseForEject()
        {
            if (IsDisposed) return;
            _ejected = true;
            StopWatcher();
            _refreshPending = false;
            _refreshTimer.Stop();
            _list.ThumbsReset();
            if (_search != null) { CancelSearch(); return; }
            if (!_loading) return;
            if (_cts != null) _cts.Cancel();
            _gen++;   // o que a listagem ainda entregar não vale
            _loading = false;
            _refreshing = false;
            _list.HoldSort = false;
            _pendingSelect = null;
            _afterLoad = null;
            UpdateStatus();
        }

        // A remoção não aconteceu: a pasta é relida (mantendo seleção, foco e rolagem) e volta a ser vigiada.
        internal void RestoreAfterEject()
        {
            if (!_ejected || IsDisposed) return;
            _ejected = false;
            if (_search != null) return;   // os resultados ficam como estão
            Load(_path, null, true);
        }

        // O que se guarda desta aba: a pasta (a de onde a busca partiu, nos resultados), a ordem, o modo de exibição e o
        // item em foco.
        internal TabInfo Snapshot()
        {
            return new TabInfo { Path = _path, Key = _list.CurrentKey, Ascending = _list.CurrentAscending, Focus = _search != null ? null : FocusPath(), View = _list.Mode };
        }

        public void Back()
        {
            if (_search != null) { CloseSearch(); return; }   // dos resultados volta-se para a pasta
            NavHistory.Entry e = _hist.Back(FocusPath());
            if (e != null) Load(e.Path, e.Focus, false);
        }

        public void Forward()
        {
            NavHistory.Entry e = _hist.Forward(FocusPath());
            if (e != null) Load(e.Path, e.Focus, false);
        }

        // A pasta de onde se veio fica selecionada.
        public void Up()
        {
            if (_search != null) { CloseSearch(); return; }   // "acima" dos resultados é a pasta da busca
            if (_path.Length == 0) return;
            Go(PathUtil.Parent(_path), _path);
        }

        // Relê a pasta mantendo seleção, foco, rolagem e filtro; lê de novo o selo USB.
        public void Reload()
        {
            if (_search != null) { StartSearch(_search.Pattern.Text); return; }   // nos resultados, atualizar é buscar de novo
            // no meio de uma navegação, a seleção que ela ia fazer (a pasta de onde se veio, o foco lembrado) continua valendo
            Load(_path, _loading ? _pendingSelect : null, true);
            UpdateUsb(_path, true);
        }

        // ------------------------------------------------------------ histórico (a lógica fica em Core.NavHistory)

        void Go(string path, string select)
        {

            _hist.Go(path, FocusPath());
            Load(path, select, false);
        }

        // O item com o foco na entrada atual. Com a lista vazia no meio de uma navegação, vale o que a entrada já lembrava.
        string FocusPath()
        {
            string kept = _hist.CurrentEntry == null ? null : _hist.CurrentEntry.Focus;
            if (_loading && !_refreshing) return kept;
            Item f = _list.FocusedItemOrNull;
            if (f != null) return f.Path;
            // um Ctrl+R no meio de uma navegação ainda não tem lista: não apaga o que a entrada lembrava
            return _loading ? kept : null;
        }

        // A carga atual falhou: a entrada do histórico passa a apontar para onde se foi parar.
        void Redirect(string path, string select)
        {
            _hist.Redirect(path);
            Load(path, select, false);
        }

        void UpdateButtons()
        {
            _address.SetButtons(_hist.CanBack, _hist.CanForward, _path.Length > 0);
        }

        // ------------------------------------------------------------ carga

        // whole: lista tudo e mostra de uma vez, mantendo seleção, foco e rolagem (recarga da mesma pasta).
        // Sem whole: limpa a lista e mostra os blocos conforme chegam.
        void Load(string path, string select, bool whole)
        {
            if (IsDisposed) return;   // a aba fechou com um comando ainda a caminho
            if (_search != null) LeaveSearch();   // qualquer carga de pasta tira os resultados da busca
            UiTrace.Begin("cancelar a anterior");
            if (_cts != null) _cts.Cancel();
            var cts = new CancellationTokenSource();
            UiTrace.End();
            _cts = cts;
            int gen = ++_gen;
            bool sameFolder = SamePath(path, _path);
            _path = path;
            _loading = true;
            _list.HoldSort = true;   // a ordem só muda depois da listagem (os blocos vêm preparados na de agora)
            _refreshing = whole;
            _pendingSelect = select;
            UiTrace.Begin("endereço");
            _address.Path = path;
            UpdateButtons();
            UiTrace.End();
            if (!whole)
            {
                _afterLoad = null;
                EndRename();
                _refreshPending = false;
                _refreshTimer.Stop();
                if (!sameFolder)
                {
                    StopWatcher();
                    _list.ThumbsReset();   // as miniaturas da pasta de onde se sai: cancela as que vinham e solta as guardadas
                    _free = -1;
                    CloseFilter(false);
                    Action changed = FolderChanged;
                    if (changed != null) changed();
                }
                SetRootMode(path.Length == 0);
                _list.Model.SetItems(null);
                _list.Model.Apply();
                _list.Reload();
                UpdateUsb(path, false);
            }
#if DEV
            if (!whole && MeasureM5)
            {
                MeasureM5 = false;
                _clock = Stopwatch.StartNew();
                _firstPaintMs = -1;
            }
            else if (!whole) _clock = null;
#endif
            UpdateStatus();
            bool wantWatcher = !_parked && path.Length > 0 && !DevicePath.Is(path) && (_watch == null || !SamePath(_watchPath, path));
            ILocation loc = DeviceRules.LocationOf(path);
            CancellationToken ct = cts.Token;
            _deliverMs = 0;
            ListModel m = _list.Model;
            var order = new SortOrder { Key = m.Key, Ascending = m.Ascending, KeepOrder = m.KeepOrder };
            UiTrace.Begin("lançar a listagem");
            _ejected = false;   // qualquer carga nova vale por cima de uma unidade que tinha sido solta
            WorkGate gate = _diskWork;
            gate.Enter();
            Starter.Shared.Run(delegate
            {
                try { Work(loc, gen, path, select, whole, wantWatcher, order, ct); }
                finally { gate.Exit(); }
            });
            UiTrace.End();
        }

        sealed class SortOrder
        {
            public SortKey Key;
            public bool Ascending, KeepOrder;
            public bool Folder;   // resultados de busca: a chave Type ordena pela pasta do item

            public ListModel.Prepared Prepare(IList<Item> items) { return ListModel.Prepare(items, Key, Ascending, KeepOrder, Folder); }
        }

        // Thread de trabalho.
        void Work(ILocation loc, int gen, string path, string select, bool whole, bool wantWatcher, SortOrder order, CancellationToken ct)
        {
            Stopwatch sw = Stopwatch.StartNew();
            if (path.Length == 0)
            {
                IList<RootEntry> roots = Roots.List();
                if (ct.IsCancellationRequested) return;
                Post(gen, delegate { ShowRoots(roots, select, (int)sw.ElapsedMilliseconds); }, null);
                return;
            }

            Watch watch = wantWatcher ? OpenWatch(path) : null;
            var all = new List<Item>();
            var batch = new List<Item>();
            bool first = true;
            int lastPost = 0;
            try
            {
                loc.List(path, delegate(IList<Item> chunk)
                {
                    foreach (Item it in chunk)
                        if (PathUtil.IsTempName(it.Name))
                            it.Flags |= ItemFlags.Hidden;   // temporário de uma cópia em andamento
                    if (whole) { all.AddRange(chunk); return; }
                    batch.AddRange(chunk);
                    int now = Environment.TickCount;
                    if (first || unchecked(now - lastPost) >= Tuning.ListRedrawMs)
                    {
                        ListModel.Prepared b = order.Prepare(batch);
                        Post(gen, delegate { AddChunk(b); }, null);
                        batch = new List<Item>();
                        first = false;
                        lastPost = now;
                    }
                }, ct);
            }
            catch (OperationCanceledException) { DisposeLater(watch); return; }
            catch (Exception ex)
            {
                DisposeLater(watch);
                if (!ct.IsCancellationRequested) Failed(loc, gen, path, ex);
                return;
            }
            if (ct.IsCancellationRequested) { DisposeLater(watch); return; }

            long free = loc.FreeSpace(path);
            ListModel.Prepared rest = order.Prepare(whole ? all : batch);
            if (ct.IsCancellationRequested) { DisposeLater(watch); return; }
            Post(gen, delegate { Finish(rest, whole, free, watch, select, (int)sw.ElapsedMilliseconds); },
                delegate { DisposeLater(watch); });
        }

        // Thread de trabalho. Um arquivo: vai para a pasta dele e o seleciona. O resto: a pasta existente mais próxima.
        void Failed(ILocation loc, int gen, string path, Exception ex)
        {
            Item st = null;
            try { st = loc.Stat(path); }
            catch (Exception) { }
            if (st != null && !st.IsDir)
            {
                string parent = PathUtil.Parent(path);
                Post(gen, delegate { Redirect(parent, path); }, null);
                return;
            }
            string near = PathUtil.NearestExisting(loc, path);
            // existe mas não abre (acesso negado): sobe mais um, para não tentar a mesma pasta de novo
            if (near.Length > 0 && SamePath(near, path)) near = PathUtil.Parent(path);
            string reason = ex.Message ?? "";
            string tail = " (" + path + ")";
            if (reason.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) reason = reason.Substring(0, reason.Length - tail.Length);
            string message = "Não foi possível abrir " + path + ": " + reason.Trim();
            Post(gen, delegate
            {
                Say(message);
                Redirect(near, null);
            }, null);
        }

        void AddChunk(ListModel.Prepared batch)
        {
            UiTrace.Begin("entrega de bloco (" + batch.Count + " itens)");
            try { AddChunkNow(batch); }
            finally { UiTrace.End(); }
        }

        void AddChunkNow(ListModel.Prepared batch)
        {
            Stopwatch took = Stopwatch.StartNew();
            UiTrace.Begin("Merge");
            _list.Model.Merge(batch);
            UiTrace.End();
            _list.Reload();
            _deliverMs += (int)took.ElapsedMilliseconds;
#if DEV
            // medindo: pinta já, para o relógio parar no fim da pintura
            if (_clock != null && _firstPaintMs < 0 && _list.Model.Count > 0)
            {
                _list.Update();
                _firstPaintMs = _clock.ElapsedMilliseconds;
            }
#endif
            UpdateStatus();
        }

        void Finish(ListModel.Prepared rest, bool whole, long free, Watch w, string select, int ms)
        {
            UiTrace.Begin((whole ? "entrega da releitura (" : "entrega final (") + rest.Count + " itens)");
            try { FinishNow(rest, whole, free, w, select, ms); }
            finally { UiTrace.End(); }
        }

        void FinishNow(ListModel.Prepared rest, bool whole, long free, Watch w, string select, int ms)
        {
            Stopwatch took = Stopwatch.StartNew();
            UiTrace.Begin(whole ? "Replace" : "Merge");
            if (whole) _list.Model.Replace(rest);
            else _list.Model.Merge(rest);
            UiTrace.End();
            _list.Reload();
            int deliver = (int)took.ElapsedMilliseconds;
            _deliverMs += deliver;
#if DEV
            if (whole) UiTrace.Write("reload-delivery", deliver + " ms, " + rest.Count + " itens (" + _path + ")");
#endif
            _free = free;
            if (w != null)
            {
                if (_parked) DisposeLater(w);   // a aba foi para trás com a listagem a caminho: nada segura a pasta
                else StartWatcher(w);
            }
            // o intervalo do vigia conta também o que a interface gastou para mostrar
            Done(select, ms + _deliverMs);
            // um celular bloqueado, ou que ainda não confiou no computador, aparece vazio: diz o que fazer
            if (_list.Model.Count == 0 && DevicePath.Parts(_path).Length == 1) Say(DeviceRules.TextEmptyDevice);
        }

        void ShowRoots(IList<RootEntry> roots, string select, int ms)
        {
            var map = new Dictionary<Item, RootEntry>();
            var items = new List<Item>(roots.Count);
            foreach (RootEntry r in roots)
            {
                var it = new Item { Name = r.Label, Path = r.Path, Flags = ItemFlags.Directory };
                map[it] = r;
                items.Add(it);
            }
            _roots = map;
            SetRootMode(true);
            _list.Model.SetItems(items);
            _list.Model.Apply();
            _list.Reload();
            Done(select, ms);
        }

        void Done(string select, int ms)
        {
            _loading = false;
            _list.HoldSort = false;   // um clique no cabeçalho durante a listagem ordena agora
            _refreshing = false;
            _pendingSelect = null;
            _lastLoadMs = ms;
            if (select != null) SelectPath(select);
            if (_focusOnLoad != null)
            {
                // só na pasta pedida: se ela não abriu e o painel foi parar em outra, não há o que focar
                string focus = _focusOnLoad;
                _focusOnLoad = null;
                if (select == null && _search == null && SamePath(_path, _focusOnLoadPath))
                {
                    int i = IndexOfPath(focus);
                    if (i >= 0) _list.FocusByName(_list.Model[i].Name);
                }
            }
            PlaceEditor();
            UpdateStatus();
#if DEV
            if (_clock != null)
            {
                _list.Update();
                long fullMs = _clock.ElapsedMilliseconds;
                _clock = null;
                Measure(_firstPaintMs, fullMs);
            }
#endif
            Action after = _afterLoad;
            _afterLoad = null;
            if (after != null) after();
            Action h = Loaded;
            if (h != null) h();
            if (_refreshPending) ArmRefresh();
        }

        void SetRootMode(bool roots)
        {
            ListModel m = _list.Model;
            if (roots)
            {
                if (_roots == null) _roots = new Dictionary<Item, RootEntry>();
                m.KeepOrder = true;
                if (_list.RootInfo == null) _list.RootInfo = RootOf;
            }
            else
            {
                _roots = null;
                m.KeepOrder = false;
                if (_list.RootInfo != null) _list.RootInfo = null;
            }
        }

        RootEntry RootOf(Item it)
        {
            RootEntry r;
            return _roots != null && _roots.TryGetValue(it, out r) ? r : null;
        }

        void SelectPath(string path)
        {
            int i = IndexOfPath(path);
            if (i >= 0) _list.SelectByName(_list.Model[i].Name);
        }

        // A linha do item com este caminho, ou -1. Numa pasta compara primeiro o nome: o caminho de cada item é montado na
        // hora (Dir + nome), e montar 100.000 custava ~15 ms a cada procura.
        int IndexOfPath(string path)
        {
            ListModel m = _list.Model;
            string name = _roots == null ? PathUtil.Name(path) : null;
            for (int i = 0; i < m.Count; i++)
            {
                if (name != null && !string.Equals(m[i].Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (SamePath(m[i].Path, path)) return i;
            }
            return -1;
        }

        void OnItemActivated(Item it)
        {
            var form = FindForm() as MainForm;
            if (form == null)
            {
                if (_roots != null || it.IsDir) Navigate(it.Path);
                return;
            }
            form.SetActive(this);
            Commands.Open(form, it);
        }

        // ------------------------------------------------------------ soltar arquivos

        string[] _dropPaths;   // o que está sendo arrastado sobre a lista; lido uma vez, na entrada

        // Só FileDrop. Ler os caminhos é falar com quem arrasta, não com o disco.
        void OnDragEnter(object sender, DragEventArgs e)
        {
            _dropPaths = null;
            try
            {
                if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                    _dropPaths = e.Data.GetData(DataFormats.FileDrop) as string[];
            }
            catch (Exception) { _dropPaths = null; }   // quem arrasta não entregou os dados: recusa
            OnDragOver(sender, e);
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            string dir;
            int row;
            e.Effect = DropAt(e, out dir, out row);
            _list.DropRow = e.Effect == DragDropEffects.None ? -1 : row;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            string dir;
            int row;
            DragDropEffects effect = DropAt(e, out dir, out row);
            string[] paths = _dropPaths;
            EndDrop();
            // Mover: o próprio programa move e devolve "nada" a quem arrastou (o "mover otimizado" do shell); devolver
            // Move faria a origem apagar os arquivos por conta própria enquanto o trabalho ainda os lê.
            e.Effect = effect == DragDropEffects.Copy ? DragDropEffects.Copy : DragDropEffects.None;
            if (effect == DragDropEffects.None) return;
            var form = FindForm() as MainForm;
            if (form == null) return;
            Commands.Drop(form, this, dir, paths, effect == DragDropEffects.Move);
        }

        void EndDrop()
        {
            _dropPaths = null;
            _list.DropRow = -1;
        }

        // O destino e o efeito sob o cursor, sem disco (roda a cada movimento do mouse). row: a linha de pasta que é o
        // destino, ou -1 quando o destino é a pasta do painel.
        DragDropEffects DropAt(DragEventArgs e, out string dir, out int row)
        {
            dir = null;
            row = -1;
            if (_dropPaths == null || _dropPaths.Length == 0 || Navigating) return DragDropEffects.None;
            int at;
            Item it = _list.ItemAt(_list.PointToClient(new Point(e.X, e.Y)), out at);
            if (it != null && it.IsDir)
            {
                // soltar uma pasta nela mesma não é destino
                if (CommandRules.IsDragged(_dropPaths, it.Path)) return DragDropEffects.None;
                dir = it.Path;
                row = at;
            }
            else if (_search != null) return DragDropEffects.None;   // o fundo dos resultados não é uma pasta
            else dir = _path;
            return DropEffectInto(_dropPaths, dir, e);
        }

        // O efeito de soltar paths na pasta dir (a lista e as abas usam a mesma regra): Shift move, Ctrl copia, sem
        // tecla depende de ser a mesma unidade. Sem disco.
        internal static DragDropEffects DropEffectInto(string[] paths, string dir, DragEventArgs e)
        {
            if (paths == null || paths.Length == 0) return DragDropEffects.None;
            // em "Este Computador" só uma unidade ou pasta sob o cursor é destino
            if (string.IsNullOrEmpty(dir)) return DragDropEffects.None;
            const int shiftKey = 4, ctrlKey = 8;
            if (DevicePath.Is(dir))
            {
                // para um aparelho só se copia, e só para dentro de um armazenamento dele
                bool canCopy = (e.AllowedEffect & DragDropEffects.Copy) != 0 && (e.KeyState & shiftKey) == 0;
                return canCopy && DeviceRules.CheckTransfer(false, paths[0], dir) == null ? DragDropEffects.Copy : DragDropEffects.None;
            }
            int effect = CommandRules.DropEffect((e.KeyState & ctrlKey) != 0, (e.KeyState & shiftKey) != 0, paths[0], dir,
                (e.AllowedEffect & DragDropEffects.Copy) != 0, (e.AllowedEffect & DragDropEffects.Move) != 0);
            if (effect == CommandRules.DropCopy) return DragDropEffects.Copy;
            if (effect == CommandRules.DropMove) return DragDropEffects.Move;
            return DragDropEffects.None;
        }

        // ------------------------------------------------------------ menu de botão direito

        // O menu do Windows para a seleção (ou para o fundo da pasta, sem seleção). Se o Windows não montou o menu, o
        // menu próprio com os comandos do programa. Depois que o menu do Windows fecha, a pasta é relida.
        void ShowMenu(Point screen)
        {
            var form = FindForm() as MainForm;
            if (form == null) return;
            // fechando: um verbo do Windows (Enviar para, de terceiros) rodaria dentro do processo que está saindo
            if (Commands.RefusedWhileClosing(form)) return;
            form.SetActive(this);
            if (!_list.Focused) _list.Focus();
            IList<Item> sel = Selection;
            if (sel.Count == 0 && _path.Length == 0) return;   // fundo de "Este Computador": sem menu
            // um aparelho não é uma pasta do Windows: o menu é o do programa
            // os resultados da busca também: os itens vêm de pastas diferentes e o fundo não é uma pasta
            if (_search != null || DevicePath.Is(_path) || (sel.Count > 0 && DevicePath.Is(sel[0].Path))) { ShowOwnMenu(form, screen, sel); return; }
            bool shown;
            ShellMenu.VerbHandler = delegate(string verb) { return RunMenuVerb(form, verb, sel); };
            try
            {
                shown = sel.Count > 0 ? ShellMenu.ShowForItems(_list, screen, PathsOf(sel)) : ShellMenu.ShowForBackground(_list, screen, _path);
            }
            finally { ShellMenu.VerbHandler = null; }
            if (IsDisposed) return;
            if (!shown) { ShowOwnMenu(form, screen, sel); return; }
            if (ShellMenu.LastError != null) Say(ShellMenu.LastError);
            if (!Navigating) Reload();   // "Abrir" numa pasta já foi para ela
        }

        // O que o programa já faz vai pelos comandos dele (motor, fila e desfazer); o resto fica com o Windows.
        bool RunMenuVerb(MainForm form, string verb, IList<Item> sel)
        {
            switch (CommandRules.MenuRoute(verb, sel.Count))
            {
                case CommandRules.MenuDelete: Commands.Delete(form, (ModifierKeys & Keys.Shift) != 0); return true;
                case CommandRules.MenuRename: Commands.Rename(form); return true;
                case CommandRules.MenuCopy: Commands.ClipboardCopy(form, false); return true;
                case CommandRules.MenuCut: Commands.ClipboardCopy(form, true); return true;
                case CommandRules.MenuPaste: Commands.PasteInto(form, CommandRules.MenuPasteDir(_path, sel)); return true;
                case CommandRules.MenuNewFolder: Commands.NewFolder(form); return true;
                case CommandRules.MenuOpen: Commands.Open(form, sel[0]); return true;
            }
            return false;
        }

        // Quando o menu do Windows não pôde ser montado.
        void ShowOwnMenu(MainForm form, Point screen, IList<Item> sel)
        {
            bool any = sel.Count > 0;
            var menu = new ContextMenuStrip { Renderer = new MenuRenderer(), ShowImageMargin = false, Font = Theme.F(9.5f) };
            bool results = _search != null;
            OwnItem(menu, "Abrir", any, delegate { Commands.Open(form, sel[0]); });
            if (results) OwnItem(menu, SearchRules.TextMenuShowInFolder, any, ShowInFolder);
            menu.Items.Add(new ToolStripSeparator());
            OwnItem(menu, "Copiar", any, delegate { Commands.ClipboardCopy(form, false); });
            OwnItem(menu, "Recortar", any, delegate { Commands.ClipboardCopy(form, true); });
            string pasteDir = CommandRules.MenuPasteDir(_path, sel);
            // nos resultados só se cola dentro de uma pasta selecionada
            if (results && !(sel.Count == 1 && sel[0].IsDir)) pasteDir = null;
            OwnItem(menu, "Colar", !string.IsNullOrEmpty(pasteDir), delegate { Commands.PasteInto(form, pasteDir); });
            menu.Items.Add(new ToolStripSeparator());
            OwnItem(menu, "Renomear", any && !results, delegate { Commands.Rename(form); });
            OwnItem(menu, "Excluir", any, delegate { Commands.Delete(form, false); });
            menu.Items.Add(new ToolStripSeparator());
            OwnItem(menu, "Propriedades", any, delegate { Commands.Properties(form); });
            if (results)
            {
                menu.Items.Add(new ToolStripSeparator());
                OwnItem(menu, SearchRules.TextMenuClose, true, CloseSearch);
            }
            // o clique no item chega depois de o menu fechar: descarta depois
            menu.Closed += delegate
            {
                try { BeginInvoke((Action)menu.Dispose); }
                catch (InvalidOperationException) { menu.Dispose(); }
            };
            menu.Show(screen);
        }

        static void OwnItem(ContextMenuStrip menu, string text, bool enabled, Action click)
        {
            var it = new ToolStripMenuItem(text) { Enabled = enabled, Height = Theme.S(30) };
            it.Click += delegate { click(); };
            menu.Items.Add(it);
        }

        static List<string> PathsOf(IList<Item> items)
        {
            var list = new List<string>(items.Count);
            foreach (Item it in items) list.Add(it.Path);
            return list;
        }

#if DEV
        // Para o condutor de teste: quanto custam, na lista de agora, achar um caminho e selecioná-lo (o que a renomeação
        // e a caixa de edição fazem).
        internal string MeasureFind(string path)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Item it = ShownItem(path);
            double find = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            SelectPath(path);
            double select = sw.Elapsed.TotalMilliseconds;
            return "ShownItem " + find.ToString("0.0") + " ms (" + (it != null ? "achou" : "não achou") + "), SelectPath " + select.ToString("0.0") + " ms";
        }

        // Para o condutor de teste: o menu que o botão direito montaria agora, sem mostrar.
        internal bool ProbeMenu(out int count, out List<string> verbs)
        {
            IList<Item> sel = Selection;
            count = 0;
            verbs = new List<string>();
            if (DevicePath.Is(_path)) return false;   // aparelho: o menu é o do programa
            return ShellMenu.Probe(_list, sel.Count > 0 ? PathsOf(sel) : null, _path, out count, out verbs);
        }
#endif

        // ------------------------------------------------------------ recarga com seleção

        // Relê a pasta e, ao terminar, seleciona path (pode ser null) e roda then (pode ser null). Uma navegação no meio
        // do caminho descarta then.
        public void ReloadSelect(string path, Action then)
        {
            if (_search != null) { SearchPrune(); return; }   // nos resultados não há pasta a reler: sai o que sumiu
            _afterLoad = then;
            Load(_path, path, true);
        }

        Item ShownItem(string path)
        {
            int i = IndexOfPath(path);
            return i >= 0 ? _list.Model[i] : null;
        }

        // ------------------------------------------------------------ edição do nome no lugar

        // Abre a caixa de edição sobre o nome do item, com o nome sem a extensão selecionado. Enter ou perder o foco
        // confirma, Esc desiste, o nome igual não faz nada. commit recebe o nome novo com a caixa ainda aberta; quem chama
        // termina com EndRename (deu certo) ou RenameFailed (a edição continua). Devolve false se o item não está na lista.
        public bool BeginRename(string path, Action<string> commit)
        {
            if (IsDisposed) return false;
            EndRename();
            Item it = ShownItem(path);
            if (it == null || commit == null) return false;
            _list.SelectByName(it.Name);
            if (_editor == null)
            {
                _editor = new NameEditor { Visible = false };
                _editor.Box.Confirm = ConfirmEdit;
                _editor.Box.Cancel = EndRename;
                _editor.Box.Leave += delegate
                {
                    // o foco foi para outro lugar: confirma (depois de o foco terminar de mudar)
                    try { BeginInvoke((Action)delegate { if (_editPath != null && !_editor.Box.Focused) ConfirmEdit(); }); }
                    catch (InvalidOperationException) { }
                };
                _list.Controls.Add(_editor);
                _list.Scrolled += PlaceEditor;
                _list.Resize += delegate { PlaceEditor(); };
                _list.ColumnWidthChanged += delegate { PlaceEditor(); };
            }
            _editPath = it.Path;
            _editName = it.Name ?? "";
            _editCommit = commit;
            _editBusy = false;
            _editor.Box.Text = _editName;
            PlaceEditor();
            _editor.Visible = true;
            _editor.BringToFront();
            _editor.Box.Focus();
            _editor.Box.Select(0, CommandRules.EditSelectionLength(_editName, it.IsDir));
            return true;
        }

        public bool Renaming { get { return _editPath != null; } }

        // Para o condutor de teste.
        internal string EditText { get { return _editPath == null ? null : _editor.Box.Text; } }
        internal Rectangle EditBounds { get { return _editor == null ? Rectangle.Empty : _editor.Bounds; } }

        public void EndRename()
        {
            if (_editPath == null) return;
            bool hadFocus = _editor.ContainsFocus;
            _editPath = null;
            _editCommit = null;
            _editBusy = false;
            if (hadFocus) _list.Focus();
            _editor.Visible = false;
        }

        // O nome não serviu: a edição continua, com o foco na caixa.
        public void RenameFailed()
        {
            if (_editPath == null || IsDisposed) return;
            _editBusy = false;
            _editor.Box.Focus();
        }

        void ConfirmEdit()
        {
            if (_editPath == null || _editBusy) return;
            string text = _editor.Box.Text;
            if (CommandRules.IsUnchanged(_editName, text)) { EndRename(); return; }
            _editBusy = true;   // até a resposta de quem renomeia, Enter e a perda do foco não confirmam de novo
            _editCommit(text);
        }

        // A caixa acompanha o item quando a lista rola, muda de largura ou é relida.
        void PlaceEditor()
        {
            if (_editPath == null) return;
            Item it = ShownItem(_editPath);
            if (it == null)
            {
                // sumiu da lista (outro programa o renomeou ou apagou); com a resposta a caminho, ela decide
                if (!_editBusy) EndRename();
                return;
            }
            Rectangle r = _list.NameTextBounds(it.Name);
            int pad = Theme.S(6);
            // fora das linhas visíveis (rolou para cima do cabeçalho ou para baixo do fim): a caixa sai de vista, mas
            // continua com o foco e o texto digitado; volta quando a linha voltar
            if (r.IsEmpty || r.Top < _list.HeaderBottom || r.Top >= _list.ClientSize.Height)
            {
                _editor.Location = new Point(-10000, -10000);
                return;
            }
            _editor.Bounds = new Rectangle(r.X - pad, r.Y + 1, Math.Max(Theme.S(120), r.Width + pad), Math.Max(0, r.Height - 2));
        }

        // Enquanto a lista marca muitas linhas de uma vez, cada marcação manda um aviso (WM_NOTIFY) para cá, que o
        // WinForms devolveria à lista: o vaivém custa mais que a marcação. A lista avisa uma vez no fim.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x004E && _list != null && _list.Bulk && System.Runtime.InteropServices.Marshal.ReadIntPtr(m.LParam) == _list.Handle)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------ atualização automática

        // O vigia de uma pasta. Aberto na thread de trabalho antes de listar, para nada que mude durante a listagem se
        // perder; Fired/Failed guardam o que ele viu antes de ser instalado no painel.
        // Self vigia a pasta-mãe, só pelo nome da própria pasta: quem segura a pasta não fica sabendo quando ela é
        // renomeada, movida ou mandada para a Lixeira (que é renomear no mesmo volume). Avisado, o painel relê; a
        // pasta não abre mais e vale a regra de quando um caminho falha.
        sealed class Watch
        {
            public FileSystemWatcher W, Self;
            public int Fired, Failed;
        }

        // Thread de trabalho: abrir o vigia toca o disco.
        Watch OpenWatch(string path)
        {
            foreach (string p in new[] { PathUtil.Long(path), path })
            {
                FileSystemWatcher w = null;
                try
                {
                    w = new FileSystemWatcher(p)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                                       NotifyFilters.LastWrite | NotifyFilters.Attributes,
                        InternalBufferSize = Tuning.WatchBufferBytes
                    };
                    var box = new Watch { W = w };
                    FileSystemEventHandler changed = delegate { Signal(box, false); };
                    w.Changed += changed;
                    w.Created += changed;
                    w.Deleted += changed;
                    w.Renamed += delegate { Signal(box, false); };
                    w.Error += delegate { Signal(box, true); };
                    w.EnableRaisingEvents = true;
                    box.Self = OpenSelfWatch(box, path, p != path);   // na mesma forma que deu certo para a pasta
                    return box;
                }
                catch (Exception) { if (w != null) w.Dispose(); }
            }
            return null;   // sem vigia: a pasta não se atualiza sozinha, Ctrl+R continua valendo
        }

        // null na raiz de uma unidade (não tem mãe) ou se a mãe não deixa vigiar; o vigia da pasta continua valendo.
        FileSystemWatcher OpenSelfWatch(Watch box, string path, bool longForm)
        {
            string name = PathUtil.Name(path);
            string parent = PathUtil.Parent(path);
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(parent)) return null;
            if (longForm) parent = PathUtil.Long(parent);   // acima de 260 caracteres só a forma \\?\ abre
            FileSystemWatcher s = null;
            try
            {
                s = new FileSystemWatcher(parent, name)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.DirectoryName,
                    InternalBufferSize = Tuning.SelfWatchBufferBytes
                };
                s.Deleted += delegate { Signal(box, false); };
                s.Renamed += delegate { Signal(box, false); };   // vale o nome antigo ou o novo
                s.Error += delegate { Signal(box, true); };
                s.EnableRaisingEvents = true;
                return s;
            }
            catch (Exception)
            {
                if (s != null) s.Dispose();
                return null;
            }
        }

        void StartWatcher(Watch box)
        {
            StopWatcher();
            if (box.Failed == 1)
            {
                // parou antes de ser instalado: a recarga abre outro
                DisposeLater(box);
                _refreshPending = true;
                return;
            }
            _watch = box;
            _watchPath = _path;
            if (box.Fired == 1) _refreshPending = true;   // mudou algo enquanto listava
        }

        void StopWatcher()
        {
            if (_watch == null) return;
            DisposeLater(_watch);
            _watch = null;
            _watchPath = null;
        }

        // Fechar o vigia pode esperar o dispositivo: fora da thread da interface.
        static void DisposeLater(Watch box)
        {
            if (box == null) return;
            FileSystemWatcher w = box.W, s = box.Self;
            WatchClosing.Enter();
            Starter.Shared.Run(delegate
            {
                try
                {
                    try { w.EnableRaisingEvents = false; w.Dispose(); }
                    catch (Exception) { }
                    if (s != null)
                        try { s.EnableRaisingEvents = false; s.Dispose(); }
                        catch (Exception) { }
                }
                finally { WatchClosing.Exit(); }
            });
        }

        // Thread do vigia. Uma mensagem só para a interface até ela tratar a anterior.
        void Signal(Watch box, bool error)
        {
            Interlocked.Exchange(ref box.Fired, 1);
            if (error) Interlocked.Exchange(ref box.Failed, 1);
            if (Interlocked.Exchange(ref _fsSignal, 1) == 1 && !error) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    UiTrace.Mark("vigia: sinal", 0);
                    Interlocked.Exchange(ref _fsSignal, 0);
                    if (box != _watch) return;   // ainda não instalado (StartWatcher vê Fired) ou já trocado
                    // depois de um erro o vigia pode ter parado: a recarga abre outro
                    if (error) StopWatcher();
                    _refreshPending = true;
                    if (!_loading) ArmRefresh();
                });
            }
            catch (InvalidOperationException)
            {
                // a janela fechou no meio do caminho: sem isto o sinal ficaria preso em 1 e nada mais recarregaria
                Interlocked.Exchange(ref _fsSignal, 0);
            }
        }

        // Nunca duas recargas juntas; entre elas, pelo menos WatchDelayMs e o dobro do tempo da última.
        void ArmRefresh()
        {
            if (_refreshTimer.Enabled) return;
            _refreshTimer.Interval = Math.Max(Tuning.WatchDelayMs, 2 * _lastLoadMs);
            _refreshTimer.Start();
        }

        void OnRefreshTick(object sender, EventArgs e)
        {
            _refreshTimer.Stop();
            if (_search != null) { _refreshPending = false; return; }   // os resultados não se releem sozinhos
            if (_loading || !_refreshPending) return;   // a carga em andamento rearma ao terminar
            _refreshPending = false;
            UiTrace.Begin("vigia: pedir releitura");
            Load(_path, null, true);
            UiTrace.End();
        }

        // ------------------------------------------------------------ selo USB

        // Lido quando o painel entra noutra unidade e no Reload; nunca na thread da interface.
        void UpdateUsb(string path, bool force)
        {
            string root = DriveRoot(path);
            if (root == null)
            {
                _usbRoot = null;
                _usbGen++;
                _address.SetBadge(null);
                return;
            }
            if (!force && SamePath(root, _usbRoot)) return;
            if (!SamePath(root, _usbRoot)) _address.SetBadge(null);
            _usbRoot = root;
            int gen = ++_usbGen;
            Starter.Shared.Run(delegate
            {
                UsbLink link = UsbSpeed.ForDrive(root);
                try
                {
                    BeginInvoke((Action)delegate { if (gen == _usbGen && !IsDisposed) _address.SetBadge(link); });
                }
                catch (InvalidOperationException) { }
            });
        }

        static string DriveRoot(string path)
        {
            if (path == null || path.Length < 2 || path[1] != ':') return null;
            return char.ToUpperInvariant(path[0]) + @":\";
        }

        // ------------------------------------------------------------ filtro e teclado

        void OnListKeyPress(object sender, KeyPressEventArgs e)
        {
            char c = e.KeyChar;
            if (char.IsControl(c) || (c == ' ' && !_filter.Visible)) return;
            e.Handled = true;
            if (!_filter.Visible) OpenFilter();
            TextBox box = _filter.Box;
            box.Focus();
            box.SelectionLength = 0;
            box.SelectionStart = box.Text.Length;
            box.SelectedText = c.ToString();
        }

        void OpenFilter()
        {
            _filter.Box.Text = "";
            _filter.Visible = true;
        }

        void CloseFilter(bool focusList)
        {
            if (!_filter.Visible && _filter.Box.Text.Length == 0) return;
            bool focused = _filter.Box.Focused;
            _filter.Box.Text = "";   // ApplyFilter tira o filtro
            _filter.Visible = false;
            if (focusList || focused) _list.Focus();
        }

        void ApplyFilter()
        {
            string t = _filter.Box.Text;
            string f = t.Length == 0 ? null : t;
            if (f == _list.Model.Filter) return;
            UiTrace.Begin("filtro");
            _list.Model.Filter = f;
            UiTrace.Begin("Apply");
            _list.Model.Apply();
            UiTrace.End();
            _list.Reload();
            UpdateStatus();
            UiTrace.End();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            bool inFilter = _filter.Box.Focused, inSearch = _searchBar.Box.Focused;
            // na edição do nome, navegar ou reler jogaria fora o que foi digitado: as teclas ficam com a caixa
            if (_editPath != null && _editor.Box.Focused) return base.ProcessCmdKey(ref msg, keyData);
            switch (keyData)
            {
                case Keys.Alt | Keys.Left: Back(); return true;
                case Keys.Alt | Keys.Right: Forward(); return true;
                case Keys.Control | Keys.R: Reload(); return true;
                case Keys.Control | Keys.L: _address.BeginEdit(); return true;
                case Keys.Control | Keys.F: BeginSearch(); return true;
                case Keys.Control | Keys.Enter:
                    if (_search != null && _list.Focused) { ShowInFolder(); return true; }
                    break;
                case Keys.Back:
                    if (_list.Focused)
                    {
                        if (!_filter.Visible) { Up(); return true; }
                        TextBox box = _filter.Box;
                        if (box.Text.Length > 0) box.Text = box.Text.Substring(0, box.Text.Length - 1);
                        box.Focus();
                        box.SelectionStart = box.Text.Length;
                        return true;
                    }
                    if (inFilter && _filter.Box.Text.Length == 0) { CloseFilter(true); return true; }
                    break;
                case Keys.Escape:
                    if (inFilter || (_list.Focused && _filter.Visible)) { CloseFilter(true); return true; }
                    // busca rodando: cancela (os resultados ficam); parada: fecha e volta para a pasta
                    if (_list.Focused && (_search != null || _searchBar.Visible)) { SearchEscape(); return true; }
                    break;
                case Keys.Down:
                    if (inSearch) { _list.Focus(); return true; }
                    if (inFilter) { _list.Focus(); return true; }
                    break;
                case Keys.Enter:
                    if (inFilter) { _list.Focus(); return true; }
                    break;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            Action h = Activated;
            if (h != null) h();
        }

        // ------------------------------------------------------------ comparar pastas

        CompareResult _compare;   // null: sem comparação na tela
        bool _compareLeft;

        // A comparação que vale para este painel (null tira as marcas). left: este é o painel esquerdo dela.
        internal void SetCompare(CompareResult result, bool left)
        {
            if (_compare == null && result == null) return;
            _compare = result;
            _compareLeft = left;
            if (result == null) _list.SetCompare(null, left);
            else _list.SetCompare(delegate(Item it) { return result.Find(left, it); }, left);
            UpdateStatus();
        }

        // As linhas da comparação mudaram (um painel releu a pasta): as marcas e o resumo deste lado são refeitos.
        internal void CompareChanged()
        {
            if (_compare == null) return;
            _list.Invalidate();
            UpdateStatus();
        }

        // ------------------------------------------------------------ busca

        // Ctrl+F: busca por nome a partir da pasta aberta, descendo às subpastas, numa thread de trabalho. Os resultados
        // entram na lista conforme chegam e ela continua sendo uma lista de arquivos: selecionar, ordenar, abrir, copiar,
        // mover, excluir e arrastar valem; o que precisa de uma pasta só (colar, nova pasta, renomear, compactar) não.
        // CurrentPath continua sendo a pasta de onde a busca partiu. Esc com a busca rodando cancela e deixa o que já
        // chegou; Esc de novo (ou voltar, subir, ir para outra pasta) fecha os resultados.
        sealed class SearchSession
        {
            public SearchPattern Pattern;
            public readonly SearchProgress Progress = new SearchProgress();
            public SearchState State = SearchState.Running;
            public volatile SortOrder Order;   // a ordem da lista agora: a thread da busca prepara cada bloco nela
            public string Root;
        }

        readonly SearchBar _searchBar;
        readonly Timer _searchTimer = new Timer { Interval = Tuning.SearchProgressMs };
        SearchSession _search;                 // null: a lista mostra uma pasta
        bool _pruning, _pruneAgain;

        // A lista mostra resultados de busca (rodando ou não).
        public bool InSearch { get { return _search != null; } }
        public bool Searching { get { return _search != null && _search.State == SearchState.Running; } }

#if DEV
        // Para o condutor de teste: a linha da busca, e uma espera por pasta para a foto pegar resultados chegando.
        internal string SearchLineForTest { get { return _searchBar.Visible ? _searchBar.Info : null; } }
        internal bool SearchBoxFocused { get { return _searchBar.Box.Focused; } }
        internal string SearchBoxText { get { return _searchBar.Visible ? _searchBar.Box.Text : null; } }
        internal static volatile int SearchDelayMsForTest;
#endif

        // Abre a caixa da busca (com o texto da última, selecionado). Enter busca.
        public void BeginSearch()
        {
            if (_path.Length == 0) { Say(SearchRules.TextNotInComputer); return; }
            if (!_searchBar.Visible)
            {
                if (_search == null) _searchBar.Info = SearchRules.TextHint;
                _searchBar.Visible = true;
            }
            _searchBar.Box.Focus();
            _searchBar.Box.SelectAll();
        }

        // Busca text a partir da pasta aberta. Um texto que não serve fica na caixa, com o motivo na linha da busca.
        public void StartSearch(string text)
        {
            if (IsDisposed) return;
            if (_path.Length == 0) { Say(SearchRules.TextNotInComputer); return; }
            string error;
            SearchPattern pattern = SearchPattern.Parse(text, out error);
            _searchBar.Visible = true;
            if (_searchBar.Box.Text != (text ?? "")) _searchBar.Box.Text = text ?? "";
            if (pattern == null)
            {
                if (_search == null) _searchBar.Info = error;
                else Say(error);
                _searchBar.Box.Focus();
                return;
            }
            UiTrace.Begin("busca: começar");
            try
            {
                if (_cts != null) _cts.Cancel();   // a listagem ou a busca de antes
                var cts = new CancellationTokenSource();
                _cts = cts;
                int gen = ++_gen;
                bool fresh = _search == null;
                _loading = false;
                _refreshing = false;
                _pendingSelect = null;
                _afterLoad = null;
                EndRename();
                _refreshPending = false;
                _refreshTimer.Stop();
                StopWatcher();
                CloseFilter(false);
                if (fresh)
                {
                    // a lista deixa de ser a pasta: o que valia para ela (a comparação de pastas) termina
                    Action changed = FolderChanged;
                    if (changed != null) changed();
                }
                SetRootMode(false);
                _list.HoldSort = false;   // a ordem pode mudar com os resultados chegando
                var s = new SearchSession { Pattern = pattern, Root = _path };
                _search = s;
                _list.SearchBase = _path;
                _list.Model.SetItems(null);
                _list.Model.Apply();
                _list.Reload();
                s.Order = CurrentOrder();
                _searchTimer.Start();
                UpdateSearchLine();
                UpdateStatus();
                ILocation loc = DeviceRules.LocationOf(_path);
                string root = _path;
                bool hidden = ShowHidden;
                CancellationToken ct = cts.Token;
                _ejected = false;
                WorkGate gate = _diskWork;
                gate.Enter();
                Starter.Shared.Run(delegate
                {
                    try { SearchWork(loc, gen, root, s, hidden, ct); }
                    finally { gate.Exit(); }
                });
                _list.Focus();
            }
            finally { UiTrace.End(); }
        }

        SortOrder CurrentOrder()
        {
            return new SortOrder { Key = _list.Model.Key, Ascending = _list.Model.Ascending, KeepOrder = false, Folder = true };
        }

        // Thread de trabalho. Os achados são juntados e entregues no máximo a cada Tuning.ListRedrawMs, já ordenados.
        void SearchWork(ILocation loc, int gen, string root, SearchSession s, bool hidden, CancellationToken ct)
        {
            var batch = new List<Item>();
            bool first = true;
            int lastPost = Environment.TickCount;
            Action flush = delegate
            {
                if (batch.Count == 0) return;
                int now = Environment.TickCount;
                if (!first && unchecked(now - lastPost) < Tuning.ListRedrawMs) return;
                ListModel.Prepared b = s.Order.Prepare(batch);
                batch = new List<Item>();
                first = false;
                lastPost = now;
                Post(gen, delegate { AddSearchChunk(s, b); }, null);
            };
            bool cancelled = false;
            string failure = null;
            try
            {
                FolderSearch.Run(loc, root, s.Pattern, hidden, s.Progress,
                    delegate(IList<Item> hits) { batch.AddRange(hits); flush(); },
                    delegate
                    {
                        flush();
#if DEV
                        int wait = SearchDelayMsForTest;
                        if (wait > 0) ct.WaitHandle.WaitOne(wait);
#endif
                    }, ct);
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception ex)
            {
                Log.Error("Busca", ex);
                failure = ex.Message;
            }
            IList<string> skipped = s.Progress.SkippedPaths;
            if (skipped.Count > 0)
                Log.Info("Busca", s.Progress.FoldersSkipped + " pastas puladas em " + root + "; as primeiras: " + string.Join(" | ", skipped));
            // cancelada pelo Esc, a geração ainda é a mesma e o que já foi achado entra; trocada por outra carga, nada chega
            ListModel.Prepared rest = s.Order.Prepare(batch);
            Post(gen, delegate { FinishSearch(s, rest, cancelled, failure); }, null);
        }

        void AddSearchChunk(SearchSession s, ListModel.Prepared batch)
        {
            if (_search != s) return;
            UiTrace.Begin("busca: entrega de bloco (" + batch.Count + " itens)");
            try
            {
                _list.Model.Merge(batch);
                _list.Reload();
                UpdateStatus();
            }
            finally { UiTrace.End(); }
        }

        void FinishSearch(SearchSession s, ListModel.Prepared rest, bool cancelled, string failure)
        {
            if (_search != s) return;
            if (rest.Count > 0)
            {
                _list.Model.Merge(rest);
                _list.Reload();
            }
            s.State = cancelled ? SearchState.Cancelled : SearchState.Done;
            _searchTimer.Stop();
            UpdateSearchLine();
            UpdateStatus();
            if (failure != null) Say("A busca parou: " + failure);
            Action h = Loaded;   // a lista terminou de chegar, como no fim da listagem de uma pasta
            if (h != null) h();
        }

        void UpdateSearchLine()
        {
            SearchSession s = _search;
            if (s == null) return;
            _searchBar.Info = SearchRules.Status(s.Pattern.Text, s.State, s.Progress);
        }

        // Esc: para a busca que está rodando (o que já chegou fica na lista).
        public void CancelSearch()
        {
            SearchSession s = _search;
            if (s == null || s.State != SearchState.Running) return;
            if (_cts != null) _cts.Cancel();   // a thread da busca entrega o que tinha e FinishSearch fecha a conta
        }

        // Esc na caixa ou na lista: cancela a busca rodando; parada (ou só com a caixa aberta), fecha.
        void SearchEscape()
        {
            if (Searching) { CancelSearch(); _list.Focus(); }
            else CloseSearch();
        }

        // Tira os resultados e volta a mostrar a pasta de onde a busca partiu.
        public void CloseSearch()
        {
            if (_search == null)
            {
                bool focused = _searchBar.ContainsFocus;
                _searchBar.Visible = false;
                if (focused) _list.Focus();
                return;
            }
            Load(_path, null, false);
            _list.Focus();
        }

        // Só o estado: quem chama carrega uma pasta em seguida (Load cancela a thread da busca e troca a geração).
        void LeaveSearch()
        {
            _search = null;
            _pruneAgain = false;
            _searchTimer.Stop();
            bool focused = _searchBar.ContainsFocus;
            _searchBar.Visible = false;
            _list.SearchBase = null;
            CloseFilter(false);   // o filtro valia para os resultados
            if (focused) _list.Focus();
        }

        // "Abrir local do item" (Ctrl+Enter): vai para a pasta do resultado, com ele selecionado.
        public void ShowInFolder()
        {
            if (_search == null) return;
            IList<Item> sel = Selection;
            Item it = sel.Count == 1 ? sel[0] : _list.FocusedItemOrNull;
            if (it == null) { Say(SearchRules.TextPickOne); return; }
            string dir = SearchRules.FolderOf(it);
            if (string.IsNullOrEmpty(dir)) { Say(SearchRules.TextPickOne); return; }
            Go(Clean(dir), it.Path);
        }

        // Depois de uma operação de arquivo (mover, excluir, desfazer): os resultados que não existem mais saem da lista.
        // A consulta ao disco roda fora da thread da interface; os itens que ficam são os mesmos objetos, e a seleção
        // segue com eles. Uma lista maior que Tuning.SearchPruneMax, ou de um aparelho, não é conferida (Ctrl+R busca de novo).
        internal void SearchPrune()
        {
            SearchSession s = _search;
            if (s == null) return;
            if (_pruning) { _pruneAgain = true; return; }
            if (DevicePath.Is(_path)) return;
            Item[] items = _list.Model.AllItems();
            if (items.Length == 0 || items.Length > Tuning.SearchPruneMax) return;
            ILocation loc = DeviceRules.LocationOf(_path);
            int gen = _gen;
            _pruning = true;
            Starter.Shared.Run(delegate
            {
                var gone = new HashSet<Item>();
                foreach (Item it in items)
                {
                    try { if (loc.Stat(it.Path) == null) gone.Add(it); }
                    catch (Exception) { }   // sem resposta: fica na lista
                }
                Post(gen, delegate
                {
                    _pruning = false;
                    if (_search != s) return;
                    if (gone.Count > 0)
                    {
                        var kept = new List<Item>();
                        foreach (Item it in _list.Model.AllItems())
                            if (!gone.Contains(it)) kept.Add(it);
                        _list.Model.Replace(CurrentOrder().Prepare(kept));
                        _list.Reload();
                        UpdateStatus();
                    }
                    if (_pruneAgain)
                    {
                        _pruneAgain = false;
                        SearchPrune();
                    }
                }, delegate { _pruning = false; });
            });
        }

        // ------------------------------------------------------------ linha de estado

#if DEV
        internal string StatusTextForTest { get { return _status.Message; } }
#endif

        void StatusSoon()
        {
            if (!_statusTimer.Enabled) _statusTimer.Start();
        }

        void UpdateStatus()
        {
            UiTrace.Begin("linha de estado");
            try { UpdateStatusNow(); }
            finally { UiTrace.End(); }
        }

        // Ler a seleção custa uma mensagem ao controle por linha: com dezenas de milhares de selecionados (e não todos)
        // a soma dos tamanhos prendia a interface por mais de 100 ms. A contagem sai na hora; acima de
        // Tuning.StatusSumMax a soma é feita em fatias e o tamanho entra no texto quando ela termina.
        Timer _sumTimer;
        int _sumRow, _sumVersion;
        long _sumSize;
        bool _sumFiles;

        void UpdateStatusNow()
        {
            if (_sumTimer != null) _sumTimer.Stop();
            ListModel m = _list.Model;
            int count = 0;
            long size = 0;
            bool files = false;
            if (!(_loading && !_refreshing && m.Count == 0))
            {
                count = _list.SelectedCount;
                if (count > 0 && (count <= Tuning.StatusSumMax || count == m.Count))
                {
                    foreach (Item it in _list.SelectedItemsList)   // tudo selecionado: sem perguntar ao controle
                        if (!it.IsDir) { size += Math.Max(0, it.Size); files = true; }
                }
                else if (count > 0)
                {
                    _sumRow = 0;
                    _sumSize = 0;
                    _sumFiles = false;
                    _sumVersion = _list.ListVersion;
                    if (_sumTimer == null)
                    {
                        _sumTimer = new Timer { Interval = 1 };
                        _sumTimer.Tick += delegate { SumSlice(); };
                    }
                    _sumTimer.Start();
                }
            }
            ShowStatus(count, size, files);
        }

        void SumSlice()
        {
            UiTrace.Begin("linha de estado: soma em fatias");
            try
            {
                // A seleção mudou e a linha de estado já vai ser refeita: esta soma não vale mais. A lista foi trocada sem
                // esse aviso: recomeça agora, com a lista nova.
                if (_statusTimer.Enabled)
                {
                    _sumTimer.Stop();
                    return;
                }
                if (_list.ListVersion != _sumVersion)
                {
                    UpdateStatusNow();
                    return;
                }
                if (!_list.SumSelected(ref _sumRow, ref _sumSize, ref _sumFiles, Tuning.StatusSliceMs)) return;
                _sumTimer.Stop();
                ShowStatus(_list.SelectedCount, _sumSize, _sumFiles);
            }
            finally { UiTrace.End(); }
        }

        void ShowStatus(int count, long size, bool files)
        {
            ListModel m = _list.Model;
            string text;
            if (_loading && !_refreshing && m.Count == 0) text = "Carregando…";
            else
            {
                if (count > 0)
                {
                    text = Format.Count(count) + (count == 1 ? " selecionado" : " selecionados");
                    if (files) text += " · " + Format.Size(size);
                }
                else text = Format.Count(m.Count) + (m.Count == 1 ? " item" : " itens");
                if (_loading && !_refreshing) text += " · carregando…";
                else if (_compare != null) text += " · " + _compare.SideNote(_compareLeft);
            }
            if (_search != null) text += " · resultados da busca";
            else if (_path.Length > 0 && _free >= 0) text += " · " + Format.Size(_free) + " livres";
            _status.Message = text;
        }

        // ------------------------------------------------------------ apoio

        // Chega na thread da interface só se a carga gen ainda for a atual; senão dropped (se houver) roda.
        void Post(int gen, Action a, Action dropped)
        {
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (gen != _gen || IsDisposed) { if (dropped != null) dropped(); return; }
                    UiTrace.Begin("painel: entrega da listagem");
                    try { a(); }
                    finally { UiTrace.End(); }
                });
            }
            catch (InvalidOperationException)
            {
                // a janela fechou no meio do caminho
                if (dropped != null) dropped();
            }
        }

        void Say(string message)
        {
            var form = FindForm() as MainForm;
            if (form != null) form.Status(message);
        }

        static bool SamePath(string a, string b)
        {
            if (a == null || b == null) return a == b;
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // Texto da caixa de endereço: relativo vale a partir da pasta atual.
        string Resolve(string text)
        {
            string s = (text ?? "").Trim().Trim('"').Trim().Replace('/', '\\');
            if (s.Length == 0 || string.Equals(s, AddressBar.ComputerName, StringComparison.OrdinalIgnoreCase)) return "";
            bool rooted = (s.Length >= 2 && s[1] == ':') || s.StartsWith(@"\\") || DevicePath.Is(s);
            if (rooted) return s;
            if (_path.Length == 0)
            {
                // em "Este Computador" não há pasta atual: só vale o nome de uma unidade da lista; nunca a pasta do processo
                if (_roots != null)
                    foreach (RootEntry r in _roots.Values)
                        if (string.Equals(r.Label, s, StringComparison.OrdinalIgnoreCase)) return r.Path;
                return null;
            }
            // "\x": a raiz da unidade atual
            if (s[0] == '\\')
            {
                string root = DriveRoot(_path);
                return root != null ? root + s.TrimStart('\\') : null;
            }
            return PathUtil.Combine(_path, s);
        }

        void NavigateText(string text)
        {
            text = text ?? "";
            string path = Resolve(text);
            if (path == null)
            {
                Say("Não foi possível abrir " + text.Trim() + ": digite o caminho completo, começando pela unidade (por exemplo C:\\)");
                _list.Focus();
                return;
            }
            Navigate(path);
            _list.Focus();
        }

        // "c:" → "C:\"; sem barra no fim, menos na raiz.
        static string Clean(string path)
        {
            string s = (path ?? "").Trim();
            if (s.Length == 0) return "";
            if (DevicePath.Is(s)) return DevicePath.Clean(s);
            if (s.Length >= 2 && s[1] == ':') s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            if (s.Length == 2 && s[1] == ':') return s + "\\";
            if (s.Length > 3 && s.EndsWith("\\"))
            {
                s = s.TrimEnd('\\');
                if (s.Length == 2 && s[1] == ':') s += "\\";
            }
            return s;
        }

        // ------------------------------------------------------------ tema e desenho

        public void ApplyTheme(Color surface) { BackColor = Theme.P.Address; Invalidate(); }
        public Color Surface { get { return Theme.P.Address; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_highlighted)
                using (var b = new SolidBrush(Theme.P.Blue)) e.Graphics.FillRectangle(b, 0, 0, Width, Padding.Top);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _list.Focus();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _gen++;
                _usbGen++;
                if (_cts != null) _cts.Cancel();
                StopWatcher();
                _statusTimer.Dispose();
                _searchTimer.Dispose();
                if (_sumTimer != null) _sumTimer.Dispose();
                _refreshTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------ peças

        // Caixa de filtro no rodapé do painel.
        sealed class FilterBar : PControl
        {
            public readonly TextBox Box;

            public FilterBar()
            {
                BackColor = Theme.P.Address;
                Box = new PTextBox(Theme.F(9.5f)) { BorderStyle = BorderStyle.None, BackColor = Theme.P.Input, ForeColor = Theme.P.Text };
                Controls.Add(Box);
                Height = Theme.S(38);
            }

            Rectangle Field { get { return new Rectangle(Theme.S(8), Theme.S(5), Math.Max(0, Width - Theme.S(16)), Height - Theme.S(10)); } }

            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                Rectangle f = Field;
                int h = Box.PreferredHeight;
                Box.Bounds = new Rectangle(f.X + Theme.S(30), f.Y + (f.Height - h) / 2, Math.Max(0, f.Width - Theme.S(40)), h);
            }

            public override void ApplyTheme(Color surface) { BackColor = Theme.P.Address; Invalidate(); }
            public override Color Surface { get { return Theme.P.Input; } }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Palette p = Theme.P;
                g.Clear(BackColor);
                using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, 0, Width, 0);
                Theme.Hq(g);
                Rectangle f = Field;
                var r = new RectangleF(f.X + 0.5f, f.Y + 0.5f, f.Width - 1, f.Height - 1);
                Theme.FillRound(g, p.Input, r, Theme.Sf(6));
                Theme.DrawRound(g, p.Blue, r, Theme.Sf(6), Theme.Sf(1.5f));
                Theme.Glyph(g, G.Search, 10f, p.Text2, new Rectangle(f.X + Theme.S(6), f.Y, Theme.S(20), f.Height));
            }
        }

        // Caixa da busca, abaixo da barra de endereço: o campo e, embaixo dele, a linha da busca (resultados, pastas vistas
        // e puladas).
        sealed class SearchBar : PControl
        {
            public readonly EditBox Box;
            public Action CloseClicked;
            string _info = "";

            public string Info
            {
                get { return _info; }
                set
                {
                    value = value ?? "";
                    if (value == _info) return;
                    _info = value;
                    Invalidate();
                }
            }

            public SearchBar()
            {
                BackColor = Theme.P.Address;
                Box = new EditBox { Font = Theme.F(9.5f), BorderStyle = BorderStyle.None, BackColor = Theme.P.Input, ForeColor = Theme.P.Text };
                Controls.Add(Box);
                Height = Theme.S(60);
            }

            Rectangle Field { get { return new Rectangle(Theme.S(8), Theme.S(6), Math.Max(0, Width - Theme.S(16)), Theme.S(28)); } }
            Rectangle CloseRect { get { Rectangle f = Field; return new Rectangle(f.Right - Theme.S(28), f.Y, Theme.S(28), f.Height); } }

            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                if (Box == null) return;
                Rectangle f = Field;
                int h = Box.PreferredHeight;
                Box.Bounds = new Rectangle(f.X + Theme.S(30), f.Y + (f.Height - h) / 2, Math.Max(0, f.Width - Theme.S(62)), h);
            }

            public override void ApplyTheme(Color surface) { BackColor = Theme.P.Address; Invalidate(); }
            public override Color Surface { get { return Theme.P.Input; } }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                if (CloseRect.Contains(e.Location)) { Action h = CloseClicked; if (h != null) h(); }
                else Box.Focus();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Palette p = Theme.P;
                g.Clear(BackColor);
                using (var pen = new Pen(p.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
                Theme.Hq(g);
                Rectangle f = Field;
                var r = new RectangleF(f.X + 0.5f, f.Y + 0.5f, f.Width - 1, f.Height - 1);
                Theme.FillRound(g, p.Input, r, Theme.Sf(6));
                Theme.DrawRound(g, p.Blue, r, Theme.Sf(6), Theme.Sf(1.5f));
                Theme.Glyph(g, G.Search, 10f, p.Text2, new Rectangle(f.X + Theme.S(6), f.Y, Theme.S(20), f.Height));
                Theme.Glyph(g, G.Close, 8f, p.Text2, CloseRect);
                Theme.Text(g, _info, Theme.F(9f), p.Text2,
                    new Rectangle(Theme.S(10), f.Bottom + Theme.S(3), Math.Max(0, Width - Theme.S(20)), Math.Max(0, Height - f.Bottom - Theme.S(5))),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        // Caixa da edição do nome, por cima da célula do nome (filha da lista).
        sealed class NameEditor : PControl
        {
            public readonly EditBox Box;

            public NameEditor()
            {
                BackColor = Theme.P.CardHi;   // a linha em edição está selecionada
                Box = new EditBox { Font = Theme.F(9.5f), BorderStyle = BorderStyle.None, BackColor = Theme.P.Input, ForeColor = Theme.P.Text };
                Controls.Add(Box);
            }

            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                if (Box == null) return;
                int h = Box.PreferredHeight;
                Box.Bounds = new Rectangle(Theme.S(6), (Height - h) / 2, Math.Max(0, Width - Theme.S(12)), h);
            }

            public override void ApplyTheme(Color surface) { BackColor = Theme.P.CardHi; Invalidate(); }
            public override Color Surface { get { return Theme.P.Input; } }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                Theme.Hq(g);
                var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                Theme.FillRound(g, Theme.P.Input, r, Theme.Sf(4));
                Theme.DrawRound(g, Theme.P.Blue, r, Theme.Sf(4), Theme.Sf(1.5f));
            }
        }

        // Enter e Esc são da caixa: chegam aqui antes do painel e da janela.
        sealed class EditBox : PTextBox
        {
            public Action Confirm, Cancel;

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData == Keys.Enter && Confirm != null) { Confirm(); return true; }
                if (keyData == Keys.Escape && Cancel != null) { Cancel(); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }
        }

        // Linha de estado do painel.
        sealed class PaneStatus : PControl
        {
            string _message = "";

            public string Message
            {
                get { return _message; }
                set
                {
                    value = value ?? "";
                    if (value == _message) return;
                    _message = value;
                    Invalidate();
                }
            }

            bool _active;

            // O painel é o ativo: o rodapé acompanha o cartão da lista (o claro no ativo, o apagado no outro).
            public bool Active
            {
                get { return _active; }
                set
                {
                    if (_active == value) return;
                    _active = value;
                    BackColor = CardNow;
                    Invalidate();
                }
            }

            Color CardNow { get { return _active ? Theme.P.Card : Theme.P.CardDim; } }

            public PaneStatus()
            {
                BackColor = CardNow;
                Height = Theme.S(26);
            }

            public override void ApplyTheme(Color surface) { BackColor = CardNow; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                using (var pen = new Pen(Theme.P.Border)) g.DrawLine(pen, 0, 0, Width, 0);
                Theme.Text(g, _message, Theme.F(9f), Theme.P.Text2,
                    new Rectangle(Theme.S(10), 1, Width - Theme.S(20), Height - 1),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
        }

#if DEV
        // Meta M5: primeira pintura com linhas, lista completa ordenada, rolar até o fim, ordenar por data,
        // Reload com seleção pequena, selecionar tudo e Reload com tudo selecionado.
        // Cada medida vai na sua mensagem da interface, pela batida de um relógio: as cinco seguidas dentro da entrega da
        // listagem somavam 145 a 170 ms numa mensagem só (medido em 12/12), e o vigia da M2 acusava uma travada que era
        // do medidor. Um BeginInvoke atrás do outro não serve: o Windows Forms atende na mesma mensagem todos os pedidos
        // que o mesmo controle tem na fila, inclusive os que chegam enquanto ele atende.
        void Measure(long firstMs, long fullMs)
        {
            FileList list = _list;
            ListModel m = list.Model;
            int n = m.Count;
            if (n == 0) return;
            int gen = _gen;
            long scrollMs = 0, sortApplyMs = 0, sortMs = 0, reloadSmallMs = 0, selectAllMs = 0, snapshotMs = 0, reloadAllMs = 0;
            int selected = 0;
            bool keptSel = false;
            var steps = new List<Action>();
            steps.Add(delegate
            {
                Stopwatch sw = Stopwatch.StartNew();
                list.EnsureVisible(n - 1);
                list.Update();
                scrollMs = sw.ElapsedMilliseconds;
            });
            steps.Add(delegate
            {
                // o mesmo que o primeiro clique no cabeçalho "Data de modificação"
                Stopwatch sw = Stopwatch.StartNew();
                m.Key = SortKey.Modified;
                m.Ascending = false;
                m.Apply();
                sortApplyMs = sw.ElapsedMilliseconds;
                list.Reload();
                list.Update();
                sortMs = sw.ElapsedMilliseconds;
            });
            steps.Add(delegate
            {
                list.SelectByName(m[n / 2].Name);
                m.Apply();
                Stopwatch sw = Stopwatch.StartNew();
                list.Reload();
                reloadSmallMs = sw.ElapsedMilliseconds;
                list.Update();
                keptSel = list.SelectedItemsList.Count == 1 && list.FocusedItemOrNull != null;
            });
            steps.Add(delegate
            {
                Stopwatch sw = Stopwatch.StartNew();
                list.SelectAll();
                list.Update();
                selectAllMs = sw.ElapsedMilliseconds;
                sw.Restart();
                selected = list.SelectedItemsList.Count;
                snapshotMs = sw.ElapsedMilliseconds;
            });
            steps.Add(delegate
            {
                m.Apply();
                Stopwatch sw = Stopwatch.StartNew();
                list.Reload();
                reloadAllMs = sw.ElapsedMilliseconds;
                list.Update();
                string line = "itens " + n + " | primeira pintura " + firstMs + " ms | lista completa ordenada " + fullMs +
                    " ms | rolar ao fim " + scrollMs + " ms | ordenar por data " + sortMs + " ms (Apply " + sortApplyMs +
                    " ms) | Reload com 1 selecionado " + reloadSmallMs + " ms (seleção mantida: " + (keptSel ? "sim" : "não") +
                    ") | selecionar tudo " + selectAllMs + " ms | SelectedItemsList " + selected + " em " + snapshotMs +
                    " ms | Reload com tudo selecionado " + reloadAllMs + " ms";
                Say("M5: " + line);
                Starter.Shared.Run(delegate { Log.Info("M5", line); });
            });
            int at = 0;
            Measuring = true;
            var tick = new Timer { Interval = 1 };
            tick.Tick += delegate
            {
                // a pasta mudou ou a lista foi trocada no meio: a medição não vale mais
                bool stop = IsDisposed || gen != _gen || m.Count != n;
                if (!stop)
                {
                    // um passo que lança encerra a medição: sem isto o relógio seguiria batendo e o condutor esperando
                    try
                    {
                        steps[at++]();
                        stop = at >= steps.Count;
                    }
                    catch (Exception ex)
                    {
                        stop = true;
                        Say("M5: a medição falhou no passo " + at + ": " + ex.Message);
                        Starter.Shared.Run(delegate { Log.Error("M5", ex); });
                    }
                }
                if (!stop) return;
                tick.Dispose();
                Measuring = false;
            };
            tick.Start();
        }

        // Para o condutor de teste: a medição da meta M5 ainda não terminou.
        internal bool Measuring;
#endif
    }
}
