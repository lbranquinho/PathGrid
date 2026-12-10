using System;

namespace PathGrid.Core
{
    [Flags]
    public enum ItemFlags { None = 0, Directory = 1, Hidden = 2, System = 4, ReadOnly = 8, CloudOnly = 16, DirLink = 32 }

    // Máscaras de atributos do Windows usadas em mais de um lugar.
    public static class AttrMask
    {
        // Só na nuvem: abrir ou ler baixaria o conteúdo. OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS.
        public const uint CloudOnly = 0x1000 | 0x40000 | 0x400000;

        // Os que se pode gravar de volta: READONLY, HIDDEN, SYSTEM, ARCHIVE, TEMPORARY, OFFLINE, NOT_CONTENT_INDEXED.
        // Os demais (comprimido, cifrado, reparse...) só são informados pelo sistema.
        public const uint Settable = 0x3127;
    }

    public sealed class Item
    {
        public string Name;
        string _path, _dir;
        public long Size;
        public DateTime ModifiedUtc, CreatedUtc;
        public ItemFlags Flags;

        public bool IsDir { get { return (Flags & ItemFlags.Directory) != 0; } }

        // O caminho completo. Um item da listagem de uma pasta guarda só a pasta (o mesmo texto para todos os itens
        // dela) e o caminho é montado quando pedido: 100.000 caminhos inteiros pesavam mais que o resto do item.
        public string Path
        {
            get { return _path ?? (_dir == null ? null : PathUtil.Combine(_dir, Name)); }
            set { _path = value; _dir = null; }
        }

        // A pasta de onde o item veio, para o caminho montado (Path = Dir + "\" + Name).
        public string Dir
        {
            get { return _dir; }
            set { _dir = value; _path = null; }
        }
#if DEV
        internal string StoredPath { get { return _path ?? _dir; } }
        internal const int Bytes = 72;   // cabeçalho 16 + Name, _path, _dir 24 + Size, ModifiedUtc, CreatedUtc 24 + Flags 4, arredondado
#endif
    }
}
