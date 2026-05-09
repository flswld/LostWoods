// 移植自 lost-woods-go/pkg/random/hk4e_ec2b.go。
// 加载一份 ec2b key blob (5172 字节: "Ec2b"|u32 keyLen=16|16B key|u32 dataLen=2048|2048B data),
// 通过 keyScramble + MT19937_64 推导出 4096 字节的 dispatch XorKey。
using System;

namespace LostWoods.Net.Crypto
{
    /// <summary>
    /// Dispatch ec2b 密钥。持有原始 16 字节 key、2048 字节 data,以及推导出的 4096 字节 XorKey。
    /// </summary>
    public sealed class Ec2b
    {
        public byte[] Key { get; private set; } = new byte[16];
        public byte[] Data { get; private set; } = new byte[2048];
        public ulong Seed { get; private set; }
        public byte[] XorKey { get; private set; } = new byte[4096];

        private Ec2b() { }

        /// <summary>解析 QueryCurrRegionHttpRsp.ClientSecretKey 里下发的原始 ec2b blob。</summary>
        public static Ec2b Load(byte[] blob)
        {
            if (blob == null || blob.Length < 4 + 4 + 16 + 4 + 2048)
            {
                throw new ArgumentException("invalid ec2b key: length");
            }
            if (blob[0] != (byte)'E' || blob[1] != (byte)'c' || blob[2] != (byte)'2' || blob[3] != (byte)'b')
            {
                throw new ArgumentException("invalid ec2b key: magic");
            }
            uint keyLen = BitConverter.ToUInt32(blob, 4);  // 在所有 Unity 目标平台都是小端序
            if (keyLen != 16)
            {
                throw new ArgumentException("invalid ec2b key: keyLen");
            }
            uint dataLen = BitConverter.ToUInt32(blob, 24);
            if (dataLen != 2048)
            {
                throw new ArgumentException("invalid ec2b key: dataLen");
            }

            var e = new Ec2b();
            Buffer.BlockCopy(blob, 8, e.Key, 0, 16);
            Buffer.BlockCopy(blob, 28, e.Data, 0, 2048);
            e.Init();
            return e;
        }

        private void Init()
        {
            // keyScramble 修改的是 Key 的一份 COPY,原始 Key 不变。
            var scrambled = new byte[16];
            Buffer.BlockCopy(Key, 0, scrambled, 0, 16);
            KeyScramble(scrambled);
            ulong seed = GetSeed(scrambled, Data);
            Seed = seed;

            var rng = new Mt19937_64();
            rng.Seed(seed);
            // XorKey: 512 个 u64,以小端序写入(对应 Go 的 binary.LittleEndian.PutUint64)。
            for (int i = 0; i < 4096 / 8; i++)
            {
                ulong v = rng.NextUInt64();
                int off = i << 3;
                XorKey[off + 0] = (byte)v;
                XorKey[off + 1] = (byte)(v >> 8);
                XorKey[off + 2] = (byte)(v >> 16);
                XorKey[off + 3] = (byte)(v >> 24);
                XorKey[off + 4] = (byte)(v >> 32);
                XorKey[off + 5] = (byte)(v >> 40);
                XorKey[off + 6] = (byte)(v >> 48);
                XorKey[off + 7] = (byte)(v >> 56);
            }
        }

        private static ulong GetSeed(byte[] key, byte[] data)
        {
            ulong v = ~0xCEAC3B5A867837ACUL;
            v ^= ReadU64LE(key, 0);
            v ^= ReadU64LE(key, 8);
            int n = data.Length >> 3;
            for (int i = 0; i < n; i++)
            {
                v ^= ReadU64LE(data, i << 3);
            }
            return v;
        }

        private static ulong ReadU64LE(byte[] b, int o)
        {
            return (ulong)b[o]
                 | ((ulong)b[o + 1] << 8)
                 | ((ulong)b[o + 2] << 16)
                 | ((ulong)b[o + 3] << 24)
                 | ((ulong)b[o + 4] << 32)
                 | ((ulong)b[o + 5] << 40)
                 | ((ulong)b[o + 6] << 48)
                 | ((ulong)b[o + 7] << 56);
        }

        // ---- AES 逆变换扰乱器 ---------------------------------------------

        private static void KeyScramble(byte[] key)
        {
            // 11 个轮密钥,每个 16 字节,由 aesXorTable[0] ^ aesXorTable[1] 推出。
            var roundKeys = new byte[11 * 16];
            for (int r = 0; r < 11; r++)
            {
                for (int i = 0; i < 16; i++)
                {
                    byte acc = 0;
                    int baseIdx = (r << 8) + (i << 4);
                    for (int j = 0; j < 16; j++)
                    {
                        int idx = baseIdx + j;
                        acc ^= (byte)(Ec2bTables.AesXorTable1[idx] ^ Ec2bTables.AesXorTable0[idx]);
                    }
                    roundKeys[r * 16 + i] = acc;
                }
            }

            XorRoundKey(key, roundKeys, 0);
            for (int r = 1; r < 10; r++)
            {
                SubBytesInv(key);
                ShiftRowsInv(key);
                MixColsInv(key);
                XorRoundKey(key, roundKeys, r * 16);
            }
            SubBytesInv(key);
            ShiftRowsInv(key);
            XorRoundKey(key, roundKeys, 10 * 16);

            for (int i = 0; i < 16; i++)
            {
                key[i] ^= Ec2bTables.KeyXorTable[i];
            }
        }

        private static void XorRoundKey(byte[] key, byte[] roundKeys, int off)
        {
            for (int i = 0; i < 16; i++)
            {
                key[i] ^= roundKeys[off + i];
            }
        }

        private static void SubBytesInv(byte[] key)
        {
            for (int i = 0; i < 16; i++)
            {
                key[i] = Ec2bTables.LookupSboxInv[key[i]];
            }
        }

        private static void ShiftRowsInv(byte[] key)
        {
            Span<byte> tmp = stackalloc byte[16];
            for (int i = 0; i < 16; i++) tmp[i] = key[i];
            for (int i = 0; i < 16; i++)
            {
                key[i] = tmp[Ec2bTables.ShiftRowsTableInv[i]];
            }
        }

        private static void MixColsInv(byte[] key)
        {
            MixColInv(key, 0);
            MixColInv(key, 4);
            MixColInv(key, 8);
            MixColInv(key, 12);
        }

        private static void MixColInv(byte[] key, int o)
        {
            byte a0 = key[o + 0], a1 = key[o + 1], a2 = key[o + 2], a3 = key[o + 3];
            key[o + 0] = (byte)(Ec2bTables.LookupG14[a0] ^ Ec2bTables.LookupG9[a3] ^ Ec2bTables.LookupG13[a2] ^ Ec2bTables.LookupG11[a1]);
            key[o + 1] = (byte)(Ec2bTables.LookupG14[a1] ^ Ec2bTables.LookupG9[a0] ^ Ec2bTables.LookupG13[a3] ^ Ec2bTables.LookupG11[a2]);
            key[o + 2] = (byte)(Ec2bTables.LookupG14[a2] ^ Ec2bTables.LookupG9[a1] ^ Ec2bTables.LookupG13[a0] ^ Ec2bTables.LookupG11[a3]);
            key[o + 3] = (byte)(Ec2bTables.LookupG14[a3] ^ Ec2bTables.LookupG9[a2] ^ Ec2bTables.LookupG13[a1] ^ Ec2bTables.LookupG11[a0]);
        }
    }
}
