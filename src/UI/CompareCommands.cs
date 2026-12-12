using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Comparar pastas: a do painel esquerdo com a do direito. As regras ficam em Core (FolderCompare); aqui só o vaivém
    // com a janela. A comparação lista e lê o disco fora da thread da interface e volta com BeginInvoke; enquanto ela
    // vale, cada painel marca as linhas e mostra o resumo do seu lado. Ir para outra pasta em qualquer painel encerra.
    // Com abas: a comparação é das duas abas que estavam na frente quando começou. Ela continua (rodando ou com as
    // marcas) enquanto outra aba está na frente, e termina quando uma das duas muda de pasta ou é fechada.
    public static partial class Commands
    {
        sealed class CompareSession
        {
            public string LeftPath, RightPath;
            public Pane Left, Right;                // as abas comparadas
            public CompareResult Result;            // null enquanto a comparação roda
            public CancellationTokenSource Cts;
            public CompareProgress Progress = new CompareProgress();
            public string Said;                     // o último texto que a comparação pôs na linha de estado
        }

        static CompareSession _cmp;
        static int _cmpGen;
        static System.Windows.Forms.Timer _cmpTimer;
        static bool _cmpContent, _cmpHourShift;     // as opções, salvas nas configurações

        internal static bool CompareActive { get { return _cmp != null && _cmp.Result != null; } }
        internal static bool CompareRunning { get { return _cmp != null && _cmp.Result == null; } }
        internal static bool CompareContent { get { return _cmpContent; } }
        internal static bool CompareHourShift { get { return _cmpHourShift; } }

        // Uma vez, de Attach: as opções salvas.
        static void AttachCompare(MainForm f)
        {
            _cmpContent = Settings.Get("compareContent", "") == "1";
            _cmpHourShift = Settings.Get("compareHourShift", "") == "1";
        }

        // Para cada painel que a janela cria (um por aba): os avisos dele.
        internal static void WirePane(MainForm f, Pane p)
        {
            p.FolderChanged += delegate { CompareFolderChanged(f, p); };
            p.Loaded += delegate { CompareReloaded(f, p); };
        }

        // Uma aba vai fechar: a comparação de que ela fazia parte termina.
        internal static void PaneClosing(MainForm f, Pane p)
        {
            CompareSession s = _cmp;
            if (s == null || (p != s.Left && p != s.Right)) return;
            bool ours = f.StatusText == s.Said;
            EndCompare(f, ours ? TabRules.TextCompareTabClosed : null);
        }

        static void DetachCompare()
        {
            CancelCompareRun();
            _cmp = null;
            if (_cmpTimer != null) _cmpTimer.Stop();
        }

        // Shift+F2 e o menu Mais: compara agora, com as opções de agora. Com uma comparação na tela, é o "recomparar".
        public static void CompareFolders(MainForm f)
        {
            StartCompare(f, f.LeftPane, f.RightPane);
        }

        // Refaz a comparação que existe, nas abas dela (uma opção mudou); sem nenhuma, compara as abas da frente.
        static void Recompare(MainForm f)
        {
            CompareSession s = _cmp;
            if (s != null && s.Left != null && !s.Left.IsDisposed && !s.Right.IsDisposed) StartCompare(f, s.Left, s.Right);
            else CompareFolders(f);
        }

        static void StartCompare(MainForm f, Pane l, Pane r)
        {
            string why = FolderCompare.CheckFolders(l.CurrentPath, r.CurrentPath);
            if (why == null && (l.InSearch || r.InSearch)) why = SearchRules.TextNotInResults;   // resultados de busca não são uma pasta
            if (why != null)
            {
                EndCompare(f, null);
                Say(f, why);
                return;
            }
            CancelCompareRun();
            ShowCompare(_cmp, null);   // as marcas de antes não valem enquanto a nova não chega
            var s = new CompareSession { LeftPath = l.CurrentPath, RightPath = r.CurrentPath, Left = l, Right = r, Cts = new CancellationTokenSource() };
            _cmp = s;
            int gen = ++_cmpGen;
            ILocation leftLoc = l.Provider, rightLoc = r.Provider;
            var options = new CompareOptions { Content = _cmpContent, IgnoreHourShift = _cmpHourShift, ShowHidden = l.ShowHidden };
            CancellationToken ct = s.Cts.Token;
            SayCompare(f, s, FolderCompare.TextListing);
            Starter.Shared.Run(delegate
            {
                CompareResult result = null;
                string error = null;
                bool cancelled = false;
                try { result = FolderCompare.Run(leftLoc, s.LeftPath, rightLoc, s.RightPath, options, ct, s.Progress); }
                catch (OperationCanceledException) { cancelled = true; }
                catch (CompareException ex) { error = ex.Message; }
                catch (Exception ex)
                {
                    error = FolderCompare.TextFailed + ex.Message;
                    Log.Error("Comparar pastas", ex);
                }
                Post(f, delegate { CompareDone(f, gen, s, result, error, cancelled); });
            });
            if (_cmpTimer == null)
            {
                _cmpTimer = new System.Windows.Forms.Timer { Interval = Tuning.CompareProgressMs };
                _cmpTimer.Tick += delegate { CompareTick(); };
            }
            _cmpTimer.Start();
        }

        // O andamento da leitura do conteúdo, enquanto a comparação roda.
        static void CompareTick()
        {
            CompareSession s = _cmp;
            MainForm f = _form;
            if (s == null || s.Result != null || f == null || f.IsDisposed) { _cmpTimer.Stop(); return; }
            if (s.Progress.FilesTotal > 0 && f.StatusText == s.Said) SayCompare(f, s, FolderCompare.ProgressText(s.Progress));
        }

        static void CompareDone(MainForm f, int gen, CompareSession s, CompareResult result, string error, bool cancelled)
        {
            s.Cts.Dispose();
            if (gen != _cmpGen || !ReferenceEquals(_cmp, s) || f.IsDisposed) return;   // outra comparação, ou encerrada no meio
            if (_cmpTimer != null) _cmpTimer.Stop();
            if (cancelled || error != null)
            {
                _cmp = null;
                Say(f, cancelled ? FolderCompare.TextCancelled : error);
                return;
            }
            s.Result = result;
            UiTrace.Begin("comparação: entrega (" + result.Rows.Count + " linhas)");
            try
            {
                // o painel pode ter relido a pasta antes ou depois da listagem da comparação: confere com o que ele mostra
                if (!s.Left.IsLoading) result.Refresh(true, s.Left.List.Model.AllItems());
                if (!s.Right.IsLoading) result.Refresh(false, s.Right.List.Model.AllItems());
                ShowCompare(s, result);
                SayCompare(f, s, result.Summary());
            }
            finally { UiTrace.End(); }
        }

        // As marcas nas duas abas da comparação s (null: não há o que marcar nem desmarcar).
        static void ShowCompare(CompareSession s, CompareResult result)
        {
            if (s == null) return;
            if (!s.Left.IsDisposed) s.Left.SetCompare(result, true);
            if (!s.Right.IsDisposed) s.Right.SetCompare(result, false);
        }

        static void SayCompare(MainForm f, CompareSession s, string text)
        {
            s.Said = text;
            Say(f, text);
        }

        static void CancelCompareRun()
        {
            CompareSession s = _cmp;
            if (s == null || s.Result != null) return;
            _cmpGen++;   // o resultado que ainda chegar não vale
            try { s.Cts.Cancel(); }
            catch (ObjectDisposedException) { }
            _cmp = null;
        }

        // Esc com uma comparação rodando. false: não havia o que cancelar (a tecla segue o caminho dela).
        internal static bool CancelCompare(MainForm f)
        {
            if (!CompareRunning) return false;
            CancelCompareRun();
            if (_cmpTimer != null) _cmpTimer.Stop();
            Say(f, FolderCompare.TextCancelled);
            return true;
        }

        // Tira as marcas e cancela o que estiver rodando. message null: sem dizer nada.
        public static void EndCompare(MainForm f, string message)
        {
            CompareSession s = _cmp;
            bool had = s != null;
            CancelCompareRun();
            _cmp = null;
            if (_cmpTimer != null) _cmpTimer.Stop();
            ShowCompare(s, null);
            if (had && message != null) Say(f, message);
        }

        // O Windows vai remover a unidade: uma comparação com uma das pastas nela termina (a leitura do conteúdo
        // seguraria os arquivos abertos).
        internal static void CompareVolumeLeaving(MainForm f, string root)
        {
            CompareSession s = _cmp;
            if (s == null || (!EjectRules.OnVolume(s.LeftPath, root) && !EjectRules.OnVolume(s.RightPath, root))) return;
            EndCompare(f, null);
        }

        // Um painel foi para outra pasta: a comparação era das duas de antes.
        static void CompareFolderChanged(MainForm f, Pane p)
        {
            CompareSession s = _cmp;
            if (s == null || (p != s.Left && p != s.Right)) return;   // outra aba: a comparação não é dela
            // só troca a linha de estado se ela ainda mostra a comparação: a navegação pode ter algo mais útil a dizer
            bool ours = f.StatusText == s.Said;
            EndCompare(f, ours ? FolderCompare.TextEndedByFolder : null);
        }

        // Um painel releu a pasta (vigia, Ctrl+R, fim de uma cópia): as linhas do que mudou deixam de ser marcadas.
        static void CompareReloaded(MainForm f, Pane p)
        {
            CompareSession s = _cmp;
            if (s == null || s.Result == null || (p != s.Left && p != s.Right)) return;
            bool left = p == s.Left;
            s.Result.Refresh(left, p.List.Model.AllItems());
            s.Left.CompareChanged();
            s.Right.CompareChanged();
            if (f.StatusText == s.Said) SayCompare(f, s, s.Result.Summary());
        }

        // "Itens ocultos" ligado ou desligado com uma comparação na tela: ela segue o filtro, então é refeita.
        internal static void CompareHiddenChanged(MainForm f)
        {
            if (_cmp != null) Recompare(f);
        }

        // Ctrl+Shift+F2 e o menu Mais: em cada painel, seleciona os diferentes e os que só existem ali. F5 no painel ativo
        // copia a seleção dele para o outro; onde o destino já existe, vale a pergunta de conflito das cópias.
        public static void SelectDifferent(MainForm f)
        {
            if (!CompareActive)
            {
                Say(f, CompareRunning ? FolderCompare.ProgressText(_cmp.Progress) : FolderCompare.TextNotActive);
                return;
            }
            // com outra aba na frente, F5 copiaria a seleção para uma pasta que não foi comparada
            if (_cmp.Left != f.LeftPane || _cmp.Right != f.RightPane) { Say(f, TabRules.TextCompareOtherTab); return; }
            CompareResult result = _cmp.Result;
            f.LeftPane.List.SelectNames(result.NamesToSelect(true));
            f.RightPane.List.SelectNames(result.NamesToSelect(false));
            SayCompare(f, _cmp, FolderCompare.SelectedText(f.LeftPane.List.SelectedCount, f.RightPane.List.SelectedCount));
        }

        // As duas opções do menu Mais. Com uma comparação na tela (ou rodando), ela é refeita com a opção nova.
        internal static void ToggleCompareContent(MainForm f)
        {
            _cmpContent = !_cmpContent;
            SettingsWriter.Set("compareContent", _cmpContent ? "1" : "0");
            if (_cmp != null) Recompare(f);
            else Say(f, _cmpContent ? FolderCompare.TextContentOn : FolderCompare.TextContentOff);
        }

        internal static void ToggleCompareHourShift(MainForm f)
        {
            _cmpHourShift = !_cmpHourShift;
            SettingsWriter.Set("compareHourShift", _cmpHourShift ? "1" : "0");
            if (_cmp != null) Recompare(f);
            else Say(f, _cmpHourShift ? FolderCompare.TextHourShiftOn : FolderCompare.TextHourShiftOff);
        }

#if DEV
        // Para o condutor de teste: as opções sem gravar, e as marcas como cada painel as escreve.
        internal static void SetCompareOptionsForTest(bool content, bool hourShift)
        {
            _cmpContent = content;
            _cmpHourShift = hourShift;
        }

        internal static string DescribeCompare(MainForm f)
        {
            if (!CompareActive) return "(sem comparação)";
            var lines = new List<string>();
            foreach (bool left in new[] { true, false })
            {
                Pane p = left ? _cmp.Left : _cmp.Right;
                var marks = new List<string>();
                foreach (Item it in p.List.Model.AllItems())
                {
                    CompareRow row = _cmp.Result.Find(left, it);
                    marks.Add(it.Name + " = " + (row == null ? "(sem marca)" : FolderCompare.Label(row, left)));
                }
                marks.Sort(StringComparer.OrdinalIgnoreCase);
                lines.Add((left ? "  esquerda: " : "  direita: ") + string.Join("; ", marks));
            }
            return string.Join("\n", lines);
        }
#endif
    }
}
