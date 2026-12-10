using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using PathGrid.Core;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        // Item da listagem guarda só a pasta; o caminho é montado quando pedido e é o mesmo de antes.
        public static void Footprint_Item_PathFromDir()
        {
            var it = new Item { Name = "a.txt" };
            it.Dir = @"C:\pasta";
            T.Eq(@"C:\pasta\a.txt", it.Path, "pasta + nome");
            var raiz = new Item { Name = "b.txt" };
            raiz.Dir = @"C:\";
            T.Eq(@"C:\b.txt", raiz.Path, "na raiz, sem barra dobrada");
            it.Path = @"D:\outro\c.txt";
            T.Eq(@"D:\outro\c.txt", it.Path, "caminho dado vale");
            T.True(it.Dir == null, "e a pasta antiga sai");
            T.True(new Item { Name = "x" }.Path == null, "sem nada: nulo, como antes");
        }

        // A listagem real não guarda um caminho inteiro por item: todos apontam para o mesmo texto da pasta.
        public static void Footprint_FsList_SharesFolder_NoPathPerItem()
        {
            string d = T.TempDir();
            for (int i = 0; i < 50; i++) File.Create(Path.Combine(d, "f" + i + ".txt")).Dispose();
            var all = new List<Item>();
            FsLocation.Instance.List(d, chunk => all.AddRange(chunk), CancellationToken.None);
            T.Eq(50, all.Count, "todos");
            foreach (Item it in all)
            {
                T.True(ReferenceEquals(all[0].Dir, it.Dir), "a mesma pasta, um texto só");
                T.Eq(d + "\\" + it.Name, it.Path, "caminho igual ao de antes");
            }
        }

        // Extensões iguais viram um texto só; a chave de ordem é o próprio nome quando dobrar não muda nada.
        public static void Footprint_Prepare_SharesExtAndKey()
        {
            var items = new List<Item>
            {
                new Item { Name = "a.txt" }, new Item { Name = "b.TXT" }, new Item { Name = "Ção.txt" }, new Item { Name = "pasta", Flags = ItemFlags.Directory }
            };
            ListModel.Prepared p = ListModel.Prepare(items, SortKey.Name, true, true);
            var byName = new Dictionary<string, ListModel.Entry>();
            foreach (ListModel.Entry e in p.Entries) byName[e.Item.Name] = e;
            T.Eq("txt", byName["a.txt"].Ext, "extensão");
            T.True(ReferenceEquals(byName["a.txt"].Ext, byName["b.TXT"].Ext), "txt e TXT: um texto só");
            T.True(ReferenceEquals(byName["a.txt"].Ext, byName["Ção.txt"].Ext), "o terceiro também");
            T.Eq("", byName["pasta"].Ext, "pasta sem extensão");
            T.True(ReferenceEquals(byName["a.txt"].Key, byName["a.txt"].Item.Name), "nome já dobrado: a chave é o nome");
            T.True(!ReferenceEquals(byName["Ção.txt"].Key, byName["Ção.txt"].Item.Name), "com maiúscula e acento: chave própria");
            T.Eq("cao.txt", byName["Ção.txt"].Key, "dobrada");
        }
    }
}
