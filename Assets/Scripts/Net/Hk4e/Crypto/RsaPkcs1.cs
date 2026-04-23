// RSA helpers for the hk4e-go dispatch flow.
//
// Server (hk4e-go/dispatch/controller/dispatch_controller.go) for client version >= 2.8 wraps
// the QueryCurRegionHttpRsp protobuf as:
//   content = base64( concat( RsaPkcs1Encrypt(chunkOf245Bytes) for each 245B chunk ) )   // 2048-bit keys → 256B ciphertext per chunk
//   sign    = base64( RsaPkcs1-SHA256 sign of the plaintext proto )
// We need the matching private key to decrypt, and the matching sign key's public half to verify.
//
// Unity's Mono runtime (used by the Editor and Standalone/Android players that don't opt into
// IL2CPP's CoreCLR-flavored BCL) ships the .NET Standard 2.1 *API surface* but leaves
// `RSA.ImportRSAPrivateKey` as a stub that throws PlatformNotSupportedException. `ImportParameters`
// IS implemented, though, so we parse the PKCS#1 PEM → ASN.1 DER structure ourselves and build an
// RSAParameters by hand.
using System;
using System.Security.Cryptography;
using System.Text;

namespace LostWoods.Net.Hk4e.Crypto
{
    public static class RsaPkcs1
    {
        private const int CipherChunkSize = 256; // 2048-bit RSA → 256 byte ciphertext blocks

        /// <summary>Parse a PKCS#1 RSA PRIVATE KEY PEM into a new RSA instance.</summary>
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

        /// <summary>Decrypt a chunked PKCS#1 v1.5 payload produced by the dispatch server.</summary>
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

        /// <summary>Verify a PKCS#1 v1.5 SHA-256 signature over the plaintext proto.</summary>
        public static bool VerifySha256(RSA rsa, byte[] data, byte[] signature)
        {
            if (rsa == null) throw new ArgumentNullException(nameof(rsa));
            if (data == null || signature == null) return false;
            return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        /// <summary>
        /// Encrypt a single PKCS#1 v1.5 block. Plaintext must be ≤ keySize/8 − 11 bytes
        /// (117 for a 1024-bit key, 245 for a 2048-bit key). Used by the account login flow to
        /// wrap the plaintext password before sending it to /mdk/shield/api/login.
        /// Although the passed RSA instance was loaded from a private-key PEM, Encrypt internally
        /// only needs Modulus + Exponent (the public half), so this works fine for our use case.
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
            // PEM format:
            //   -----BEGIN <label>-----
            //   <base64 body, possibly with \r\n>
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

            // Strip whitespace from the base64 body.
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
        // ASN.1 DER parser for PKCS#1 RSAPrivateKey
        // ---------------------------------------------------------------------
        // RSAPrivateKey ::= SEQUENCE {
        //     version           Version,          -- INTEGER (always 0 for two-prime keys)
        //     modulus           INTEGER,          -- n
        //     publicExponent    INTEGER,          -- e
        //     privateExponent   INTEGER,          -- d
        //     prime1            INTEGER,          -- p
        //     prime2            INTEGER,          -- q
        //     exponent1         INTEGER,          -- d mod (p-1)
        //     exponent2         INTEGER,          -- d mod (q-1)
        //     coefficient       INTEGER,          -- (inverse of q) mod p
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
            // Two-prime keys have version 0; multi-prime has version 1 (unsupported here).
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

            // RSAParameters expects each field at its natural size. Modulus/D are key-size bytes
            // (256 for RSA-2048); the CRT params are half-size (128). ReadInteger already stripped
            // the leading 0x00 sign byte, but after stripping a positive integer might be shorter
            // than the natural size (e.g. if p's top byte was zero). Left-pad to match.
            int keyBytes = n.Length;           // after sign-strip this IS the modulus length
            int halfBytes = (keyBytes + 1) / 2; // RSA-2048 → 128

            return new RSAParameters
            {
                Modulus  = LeftPad(n,    keyBytes),
                Exponent = e, // natural size, typically 3 bytes (0x010001)
                D        = LeftPad(d,    keyBytes),
                P        = LeftPad(p,    halfBytes),
                Q        = LeftPad(q,    halfBytes),
                DP       = LeftPad(dP,   halfBytes),
                DQ       = LeftPad(dQ,   halfBytes),
                InverseQ = LeftPad(qInv, halfBytes),
            };
        }

        /// <summary>Assert the next byte matches `expectedTag`, then read a DER length and advance.</summary>
        private static int ReadTagAndLength(byte[] der, ref int pos, byte expectedTag)
        {
            if (pos >= der.Length) throw new FormatException("PKCS#1: unexpected EOF (tag)");
            byte tag = der[pos++];
            if (tag != expectedTag)
                throw new FormatException($"PKCS#1: expected tag 0x{expectedTag:X2} got 0x{tag:X2} at offset {pos - 1}");
            return ReadLength(der, ref pos);
        }

        /// <summary>Read a DER length byte(s). Short form: 0x00–0x7F. Long form: 0x8N + N length bytes (big-endian).</summary>
        private static int ReadLength(byte[] der, ref int pos)
        {
            if (pos >= der.Length) throw new FormatException("PKCS#1: unexpected EOF (length byte)");
            int first = der[pos++];
            if ((first & 0x80) == 0) return first; // short form, 0..127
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

        /// <summary>Read an INTEGER, stripping the leading 0x00 sign byte if present.</summary>
        private static byte[] ReadInteger(byte[] der, ref int pos)
        {
            int len = ReadTagAndLength(der, ref pos, TagInteger);
            if (len < 0 || pos + len > der.Length)
                throw new FormatException("PKCS#1: INTEGER length out of range");
            // Strip the single leading 0x00 that ASN.1 adds to positive integers whose high bit is set.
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

        /// <summary>Left-pad `src` with leading zero bytes to reach `targetLen`. No-op if already >= target.</summary>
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
