using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PathGrid.Core
{
    // O que a limpeza de temporários órfãos fez.
    public sealed class OrphanCleanup
    {
        public int Deleted;   // temporários apagados
        public int Kept;      // anotações que ficaram para a próxima abertura (unidade fora, arquivo preso)
        public int Refused;   // linhas que não são um temporário do PathGrid: nada foi tocado
    }

    // Anota em disco o nome de cada temporário de cópia antes de ele ser criado, para que uma queda (energia, processo
    // morto) não deixe sobras para sempre: na abertura seguinte, o que foi anotado por um processo que não existe mais é
    // apagado. Só é apagado o caminho exato anotado, e só se o nome tem a forma de PathUtil.UniqueTemp: nunca se procura
    // por nome parecido numa pasta.
    //
    // Cada processo tem o seu arquivo (pasta "temps" das configurações) e o mantém aberto sem deixar outro gravar: é por
    // aí que se sabe quem está vivo. Quem consegue abrir o arquivo de outro com exclusividade sabe que o dono morreu.
    // Desligado até Enable: os testes e o medidor não escrevem nas configurações de verdade.
    public static class TempRegistry
    {
        const string Ext = ".lst";
        const string Area = "Temporários órfãos";

        static readonly object Sync = new object();
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static readonly HashSet<string> Open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // em gravação agora
        static readonly HashSet<string> Left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // nem o Abort apagou
        static string _dir;        // null: desligado
        static FileStream _file;   // criado no primeiro temporário
        static bool _broken;       // não deu para anotar: já foi para o registro uma vez
        static bool _flushing;
        static long _lastFlush = long.MinValue / 2;

        // Não toca o disco: o arquivo nasce no primeiro temporário, na thread da cópia.
        public static void Enable(string dir)
        {
            lock (Sync)
            {
                CloseFile(false);
                _dir = dir;
                _broken = false;
                Open.Clear();
                Left.Clear();
            }
        }

        // Ao sair. Sem cópia no meio e sem sobra, o arquivo deste processo sai; senão fica para a próxima abertura.
        public static void Close()
        {
            lock (Sync)
            {
                CloseFile(Open.Count == 0 && Left.Count == 0);
                _dir = null;
                Open.Clear();
                Left.Clear();
            }
        }

        static void CloseFile(bool delete)
        {
            FileStream f = _file;
            _file = null;
            if (f == null) return;
            string name = f.Name;
            try { f.Dispose(); }
            catch (Exception) { }
            if (!delete) return;
            try { File.Delete(name); }
            catch (Exception) { }
        }

        // Antes de o gravador criar o temporário. Nunca lança: a cópia não falha porque a anotação não pôde ser feita.
        internal static void Opening(string temp)
        {
            lock (Sync)
            {
                if (_dir == null) return;
                try
                {
                    Open.Add(temp);
                    if (_file == null)
                    {
                        Directory.CreateDirectory(_dir);
                        _file = Create(_dir, new string[0], FileShare.Read);
                    }
                    else if (_file.Length > Tuning.TempRegistryMaxBytes)
                    {
                        try
                        {
                            Rotate();   // o arquivo novo já leva este temporário (está em Open)
                            return;
                        }
                        catch (Exception ex)
                        {
                            // não deu para criar o novo: o antigo continua inteiro e recebe a anotação
                            if (!_broken) Log.Error(Area, ex);
                            _broken = true;
                        }
                    }
                    Line(_file, '+', temp);
                    _file.Flush();   // até o sistema: sobrevive ao processo morto
                    // Até o disco (queda de energia), sem segurar a cópia e no máximo uma vez a cada tanto; no intervalo
                    // vale a gravação atrasada do próprio Windows.
                    long now = Clock.ElapsedMilliseconds;
                    if (!_flushing && now - _lastFlush >= Tuning.TempRegistryFlushMs)
                    {
                        _flushing = true;
                        Starter.Shared.Run(FlushToDisk);
                    }
                }
                catch (Exception ex)
                {
                    if (!_broken) Log.Error(Area, ex);
                    _broken = true;
                }
            }
        }

        // O nome anotado não pôde ser criado (já existe, por exemplo): não é deste processo, e a anotação é desfeita.
        internal static void Cancel(string temp)
        {
            lock (Sync)
            {
                if (_dir == null) return;
                Open.Remove(temp);
                try
                {
                    if (_file == null) return;
                    Line(_file, '-', temp);
                    _file.Flush();
                }
                catch (Exception) { }
            }
        }

        // O gravador terminou. left: o temporário ficou no disco (nem o Abort conseguiu apagar).
        internal static void Finished(string temp, bool left)
        {
            lock (Sync)
            {
                if (_dir == null) return;
                Open.Remove(temp);
                if (left) Left.Add(temp);
                else Left.Remove(temp);
            }
        }

        static List<string> Current()
        {
            var all = new List<string>(Open);
            all.AddRange(Left);
            return all;
        }

        static void Line(FileStream f, char mark, string temp)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(mark + temp + "\r\n");
            f.Write(bytes, 0, bytes.Length);
        }

        // O registro cresceu: passa para um arquivo novo só com o que ainda interessa. O antigo nunca é truncado; só sai
        // depois que o novo está inteiro no disco, então uma queda no meio deixa pelo menos um dos dois completo (os dois,
        // no pior caso: a limpeza lê ambos). Chamar com Sync tomado.
        static void Rotate()
        {
            FileStream old = _file;
            FileStream fresh = Create(_dir, Current(), FileShare.Read);
            _file = fresh;
            string name = old.Name;
            try { old.Dispose(); }
            catch (Exception) { }
            try { File.Delete(name); }
            catch (Exception) { }   // preso por alguém: fica para a limpeza da próxima abertura
        }

        // Um registro novo, com as anotações dadas já descarregadas no disco.
        static FileStream Create(string dir, IList<string> temps, FileShare share)
        {
            string path = Path.Combine(dir, Guid.NewGuid().ToString("N") + Ext);
            var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, share, 4096);
            try
            {
                foreach (string t in temps) Line(f, '+', t);
                f.Flush();
                if (temps.Count > 0 && !Native.FlushFileBuffers(f.SafeFileHandle)) throw new IOException("Não foi possível descarregar o registro de temporários.");
                return f;
            }
            catch
            {
                f.Dispose();
                try { File.Delete(path); }
                catch (Exception) { }
                throw;
            }
        }

        static void FlushToDisk()
        {
            try
            {
                FileStream f;
                lock (Sync) f = _file;
                // pelo handle, fora do cadeado: o FileStream já entregou tudo ao sistema em cada anotação
                if (f != null) Native.FlushFileBuffers(f.SafeFileHandle);
            }
            catch (Exception) { }   // o arquivo foi fechado no meio
            finally
            {
                lock (Sync)
                {
                    _flushing = false;
                    _lastFlush = Clock.ElapsedMilliseconds;
                }
            }
        }

        // Apaga o que processos que não existem mais deixaram anotado. Toca o disco: fora da thread da interface.
        public static OrphanCleanup CleanOrphans()
        {
            var r = new OrphanCleanup();
            string dir;
            lock (Sync) dir = _dir;
            if (dir == null) return r;
            string[] files;
            try
            {
                if (!Directory.Exists(dir)) return r;
                files = Directory.GetFiles(dir, "*" + Ext);
            }
            catch (Exception ex)
            {
                Log.Error(Area, ex);
                return r;
            }
            foreach (string f in files)
            {
                try { CleanOne(f, r); }
                catch (Exception ex) { Log.Error(Area, ex); }
            }
            if (r.Deleted + r.Kept + r.Refused > 0)
                Log.Info(Area, "apagados " + r.Deleted + ", para a próxima abertura " + r.Kept + ", recusados " + r.Refused);
            return r;
        }

        static void CleanOne(string file, OrphanCleanup r)
        {
            FileStream fs;
            // O dono vivo mantém o arquivo aberto e não deixa outro gravar: a abertura exclusiva falha. Outro processo
            // limpando o mesmo arquivo agora também faz falhar.
            try { fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            var keep = new List<string>();
            using (fs)
            {
                // Grande demais para ser um registro deste programa (ele é refeito ao passar de TempRegistryMaxBytes): não
                // é lido, nada é apagado por ele, e o arquivo fica onde está.
                if (fs.Length > Tuning.TempRegistryReadMaxBytes)
                {
                    r.Refused++;
                    Log.Info(Area, "registro grande demais, ignorado (" + fs.Length + " bytes): " + file);
                    return;
                }
                DateTime written = File.GetLastWriteTimeUtc(file);
                bool old = (DateTime.UtcNow - written).TotalDays > Tuning.TempRegistryKeepDays;
                var rootGone = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                List<string> noted = Read(fs);
                foreach (string temp in noted)
                {
                    if (!Remove(temp, rootGone, r)) continue;
                    if (old) Log.Info(Area, "anotação antiga abandonada, o arquivo pode ter ficado: " + temp);
                    else keep.Add(temp);
                }
                r.Kept += keep.Count;
                if (keep.Count == noted.Count && keep.Count > 0) return;   // nada mudou: o arquivo (e a data dele, que conta o prazo) fica como está
                if (keep.Count > 0)
                {
                    // O que sobrou vai para um arquivo novo, inteiro no disco antes de o antigo sair; a data do antigo
                    // continua valendo para o prazo de abandono.
                    string fresh;
                    using (FileStream f = Create(Path.GetDirectoryName(file), keep, FileShare.None)) fresh = f.Name;
                    try { File.SetLastWriteTimeUtc(fresh, written); }
                    catch (Exception) { }
                }
            }
            File.Delete(file);
        }

        // Os temporários anotados e não desfeitos, na ordem. A última linha sem fim de linha é uma gravação cortada e não vale.
        static List<string> Read(FileStream fs)
        {
            var bytes = new byte[fs.Length];
            int got = 0;
            while (got < bytes.Length)
            {
                int n = fs.Read(bytes, got, bytes.Length - got);
                if (n <= 0) break;
                got += n;
            }
            string text = new UTF8Encoding(false).GetString(bytes, 0, got);
            var order = new List<string>();
            var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int start = 0;
            while (true)
            {
                int end = text.IndexOf('\n', start);
                if (end < 0) break;
                string line = text.Substring(start, end - start).TrimEnd('\r');
                start = end + 1;
                if (line.Length < 2) continue;
                string temp = line.Substring(1);
                if (line[0] == '+') { if (live.Add(temp)) order.Add(temp); }
                else if (line[0] == '-') live.Remove(temp);
            }
            var result = new List<string>();
            foreach (string t in order) if (live.Contains(t)) result.Add(t);
            return result;
        }

        // Devolve true se a anotação deve ficar para a próxima abertura.
        static bool Remove(string temp, Dictionary<string, bool> rootGone, OrphanCleanup r)
        {
            string root;
            try
            {
                // Só o caminho completo de um nome com a forma do temporário atual; qualquer outra coisa (linha estragada
                // por uma queda, nome antigo) não é tocada.
                if (!Path.IsPathRooted(temp) || !PathUtil.IsTempName(PathUtil.Name(temp)))
                {
                    r.Refused++;
                    return false;
                }
                root = Path.GetPathRoot(temp);
            }
            catch (Exception)
            {
                r.Refused++;
                return false;
            }
            bool gone;
            if (rootGone.TryGetValue(root, out gone) && gone) return true;   // unidade fora: não consulta arquivo por arquivo
            string lp = PathUtil.Long(temp);
            uint attrs = Native.GetFileAttributesW(lp);
            if (attrs == Native.INVALID_FILE_ATTRIBUTES)
            {
                int code = Marshal.GetLastWin32Error();
                if (code == Native.ERROR_FILE_NOT_FOUND) return false;   // já saiu (virou o nome final ou foi apagado)
                if (!rootGone.TryGetValue(root, out gone))
                {
                    gone = !Directory.Exists(root);
                    rootGone[root] = gone;
                }
                if (code == Native.ERROR_PATH_NOT_FOUND && !gone) return false;   // a pasta saiu, com a unidade presente
                return true;   // unidade fora, rede caída, acesso negado: tenta na próxima abertura
            }
            if ((attrs & (Native.FILE_ATTRIBUTE_DIRECTORY | Native.FILE_ATTRIBUTE_REPARSE_POINT)) != 0)
            {
                r.Refused++;   // o gravador só cria arquivo comum
                return false;
            }
            bool readOnly = (attrs & Native.FILE_ATTRIBUTE_READONLY) != 0;   // o temporário já tinha os atributos da origem
            if (readOnly) Native.SetFileAttributesW(lp, Native.FILE_ATTRIBUTE_NORMAL);
            if (Native.DeleteFileW(lp))
            {
                r.Deleted++;
                Log.Info(Area, "apagado o temporário de uma cópia interrompida: " + temp);
                return false;
            }
            int error = Marshal.GetLastWin32Error();
            if (error == Native.ERROR_FILE_NOT_FOUND) return false;
            if (readOnly) Native.SetFileAttributesW(lp, attrs);
            Log.Info(Area, "não foi possível apagar (erro " + error + "): " + temp);
            return true;
        }
    }
}
