using System;

namespace PathGrid.Core
{
    // XXH64 padrão, semente 0. Append aceita pedaços de qualquer tamanho; Digest pode ser chamado a qualquer momento e não altera o estado.
    public sealed unsafe class XxHash64
    {
        const ulong P1 = 0x9E3779B185EBCA87UL;
        const ulong P2 = 0xC2B2AE3D27D4EB4FUL;
        const ulong P3 = 0x165667B19E3779F9UL;
        const ulong P4 = 0x85EBCA77C2B2AE63UL;
        const ulong P5 = 0x27D4EB2F165667C5UL;
        const int Stripe = 32;

        ulong _v1 = unchecked(P1 + P2), _v2 = P2, _v3 = 0, _v4 = unchecked(0UL - P1);
        ulong _total;
        readonly byte[] _tail = new byte[Stripe];   // sobra do último Append, sempre menor que uma faixa de 32 bytes
        int _tailLen;

        public void Append(IntPtr p, int count)
        {
            if (count <= 0) return;
            unchecked
            {
                byte* src = (byte*)p;
                byte* end = src + count;
                _total += (ulong)count;
                fixed (byte* tail = _tail)
                {
                    if (_tailLen > 0)
                    {
                        // completa a faixa que ficou pela metade no Append anterior
                        int take = Math.Min(Stripe - _tailLen, count);
                        for (int i = 0; i < take; i++) tail[_tailLen + i] = src[i];
                        _tailLen += take;
                        src += take;
                        if (_tailLen < Stripe) return;
                        _v1 = Round(_v1, *(ulong*)tail);
                        _v2 = Round(_v2, *(ulong*)(tail + 8));
                        _v3 = Round(_v3, *(ulong*)(tail + 16));
                        _v4 = Round(_v4, *(ulong*)(tail + 24));
                        _tailLen = 0;
                    }

                    ulong v1 = _v1, v2 = _v2, v3 = _v3, v4 = _v4;
                    while (end - src >= Stripe)
                    {
                        v1 = Round(v1, *(ulong*)src);
                        v2 = Round(v2, *(ulong*)(src + 8));
                        v3 = Round(v3, *(ulong*)(src + 16));
                        v4 = Round(v4, *(ulong*)(src + 24));
                        src += Stripe;
                    }
                    _v1 = v1; _v2 = v2; _v3 = v3; _v4 = v4;

                    int rest = (int)(end - src);
                    for (int i = 0; i < rest; i++) tail[i] = src[i];
                    _tailLen = rest;
                }
            }
        }

        public ulong Digest()
        {
            unchecked
            {
                ulong h;
                if (_total >= Stripe)
                {
                    h = Rotl(_v1, 1) + Rotl(_v2, 7) + Rotl(_v3, 12) + Rotl(_v4, 18);
                    h = Merge(h, _v1);
                    h = Merge(h, _v2);
                    h = Merge(h, _v3);
                    h = Merge(h, _v4);
                }
                else h = P5;   // semente (0) + P5
                h += _total;

                fixed (byte* tail = _tail)
                {
                    byte* p = tail;
                    byte* end = tail + _tailLen;
                    while (end - p >= 8)
                    {
                        h ^= Round(0, *(ulong*)p);
                        h = Rotl(h, 27) * P1 + P4;
                        p += 8;
                    }
                    if (end - p >= 4)
                    {
                        h ^= *(uint*)p * P1;
                        h = Rotl(h, 23) * P2 + P3;
                        p += 4;
                    }
                    while (p < end)
                    {
                        h ^= *p * P5;
                        h = Rotl(h, 11) * P1;
                        p++;
                    }
                }

                h ^= h >> 33;
                h *= P2;
                h ^= h >> 29;
                h *= P3;
                h ^= h >> 32;
                return h;
            }
        }

        public static ulong Of(byte[] data)
        {
            var h = new XxHash64();
            fixed (byte* p = data) h.Append((IntPtr)p, data.Length);
            return h.Digest();
        }

        static ulong Round(ulong acc, ulong input)
        {
            unchecked
            {
                acc += input * P2;
                return Rotl(acc, 31) * P1;
            }
        }

        static ulong Merge(ulong acc, ulong v)
        {
            unchecked
            {
                acc ^= Round(0, v);
                return acc * P1 + P4;
            }
        }

        static ulong Rotl(ulong x, int r)
        {
            return (x << r) | (x >> (64 - r));
        }
    }
}
