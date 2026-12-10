using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace PathGrid.Core
{
    // Configurações salvas em settings.json. Nunca lança para quem chama: arquivo ausente ou danificado = padrões.
    public static class Settings
    {
        static readonly object Sync = new object();
        static string _dir;
        static Dictionary<string, object> _data;   // null: ainda não carregado
        // O arquivo existe e não pôde ser lido: _data tem só o que mudou desde então, e nada é gravado até ele ser lido
        // (gravar trocaria os favoritos e o resto do arquivo bom por essas poucas chaves).
        static bool _loadFailed;

        // Padrão %AppData%\PathGrid; os testes trocam. Trocar descarta o que está na memória.
        public static string Dir
        {
            get
            {
                string d = _dir;
                if (d != null) return d;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PathGrid");
            }
            set
            {
                lock (Sync) { _dir = value; _data = null; _loadFailed = false; }
            }
        }

        public static string Get(string key, string def)
        {
            lock (Sync)
            {
                object v;
                if (key != null && Load().TryGetValue(key, out v) && v is string) return (string)v;
                return def;
            }
        }

        public static void Set(string key, string value)
        {
            Store(key, value);
        }

        public static IList<string> GetList(string key)
        {
            var result = new List<string>();
            lock (Sync)
            {
                object v;
                if (key != null && Load().TryGetValue(key, out v) && v is IEnumerable && !(v is string))
                {
                    foreach (object o in (IEnumerable)v)
                        if (o is string) result.Add((string)o);
                }
            }
            return result;
        }

        public static void SetList(string key, IList<string> v)
        {
            var copy = new List<string>();
            if (v != null) copy.AddRange(v);
            Store(key, copy);
        }

        static void Store(string key, object value)
        {
            if (key == null) return;
            Exception failure = null;
            lock (Sync)
            {
                Dictionary<string, object> data = Load();
                if (_loadFailed)
                {
                    Dictionary<string, object> disk = ReadFile();
                    if (disk != null)
                    {
                        // o que mudou enquanto o arquivo não abria vale por cima do que está nele
                        foreach (KeyValuePair<string, object> kv in data) disk[kv.Key] = kv.Value;
                        _data = data = disk;
                        _loadFailed = false;
                    }
                }
                data[key] = value;
                if (!_loadFailed) failure = Save();
            }
            // fora do lock: o registro consulta Settings.Dir
            if (failure != null) Log.Error("Settings", failure);
        }

        // O arquivo existia e não pôde ser lido: o que Get devolve são os padrões, não o que o dono gravou. Quem vai
        // gravar uma lista por cima da que está no arquivo (favoritos) confere antes, para não trocar a lista salva
        // por uma que partiu do vazio. Tenta ler de novo; true quando o conteúdo de verdade está carregado.
        public static bool Recover()
        {
            lock (Sync)
            {
                Dictionary<string, object> data = Load();
                if (!_loadFailed) return true;
                Dictionary<string, object> disk = ReadFile();
                if (disk == null) return false;
                foreach (KeyValuePair<string, object> kv in data) disk[kv.Key] = kv.Value;   // o que mudou nesse meio-tempo vale
                _data = disk;
                _loadFailed = false;
                return true;
            }
        }

        // Chamar com Sync tomado.
        static Dictionary<string, object> Load()
        {
            if (_data != null) return _data;
            Dictionary<string, object> data = ReadFile();
            _loadFailed = data == null;
            _data = data ?? new Dictionary<string, object>(StringComparer.Ordinal);
            return _data;
        }

        // Chamar com Sync tomado. null: o arquivo existe e não pôde ser lido (preso por outro programa, sem permissão).
        // Ausente, vazio ou inválido não é falha: são os padrões.
        static Dictionary<string, object> ReadFile()
        {
            var data = new Dictionary<string, object>(StringComparer.Ordinal);
            string file = FilePath();
            try
            {
                if (File.Exists(file))
                {
                    string text = ReadText(file);
                    if (text.Trim().Length > 0)
                    {
                        IDictionary<string, object> raw = null;
                        try
                        {
                            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                            raw = ser.DeserializeObject(text) as IDictionary<string, object>;
                        }
                        catch (Exception) { }
                        if (raw != null)
                            foreach (KeyValuePair<string, object> kv in raw) data[kv.Key] = kv.Value;
                        else KeepBad(file);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Settings", ex);
                return null;
            }
            return data;
        }

        // Uma segunda tentativa cobre o antivírus ou outro programa com o arquivo aberto por um instante.
        static string ReadText(string file)
        {
            try { return File.ReadAllText(file, Encoding.UTF8); }
            catch (IOException)
            {
                System.Threading.Thread.Sleep(Tuning.SettingsRetryMs);
                return File.ReadAllText(file, Encoding.UTF8);
            }
        }

        // O arquivo que não pôde ser lido fica de lado, para o próximo salvamento não destruí-lo sem aviso.
        static void KeepBad(string file)
        {
            try
            {
                string bad = file + ".bad";
                if (File.Exists(bad)) File.Delete(bad);
                File.Move(file, bad);
                Log.Info("Settings", "settings.json inválido guardado como settings.json.bad");
            }
            catch (Exception ex) { Log.Error("Settings", ex); }
        }

        // Chamar com Sync tomado. Devolve a falha, se houve.
        static Exception Save()
        {
            string tmp = null;
            try
            {
                string dir = Dir;
                Directory.CreateDirectory(dir);
                string file = FilePath();
                tmp = file + ".tmp";
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                File.WriteAllText(tmp, ser.Serialize(_data), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
                return null;
            }
            catch (Exception ex)
            {
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
                return ex;
            }
        }

        static string FilePath()
        {
            return Path.Combine(Dir, "settings.json");
        }
    }
}
