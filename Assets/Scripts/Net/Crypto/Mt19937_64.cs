// 移植自 lost-woods-go/pkg/random/hk4e_mt19937.go (MT19937_64)。
// 对相同的 seed,产生与 Go 源码逐位一致的 Uint64 序列。
namespace LostWoods.Net.Crypto
{
    /// <summary>64 位 Mersenne Twister,用于 ec2b XorKey 和 hk4e KeyBlock 推导。</summary>
    internal sealed class Mt19937_64
    {
        private const int N = 312;
        private const int M = 156;
        private const ulong MATRIX_A = 0xB5026F5AA96619E9UL;
        private const ulong UPPER_MASK = 0xFFFFFFFF80000000UL;
        private const ulong LOWER_MASK = 0x7FFFFFFFUL;

        private readonly ulong[] _array = new ulong[N];
        private ulong _index = N + 1;

        /// <summary>跟 Go 的 source.Seed 完全一致地为生成器播种。</summary>
        public void Seed(ulong seed)
        {
            _array[0] = seed;
            for (_index = 1; _index < N; _index++)
            {
                ulong prev = _array[_index - 1];
                _array[_index] = 0x5851F42D4C957F2DUL * (prev ^ (prev >> 62)) + _index;
            }
        }

        /// <summary>生成下一个 64 位随机整数。</summary>
        public ulong NextUInt64()
        {
            if (_index >= N)
            {
                if (_index == N + 1)
                {
                    Seed(5489UL);
                }

                int i;
                ulong x;
                for (i = 0; i < N - M; i++)
                {
                    x = (_array[i] & UPPER_MASK) | (_array[i + 1] & LOWER_MASK);
                    _array[i] = _array[i + M] ^ (x >> 1) ^ ((x & 1UL) == 0UL ? 0UL : MATRIX_A);
                }
                for (; i < N - 1; i++)
                {
                    x = (_array[i] & UPPER_MASK) | (_array[i + 1] & LOWER_MASK);
                    _array[i] = _array[i + (M - N)] ^ (x >> 1) ^ ((x & 1UL) == 0UL ? 0UL : MATRIX_A);
                }
                x = (_array[N - 1] & UPPER_MASK) | (_array[0] & LOWER_MASK);
                _array[N - 1] = _array[M - 1] ^ (x >> 1) ^ ((x & 1UL) == 0UL ? 0UL : MATRIX_A);
                _index = 0;
            }

            ulong y = _array[_index];
            _index++;
            y ^= (y >> 29) & 0x5555555555555555UL;
            y ^= (y << 17) & 0x71D67FFFEDA60000UL;
            y ^= (y << 37) & 0xFFF7EEE000000000UL;
            y ^= y >> 43;
            return y;
        }
    }
}
