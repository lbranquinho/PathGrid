using System;
using PathGrid.Core;
using System.Collections.Generic;
using System.Threading;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // Relógio falso: 1 tique = 1 ms.
        static StageClock TrClock(long[] now, int ring)
        {
            return new StageClock(delegate { return now[0]; }, 1000, ring);
        }

        public static void Trace_Nested_PathAndTimes()
        {
            var now = new long[] { 100 };
            StageClock c = TrClock(now, 8);
            T.Eq("", c.Current, "nada aberto");
            c.Begin("Reload");
            now[0] = 110;
            c.Begin("seleção");
            T.Eq("Reload > seleção", c.Current, "aninhada");
            now[0] = 150;
            StageClock.Done inner = c.End();
            T.Eq("Reload > seleção", inner.Path, "caminho da de dentro");
            T.Eq(40.0, inner.Ms, "tempo da de dentro");
            T.Eq("Reload", c.Current, "volta para a de fora");
            now[0] = 160;
            StageClock.Done outer = c.End();
            T.Eq(60.0, outer.Ms, "tempo da de fora");
            T.Eq("", c.Current, "fechada");
            T.True(c.End() == null, "End sem etapa aberta não quebra");
        }

        public static void Trace_Since_OnlyWindow_RingKeepsNewest()
        {
            var now = new long[] { 0 };
            StageClock c = TrClock(now, 3);
            for (int i = 0; i < 5; i++)
            {
                now[0] = i * 10;
                c.Begin("e" + i);
                now[0] = i * 10 + 5;
                c.End();
            }
            List<StageClock.Done> all = c.Since(0);
            T.Eq(3, all.Count, "o anel guarda só as 3 últimas");
            T.Eq("e2", all[0].Path, "da mais antiga");
            T.Eq("e4", all[2].Path, "à mais nova");
            List<StageClock.Done> late = c.Since(40);
            T.Eq(1, late.Count, "só as que acabaram dentro da janela");
            T.Eq("e4", late[0].Path, "a última");
            now[0] = 100;
            c.Begin("fora");
            StageClock.Done m = c.Mark("ícone", 12.5);
            T.Eq("fora > ícone", m.Path, "marca dentro da etapa aberta");
            T.Eq(12.5, m.Ms, "tempo da marca");
        }

        // Só a thread dona conta (a da interface): Commands.Start e a fila também rodam na thread do desfazer, e a pilha
        // de etapas é de uma thread só. As chamadas de outra thread são ignoradas, sem exceção e sem mexer na pilha.
        public static void Trace_OtherThread_Ignored_NeverThrows()
        {
            var now = new long[] { 0 };
            StageClock c = TrClock(now, 8);
            c.Bind();
            c.Begin("interface");
            Exception failed = null;
            StageClock.Done fromOther = null, markOther = null;
            var t = new Thread(delegate()
            {
                try
                {
                    for (int i = 0; i < 1000; i++) { c.Begin("outra"); c.End(); }
                    c.Begin("solta");
                    fromOther = c.End();
                    markOther = c.Mark("x", 1);
                    c.End(); c.End(); c.End();
                }
                catch (Exception ex) { failed = ex; }
            });
            t.Start();
            t.Join();
            T.True(failed == null, "nada lança: " + failed);
            T.True(fromOther == null && markOther == null, "de outra thread não conta");
            T.Eq("interface", c.Current, "a pilha da dona ficou");
            now[0] = 5;
            StageClock.Done d = c.End();
            T.Eq("interface", d.Path, "a dona fecha a dela");
            T.Eq(1, c.Since(0).Count, "só a da dona no anel");
        }

        // Uma etapa curta e muito repetida (o ícone de cada linha pintada) fecha sem ocupar o anel; só a demorada fica.
        public static void Trace_EndKeepAtLeast_OnlySlowInRing()
        {
            var now = new long[] { 0 };
            StageClock c = TrClock(now, 8);
            for (int i = 0; i < 20; i++)
            {
                c.Begin("ícone");
                now[0] += 0;
                c.End(1.0);
            }
            c.Begin("ícone");
            now[0] += 3;
            StageClock.Done slow = c.End(1.0);
            T.Eq("", c.Current, "nada aberto");
            T.True(slow != null && slow.Ms == 3.0, "a demorada volta");
            T.Eq(1, c.Since(0).Count, "só a demorada no anel");
        }
    }
}
