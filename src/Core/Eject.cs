using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Core
{
    // Um trabalho da fila, visto por quem decide se uma unidade pode ser ejetada.
    public sealed class VolumeUse
    {
        public string Title;
        public IList<string> Paths;   // as origens e o destino
        public bool Active;           // ainda vai mexer no disco (na fila, rodando, pausado ou esperando o dispositivo)
    }

    // Ejetar uma unidade removível com uma pasta dela aberta. O Windows pergunta antes (DBT_DEVICEQUERYREMOVE) a quem
    // registrou um handle da unidade; quem responde que sim tem de soltar tudo o que segura nela. Aqui ficam as regras
    // que não dependem da janela: de que unidade é um caminho, quando recusar e o que dizer.
    public static class EjectRules
    {
        // WM_DEVICECHANGE: o evento (wParam) e o tipo do aviso (o segundo campo do que lParam aponta)
        public const int QueryRemove = 0x8001, QueryRemoveFailed = 0x8002, RemovePending = 0x8003, RemoveComplete = 0x8004;
        public const int TypeVolume = 2, TypeHandle = 6;
        public const int QueryDeny = 0x424D5144;   // BROADCAST_QUERY_DENY

        public const string TextRemovedTail = " foi removida. As abas que estavam nela foram para Este Computador.";

        // "X:\" (maiúscula) para um caminho com letra de unidade, também na forma "\\?\X:\..."; null para rede, aparelho,
        // Este Computador e o resto.
        public static string VolumeRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string p = path;
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
                p = p.Substring(4);
            }
            if (p.Length < 2 || p[1] != ':' || !IsLetter(p[0])) return null;
            if (p.Length > 2 && p[2] != '\\' && p[2] != '/') return null;
            return char.ToUpperInvariant(p[0]) + @":\";
        }

        static bool IsLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        public static bool OnVolume(string path, string root)
        {
            string r = VolumeRoot(path);
            return r != null && root != null && string.Equals(r, VolumeRoot(root), StringComparison.Ordinal);
        }

        // As unidades de uma lista de caminhos, sem repetir, na ordem em que aparecem.
        public static List<string> Roots(IEnumerable<string> paths)
        {
            var list = new List<string>();
            if (paths == null) return list;
            foreach (string p in paths)
            {
                string r = VolumeRoot(p);
                if (r != null && !list.Contains(r)) list.Add(r);
            }
            return list;
        }

        // As unidades de um aviso de volume (dbcv_unitmask): o bit 0 é A:, o 1 é B:...
        public static List<string> RootsOfMask(uint mask)
        {
            var list = new List<string>();
            for (int i = 0; i < 26; i++)
                if ((mask & (1u << i)) != 0) list.Add((char)('A' + i) + @":\");
            return list;
        }

        public static bool IsActive(JobState s)
        {
            return s == JobState.Queued || s == JobState.Running || s == JobState.Paused || s == JobState.WaitingDevice;
        }

        // Todos os caminhos em que um trabalho mexe.
        public static List<string> PathsOf(JobSpec spec)
        {
            var list = new List<string>();
            if (spec == null) return list;
            if (spec.SourcePaths != null) list.AddRange(spec.SourcePaths);
            if (!string.IsNullOrEmpty(spec.DestDir)) list.Add(spec.DestDir);
            if (spec.Pairs != null)
                foreach (KeyValuePair<string, string> kv in spec.Pairs)
                {
                    if (kv.Key != null) list.Add(kv.Key);
                    if (kv.Value != null) list.Add(kv.Value);
                }
            return list;
        }

        // O título do primeiro trabalho ainda ativo que usa a unidade, ou null. Com um deles, a remoção é recusada:
        // soltar a unidade interromperia a cópia sem ninguém pedir.
        public static string BusyTitle(string root, IEnumerable<VolumeUse> jobs)
        {
            if (jobs == null || VolumeRoot(root) == null) return null;
            foreach (VolumeUse j in jobs)
            {
                if (j == null || !j.Active || j.Paths == null) continue;
                foreach (string p in j.Paths)
                    if (OnVolume(p, root)) return j.Title ?? "";
            }
            return null;
        }

        public static string Letter(string root)
        {
            string r = VolumeRoot(root);
            return r == null ? (root ?? "") : r.Substring(0, 2);
        }

        public static string TextDenied(string root, string title)
        {
            return "A unidade " + Letter(root) + " não foi ejetada: a fila ainda tem um trabalho nela (" + title +
                "). Espere terminar ou cancele o trabalho e ejete de novo.";
        }

        public static string TextRemoved(string root)
        {
            return "A unidade " + Letter(root) + TextRemovedTail;
        }

        public static string TextKept(string root)
        {
            return "A unidade " + Letter(root) + " não foi removida (outro programa a está usando). As pastas dela voltaram a ser acompanhadas.";
        }
    }

    // As unidades que o programa soltou a pedido do Windows e cujo desfecho ainda não chegou (removida, ou a remoção
    // falhou). Se o desfecho não vier, depois de um prazo vale "não foi removida". Só a thread da interface usa.
    // Os tempos são leituras de Environment.TickCount, que dá a volta (de int.MaxValue para int.MinValue) a cada 49
    // dias: o tempo passado é sempre a diferença sem verificação de estouro, que continua certa na virada.
    public sealed class EjectHolds
    {
        readonly Dictionary<string, int> _since = new Dictionary<string, int>(StringComparer.Ordinal);

        public int Count { get { return _since.Count; } }

        public bool Held(string root)
        {
            string r = EjectRules.VolumeRoot(root);
            return r != null && _since.ContainsKey(r);
        }

        // false: não é uma unidade, ou já estava solta (o prazo continua contando do primeiro pedido).
        public bool Begin(string root, int nowTicks)
        {
            string r = EjectRules.VolumeRoot(root);
            if (r == null || _since.ContainsKey(r)) return false;
            _since[r] = nowTicks;
            return true;
        }

        // O desfecho chegou. false: a unidade não estava solta.
        public bool End(string root)
        {
            string r = EjectRules.VolumeRoot(root);
            return r != null && _since.Remove(r);
        }

        // As que passaram do prazo sem desfecho; saem da lista.
        public List<string> TakeExpired(int nowTicks, int limitMs)
        {
            var list = new List<string>();
            foreach (KeyValuePair<string, int> kv in _since)
                if (unchecked(nowTicks - kv.Value) >= limitMs) list.Add(kv.Key);
            foreach (string r in list) _since.Remove(r);
            list.Sort(StringComparer.Ordinal);
            return list;
        }
    }

    // Conta o trabalho em segundo plano que ainda segura algo (uma listagem, uma busca, o fechamento de um vigia), para
    // quem precisa esperar tudo soltar, com prazo. Enter antes de lançar o trabalho, Exit no fim dele, de qualquer thread.
    public sealed class WorkGate
    {
        readonly object _lock = new object();
        int _count;

        public int Count { get { lock (_lock) return _count; } }

        public void Enter()
        {
            lock (_lock) _count++;
        }

        public void Exit()
        {
            lock (_lock)
            {
                if (_count > 0) _count--;
                if (_count == 0) Monitor.PulseAll(_lock);
            }
        }

        // true: nada mais em andamento. false: o prazo passou com algo ainda rodando.
        public bool WaitIdle(int timeoutMs)
        {
            int start = Environment.TickCount;
            lock (_lock)
            {
                while (_count > 0)
                {
                    int left = timeoutMs - unchecked(Environment.TickCount - start);
                    if (left <= 0) return false;
                    Monitor.Wait(_lock, left);
                }
                return true;
            }
        }
    }
}
