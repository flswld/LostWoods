// Port of hk4e-go/gate/net/kcp_endecode.go.
// Application-layer packet format (after DLL transport framing is stripped):
//   [0x45 0x67] [cmdId u16 BE] [headLen u16 BE] [protoLen u32 BE] [head] [payload] [0x89 0xAB]
// The entire buffer is XOR-encrypted with a repeating key (ec2b XorKey during handshake,
// KeyBlock-derived XorKey after GetPlayerTokenRsp). Multiple packets may be concatenated
// within one transport payload.
using System;
using System.Collections.Generic;
using Google.Protobuf;

namespace LostWoods.Net.Hk4e.Client
{
    public struct Hk4eMsg
    {
        public ushort CmdId;
        public byte[] Head;    // raw PacketHead bytes (may be empty during login)
        public byte[] Payload; // raw protobuf-serialised body

        public bool TryParse(out IMessage message)
        {
            return CmdIdRegistry.TryParse(CmdId, Payload, out message);
        }
    }

    public static class Hk4eCodec
    {
        public const int HeaderLen = 10;               // [magic2][cmdId2][headLen2][protoLen4]
        public const int TailLen   = 2;                // [0x89 0xAB]
        public const int FrameOverhead = HeaderLen + TailLen;
        public const int PacketMaxLen = 343 * 1024;    // mirrors hk4e-go/gate/net constant

        /// <summary>Encode one message into the on-wire binary form (XOR-encrypted).</summary>
        public static byte[] Encode(ushort cmdId, byte[] head, byte[] payload, byte[] xorKey)
        {
            if (head    == null) head    = Array.Empty<byte>();
            if (payload == null) payload = Array.Empty<byte>();

            int packetLen = head.Length + payload.Length + FrameOverhead;
            if (packetLen > PacketMaxLen)
                throw new ArgumentException($"hk4e packet too long: {packetLen} > {PacketMaxLen}");

            var buf = new byte[packetLen];
            buf[0] = 0x45;
            buf[1] = 0x67;
            WriteUInt16BE(buf, 2, cmdId);
            WriteUInt16BE(buf, 4, (ushort)head.Length);
            WriteUInt32BE(buf, 6, (uint)payload.Length);
            Buffer.BlockCopy(head,    0, buf, 10,                 head.Length);
            Buffer.BlockCopy(payload, 0, buf, 10 + head.Length,   payload.Length);
            buf[packetLen - 2] = 0x89;
            buf[packetLen - 1] = 0xAB;

            Xor(buf, 0, buf.Length, xorKey);
            return buf;
        }

        /// <summary>Encode a protobuf message (cmdId resolved from registry, head left empty).</summary>
        public static byte[] EncodeMessage(IMessage message, byte[] xorKey)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (!CmdIdRegistry.TryGetCmdId(message.GetType(), out var cmdId))
                throw new ArgumentException($"no cmdId registered for {message.GetType().Name}");
            return Encode(cmdId, Array.Empty<byte>(), message.ToByteArray(), xorKey);
        }

        /// <summary>
        /// Decrypt <paramref name="data"/> in place and split it into messages.
        /// Returns the number of messages appended to <paramref name="output"/>.
        /// Malformed remainder (magic mismatch, truncated) is reported via <paramref name="error"/> and stops parsing.
        /// </summary>
        public static int Decode(byte[] data, byte[] xorKey, List<Hk4eMsg> output, out string error)
        {
            error = null;
            if (data == null || data.Length == 0) return 0;
            Xor(data, 0, data.Length, xorKey);
            return DecodeLoop(data, 0, data.Length, output, out error);
        }

        private static int DecodeLoop(byte[] data, int offset, int length, List<Hk4eMsg> output, out string error)
        {
            error = null;
            int count = 0;
            while (length > 0)
            {
                if (length < FrameOverhead)
                {
                    error = $"packet len less than {FrameOverhead}";
                    return count;
                }
                if (data[offset] != 0x45 || data[offset + 1] != 0x67)
                {
                    error = "head magic 0x4567 mismatch";
                    return count;
                }
                ushort cmdId    = ReadUInt16BE(data, offset + 2);
                ushort headLen  = ReadUInt16BE(data, offset + 4);
                uint   protoLen = ReadUInt32BE(data, offset + 6);
                int packetLen = (int)protoLen + headLen + FrameOverhead;
                if (packetLen > PacketMaxLen) { error = "packet len too long";    return count; }
                if (length    < packetLen)   { error = "packet len not enough";  return count; }
                int tailIdx = offset + HeaderLen + headLen + (int)protoLen;
                if (data[tailIdx] != 0x89 || data[tailIdx + 1] != 0xAB)
                {
                    error = "tail magic 0x89AB mismatch";
                    return count;
                }

                var msg = new Hk4eMsg { CmdId = cmdId };
                msg.Head = headLen == 0
                    ? Array.Empty<byte>()
                    : SliceCopy(data, offset + HeaderLen, headLen);
                msg.Payload = protoLen == 0
                    ? Array.Empty<byte>()
                    : SliceCopy(data, offset + HeaderLen + headLen, (int)protoLen);
                output.Add(msg);
                count++;

                offset += packetLen;
                length -= packetLen;
            }
            return count;
        }

        private static byte[] SliceCopy(byte[] src, int offset, int length)
        {
            var dst = new byte[length];
            Buffer.BlockCopy(src, offset, dst, 0, length);
            return dst;
        }

        internal static void Xor(byte[] data, int offset, int length, byte[] key)
        {
            if (key == null || key.Length == 0)
                throw new ArgumentException("xor key must be non-empty", nameof(key));
            int klen = key.Length;
            for (int i = 0; i < length; i++)
            {
                data[offset + i] ^= key[i % klen];
            }
        }

        private static void WriteUInt16BE(byte[] dst, int offset, ushort v)
        {
            dst[offset]     = (byte)(v >> 8);
            dst[offset + 1] = (byte)v;
        }

        private static void WriteUInt32BE(byte[] dst, int offset, uint v)
        {
            dst[offset]     = (byte)(v >> 24);
            dst[offset + 1] = (byte)(v >> 16);
            dst[offset + 2] = (byte)(v >> 8);
            dst[offset + 3] = (byte)v;
        }

        private static ushort ReadUInt16BE(byte[] src, int offset)
        {
            return (ushort)((src[offset] << 8) | src[offset + 1]);
        }

        private static uint ReadUInt32BE(byte[] src, int offset)
        {
            return ((uint)src[offset]     << 24)
                 | ((uint)src[offset + 1] << 16)
                 | ((uint)src[offset + 2] << 8)
                 |  (uint)src[offset + 3];
        }
    }
}
