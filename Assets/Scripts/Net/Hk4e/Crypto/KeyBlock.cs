// Port of hk4e-go/pkg/random/hk4e_mt19937.go NewKeyBlock.
// Produces the 4096-byte session XorKey from a 64-bit seed (e.g. GetPlayerTokenRsp.SecretKeySeed).
// Note: KeyBlock writes uint64 BIG-ENDIAN — distinct from Ec2b which writes little-endian.
namespace LostWoods.Net.Hk4e.Crypto
{
    /// <summary>Session XorKey derived from a server seed after GetPlayerTokenRsp.</summary>
    public static class KeyBlock
    {
        /// <summary>
        /// Build the 4096-byte XorKey.
        /// </summary>
        /// <param name="seed">Server-side seed (SecretKeySeed), or the XORed seed for the RSA path.</param>
        /// <param name="useMagicSeed">
        /// false: legacy path (no KeyId in GetPlayerTokenReq). Our standalone login path uses this.
        /// true:  2.8+ RSA path — reseeds once with Uint64() and then discards one value.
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
                // BigEndian (matches binary.BigEndian.PutUint64 in hk4e-go).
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
