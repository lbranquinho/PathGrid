using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace PathGrid.Tests
{
    static class T
    {
        static int _pass, _fail;
        static readonly List<string> _temps = new List<string>();

        public static void True(bool cond, string msg)
        {
            if (!cond) throw new Exception("esperado verdadeiro: " + msg);
        }

        public static void Eq(object esperado, object obtido, string msg)
        {
            if (!Same(esperado, obtido))
                throw new Exception(msg + " - esperado <" + esperado + "> obtido <" + obtido + ">");
        }

        static bool Same(object a, object b)
        {
            if (a == null || b == null) return a == null && b == null;
            if (IsNumber(a) && IsNumber(b))
            {
                if (a is decimal || b is decimal) return Convert.ToDecimal(a) == Convert.ToDecimal(b);
                if (a is double || b is double || a is float || b is float) return Convert.ToDouble(a) == Convert.ToDouble(b);
                if (a is ulong || b is ulong)
                {
                    // ulong so e igual a um valor nao negativo
                    decimal x = Convert.ToDecimal(a), y = Convert.ToDecimal(b);
                    return x == y;
                }
                return Convert.ToInt64(a) == Convert.ToInt64(b);
            }
            return Equals(a, b);
        }

        static bool IsNumber(object o)
        {
            return o is sbyte || o is byte || o is short || o is ushort || o is int || o is uint
                || o is long || o is ulong || o is float || o is double || o is decimal;
        }

        public static void Throws<TEx>(Action a, string msg) where TEx : Exception
        {
            try { a(); }
            catch (TEx) { return; }
            catch (Exception ex)
            {
                throw new Exception(msg + " - esperado " + typeof(TEx).Name + " obtido " + ex.GetType().Name);
            }
            throw new Exception(msg + " - esperado " + typeof(TEx).Name + " mas nada foi lancado");
        }

        public static string TempDir()
        {
            string p = Path.Combine(Path.GetTempPath(), "PathGridTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(p);
            _temps.Add(p);
            return p;
        }

        static void CleanTemps()
        {
            foreach (string p in _temps)
            {
                try { Directory.Delete(p, true); } catch { }
            }
            _temps.Clear();
        }

        static int Main(string[] args)
        {
            // segundo processo do teste de duas janelas gravando o mesmo destino
            if (args.Length > 0 && args[0] == Cases.TwoWritersArg) return Cases.TwoWritersChild(args);
            var unknown = new List<string>(args);
            foreach (MethodInfo m in typeof(Cases).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (args.Length > 0 && Array.IndexOf(args, m.Name) < 0) continue;
                unknown.Remove(m.Name);
                try
                {
                    m.Invoke(null, null);
                    _pass++;
                    Console.WriteLine("PASS " + m.Name);
                }
                catch (TargetInvocationException ex)
                {
                    _fail++;
                    Console.WriteLine("FAIL " + m.Name + ": " + ex.InnerException.Message);
                }
            }
            CleanTemps();
            // um nome errado no filtro não pode passar por "tudo certo" sem ter rodado nada
            foreach (string name in unknown) Console.WriteLine("NO TEST " + name);
            if (_pass + _fail == 0) Console.WriteLine("NENHUM TESTE RODOU");
            if (unknown.Count > 0 || _pass + _fail == 0) return 2;
            Console.WriteLine(_fail == 0 ? "ALL PASS (" + _pass + ")" : _fail + " FAILED, " + _pass + " passed");
            return _fail == 0 ? 0 : 1;
        }
    }

    public static partial class Cases
    {
        public static void Smoke_Tuning_TempSuffix()
        {
            T.Eq(".~pg.tmp", Tuning.TempSuffix, "sufixo");
        }
    }
}
