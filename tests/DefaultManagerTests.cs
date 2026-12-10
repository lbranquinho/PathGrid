using Microsoft.Win32;
using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static DefaultPlace DmPlace(out string root)
        {
            root = @"Software\PathGrid-Tests\" + Guid.NewGuid().ToString("N");
            string dir = Path.Combine(T.TempDir(), "padrao");
            return new DefaultPlace { ClassesKey = root + @"\Classes", BackupFile = Path.Combine(dir, "padrao-anterior.json"), RescueFile = Path.Combine(dir, "restaurar-padrao.reg") };
        }

        // A árvore inteira como texto: chaves, nomes, tipos e dados. É a "comparação de exportações" da meta M9.
        static string DmDump(string full)
        {
            var sb = new StringBuilder();
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(full))
            {
                if (k == null) return "(não existe)";
                var names = new List<string>(k.GetValueNames()); names.Sort(StringComparer.Ordinal);
                foreach (string n in names)
                {
                    object v = k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    string data = v is byte[] ? BitConverter.ToString((byte[])v) : v is string[] ? string.Join("|", (string[])v) : Convert.ToString(v);
                    sb.Append(full).Append(" :: ").Append(n).Append(" = ").Append(k.GetValueKind(n)).Append(" ").Append(data).Append("\n");
                }
                var subs = new List<string>(k.GetSubKeyNames()); subs.Sort(StringComparer.Ordinal);
                sb.Append(full).Append(" [").Append(subs.Count).Append("]\n");
                foreach (string s in subs) sb.Append(DmDump(full + "\\" + s));
            }
            return sb.ToString();
        }

        // Meta M9: ligar e desligar deixa o registro idêntico, com chaves que já existiam (com valores de vários tipos),
        // chaves pela metade e chaves que não existiam.
        public static void Default_OnThenOff_RegistryIdentical()
        {
            string root; DefaultPlace p = DmPlace(out root);
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.ClassesKey + @"\Folder\shell\open\command"))
                {
                    k.SetValue("", "\"C:\\outro\\gerenciador.exe\" \"%1\"");
                    k.SetValue("DelegateExecute", "{11111111-2222-3333-4444-555555555555}");
                    k.SetValue("Expande", "%SystemRoot%\\x.exe", RegistryValueKind.ExpandString);
                    k.SetValue("Numero", 7, RegistryValueKind.DWord);
                    k.SetValue("Lista", new[] { "a", "b" }, RegistryValueKind.MultiString);
                    k.SetValue("Bytes", new byte[] { 1, 2, 255 }, RegistryValueKind.Binary);
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.ClassesKey + @"\Folder\shell\open")) k.SetValue("MultiSelectModel", "Document");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.ClassesKey + @"\Drive\shell\outra")) k.SetValue("", "de outro programa");
                string before = DmDump(root);

                T.True(!DefaultManager.IsOn(p), "antes: desligado");
                string exe = @"C:\Programas\PathGrid\PathGrid.exe";
                DefaultManager.TurnOn(p, exe);
                T.True(DefaultManager.IsOn(p) && DefaultManager.PointsTo(p, exe), "ligado e apontando para o programa");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(p.ClassesKey + @"\Directory\shell\open\command"))
                {
                    T.Eq("\"" + exe + "\" \"%1\"", (string)k.GetValue(""), "o comando das pastas");
                    T.Eq("", (string)k.GetValue("DelegateExecute"), "o DelegateExecute vazio");
                }
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(p.ClassesKey + @"\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command"))
                    T.Eq("\"" + exe + "\"", (string)k.GetValue(""), "o Win+E não leva pasta");
                string reg = File.ReadAllText(p.RescueFile, Encoding.Unicode);
                T.True(reg.StartsWith("Windows Registry Editor Version 5.00") && reg.Contains("@=\"\\\"C:\\\\outro\\\\gerenciador.exe\\\" \\\"%1\\\"\"") &&
                    reg.Contains("\"Numero\"=dword:00000007") && reg.Contains("[-HKEY_CURRENT_USER\\" + p.ClassesKey + "\\Directory]"), "o .reg de resgate traz o estado anterior");

                T.True(DefaultManager.TurnOff(p), "desligou");
                T.Eq(before, DmDump(root), "o registro voltou idêntico");
                T.True(!DefaultManager.IsOn(p) && !File.Exists(p.RescueFile), "sem cópia nem resgate sobrando");
                T.True(!DefaultManager.TurnOff(p), "desligar de novo: nada a fazer");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }

        // Ligar duas vezes (ou mudar o programa de pasta) não troca a cópia do estado anterior pelo estado já ligado.
        public static void Default_OnTwiceAndRefresh_KeepsOriginalBackup()
        {
            string root; DefaultPlace p = DmPlace(out root);
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.ClassesKey + @"\Drive\shell\open\command")) k.SetValue("", "original");
                string before = DmDump(root);
                DefaultManager.TurnOn(p, @"C:\a\PathGrid.exe");
                DefaultManager.TurnOn(p, @"C:\a\PathGrid.exe");
                DefaultManager.Refresh(p, @"D:\b\PathGrid.exe");
                T.True(DefaultManager.PointsTo(p, @"D:\b\PathGrid.exe") && !DefaultManager.PointsTo(p, @"C:\a\PathGrid.exe"), "passou a apontar para a pasta nova");
                DefaultManager.TurnOff(p);
                T.Eq(before, DmDump(root), "voltou ao original, não ao primeiro ligado");
                DefaultManager.Refresh(p, @"D:\b\PathGrid.exe");
                T.Eq(before, DmDump(root), "desligado, conferir no início não grava nada");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }

        // Outro programa pôs uma subchave numa chave nossa enquanto estava ligado: ela fica, só o que é nosso sai.
        public static void Default_Off_KeepsWhatOthersAddedMeanwhile()
        {
            string root; DefaultPlace p = DmPlace(out root);
            try
            {
                DefaultManager.TurnOn(p, @"C:\a\PathGrid.exe");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(p.ClassesKey + @"\Folder\shell\alheia")) k.SetValue("", "x");
                DefaultManager.TurnOff(p);
                string now = DmDump(root);
                T.True(now.Contains(@"\Folder\shell\alheia :: "), "a chave do outro programa ficou");
                T.True(!now.Contains("PathGrid.exe") && !now.Contains(@"\Directory") && !now.Contains(@"\Folder\shell\open"), "nada nosso sobrou: " + now);
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
        }
    }
}
