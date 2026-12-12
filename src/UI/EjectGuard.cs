using PathGrid.Core;
using PathGrid.Shell;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PathGrid.UI
{
    // Deixa o Windows ejetar uma unidade removível que tem uma pasta aberta no programa. Para cada unidade em que um
    // painel segura alguma coisa (a aba da frente de cada lado, e uma aba de trás que esteja listando ou buscando) há um
    // pedido de aviso (Shell.VolumeNotify). Quando o Windows pergunta se pode remover:
    //   - com um trabalho da fila ainda ativo nessa unidade, a resposta é não, e a linha de estado diz por quê;
    //   - senão, todos os painéis nela soltam o que seguram (vigias, listagem, busca, miniaturas) e a resposta é sim.
    // Depois vem o desfecho: removida (as abas dela vão para Este Computador) ou a remoção falhou (as pastas são relidas
    // e voltam a ser vigiadas). Sem desfecho em Tuning.EjectHoldMs, vale o segundo.
    // As regras ficam em Core.EjectRules; aqui o vaivém com a janela. Tudo na thread da interface, menos abrir e fechar
    // os pedidos de aviso (tocam o disco).
    sealed class EjectGuard : IDisposable
    {
        readonly MainForm _form;
        readonly Dictionary<string, VolumeNotify> _regs = new Dictionary<string, VolumeNotify>(StringComparer.Ordinal);
        readonly HashSet<string> _opening = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _skip = new HashSet<string>(StringComparer.Ordinal);   // unidades em que não se pede aviso (rede, a do Windows)
        readonly EjectHolds _holds = new EjectHolds();
        Timer _holdTimer;
        bool _disposed;

        public EjectGuard(MainForm form) { _form = form; }

        // ------------------------------------------------------------ pedidos de aviso

        // As unidades em que um painel segura alguma coisa agora.
        List<string> Wanted()
        {
            var paths = new List<string>();
            Pane left = _form.LeftPane, right = _form.RightPane;
            foreach (Pane p in _form.AllPanes())
                if (p == left || p == right || p.IsLoading || p.Searching) paths.Add(p.CurrentPath);
            return EjectRules.Roots(paths);
        }

        // Um painel mudou de pasta, terminou de listar ou trocou de aba: os pedidos acompanham.
        public void Sync()
        {
            if (_disposed || !_form.IsHandleCreated) return;
            List<string> wanted = Wanted();
            var drop = new List<string>();
            foreach (string root in _regs.Keys)
                if (!wanted.Contains(root) && !_holds.Held(root)) drop.Add(root);
            foreach (string root in drop)
            {
                VolumeNotify gone = _regs[root];
                _regs.Remove(root);
                Starter.Shared.Run(delegate { gone.Dispose(); });
            }
            IntPtr window = _form.Handle;
            foreach (string r in wanted)
            {
                string root = r;
                if (_regs.ContainsKey(root) || _opening.Contains(root) || _skip.Contains(root)) continue;
                _opening.Add(root);
                Starter.Shared.Run(delegate
                {
                    bool eligible = VolumeNotify.Eligible(root);
                    VolumeNotify reg = eligible ? VolumeNotify.Open(window, root) : null;
                    try
                    {
                        _form.BeginInvoke((Action)delegate
                        {
                            _opening.Remove(root);
                            if (!eligible) _skip.Add(root);
                            if (reg == null) return;
                            if (_disposed || _regs.ContainsKey(root) || !Wanted().Contains(root)) { Starter.Shared.Run(delegate { reg.Dispose(); }); return; }
                            _regs[root] = reg;
                        });
                    }
                    catch (InvalidOperationException) { if (reg != null) reg.Dispose(); }   // a janela fechou
                });
            }
        }

        // Unidades ligadas ou tiradas: uma letra pode ter passado a ser de outro tipo de unidade.
        public void DevicesChanged()
        {
            _skip.Clear();
            Sync();
        }

        string RootOf(IntPtr notify)
        {
            foreach (KeyValuePair<string, VolumeNotify> kv in _regs)
                if (kv.Value.NotifyHandle == notify) return kv.Key;
            return null;
        }

        // ------------------------------------------------------------ os avisos do Windows

        // WM_DEVICECHANGE. true: a resposta está em m.Result e a mensagem não segue adiante.
        public bool Message(ref Message m)
        {
            if (_disposed || m.LParam == IntPtr.Zero) return false;
            int ev = (int)(long)m.WParam;
            if (ev != EjectRules.QueryRemove && ev != EjectRules.QueryRemoveFailed && ev != EjectRules.RemovePending && ev != EjectRules.RemoveComplete) return false;
            int type = Marshal.ReadInt32(m.LParam, 4);
            if (type == EjectRules.TypeVolume)
            {
                // o aviso geral de volume, que chega a todas as janelas: cobre a unidade arrancada sem pedir
                if (ev != EjectRules.RemoveComplete) return false;
                uint mask = (uint)Marshal.ReadInt32(m.LParam, 12);
                foreach (string root in EjectRules.RootsOfMask(mask)) Removed(root);
                return false;
            }
            if (type != EjectRules.TypeHandle) return false;
            // DEV_BROADCAST_HANDLE: tamanho, tipo, reservado, (alinhamento), handle, hdevnotify
            string vol = RootOf(Marshal.ReadIntPtr(m.LParam, 8 + 2 * IntPtr.Size));
            if (vol == null) return false;
            if (ev == EjectRules.QueryRemove)
            {
                bool yes = Query(vol);
                m.Result = yes ? (IntPtr)1 : (IntPtr)EjectRules.QueryDeny;
                return true;
            }
            if (ev == EjectRules.RemovePending) Release(vol);
            else if (ev == EjectRules.QueryRemoveFailed) Kept(vol, true);
            else Removed(vol);
            return false;
        }

        // "Posso remover?" true: sim, e tudo o que o programa segurava na unidade já foi solto.
        internal bool Query(string root)
        {
            string busy = EjectRules.BusyTitle(root, JobUses());
            if (busy != null)
            {
                _form.Status(EjectRules.TextDenied(root, busy));
                return false;
            }
            Release(root);
            return true;
        }

        static List<VolumeUse> JobUses()
        {
            var list = new List<VolumeUse>();
            foreach (Job j in CopyQueue.Instance.Jobs)
                list.Add(new VolumeUse { Title = j.Title, Paths = EjectRules.PathsOf(j.Spec), Active = EjectRules.IsActive(j.Snapshot().State) });
            return list;
        }

        List<Pane> PanesOn(string root)
        {
            var list = new List<Pane>();
            foreach (Pane p in _form.AllPanes())
                if (EjectRules.OnVolume(p.CurrentPath, root)) list.Add(p);
            return list;
        }

        // Solta a unidade e espera, com prazo, o que estava rodando nela parar: o Windows tenta remover assim que a
        // resposta volta, e o que ainda estiver aberto faz a remoção falhar. É a única espera na thread da interface.
        void Release(string root)
        {
            VolumeNotify reg;
            if (_regs.TryGetValue(root, out reg)) reg.Release();
            if (!_holds.Begin(root, Environment.TickCount)) return;   // já estava solta
            UiTrace.Begin("ejetar: soltar " + root);
            try
            {
                Commands.CompareVolumeLeaving(_form, root);
                List<Pane> panes = PanesOn(root);
                foreach (Pane p in panes) p.ReleaseForEject();
                int start = Environment.TickCount;
                foreach (Pane p in panes)
                    p.DiskWork.WaitIdle(Math.Max(0, Tuning.EjectReleaseWaitMs - unchecked(Environment.TickCount - start)));
                Pane.WatchClosing.WaitIdle(Math.Max(0, Tuning.EjectReleaseWaitMs - unchecked(Environment.TickCount - start)));
            }
            finally { UiTrace.End(); }
            if (_holdTimer == null)
            {
                _holdTimer = new Timer { Interval = Tuning.EjectHoldTickMs };
                _holdTimer.Tick += delegate { HoldTick(); };
            }
            _holdTimer.Start();
        }

        void HoldTick()
        {
            if (_disposed) return;
            foreach (string root in _holds.TakeExpired(Environment.TickCount, Tuning.EjectHoldMs)) Restore(root, false);
            if (_holds.Count == 0) _holdTimer.Stop();
        }

        // A remoção falhou (outro programa segura a unidade): as pastas são relidas e voltam a ser vigiadas.
        internal void Kept(string root, bool say)
        {
            if (!_holds.End(root)) return;
            Restore(root, say);
            if (_holds.Count == 0 && _holdTimer != null) _holdTimer.Stop();
        }

        void Restore(string root, bool say)
        {
            VolumeNotify reg;
            if (_regs.TryGetValue(root, out reg))
            {
                // o registro antigo ficou sem handle: fecha e pede outro
                _regs.Remove(root);
                Starter.Shared.Run(delegate { reg.Dispose(); });
            }
            foreach (Pane p in PanesOn(root)) p.RestoreAfterEject();   // se a unidade na verdade sumiu, a releitura leva o painel para a pasta que existir
            if (say) _form.Status(EjectRules.TextKept(root));
            Sync();
        }

        // A unidade saiu: as abas que estavam nela (na frente ou atrás) vão para Este Computador.
        internal void Removed(string root)
        {
            _holds.End(root);
            VolumeNotify reg;
            if (_regs.TryGetValue(root, out reg))
            {
                _regs.Remove(root);
                Starter.Shared.Run(delegate { reg.Dispose(); });
            }
            List<Pane> panes = PanesOn(root);
            if (panes.Count == 0) return;
            Commands.CompareVolumeLeaving(_form, root);
            foreach (Pane p in panes) p.Navigate("");
            _form.Status(EjectRules.TextRemoved(root));
        }

#if DEV
        // Para o condutor de teste.
        internal string Describe()
        {
            var regs = new List<string>();
            foreach (KeyValuePair<string, VolumeNotify> kv in _regs) regs.Add(kv.Key + (kv.Value.Holding ? " (handle aberto)" : " (handle solto)"));
            regs.Sort(StringComparer.Ordinal);
            return "avisos pedidos: " + (regs.Count == 0 ? "nenhum" : string.Join(", ", regs)) + "; soltas à espera: " + _holds.Count;
        }

        internal bool Registered(string root) { return _regs.ContainsKey(root); }
#endif

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_holdTimer != null) _holdTimer.Dispose();
            var all = new List<VolumeNotify>(_regs.Values);
            _regs.Clear();
            if (all.Count > 0) Starter.Shared.Run(delegate { foreach (VolumeNotify v in all) v.Dispose(); });
        }
    }
}
