using PathGrid.Core;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // Quem pinta pergunta e nunca espera: o que não se sabe entra na fila uma vez só, para a outra thread.
        public static void Lookup_Unknown_QueuedOnce_NoValueYet()
        {
            var l = new PendingLookup<string>();
            string v;
            T.True(!l.TryGet("jpg", out v), "desconhecida: não sabe ainda");
            T.True(v == null, "nada enquanto isso");
            T.True(!l.TryGet("jpg", out v), "segunda pergunta");
            T.True(!l.TryGet("pdf", out v), "outra");
            T.Eq(2, l.PendingCount, "cada chave entra uma vez");
            string k;
            T.True(l.TryTake(out k), "a outra thread pega");
            T.Eq("jpg", k, "na ordem pedida");
            T.True(!l.TryGet("jpg", out v), "em andamento: não pede de novo");
            T.Eq(1, l.PendingCount, "não voltou para a fila");
            T.True(l.TryTake(out k) && k == "pdf", "a segunda");
            T.True(!l.TryTake(out k), "fila vazia");
        }

        public static void Lookup_Put_ThenKnown_NullAlsoKnown()
        {
            var l = new PendingLookup<string>();
            string v, k;
            l.TryGet("jpg", out v);
            l.TryGet("xyz", out v);
            l.TryTake(out k);
            l.Put("jpg", "imagem");
            T.True(l.TryGet("jpg", out v) && v == "imagem", "chegou");
            l.TryTake(out k);
            l.Put("xyz", null);
            T.True(l.TryGet("xyz", out v) && v == null, "sem ícone também fica sabido: não pergunta de novo");
            T.Eq(0, l.PendingCount, "nada pendente");
        }
    }
}
