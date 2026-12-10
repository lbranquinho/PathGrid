using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace PathGrid.Core
{
    // Um processo só por sessão do Windows. O primeiro fica com o nome e escuta um canal (pipe nomeado, só deste
    // usuário); os seguintes mandam por ele o que queriam ("open" com uma pasta, "close") e saem.
    public sealed class SingleInstance : IDisposable
    {
        public const string DefaultName = "PathGrid";
        public const string Open = "open", Close = "close";
        const int MaxMessage = 70000;   // um caminho longo cabe com folga

        readonly string _name;
        Mutex _mutex;
        Thread _thread;
        volatile bool _stop;

        // Comando e argumento. Chamado na thread do canal, nunca na da interface.
        public event Action<string, string> Received;

        public SingleInstance(string name) { _name = name; }

        static string PipeName(string name) { return name + ".canal." + Process.GetCurrentProcess().SessionId; }

        // true: este processo é o primeiro. false: já existe outro com o nome.
        public bool Acquire()
        {
            bool first;
            var m = new Mutex(true, @"Local\" + _name + ".instancia", out first);
            if (first) _mutex = m; else m.Dispose();
            return first;
        }

        // Começa a escutar. Só o primeiro chama.
        public void Listen()
        {
            if (_thread != null) return;
            _thread = new Thread(Serve) { IsBackground = true, Name = "canal entre processos" };
            _thread.Start();
        }

        void Serve()
        {
            while (!_stop)
            {
                try
                {
                    using (var pipe = new NamedPipeServerStream(PipeName(_name), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        pipe.WaitForConnection();
                        if (_stop) return;
                        string line = ReadLine(pipe);
                        if (line == null) continue;
                        int tab = line.IndexOf('\t');
                        string cmd = tab < 0 ? line : line.Substring(0, tab);
                        string arg = tab < 0 ? "" : line.Substring(tab + 1);
                        Action<string, string> h = Received;
                        if (h != null)
                            try { h(cmd, arg); }
                            catch (Exception ex) { Log.Error("Canal entre processos", ex); }
                    }
                }
                catch (Exception ex)
                {
                    if (_stop) return;
                    Log.Error("Canal entre processos", ex);
                    Thread.Sleep(200);   // não gira à toa se o canal não puder ser criado
                }
            }
        }

        // Uma linha, com prazo: quem ligou e não disse nada não prende o canal.
        static string ReadLine(Stream s)
        {
            var data = new MemoryStream();
            var buf = new byte[4096];
            Stopwatch clock = Stopwatch.StartNew();
            while (data.Length < MaxMessage)
            {
                int rest = Tuning.InstancePipeReadMs - (int)clock.ElapsedMilliseconds;
                if (rest <= 0) return null;
                var read = s.ReadAsync(buf, 0, buf.Length);
                if (!read.Wait(rest)) return null;
                int n = read.Result;
                if (n <= 0) break;
                data.Write(buf, 0, n);
                if (Array.IndexOf(buf, (byte)'\n', 0, n) >= 0) break;
            }
            string text = Encoding.UTF8.GetString(data.ToArray());
            int end = text.IndexOf('\n');
            if (end >= 0) text = text.Substring(0, end);
            return text.Length == 0 ? null : text;
        }

        // Manda um comando ao processo que tem o nome. false: ninguém escutou dentro do prazo.
        public static bool Send(string name, string command, string arg, int timeoutMs)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName(name), PipeDirection.Out))
                {
                    pipe.Connect(timeoutMs);
                    byte[] data = Encoding.UTF8.GetBytes(command + "\t" + (arg ?? "").Replace("\n", " ") + "\n");
                    pipe.Write(data, 0, data.Length);
                    pipe.Flush();
                    pipe.WaitForPipeDrain();
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        public void Dispose()
        {
            _stop = true;
            if (_thread != null)
            {
                // destrava o WaitForConnection
                try { using (var c = new NamedPipeClientStream(".", PipeName(_name), PipeDirection.Out)) c.Connect(200); }
                catch (Exception) { }
                _thread.Join(1000);
                _thread = null;
            }
            if (_mutex != null)
            {
                try { _mutex.ReleaseMutex(); } catch (Exception) { }
                _mutex.Dispose();
                _mutex = null;
            }
        }
    }
}
