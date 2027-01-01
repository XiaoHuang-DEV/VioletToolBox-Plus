using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>One programmer image exchanged over the Sahara channel.</summary>
    public sealed record ProgrammerImage(uint ImageId, string FilePath);

    /// <summary>Configurable endpoint and timing options for one EDL transport session.</summary>
    public sealed record EdlTransportOptions(
        byte BulkInEndpoint = EdlTransport.DefaultBulkInEndpoint,
        byte BulkOutEndpoint = EdlTransport.DefaultBulkOutEndpoint,
        int TimeoutMs = FirehoseTiming.DefaultTimeoutMs,
        bool ZlpAwareHost = true,
        int BulkMaxPacketSize = 65536,
        int ProgramCompletionTimeoutMs = EdlTransport.DefaultProgramCompletionTimeoutMs,
        int ReadCompletionTimeoutMs = EdlTransport.DefaultReadCompletionTimeoutMs);

    /// <summary>
    /// Facade over the Sahara download exchange and the Firehose bulk channel. Owns the
    /// lifecycle of one USB session: enter Firehose (serve programmer images requested by
    /// the device), configure storage, then read / write / erase sectors. The USB
    /// interaction is behind <see cref="IUsbTransport"/> so the same flow runs against an
    /// in-memory fake in tests.
    /// </summary>
    public sealed class EdlTransport : IDisposable
    {
        /// <summary>Qualcomm EDL USB vendor ID.</summary>
        public const ushort EdlVendorId = 0x05C6;

        /// <summary>9008 bootloader USB product ID.</summary>
        public const ushort EdlProductId = 0x9008;

        /// <summary>Default bulk IN endpoint (device→host), matching the original 9008 layout.</summary>
        public const byte DefaultBulkInEndpoint = 0x81;

        /// <summary>Default bulk OUT endpoint (host→device), matching the original 9008 layout.</summary>
        public const byte DefaultBulkOutEndpoint = 0x01;

        /// <summary>Default wait for the device completion response after a program payload.</summary>
        public const int DefaultProgramCompletionTimeoutMs = 120000;

        /// <summary>Default wait for the trailing response after raw read data.</summary>
        public const int DefaultReadCompletionTimeoutMs = 10000;

        private const uint DefaultMaxPayloadBytes = 1048576;
        private const int DefaultBulkMaxPacketSize = 65536;
        private const int SaharaMaxPacketLength = 4096;
        private const int SaharaRetryDelayMs = 10;
        private const int FirehoseReadChunkSize = 65536;
        private const int FirehoseMaxResponseBytes = 1024 * 1024;
        private const int FirehoseRetryDelayMs = 5;
        private const int FirehoseZeroReadTolerance = 8;

        private readonly IUsbTransport _transport;
        private readonly Action<string>? _log;
        private readonly int _timeoutMs;
        private readonly byte _bulkInEndpoint;
        private readonly byte _bulkOutEndpoint;
        private readonly bool _zlpAwareHost;
        private readonly int _bulkMaxPacketSize;
        private readonly int _programCompletionTimeoutMs;
        private readonly int _readCompletionTimeoutMs;

        // Inbound bytes that arrived in the same bulk transfer as a parsed Firehose
        // response (for example the binary payload following a rawmode ACK).
        private byte[] _rx = Array.Empty<byte>();
        private int _rxStart;
        private int _rxEnd;

        private bool _firehoseEntered;
        private bool _disposed;

        /// <summary>True after the Sahara exchange finished and the device answers Firehose XML.</summary>
        public bool FirehoseEntered => _firehoseEntered;

        private int RxAvailable => _rxEnd - _rxStart;

        public EdlTransport(IUsbTransport transport, Action<string>? log = null, int? timeoutMs = null)
            : this(transport, log, new EdlTransportOptions(TimeoutMs: timeoutMs ?? FirehoseTiming.DefaultTimeoutMs))
        {
        }

        public EdlTransport(IUsbTransport transport, Action<string>? log, EdlTransportOptions? options)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _log = log;
            var opts = options ?? new EdlTransportOptions();
            _timeoutMs = opts.TimeoutMs <= 0 ? FirehoseTiming.DefaultTimeoutMs : opts.TimeoutMs;
            _bulkInEndpoint = opts.BulkInEndpoint;
            _bulkOutEndpoint = opts.BulkOutEndpoint;
            _zlpAwareHost = opts.ZlpAwareHost;
            _bulkMaxPacketSize = opts.BulkMaxPacketSize <= 0 ? DefaultBulkMaxPacketSize : opts.BulkMaxPacketSize;
            _programCompletionTimeoutMs = opts.ProgramCompletionTimeoutMs <= 0
                ? DefaultProgramCompletionTimeoutMs
                : opts.ProgramCompletionTimeoutMs;
            _readCompletionTimeoutMs = opts.ReadCompletionTimeoutMs <= 0
                ? DefaultReadCompletionTimeoutMs
                : opts.ReadCompletionTimeoutMs;
        }

        /// <summary>Creates a transport backed by the real libusb implementation.</summary>
        public static EdlTransport CreateDefault(Action<string>? log = null) =>
            new(new LibUsbTransport(), log);

        /// <summary>
        /// Opens the 9008 device and runs the Sahara exchange serving one programmer image.
        /// Legacy single-file callers map image id 13, matching the previous QSaharaServer flow.
        /// </summary>
        public Task EnterFirehoseAsync(string programmerPath, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(programmerPath))
                throw new EdlTransportException("编程器镜像路径为空");
            if (!File.Exists(programmerPath))
                throw new EdlTransportException($"编程器镜像不存在：{Path.GetFileName(programmerPath)}");

            var images = new[] { new ProgrammerImage(13, programmerPath) };
            return EnterFirehoseAsync(images, cancellationToken);
        }

        /// <summary>
        /// Runs the Sahara exchange and serves every image the device requests by image id.
        /// The device drives the transfer: it sends HELLO first, then READ_DATA requests and
        /// END_OF_IMAGE results for each image in the manifest.
        /// </summary>
        public async Task EnterFirehoseAsync(IReadOnlyList<ProgrammerImage> images,
            CancellationToken cancellationToken = default)
        {
            if (images == null || images.Count == 0)
                throw new EdlTransportException("编程器清单为空");
            cancellationToken.ThrowIfCancellationRequested();

            var manifest = new Dictionary<uint, ProgrammerImageData>(images.Count);
            foreach (var image in images)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (image == null)
                    throw new EdlTransportException("编程器清单包含空条目");
                if (string.IsNullOrWhiteSpace(image.FilePath))
                    throw new EdlTransportException("编程器镜像路径为空");
                if (!File.Exists(image.FilePath))
                    throw new EdlTransportException($"编程器镜像不存在：{Path.GetFileName(image.FilePath)}");
                if (manifest.ContainsKey(image.ImageId))
                    throw new EdlTransportException($"编程器镜像 ID 重复：{image.ImageId}");
                manifest[image.ImageId] = new ProgrammerImageData(
                    image.ImageId, Path.GetFileName(image.FilePath), File.ReadAllBytes(image.FilePath));
            }

            if (!_transport.IsOpen)
                _transport.Open(EdlVendorId, EdlProductId, null, _timeoutMs);

            _firehoseEntered = false;
            ClearRx();
            await RunSaharaAsync(manifest, cancellationToken).ConfigureAwait(false);
            _firehoseEntered = true;
            _log?.Invoke("编程器已加载，Firehose 会话已建立");
        }

        private async Task RunSaharaAsync(Dictionary<uint, ProgrammerImageData> images,
            CancellationToken cancellationToken)
        {
            byte[] helloPacket = await ReadSaharaPacketAsync(cancellationToken).ConfigureAwait(false);
            SaharaProtocol.HelloRequest hello;
            try
            {
                hello = SaharaProtocol.ParseHello(helloPacket);
            }
            catch (EdlTransportException)
            {
                SendResetBestEffort();
                throw;
            }

            EnsureImageTransferMode(hello.Mode, hello.Version, hello.MaxLength);
            WritePacket(SaharaProtocol.BuildHelloResponse(SaharaProtocol.Version, hello.Mode));

            var complete = false;
            while (!complete)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] packet = await ReadSaharaPacketAsync(cancellationToken).ConfigureAwait(false);
                if (!SaharaProtocol.TryReadHeader(packet, out uint command, out _))
                {
                    SendResetBestEffort();
                    throw new EdlTransportException("Sahara 数据包头无效");
                }

                switch (command)
                {
                    case SaharaProtocol.CommandHello:
                    {
                        // The device may repeat HELLO when its first copy was missed; answer again.
                        SaharaProtocol.HelloRequest repeated;
                        try
                        {
                            repeated = SaharaProtocol.ParseHello(packet);
                        }
                        catch (EdlTransportException)
                        {
                            SendResetBestEffort();
                            throw;
                        }
                        EnsureImageTransferMode(repeated.Mode, repeated.Version, repeated.MaxLength);
                        WritePacket(SaharaProtocol.BuildHelloResponse(SaharaProtocol.Version, repeated.Mode));
                        break;
                    }
                    case SaharaProtocol.CommandReadData:
                    {
                        SaharaProtocol.ReadDataRequest request;
                        try
                        {
                            request = SaharaProtocol.ParseReadData(packet);
                        }
                        catch (EdlTransportException)
                        {
                            SendResetBestEffort();
                            throw;
                        }
                        ServeImageChunk(images, request.ImageId, request.Offset, request.Length, cancellationToken);
                        break;
                    }
                    case SaharaProtocol.CommandReadData64:
                    {
                        SaharaProtocol.ReadData64Request request;
                        try
                        {
                            request = SaharaProtocol.ParseReadData64(packet);
                        }
                        catch (EdlTransportException)
                        {
                            SendResetBestEffort();
                            throw;
                        }
                        ServeImageChunk(images, request.ImageId, request.Offset, request.Length, cancellationToken);
                        break;
                    }
                    case SaharaProtocol.CommandEndOfImage:
                    {
                        SaharaProtocol.EndOfImageResult result;
                        try
                        {
                            result = SaharaProtocol.ParseEndOfImage(packet);
                        }
                        catch (EdlTransportException)
                        {
                            SendResetBestEffort();
                            throw;
                        }
                        if (result.Status != SaharaProtocol.StatusSuccess)
                        {
                            throw new EdlTransportException(
                                $"设备报告编程器镜像发送失败：{SaharaProtocol.StatusToText(result.Status)}" +
                                $"（镜像 ID {result.ImageId}，状态码 0x{result.Status:X}）",
                                (int)result.Status);
                        }
                        if (images.TryGetValue(result.ImageId, out ProgrammerImageData? sentImage))
                            _log?.Invoke($"已发送编程器镜像 {sentImage.Name}（{sentImage.Data.Length:N0} 字节）");
                        WritePacket(SaharaProtocol.BuildDone());
                        break;
                    }
                    case SaharaProtocol.CommandDoneResponse:
                    {
                        SaharaProtocol.DoneResponseResult doneResponse;
                        try
                        {
                            doneResponse = SaharaProtocol.ParseDoneResponse(packet);
                        }
                        catch (EdlTransportException)
                        {
                            SendResetBestEffort();
                            throw;
                        }
                        if (doneResponse.Status == SaharaProtocol.DoneStatusComplete)
                        {
                            complete = true;
                        }
                        else if (doneResponse.Status != SaharaProtocol.DoneStatusPending)
                        {
                            throw new EdlTransportException(
                                $"Sahara DONE_RESP 状态异常：{SaharaProtocol.StatusToText(doneResponse.Status)}" +
                                $"（状态码 0x{doneResponse.Status:X}）",
                                (int)doneResponse.Status);
                        }
                        break;
                    }
                    default:
                        throw new EdlTransportException($"收到未预期的 Sahara 命令：0x{command:X}");
                }
            }
        }

        private void EnsureImageTransferMode(uint mode, uint version, uint maxLength)
        {
            if (mode != SaharaProtocol.ModeImageTxPending)
            {
                SendResetBestEffort();
                throw new EdlTransportException(
                    $"设备处于 Sahara {SaharaProtocol.ModeToText(mode)}模式，无法加载编程器镜像");
            }
            _log?.Invoke($"设备进入 Sahara 下载模式（协议版本 {version}，最大包长 {maxLength}）");
        }

        private void ServeImageChunk(Dictionary<uint, ProgrammerImageData> images, ulong imageId, ulong offset,
            ulong length, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (imageId > uint.MaxValue || !images.TryGetValue((uint)imageId, out ProgrammerImageData? image))
            {
                SendResetBestEffort();
                throw new EdlTransportException($"设备请求了未提供的编程器镜像 ID：{imageId}");
            }

            ulong imageLength = (ulong)image.Data.Length;
            if (offset > imageLength || length > imageLength - offset)
            {
                SendResetBestEffort();
                throw new EdlTransportException(
                    $"设备请求的镜像数据范围非法：镜像 ID {imageId}，偏移 {offset}，长度 {length}，镜像大小 {imageLength}");
            }

            if (length == 0)
                return;
            if (offset == 0)
                _log?.Invoke($"开始发送编程器镜像 {image.Name}（{image.Data.Length:N0} 字节）");

            int sliceOffset = checked((int)offset);
            int sliceLength = checked((int)length);
            int sent = 0;
            while (sent < sliceLength)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int remaining = sliceLength - sent;
                byte[] chunk = image.Data.AsSpan(sliceOffset + sent, remaining).ToArray();
                int written = _transport.BulkWrite(_bulkOutEndpoint, chunk, remaining, _timeoutMs);
                if (written <= 0)
                    throw new EdlTransportException($"Sahara 镜像数据写入失败：已写入 {sent}/{sliceLength} 字节");
                if (written > remaining)
                    throw new EdlTransportException(
                        $"Sahara 镜像数据写入返回值异常：返回 {written} 字节，待写入 {remaining} 字节");
                sent += written;
            }
        }

        private void SendResetBestEffort()
        {
            try
            {
                WritePacket(SaharaProtocol.BuildReset());
            }
            catch (EdlTransportException)
            {
                // A failing reset must not mask the original error.
            }
        }

        private async Task<byte[]> ReadSaharaPacketAsync(CancellationToken cancellationToken)
        {
            long deadline = Environment.TickCount64 + _timeoutMs;
            byte[] packet = new byte[SaharaMaxPacketLength];
            int received = 0;
            int expected = -1;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (expected > 0 && received == expected)
                    return packet.AsSpan(0, received).ToArray();

                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    throw new EdlTransportException(received == 0
                        ? $"等待设备 Sahara 数据超时（{_timeoutMs} ms）"
                        : "Sahara 数据包接收不完整，等待超时");
                }

                int requestLength = expected > 0
                    ? expected - received
                    : SaharaMaxPacketLength - received;
                if (requestLength <= 0)
                    throw new EdlTransportException($"Sahara 数据包长度超出上限：{received} 字节");

                byte[] chunk = new byte[requestLength];
                int count;
                try
                {
                    count = _transport.BulkRead(_bulkInEndpoint, chunk, requestLength,
                        checked((int)Math.Min(remaining, int.MaxValue)));
                }
                catch (EdlTransportException ex) when (IsTransportTimeout(ex))
                {
                    throw new EdlTransportException(received == 0
                        ? $"等待设备 Sahara 数据超时（{_timeoutMs} ms）"
                        : "Sahara 数据包接收不完整，等待超时", ex);
                }

                if (count < 0)
                    throw new EdlTransportException("读取 Sahara 数据失败");
                if (count == 0)
                {
                    await Task.Delay(SaharaRetryDelayMs, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (count > requestLength)
                    throw new EdlTransportException($"Sahara 数据读取返回值异常：返回 {count} 字节，请求 {requestLength} 字节");

                Buffer.BlockCopy(chunk, 0, packet, received, count);
                received += count;

                if (expected < 0 && received >= SaharaProtocol.HeaderSize)
                {
                    if (!SaharaProtocol.TryReadHeader(packet.AsSpan(0, received), out _, out uint length))
                        throw new EdlTransportException("Sahara 数据包头无效");
                    if (length < SaharaProtocol.HeaderSize || length > SaharaMaxPacketLength)
                        throw new EdlTransportException($"Sahara 数据包长度非法：{length}");
                    expected = (int)length;
                }

                if (expected > 0 && received > expected)
                {
                    throw new EdlTransportException(
                        $"Sahara 数据包长度与头部声明不一致：收到 {received} 字节，头部声明 {expected} 字节");
                }
            }
        }

        /// <summary>Sends the configure command for the selected storage medium.</summary>
        public async Task ConfigureAsync(string memoryName, CancellationToken cancellationToken = default)
        {
            EnsureFirehose();
            var xml = FirehoseProtocol.BuildConfigure(memoryName, DefaultMaxPayloadBytes, zlpAwareHost: _zlpAwareHost);
            await SendXmlAsync(xml, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Reads <paramref name="numSectors"/> sectors from the device into a byte array.</summary>
        public async Task<byte[]> ReadSectorsAsync(int lun, ulong startSector, ulong numSectors, int sectorSize,
            CancellationToken cancellationToken = default)
        {
            EnsureFirehose();
            if (numSectors == 0)
                throw new EdlTransportException("读取扇区数必须大于零");
            var totalBytes = FirehoseProtocol.BytesForSectors(numSectors, sectorSize);
            if (totalBytes > int.MaxValue)
                throw new EdlTransportException("读取数据超过 2 GB，请改用流式读取接口");

            var buffer = new byte[(int)totalBytes];
            using (var memory = new MemoryStream(buffer, writable: true))
            {
                await ReadSectorsToStreamAsync(lun, startSector, numSectors, sectorSize, memory, cancellationToken)
                    .ConfigureAwait(false);
            }
            return buffer;
        }

        /// <summary>
        /// Reads <paramref name="numSectors"/> sectors from the device and writes them to
        /// <paramref name="destination"/> in bounded chunks, so large partitions never need a
        /// single contiguous buffer.
        /// </summary>
        public async Task ReadSectorsToStreamAsync(int lun, ulong startSector, ulong numSectors, int sectorSize,
            Stream destination, CancellationToken cancellationToken = default)
        {
            EnsureFirehose();
            ArgumentNullException.ThrowIfNull(destination);
            if (numSectors == 0)
                throw new EdlTransportException("读取扇区数必须大于零");
            if (sectorSize <= 0)
                throw new EdlTransportException("扇区大小必须大于零");

            var xml = FirehoseProtocol.BuildRead(sectorSize, lun, startSector, numSectors, "read.bin");
            await SendXmlAsync(xml, cancellationToken).ConfigureAwait(false);

            ulong remaining = FirehoseProtocol.BytesForSectors(numSectors, sectorSize);
            var chunk = new byte[(int)Math.Min(remaining, DefaultMaxPayloadBytes)];
            var zeroReads = 0;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var want = (int)Math.Min(remaining, (ulong)chunk.Length);
                var filled = 0;
                while (filled < want)
                {
                    var got = TakeRx(chunk, filled, want - filled);
                    if (got == 0)
                    {
                        var temp = new byte[want - filled];
                        try
                        {
                            got = _transport.BulkRead(_bulkInEndpoint, temp, temp.Length, _timeoutMs);
                        }
                        catch (EdlTransportException ex) when (IsTransportTimeout(ex))
                        {
                            throw new EdlTransportException($"读取设备镜像数据超时（{_timeoutMs} ms）", ex);
                        }
                        if (got > temp.Length)
                            throw new EdlTransportException("读取设备镜像数据异常，已中止");
                        if (got > 0)
                            temp.AsSpan(0, got).CopyTo(chunk.AsSpan(filled));
                    }
                    if (got == 0)
                    {
                        // A zero-length packet can separate the ACK from bulk data.
                        if (++zeroReads > FirehoseZeroReadTolerance)
                            throw new EdlTransportException("读取设备镜像数据不完整，已中止");
                        continue;
                    }
                    if (got < 0)
                        throw new EdlTransportException("读取设备镜像数据异常，已中止");
                    zeroReads = 0;
                    filled += got;
                }
                destination.Write(chunk, 0, filled);
                remaining -= (ulong)filled;
            }

            await ReadTrailingResponseAsync(_readCompletionTimeoutMs, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Writes <paramref name="image"/> to the given sector range. Alignment is checked by the caller.</summary>
        public Task WriteSectorsAsync(int lun, ulong startSector, byte[] image, int sectorSize,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(image);
            return WriteSectorsCoreAsync(lun, startSector, new MemoryStream(image, writable: false), image.Length,
                sectorSize, cancellationToken);
        }

        /// <summary>
        /// Writes <paramref name="length"/> bytes from <paramref name="source"/> to the given
        /// sector range. The stream is consumed sequentially and sent in bounded chunks, so
        /// images larger than 2 GB never need a single contiguous buffer.
        /// </summary>
        public Task WriteSectorsFromStreamAsync(int lun, ulong startSector, Stream source, long length, int sectorSize,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(source);
            return WriteSectorsCoreAsync(lun, startSector, source, length, sectorSize, cancellationToken);
        }

        private async Task WriteSectorsCoreAsync(int lun, ulong startSector, Stream source, long length, int sectorSize,
            CancellationToken cancellationToken)
        {
            EnsureFirehose();
            cancellationToken.ThrowIfCancellationRequested();
            if (length <= 0)
                throw new EdlTransportException("写入镜像为空");
            if (sectorSize <= 0)
                throw new EdlTransportException("扇区大小必须大于零");
            if (length % sectorSize != 0)
                throw new EdlTransportException($"镜像未按 {sectorSize} 字节扇区对齐");

            var numSectors = FirehoseProtocol.SectorsForBytes((ulong)length, sectorSize);
            var xml = FirehoseProtocol.BuildProgram(sectorSize, "image.bin", lun, "write", startSector, numSectors);
            await SendXmlAsync(xml, cancellationToken).ConfigureAwait(false);

            const int chunkSize = 65536;
            var buffer = new byte[chunkSize];
            long sent = 0;
            while (sent < length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var want = (int)Math.Min(chunkSize, length - sent);
                var filled = 0;
                while (filled < want)
                {
                    var got = await source.ReadAsync(buffer.AsMemory(filled, want - filled), cancellationToken)
                        .ConfigureAwait(false);
                    if (got == 0)
                        throw new EdlTransportException($"读取本地镜像数据不足：已读取 {sent + filled}/{length} 字节");
                    filled += got;
                }
                WriteFirehoseChunk(buffer.AsSpan(0, filled));
                sent += filled;
            }

            await ReadTrailingResponseAsync(_programCompletionTimeoutMs, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends the <c>&lt;sig&gt;</c> auth command, writes the raw signed blob, then reads the
        /// trailing ACK. The blob is sent as a bulk payload after the command is ACKed, matching
        /// the oplus two-stage signature handshake. Device acceptance depends on the returned ACK.
        /// </summary>
        public async Task<FirehoseProtocol.Response> SendSignedBlobAsync(string sigXml, byte[] blob,
            CancellationToken cancellationToken = default)
        {
            EnsureFirehose();
            ArgumentNullException.ThrowIfNull(blob);
            if (blob.Length == 0)
                throw new EdlTransportException("签名 Blob 为空");

            await SendXmlAsync(sigXml, cancellationToken).ConfigureAwait(false);

            const int chunkSize = 65536;
            for (var offset = 0; offset < blob.Length; offset += chunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(chunkSize, blob.Length - offset);
                WriteFirehoseChunk(blob.AsSpan(offset, length));
                await Task.Yield();
            }

            var trailing = await ReadTrailingResponseAsync(_programCompletionTimeoutMs, cancellationToken)
                .ConfigureAwait(false);
            return trailing ?? new FirehoseProtocol.Response("ACK", Array.Empty<string>());
        }

        /// <summary>Erases the given sector range on one LUN.</summary>
        public async Task EraseSectorsAsync(int lun, string label, ulong startSector, ulong numSectors, int sectorSize,
            CancellationToken cancellationToken = default)
        {
            EnsureFirehose();
            var xml = FirehoseProtocol.BuildErase(sectorSize, label, lun, startSector, numSectors);
            await SendXmlAsync(xml, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Sends a raw Firehose XML document and verifies the ACK response.</summary>
        public async Task<FirehoseProtocol.Response> SendXmlAsync(string xml, CancellationToken cancellationToken = default)
        {
            EnsureFirehose();
            cancellationToken.ThrowIfCancellationRequested();
            WriteXml(xml);

            var response = await ReadFirehoseResponseAsync(_timeoutMs, allowMissingOnTimeout: false, cancellationToken)
                .ConfigureAwait(false);
            if (response == null)
                throw new EdlTransportException($"等待 Firehose 应答超时（{_timeoutMs} ms）");
            if (!response.IsAck)
            {
                var valueText = string.IsNullOrEmpty(response.Value) ? "无效应答" : response.Value;
                var detail = response.Logs.Count > 0 ? "：" + string.Join("；", response.Logs) : string.Empty;
                throw new EdlTransportException($"Firehose 命令被设备拒绝（{valueText}）{detail}");
            }
            return response;
        }

        /// <summary>
        /// Waits for the response that follows a raw data transfer. A missing response is
        /// tolerated only when the device stayed silent for the whole wait; non-ACK responses
        /// and partial/broken payloads are reported as errors.
        /// </summary>
        private async Task<FirehoseProtocol.Response?> ReadTrailingResponseAsync(int timeoutMs,
            CancellationToken cancellationToken)
        {
            var trailing = await ReadFirehoseResponseAsync(timeoutMs, allowMissingOnTimeout: true, cancellationToken)
                .ConfigureAwait(false);
            if (trailing == null || trailing.IsAck)
                return trailing;

            var valueText = string.IsNullOrEmpty(trailing.Value) ? "无效应答" : trailing.Value;
            var detail = trailing.Logs.Count > 0 ? "：" + string.Join("；", trailing.Logs) : string.Empty;
            throw new EdlTransportException($"设备在数据传输完成后返回 {valueText}{detail}");
        }

        /// <summary>
        /// Reads one complete Firehose XML response document. Bytes are accumulated across
        /// bulk transfers until the document is complete (either a full
        /// <c>&lt;data&gt;...&lt;/data&gt;</c> document or an unwrapped <c>&lt;response&gt;</c>
        /// element, with any preceding <c>&lt;log&gt;</c> lines collected alongside). Bytes that
        /// follow the document in the same transfer stay buffered for the next raw read.
        /// Returns null only when <paramref name="allowMissingOnTimeout"/> is set and nothing
        /// at all arrived before the deadline.
        /// </summary>
        private async Task<FirehoseProtocol.Response?> ReadFirehoseResponseAsync(int timeoutMs,
            bool allowMissingOnTimeout, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int effectiveTimeout = timeoutMs <= 0 ? _timeoutMs : timeoutMs;
            long deadline = Environment.TickCount64 + effectiveTimeout;
            var accumulated = new List<byte>(256);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RxAvailable > 0)
                {
                    int available = RxAvailable;
                    byte[] part = new byte[available];
                    Buffer.BlockCopy(_rx, _rxStart, part, 0, available);
                    _rxStart = 0;
                    _rxEnd = 0;
                    _rx = Array.Empty<byte>();
                    accumulated.AddRange(part);
                }

                if (TryLocateFirehoseDocument(accumulated, out int documentEnd))
                {
                    byte[] fragment = new byte[documentEnd];
                    accumulated.CopyTo(0, fragment, 0, documentEnd);
                    int leftoverCount = accumulated.Count - documentEnd;
                    if (leftoverCount > 0)
                    {
                        byte[] leftover = new byte[leftoverCount];
                        accumulated.CopyTo(documentEnd, leftover, 0, leftoverCount);
                        SetRx(leftover, 0, leftoverCount);
                    }
                    return FirehoseProtocol.ParseResponse(NormalizeFirehoseResponse(fragment));
                }

                if (accumulated.Count > FirehoseMaxResponseBytes)
                    throw new EdlTransportException($"Firehose 应答长度超出上限（{FirehoseMaxResponseBytes} 字节）");

                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    if (allowMissingOnTimeout && accumulated.Count == 0)
                        return null;
                    throw new EdlTransportException(accumulated.Count == 0
                        ? $"等待 Firehose 应答超时（{effectiveTimeout} ms）"
                        : $"Firehose 应答不完整，等待超时（{effectiveTimeout} ms）");
                }

                var chunk = new byte[FirehoseReadChunkSize];
                int received;
                try
                {
                    received = _transport.BulkRead(_bulkInEndpoint, chunk, chunk.Length,
                        checked((int)Math.Min(remaining, int.MaxValue)));
                }
                catch (EdlTransportException ex) when (IsTransportTimeout(ex))
                {
                    if (allowMissingOnTimeout && accumulated.Count == 0)
                        return null;
                    throw new EdlTransportException(accumulated.Count == 0
                        ? $"等待 Firehose 应答超时（{effectiveTimeout} ms）"
                        : $"Firehose 应答不完整，等待超时（{effectiveTimeout} ms）", ex);
                }

                if (received < 0)
                    throw new EdlTransportException("读取 Firehose 应答失败");
                if (received > chunk.Length)
                    throw new EdlTransportException($"读取 Firehose 应答返回值异常：{received} 字节");
                if (received == 0)
                {
                    await Task.Delay(FirehoseRetryDelayMs, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                SetRx(chunk, 0, received);
            }
        }

        /// <summary>
        /// Locates the end of one complete Firehose response document in the accumulated
        /// stream. Both a wrapped <c>&lt;data&gt;...&lt;/data&gt;</c> document and an unwrapped
        /// <c>&lt;response .../&gt;</c> (optionally preceded by <c>&lt;log&gt;</c> elements) are
        /// recognized.
        /// </summary>
        private static bool TryLocateFirehoseDocument(List<byte> data, out int end)
        {
            end = 0;
            if (data.Count < 8)
                return false;

            string text = Encoding.Latin1.GetString(CollectionsMarshal.AsSpan(data));
            int firstTag = text.IndexOf('<');
            if (firstTag < 0)
                return false;

            int scanStart = firstTag;
            if (text.AsSpan(firstTag).StartsWith("<?xml".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                int declarationEnd = text.IndexOf("?>", firstTag, StringComparison.Ordinal);
                if (declarationEnd < 0)
                    return false;
                scanStart = declarationEnd + 2;
            }

            int dataStart = text.IndexOf("<data", scanStart, StringComparison.OrdinalIgnoreCase);
            int responseStart = text.IndexOf("<response", scanStart, StringComparison.OrdinalIgnoreCase);
            if (dataStart >= 0 && (responseStart < 0 || dataStart < responseStart))
            {
                int dataClose = text.IndexOf("</data>", dataStart, StringComparison.OrdinalIgnoreCase);
                if (dataClose < 0)
                    return false;
                end = dataClose + "</data>".Length;
                return true;
            }

            if (responseStart < 0)
                return false;
            int tagClose = text.IndexOf('>', responseStart);
            if (tagClose < 0)
                return false;
            if (tagClose > responseStart && text[tagClose - 1] == '/')
            {
                end = tagClose + 1;
                return true;
            }
            int responseClose = text.IndexOf("</response>", tagClose, StringComparison.OrdinalIgnoreCase);
            if (responseClose < 0)
                return false;
            end = responseClose + "</response>".Length;
            return true;
        }

        /// <summary>
        /// Wraps unwrapped response fragments (logs and response elements without a
        /// <c>&lt;data&gt;</c> root) into a single-root document so the XML parser accepts them.
        /// </summary>
        private static byte[] NormalizeFirehoseResponse(byte[] fragment)
        {
            string text = Encoding.UTF8.GetString(fragment).Trim('\uFEFF', ' ', '\t', '\r', '\n');
            if (text.Length == 0)
                return fragment;

            string declaration = string.Empty;
            string body = text;
            if (body.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            {
                int declarationEnd = body.IndexOf("?>", StringComparison.Ordinal);
                if (declarationEnd >= 0)
                {
                    declaration = body[..(declarationEnd + 2)];
                    body = body[(declarationEnd + 2)..].TrimStart();
                }
            }

            if (body.StartsWith("<data", StringComparison.OrdinalIgnoreCase) &&
                body.EndsWith("</data>", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.UTF8.GetBytes(declaration + body);
            }
            return Encoding.UTF8.GetBytes(declaration + "<data>" + body + "</data>");
        }

        private static bool IsTransportTimeout(EdlTransportException ex) =>
            ex.Message.Contains("错误码 -7", StringComparison.Ordinal) ||
            ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("超时", StringComparison.Ordinal);

        private void SetRx(byte[] data, int start, int count)
        {
            _rx = data;
            _rxStart = start;
            _rxEnd = start + count;
        }

        private void ClearRx()
        {
            _rx = Array.Empty<byte>();
            _rxStart = 0;
            _rxEnd = 0;
        }

        private int TakeRx(byte[] destination, int destinationOffset, int count)
        {
            int available = _rxEnd - _rxStart;
            if (available <= 0 || count <= 0)
                return 0;
            int take = Math.Min(count, available);
            Buffer.BlockCopy(_rx, _rxStart, destination, destinationOffset, take);
            _rxStart += take;
            if (_rxStart >= _rxEnd)
                ClearRx();
            return take;
        }

        private void EnsureFirehose()
        {
            if (!_firehoseEntered)
                throw new EdlTransportException("Firehose 会话尚未建立，请先发送编程器镜像");
        }

        private void WritePacket(byte[] packet) => WriteAll(packet, "Sahara 数据包");

        private void WriteXml(string xml) => WriteAll(Encoding.UTF8.GetBytes(xml), "Firehose 命令");

        /// <summary>Writes the whole payload, retrying partial bulk writes until all bytes are sent.</summary>
        private void WriteAll(byte[] data, string label)
        {
            int sent = 0;
            while (sent < data.Length)
            {
                int remaining = data.Length - sent;
                byte[] chunk = sent == 0 ? data : data.AsSpan(sent, remaining).ToArray();
                int written = _transport.BulkWrite(_bulkOutEndpoint, chunk, remaining, _timeoutMs);
                if (written <= 0)
                    throw new EdlTransportException($"{label}写入失败：已写入 {sent}/{data.Length} 字节");
                if (written > remaining)
                {
                    throw new EdlTransportException(
                        $"{label}写入返回值异常：返回 {written} 字节，待写入 {remaining} 字节");
                }
                sent += written;
            }
        }

        /// <summary>
        /// Writes one Firehose payload chunk and, when the ZLP-aware host is enabled and the
        /// chunk ends on a bulk max-packet-size boundary, follows it with a zero-length packet.
        /// The ZLP boundary rule is defined in <see cref="FirehoseTiming"/>; timing itself is
        /// not calibrated on hardware.
        /// </summary>
        private void WriteFirehoseChunk(ReadOnlySpan<byte> chunk)
        {
            var array = chunk.ToArray();
            WriteAll(array, "Firehose 数据");
            if (_zlpAwareHost && FirehoseTiming.RequiresZeroLengthPacket(array.Length, _bulkMaxPacketSize))
            {
                var empty = Array.Empty<byte>();
                int written = _transport.BulkWrite(_bulkOutEndpoint, empty, 0,
                    FirehoseTiming.ZeroLengthPacketTimeoutMs(_timeoutMs));
                if (written < 0)
                    throw new EdlTransportException("Firehose 零长度包写入失败");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _transport.Dispose();
        }

        private sealed record ProgrammerImageData(uint ImageId, string Name, byte[] Data);
    }
}
