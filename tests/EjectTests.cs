using PathGrid.Core;
using System;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        public static void Eject_VolumeRoot_OnlyDriveLetterPaths()
        {
            T.Eq(@"E:\", EjectRules.VolumeRoot(@"E:\Fotos\2024"), "pasta numa unidade");
            T.Eq(@"E:\", EjectRules.VolumeRoot(@"e:\"), "a raiz, em minúscula");
            T.Eq(@"E:\", EjectRules.VolumeRoot("e:"), "só a letra");
            T.Eq(@"E:\", EjectRules.VolumeRoot(@"\\?\E:\caminho\longo"), "a forma longa");
            T.Eq(@"E:\", EjectRules.VolumeRoot("E:/barra/invertida"), "barra para a frente");
            T.True(EjectRules.VolumeRoot("") == null, "Este Computador");
            T.True(EjectRules.VolumeRoot(null) == null, "nulo");
            T.True(EjectRules.VolumeRoot(@"\\servidor\pasta") == null, "rede");
            T.True(EjectRules.VolumeRoot(@"\\?\UNC\servidor\pasta") == null, "rede na forma longa");
            T.True(EjectRules.VolumeRoot(DevicePath.Root + @"\Celular\DCIM") == null, "aparelho");
            T.True(EjectRules.VolumeRoot("E:relativo") == null, "relativo à unidade");
            T.True(EjectRules.VolumeRoot(@"1:\x") == null, "não é letra");
        }

        public static void Eject_OnVolume_AndRoots()
        {
            T.True(EjectRules.OnVolume(@"e:\a\b", @"E:\"), "sem diferenciar a caixa da letra");
            T.True(EjectRules.OnVolume(@"E:\", "E:"), "a própria raiz");
            T.True(!EjectRules.OnVolume(@"F:\a", @"E:\"), "outra unidade");
            T.True(!EjectRules.OnVolume("", @"E:\"), "Este Computador não é de unidade nenhuma");
            T.True(!EjectRules.OnVolume(@"E:\a", null), "sem unidade");
            T.True(!EjectRules.OnVolume(@"\\srv\e\a", @"E:\"), "rede");
            List<string> roots = EjectRules.Roots(new[] { @"E:\a", "", @"C:\Dados", @"e:\b", null, @"\\srv\x", @"F:\" });
            T.Eq(@"E:\ C:\ F:\", string.Join(" ", roots), "sem repetir, na ordem");
            T.Eq(0, EjectRules.Roots(null).Count, "lista nula");
        }

        public static void Eject_RootsOfMask_BitPerLetter()
        {
            T.Eq(@"A:\", string.Join(" ", EjectRules.RootsOfMask(1)), "bit 0 é A:");
            T.Eq(@"E:\", string.Join(" ", EjectRules.RootsOfMask(1u << 4)), "bit 4 é E:");
            T.Eq(@"D:\ Z:\", string.Join(" ", EjectRules.RootsOfMask((1u << 3) | (1u << 25))), "duas de uma vez");
            T.Eq(0, EjectRules.RootsOfMask(0).Count, "nenhuma");
            T.Eq(0, EjectRules.RootsOfMask(1u << 26).Count, "bits acima de Z não são unidades");
        }

        // Uma cópia da fila na unidade nunca é interrompida em silêncio: a remoção é recusada, com o nome do trabalho.
        public static void Eject_BusyTitle_DeniesWhileJobUsesVolume()
        {
            var jobs = new List<VolumeUse>
            {
                new VolumeUse { Title = "terminado", Paths = new[] { @"E:\a.txt", @"C:\dest" }, Active = false },
                new VolumeUse { Title = "outra unidade", Paths = new[] { @"D:\a.txt", @"C:\dest" }, Active = true },
                new VolumeUse { Title = "fotos → E:", Paths = new[] { @"C:\fotos\1.jpg", @"e:\backup" }, Active = true },
                new VolumeUse { Title = "segundo", Paths = new[] { @"E:\x" }, Active = true },
            };
            T.Eq("fotos → E:", EjectRules.BusyTitle(@"E:\", jobs), "o primeiro ativo que usa a unidade (como destino)");
            T.Eq("outra unidade", EjectRules.BusyTitle(@"D:\", jobs), "como origem");
            T.True(EjectRules.BusyTitle(@"F:\", jobs) == null, "ninguém usa F:");
            jobs[2].Active = false;
            jobs[3].Active = false;
            T.True(EjectRules.BusyTitle(@"E:\", jobs) == null, "só trabalhos terminados: pode ejetar");
            T.True(EjectRules.BusyTitle(@"E:\", null) == null, "fila vazia");
            T.True(EjectRules.BusyTitle(null, jobs) == null, "sem unidade");
            T.True(EjectRules.BusyTitle(@"E:\", new List<VolumeUse> { null, new VolumeUse { Active = true } }) == null, "entradas vazias");
            T.Eq("", EjectRules.BusyTitle(@"E:\", new List<VolumeUse> { new VolumeUse { Paths = new[] { @"E:\a" }, Active = true } }), "sem título ainda recusa");
        }

        public static void Eject_IsActive_ByJobState()
        {
            T.True(EjectRules.IsActive(JobState.Queued), "na fila: vai rodar");
            T.True(EjectRules.IsActive(JobState.Running), "rodando");
            T.True(EjectRules.IsActive(JobState.Paused), "pausado: tem arquivo pela metade");
            T.True(EjectRules.IsActive(JobState.WaitingDevice), "esperando o dispositivo");
            T.True(!EjectRules.IsActive(JobState.Finished), "terminado");
            T.True(!EjectRules.IsActive(JobState.Cancelled), "cancelado");
        }

        public static void Eject_PathsOf_SourcesDestAndPairs()
        {
            var spec = new JobSpec
            {
                SourcePaths = new List<string> { @"C:\a", @"C:\b" },
                DestDir = @"E:\dest",
                Pairs = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(@"D:\de", @"F:\para") }
            };
            T.Eq(@"C:\a|C:\b|E:\dest|D:\de|F:\para", string.Join("|", EjectRules.PathsOf(spec)), "origens, destino e pares");
            T.Eq(0, EjectRules.PathsOf(null).Count, "sem pedido");
            T.Eq(0, EjectRules.PathsOf(new JobSpec()).Count, "pedido vazio (excluir sem destino)");
            T.Eq(@"E:\x", string.Join("|", EjectRules.PathsOf(new JobSpec { SourcePaths = new List<string> { @"E:\x" } })), "excluir: só origens");
        }

        public static void Eject_Texts_NameTheDrive()
        {
            T.True(EjectRules.TextDenied(@"e:\", "fotos").Contains("E:") && EjectRules.TextDenied(@"e:\", "fotos").Contains("fotos"), "a recusa diz a unidade e o trabalho");
            T.True(EjectRules.TextRemoved(@"E:\pasta").StartsWith("A unidade E: foi removida"), "removida");
            T.True(EjectRules.TextKept(@"E:\").Contains("E:"), "não removida");
            T.Eq("E:", EjectRules.Letter(@"e:\x"), "a letra");
        }

        public static void Eject_Holds_BeginEndAndExpire()
        {
            var h = new EjectHolds();
            T.True(h.Begin(@"e:\pasta", 1000), "soltou E:");
            T.True(!h.Begin(@"E:\", 5000), "já estava solta: o prazo não recomeça");
            T.True(h.Begin(@"F:\", 3000), "soltou F:");
            T.True(!h.Begin(@"\\srv\x", 0) && !h.Begin("", 0), "não é unidade");
            T.True(h.Held("E:") && h.Held(@"f:\a") && !h.Held(@"G:\"), "quais estão soltas");
            T.Eq(2, h.Count, "duas");
            T.Eq(0, h.TakeExpired(10999, 10000).Count, "ainda dentro do prazo");
            T.Eq(@"E:\", string.Join(" ", h.TakeExpired(11000, 10000)), "E: passou do prazo (contado do primeiro pedido)");
            T.True(!h.Held(@"E:\"), "saiu da lista");
            T.True(h.End(@"F:\x"), "o desfecho de F: chegou");
            T.True(!h.End(@"F:\"), "duas vezes não");
            T.True(!h.End(@"E:\"), "a que venceu também não");
            T.Eq(0, h.Count, "nenhuma");
        }

        // O contador de Environment.TickCount dá a volta de int.MaxValue para int.MinValue: o prazo de uma unidade solta
        // pouco antes da virada vence na hora certa, e não 49 dias depois.
        public static void Eject_Holds_ExpireAcrossTickCountWrap()
        {
            var h = new EjectHolds();
            int since = int.MaxValue - 5000;   // 5 s antes da virada
            T.True(h.Begin(@"E:\", since), "solta perto da virada");
            T.Eq(0, h.TakeExpired(int.MaxValue, 15000).Count, "5 s depois, ainda antes da virada: dentro do prazo");
            T.Eq(0, h.TakeExpired(unchecked(since + 14999), 15000).Count, "já do outro lado da virada (valor negativo), 1 ms antes do prazo");
            T.True(unchecked(since + 15000) < 0, "o instante do prazo é um valor negativo do contador");
            T.Eq(@"E:\", string.Join(" ", h.TakeExpired(unchecked(since + 15000), 15000)), "vence no prazo, atravessando a virada");
            T.Eq(0, h.Count, "saiu da lista");
            // solta exatamente no último valor antes da virada
            T.True(h.Begin(@"F:\", int.MaxValue), "solta no último instante");
            T.Eq(0, h.TakeExpired(int.MinValue, 1000).Count, "1 ms depois (o primeiro valor negativo)");
            T.Eq(@"F:\", string.Join(" ", h.TakeExpired(unchecked(int.MaxValue + 1000), 1000)), "1 s depois");
            // e com os dois tempos negativos
            T.True(h.Begin(@"G:\", -20000), "contador negativo");
            T.Eq(0, h.TakeExpired(-5001, 15000).Count, "antes do prazo");
            T.Eq(1, h.TakeExpired(-5000, 15000).Count, "no prazo");
        }

        public static void Eject_WorkGate_WaitsForWorkWithTimeout()
        {
            var g = new WorkGate();
            T.True(g.WaitIdle(0), "sem nada rodando: livre na hora");
            g.Enter();
            g.Enter();
            T.Eq(2, g.Count, "dois em andamento");
            int t0 = Environment.TickCount;
            T.True(!g.WaitIdle(60), "com trabalho rodando, o prazo passa");
            T.True(unchecked(Environment.TickCount - t0) >= 40, "esperou o prazo");
            g.Exit();
            T.True(!g.WaitIdle(0), "ainda falta um");
            var th = new ManualResetEvent(false);
            Starter.Shared.Run(delegate { th.WaitOne(); g.Exit(); });
            Starter.Shared.Run(delegate { Thread.Sleep(50); th.Set(); });
            T.True(g.WaitIdle(5000), "quando o último termina, a espera acaba antes do prazo");
            T.Eq(0, g.Count, "zerado");
            g.Exit();
            T.Eq(0, g.Count, "Exit a mais não deixa negativo");
            T.True(g.WaitIdle(0), "continua livre");
        }
    }
}
