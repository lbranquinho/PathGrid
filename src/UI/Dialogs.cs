using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace PathGrid.UI
{
    public static class Dialogs
    {
        // Condutor de teste: chamado quando a janela de detalhes ou a de opções aparece.
        internal static Action<Form> Shown;

        internal static void RaiseShown(Form f)
        {
            Action<Form> a = Shown;
            if (a != null) a(f);
        }

        // Edita DestDir, Policy e Verify. false: cancelado, e a especificação fica como veio.
        public static bool CopyOptions(IWin32Window owner, JobSpec spec)
        {
            using (var f = new CopyOptionsForm(spec))
                return f.ShowDialog(owner) == DialogResult.OK;
        }

        // Renomear em lote: as regras e a prévia. Devolve os pares nome antigo, nome novo a aplicar, ou null se cancelado.
        // items: a seleção na ordem da tela; others: os nomes à vista na pasta.
        public static List<KeyValuePair<string, string>> BatchRename(IWin32Window owner, IList<Item> items, IList<string> others)
        {
            using (var f = new BatchRenameForm(items, others))
                return f.ShowDialog(owner) == DialogResult.OK ? f.Pairs : null;
        }

        // As opções do programa. place e install dizem onde "abrir pastas com o PathGrid" mexe e qual é a pasta de
        // instalação; exe é este executável.
        public static void Options(IWin32Window owner, DefaultPlace place, InstallPlace install, string exe)
        {
            using (var f = new OptionsForm(place, install, exe))
                f.ShowDialog(owner);
        }

        // Conflitos, erros e resumo de um trabalho. As decisões valem na hora; ao fechar, o trabalho volta à fila uma vez
        // se algo foi decidido ou recolocado.
        public static void JobDetails(IWin32Window owner, Job job, CopyQueue queue)
        {
            if (job == null || queue == null) return;
            using (var f = new JobDetailsForm(job, queue))
                f.ShowDialog(owner);
        }

        // Pergunta antes de algo que não pode ser desfeito. O botão que já vem com o foco é o que não faz nada.
        public static bool Confirm(IWin32Window owner, string title, string text, string okLabel)
        {
            return Confirm(owner, title, text, okLabel, "Cancelar");
        }

        // cancelLabel: o botão que não faz nada, que já vem com o foco.
        public static bool Confirm(IWin32Window owner, string title, string text, string okLabel, string cancelLabel)
        {
            return Confirm(owner, title, text, okLabel, cancelLabel, null);
        }

        // shown recebe a pergunta antes de ela aparecer: quem chama pode fechá-la (DialogResult) se a resposta deixar de
        // importar enquanto ela está aberta.
        public static bool Confirm(IWin32Window owner, string title, string text, string okLabel, string cancelLabel, Action<Form> shown)
        {
            using (var f = new ConfirmForm(title, text, okLabel, cancelLabel, null))
            {
                if (shown != null) shown(f);
                return f.ShowDialog(owner) == DialogResult.OK;
            }
        }

        // Uma pergunta com uma terceira saída (extraLabel), que não é o botão de perigo nem o que não faz nada.
        // DialogResult.OK, DialogResult.Retry (a terceira) ou DialogResult.Cancel.
        public static DialogResult Confirm3(IWin32Window owner, string title, string text, string okLabel, string extraLabel, string cancelLabel)
        {
            using (var f = new ConfirmForm(title, text, okLabel, cancelLabel, extraLabel))
            {
                DialogResult r = f.ShowDialog(owner);
                return r == DialogResult.OK || r == DialogResult.Retry ? r : DialogResult.Cancel;
            }
        }

        sealed class ConfirmForm : Form
        {
            readonly PButton _ok, _cancel, _extra;
            readonly Label _text;

            public ConfirmForm(string title, string text, string okLabel, string cancelLabel, string extraLabel)
            {
                Text = title;
                Font = Theme.F(9.5f);
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = MinimizeBox = false;
                ShowInTaskbar = false;
                ShowIcon = false;
                StartPosition = FormStartPosition.CenterParent;
                KeyPreview = true;
                BackColor = Theme.P.Card;

                _ok = UI.Btn(okLabel, BtnKind.Danger, null, delegate { DialogResult = DialogResult.OK; });
                _cancel = UI.Btn(cancelLabel, BtnKind.Secondary, null, delegate { DialogResult = DialogResult.Cancel; });
                if (extraLabel != null) _extra = UI.Btn(extraLabel, BtnKind.Secondary, null, delegate { DialogResult = DialogResult.Retry; });
                int pad = Theme.S(20), width = Theme.S(440), glyph = Theme.S(32);
                // com três botões a janela alarga até eles caberem
                if (_extra != null) width = Math.Max(width, 2 * pad + _ok.PreferredWidth + _extra.PreferredWidth + _cancel.PreferredWidth + 2 * Theme.S(8));
                int textW = width - 2 * pad - glyph - Theme.S(8);
                _text = UI.Para(text ?? "", 10f, null, textW);
                _text.Location = new Point(pad + glyph + Theme.S(8), pad);
                _text.Width = textW;
                _text.Height = Math.Max(_text.Height, glyph);
                Controls.Add(_text);

                int bh = Theme.S(34), y = _text.Bottom + Theme.S(20);
                _cancel.Bounds = new Rectangle(width - pad - _cancel.PreferredWidth, y, _cancel.PreferredWidth, bh);
                int right = _cancel.Left;
                if (_extra != null)
                {
                    _extra.Bounds = new Rectangle(right - Theme.S(8) - _extra.PreferredWidth, y, _extra.PreferredWidth, bh);
                    right = _extra.Left;
                    Controls.Add(_extra);
                    _extra.TabIndex = 1;
                }
                _ok.Bounds = new Rectangle(right - Theme.S(8) - _ok.PreferredWidth, y, _ok.PreferredWidth, bh);
                Controls.Add(_ok);
                Controls.Add(_cancel);
                _ok.TabIndex = 2;
                _cancel.TabIndex = 0;
                ClientSize = new Size(width, y + bh + pad);
                Theme.Restyle(this, Theme.P.Card);
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                Theme.ApplyWindow(this);
            }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                _cancel.Focus();
            }

            protected override bool ProcessDialogKey(Keys keyData)
            {
                switch (keyData)
                {
                    case Keys.Escape:
                        DialogResult = DialogResult.Cancel;
                        return true;
                    case Keys.Enter:
                        // Enter vale para o botão com o foco; sem nenhum focado, não exclui
                        DialogResult = _ok.Focused ? DialogResult.OK : _extra != null && _extra.Focused ? DialogResult.Retry : DialogResult.Cancel;
                        return true;
                    case Keys.Left:
                    case Keys.Right:
                        {
                            // na ordem da tela: perigo, a terceira saída, o que não faz nada
                            var row = new List<Control> { _ok };
                            if (_extra != null) row.Add(_extra);
                            row.Add(_cancel);
                            int at = row.FindIndex(delegate(Control c) { return c.Focused; });
                            if (at < 0) at = row.Count - 1;
                            row[(at + (keyData == Keys.Left ? row.Count - 1 : 1)) % row.Count].Focus();
                            return true;
                        }
                }
                return base.ProcessDialogKey(keyData);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                int pad = Theme.S(20);
                Theme.Glyph(e.Graphics, G.Warn, 18f, Theme.P.Warn, new Rectangle(pad, pad, Theme.S(32), Theme.S(32)));
            }
        }
    }

    // Janela de detalhes de um trabalho que terminou com algo a decidir: abas Conflitos, Erros e Resumo. As listas mostram
    // o que estava pendente ao abrir e depois de cada ação (ou de uma passada nova); cada botão age só sobre as linhas
    // selecionadas no clique. A Lixeira de cada destino é perguntada fora da thread da interface; até a resposta, os
    // botões de substituir esperam. Os avisos do trabalho chegam de outra thread e só postam (BeginInvoke).
    internal sealed class JobDetailsForm : Form
    {
        const string TextReplaceTitle = "Substituir";

        readonly Job _job;
        readonly JobDecisions _decisions;
        readonly TabStrip _tabs = new TabStrip();
        readonly Panel[] _pages = { new Panel(), new Panel(), new Panel() };
        readonly GridList _conflictList = new GridList(), _errorList = new GridList();
        readonly SummaryView _summary = new SummaryView();
        readonly PButton _replace, _skip, _keepBoth, _newer, _selectAll, _retry, _admin, _dismiss, _close;
        readonly Label _note;
        readonly Timer _timer = new Timer { Interval = Tuning.DetailsRefreshMs };
        readonly Dictionary<string, bool> _bin = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _asking = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Action _onState;
        List<Conflict> _conflicts = new List<Conflict>();
        List<ItemError> _errors = new List<ItemError>();
        JobState _state;
        string _message;   // o motivo da última ação recusada
        string _adminSaid;   // o que a última repetição como administrador respondeu (para o condutor de teste)
        bool _closed, _listening;

        public JobDetailsForm(Job job, CopyQueue queue)
        {
            _job = job;
            _decisions = new JobDecisions(job, queue);
            Text = DetailsRules.WindowTitle(job.Title);
            Font = Theme.F(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            BackColor = Theme.P.Card;
            ClientSize = new Size(Theme.S(900), Theme.S(540));
            MinimumSize = new Size(Theme.S(820), Theme.S(420));

            _conflictList.Columns.Add(new GridColumn { Title = "Nome", Main = true, Path = true });
            _conflictList.Columns.Add(new GridColumn { Group = "Origem", Title = "Tamanho", Width = 84, Right = true });
            _conflictList.Columns.Add(new GridColumn { Group = "Origem", Title = "Data", Width = 128 });
            _conflictList.Columns.Add(new GridColumn { Group = "Destino", Title = "Tamanho", Width = 84, Right = true });
            _conflictList.Columns.Add(new GridColumn { Group = "Destino", Title = "Data", Width = 128 });
            _conflictList.Columns.Add(new GridColumn { Title = "Mais novo", Width = 96 });
            _conflictList.EmptyText = "Nenhum conflito pendente.";
            _conflictList.SelectionChanged += delegate { UpdateButtons(); };
            _errorList.Columns.Add(new GridColumn { Title = "Nome", Width = 320, Main = true, Path = true });
            _errorList.Columns.Add(new GridColumn { Title = "Motivo" });
            _errorList.EmptyText = "Nenhum erro pendente.";
            _errorList.Selectable = false;   // tentar de novo e ignorar valem para a lista toda
            _errorList.RowTip = delegate(int i)
            {
                return _errors != null && i < _errors.Count ? DetailsRules.Tip(DetailsRules.Line(_errors[i], _job.Spec.DestDir)) : null;
            };

            _replace = UI.Btn("Substituir", BtnKind.Secondary, null, delegate { Act(ConflictChoice.Replace); });
            _skip = UI.Btn("Pular", BtnKind.Secondary, null, delegate { Act(ConflictChoice.Skip); });
            _keepBoth = UI.Btn("Manter os dois", BtnKind.Secondary, null, delegate { Act(ConflictChoice.KeepBoth); });
            _newer = UI.Btn("Substituir se for mais novo", BtnKind.Secondary, null, delegate { Act(ConflictChoice.ReplaceIfNewer); });
            _selectAll = UI.Btn("Selecionar todos", BtnKind.Ghost, null, delegate { _conflictList.SelectAll(); _conflictList.Focus(); });
            _retry = UI.Btn("Tentar de novo", BtnKind.Primary, null, delegate { Retry(); });
            _admin = UI.Btn(ElevatedRetry.TextLabel, BtnKind.Secondary, null, delegate { RetryAsAdmin(); });
            _dismiss = UI.Btn("Ignorar", BtnKind.Secondary, null, delegate { Dismiss(); });
            _close = UI.Btn("Fechar", BtnKind.Secondary, null, delegate { Close(); });
            _note = UI.L("", 9.5f, "warn", false);
            _note.AutoEllipsis = true;

            _pages[0].Controls.AddRange(new Control[] { _conflictList, _replace, _skip, _keepBoth, _newer, _selectAll });
            _pages[1].Controls.AddRange(new Control[] { _errorList, _retry, _admin, _dismiss });
            _pages[2].Controls.Add(_summary);
            Controls.Add(_tabs);
            Controls.AddRange(_pages);
            Controls.Add(_note);
            Controls.Add(_close);
            _tabs.TabIndex = 0;
            for (int i = 0; i < _pages.Length; i++) _pages[i].TabIndex = 1 + i;
            _close.TabIndex = 9;

            _tabs.SelectedChanged += delegate { ShowPage(); };
            Layout += delegate { DoLayout(); };
            _timer.Tick += delegate { Tick(); };
            _onState = OnJobState;
            Theme.Restyle(this, Theme.P.Card);

            Reload(false);
            _tabs.Selected = (int)DetailsRules.FirstTab(_conflicts.Count, _errors.Count);
            ShowPage();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyWindow(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _job.StateChanged += _onState;
            _listening = true;
            _timer.Start();
            Reload(false);   // o que mudou entre criar e mostrar, e agora com a janela pronta para receber a Lixeira
            FocusPage();
            Dialogs.RaiseShown(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closed = true;
            _timer.Stop();
            if (_listening) _job.StateChanged -= _onState;
            _decisions.Finish();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }

        // Thread do trabalho: só posta.
        void OnJobState()
        {
            if (_closed) return;
            try { BeginInvoke((Action)delegate { if (!_closed && !IsDisposed) Reload(false); }); }
            catch (InvalidOperationException) { }   // a janela fechou no meio do caminho
        }

        // O relógio relê o resumo; uma mudança de estado que o aviso não trouxe relê tudo.
        void Tick()
        {
            if (_closed) return;
            JobProgress p = _job.Snapshot();
            if (p.State != _state) Reload(false);
            else _summary.SetLines(DetailsRules.Summary(_job.Spec.Kind, p));
        }

        // keepMessage: fica o motivo da ação que acabou de ser recusada.
        void Reload(bool keepMessage)
        {
            if (!keepMessage) _message = null;
            JobProgress p = _job.Snapshot();
            _state = p.State;
            var keep = new HashSet<Conflict>();
            foreach (int i in _conflictList.SelectedIndices)
                if (i < _conflicts.Count) keep.Add(_conflicts[i]);
            _conflicts = new List<Conflict>(_job.PendingConflicts);
            _errors = new List<ItemError>(_job.PendingErrors);
            string dir = _job.Spec.DestDir;

            var rows = new List<string[]>(_conflicts.Count);
            var selected = new List<int>();
            for (int i = 0; i < _conflicts.Count; i++)
            {
                ConflictLine l = DetailsRules.Line(_conflicts[i], dir);
                rows.Add(new[] { l.Name, l.SourceSize, l.SourceDate, l.DestSize, l.DestDate, l.Newer });
                if (keep.Contains(_conflicts[i])) selected.Add(i);
            }
            _conflictList.SetRows(rows, selected);
            var errorRows = new List<string[]>(_errors.Count);
            foreach (ItemError err in _errors)
            {
                ErrorLine l = DetailsRules.Line(err, dir);
                errorRows.Add(new[] { l.Name, l.Reason });
            }
            _errorList.SetRows(errorRows, null);
            _tabs.SetTitles(new[]
            {
                DetailsRules.TabTitle(DetailsTab.Conflicts, _conflicts.Count),
                DetailsRules.TabTitle(DetailsTab.Errors, _errors.Count),
                DetailsRules.TabTitle(DetailsTab.Summary, 0)
            });
            _summary.SetLines(DetailsRules.Summary(_job.Spec.Kind, p));
            if (IsHandleCreated) AskBin();
            UpdateButtons();
        }

        // A Lixeira de cada destino ainda sem resposta, uma vez por caminho, fora da thread da interface.
        void AskBin()
        {
            ILocation dest = _job.Spec.Dest;
            if (dest == null) return;
            var ask = new List<string>();
            foreach (Conflict c in _conflicts)
                if (!_bin.ContainsKey(c.DestPath) && _asking.Add(c.DestPath)) ask.Add(c.DestPath);
            if (ask.Count == 0) return;
            Starter.Shared.Run(delegate
            {
                var answers = new bool[ask.Count];
                for (int i = 0; i < ask.Count; i++)
                {
                    try { answers[i] = dest.CanRecycle(ask[i]); }
                    catch (Exception) { answers[i] = false; }   // na dúvida, sem Lixeira: o aviso aparece
                }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        for (int i = 0; i < ask.Count; i++)
                        {
                            _bin[ask[i]] = answers[i];
                            _asking.Remove(ask[i]);
                        }
                        if (!_closed) UpdateButtons();
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        bool BinKnown(List<int> selected)
        {
            foreach (int i in selected)
                if (!_bin.ContainsKey(_conflicts[i].DestPath)) return false;
            return true;
        }

        void UpdateButtons()
        {
            List<int> sel = _conflictList.SelectedIndices;
            bool known = BinKnown(sel);
            DetailsActions a = DetailsRules.Enabled(_state, _conflicts.Count, sel.Count, known, _errors.Count);
            // com a cópia elevada mexendo nos itens, nada se decide; só selecionar
            bool admin = ElevatedRetry.IsBusy(_job);
            if (admin) a &= DetailsActions.SelectAll;
            _admin.Enabled = ElevatedRetry.CanOffer(_state, _errors, admin);
            _replace.Enabled = (a & DetailsActions.Replace) != 0;
            _newer.Enabled = (a & DetailsActions.ReplaceIfNewer) != 0;
            _skip.Enabled = (a & DetailsActions.Skip) != 0;
            _keepBoth.Enabled = (a & DetailsActions.KeepBoth) != 0;
            _selectAll.Enabled = (a & DetailsActions.SelectAll) != 0;
            _retry.Enabled = (a & DetailsActions.Retry) != 0;
            _dismiss.Enabled = (a & DetailsActions.Dismiss) != 0;
            string note = admin ? ElevatedRetry.TextRunning : _message ?? DetailsRules.Note(_state, _conflicts.Count, _errors.Count);
            if (note == null && sel.Count > 0 && !known && _tabs.Selected == (int)DetailsTab.Conflicts) note = DetailsRules.TextCheckingBin;
            _note.Text = note ?? "";
        }

        // Os conflitos selecionados agora. Substituir onde não há Lixeira pergunta antes.
        void Act(ConflictChoice choice)
        {
            var picked = new List<Conflict>();
            foreach (int i in _conflictList.SelectedIndices) picked.Add(_conflicts[i]);
            if (picked.Count == 0) return;
            if (RefusedWhileClosing()) return;
            if (choice == ConflictChoice.Replace || choice == ConflictChoice.ReplaceIfNewer)
            {
                var can = new List<bool>(picked.Count);
                foreach (Conflict c in picked)
                {
                    bool one;
                    if (!_bin.TryGetValue(c.DestPath, out one)) return;   // o botão nem estaria ligado
                    can.Add(one);
                }
                if (DetailsRules.NeedsBinWarning(can) && !Dialogs.Confirm(this, TextReplaceTitle, DetailsRules.TextNoBin, "Substituir", "Voltar")) return;
            }
            _message = _decisions.Resolve(picked, choice);
            Reload(true);
            _conflictList.Focus();
        }

        // A janela principal está fechando: decidir agora começaria uma passada nova.
        bool RefusedWhileClosing()
        {
            if (!Commands.Closing) return false;
            _message = MainForm.TextClosing;
            Reload(true);
            return true;
        }

        void Retry()
        {
            if (RefusedWhileClosing()) return;
            _message = _decisions.Retry();
            if (_message == null) { Close(); return; }
            Reload(true);
        }

        // Só os erros de acesso negado, por uma cópia elevada deste executável (o Windows pergunta). A janela continua
        // aberta e mostra o que deu; recusada a pergunta, os erros ficam como estavam.
        void RetryAsAdmin()
        {
            if (RefusedWhileClosing()) return;
            _message = Commands.RetryAsAdmin(_job, delegate(string said)
            {
                if (_closed || IsDisposed) return;
                _message = said == ElevatedRetry.TextDone ? null : said;
                _adminSaid = said;
                Reload(true);
            });
            Reload(true);
        }

        void Dismiss()
        {
            _message = _decisions.Dismiss();
            Reload(true);
        }

        void ShowPage()
        {
            for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == _tabs.Selected;
            UpdateButtons();
        }

        void FocusPage()
        {
            if (_tabs.Selected == (int)DetailsTab.Conflicts) _conflictList.Focus();
            else if (_tabs.Selected == (int)DetailsTab.Errors) _errorList.Focus();
            else _close.Focus();
        }

        void DoLayout()
        {
            Size cs = ClientSize;
            int pad = Theme.S(16), gap = Theme.S(8), bh = Theme.S(34);
            _tabs.Bounds = new Rectangle(pad, Theme.S(8), cs.Width - 2 * pad, Theme.S(38));
            int footY = cs.Height - pad - bh;
            _close.Bounds = new Rectangle(cs.Width - pad - _close.PreferredWidth, footY, _close.PreferredWidth, bh);
            _note.Bounds = new Rectangle(pad, footY, Math.Max(0, _close.Left - gap - pad), bh);
            int top = _tabs.Bottom + Theme.S(12);
            var page = new Rectangle(pad, top, cs.Width - 2 * pad, Math.Max(Theme.S(120), footY - Theme.S(12) - top));
            foreach (Panel p in _pages) p.Bounds = page;

            int by = page.Height - bh, listH = Math.Max(0, by - Theme.S(10));
            _conflictList.Bounds = new Rectangle(0, 0, page.Width, listH);
            int x = 0;
            foreach (PButton b in new[] { _replace, _skip, _keepBoth, _newer })
            {
                b.Bounds = new Rectangle(x, by, b.PreferredWidth, bh);
                x += b.Width + gap;
            }
            _selectAll.Bounds = new Rectangle(page.Width - _selectAll.PreferredWidth, by, _selectAll.PreferredWidth, bh);
            _errorList.Bounds = new Rectangle(0, 0, page.Width, listH);
            _retry.Bounds = new Rectangle(0, by, _retry.PreferredWidth, bh);
            _admin.Bounds = new Rectangle(_retry.Right + gap, by, _admin.PreferredWidth, bh);
            _dismiss.Bounds = new Rectangle(_admin.Right + gap, by, _dismiss.PreferredWidth, bh);
            _summary.Bounds = new Rectangle(0, 0, page.Width, page.Height);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
            {
                int n = _pages.Length, step = (keyData & Keys.Shift) != 0 ? n - 1 : 1;
                _tabs.Selected = (_tabs.Selected + step) % n;
                FocusPage();
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        // ------------------------------------------------------------ para o condutor de teste

        internal void ShowTab(DetailsTab tab)
        {
            _tabs.Selected = (int)tab;
            FocusPage();
        }

        internal bool BinAnswered { get { return _asking.Count == 0 && BinKnown(AllConflicts()); } }

        List<int> AllConflicts()
        {
            var l = new List<int>();
            for (int i = 0; i < _conflicts.Count; i++) l.Add(i);
            return l;
        }

        internal void SelectAllConflicts() { _conflictList.SelectAll(); }

        internal string AdminSaid { get { return _adminSaid; } }

        internal bool PressAdmin()
        {
            if (!_admin.Enabled) return false;
            RetryAsAdmin();
            return true;
        }

        // O clique no botão, só se ele está ligado agora.
        internal bool Press(DetailsActions button)
        {
            PButton b = button == DetailsActions.Replace ? _replace : button == DetailsActions.Skip ? _skip
                : button == DetailsActions.KeepBoth ? _keepBoth : button == DetailsActions.ReplaceIfNewer ? _newer
                : button == DetailsActions.Retry ? _retry : button == DetailsActions.Dismiss ? _dismiss
                : button == DetailsActions.SelectAll ? _selectAll : null;
            if (b == null || !b.Enabled) return false;
            typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(b, new object[] { EventArgs.Empty });
            return true;
        }

        internal string Describe()
        {
            var sb = new StringBuilder();
            sb.Append("aba ").Append(_tabs.Selected).Append("; estado ").Append(_state).Append("; aviso: ").Append(_note.Text == "" ? "nenhum" : _note.Text);
            sb.Append("; ").Append(ElevatedRetry.TextLabel).Append(_admin.Enabled ? ": ligado" : ": desligado");
            if (_conflicts.Count > 0) sb.Append("\nconflitos:\n").Append(_conflictList.Describe());
            if (_errors.Count > 0) sb.Append("\nerros:\n").Append(_errorList.Describe());
            return sb.ToString();
        }

        // O resumo: rótulo à esquerda e valor à direita, uma linha por contagem.
        sealed class SummaryView : PControl
        {
            List<KeyValuePair<string, string>> _lines = new List<KeyValuePair<string, string>>();
            string _key = "";

            public override void ApplyTheme(Color surface) { BackColor = surface; Invalidate(); }

            public void SetLines(List<KeyValuePair<string, string>> lines)
            {
                var sb = new StringBuilder();
                foreach (KeyValuePair<string, string> l in lines) sb.Append(l.Key).Append('=').Append(l.Value).Append('\n');
                string key = sb.ToString();
                if (key == _key) return;
                _key = key;
                _lines = lines;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                Palette p = Theme.P;
                int y = Theme.S(4), h = Theme.S(32), labelW = Theme.S(300);
                foreach (KeyValuePair<string, string> l in _lines)
                {
                    Theme.Text(g, l.Key, Theme.F(10f), p.Text2, new Rectangle(Theme.S(4), y, labelW, h), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    Theme.Text(g, l.Value, Theme.Semi(10f), p.Text, new Rectangle(Theme.S(4) + labelW, y, Math.Max(0, Width - labelW - Theme.S(8)), h),
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    using (var pen = new Pen(p.Border)) g.DrawLine(pen, Theme.S(4), y + h - 1, Width - Theme.S(4), y + h - 1);
                    y += h;
                }
            }
        }
    }

    // Opções do programa. Por enquanto uma: ser o programa que abre pastas no Windows, pela mesma troca da linha de
    // comando (DefaultOption). A caixa vale na hora; o estado é lido e a troca é feita fora da thread da interface. Só
    // aceita clique com o programa instalado (ou para desligar o que uma cópia solta ligou); senão mostra o motivo.
    internal sealed class OptionsForm : Form
    {
        const string TextChecking = "Verificando...";

        readonly DefaultPlace _place;
        readonly InstallPlace _install;
        readonly string _exe;
        readonly PCheck _default;
        readonly Label _note;
        readonly PButton _close;
        bool _closed, _showing, _busy, _read;

        public OptionsForm(DefaultPlace place, InstallPlace install, string exe)
        {
            _place = place;
            _install = install;
            _exe = exe;
            Text = "Opções";
            Font = Theme.F(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            BackColor = Theme.P.Card;

            int pad = Theme.S(20), width = Theme.S(540), inner = width - 2 * pad, y = pad;
            Label head = UI.L("Pastas do Windows", 9.5f, null, true);
            head.Bounds = new Rectangle(pad, y, inner, head.Height);
            y = head.Bottom + Theme.S(2);
            _default = new PCheck(DefaultOption.Label, false) { Enabled = false };
            _default.Bounds = new Rectangle(pad, y, inner, Theme.S(28));
            _default.CheckedChanged += delegate { OnToggled(); };
            y += Theme.S(28);
            // o espaço do texto mais longo (e de um erro de três linhas) fica reservado: a janela não muda de tamanho
            int noteX = pad + Theme.S(26), noteW = inner - Theme.S(26);
            _note = UI.Para(DefaultOption.TextOnElsewhere, 9.5f, "2", noteW);
            int lines3 = TextRenderer.MeasureText("A\nA\nA", _note.Font, new Size(noteW, 2000), TextFormatFlags.WordBreak).Height + Theme.S(4);
            _note.Bounds = new Rectangle(noteX, y, noteW, Math.Max(_note.Height, lines3));
            _note.Text = TextChecking;
            y = _note.Bottom + Theme.S(20);

            _close = UI.Btn("Fechar", BtnKind.Secondary, null, delegate { DialogResult = DialogResult.Cancel; });
            int bh = Theme.S(34);
            _close.Bounds = new Rectangle(width - pad - _close.PreferredWidth, y, _close.PreferredWidth, bh);
            Controls.Add(head);
            Controls.Add(_default);
            Controls.Add(_note);
            Controls.Add(_close);
            _default.TabIndex = 0;
            _close.TabIndex = 1;
            ClientSize = new Size(width, y + bh + pad);
            Theme.Restyle(this, Theme.P.Card);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyWindow(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _close.Focus();
            Run(delegate { return null; });
            Dialogs.RaiseShown(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closed = true;
            base.OnFormClosed(e);
        }

        // Fora da thread da interface: a troca pedida (null: só ler) e depois o estado como ficou.
        void Run(Func<string> change)
        {
            _busy = true;
            _default.Enabled = false;
            Starter.Shared.Run(delegate
            {
                string why = null;
                DefaultOptionState state = null;
                try
                {
                    why = change();
                    state = DefaultOption.Read(_place, _install, _exe);
                }
                catch (Exception ex) { why = DefaultOption.TextFailed + ex.Message; }
                try { BeginInvoke((Action)delegate { if (!_closed) Show(state, why); }); }
                catch (InvalidOperationException) { }   // a janela fechou no meio do caminho
            });
        }

        void Show(DefaultOptionState state, string failure)
        {
            _busy = false;
            _read = true;
            _showing = true;
            try { _default.Checked = state != null && state.On; }
            finally { _showing = false; }
            _default.Enabled = state != null && state.Enabled;
            _default.Invalidate();
            string role = failure != null ? "danger" : "2";
            _note.Tag = role;
            _note.ForeColor = Theme.LabelColor(role);
            _note.Text = failure ?? (state != null ? state.Note : "");
        }

        void OnToggled()
        {
            if (_showing || _busy) return;
            bool on = _default.Checked;
            Run(delegate { return DefaultOption.Apply(_place, _install, _exe, on); });
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Escape || (keyData == Keys.Enter && _close.Focused))
            {
                DialogResult = DialogResult.Cancel;
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        // ------------------------------------------------------------ para o condutor de teste

        internal bool Ready { get { return _read && !_busy; } }

        // O clique na caixa, só se ela está ligada agora.
        internal bool Toggle()
        {
            if (!_default.Enabled || _busy) return false;
            _default.Checked = !_default.Checked;
            return true;
        }

        internal string Describe()
        {
            return "caixa=" + (_default.Checked ? "marcada" : "desmarcada") + "; " + (_default.Enabled ? "aceita clique" : "desligada") + "; texto: " + _note.Text;
        }
    }

    // Opções de copiar e mover (Shift+F5 e Shift+F6): destino, o que fazer com o que já existe, conferir e "usar como
    // padrão". Edita a especificação só ao confirmar. A Lixeira do destino é perguntada fora da thread da interface, ao
    // abrir e quando o destino para de mudar.
    internal sealed class CopyOptionsForm : Form
    {
        readonly JobSpec _spec;
        readonly TextBox _dest;
        readonly Label _destError, _warn;
        readonly PCheck[] _policies;
        readonly PCheck _verify, _useDefault;
        readonly PButton _ok, _cancel;
        readonly Timer _recheck = new Timer { Interval = Tuning.OptionsRecheckMs };
        readonly Rectangle _field;
        int _seq;
        bool? _can;
        bool _closed;

        public CopyOptionsForm(JobSpec spec)
        {
            _spec = spec;
            Text = CopyOptionsRules.Title(spec.Kind);
            Font = Theme.F(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            BackColor = Theme.P.Card;

            int pad = Theme.S(20), width = Theme.S(540), inner = width - 2 * pad, y = pad;
            Label destLabel = UI.L("Destino", 9.5f, null, true);
            destLabel.Bounds = new Rectangle(pad, y, inner, destLabel.Height);
            y = destLabel.Bottom + Theme.S(2);
            // caixa sem borda dentro de um campo desenhado (OnPaint), como a barra de endereço
            _dest = new PTextBox(Theme.F(10f)) { Text = spec.DestDir ?? "", BorderStyle = BorderStyle.None,
                BackColor = Theme.P.Input, ForeColor = Theme.P.Text };
            _field = new Rectangle(pad, y + Theme.S(2), inner, Theme.S(32));
            _dest.Bounds = new Rectangle(_field.X + Theme.S(10), _field.Y + (_field.Height - _dest.Height) / 2, inner - Theme.S(20), _dest.Height);
            _dest.GotFocus += delegate { Invalidate(_field); };
            _dest.LostFocus += delegate { Invalidate(_field); };
            y = _field.Bottom + Theme.S(4);
            _destError = UI.L("", 9f, "danger", false);
            _destError.AutoEllipsis = true;
            _destError.Bounds = new Rectangle(pad, y, inner, _destError.Height);
            y = _destError.Bottom + Theme.S(8);

            Label ifLabel = UI.L("Se já existir", 9.5f, null, true);
            ifLabel.Bounds = new Rectangle(pad, y, inner, ifLabel.Height);
            y = ifLabel.Bottom + Theme.S(2);
            _policies = new PCheck[CopyOptionsRules.Policies.Length];
            for (int i = 0; i < _policies.Length; i++)
            {
                ConflictPolicy pol = CopyOptionsRules.Policies[i];
                var r = new PCheck(CopyOptionsRules.PolicyLabel(pol), true) { Checked = pol == spec.Policy };
                r.Bounds = new Rectangle(pad, y, inner, Theme.S(28));
                r.CheckedChanged += OnPolicyChanged;
                _policies[i] = r;
                y += Theme.S(28);
            }
            // o espaço do aviso fica reservado: a janela não muda de tamanho quando ele aparece
            _warn = UI.Para(DetailsRules.TextNoBin, 9.5f, "warn", inner);
            _warn.Bounds = new Rectangle(pad, y + Theme.S(2), inner, _warn.Height);
            _warn.Text = "";
            y = _warn.Bottom + Theme.S(8);

            _verify = new PCheck("Conferir depois de copiar", false) { Checked = spec.Verify };
            _verify.Bounds = new Rectangle(pad, y, inner, Theme.S(28));
            y += Theme.S(30);
            _useDefault = new PCheck("Usar como padrão", false);
            _useDefault.Bounds = new Rectangle(pad, y, inner, Theme.S(28));
            y += Theme.S(28) + Theme.S(20);

            _ok = UI.Btn(CopyOptionsRules.ConfirmLabel(spec.Kind), BtnKind.Primary, null, delegate { Confirm(); });
            _cancel = UI.Btn("Cancelar", BtnKind.Secondary, null, delegate { DialogResult = DialogResult.Cancel; });
            int bh = Theme.S(34);
            _cancel.Bounds = new Rectangle(width - pad - _cancel.PreferredWidth, y, _cancel.PreferredWidth, bh);
            _ok.Bounds = new Rectangle(_cancel.Left - Theme.S(8) - _ok.PreferredWidth, y, _ok.PreferredWidth, bh);

            Controls.Add(destLabel);
            Controls.Add(_dest);
            Controls.Add(_destError);
            Controls.Add(ifLabel);
            Controls.AddRange(_policies);
            Controls.Add(_warn);
            Controls.Add(_verify);
            Controls.Add(_useDefault);
            Controls.Add(_ok);
            Controls.Add(_cancel);
            int tab = 0;
            _dest.TabIndex = tab++;
            foreach (PCheck r in _policies) r.TabIndex = tab++;
            _verify.TabIndex = tab++;
            _useDefault.TabIndex = tab++;
            _ok.TabIndex = tab++;
            _cancel.TabIndex = tab;
            ClientSize = new Size(width, y + bh + pad);

            _dest.TextChanged += delegate
            {
                _destError.Text = "";
                _seq++;          // a resposta a caminho é do destino antigo
                _can = null;
                UpdateWarn();
                _recheck.Stop();
                _recheck.Start();
            };
            _recheck.Tick += delegate { _recheck.Stop(); Ask(); };
            Theme.Restyle(this, Theme.P.Card);
        }

        ConflictPolicy Policy
        {
            get
            {
                for (int i = 0; i < _policies.Length; i++)
                    if (_policies[i].Checked) return CopyOptionsRules.Policies[i];
                return ConflictPolicy.AskAtEnd;
            }
        }

        void OnPolicyChanged(object sender, EventArgs e)
        {
            var which = (PCheck)sender;
            if (!which.Checked) return;
            foreach (PCheck r in _policies)
                if (r != which) r.Checked = false;
            UpdateWarn();
        }

        void UpdateWarn()
        {
            _warn.Text = CopyOptionsRules.Warning(Policy, _can) ?? "";
        }

        void Ask()
        {
            string dir;
            ILocation loc = _spec.Dest;
            if (loc == null || CopyOptionsRules.CheckDest(_dest.Text, out dir) != null)
            {
                _can = null;
                UpdateWarn();
                return;
            }
            int seq = ++_seq;
            Starter.Shared.Run(delegate
            {
                bool can = false;
                try { can = loc.CanRecycle(dir); }
                catch (Exception) { }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (_closed || seq != _seq) return;
                        _can = can;
                        UpdateWarn();
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void Confirm()
        {
            string dir;
            string error = CopyOptionsRules.CheckDest(_dest.Text, out dir);
            if (error != null)
            {
                _destError.Text = error;
                _dest.Focus();
                return;
            }
            _spec.DestDir = dir;
            _spec.Policy = Policy;
            _spec.Verify = _verify.Checked;
            if (_useDefault.Checked) Commands.SaveDefaults(_spec.Policy, _spec.Verify);
            DialogResult = DialogResult.OK;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyWindow(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Theme.Hq(e.Graphics);
            Palette p = Theme.P;
            var r = new RectangleF(_field.X + 0.5f, _field.Y + 0.5f, _field.Width - 1, _field.Height - 1);
            Theme.FillRound(e.Graphics, p.Input, r, Theme.Sf(6));
            Theme.DrawRound(e.Graphics, _dest.Focused ? p.Blue : p.Border, r, Theme.Sf(6), Theme.Sf(1));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _dest.Focus();
            _dest.SelectionStart = _dest.TextLength;
            Ask();
            Dialogs.RaiseShown(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closed = true;
            _recheck.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _recheck.Dispose();
            base.Dispose(disposing);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape:
                    DialogResult = DialogResult.Cancel;
                    return true;
                case Keys.Enter:
                    if (_cancel.Focused) DialogResult = DialogResult.Cancel;
                    else Confirm();
                    return true;
                case Keys.Up:
                case Keys.Down:
                    // setas entre as opções de "Se já existir"
                    int at = Array.IndexOf(_policies, ActiveControl as PCheck);
                    if (at < 0) break;
                    int to = Math.Max(0, Math.Min(_policies.Length - 1, at + (keyData == Keys.Up ? -1 : 1)));
                    _policies[to].Focus();
                    _policies[to].Checked = true;
                    return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        // ------------------------------------------------------------ para o condutor de teste

        internal string Describe()
        {
            return "destino=" + _dest.Text + "; se já existir=" + CopyOptionsRules.PolicyLabel(Policy) + "; conferir=" + _verify.Checked +
                "; padrão=" + _useDefault.Checked + "; Lixeira=" + (_can.HasValue ? _can.Value.ToString() : "?") + "; aviso: " + (_warn.Text == "" ? "nenhum" : _warn.Text);
        }

        internal void Choose(ConflictPolicy p)
        {
            _policies[Array.IndexOf(CopyOptionsRules.Policies, p)].Checked = true;
        }

        internal bool BinAnswered { get { return _can.HasValue; } }

        internal void SetDest(string text) { _dest.Text = text; }
    }
}
