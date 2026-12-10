using PathGrid.Core;
using System;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        public static void History_GoBackForward_RestoresFocus()
        {
            var h = new NavHistory(50);
            T.True(!h.CanBack && !h.CanForward && h.Current == null, "vazio");
            T.True(h.Go(@"C:\a", null), "primeira entrada");
            T.True(h.Go(@"C:\a\b", @"C:\a\b"), "segunda");
            T.True(h.CanBack && !h.CanForward, "pode voltar");
            NavHistory.Entry e = h.Back(@"C:\a\b\x.txt");
            T.Eq(@"C:\a", e.Path, "voltou");
            T.Eq(@"C:\a\b", e.Focus, "foco lembrado ao sair de C:\\a");
            T.True(h.CanForward, "pode avançar");
            e = h.Forward(null);
            T.Eq(@"C:\a\b", e.Path, "avançou");
            T.Eq(@"C:\a\b\x.txt", e.Focus, "foco lembrado ao voltar");
            T.True(h.Forward(null) == null, "nada à frente");
            T.Eq(2, h.Count, "voltar e avançar não acrescentam");
        }

        public static void History_GoAfterBack_DropsForward()
        {
            var h = new NavHistory(50);
            h.Go(@"C:\a", null);
            h.Go(@"C:\b", null);
            h.Back(null);
            h.Go(@"C:\c", null);
            T.Eq(2, h.Count, "o ramo de C:\\b saiu");
            T.True(!h.CanForward, "nada à frente");
            T.Eq(@"C:\a", h.Back(null).Path, "volta para a");
        }

        public static void History_GoSamePath_DoesNotAdd()
        {
            var h = new NavHistory(50);
            h.Go(@"C:\a", null);
            T.True(!h.Go(@"c:\A\", null), "mesmo caminho, outra caixa e barra no fim");
            T.Eq(1, h.Count, "uma entrada só");
        }

        public static void History_KeepsAtMostMax()
        {
            var h = new NavHistory(50);
            for (int i = 0; i < 60; i++) h.Go(@"C:\p" + i, null);
            T.Eq(50, h.Count, "limite");
            T.Eq(@"C:\p59", h.Current, "atual é a última");
            int back = 0;
            while (h.Back(null) != null) back++;
            T.Eq(49, back, "voltas possíveis");
            T.Eq(@"C:\p10", h.Current, "as mais velhas saíram");
        }

        public static void History_Redirect_ReplacesAndMergesWithPrevious()
        {
            var h = new NavHistory(50);
            h.Go(@"C:\", null);
            h.Go(@"C:\x\nada", null);
            h.Redirect(@"C:\");
            T.Eq(1, h.Count, "fundiu com a anterior igual");
            T.Eq(@"C:\", h.Current, "atual");
            T.True(!h.CanBack, "nada para trás");
            h.Go(@"C:\a", null);
            h.Go(@"C:\x", @"C:\a\f.txt");
            h.Back(@"C:\x\g.txt");
            T.Eq(@"C:\a\f.txt", h.CurrentEntry.Focus, "a entrada tem foco antes de trocar");
            h.Redirect(@"C:\a\b");
            T.Eq(3, h.Count, "trocou sem fundir");
            T.Eq(@"C:\a\b", h.Current, "trocada");
            T.True(h.CurrentEntry.Focus == null, "foco da entrada trocada some");
        }
    }
}
