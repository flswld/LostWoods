// 移植自 lost-woods-go/pkg/random/hk4e_mt19937.go NewKeyBlock。
// 由 64 位 seed (例如 GetPlayerTokenRsp.SecretKeySeed) 生成 4096 字节的会话 XorKey。
// 注意: KeyBlock 以大端序写 uint64 — 跟 Ec2b 的小端序不同。
namespace LostWoods.Net.Crypto
{
    /// <summary>从 GetPlayerTokenRsp 之后的服务端 seed 推导出的会话 XorKey。</summary>
    public static class KeyBlock
    {
        /// <summary>
        /// 构造 4096 字节的 XorKey。
        /// </summary>
        /// <param name="seed">服务端 seed (SecretKeySeed),或者 RSA 路径下经过异或处理后的 seed。</param>
        /// <param name="useMagicSeed">
        /// false: 旧路径(GetPlayerTokenReq 不带 KeyId)。我们的单机登录走这条。
        /// true:  2.8+ RSA 路径 — 先用 Uint64() 重新 seed 一次,再丢弃一个值。
        /// </param>
        public static byte[] Derive(ulong seed, bool useMagicSeed)
        {
            var rng = new Mt19937_64();
            rng.Seed(seed);
            if (useMagicSeed)
            {
                rng.Seed(rng.NextUInt64());
                rng.NextUInt64();
            }

            var data = new byte[4096];
            for (int i = 0; i < 4096 / 8; i++)
            {
                ulong v = rng.NextUInt64();
                int off = i << 3;
                // 大端序(对应 lost-woods-go 里的 binary.BigEndian.PutUint64)。
                data[off + 0] = (byte)(v >> 56);
                data[off + 1] = (byte)(v >> 48);
                data[off + 2] = (byte)(v >> 40);
                data[off + 3] = (byte)(v >> 32);
                data[off + 4] = (byte)(v >> 24);
                data[off + 5] = (byte)(v >> 16);
                data[off + 6] = (byte)(v >> 8);
                data[off + 7] = (byte)v;
            }
            return data;
        }
    }
}
