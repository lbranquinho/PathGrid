using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PathGrid.Core
{
    // O ZIP inteiro foi recusado antes de qualquer arquivo sair dele. A mensagem é a que o dono lê.
    public sealed class ZipRefusedException : IOException
    {
        public ZipRefusedException(string message) : base(message) { }
    }

    // Local que guarda algo aberto entre um arquivo e outro: o trabalho avisa quando a passada termina.
    public interface IPassEnd
    {
        void PassEnded();   // nunca lança
    }

    // As regras do ZIP que não tocam o disco: nomes, o que é recusado e os textos.
    public static class ZipRules
    {
        public const string Extension = ".zip";
        public const string VerbCompress = "compactar ", VerbExtract = "extrair ";
        public const string TextCorrupt = "O arquivo não é um ZIP válido ou está corrompido.";
        public const string TextPassword = "Este ZIP é protegido por senha, e o PathGrid não extrai ZIP com senha. Nada foi extraído.";
        public const string TextEmpty = "O ZIP está vazio: não há o que extrair.";
        public const string TextChanged = "O arquivo ZIP mudou depois que a extração começou.";
        public const string TextEntryCorrupt = "ZIP corrompido: os dados deste arquivo não conferem com o que o ZIP declara.";
        public const string TextEntryTooBig = "ZIP inválido: este arquivo tem mais dados do que o ZIP declara. A extração dele foi interrompida.";
        public const string TextEntryUnreadable = "Não foi possível ler este arquivo do ZIP (compactação não suportada ou dados corrompidos).";
        public const string TextReadOnly = "Um arquivo ZIP aberto para extração não aceita gravação.";
        public const string TextPickZip = "Selecione só arquivos .zip para extrair.";
        public const string TextNotOnDevice = "ZIP não funciona dentro de um aparelho. Copie para o computador antes.";
        public const string TextNothingToZip = "Nenhum item pôde ser lido; o ZIP não foi criado.";
        public const string TextNotInZip = "Não entrou no ZIP: ";
        public const string TextZipNotMade = "O ZIP não foi criado: ";
        public const string TextExtractCancelledTitle = "Extração cancelada";
        public const string TextKeep = "Manter", TextRemove = "Remover";
        public const string TextRemoveLater = "O que já foi extraído ficou. Para remover, use Desfazer (Ctrl+Z).";
        public const string TextMenuCompress = "Compactar para arquivo ZIP";
        public const string TextMenuExtractHere = "Extrair aqui";
        public const string TextMenuExtractToFolder = "Extrair para pasta";
        public const string TextCannotOpen = "Não foi possível abrir o ZIP: ";
        public const string TextCannotCheckFolder = "Não foi possível consultar a pasta: ";
        const string RefusedHead = "ZIP recusado, nada foi extraído: a entrada \"";
        const int NameShown = 80;
        static readonly char[] BadChars = { '<', '>', '"', '|', '?', '*' };
        static readonly DateTime DosMin = new DateTime(1980, 1, 1), DosMax = new DateTime(2107, 12, 31, 23, 59, 58);

        public static bool IsZipName(string name)
        {
            return name != null && name.Length > Extension.Length && name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
        }

        // O nome do ZIP de uma seleção: um item só dá o nome dele (o arquivo, sem a extensão); vários, o da pasta aberta.
        public static string ArchiveName(string firstName, bool firstIsDir, int count, string folder)
        {
            string stem;
            if (count == 1)
            {
                stem = firstName ?? "";
                int dot = stem.LastIndexOf('.');
                if (!firstIsDir && dot > 0) stem = stem.Substring(0, dot);
            }
            else
            {
                stem = PathUtil.Name((folder ?? "").TrimEnd('\\'));
                // a raiz de uma unidade ("D:\") não dá nome de arquivo
                if (stem.IndexOf(':') >= 0 || stem.IndexOf('\\') >= 0) stem = "";
            }
            stem = stem.TrimEnd(' ', '.');
            if (stem.Length == 0) stem = "Arquivos";
            return stem + Extension;
        }

        // "Extrair para pasta": a pasta leva o nome do ZIP sem a extensão.
        public static string FolderName(string zipName)
        {
            string stem = zipName ?? "";
            if (IsZipName(stem)) stem = stem.Substring(0, stem.Length - Extension.Length);
            stem = stem.TrimEnd(' ', '.');
            if (stem.Length == 0 || InstantOps.IsDeviceName(stem)) stem = "Extraído";
            return stem;
        }

        // Data de um item como o ZIP consegue guardar (hora local, de 1980 a 2107).
        public static DateTimeOffset EntryTime(DateTime modifiedUtc)
        {
            DateTime local;
            try { local = DateTime.SpecifyKind(modifiedUtc, DateTimeKind.Utc).ToLocalTime(); }
            catch (ArgumentOutOfRangeException) { local = DosMin; }
            if (local < DosMin) local = DosMin;
            if (local > DosMax) local = DosMax;
            return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(local));
        }

        // O nome de uma entrada pode virar um caminho dentro da pasta de destino? null: pode. Senão, o motivo da recusa
        // (o ZIP inteiro é recusado). Recusa o que sai da pasta ("..", caminho absoluto, letra de unidade, caminho de
        // rede), o ":" (fluxo alternativo) e o nome que o Windows não aceita ou trocaria por outro.
        public static string CheckEntryName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return Refused(fullName, "não tem nome.");
            string n = fullName.Replace('\\', '/');
            if (n.StartsWith("//", StringComparison.Ordinal)) return Refused(fullName, "aponta para um caminho de rede.");
            if (n[0] == '/') return Refused(fullName, "tem caminho absoluto.");
            if (n.Length >= 2 && n[1] == ':' && ((n[0] >= 'A' && n[0] <= 'Z') || (n[0] >= 'a' && n[0] <= 'z')))
                return Refused(fullName, "tem letra de unidade.");
            if (n.IndexOf(':') >= 0) return Refused(fullName, "tem \":\" no nome (fluxo alternativo).");
            string[] parts = n.Split('/');
            int last = parts.Length - 1;
            if (parts[last].Length == 0) last--;   // "pasta/" é uma pasta
            if (last < 0) return Refused(fullName, "não tem nome.");
            for (int i = 0; i <= last; i++)
            {
                string p = parts[i];
                if (p == "..") return Refused(fullName, "sai da pasta de destino (\"..\").");
                bool bad = p.Length == 0 || p == "." || p.IndexOfAny(BadChars) >= 0 || p.EndsWith(".", StringComparison.Ordinal)
                    || p.EndsWith(" ", StringComparison.Ordinal) || InstantOps.IsDeviceName(p);
                foreach (char c in p) if (c < ' ') bad = true;
                if (bad) return Refused(fullName, "tem um nome que o Windows não aceita.");
            }
            return null;
        }

        public static string RefusedDuplicate(string fullName)
        {
            return Refused(fullName, "aparece mais de uma vez (ou é arquivo e pasta ao mesmo tempo).");
        }

        static string Refused(string fullName, string why)
        {
            string shown = fullName ?? "";
            var sb = new StringBuilder();
            foreach (char c in shown) sb.Append(c < ' ' ? '?' : c);
            shown = sb.ToString();
            if (shown.Length > NameShown) shown = shown.Substring(0, NameShown) + "…";
            return RefusedHead + shown + "\" " + why;
        }

        // Limite de expansão contra o ZIP feito para encher o disco: recusa quando o que ele declara, depois de extraído,
        // passa de Tuning.ZipExpandFreeBytes e de Tuning.ZipMaxExpandRatio vezes o tamanho do próprio ZIP. null: pode.
        public static string ExpansionRefusal(long zipBytes, long expandedBytes)
        {
            if (expandedBytes < 0) return ExpansionText(zipBytes, long.MaxValue);
            if (expandedBytes <= Tuning.ZipExpandFreeBytes) return null;
            // arredonda para cima, sem multiplicar: nem a divisão deixa passar um pouco além do limite, nem a conta estoura
            long need = expandedBytes / Tuning.ZipMaxExpandRatio + (expandedBytes % Tuning.ZipMaxExpandRatio != 0 ? 1 : 0);
            if (zipBytes > 0 && zipBytes >= need) return null;
            return ExpansionText(zipBytes, expandedBytes);
        }

        static string ExpansionText(long zipBytes, long expandedBytes)
        {
            return "ZIP recusado, nada foi extraído: ele tem " + Format.Size(zipBytes) + " e declara " + Format.Size(expandedBytes)
                + " depois de extraído, mais de " + Tuning.ZipMaxExpandRatio.ToString(CultureInfo.InvariantCulture)
                + " vezes o próprio tamanho. É o que faz um arquivo montado para encher o disco.";
        }

        // Limite de entradas contra o ZIP com milhões de itens vazios, que passa pelo limite de expansão e gasta a memória
        // só para ser listado. count: o que o fim do diretório declara. null: pode.
        public static string EntriesRefusal(long count)
        {
            if (count >= 0 && count <= Tuning.ZipMaxEntries) return null;
            return "ZIP recusado, nada foi extraído: ele declara " + (count < 0 ? "mais itens do que cabe contar" : Format.Count(count) + " itens")
                + ", e o PathGrid extrai ZIP com até " + Format.Count(Tuning.ZipMaxEntries) + ".";
        }

        // Vários ZIP recusados de uma vez: uma linha só, cada recusa já com o nome do seu ZIP na frente.
        public static string JoinRefusals(IList<string> refusals)
        {
            var sb = new StringBuilder();
            foreach (string r in refusals)
            {
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(r.TrimEnd('.', ' '));
            }
            return sb.Append('.').ToString();
        }

        // Extração cancelada: o que perguntar sobre o que já saiu. files e dirs: arquivos e pastas já criados.
        public static string KeepQuestion(int files, int dirs)
        {
            var parts = new List<string>();
            if (files > 0) parts.Add(files == 1 ? "1 arquivo" : Format.Count(files) + " arquivos");
            if (dirs > 0) parts.Add(dirs == 1 ? "1 pasta" : Format.Count(dirs) + " pastas");
            bool one = files + dirs == 1;
            return "A extração foi cancelada, e " + string.Join(" e ", parts) + (one ? " já tinha saído" : " já tinham saído")
                + " do ZIP. Manter o que já foi extraído?";
        }

        // A seleção é só de arquivos .zip (é quando "Extrair" aparece)?
        public static bool IsZipSelection(IList<Item> selection)
        {
            if (selection == null || selection.Count == 0) return false;
            foreach (Item it in selection)
                if (it == null || it.IsDir || !IsZipName(it.Name ?? PathUtil.Name(it.Path))) return false;
            return true;
        }

        // O que uma extração cancelada já tinha criado, pelo diário dela.
        public static void CountExtracted(IList<JournalEntry> entries, out int files, out int dirs)
        {
            files = 0;
            dirs = 0;
            if (entries == null) return;
            foreach (JournalEntry e in entries)
            {
                if (e.Kind == JournalKind.CreatedDir) dirs++;
                else if (e.Kind == JournalKind.Created || e.Kind == JournalKind.Replaced) files++;
            }
        }

        // Os nomes sem a marca de UTF-8 vêm na página de códigos OEM do Windows, que é como os compactadores antigos gravam.
        internal static Encoding LegacyNames()
        {
            try { return Encoding.GetEncoding(LegacyCodePage(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)); }
            catch (Exception) { return Encoding.GetEncoding(437); }
        }

        // 0 e 1 são o que vem das culturas sem página OEM, e GetEncoding(0) daria a página ANSI do sistema.
        internal static int LegacyCodePage(int oem)
        {
            return oem <= 1 ? 437 : oem;
        }
    }

    // CRC-32 do ZIP (o .NET Framework não confere ao ler).
    static class Crc32
    {
        static readonly uint[] Table = Make();

        static uint[] Make()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        // Começa com 0; devolve o valor para a próxima chamada (e, no fim, o próprio CRC).
        public static uint Update(uint crc, byte[] data, int count)
        {
            uint c = ~crc;
            uint[] t = Table;
            for (int i = 0; i < count; i++) c = t[(c ^ data[i]) & 0xFF] ^ (c >> 8);
            return ~c;
        }
    }

    // O que o diretório central diz de cada entrada e que o ZipArchive do .NET Framework não mostra: se está cifrada e o
    // CRC. Na ordem do diretório, que é a mesma de ZipArchive.Entries.
    static class ZipDirectory
    {
        public sealed class Info
        {
            public bool Encrypted;
            public uint Crc;
        }

        const uint SigEnd = 0x06054b50, SigLocator64 = 0x07064b50, SigEnd64 = 0x06064b50, SigCentral = 0x02014b50;
        const int EndSize = 22, MaxComment = 65535, CentralSize = 46;

        // Lança InvalidDataException quando o arquivo não tem um diretório central legível, e ZipRefusedException quando
        // ele declara entradas demais (antes de ler qualquer uma).
        public static List<Info> Read(Stream s)
        {
            long length = s.Length;
            if (length < EndSize) throw new InvalidDataException();
            int tail = (int)Math.Min(length, EndSize + MaxComment);
            var buf = new byte[tail];
            s.Position = length - tail;
            Fill(s, buf, tail);
            int at = -1;
            for (int i = tail - EndSize; i >= 0; i--)
            {
                // o comentário tem de acabar junto com o arquivo: a mesma assinatura dentro de um comentário não vale
                if (U32(buf, i) == SigEnd && i + EndSize + U16(buf, i + 20) == tail) { at = i; break; }
            }
            if (at < 0) throw new InvalidDataException();
            long count = U16(buf, at + 10), offset = U32(buf, at + 16);
            long endPos = length - tail + at;
            if (count == 0xFFFF || offset == 0xFFFFFFFFu || U32(buf, at + 12) == 0xFFFFFFFFu)
            {
                // ZIP64: o localizador fica logo antes e aponta para o registro com os números de 64 bits
                var loc = new byte[20];
                if (endPos < 20) throw new InvalidDataException();
                s.Position = endPos - 20;
                Fill(s, loc, 20);
                if (U32(loc, 0) != SigLocator64) throw new InvalidDataException();
                long end64 = (long)U64(loc, 8);
                var rec = new byte[56];
                if (end64 < 0 || end64 > length - 56) throw new InvalidDataException();
                s.Position = end64;
                Fill(s, rec, 56);
                if (U32(rec, 0) != SigEnd64) throw new InvalidDataException();
                count = (long)U64(rec, 32);
                offset = (long)U64(rec, 48);
            }
            string many = ZipRules.EntriesRefusal(count);
            if (many != null) throw new ZipRefusedException(many);
            if (offset < 0 || offset > length) throw new InvalidDataException();
            var list = new List<Info>((int)Math.Min(count, 1 << 20));
            var head = new byte[CentralSize];
            long pos = offset;
            using (var bs = new BufferedStream(new NoClose(s), Tuning.ZipCopyBuffer))
            {
                bs.Position = pos;
                for (long i = 0; i < count; i++)
                {
                    Fill(bs, head, CentralSize);
                    if (U32(head, 0) != SigCentral) throw new InvalidDataException();
                    list.Add(new Info { Encrypted = (U16(head, 8) & 1) != 0, Crc = U32(head, 16) });
                    long skip = U16(head, 28) + U16(head, 30) + U16(head, 32);
                    pos += CentralSize + skip;
                    if (pos > length) throw new InvalidDataException();
                    bs.Position = pos;
                }
                // o ZipArchive lê registros enquanto houver, declarados ou não: um a mais aqui é a contagem mentindo
                if (pos <= length - 4)
                {
                    Fill(bs, head, 4);
                    if (U32(head, 0) == SigCentral) throw new InvalidDataException();
                }
            }
            return list;
        }

        static void Fill(Stream s, byte[] b, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(b, got, count - got);
                if (n <= 0) throw new InvalidDataException();
                got += n;
            }
        }

        static int U16(byte[] b, int i) { return b[i] | (b[i + 1] << 8); }
        static uint U32(byte[] b, int i) { return (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16)) | ((uint)b[i + 3] << 24); }
        static ulong U64(byte[] b, int i) { return U32(b, i) | ((ulong)U32(b, i + 4) << 32); }

        // O BufferedStream fecharia o arquivo junto.
        sealed class NoClose : Stream
        {
            readonly Stream _s;
            public NoClose(Stream s) { _s = s; }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return true; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return _s.Length; } }
            public override long Position { get { return _s.Position; } set { _s.Position = value; } }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) { return _s.Read(buffer, offset, count); }
            public override long Seek(long offset, SeekOrigin origin) { return _s.Seek(offset, origin); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }

    // Um arquivo ZIP visto como um local só de leitura: "X:\pasta\a.zip" é a raiz e "X:\pasta\a.zip\dentro\b.txt" um
    // arquivo dele. Extrair é uma cópia comum daqui para o disco, com a fila, a pausa, os conflitos, o temporário por
    // arquivo e o desfazer da cópia.
    // Open lê o índice inteiro e recusa o ZIP todo se alguma entrada não puder virar um caminho seguro, se houver senha
    // ou se o que ele declara passar do limite de expansão. Ao ler, cada arquivo é conferido com o tamanho e o CRC
    // declarados: o que o índice prometeu é o máximo que sai.
    // O arquivo só fica aberto durante uma passada do trabalho (PassEnded fecha), e sem deixar gravar nele.
    public sealed class ZipLocation : ILocation, IPassEnd
    {
        sealed class Node
        {
            public string Name, Rel;   // Rel: o caminho dentro do ZIP, com "\"; "" na raiz
            public bool IsDir;
            public int Index = -1;     // a posição em ZipArchive.Entries; -1 numa pasta
            public long Size;
            public uint Crc;
            public DateTime ModifiedUtc;
            public string EntryName;   // o nome como está no ZIP, para conferir ao reabrir
            public List<Node> Children;
        }

        sealed class Slot
        {
            public FileStream File;
            public ZipArchive Archive;
            public ReadOnlyCollection<ZipArchiveEntry> Entries;
            public byte[] Buffer;
            public int Generation;

            public void Close()
            {
                try { Archive.Dispose(); }
                catch (Exception) { }
                try { File.Dispose(); }
                catch (Exception) { }
            }
        }

        readonly string _zip;
        readonly Dictionary<string, Node> _byRel = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        readonly Node _root;
        readonly Stack<Slot> _idle = new Stack<Slot>();
        readonly Encoding _names = ZipRules.LegacyNames();
        int _generation, _entryCount;
        long _zipSize, _fileCount, _totalBytes;
        DateTime _zipModifiedUtc;
        List<ZipDirectory.Info> _infos;   // só durante Open

        ZipLocation(string zipPath)
        {
            _zip = zipPath.TrimEnd('\\');
            _root = new Node { Name = PathUtil.Name(_zip), Rel = "", IsDir = true, Children = new List<Node>() };
            _byRel[""] = _root;
        }

        public string ZipPath { get { return _zip; } }
        public long FileCount { get { return _fileCount; } }
        public long TotalBytes { get { return _totalBytes; } }

        // Os itens do primeiro nível do ZIP, na ordem em que aparecem nele.
        public List<string> TopLevel
        {
            get
            {
                var list = new List<string>(_root.Children.Count);
                foreach (Node n in _root.Children) list.Add(PathOf(n));
                return list;
            }
        }

        // Fora da thread da interface. ZipRefusedException: o ZIP não será extraído, e a mensagem diz por quê. Outra
        // IOException: o arquivo não pôde ser aberto.
        public static ZipLocation Open(string zipPath)
        {
            if (string.IsNullOrEmpty(zipPath)) throw new ArgumentNullException("zipPath");
            var z = new ZipLocation(zipPath);
            Slot slot = null;
            try
            {
                List<ZipDirectory.Info> infos;
                try
                {
                    slot = z.OpenSlot(true);
                    infos = z._infos;
                    z._infos = null;
                    if (infos.Count != slot.Entries.Count) throw new InvalidDataException();
                }
                catch (InvalidDataException) { throw new ZipRefusedException(ZipRules.TextCorrupt); }
                z.Index(slot.Entries, infos);
            }
            finally { if (slot != null) slot.Close(); }
            return z;
        }

        void Index(ReadOnlyCollection<ZipArchiveEntry> entries, List<ZipDirectory.Info> infos)
        {
            _entryCount = entries.Count;
            bool password = false;
            long total = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                ZipArchiveEntry e = entries[i];
                string full = e.FullName;
                string why = ZipRules.CheckEntryName(full);
                if (why != null) throw new ZipRefusedException(why);
                if (infos[i].Encrypted) password = true;
                string n = full.Replace('\\', '/');
                bool isDir = n.EndsWith("/", StringComparison.Ordinal);
                string[] parts = n.TrimEnd('/').Split('/');
                Node parent = _root;
                int folders = isDir ? parts.Length : parts.Length - 1;
                for (int k = 0; k < folders; k++)
                {
                    string rel = parent.Rel.Length == 0 ? parts[k] : parent.Rel + "\\" + parts[k];
                    Node dir;
                    if (!_byRel.TryGetValue(rel, out dir))
                    {
                        dir = new Node { Name = parts[k], Rel = rel, IsDir = true, Children = new List<Node>(), ModifiedUtc = _zipModifiedUtc };
                        _byRel[rel] = dir;
                        parent.Children.Add(dir);
                    }
                    else if (!dir.IsDir) throw new ZipRefusedException(ZipRules.RefusedDuplicate(full));
                    parent = dir;
                }
                if (isDir)
                {
                    parent.ModifiedUtc = TimeOf(e);
                    continue;
                }
                string name = parts[parts.Length - 1];
                string fileRel = parent.Rel.Length == 0 ? name : parent.Rel + "\\" + name;
                if (_byRel.ContainsKey(fileRel)) throw new ZipRefusedException(ZipRules.RefusedDuplicate(full));
                long size = e.Length;
                if (size < 0) throw new ZipRefusedException(ZipRules.TextCorrupt);
                var file = new Node { Name = name, Rel = fileRel, Index = i, Size = size, Crc = infos[i].Crc, ModifiedUtc = TimeOf(e), EntryName = full };
                _byRel[fileRel] = file;
                parent.Children.Add(file);
                _fileCount++;
                total += size;
                if (total < 0) total = long.MaxValue;   // a soma estourou: muito além de qualquer limite
            }
            _totalBytes = total;
            if (password) throw new ZipRefusedException(ZipRules.TextPassword);
            string bomb = ZipRules.ExpansionRefusal(_zipSize, total);
            if (bomb != null) throw new ZipRefusedException(bomb);
        }

        static DateTime TimeOf(ZipArchiveEntry e)
        {
            try { return e.LastWriteTime.UtcDateTime; }
            catch (Exception) { return new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc); }
        }

        // ---- o arquivo aberto ----

        // first: a abertura de Open, que anota o tamanho e a data do arquivo; as seguintes conferem com eles.
        Slot OpenSlot(bool first)
        {
            Item st = FsLocation.Instance.Stat(_zip);
            if (st == null || st.IsDir) throw new FileNotFoundException("O arquivo ZIP não existe mais. (" + _zip + ")", _zip);
            if (first)
            {
                _zipSize = st.Size;
                _zipModifiedUtc = st.ModifiedUtc;
                _root.ModifiedUtc = st.ModifiedUtc;
            }
            else if (st.Size != _zipSize || st.ModifiedUtc != _zipModifiedUtc) throw new IOException(ZipRules.TextChanged);
            SafeFileHandle h = Native.CreateFileW(PathUtil.Long(_zip), Native.GENERIC_READ, Native.FILE_SHARE_READ, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
            if (h.IsInvalid)
            {
                Exception ex = Native.LastError(_zip);
                h.Dispose();
                throw ex;
            }
            FileStream fs = null;
            try
            {
                fs = new FileStream(h, FileAccess.Read, Tuning.ZipCopyBuffer);
                // antes do ZipArchive: Entries cria um objeto por entrada, e a contagem é conferida aqui primeiro
                if (first) _infos = ZipDirectory.Read(fs);
                var archive = new ZipArchive(fs, ZipArchiveMode.Read, true, _names);
                var slot = new Slot { File = fs, Archive = archive, Entries = archive.Entries, Buffer = new byte[Tuning.ZipCopyBuffer] };
                if (!first && slot.Entries.Count != _entryCount)
                {
                    slot.Close();
                    throw new IOException(ZipRules.TextChanged);
                }
                return slot;
            }
            catch (InvalidDataException)
            {
                if (fs != null) fs.Dispose(); else h.Dispose();
                if (first) throw;
                throw new IOException(ZipRules.TextChanged);
            }
            catch
            {
                if (fs != null) fs.Dispose(); else h.Dispose();
                throw;
            }
        }

        Slot Take()
        {
            int generation;
            lock (_idle)
            {
                if (_idle.Count > 0) return _idle.Pop();
                generation = _generation;
            }
            Slot s = OpenSlot(false);
            s.Generation = generation;
            return s;
        }

        void Give(Slot s)
        {
            lock (_idle)
            {
                if (s.Generation == _generation && _idle.Count < Tuning.ZipOpenMax)
                {
                    _idle.Push(s);
                    return;
                }
            }
            s.Close();
        }

        // Fecha o arquivo ZIP: quem ainda está lendo termina e fecha o seu; a próxima leitura abre de novo.
        public void PassEnded()
        {
            var gone = new List<Slot>();
            lock (_idle)
            {
                _generation++;
                while (_idle.Count > 0) gone.Add(_idle.Pop());
            }
            foreach (Slot s in gone) s.Close();
        }

        // ---- caminhos ----

        string PathOf(Node n)
        {
            return n.Rel.Length == 0 ? _zip : _zip + "\\" + n.Rel;
        }

        Node Find(string path)
        {
            if (path == null) return null;
            string p = path.TrimEnd('\\');
            if (p.Length == _zip.Length) return string.Equals(p, _zip, StringComparison.OrdinalIgnoreCase) ? _root : null;
            if (p.Length < _zip.Length + 2 || p[_zip.Length] != '\\' || !p.StartsWith(_zip, StringComparison.OrdinalIgnoreCase)) return null;
            Node n;
            return _byRel.TryGetValue(p.Substring(_zip.Length + 1), out n) ? n : null;
        }

        static Item ItemOf(Node n)
        {
            return new Item
            {
                Name = n.Name, Size = n.IsDir ? 0 : n.Size, ModifiedUtc = n.ModifiedUtc, CreatedUtc = n.ModifiedUtc,
                Flags = n.IsDir ? ItemFlags.Directory : ItemFlags.None
            };
        }

        // ---- ILocation: ler ----

        public void List(string dir, Action<IList<Item>> onChunk, CancellationToken ct)
        {
            Node d = Find(dir);
            if (d == null || !d.IsDir) throw new DirectoryNotFoundException("A pasta não existe no ZIP. (" + dir + ")");
            string folder = PathOf(d);
            var chunk = new List<Item>(Math.Min(d.Children.Count, Tuning.ListChunk));
            foreach (Node n in d.Children)
            {
                ct.ThrowIfCancellationRequested();
                Item it = ItemOf(n);
                it.Dir = folder;
                chunk.Add(it);
                if (chunk.Count < Tuning.ListChunk) continue;
                onChunk(chunk);
                chunk = new List<Item>(Tuning.ListChunk);
            }
            if (chunk.Count > 0) onChunk(chunk);
        }

        public Item Stat(string path)
        {
            Node n = Find(path);
            if (n == null) return null;
            Item it = ItemOf(n);
            it.Path = PathOf(n);
            return it;
        }

        public IReader OpenRead(string path, long sizeHint, bool noCache, bool readAhead = false)
        {
            Node n = Find(path);
            if (n == null) throw new FileNotFoundException("O arquivo não existe no ZIP. (" + path + ")", path);
            if (n.IsDir) throw new IOException("É uma pasta. (" + path + ")");
            Slot slot = Take();
            try
            {
                ZipArchiveEntry e = slot.Entries[n.Index];
                if (e.Length != n.Size || !string.Equals(e.FullName, n.EntryName, StringComparison.Ordinal)) throw new IOException(ZipRules.TextChanged);
                Stream s;
                try { s = e.Open(); }
                catch (InvalidDataException) { throw new IOException(ZipRules.TextEntryUnreadable); }
                return new Reader(this, slot, s, n.Size, n.Crc);
            }
            catch
            {
                Give(slot);
                throw;
            }
        }

        sealed class Reader : IReader
        {
            readonly ZipLocation _owner;
            readonly Slot _slot;
            readonly Stream _stream;
            readonly long _declared;
            readonly uint _expected;
            long _read;
            uint _crc;
            bool _checked;
            volatile bool _cancelled;
            int _disposed;

            public Reader(ZipLocation owner, Slot slot, Stream stream, long declared, uint expected)
            {
                _owner = owner;
                _slot = slot;
                _stream = stream;
                _declared = declared;
                _expected = expected;
            }

            // O bloco sai cheio, menos o último (o gravador sem cache do disco só aceita o último incompleto).
            public int Read(Block b)
            {
                int filled = 0;
                byte[] buf = _slot.Buffer;
                while (filled < b.Capacity && !_checked)
                {
                    if (_cancelled) throw new OperationCanceledException();
                    int n = Pull(buf, Math.Min(buf.Length, b.Capacity - filled));
                    if (n <= 0)
                    {
                        Check();
                        break;
                    }
                    _read += n;
                    // nunca sai mais do que o índice declarou (e que o limite de expansão aceitou)
                    if (_read > _declared) throw new IOException(ZipRules.TextEntryTooBig);
                    _crc = Crc32.Update(_crc, buf, n);
                    Marshal.Copy(buf, 0, b.Ptr + filled, n);
                    filled += n;
                    // o arquivo é conferido antes de o último bloco ser entregue: um arquivo errado não chega a ser gravado inteiro
                    if (_read == _declared)
                    {
                        if (Pull(buf, 1) > 0) throw new IOException(ZipRules.TextEntryTooBig);
                        Check();
                    }
                }
                b.Count = filled;
                return filled;
            }

            int Pull(byte[] buf, int count)
            {
                try { return _stream.Read(buf, 0, count); }
                catch (InvalidDataException) { throw new IOException(ZipRules.TextEntryCorrupt); }
            }

            void Check()
            {
                if (_read != _declared || _crc != _expected) throw new IOException(ZipRules.TextEntryCorrupt);
                _checked = true;
            }

            public void Cancel() { _cancelled = true; }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                try { _stream.Dispose(); }
                catch (Exception) { }
                _owner.Give(_slot);
            }
        }

        // ---- ILocation: o que um ZIP aberto para leitura não faz ----

        public IWriter OpenWrite(string finalPath, long sizeHint) { throw new IOException(ZipRules.TextReadOnly); }
        public void CreateDir(string path) { throw new IOException(ZipRules.TextReadOnly); }
        public void Rename(string path, string newPath) { throw new IOException(ZipRules.TextReadOnly); }
        public void DeletePermanent(string path) { throw new IOException(ZipRules.TextReadOnly); }
        public void DeletePermanent(string path, Action checkpoint, Action<string> deleted) { throw new IOException(ZipRules.TextReadOnly); }
        public void RemoveEmptyDir(string path) { throw new IOException(ZipRules.TextReadOnly); }
        public bool CanRecycle(string path) { return false; }
        public IList<string> Recycle(IList<string> paths) { throw new IOException(ZipRules.TextReadOnly); }
        public void Restore(string token, string originalPath) { throw new IOException(ZipRules.TextReadOnly); }
        public long FreeSpace(string path) { return -1; }
        public bool SameVolume(string a, string b) { return false; }

        // Um item de dentro do ZIP não é nenhum item do disco: sem identidade, e o caminho de verdade é o próprio
        // (nunca fica acima de uma pasta de destino).
        public string FileId(string path) { return null; }
        public string RealPath(string path) { return Find(path) == null ? null : path; }

        // Para a fila e para a espera por dispositivo, o ZIP está onde o arquivo dele está.
        public string VolumeOf(string path) { return FsLocation.Instance.VolumeOf(_zip); }
        public string DeviceKey(string path) { return FsLocation.Instance.DeviceKey(_zip); }
        public DeviceKind KindOf(string path) { return FsLocation.Instance.KindOf(_zip); }
        public bool IsOnline(string path) { return FsLocation.Instance.IsOnline(_zip); }
    }

    // O ZIP sendo criado: recebe os bytes do ZipArchive e os entrega ao gravador do destino em blocos cheios (só o último
    // sai incompleto, como o gravador sem cache exige). Não volta atrás: o ZipArchive grava então o tamanho e o CRC de
    // cada arquivo depois dos dados dele.
    sealed class BlockWriteStream : Stream
    {
        readonly IWriter _writer;
        Block _block = BlockPool.Rent();
        long _written;

        public BlockWriteStream(IWriter writer) { _writer = writer; }

        // Depois de uma falha o ZIP não será aproveitado: o que o ZipArchive ainda tentar gravar ao fechar é descartado.
        public bool Dead;

        public long Written { get { return _written; } }

        public override bool CanRead { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return true; } }
        public override long Length { get { return _written; } }
        // O ZipArchive do .NET Framework pergunta a posição para saber quanto cada arquivo ocupou; mudar não pode.
        public override long Position { get { return _written; } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Dead)
            {
                _written += count;   // descartado, mas a conta de quem escreve continua andando
                return;
            }
            if (_block == null) throw new ObjectDisposedException("BlockWriteStream");
            try
            {
                while (count > 0)
                {
                    int n = Math.Min(count, _block.Capacity - _block.Count);
                    Marshal.Copy(buffer, offset, _block.Ptr + _block.Count, n);
                    _block.Count += n;
                    offset += n;
                    count -= n;
                    _written += n;
                    if (_block.Count < _block.Capacity) continue;
                    _writer.Write(_block);
                    _block.Count = 0;
                }
            }
            catch
            {
                Dead = true;
                throw;
            }
        }

        // O último bloco, incompleto. Depois disto nada mais é gravado.
        public void Finish()
        {
            if (Dead || _block == null) return;
            if (_block.Count > 0) _writer.Write(_block);
            _block.Count = 0;
            Dead = true;
        }

        protected override void Dispose(bool disposing)
        {
            Block b = _block;
            _block = null;
            Dead = true;
            if (b != null) BlockPool.Return(b);
            base.Dispose(disposing);
        }
    }
}
