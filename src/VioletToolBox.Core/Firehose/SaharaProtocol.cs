using System;
using System.Buffers.Binary;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// Qualcomm Sahara download-mode protocol codec. The exchange is device-initiated:
    /// the device sends HELLO, the host answers HELLO_RESP, the device then asks for image
    /// slices with READ_DATA and reports each finished image with END_OF_IMAGE. The host
    /// answers a successful END_OF_IMAGE with DONE and the device replies DONE_RESP
    /// (status 0 = more images pending, status 1 = transfer complete).
    /// Packets use a little-endian 8-byte header (command: uint32, total packet length in
    /// bytes: uint32) followed by a fixed-type payload. Pure codec: no USB access, so it
    /// can be unit-tested against an in-memory transport.
    /// </summary>
    public static class SaharaProtocol
    {
        public const uint CommandHello = 0x1;
        public const uint CommandHelloResponse = 0x2;
        public const uint CommandReadData = 0x3;
        public const uint CommandEndOfImage = 0x4;
        public const uint CommandDone = 0x5;
        public const uint CommandDoneResponse = 0x6;
        public const uint CommandReset = 0x7;
        public const uint CommandResetResponse = 0x8;
        public const uint CommandReadData64 = 0x12;

        /// <summary>Size of the common Sahara packet header (command + total length).</summary>
        public const int HeaderSize = 8;

        public const uint HelloLength = 0x30;
        public const uint HelloResponseLength = 0x30;
        public const uint ReadDataLength = 0x14;
        public const uint ReadData64Length = 0x20;
        public const uint EndOfImageLength = 0x10;
        public const uint DoneLength = 0x8;
        public const uint DoneResponseLength = 0xc;
        public const uint ResetLength = 0x8;

        /// <summary>Protocol version reported by the host in HELLO_RESP.</summary>
        public const uint Version = 2;

        /// <summary>Compatible version reported by the host in HELLO_RESP.</summary>
        public const uint CompatibleVersion = 1;

        public const uint StatusSuccess = 0;

        public const uint ModeImageTxPending = 0x0;
        public const uint ModeImageTxComplete = 0x1;
        public const uint ModeMemoryDebug = 0x2;
        public const uint ModeCommand = 0x3;

        /// <summary>DONE_RESP status meaning the device expects further images.</summary>
        public const uint DoneStatusPending = 0;

        /// <summary>DONE_RESP status meaning the Sahara transfer is complete.</summary>
        public const uint DoneStatusComplete = 1;

        /// <summary>Device HELLO (0x01) request fields.</summary>
        public readonly struct HelloRequest
        {
            public uint Version { get; }
            public uint CompatibleVersion { get; }
            public uint MaxLength { get; }
            public uint Mode { get; }

            public HelloRequest(uint version, uint compatibleVersion, uint maxLength, uint mode)
            {
                Version = version;
                CompatibleVersion = compatibleVersion;
                MaxLength = maxLength;
                Mode = mode;
            }
        }

        /// <summary>Device READ_DATA (0x03) request asking for one slice of an image.</summary>
        public readonly struct ReadDataRequest
        {
            public uint ImageId { get; }
            public uint Offset { get; }
            public uint Length { get; }

            public ReadDataRequest(uint imageId, uint offset, uint length)
            {
                ImageId = imageId;
                Offset = offset;
                Length = length;
            }
        }

        /// <summary>Device READ_DATA64 (0x12) request used for large images or offsets.</summary>
        public readonly struct ReadData64Request
        {
            public ulong ImageId { get; }
            public ulong Offset { get; }
            public ulong Length { get; }

            public ReadData64Request(ulong imageId, ulong offset, ulong length)
            {
                ImageId = imageId;
                Offset = offset;
                Length = length;
            }
        }

        /// <summary>Device END_OF_IMAGE (0x04) result for one image.</summary>
        public readonly struct EndOfImageResult
        {
            public uint ImageId { get; }
            public uint Status { get; }

            public EndOfImageResult(uint imageId, uint status)
            {
                ImageId = imageId;
                Status = status;
            }
        }

        /// <summary>Device DONE_RESP (0x06) status.</summary>
        public readonly struct DoneResponseResult
        {
            public uint Status { get; }

            public DoneResponseResult(uint status)
            {
                Status = status;
            }
        }

        /// <summary>Parses a device HELLO packet.</summary>
        /// <exception cref="EdlTransportException">The packet is not a valid HELLO.</exception>
        public static HelloRequest ParseHello(ReadOnlySpan<byte> packet)
        {
            ReadOnlySpan<byte> payload = OpenPacket(packet, CommandHello, HelloLength, "HELLO");
            return new HelloRequest(
                BinaryPrimitives.ReadUInt32LittleEndian(payload),
                BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4)),
                BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8)),
                BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(12)));
        }

        /// <summary>
        /// Builds the host HELLO_RESP packet: version, compatible version, success status and
        /// the mode requested by the device.
        /// </summary>
        public static byte[] BuildHelloResponse(uint version, uint mode)
        {
            byte[] packet = new byte[HelloResponseLength];
            WriteHeader(packet, CommandHelloResponse, HelloResponseLength);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), version);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), CompatibleVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), StatusSuccess);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20), mode);
            return packet;
        }

        /// <summary>Builds HELLO_RESP with the standard host protocol version.</summary>
        public static byte[] BuildHelloResponse(uint mode) => BuildHelloResponse(Version, mode);

        /// <summary>Parses a device READ_DATA packet.</summary>
        /// <exception cref="EdlTransportException">The packet is not a valid READ_DATA.</exception>
        public static ReadDataRequest ParseReadData(ReadOnlySpan<byte> packet)
        {
            ReadOnlySpan<byte> payload = OpenPacket(packet, CommandReadData, ReadDataLength, "READ_DATA");
            return new ReadDataRequest(
                BinaryPrimitives.ReadUInt32LittleEndian(payload),
                BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4)),
                BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8)));
        }

        /// <summary>Parses a device READ_DATA64 packet.</summary>
        /// <exception cref="EdlTransportException">The packet is not a valid READ_DATA64.</exception>
        public static ReadData64Request ParseReadData64(ReadOnlySpan<byte> packet)
        {
            ReadOnlySpan<byte> payload = OpenPacket(packet, CommandReadData64, ReadData64Length, "READ_DATA64");
            return new ReadData64Request(
                BinaryPrimitives.ReadUInt64LittleEndian(payload),
                BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(8)),
                BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(16)));
        }

        /// <summary>Parses a device END_OF_IMAGE packet.</summary>
        /// <exception cref="EdlTransportException">The packet is not a valid END_OF_IMAGE.</exception>
        public static EndOfImageResult ParseEndOfImage(ReadOnlySpan<byte> packet)
        {
            ReadOnlySpan<byte> payload = OpenPacket(packet, CommandEndOfImage, EndOfImageLength, "END_OF_IMAGE");
            return new EndOfImageResult(
                BinaryPrimitives.ReadUInt32LittleEndian(payload),
                BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4)));
        }

        /// <summary>Parses a device DONE_RESP packet.</summary>
        /// <exception cref="EdlTransportException">The packet is not a valid DONE_RESP.</exception>
        public static DoneResponseResult ParseDoneResponse(ReadOnlySpan<byte> packet)
        {
            ReadOnlySpan<byte> payload = OpenPacket(packet, CommandDoneResponse, DoneResponseLength, "DONE_RESP");
            return new DoneResponseResult(BinaryPrimitives.ReadUInt32LittleEndian(payload));
        }

        /// <summary>Builds the host DONE packet (8 bytes, no payload) answering a finished image.</summary>
        public static byte[] BuildDone()
        {
            byte[] packet = new byte[DoneLength];
            WriteHeader(packet, CommandDone, DoneLength);
            return packet;
        }

        /// <summary>Builds the host RESET packet used to abort a failed Sahara exchange.</summary>
        public static byte[] BuildReset()
        {
            byte[] packet = new byte[ResetLength];
            WriteHeader(packet, CommandReset, ResetLength);
            return packet;
        }

        /// <summary>Reads the command and declared total length from a Sahara packet header.</summary>
        public static bool TryReadHeader(ReadOnlySpan<byte> packet, out uint command, out uint length)
        {
            command = 0;
            length = 0;
            if (packet.Length < HeaderSize)
                return false;
            command = BinaryPrimitives.ReadUInt32LittleEndian(packet);
            length = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(4));
            return true;
        }

        /// <summary>Maps a Sahara status code to a Chinese, operator-facing description.</summary>
        public static string StatusToText(uint status)
        {
            switch (status)
            {
                case 0x00: return "成功";
                case 0x01: return "当前状态下收到无效命令";
                case 0x02: return "主机与设备协议版本不匹配";
                case 0x03: return "设备协议版本无效";
                case 0x04: return "主机协议版本无效";
                case 0x05: return "收到的数据包大小无效";
                case 0x06: return "收到未预期的镜像 ID";
                case 0x07: return "镜像头大小无效";
                case 0x08: return "镜像数据大小无效";
                case 0x09: return "镜像类型无效";
                case 0x0a: return "传输长度无效";
                case 0x0b: return "接收长度无效";
                case 0x0c: return "收发数据时发生错误";
                case 0x0d: return "发送 READ_DATA 数据包时出错";
                case 0x0e: return "无法接收指定数量的程序头";
                case 0x0f: return "收到的程序头数据长度无效";
                case 0x10: return "ELF 镜像中存在多个共享段";
                case 0x11: return "程序头位置未初始化";
                case 0x12: return "目标地址无效";
                case 0x13: return "镜像头中的数据大小无效";
                case 0x14: return "收到的 ELF 头无效";
                case 0x15: return "HELLO_RESP 中包含未知主机错误";
                case 0x16: return "接收数据超时";
                case 0x17: return "发送数据超时";
                case 0x18: return "收到无效的主机模式";
                case 0x19: return "内存读取访问无效";
                case 0x1a: return "主机无法处理请求的读取数据大小";
                case 0x1b: return "不支持内存调试";
                case 0x1c: return "模式切换无效";
                case 0x1d: return "命令执行失败";
                case 0x1e: return "传递给命令执行的参数无效";
                case 0x1f: return "收到不支持的客户端命令";
                case 0x20: return "数据响应收到无效客户端命令";
                case 0x21: return "哈希表认证失败";
                case 0x22: return "ELF 镜像段哈希校验失败";
                case 0x23: return "ELF 镜像中未找到哈希表";
                case 0x24: return "设备初始化失败";
                case 0x25: return "未找到有效的 ELF 入口地址";
                case 0x26: return "ELF 哈希表大小无效";
                case 0x27: return "收到主机的 Sahara 复位命令";
                case 0x28: return "ELF 镜像中未找到 XBL_SEC 段";
                case 0x29: return "收到的 ELF 镜像格式无效";
                case 0x2a: return "收到的 XBL-SEC ELF 信息无效";
                case 0x2b: return "认证初始化失败";
                case 0x2c: return "未找到可加载段";
                case 0x2d: return "收到的 XBL 信息无效";
                case 0x2e: return "设备发生 FDL 超时复位";
                case 0x2f: return "设备检测到 USB 重连";
                case 0x30: return "设备错误未映射到已知 Sahara 错误码";
                default: return $"未知 Sahara 状态码（0x{status:X}）";
            }
        }

        /// <summary>Maps a Sahara mode value to a Chinese, operator-facing description.</summary>
        public static string ModeToText(uint mode)
        {
            switch (mode)
            {
                case ModeImageTxPending: return "镜像传输";
                case ModeImageTxComplete: return "镜像传输完成";
                case ModeMemoryDebug: return "内存调试";
                case ModeCommand: return "命令";
                default: return $"未知模式（0x{mode:X}）";
            }
        }

        private static ReadOnlySpan<byte> OpenPacket(ReadOnlySpan<byte> packet, uint expectedCommand,
            uint expectedLength, string label)
        {
            if (!TryReadHeader(packet, out uint command, out uint length))
                throw new EdlTransportException($"Sahara {label} 数据包长度不足");
            if (command != expectedCommand)
                throw new EdlTransportException($"Sahara 命令不匹配：收到 0x{command:X}，期望 {label}（0x{expectedCommand:X}）");
            if ((uint)packet.Length != length)
                throw new EdlTransportException($"Sahara {label} 数据包长度不一致：收到 {packet.Length} 字节，头部声明 {length} 字节");
            if (length != expectedLength)
                throw new EdlTransportException($"Sahara {label} 长度不符：头部声明 {length} 字节，期望 {expectedLength} 字节");
            return packet.Slice(HeaderSize, checked((int)expectedLength - HeaderSize));
        }

        private static void WriteHeader(byte[] packet, uint command, uint length)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0), command);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), length);
        }
    }
}
