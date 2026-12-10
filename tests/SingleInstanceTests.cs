using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        public static void SingleInstance_SecondIsRefused_AndItsMessageArrives()
        {
            string name = "PathGrid-teste-" + Guid.NewGuid().ToString("N");
            var got = new List<string>();
            var arrived = new SemaphoreSlim(0);
            using (var first = new SingleInstance(name))
            {
                T.True(first.Acquire(), "o primeiro fica com o nome");
                first.Received += delegate(string c, string a) { lock (got) got.Add(c + "|" + a); arrived.Release(); };
                first.Listen();
                using (var second = new SingleInstance(name))
                    T.True(!second.Acquire(), "o segundo é recusado");
                string longo = @"C:\" + new string('p', 400) + @"\ação";
                T.True(SingleInstance.Send(name, SingleInstance.Open, longo, 3000), "a pasta foi entregue");
                T.True(SingleInstance.Send(name, SingleInstance.Close, "", 3000), "e o pedido de fechar, logo depois");
                T.True(arrived.Wait(3000) && arrived.Wait(3000), "as duas mensagens chegaram");
                lock (got)
                {
                    T.Eq("open|" + longo, got[0], "a primeira, com caminho longo e acento");
                    T.Eq("close|", got[1], "a segunda");
                }
            }
            T.True(!SingleInstance.Send(name, SingleInstance.Open, "", 300), "sem ninguém escutando: falso, dentro do prazo");
            using (var again = new SingleInstance(name))
                T.True(again.Acquire(), "depois que o primeiro saiu, o nome fica livre");
        }

        // Quem liga no canal e não diz nada não prende o canal: a mensagem seguinte ainda chega.
        public static void SingleInstance_SilentCaller_DoesNotBlockTheChannel()
        {
            string name = "PathGrid-teste-" + Guid.NewGuid().ToString("N");
            var arrived = new SemaphoreSlim(0);
            using (var first = new SingleInstance(name))
            {
                first.Acquire();
                first.Received += delegate { arrived.Release(); };
                first.Listen();
                using (var mudo = new System.IO.Pipes.NamedPipeClientStream(".", name + ".canal." + System.Diagnostics.Process.GetCurrentProcess().SessionId, System.IO.Pipes.PipeDirection.Out))
                {
                    mudo.Connect(3000);
                    T.True(SingleInstance.Send(name, SingleInstance.Open, "x", Tuning.InstancePipeReadMs + 3000), "a mensagem de verdade entra depois do prazo do mudo");
                }
                T.True(arrived.Wait(3000), "e chega");
            }
        }
    }
}
