using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    // Como a lista de uma aba mostra os itens.
    public enum ViewMode { Details, Medium, Large }

    // O que se pede ao Windows para desenhar um item nos modos com ícones.
    public enum ThumbKind
    {
        None,        // fica o ícone do tipo: pasta, atalho, arquivo só na nuvem, item de aparelho
        Thumbnail,   // a miniatura do conteúdo (imagem, vídeo, PDF...); se o tipo não tem, o ícone do tipo
        OwnIcon      // o ícone do próprio arquivo (.exe, .ico)
    }

    // As regras dos modos de exibição que não dependem da tela.
    public static class ViewRules
    {
        public const string TextLarge = "Ícones grandes";
        public const string TextMedium = "Ícones médios";
        public const string TextDetails = "Detalhes";
        public const string TextMenuLarge = TextLarge + " (Ctrl+Shift+2)";
        public const string TextMenuMedium = TextMedium + " (Ctrl+Shift+3)";
        public const string TextMenuDetails = TextDetails + " (Ctrl+Shift+6)";

        public static string Text(ViewMode m)
        {
            return m == ViewMode.Large ? TextLarge : m == ViewMode.Medium ? TextMedium : TextDetails;
        }

        // A letra do modo na forma gravada de uma aba (TabRules.Encode).
        public static char Letter(ViewMode m)
        {
            return m == ViewMode.Large ? 'G' : m == ViewMode.Medium ? 'M' : 'D';
        }

        public static bool FromLetter(char c, out ViewMode m)
        {
            m = ViewMode.Details;
            switch (c)
            {
                case 'D': return true;
                case 'M': m = ViewMode.Medium; return true;
                case 'G': m = ViewMode.Large; return true;
            }
            return false;
        }

        // O lado da miniatura, em pixels da tela (scale 1 = 100%). Detalhes não tem miniatura: 0.
        public static int ImagePx(ViewMode m, float scale)
        {
            int px = m == ViewMode.Large ? Tuning.ThumbLargePx : m == ViewMode.Medium ? Tuning.ThumbMediumPx : 0;
            if (px == 0) return 0;
            px = (int)Math.Round(px * (scale > 0 ? scale : 1f));
            return px < 16 ? 16 : px > Tuning.ThumbMaxPx ? Tuning.ThumbMaxPx : px;
        }

        // O quadro de um item (miniatura e nome), em pixels da tela.
        public static void TileSize(ViewMode m, float scale, out int width, out int height)
        {
            if (scale <= 0) scale = 1f;
            int px = ImagePx(m, scale);
            int w = (int)Math.Round((m == ViewMode.Large ? Tuning.TileLargeWidth : Tuning.TileMediumWidth) * scale);
            int pad = (int)Math.Round(Tuning.TilePad * scale), label = (int)Math.Round(Tuning.TileLabelHeight * scale);
            width = Math.Max(w, px + 2 * pad);
            height = pad + px + pad + label;
        }

        // O que pedir para este item. Nunca toca o disco: decide pelo que a listagem já trouxe.
        public static ThumbKind Kind(Item it)
        {
            if (it == null || it.IsDir) return ThumbKind.None;
            // pedir a miniatura de um arquivo só na nuvem faria o Windows baixá-lo
            if ((it.Flags & ItemFlags.CloudOnly) != 0) return ThumbKind.None;
            string path = it.Path;
            if (string.IsNullOrEmpty(path) || DevicePath.Is(path)) return ThumbKind.None;
            return KindOfName(it.Name);
        }

        // Só pelo nome: atalhos ficam com o ícone do tipo (o Windows iria atrás do alvo, que pode estar numa rede fora
        // do ar); programas e ícones mostram o ícone próprio; o resto pede a miniatura.
        public static ThumbKind KindOfName(string name)
        {
            string stem, ext;
            PathUtil.SplitExt(name ?? "", out stem, out ext);
            ext = ext.TrimStart('.').ToLowerInvariant();
            if (ext == "lnk" || ext == "url" || ext == "pif") return ThumbKind.None;
            if (ext == "exe" || ext == "ico") return ThumbKind.OwnIcon;
            return ThumbKind.Thumbnail;
        }

        // As linhas da lista que aparecem (pelo menos em parte) numa grade de quadros: de first até end, sem end.
        // originY: onde começa a primeira fileira, em coordenadas da lista (negativo depois de rolar). cols: quadros por
        // fileira. rowHeight: distância entre duas fileiras.
        public static void VisibleRange(int originY, int rowHeight, int cols, int clientHeight, int count, out int first, out int end)
        {
            first = end = 0;
            if (count <= 0 || rowHeight <= 0 || cols <= 0 || clientHeight <= 0) return;
            int firstRow = originY >= 0 ? 0 : (-originY) / rowHeight;
            int bottom = clientHeight - 1 - originY;   // o último pixel visível, contado da origem
            if (bottom < 0) return;                    // a grade começa abaixo do que se vê
            int lastRow = bottom / rowHeight;
            long f = (long)firstRow * cols, e = ((long)lastRow + 1) * cols;
            if (f >= count) return;
            first = (int)f;
            end = (int)Math.Min(count, e);
        }

        // Uma página pela barra de rolagem numa grade de quadros: o item que passa a ser o primeiro à vista, a partir do
        // primeiro à vista agora (top). Anda as fileiras inteiras que cabem na lista (pelo menos uma), para baixo ou para
        // cima, sem passar do primeiro nem do último item. -1 se não há o que rolar.
        public static int PageTop(int top, bool down, int cols, int rowHeight, int clientHeight, int count)
        {
            if (count <= 0 || cols <= 0 || rowHeight <= 0) return -1;
            long step = (long)cols * Math.Max(1, clientHeight / rowHeight);
            long to = Math.Max(0, Math.Min(top, count - 1)) + (down ? step : -step);
            return (int)Math.Max(0, Math.Min(count - 1, to));
        }

        // Para deixar a fileira de um item no alto da grade trazendo itens para a vista: o item que é pedido antes dele,
        // de uma fileira que só aparece (no pé da lista ou abaixo dele) quando a do item está no alto. Trazido esse, o
        // item fica na primeira fileira ou acima dela; trazido o item em seguida, a fileira dele para no alto. Perto do
        // fim é o último item: a grade rola até o fim e o item já fica à vista.
        public static int BelowForTop(int index, int cols, int rowHeight, int clientHeight, int count)
        {
            if (count <= 0) return -1;
            if (cols <= 0 || rowHeight <= 0) return Math.Max(0, Math.Min(index, count - 1));
            long rows = Math.Max(0, clientHeight) / rowHeight + 2;
            return (int)Math.Max(0, Math.Min(count - 1, index + (long)cols * rows));
        }
    }

    // O que identifica uma miniatura guardada: o arquivo, o tamanho e a data dele (mudou um dos dois, é outra miniatura)
    // e o lado pedido em pixels (que leva a escala da tela: mudou o DPI, é outra). Nunca a linha da lista: a mesma linha
    // mostra outro item depois de rolar, ordenar ou filtrar.
    public struct ThumbKey : IEquatable<ThumbKey>
    {
        public readonly string Path;
        public readonly long Size, Ticks;
        public readonly int Px;

        public ThumbKey(string path, long size, long modifiedTicks, int px)
        {
            Path = path ?? "";
            Size = size;
            Ticks = modifiedTicks;
            Px = px;
        }

        public static ThumbKey Of(Item it, int px)
        {
            return new ThumbKey(it.Path, it.Size, it.ModifiedUtc.Ticks, px);
        }

        public bool Equals(ThumbKey o)
        {
            return Size == o.Size && Ticks == o.Ticks && Px == o.Px && string.Equals(Path ?? "", o.Path ?? "", StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object o) { return o is ThumbKey && Equals((ThumbKey)o); }

        public override int GetHashCode()
        {
            unchecked
            {
                int h = StringComparer.OrdinalIgnoreCase.GetHashCode(Path ?? "");
                h = h * 31 + Size.GetHashCode();
                h = h * 31 + Ticks.GetHashCode();
                return h * 31 + Px;
            }
        }
    }

    // As miniaturas guardadas em memória, com um teto em bytes: passou dele, as usadas há mais tempo saem. Um valor
    // null também é guardado: "este arquivo não tem miniatura" (ou passou do prazo), para não perguntar de novo a cada
    // pintura. Quem sai passa por dropped (para soltar a imagem). Sem trava: só a thread da interface usa.
    public sealed class ThumbCache<T> where T : class
    {
        sealed class Entry
        {
            public ThumbKey Key;
            public T Value;
            public long Bytes;
        }

        readonly Dictionary<ThumbKey, LinkedListNode<Entry>> _map = new Dictionary<ThumbKey, LinkedListNode<Entry>>();
        readonly LinkedList<Entry> _recent = new LinkedList<Entry>();   // a usada por último na frente
        readonly Action<T> _dropped;
        long _max, _bytes;

        public ThumbCache(long maxBytes, Action<T> dropped)
        {
            _max = Math.Max(0, maxBytes);
            _dropped = dropped;
        }

        public int Count { get { return _map.Count; } }
        public long Bytes { get { return _bytes; } }
        public long MaxBytes { get { return _max; } }

        // true: a resposta para esta chave é conhecida (value null = sem miniatura). Conta como uso.
        public bool TryGet(ThumbKey key, out T value)
        {
            LinkedListNode<Entry> node;
            if (!_map.TryGetValue(key, out node)) { value = null; return false; }
            if (node != _recent.First)
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
            }
            value = node.Value.Value;
            return true;
        }

        public bool Contains(ThumbKey key) { return _map.ContainsKey(key); }

        // Guarda (ou troca) e tira as menos usadas até caber no teto; a que acabou de entrar fica, mesmo sozinha acima dele.
        public void Put(ThumbKey key, T value, long bytes)
        {
            if (bytes < 0) bytes = 0;
            LinkedListNode<Entry> node;
            if (_map.TryGetValue(key, out node))
            {
                T old = node.Value.Value;
                _bytes += bytes - node.Value.Bytes;
                node.Value.Value = value;
                node.Value.Bytes = bytes;
                _recent.Remove(node);
                _recent.AddFirst(node);
                if (old != null && !ReferenceEquals(old, value)) Drop(old);
            }
            else
            {
                node = _recent.AddFirst(new Entry { Key = key, Value = value, Bytes = bytes });
                _map[key] = node;
                _bytes += bytes;
            }
            Shrink(_max, 1);
        }

        // Tira as menos usadas até o total caber em maxBytes (o teto do cache não muda).
        public void Trim(long maxBytes)
        {
            Shrink(Math.Max(0, maxBytes), 0);
        }

        public void Clear()
        {
            Shrink(0, 0);
        }

        void Shrink(long max, int keep)
        {
            while (_bytes > max && _recent.Count > keep)
            {
                LinkedListNode<Entry> last = _recent.Last;
                _recent.RemoveLast();
                _map.Remove(last.Value.Key);
                _bytes -= last.Value.Bytes;
                if (last.Value.Value != null) Drop(last.Value.Value);
            }
            if (_recent.Count == 0) _bytes = 0;
        }

        void Drop(T value)
        {
            if (_dropped == null) return;
            try { _dropped(value); }
            catch (Exception) { }
        }
    }

    // A fila das miniaturas de uma lista: quem espera e quem está sendo extraído. Só decide; quem extrai é o grupo de
    // threads das miniaturas (StaPool), que é um só para o programa todo.
    // - Pedidos: SetWanted troca a fila inteira pelo que está na tela agora, na ordem da tela. O que saiu da tela e ainda
    //   esperava é descartado; o que já começou termina (e fica guardado).
    // - Concorrência: no máximo parallel extrações desta lista a caminho. Quem deixa ou não uma começar é admit (o
    //   grupo de threads: recusa a chave que já está sendo extraída em qualquer lugar do programa, e tudo enquanto há
    //   chamadas presas demais). A recusada continua na fila e as seguintes são tentadas.
    // - Prazo: conta de quando a extração começa de verdade (Began), não de quando foi pedida. Expire tira da conta as
    //   que passaram de timeoutMs (o item fica com o ícone do tipo); o que elas trouxerem depois é jogado fora.
    // - Cancelamento: Cancel esvazia a fila, invalida as que estão a caminho e zera a conta: a pasta nova começa do
    //   zero, sem herdar nada da anterior. As chamadas presas são contadas pelo grupo de threads, não aqui.
    // Pode ser usada de qualquer thread.
    public sealed class ThumbQueue<K>
    {
        sealed class Run
        {
            public K Key;
            public long Start;
            public bool Valid, Begun;
        }

        readonly object _lock = new object();
        readonly int _parallel, _timeoutMs;
        readonly IEqualityComparer<K> _cmp;
        readonly List<K> _pending = new List<K>();
        readonly Dictionary<int, Run> _runs = new Dictionary<int, Run>();
        readonly HashSet<K> _running;   // as chaves das que estão a caminho e ainda valem
        int _ticket, _active;

        public ThumbQueue(int parallel, int timeoutMs, IEqualityComparer<K> comparer)
        {
            _parallel = Math.Max(1, parallel);
            _timeoutMs = Math.Max(1, timeoutMs);
            _cmp = comparer ?? EqualityComparer<K>.Default;
            _running = new HashSet<K>(_cmp);
        }

        public int Pending { get { lock (_lock) return _pending.Count; } }
        public int Running { get { lock (_lock) return _active; } }   // a caminho e valendo (esperando thread ou extraindo)
        public bool Idle { get { lock (_lock) return _pending.Count == 0 && _active == 0; } }

        // A fila passa a ser exatamente keys, nessa ordem, menos as que já estão a caminho e as repetidas.
        public void SetWanted(IList<K> keys)
        {
            lock (_lock)
            {
                _pending.Clear();
                if (keys == null) return;
                var seen = new HashSet<K>(_cmp);
                foreach (K k in keys)
                    if (!_running.Contains(k) && seen.Add(k)) _pending.Add(k);
            }
        }

        // A próxima a extrair, se há vaga: a primeira da fila que admit aceitar (admit recebe a chave e o bilhete, e é
        // quem entrega o trabalho a uma thread; null aceita tudo). ticket identifica esta extração em Began e Finish.
        // admit é chamado com a fila travada: não pode chamar a fila de volta.
        public bool TryStart(Func<K, int, bool> admit, out K key, out int ticket)
        {
            lock (_lock)
            {
                key = default(K);
                ticket = 0;
                if (_active >= _parallel) return false;
                for (int i = 0; i < _pending.Count; i++)
                {
                    K k = _pending[i];
                    int t = ++_ticket;
                    // registrada antes de admit: a thread pode começar (Began) antes de admit voltar
                    _runs[t] = new Run { Key = k, Valid = true };
                    bool ok;
                    try { ok = admit == null || admit(k, t); }
                    catch (Exception) { ok = false; }
                    if (!ok) { _runs.Remove(t); continue; }
                    _pending.RemoveAt(i);
                    _running.Add(k);
                    _active++;
                    key = k;
                    ticket = t;
                    return true;
                }
                return false;
            }
        }

        // A thread vai começar a extração agora: o prazo conta daqui. false: foi cancelada antes de começar, e não há
        // o que extrair (Finish ainda deve ser chamado).
        public bool Began(int ticket, long nowMs)
        {
            lock (_lock)
            {
                Run r;
                if (!_runs.TryGetValue(ticket, out r) || !r.Valid) return false;
                r.Begun = true;
                r.Start = nowMs;
                return true;
            }
        }

        // A extração voltou. true: o resultado vale (dentro do prazo, sem cancelamento); false: joga fora.
        public bool Finish(int ticket)
        {
            lock (_lock)
            {
                Run r;
                if (!_runs.TryGetValue(ticket, out r)) return false;
                _runs.Remove(ticket);
                if (!r.Valid) return false;
                _active--;
                _running.Remove(r.Key);
                return true;
            }
        }

        // As que começaram e passaram do prazo: saem da conta da concorrência. Devolve as chaves delas (nunca null).
        public List<K> Expire(long nowMs)
        {
            var late = new List<K>();
            lock (_lock)
            {
                foreach (Run r in _runs.Values)
                {
                    if (!r.Valid || !r.Begun || nowMs - r.Start < _timeoutMs) continue;
                    r.Valid = false;
                    _active--;
                    _running.Remove(r.Key);
                    late.Add(r.Key);
                }
            }
            return late;
        }

        // Sai da pasta, a aba vai para trás ou fecha: ninguém espera mais, o que voltar não vale, e a conta volta a zero.
        public void Cancel()
        {
            lock (_lock)
            {
                _pending.Clear();
                foreach (Run r in _runs.Values) r.Valid = false;
                _active = 0;
                _running.Clear();
            }
        }
    }

    // Os ícones grandes dos tipos de arquivo. A imagem é guardada pelo índice do ícone no sistema e pelo lado, não pela
    // extensão: mil extensões que usam o mesmo ícone (.001 a .999 de um arquivo dividido) dão uma imagem só. A ligação
    // extensão → índice fica à parte (são só números). Os dois têm teto; ao passar dele, o grupo é esvaziado e refeito
    // conforme o uso (as imagens não são descartadas na hora: a interface pode estar desenhando uma).
    // Os pedidos são atendidos em lote por um trabalho só de cada vez (Request diz quando lançar um; Take entrega o
    // próximo pedido a ele). Pode ser usada de qualquer thread.
    public sealed class TypeIconCache<T> where T : class
    {
        struct ImageKey : IEquatable<ImageKey>
        {
            public int Index, Px;
            public bool Equals(ImageKey o) { return Index == o.Index && Px == o.Px; }
            public override bool Equals(object o) { return o is ImageKey && Equals((ImageKey)o); }
            public override int GetHashCode() { return unchecked(Index * 397 + Px); }
        }

        public const int NoIcon = -1;   // o sistema não deu ícone para a extensão

        readonly object _lock = new object();
        readonly int _extMax, _imageMax;
        readonly Dictionary<string, int> _ext = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<ImageKey, T> _images = new Dictionary<ImageKey, T>();
        readonly Queue<KeyValuePair<string, int>> _pending = new Queue<KeyValuePair<string, int>>();
        readonly HashSet<string> _asked = new HashSet<string>(StringComparer.Ordinal);   // "ext|px" na fila
        bool _draining;

        public TypeIconCache(int extMax, int imageMax)
        {
            _extMax = Math.Max(1, extMax);
            _imageMax = Math.Max(1, imageMax);
        }

        public int Extensions { get { lock (_lock) return _ext.Count; } }
        public int Images { get { lock (_lock) return _images.Count; } }
        public int Pending { get { lock (_lock) return _pending.Count; } }

        // true: a resposta é conhecida (image null = o tipo não tem ícone grande). false: é preciso pedir (Request).
        public bool TryGet(string ext, int px, out T image)
        {
            image = null;
            lock (_lock)
            {
                int index;
                if (!_ext.TryGetValue(ext ?? "", out index)) return false;
                if (index == NoIcon) return true;
                return _images.TryGetValue(new ImageKey { Index = index, Px = px }, out image);
            }
        }

        // Põe o pedido na fila (uma vez só). true: quem chama deve lançar o trabalho que atende a fila (nenhum roda).
        public bool Request(string ext, int px)
        {
            lock (_lock)
            {
                if (_asked.Add((ext ?? "") + "|" + px)) _pending.Enqueue(new KeyValuePair<string, int>(ext ?? "", px));
                if (_draining || _pending.Count == 0) return false;
                _draining = true;
                return true;
            }
        }

        // O trabalho não pôde ser lançado: o próximo Request tenta de novo.
        public void DrainFailed()
        {
            lock (_lock) _draining = false;
        }

        // Para o trabalho: o próximo pedido. false: a fila acabou e o trabalho termina.
        public bool Take(out string ext, out int px)
        {
            lock (_lock)
            {
                if (_pending.Count == 0)
                {
                    ext = null;
                    px = 0;
                    _draining = false;
                    return false;
                }
                KeyValuePair<string, int> next = _pending.Dequeue();
                ext = next.Key;
                px = next.Value;
                return true;
            }
        }

        // Para o trabalho: a imagem do índice já existe nesse lado? (Se não, ele a carrega e entrega em Put.)
        public bool HasImage(int index, int px)
        {
            lock (_lock) return index == NoIcon || _images.ContainsKey(new ImageKey { Index = index, Px = px });
        }

        // Para o trabalho: a resposta de um pedido. index NoIcon = sem ícone. loaded: a imagem recém-carregada, ou null
        // se já existia (ou não há). Devolve a imagem que sobrou por já haver outra para o mesmo índice (para quem chama
        // soltar), ou null.
        public T Put(string ext, int px, int index, T loaded)
        {
            T spare = null;
            lock (_lock)
            {
                _asked.Remove((ext ?? "") + "|" + px);
                if (!_ext.ContainsKey(ext ?? "") && _ext.Count >= _extMax) _ext.Clear();
                _ext[ext ?? ""] = index;
                if (index == NoIcon) return loaded;
                var key = new ImageKey { Index = index, Px = px };
                if (_images.ContainsKey(key))
                {
                    if (loaded != null && !ReferenceEquals(loaded, _images[key])) spare = loaded;
                }
                else
                {
                    if (_images.Count >= _imageMax)
                    {
                        // as extensões apontam para imagens que saem: esquecidas juntas, voltam a ser pedidas
                        _images.Clear();
                        _ext.Clear();
                        _ext[ext ?? ""] = index;
                    }
                    _images[key] = loaded;   // null: o sistema não deu a imagem; fica o ícone pequeno
                }
            }
            return spare;
        }
    }
}
