using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PathGrid.Core
{
    public sealed class Block
    {
        public IntPtr Ptr;
        public int Capacity;
        public int Count;
        internal bool InPool;   // só o BlockPool mexe, sob o cadeado dele
    }

    // Memória alinhada em página, como a E/S sem cache exige. Vem direto do sistema e volta para ele.
    internal static class PageMemory
    {
        const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool VirtualFree(IntPtr addr, UIntPtr size, uint type);

        public static IntPtr Alloc(int size)
        {
            IntPtr p = VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (p == IntPtr.Zero) throw new OutOfMemoryException("VirtualAlloc falhou");
            return p;
        }

        public static void Free(IntPtr p)
        {
            if (p != IntPtr.Zero) VirtualFree(p, UIntPtr.Zero, MEM_RELEASE);
        }
    }

    public static class BlockPool
    {
        static readonly Stack<Block> _free = new Stack<Block>();
        static int _outstanding;

        // Blocos alugados e ainda não devolvidos. Os testes conferem por aqui que nenhuma saída de uma cópia deixa bloco para trás.
        internal static int Outstanding { get { lock (_free) return _outstanding; } }
        internal static int Pooled { get { lock (_free) return _free.Count; } }

        public static Block Rent()
        {
            lock (_free)
            {
                if (_free.Count > 0)
                {
                    Block r = _free.Pop();
                    r.InPool = false;
                    r.Count = 0;
                    _outstanding++;
                    return r;
                }
            }
            IntPtr p = PageMemory.Alloc(Tuning.Block);
            lock (_free) _outstanding++;
            return new Block { Ptr = p, Capacity = Tuning.Block, Count = 0 };
        }

        public static void Return(Block b)
        {
            if (b == null) return;
            lock (_free)
            {
                // O mesmo bloco duas vezes na pilha seria entregue a duas cópias ao mesmo tempo, e uma gravaria por cima da outra.
                if (b.InPool) throw new InvalidOperationException("Bloco devolvido duas vezes ao BlockPool.");
                b.InPool = true;
                b.Count = 0;
                _free.Push(b);
                _outstanding--;
            }
        }

        // Devolve ao sistema os blocos guardados; os alugados não são tocados. A fila chama quando nenhum trabalho roda.
        public static void Trim()
        {
            var gone = new List<Block>();
            lock (_free)
            {
                while (_free.Count > 0) gone.Add(_free.Pop());
            }
            foreach (Block b in gone)
            {
                PageMemory.Free(b.Ptr);
                b.Ptr = IntPtr.Zero;
                b.Capacity = 0;
            }
        }
    }
}
