using PathGrid.Core;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        static ListModel SjModel()
        {
            return MdModel(MdItem("b", false, 30, 0, ItemFlags.None), MdItem("a", false, 10, 0, ItemFlags.None),
                MdItem("c", false, 20, 0, ItemFlags.None), MdItem("x", false, 5, 0, ItemFlags.Hidden));
        }

        // A ordem pedida só vale quando a ordenação de fora chega; até lá a visão fica como estava.
        public static void SortJob_RunsOffThread_InstallsWithCurrentFilter()
        {
            ListModel m = SjModel();
            ListModel.SortJob j = m.StartSort(SortKey.Size, false);
            T.Eq("a,b,c", MdNames(m), "antes: nada muda");
            T.Eq(SortKey.Name, m.Key, "a chave do modelo ainda é a antiga");
            Task.Run(delegate { j.Run(); }).Wait();
            m.Filter = "b";   // o filtro mudou no meio
            m.Apply();
            T.Eq("b", MdNames(m), "filtro aplicado na ordem antiga");
            m.Filter = null;
            T.True(m.Install(j), "instalou");
            T.Eq("b,c,a", MdNames(m), "tamanho decrescente, com o filtro e os ocultos de agora");
            T.Eq(SortKey.Size, m.Key, "chave nova");
            T.True(!m.Ascending, "direção nova");
            m.Apply();
            T.Eq("b,c,a", MdNames(m), "Apply depois não reordena nem perde nada");
        }

        // Uma entrega da listagem no meio: o resultado é de um conjunto velho e não entra (senão sumiria o item novo).
        public static void SortJob_MergeMidSort_NotInstalled_OrderAndItemsIntact()
        {
            ListModel m = SjModel();
            ListModel.SortJob j = m.StartSort(SortKey.Size, false);
            m.Merge(ListModel.Prepare(new List<Item> { MdItem("aa", false, 99, 0, ItemFlags.None) }, m.Key, m.Ascending, m.KeepOrder));
            j.Run();
            T.True(!m.Install(j), "velho: não instala");
            T.Eq("a,aa,b,c", MdNames(m), "ordem antiga, com o item novo");
            T.Eq(SortKey.Name, m.Key, "chave antiga");
            ListModel.SortJob again = m.StartSort(SortKey.Size, false);
            again.Run();
            T.True(m.Install(again), "a nova tentativa entra");
            T.Eq("aa,b,c,a", MdNames(m), "todos, na ordem nova");
        }

        // Segundo clique: a segunda ordenação entra; a primeira, que chega depois, já é velha.
        public static void SortJob_SecondClick_LateFirstResultIgnored()
        {
            ListModel m = SjModel();
            ListModel.SortJob first = m.StartSort(SortKey.Size, false);
            ListModel.SortJob second = m.StartSort(SortKey.Size, true);
            second.Run();
            first.Run();
            T.True(m.Install(second), "a segunda");
            T.True(!m.Install(first), "a primeira chegou atrasada");
            T.Eq("a,c,b", MdNames(m), "tamanho crescente");
            T.True(m.Ascending, "direção da segunda");
        }

        // Navegou (Replace) ou foi para "Este Computador" (ordem de chegada): o resultado não entra.
        public static void SortJob_ReplaceOrKeepOrder_NotInstalled()
        {
            ListModel m = SjModel();
            ListModel.SortJob j = m.StartSort(SortKey.Size, false);
            j.Run();
            m.Replace(ListModel.Prepare(new List<Item> { MdFile("z"), MdFile("y") }, m.Key, m.Ascending, m.KeepOrder));
            T.True(!m.Install(j), "outra pasta");
            T.Eq("y,z", MdNames(m), "a pasta nova intacta");

            ListModel k = SjModel();
            ListModel.SortJob j2 = k.StartSort(SortKey.Size, false);
            j2.Run();
            k.KeepOrder = true;
            T.True(!k.Install(j2), "ordem de chegada não se ordena");
            T.True(!k.Install(null), "nada");
            ListModel.SortJob notRun = SjModel().StartSort(SortKey.Size, false);
            T.True(!SjModel().Install(notRun), "sem rodar não instala");
        }
    }
}
