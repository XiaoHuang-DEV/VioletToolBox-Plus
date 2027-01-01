using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>One chunked memory-access range requested through the Sahara channel.</summary>
    public readonly struct MemoryRangeChunk
    {
        public ulong Address { get; }
        public uint Length { get; }

        public MemoryRangeChunk(ulong address, uint length)
        {
            Address = address;
            Length = length;
        }
    }

    /// <summary>
    /// Sahara memory read/write packet codec. Command IDs follow the public msm8974
    /// <c>boot_sahara_cmd_id</c> header: <c>SAHARA_MEMORY_DEBUG_ID</c> = 0x09 (target→host),
    /// <c>SAHARA_MEMORY_READ_ID</c> = 0x0A (host→target). The write-memory command ID has no
    /// matching entry in that public header; the constant below is a reserved placeholder and
    /// both the command ID and the payload layout are unverified on a real device.
    /// </summary>
    /// <remarks>
    /// NOTE: memory access over Sahara is not calibrated against a real boot ROM; the
    /// byte layout here must be re-validated on hardware before this path is enabled.
    /// </remarks>
    public static class SaharaMemoryProtocol
    {
        /// <summary>Target→host memory debug notification (public msm8974 header).</summary>
        public const ushort CommandMemoryDebug = 0x09;

        /// <summary>Host→target memory read request (public msm8974 header).</summary>
        public const ushort CommandReadMemory = 0x0A;

        /// <summary>
        /// Reserved host→target memory write request. No write-memory ID exists in the
        /// public msm8974 header; placeholder only, unverified on device.
        /// </summary>
        public const ushort CommandWriteMemory = 0x0F;

        private const int HeaderSize = 8;
        private const int RequestPayloadSize = 12;

        /// <summary>Builds a read-memory request packet: address (u64) + length (u32), little-endian.</summary>
        public static byte[] BuildReadMemory(ulong address, uint length)
        {
            var payload = new byte[RequestPayloadSize];
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(0), address);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), length);
            return BuildPacket(CommandReadMemory, payload);
        }

        /// <summary>
        /// Builds a write-memory request packet: address (u64) + length (u32) followed by
        /// the raw payload. The command ID is unverified (see class remarks).
        /// </summary>
        public static byte[] BuildWriteMemory(ulong address, uint length, ReadOnlySpan<byte> payload)
        {
            if (payload.Length != length)
                throw new ArgumentException("Payload length does not match the declared memory length", nameof(payload));

            var packet = new byte[HeaderSize + RequestPayloadSize + payload.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0), CommandWriteMemory);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)(RequestPayloadSize + payload.Length));
            BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(HeaderSize), address);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(HeaderSize + 8), length);
            payload.CopyTo(packet.AsSpan(HeaderSize + RequestPayloadSize));
            return packet;
        }

        /// <summary>
        /// Parses a memory-read response packet and validates the returned data length against
        /// the requested length.
        /// </summary>
        /// <exception cref="EdlTransportException">The response is truncated or the command code is unexpected.</exception>
        public static byte[] ParseReadMemoryResponse(ReadOnlySpan<byte> packet, uint expectedLength)
        {
            if (!TryReadCommand(packet, out var command))
                throw new EdlTransportException("Sahara 内存应答包长度不足");
            if (command != CommandMemoryDebug && command != CommandReadMemory)
                throw new EdlTransportException($"Sahara 内存应答命令码异常：0x{command:X}");
            if (packet.Length < HeaderSize)
                throw new EdlTransportException("Sahara 内存应答载荷长度不足");

            var payload = packet.Slice(HeaderSize);
            if (payload.Length != expectedLength)
                throw new EdlTransportException(
                    $"Sahara 内存返回长度异常：{payload.Length}，期望 {expectedLength}");
            return payload.ToArray();
        }

        /// <summary>
        /// Splits an absolute memory range into chunks no larger than <paramref name="maxChunkBytes"/>.
        /// Address and length overflow are rejected instead of wrapping.
        /// </summary>
        public static IReadOnlyList<MemoryRangeChunk> ChunkRange(ulong address, uint length, uint maxChunkBytes)
        {
            if (length == 0)
                throw new ArgumentOutOfRangeException(nameof(length), "Memory length must be greater than zero");
            if (maxChunkBytes == 0)
                throw new ArgumentOutOfRangeException(nameof(maxChunkBytes), "Chunk size must be greater than zero");

            var chunks = new List<MemoryRangeChunk>();
            var remaining = length;
            var cursor = address;
            while (remaining > 0)
            {
                var step = Math.Min(maxChunkBytes, remaining);
                chunks.Add(new MemoryRangeChunk(cursor, step));
                checked { cursor += step; }
                remaining -= step;
            }
            return chunks;
        }

        private static bool TryReadCommand(ReadOnlySpan<byte> packet, out ushort command)
        {
            command = 0;
            if (packet.Length < HeaderSize) return false;
            command = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(0));
            return true;
        }

        private static byte[] BuildPacket(ushort command, byte[] payload)
        {
            var packet = new byte[HeaderSize + payload.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0), command);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)payload.Length);
            payload.CopyTo(packet.AsSpan(HeaderSize));
            return packet;
        }
    }
}
