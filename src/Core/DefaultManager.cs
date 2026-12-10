using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace PathGrid.Core
{
    // Onde "ser o gerenciador padrão" mexe. Os testes trocam a chave e os arquivos.
    public sealed class DefaultPlace
    {
        public string ClassesKey;   // em HKCU; de verdade, Software\Classes
        public string BackupFile;   // o estado anterior das chaves; existir quer dizer "ligado"
        public string RescueFile;   // um .reg que desfaz tudo com dois cliques, sem o programa
        public bool NotifyShell;    // avisar o Windows de que as associações mudaram

        public static DefaultPlace Default()
        {
            return new DefaultPlace
            {
                ClassesKey = @"Software\Classes",
                BackupFile = Path.Combine(Settings.Dir, "padrao-anterior.json"),
                RescueFile = Path.Combine(Settings.Dir, "restaurar-padrao.reg"),
                NotifyShell = true
            };
        }
    }

    // Liga e desliga o PathGrid como o programa que abre pastas. Só grava em HKCU\Software\Classes. Antes de gravar,
    // guarda o que havia em cada chave; desligar devolve exatamente aquilo, inclusive apagando as chaves que não existiam.
    public static class DefaultManager
    {
        const string WinE = @"CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command";

        // As chaves de comando, relativas a ClassesKey. A do Win+E não recebe pasta.
        static readonly string[] Commands =
        {
            @"Folder\shell\open\command", @"Folder\shell\explore\command", @"Directory\shell\open\command",
            @"Drive\shell\open\command", WinE
        };

        public static bool IsOn(DefaultPlace p) { return File.Exists(p.BackupFile); }

        static string CommandFor(string key, string exe) { return key == WinE ? "\"" + exe + "\"" : "\"" + exe + "\" \"%1\""; }

        // true: todas as chaves mandam abrir este executável.
        public static bool PointsTo(DefaultPlace p, string exe)
        {
            foreach (string c in Commands)
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(p.ClassesKey + "\\" + c))
                {
                    if (k == null) return false;
                    if (!string.Equals(k.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, CommandFor(c, exe), StringComparison.OrdinalIgnoreCase)) return false;
                }
            return true;
        }

        // Guarda o estado anterior e o .reg de resgate (se ainda não há: ligar de novo não troca a cópia boa), e só então
        // grava as chaves.
        public static void TurnOn(DefaultPlace p, string exe)
        {
            if (!IsOn(p))
            {
                var keys = new List<object>();
                var created = new List<string>();
                foreach (string c in Commands)
                {
                    string full = p.ClassesKey + "\\" + c;
                    keys.Add(Snapshot(full));
                    string top = TopMissing(p.ClassesKey, c);
                    if (top != null && !created.Contains(top)) created.Add(top);
                }
                var doc = new Dictionary<string, object> { { "keys", keys }, { "created", created } };
                Directory.CreateDirectory(Path.GetDirectoryName(p.BackupFile));
                File.WriteAllText(p.RescueFile, RescueText(keys, created), Encoding.Unicode);
                string tmp = p.BackupFile + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(doc), new UTF8Encoding(false));
                File.Move(tmp, p.BackupFile);
            }
            foreach (string c in Commands)
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.ClassesKey + "\\" + c))
                {
                    k.SetValue("", CommandFor(c, exe));
                    k.SetValue("DelegateExecute", "");   // anula o do sistema, que mandaria para o Explorer
                }
            Notify(p);
        }

        // Devolve o registro ao que era e apaga a cópia. false: não estava ligado (nada a desfazer).
        public static bool TurnOff(DefaultPlace p)
        {
            if (!IsOn(p)) return false;
            var doc = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(p.BackupFile, Encoding.UTF8)) as IDictionary<string, object>;
            if (doc == null) throw new IOException("A cópia do estado anterior está ilegível: " + p.BackupFile + ". Use o arquivo " + p.RescueFile + ".");
            foreach (object o in (object[])doc["keys"]) Restore((IDictionary<string, object>)o);
            foreach (object o in (object[])doc["created"]) DeleteEmptyTree((string)o);
            File.Delete(p.BackupFile);
            try { File.Delete(p.RescueFile); } catch (Exception) { }
            Notify(p);
            return true;
        }

        // A cada início: ligado, mas as chaves apontam para outro lugar (o programa mudou de pasta)? Regrava.
        public static void Refresh(DefaultPlace p, string exe)
        {
            if (IsOn(p) && !PointsTo(p, exe)) TurnOn(p, exe);
        }

        // ------------------------------------------------------------ estado anterior

        static Dictionary<string, object> Snapshot(string full)
        {
            var d = new Dictionary<string, object> { { "path", full } };
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(full))
            {
                d["existed"] = k != null;
                var values = new List<object>();
                if (k != null)
                    foreach (string name in k.GetValueNames())
                    {
                        RegistryValueKind kind = k.GetValueKind(name);
                        object v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        object data;
                        if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString) data = (string)v;
                        else if (kind == RegistryValueKind.DWord) data = ((int)v).ToString();
                        else if (kind == RegistryValueKind.QWord) data = ((long)v).ToString();
                        else if (kind == RegistryValueKind.MultiString) data = (string[])v;
                        else data = Convert.ToBase64String(v as byte[] ?? new byte[0]);
                        values.Add(new Dictionary<string, object> { { "name", name }, { "kind", (int)kind }, { "data", data } });
                    }
                d["values"] = values;
            }
            return d;
        }

        static void Restore(IDictionary<string, object> key)
        {
            string full = (string)key["path"];
            if (!(bool)key["existed"])
            {
                // a chave é nossa: sai, a não ser que alguém tenha posto subchaves nela nesse meio-tempo
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(full, true))
                {
                    if (k == null) return;
                    foreach (string name in k.GetValueNames()) k.DeleteValue(name, false);
                    if (k.SubKeyCount > 0) return;
                }
                Registry.CurrentUser.DeleteSubKey(full, false);
                return;
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(full))
            {
                foreach (string name in k.GetValueNames()) k.DeleteValue(name, false);
                foreach (object o in (object[])key["values"])
                {
                    var v = (IDictionary<string, object>)o;
                    var kind = (RegistryValueKind)Convert.ToInt32(v["kind"]);
                    object data = v["data"];
                    object real;
                    if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString) real = (string)data;
                    else if (kind == RegistryValueKind.DWord) real = int.Parse((string)data);
                    else if (kind == RegistryValueKind.QWord) real = long.Parse((string)data);
                    else if (kind == RegistryValueKind.MultiString) real = Array.ConvertAll((object[])data, delegate(object x) { return (string)x; });
                    else real = Convert.FromBase64String((string)data);
                    k.SetValue((string)v["name"], real, kind);
                }
            }
        }

        // O ancestral mais alto de ClassesKey\rel que ainda não existe (caminho completo), ou null se o pai direto existe.
        static string TopMissing(string classes, string rel)
        {
            string[] parts = rel.Split('\\');
            string at = classes;
            for (int i = 0; i < parts.Length - 1; i++)   // a própria chave de comando é tratada por Snapshot/Restore
            {
                at += "\\" + parts[i];
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(at))
                    if (k == null) return at;
            }
            return null;
        }

        // Apaga a chave e as subchaves que ficaram vazias; o que tiver valor ou subchave com conteúdo fica.
        static bool DeleteEmptyTree(string full)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(full, true))
            {
                if (k == null) return true;
                bool empty = k.ValueCount == 0;
                foreach (string sub in k.GetSubKeyNames())
                    if (!DeleteEmptyTree(full + "\\" + sub)) empty = false;
                if (!empty) return false;
            }
            Registry.CurrentUser.DeleteSubKey(full, false);
            return true;
        }

        // ------------------------------------------------------------ resgate

        static string RescueText(List<object> keys, List<string> created)
        {
            var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n; PathGrid: devolve as chaves de abrir pastas ao que eram antes de ele virar o padrao.\r\n\r\n");
            foreach (object o in keys)
            {
                var key = (Dictionary<string, object>)o;
                string hk = @"HKEY_CURRENT_USER\" + (string)key["path"];
                sb.Append("[-").Append(hk).Append("]\r\n");
                if (!(bool)key["existed"]) { sb.Append("\r\n"); continue; }
                sb.Append("[").Append(hk).Append("]\r\n");
                foreach (object vo in (List<object>)key["values"])
                {
                    var v = (Dictionary<string, object>)vo;
                    string name = (string)v["name"];
                    var kind = (RegistryValueKind)(int)v["kind"];
                    sb.Append(name.Length == 0 ? "@" : "\"" + Esc(name) + "\"").Append("=");
                    object data = v["data"];
                    if (kind == RegistryValueKind.String) sb.Append("\"").Append(Esc((string)data)).Append("\"");
                    else if (kind == RegistryValueKind.DWord) sb.Append("dword:").Append(int.Parse((string)data).ToString("x8"));
                    else
                    {
                        byte[] raw;
                        if (kind == RegistryValueKind.ExpandString) raw = Encoding.Unicode.GetBytes((string)data + "\0");
                        else if (kind == RegistryValueKind.MultiString) raw = Encoding.Unicode.GetBytes(string.Join("\0", (string[])data) + "\0\0");
                        else if (kind == RegistryValueKind.QWord) raw = BitConverter.GetBytes(long.Parse((string)data));
                        else raw = Convert.FromBase64String((string)data);
                        sb.Append(kind == RegistryValueKind.Binary ? "hex:" : "hex(" + ((int)kind).ToString("x") + "):");
                        for (int i = 0; i < raw.Length; i++) sb.Append(i > 0 ? "," : "").Append(raw[i].ToString("x2"));
                    }
                    sb.Append("\r\n");
                }
                sb.Append("\r\n");
            }
            foreach (string c in created) sb.Append("[-HKEY_CURRENT_USER\\").Append(c).Append("]\r\n");
            return sb.ToString();
        }

        static string Esc(string s) { return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }

        [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);

        static void Notify(DefaultPlace p)
        {
            if (p.NotifyShell) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
