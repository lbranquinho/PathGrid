using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Renomear em lote (F2 com vários itens selecionados): as regras à esquerda e a prévia de antes e depois à direita,
    // refeita a cada mudança. As regras e os conflitos são de Core.BatchRename; aqui nada toca o disco. O botão Renomear
    // só liga sem conflito e com alguma mudança; quem chamou aplica os pares.
    internal sealed class BatchRenameForm : Form
    {
        static readonly string[] NumberLabels = { "Nenhuma", "No início", "No fim" };
        static readonly string[] CaseLabels = { "Manter", "minúsculas", "MAIÚSCULAS", "Cada Palavra", "Só a primeira" };

        readonly List<string> _names = new List<string>();
        readonly List<bool> _isDir = new List<bool>();
        readonly IList<string> _others;
        readonly TextBox _find, _replace, _prefix, _suffix, _start, _step, _digits;
        readonly PCheck _regex, _matchCase, _extension;
        readonly PCheck[] _number = new PCheck[NumberLabels.Length], _case = new PCheck[CaseLabels.Length];
        readonly GridList _preview = new GridList();
        readonly Label _summary;
        readonly PButton _ok, _cancel;
        readonly List<KeyValuePair<Rectangle, TextBox>> _fields = new List<KeyValuePair<Rectangle, TextBox>>();
        readonly Timer _delay = new Timer { Interval = Tuning.RenamePreviewDelayMs };
        readonly int _leftBottom, _leftWidth;
        RenamePlan _plan;
        bool _filling;

        // Os pares nome antigo, nome novo a aplicar; null enquanto não confirmado.
        public List<KeyValuePair<string, string>> Pairs;

        // items: a seleção, na ordem da lista na tela. others: os nomes à vista na pasta (os do lote podem vir junto).
        public BatchRenameForm(IList<Item> items, IList<string> others)
        {
            foreach (Item it in items)
            {
                _names.Add(it.Name ?? PathUtil.Name(it.Path));
                _isDir.Add(it.IsDir);
            }
            _others = others;
            Text = BatchRename.TextTitle + " (" + Format.Count(_names.Count) + " itens)";
            Font = Theme.F(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            BackColor = Theme.P.Card;

            int pad = Theme.S(20), gap = Theme.S(8), inner = Theme.S(340), half = (inner - gap) / 2, y = pad;
            _leftWidth = inner;
            _find = Field("Localizar", pad, ref y, inner, true);
            _replace = Field("Substituir por", pad, ref y, inner, true);
            _regex = new PCheck("Expressão regular", false);
            _matchCase = new PCheck("Diferenciar maiúsculas", false);
            _regex.Bounds = new Rectangle(pad, y, half, Theme.S(28));
            _matchCase.Bounds = new Rectangle(pad + half + gap, y, half, Theme.S(28));
            y += Theme.S(28) + Theme.S(10);

            int rowY = y;
            _prefix = Field("Prefixo", pad, ref y, half, true);
            y = rowY;
            _suffix = Field("Sufixo", pad + half + gap, ref y, half, true);
            y += Theme.S(4);

            Label numberLabel = UI.L("Numeração", 9.5f, null, true);
            numberLabel.Bounds = new Rectangle(pad, y, inner, numberLabel.Height);
            Controls.Add(numberLabel);
            y = numberLabel.Bottom + Theme.S(2);
            int third = (inner - 2 * gap) / 3;
            for (int i = 0; i < _number.Length; i++)
            {
                _number[i] = new PCheck(NumberLabels[i], true) { Checked = i == 0 };
                _number[i].Bounds = new Rectangle(pad + i * (third + gap), y, third, Theme.S(28));
                _number[i].CheckedChanged += OnRadio;
            }
            y += Theme.S(28) + Theme.S(2);
            rowY = y;
            _start = Field("Começa em", pad, ref y, third, false);
            y = rowY;
            _step = Field("Passo", pad + third + gap, ref y, third, false);
            y = rowY;
            _digits = Field("Dígitos", pad + 2 * (third + gap), ref y, third, false);
            _start.Text = "1";
            _step.Text = "1";
            _digits.Text = "2";
            _digits.MaxLength = 1;
            _start.MaxLength = _step.MaxLength = 9;
            _start.KeyPress += OnDigit;
            _step.KeyPress += OnDigit;
            _digits.KeyPress += OnDigit;
            y += Theme.S(4);

            Label caseLabel = UI.L("Maiúsculas e minúsculas", 9.5f, null, true);
            caseLabel.Bounds = new Rectangle(pad, y, inner, caseLabel.Height);
            Controls.Add(caseLabel);
            y = caseLabel.Bottom + Theme.S(2);
            for (int i = 0; i < _case.Length; i++)
            {
                _case[i] = new PCheck(CaseLabels[i], true) { Checked = i == 0 };
                _case[i].Bounds = new Rectangle(pad + (i % 2) * (half + gap), y + (i / 2) * Theme.S(28), half, Theme.S(28));
                _case[i].CheckedChanged += OnRadio;
            }
            y += ((_case.Length + 1) / 2) * Theme.S(28) + Theme.S(10);

            _extension = new PCheck("Aplicar também à extensão", false);
            _extension.Bounds = new Rectangle(pad, y, inner, Theme.S(28));
            y += Theme.S(28);
            _leftBottom = y;

            _preview.Columns.Add(new GridColumn { Title = "Antes", Width = 196 });
            _preview.Columns.Add(new GridColumn { Title = "Depois", Main = true });
            _preview.Columns.Add(new GridColumn { Title = "Situação", Width = 208 });
            _preview.Selectable = false;
            _preview.CellRole = CellRole;
            _preview.RowTip = RowTip;

            _summary = UI.L("", 9.5f, "2", false);
            _summary.AutoEllipsis = true;
            _ok = UI.Btn("Renomear", BtnKind.Primary, null, delegate { Confirm(); });
            _cancel = UI.Btn("Cancelar", BtnKind.Secondary, null, delegate { DialogResult = DialogResult.Cancel; });

            Controls.AddRange(new Control[] { _regex, _matchCase });
            Controls.AddRange(_number);
            Controls.AddRange(_case);
            Controls.AddRange(new Control[] { _extension, _preview, _summary, _ok, _cancel });
            int tab = 0;
            _find.TabIndex = tab++;
            _replace.TabIndex = tab++;
            _regex.TabIndex = tab++;
            _matchCase.TabIndex = tab++;
            _prefix.TabIndex = tab++;
            _suffix.TabIndex = tab++;
            foreach (PCheck r in _number) r.TabIndex = tab++;
            _start.TabIndex = tab++;
            _step.TabIndex = tab++;
            _digits.TabIndex = tab++;
            foreach (PCheck r in _case) r.TabIndex = tab++;
            _extension.TabIndex = tab++;
            _preview.TabIndex = tab++;
            _ok.TabIndex = tab++;
            _cancel.TabIndex = tab;

            foreach (KeyValuePair<Rectangle, TextBox> f in _fields) f.Value.TextChanged += delegate { Changed(); };
            foreach (PCheck c in new[] { _regex, _matchCase, _extension }) c.CheckedChanged += delegate { Changed(); };
            _delay.Tick += delegate { _delay.Stop(); Rebuild(); };

            int footer = Theme.S(12) + Theme.S(34) + pad;
            ClientSize = new Size(pad + inner + pad + Theme.S(600) + pad, _leftBottom + footer);
            MinimumSize = new Size(Size.Width - Theme.S(200), Size.Height);
            Layout += delegate { DoLayout(); };
            Theme.Restyle(this, Theme.P.Card);
            // os campos são caixas sem borda sobre um fundo desenhado: a cor é a do campo
            foreach (KeyValuePair<Rectangle, TextBox> f in _fields) f.Value.BackColor = Theme.P.Input;
            Rebuild();
        }

        // Rótulo e, embaixo, um campo de texto desenhado (ver OnPaint). y passa para depois do campo.
        TextBox Field(string label, int x, ref int y, int width, bool wide)
        {
            Label l = UI.L(label, wide ? 9.5f : 9f, wide ? null : "2", wide);
            l.Bounds = new Rectangle(x, y, width, l.Height);
            Controls.Add(l);
            var field = new Rectangle(x, l.Bottom + Theme.S(2), width, Theme.S(32));
            var box = new PTextBox(Theme.F(10f)) { BorderStyle = BorderStyle.None, BackColor = Theme.P.Input, ForeColor = Theme.P.Text };
            box.Bounds = new Rectangle(field.X + Theme.S(10), field.Y + (field.Height - box.Height) / 2, width - Theme.S(20), box.Height);
            box.GotFocus += delegate { Invalidate(field); };
            box.LostFocus += delegate { Invalidate(field); };
            Controls.Add(box);
            _fields.Add(new KeyValuePair<Rectangle, TextBox>(field, box));
            y = field.Bottom + Theme.S(8);
            return box;
        }

        void OnDigit(object sender, KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
        }

        void OnRadio(object sender, EventArgs e)
        {
            var which = (PCheck)sender;
            if (!which.Checked) return;
            PCheck[] group = Array.IndexOf(_number, which) >= 0 ? _number : _case;
            foreach (PCheck r in group)
                if (r != which) r.Checked = false;
            Changed();
        }

        static int Picked(PCheck[] group)
        {
            for (int i = 0; i < group.Length; i++)
                if (group[i].Checked) return i;
            return 0;
        }

        static int Number(TextBox box, int fallback)
        {
            int n;
            return int.TryParse(box.Text.Trim(), out n) ? n : fallback;
        }

        RenameOptions Options
        {
            get
            {
                return new RenameOptions
                {
                    Find = _find.Text, Replace = _replace.Text, UseRegex = _regex.Checked, MatchCase = _matchCase.Checked,
                    Prefix = _prefix.Text, Suffix = _suffix.Text,
                    Number = (RenameNumber)Picked(_number), NumberStart = Number(_start, 1), NumberStep = Number(_step, 1),
                    NumberDigits = Number(_digits, 1), Case = (RenameCase)Picked(_case), IncludeExtension = _extension.Checked
                };
            }
        }

        // Um lote pequeno refaz a prévia a cada tecla; um grande espera a digitação parar.
        void Changed()
        {
            if (_filling) return;
            if (_names.Count <= Tuning.RenamePreviewSyncMax) { Rebuild(); return; }
            _delay.Stop();
            _delay.Start();
        }

        void Rebuild()
        {
            _delay.Stop();
            _plan = BatchRename.Build(_names, _isDir, Options, _others);
            var rows = new List<string[]>(_plan.Rows.Count);
            foreach (RenameRow r in _plan.Rows)
                rows.Add(new[] { r.Old, r.New, r.State == RenameRowState.Conflict ? r.Problem : r.State == RenameRowState.Unchanged ? "sem mudança" : "" });
            _preview.SetRows(rows, null);
            bool bad = _plan.Error != null || _plan.Conflicts > 0;
            _summary.Tag = bad ? "danger" : "2";
            _summary.ForeColor = Theme.LabelColor(bad ? "danger" : "2");
            _summary.Text = BatchRename.Summary(_plan);
            _ok.Enabled = _plan.CanApply;
        }

        string CellRole(int row, int col)
        {
            if (_plan == null || row >= _plan.Rows.Count) return null;
            RenameRowState s = _plan.Rows[row].State;
            if (s == RenameRowState.Conflict) return col == 0 ? null : "danger";
            if (s == RenameRowState.Unchanged) return col == 0 ? null : "3";
            return null;
        }

        string RowTip(int row)
        {
            if (_plan == null || row >= _plan.Rows.Count) return null;
            RenameRow r = _plan.Rows[row];
            return r.Old + "\n" + r.New + (r.Problem != null ? "\n" + r.Problem : "");
        }

        void Confirm()
        {
            Rebuild();   // a prévia de um lote grande pode estar esperando a digitação parar
            if (!_plan.CanApply) return;
            Pairs = _plan.Pairs();
            DialogResult = DialogResult.OK;
        }

        void DoLayout()
        {
            Size cs = ClientSize;
            int pad = Theme.S(20), bh = Theme.S(34), gap = Theme.S(8);
            int footY = cs.Height - pad - bh;
            _cancel.Bounds = new Rectangle(cs.Width - pad - _cancel.PreferredWidth, footY, _cancel.PreferredWidth, bh);
            _ok.Bounds = new Rectangle(_cancel.Left - gap - _ok.PreferredWidth, footY, _ok.PreferredWidth, bh);
            int left = pad + _leftWidth + pad;
            _preview.Bounds = new Rectangle(left, pad, Math.Max(Theme.S(100), cs.Width - pad - left), Math.Max(Theme.S(100), footY - Theme.S(12) - pad));
            _summary.Bounds = new Rectangle(left, footY, Math.Max(0, _ok.Left - gap - left), bh);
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
            foreach (KeyValuePair<Rectangle, TextBox> f in _fields)
            {
                var r = new RectangleF(f.Key.X + 0.5f, f.Key.Y + 0.5f, f.Key.Width - 1, f.Key.Height - 1);
                Theme.FillRound(e.Graphics, p.Input, r, Theme.Sf(6));
                Theme.DrawRound(e.Graphics, f.Value.Focused ? p.Blue : p.Border, r, Theme.Sf(6), Theme.Sf(1));
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _find.Focus();
            Dialogs.RaiseShown(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _delay.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _delay.Dispose();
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
            }
            return base.ProcessDialogKey(keyData);
        }

        // ------------------------------------------------------------ para o condutor de teste

        internal void Fill(RenameOptions o)
        {
            _filling = true;
            try
            {
                _find.Text = o.Find ?? "";
                _replace.Text = o.Replace ?? "";
                _regex.Checked = o.UseRegex;
                _matchCase.Checked = o.MatchCase;
                _prefix.Text = o.Prefix ?? "";
                _suffix.Text = o.Suffix ?? "";
                _number[(int)o.Number].Checked = true;
                _start.Text = o.NumberStart.ToString();
                _step.Text = o.NumberStep.ToString();
                _digits.Text = o.NumberDigits.ToString();
                _case[(int)o.Case].Checked = true;
                _extension.Checked = o.IncludeExtension;
            }
            finally { _filling = false; }
            Rebuild();
        }

        // O clique em Renomear, só se o botão está ligado agora.
        internal bool Press()
        {
            if (!_ok.Enabled) return false;
            Confirm();
            return DialogResult == DialogResult.OK;
        }

        internal string Describe()
        {
            return "resumo: " + _summary.Text + "; Renomear " + (_ok.Enabled ? "ligado" : "desligado") + "\n" + _preview.Describe();
        }
    }
}
