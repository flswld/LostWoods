// lost-woods-go dispatch 流程的 RSA 辅助方法。
//
// 服务端 (lost-woods-go/dispatch/controller/dispatch_controller.go) 对 client version >= 2.8
// 会把 QueryCurRegionHttpRsp protobuf 包装成:
//   content = base64( concat( 每 245B 块都 RsaPkcs1Encrypt(chunkOf245Bytes) ) )   // 2048 位密钥 → 每块密文 256B
//   sign    = base64( 对明文 proto 做 RsaPkcs1-SHA256 签名 )
// 我们需要对应的私钥来解密,以及对应签名密钥的公钥来验证。
//
// Unity 的 Mono 运行时(编辑器和未启用 IL2CPP CoreCLR BCL 的 Standalone/Android Player 用的就是它)
// 提供了 .NET Standard 2.1 的 *API surface*,但 `RSA.ImportRSAPrivateKey` 只是个 stub,
// 调用时直接抛 PlatformNotSupportedException。`ImportParameters` 倒是真的实现了,所以我们
// 自己解析 PKCS#1 PEM → ASN.1 DER 结构,手动构造一个 RSAParameters。
using System;
using System.Security.Cryptography;
using System.Text;

namespace LostWoods.Net.Crypto
{
    public static class RsaPkcs1
    {
        private const int CipherChunkSize = 256; // 2048 位 RSA → 每块密文 256 字节

        /// <summary>解析一份 PKCS#1 RSA PRIVATE KEY PEM,返回一个新的 RSA 实例。</summary>
        public static RSA LoadPrivateKeyFromPem(string pem)
        {
            if (string.IsNullOrEmpty(pem))
                throw new ArgumentException("pem is empty", nameof(pem));
            byte[] der = ExtractDerFromPem(pem, "RSA PRIVATE KEY");
            RSAParameters rsaParams = ParsePkcs1PrivateKeyDer(der);
            var rsa = RSA.Create();
            rsa.ImportParameters(rsaParams);
            return rsa;
        }

        /// <summary>解密 dispatch 服务端按块拼接的 PKCS#1 v1.5 payload。</summary>
        public static byte[] DecryptChunked(RSA rsa, byte[] cipher)
        {
            if (rsa == null) throw new ArgumentNullException(nameof(rsa));
            if (cipher == null || cipher.Length == 0) return Array.Empty<byte>();
            if (cipher.Length % CipherChunkSize != 0)
                throw new ArgumentException(
                    $"ciphertext length {cipher.Length} not a multiple of {CipherChunkSize}", nameof(cipher));

            int numChunks = cipher.Length / CipherChunkSize;
            var outBuf = new byte[0];
            for (int i = 0; i < numChunks; i++)
            {
                var chunk = new byte[CipherChunkSize];
                Buffer.BlockCopy(cipher, i * CipherChunkSize, chunk, 0, CipherChunkSize);
                byte[] plain = rsa.Decrypt(chunk, RSAEncryptionPadding.Pkcs1);
                int off = outBuf.Length;
                Array.Resize(ref outBuf, off + plain.Length);
                Buffer.BlockCopy(plain, 0, outBuf, off, plain.Length);
            }
            return outBuf;
        }

        /// <summary>对明文 proto 校验 PKCS#1 v1.5 SHA-256 签名。</summary>
        public static bool VerifySha256(RSA rsa, byte[] data, byte[] signature)
        {
            if (rsa == null) throw new ArgumentNullException(nameof(rsa));
            if (data == null || signature == null) return false;
            return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        /// <summary>
        /// 加密单个 PKCS#1 v1.5 数据块。明文长度必须 ≤ keySize/8 − 11 字节
        /// (1024 位密钥 → 117 字节,2048 位密钥 → 245 字节)。账号登录流程在把明文密码
        /// 发到 /mdk/shield/api/login 前用它来包装。
        /// 即使传入的 RSA 实例是从私钥 PEM 加载的,Encrypt 内部只需要 Modulus + Exponent
        /// (公钥那一半),所以这里直接用没问题。
        /// </summary>
        public static byte[] EncryptPkcs1(RSA rsa, byte[] plaintext)
        {
            if (rsa == null) throw new ArgumentNullException(nameof(rsa));
            if (plaintext == null) throw new ArgumentNullException(nameof(plaintext));
            return rsa.Encrypt(plaintext, RSAEncryptionPadding.Pkcs1);
        }

        // ---------------------------------------------------------------------
        // PEM → DER
        // ---------------------------------------------------------------------

        private static byte[] ExtractDerFromPem(string pem, string label)
        {
            // PEM 格式:
            //   -----BEGIN <label>-----
            //   <base64 主体,可能含 \r\n>
            //   -----END <label>-----
            string beginMarker = $"-----BEGIN {label}-----";
            string endMarker   = $"-----END {label}-----";
            int begin = pem.IndexOf(beginMarker, StringComparison.Ordinal);
            if (begin < 0)
                throw new FormatException($"pem missing '{beginMarker}'");
            begin += beginMarker.Length;
            int end = pem.IndexOf(endMarker, begin, StringComparison.Ordinal);
            if (end < 0)
                throw new FormatException($"pem missing '{endMarker}'");

            // 去掉 base64 主体中的空白符。
            var sb = new StringBuilder(end - begin);
            for (int i = begin; i < end; i++)
            {
                char c = pem[i];
                if (c == '\r' || c == '\n' || c == ' ' || c == '\t') continue;
                sb.Append(c);
            }
            return Convert.FromBase64String(sb.ToString());
        }

        // ---------------------------------------------------------------------
        // PKCS#1 RSAPrivateKey 的 ASN.1 DER 解析器
        // ---------------------------------------------------------------------
        // RSAPrivateKey ::= SEQUENCE {
        //     version           Version,          -- INTEGER (双素数密钥固定为 0)
        //     modulus           INTEGER,          -- n
        //     publicExponent    INTEGER,          -- e
        //     privateExponent   INTEGER,          -- d
        //     prime1            INTEGER,          -- p
        //     prime2            INTEGER,          -- q
        //     exponent1         INTEGER,          -- d mod (p-1)
        //     exponent2         INTEGER,          -- d mod (q-1)
        //     coefficient       INTEGER,          -- (q 的逆) mod p
        //     otherPrimeInfos   OtherPrimeInfos OPTIONAL
        // }

        private const byte TagInteger  = 0x02;
        private const byte TagSequence = 0x30;

        private static RSAParameters ParsePkcs1PrivateKeyDer(byte[] der)
        {
            int pos = 0;
            int seqLen = ReadTagAndLength(der, ref pos, TagSequence);
            int seqEnd = pos + seqLen;
            if (seqEnd > der.Length)
                throw new FormatException("PKCS#1: SEQUENCE length exceeds buffer");

            byte[] version = ReadInteger(der, ref pos);
            // 双素数密钥 version 为 0;多素数 version 为 1(此处不支持)。
            if (version.Length != 1 || version[0] != 0x00)
                throw new FormatException($"PKCS#1: unsupported version (expected 0, got {(version.Length == 1 ? version[0] : -1)})");

            byte[] n    = ReadInteger(der, ref pos); // modulus
            byte[] e    = ReadInteger(der, ref pos); // publicExponent
            byte[] d    = ReadInteger(der, ref pos); // privateExponent
            byte[] p    = ReadInteger(der, ref pos); // prime1
            byte[] q    = ReadInteger(der, ref pos); // prime2
            byte[] dP   = ReadInteger(der, ref pos); // exponent1
            byte[] dQ   = ReadInteger(der, ref pos); // exponent2
            byte[] qInv = ReadInteger(der, ref pos); // coefficient

            // RSAParameters 要求每个字段都是它的自然长度。Modulus/D 是 key-size 字节
            // (RSA-2048 → 256);CRT 参数是一半大小(128)。ReadInteger 已经去掉了前导 0x00 符号字节,
            // 但去掉之后正整数仍可能比自然长度短(例如 p 的高字节恰好是 0)。这里左填充对齐。
            int keyBytes = n.Length;           // 去符号字节后,这就是 modulus 的实际长度
            int halfBytes = (keyBytes + 1) / 2; // RSA-2048 → 128

            return new RSAParameters
            {
                Modulus  = LeftPad(n,    keyBytes),
                Exponent = e, // 自然长度,通常 3 字节 (0x010001)
                D        = LeftPad(d,    keyBytes),
                P        = LeftPad(p,    halfBytes),
                Q        = LeftPad(q,    halfBytes),
                DP       = LeftPad(dP,   halfBytes),
                DQ       = LeftPad(dQ,   halfBytes),
                InverseQ = LeftPad(qInv, halfBytes),
            };
        }

        /// <summary>断言下一字节匹配 `expectedTag`,然后读取一个 DER 长度并前移指针。</summary>
        private static int ReadTagAndLength(byte[] der, ref int pos, byte expectedTag)
        {
            if (pos >= der.Length) throw new FormatException("PKCS#1: unexpected EOF (tag)");
            byte tag = der[pos++];
            if (tag != expectedTag)
                throw new FormatException($"PKCS#1: expected tag 0x{expectedTag:X2} got 0x{tag:X2} at offset {pos - 1}");
            return ReadLength(der, ref pos);
        }

        /// <summary>读取 DER 长度字段。短形式: 0x00–0x7F。长形式: 0x8N + N 个长度字节(大端序)。</summary>
        private static int ReadLength(byte[] der, ref int pos)
        {
            if (pos >= der.Length) throw new FormatException("PKCS#1: unexpected EOF (length byte)");
            int first = der[pos++];
            if ((first & 0x80) == 0) return first; // 短形式,0..127
            int numBytes = first & 0x7F;
            if (numBytes == 0)
                throw new FormatException("PKCS#1: indefinite-length encoding not allowed in DER");
            if (numBytes > 4)
                throw new FormatException($"PKCS#1: length field too large ({numBytes} bytes)");
            if (pos + numBytes > der.Length)
                throw new FormatException("PKCS#1: unexpected EOF (length bytes)");
            int len = 0;
            for (int i = 0; i < numBytes; i++)
            {
                len = (len << 8) | der[pos++];
            }
            if (len < 0)
                throw new FormatException("PKCS#1: length overflow");
            return len;
        }

        /// <summary>读一个 INTEGER,如果存在前导 0x00 符号字节则去掉。</summary>
        private static byte[] ReadInteger(byte[] der, ref int pos)
        {
            int len = ReadTagAndLength(der, ref pos, TagInteger);
            if (len < 0 || pos + len > der.Length)
                throw new FormatException("PKCS#1: INTEGER length out of range");
            // 去掉 ASN.1 给"高位是 1 的正整数"前面加的那个 0x00 符号字节。
            int start = pos;
            int effLen = len;
            if (effLen > 1 && der[start] == 0x00)
            {
                start++;
                effLen--;
            }
            var result = new byte[effLen];
            Buffer.BlockCopy(der, start, result, 0, effLen);
            pos += len;
            return result;
        }

        /// <summary>用前导 0 字节把 `src` 左填充到 `targetLen` 长度。如果已经 >= 目标长度则不动。</summary>
        private static byte[] LeftPad(byte[] src, int targetLen)
        {
            if (src.Length == targetLen) return src;
            if (src.Length > targetLen)
                throw new FormatException($"PKCS#1: integer longer ({src.Length}) than target size ({targetLen})");
            var padded = new byte[targetLen];
            Buffer.BlockCopy(src, 0, padded, targetLen - src.Length, src.Length);
            return padded;
        }
    }
}
