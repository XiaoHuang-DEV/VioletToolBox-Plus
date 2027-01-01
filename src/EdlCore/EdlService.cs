using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Payload_Dumper_C_.Core;
using VioletToolBox.Core;
using VioletToolBox.Core.Firehose;
using VioletToolBox.Core.Platform;
using VioletToolBox.Edl;

namespace OplusEdlTool.Services
{
    public class EdlService
    {
        private readonly System.Action<string>? onLine;
        private readonly System.Action<int>? onPercent;
        public string StorageType { get; set; } = "ufs";
        private string? ToolsDirCache;
        private string? WorkDirCache;

        // The bridge creates a fresh EdlService per request, while a native Firehose session
        // must survive across those requests until an explicit reset, failure, or app exit.
        private static readonly object NativeTransportGate = new();
        private static EdlTransport? _sharedNativeTransport;
        private static Action<string>? _sharedNativeLog;

        public EdlService(System.Action<string>? onLine = null, System.Action<int>? onPercent = null)
        {
            this.onLine = onLine;
            this.onPercent = onPercent;
        }

        /// <summary>
        /// Non-Windows hosts cannot run the proprietary fh_loader.exe / QSaharaServer.exe
        /// PE tools, so they use the built-in libusb Sahara/Firehose transport. Windows keeps
        /// the legacy tool path unchanged.
        /// </summary>
        private static bool UseNativeTransport => PlatformInfo.UseNativeEdlTransport;

        /// <summary>Test hook replacing the libusb transport factory for native-session tests.</summary>
        internal static Func<EdlTransport>? NativeTransportFactory { get; set; }

        private EdlTransport NativeTransport()
        {
            lock (NativeTransportGate)
            {
                _sharedNativeLog = onLine;
                if (_sharedNativeTransport != null)
                    return _sharedNativeTransport;
                var factory = NativeTransportFactory;
                _sharedNativeTransport = factory != null
                    ? factory()
                    : EdlTransport.CreateDefault(line => _sharedNativeLog?.Invoke(line));
                return _sharedNativeTransport;
            }
        }

        /// <summary>Closes the shared native Firehose transport and clears its session state.</summary>
        public static void ResetNativeTransport()
        {
            EdlTransport? old;
            lock (NativeTransportGate)
            {
                old = _sharedNativeTransport;
                _sharedNativeTransport = null;
            }
            if (old is null) return;
            try { old.Dispose(); } catch { }
        }

        private async Task<bool> RunNativeAsync(Func<Task> action)
        {
            try
            {
                await action();
                return true;
            }
            catch (EdlTransportException ex)
            {
                onLine?.Invoke(ex.Message);
                return false;
            }
        }

        public void ReportProgress(int percent)
        {
            onPercent?.Invoke(Math.Clamp(percent, 0, 100));
        }
        private string FindToolsDir()
        {
            if (ToolsDirCache != null) return ToolsDirCache;
            // fh_loader.exe and QSaharaServer.exe are proprietary and no longer shipped:
            // locate the Tools folder first, then name exactly what the user has to add.
            string? incomplete = null;
            var dir = AppContext.BaseDirectory;
            for (int i = 0; i < 6; i++)
            {
                var candidate = Path.Combine(dir, "Tools");
                var full = Path.GetFullPath(candidate);
                if (Directory.Exists(full))
                {
                    var missing = ProprietaryTools.Missing(full, ProprietaryTools.Edl);
                    if (missing.Length == 0)
                    {
                        ToolsDirCache = full;
                        return full;
                    }
                    incomplete = ProprietaryTools.EdlMissingMessage();
                }
                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            throw new DirectoryNotFoundException(incomplete
                ?? ProprietaryTools.EdlMissingMessage());
        }
        private string GetWorkDir()
        {
            if (WorkDirCache != null) return WorkDirCache;
            var workDir = WorkspacePaths.Combine("Edl");
            WorkDirCache = workDir;
            return workDir;
        }

        private string BuildDevicePath(string com) => "\\\\.\\" + com;
        
        public async Task<bool> SendProgrammerAsync(string port, string devprgPath, CancellationToken cancellationToken = default)
        {
            // Multi-image Sahara manifest (sahara_config.xml) maps each image_id to a
            // local file; a raw programmer image keeps the legacy single-file branch.
            if (SaharaProgrammerManifest.IsManifest(devprgPath))
            {
                var images = SaharaProgrammerManifest.Load(devprgPath);
                return await SendProgrammerManifestAsync(port, images, cancellationToken);
            }
            return await SendProgrammerSingleAsync(port, devprgPath, cancellationToken);
        }

        private async Task<bool> SendProgrammerSingleAsync(string port, string devprgPath, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                ResetNativeTransport();
                return await RunNativeAsync(() => NativeTransport().EnterFirehoseAsync(devprgPath, cancellationToken));
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var args = $"-p \"{device}\" -s 13:\"{devprgPath}\"";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "QSaharaServer.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            return res.Item1 == 0;
        }

        /// <summary>
        /// Sends a Sahara programmer set described by a manifest: QSaharaServer receives
        /// one -s image_id:"path" pair per manifest image instead of the fixed image_id 13.
        /// </summary>
        public async Task<bool> SendProgrammerManifestAsync(string port, IReadOnlyList<SaharaProgrammerImage> images, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                var nativeImages = images
                    .Select(image => new ProgrammerImage((uint)image.ImageId, image.FilePath))
                    .ToList();
                ResetNativeTransport();
                return await RunNativeAsync(() => NativeTransport().EnterFirehoseAsync(nativeImages, cancellationToken));
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var args = $"-p \"{device}\" {SaharaProgrammerManifest.BuildArguments(images)}";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "QSaharaServer.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            return res.Item1 == 0;
        }
        public async Task<bool> SendDigestsAsync(string port, string digestPath, CancellationToken cancellationToken = default)
        {
            return await SendSignedDigestTableAsync(port, digestPath, cancellationToken);
        }

        /// <summary>
        /// OPLUS Firehose uses a second signed digest table after the digest/verify step.
        /// The signature file is sent through the same fh_loader option; keeping the calls
        /// separate preserves the required digest, verify, signature, and sha256init order.
        /// </summary>
        public async Task<bool> SendSignatureAsync(string port, string signaturePath, CancellationToken cancellationToken = default)
        {
            return await SendSignedDigestTableAsync(port, signaturePath, cancellationToken);
        }

        /// <summary>
        /// Offline inspection of the digest table and signature blob. Device-dependent stages
        /// are reported separately; this call never contacts the device.
        /// </summary>
        public SignatureChainReport InspectSignatureChain(string? digestTablePath, string? signaturePath) =>
            OplusSignatureChain.Inspect(digestTablePath, signaturePath);

        private async Task<bool> SendSignedDigestTableAsync(string port, string tablePath, CancellationToken cancellationToken)
        {
            if (UseNativeTransport)
            {
                if (!File.Exists(tablePath))
                {
                    onLine?.Invoke($"摘要或签名文件不存在：{Path.GetFileName(tablePath)}");
                    return false;
                }

                var blob = await File.ReadAllBytesAsync(tablePath, cancellationToken);
                if (blob.Length == 0)
                {
                    onLine?.Invoke($"摘要或签名文件为空：{Path.GetFileName(tablePath)}");
                    return false;
                }

                var sigXml = FirehoseProtocol.BuildSigCommand("sig", blob.Length, verbose: true);
                return await RunNativeAsync(() =>
                    NativeTransport().SendSignedBlobAsync(sigXml, blob, cancellationToken));
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var args = $"--port=\"{device}\" --signeddigests=\"{tablePath}\" --testvipimpact --noprompt --skip_configure --mainoutputdir=\"{workDir}\"";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            return res.Item1 == 0;
        }
        public async Task<bool> SendVerifyAsync(string port, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                return await RunNativeAsync(() =>
                    NativeTransport().SendXmlAsync(FirehoseProtocol.BuildVerifyPing(), cancellationToken));
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var xml = Path.Combine(workDir, "cmd.xml");
            await File.WriteAllTextAsync(xml, "<?xml version=\"1.0\"?><data><verify value=\"ping\" EnableVip=\"1\"/></data>");
            var device = BuildDevicePath(port);
            var args = $"--port=\"{device}\" --sendxml=\"{xml}\" --noprompt --skip_configure --mainoutputdir=\"{workDir}\"";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            return res.Item1 == 0;
        }
        public async Task<bool> SendSha256InitAsync(string port, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                return await RunNativeAsync(() =>
                    NativeTransport().SendXmlAsync(FirehoseProtocol.BuildSha256Init(), cancellationToken));
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var xml = Path.Combine(workDir, "cmd.xml");
            await File.WriteAllTextAsync(xml, "<?xml version=\"1.0\"?><data><sha256init Verbose=\"1\"/></data>");
            var device = BuildDevicePath(port);
            var args = $"--port=\"{device}\" --sendxml=\"{xml}\" --noprompt --skip_configure --mainoutputdir=\"{workDir}\"";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            return res.Item1 == 0;
        }
        public async Task<bool> ConfigureAsync(string port, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                return await RunNativeAsync(() => NativeTransport().ConfigureAsync(StorageType, cancellationToken));
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var xml = Path.Combine(workDir, "cmd.xml");
            var content = "<?xml version=\"1.0\" ?><data><configure MemoryName=\"" + StorageType + "\" Verbose=\"0\" AlwaysValidate=\"0\" MaxDigestTableSizeInBytes=\"8192\" MaxPayloadSizeToTargetInBytes=\"1048576\" ZlpAwareHost=\"1\" SkipStorageInit=\"0\" /></data>";
            await File.WriteAllTextAsync(xml, content, cancellationToken);
            var device = BuildDevicePath(port);
            var args = $"--port=\"{device}\" --memoryname={StorageType} --configure=\"{xml}\" --search_path=\"{workDir}\" --mainoutputdir=\"{workDir}\" --noprompt";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            return res.Item1 == 0;
        }
        public async Task<(string rwmode, string gptmainMode)> TestRwModeAsync(string port, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                // The native transport has no legacy special_rw_mode probe; the mode string is
                // only consumed by the Windows tool path.
                return ("", "");
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var xml = Path.Combine(workDir, "cmd.xml");
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            var device = BuildDevicePath(port);
            var fhLoader = Path.Combine(tools, "fh_loader.exe");
            var content = $"<?xml version=\"1.0\" ?><data><program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" filename=\"tmp.bin\" physical_partition_number=\"0\" label=\"5-35\" start_sector=\"5\" num_partition_sectors=\"31\"/></data>";
            await File.WriteAllTextAsync(xml, content, cancellationToken);
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --convertprogram2read --mainoutputdir=\"{workDir}\" --skip_configure --showpercentagecomplete --special_rw_mode=oplus_gptbackup --noprompt";
            var res = await ProcessRunner.RunAsync(fhLoader, args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            if (res.Item1 == 0)
            {
                return ("oplus_gptbackup", "");
            }
            content = $"<?xml version=\"1.0\" ?><data><program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" filename=\"tmp.bin\" physical_partition_number=\"0\" label=\"33-35\" start_sector=\"33\" num_partition_sectors=\"3\"/></data>";
            await File.WriteAllTextAsync(xml, content, cancellationToken);
            args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --convertprogram2read --mainoutputdir=\"{workDir}\" --skip_configure --showpercentagecomplete --special_rw_mode=oplus_gptmain --noprompt";
            res = await ProcessRunner.RunAsync(fhLoader, args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            if (res.Item1 == 0)
            {
                return ("oplus_gptmain", "1");
            }

            return ("oplus_gptmain", "2");
        }

        private async Task<string?> ReadSectorsAsync(string port, int lun, ulong startSector, ulong numSectors, int sectorSize, string fileName, string rwmode, string? outputDirectory = null, CancellationToken cancellationToken = default)
        {
            if (numSectors == 0)
                throw new InvalidOperationException("Read sector count must be greater than zero");

            if (UseNativeTransport)
            {
                var nativeRoot = string.IsNullOrWhiteSpace(outputDirectory) ? GetWorkDir() : Path.GetFullPath(outputDirectory);
                Directory.CreateDirectory(nativeRoot);
                var nativeOut = Path.Combine(nativeRoot, fileName);
                var partPath = nativeOut + ".part";
                try
                {
                    await using (var stream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    {
                        await NativeTransport().ReadSectorsToStreamAsync(lun, startSector, numSectors, sectorSize, stream, cancellationToken);
                    }
                    File.Move(partPath, nativeOut, overwrite: true);
                    return nativeOut;
                }
                catch (EdlTransportException ex)
                {
                    onLine?.Invoke(ex.Message);
                    try { File.Delete(partPath); } catch { }
                    return null;
                }
                catch
                {
                    try { File.Delete(partPath); } catch { }
                    throw;
                }
            }

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var outputRoot = string.IsNullOrWhiteSpace(outputDirectory)
                ? workDir
                : Path.GetFullPath(outputDirectory);
            Directory.CreateDirectory(outputRoot);

            var xml = Path.Combine(workDir, "cmd.xml");
            var escapedFileName = System.Security.SecurityElement.Escape(fileName) ?? "";
            var content = "<?xml version=\"1.0\" ?><data><program SECTOR_SIZE_IN_BYTES=\"" + sectorSize +
                          "\" filename=\"" + escapedFileName + "\" physical_partition_number=\"" + lun +
                          "\" label=\"read\" start_sector=\"" + startSector + "\" num_partition_sectors=\"" + numSectors + "\"/></data>";
            await File.WriteAllTextAsync(xml, content, cancellationToken);
            var device = BuildDevicePath(port);
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --convertprogram2read --mainoutputdir=\"{outputRoot}\" --skip_configure --showpercentagecomplete --special_rw_mode={rwmode} --noprompt";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            if (res.Item1 != 0) return null;
            var outPath = Path.Combine(outputRoot, fileName);
            return File.Exists(outPath) ? outPath : null;
        }
        private static string GuidToString(byte[] b)
        {
            var a = BitConverter.ToInt32(b, 0);
            var c = BitConverter.ToInt16(b, 4);
            var d = BitConverter.ToInt16(b, 6);
            return new Guid(a, c, d, b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]).ToString();
        }
        public async Task<List<PartitionEntry>?> ReadPartitionTableAsync(string port, string rwmode, CancellationToken cancellationToken = default)
        {
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            var list = new List<PartitionEntry>();
            int maxLun = StorageType == "ufs" ? 12 : 0;
            for (int lun = 0; lun <= maxLun; lun++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var hdrPath = await ReadSectorsAsync(port, lun, 1, 1UL, sectorSize, $"gpt_hdr_lun{lun}.bin", rwmode, cancellationToken: cancellationToken);
                if (hdrPath == null) continue;
                var hdr = await File.ReadAllBytesAsync(hdrPath, cancellationToken);
                if (hdr.Length < sectorSize) continue;
                if (System.Text.Encoding.ASCII.GetString(hdr, 0, 8) != "EFI PART") continue;
                var headerSize = BitConverter.ToUInt32(hdr, 12);
                if (headerSize < 92 || headerSize > (uint)sectorSize)
                    throw new InvalidOperationException($"LUN{lun} GPT 头长度异常：{headerSize}");
                var headerCrc = BitConverter.ToUInt32(hdr, 16);
                var headerCopy = hdr.AsSpan(0, (int)headerSize).ToArray();
                headerCopy[16] = 0; headerCopy[17] = 0; headerCopy[18] = 0; headerCopy[19] = 0;
                if (Crc32.Compute(headerCopy) != headerCrc)
                    throw new InvalidOperationException($"LUN{lun} GPT 头 CRC32 校验失败，拒绝采信分区表");
                var peLba = BitConverter.ToUInt64(hdr, 72);
                var peCount = BitConverter.ToUInt32(hdr, 80);
                var peSize = BitConverter.ToUInt32(hdr, 84);
                var entryCrc = BitConverter.ToUInt32(hdr, 88);
                if (peCount == 0 || peCount > 4096 || peSize < 128 || peSize > 4096 || peSize % 8 != 0)
                    continue;
                var bytesToRead = (ulong)peCount * (ulong)peSize;
                const ulong MaxEntryBytes = 64UL * 1024 * 1024;
                if (bytesToRead > MaxEntryBytes)
                    continue;
                var sectors = (bytesToRead + (ulong)sectorSize - 1) / (ulong)sectorSize;
                if (sectors == 0 || sectors > MaxEntryBytes / (ulong)sectorSize)
                    continue;
                var entPath = await ReadSectorsAsync(port, lun, peLba, sectors, sectorSize, $"gpt_ent_lun{lun}.bin", rwmode, cancellationToken: cancellationToken);
                if (entPath == null) continue;
                var ent = await File.ReadAllBytesAsync(entPath, cancellationToken);
                if ((ulong)ent.Length > MaxEntryBytes) continue;
                if ((ulong)ent.Length < bytesToRead)
                    throw new InvalidOperationException($"LUN{lun} GPT 条目区读取不完整，拒绝采信分区表");
                if (Crc32.Compute(ent.AsSpan(0, (int)bytesToRead).ToArray()) != entryCrc)
                    throw new InvalidOperationException($"LUN{lun} GPT 条目区 CRC32 校验失败，拒绝采信分区表");
                var peSizeInt = (int)peSize;
                for (int i = 0; i < peCount; i++)
                {
                    long off = (long)i * peSizeInt;
                    if (off + peSizeInt > ent.Length) break;
                    var typeGuidBytes = ent.AsSpan((int)off, 16).ToArray();
                    var firstLba = BitConverter.ToUInt64(ent, (int)off + 32);
                    var lastLba = BitConverter.ToUInt64(ent, (int)off + 40);
                    var nameBytes = ent.AsSpan((int)off + 56, 72).ToArray();
                    var name = System.Text.Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');
                    if (firstLba == 0 && lastLba == 0) continue;
                    var sectorCount = EdlBounds.TrySectorCount(firstLba, lastLba);
                    if (sectorCount is null ||
                        !EdlBounds.TrySectorBytes(sectorCount.Value, sectorSize, out var sizeBytes))
                        continue;
                    var item = new PartitionEntry
                    {
                        Name = string.IsNullOrWhiteSpace(name) ? ($"part{lun}_{i}") : name,
                        Lun = lun,
                        FirstLBA = firstLba,
                        LastLBA = lastLba,
                        SizeBytes = sizeBytes,
                        TypeGuid = GuidToString(typeGuidBytes)
                    };
                    list.Add(item);
                }
            }
            return list.Count > 0 ? list : null;
        }
        public async Task<string?> BackupPartitionAsync(
            string port, string rwmode, PartitionEntry part, string? outputDirectory = null,
            CancellationToken cancellationToken = default)
        {
            if (part.SizeBytes == 0 || part.LastLBA < part.FirstLBA)
                throw new InvalidOperationException($"Invalid partition range for backup: {part.Name}.");

            var sectorSize = StorageType == "emmc" ? 512 : 4096;

            // Cross-check the requested range against the GPT read back from the device before
            // reading: the backup channel must not honor caller-supplied LUN/LBA that do not
            // match a named device entry. A failed table read aborts instead of falling back to
            // the caller-supplied range.
            var deviceTable = await ReadPartitionTableAsync(port, rwmode, cancellationToken);
            if (deviceTable == null || deviceTable.Count == 0)
                throw new InvalidOperationException($"无法读取设备分区表，已拒绝备份分区 {part.Name}");

            var matches = deviceTable
                .Where(e => e.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 0)
                throw new InvalidOperationException($"分区 {part.Name} 不存在于设备 GPT，已拒绝备份");
            if (matches.Count > 1)
                throw new InvalidOperationException($"分区 {part.Name} 在设备 GPT 中匹配到多个条目，已拒绝备份");

            var actual = matches[0];
            if (actual.Lun != part.Lun ||
                actual.FirstLBA != part.FirstLBA ||
                actual.LastLBA != part.LastLBA ||
                actual.SizeBytes != part.SizeBytes)
            {
                throw new InvalidOperationException(
                    $"分区 {part.Name} 的 LUN/LBA/容量与设备 GPT 不一致" +
                    $"（请求 LUN{part.Lun} {part.FirstLBA}-{part.LastLBA}/{part.SizeBytes}B，" +
                    $"实际 LUN{actual.Lun} {actual.FirstLBA}-{actual.LastLBA}/{actual.SizeBytes}B），已拒绝备份");
            }

            var maxSizeBytes = EdlPartitionRules.MaxSizeBytes(part.FirstLBA, part.LastLBA, sectorSize, part.Name);
            if (part.SizeBytes > maxSizeBytes)
                throw new InvalidOperationException(
                    $"Partition {part.Name} size {part.SizeBytes} exceeds its LBA range ({maxSizeBytes} bytes); refusing to read past the partition.");
            var numSectors = EdlPartitionRules.SectorCount(part.SizeBytes, sectorSize);
            if (numSectors == 0)
                throw new InvalidOperationException($"Partition size is too small for backup: {part.Name}.");

            var rawName = string.IsNullOrWhiteSpace(part.Name) ? "partition" : part.Name;
            var safeName = new string(rawName.Select(ch =>
                Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
            var fileName = $"backup_lun{part.Lun}_{safeName}.bin";
            return await ReadSectorsAsync(port, part.Lun, part.FirstLBA, numSectors, sectorSize, fileName, rwmode,
                outputDirectory, cancellationToken);
        }

        /// <summary>
        /// Read the primary and backup GPT (header + entry array) for a LUN when no partition is named "gpt".
        /// The returned files are raw concatenations suitable for off-device inspection/restore.
        /// </summary>
        public async Task<List<string>> BackupGptTableAsync(
            string port, string rwmode, int lun, string outputDirectory, CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(outputDirectory);
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            var work = Path.Combine(outputDirectory, $"gpt_raw_lun{lun}");
            Directory.CreateDirectory(work);

            try
            {
                var headerPath = await ReadSectorsAsync(port, lun, 1, 1UL, sectorSize, $"gpt_header_lun{lun}.bin", rwmode, work, cancellationToken);
                if (headerPath == null) return new List<string>();
                var header = await File.ReadAllBytesAsync(headerPath);
                if (header.Length < sectorSize || System.Text.Encoding.ASCII.GetString(header, 0, 8) != "EFI PART")
                    return new List<string>();

                var peLba = BitConverter.ToUInt64(header, 72);
                var peCount = BitConverter.ToUInt32(header, 80);
                var peSize = BitConverter.ToUInt32(header, 84);
                var backupLba = BitConverter.ToUInt64(header, 32);
                if (peCount == 0 || peCount > 4096 || peSize < 128 || peSize > 4096 || peSize % 8 != 0)
                    throw new InvalidDataException($"LUN{lun} GPT entry array is invalid.");
                var entryBytes = (ulong)peCount * peSize;
                const ulong MaxEntryBytes = 64UL * 1024 * 1024;
                if (entryBytes > MaxEntryBytes)
                    throw new InvalidDataException($"LUN{lun} GPT entry array is too large ({entryBytes} bytes).");
                var entrySectors = (entryBytes + (ulong)sectorSize - 1) / (ulong)sectorSize;
                if (entrySectors == 0 || entrySectors > MaxEntryBytes / (ulong)sectorSize)
                    throw new InvalidDataException($"LUN{lun} GPT entry sector count is invalid.");

                var primaryEntriesPath = await ReadSectorsAsync(port, lun, peLba, entrySectors, sectorSize,
                    $"gpt_entries_lun{lun}.bin", rwmode, work, cancellationToken);
                if (primaryEntriesPath == null)
                    throw new InvalidOperationException($"LUN{lun} primary GPT entries read failed.");

                var primaryOut = Path.Combine(outputDirectory, $"gpt_lun{lun}.bin");
                await using (var output = File.Create(primaryOut))
                {
                    await output.WriteAsync(header);
                    await using (var entries = File.OpenRead(primaryEntriesPath))
                        await entries.CopyToAsync(output);
                }

                if (backupLba == 0 || backupLba <= entrySectors)
                    throw new InvalidDataException($"LUN{lun} backup GPT LBA is invalid ({backupLba}).");
                var backupHeaderPath = await ReadSectorsAsync(port, lun, backupLba, 1UL, sectorSize,
                    $"gpt_backup_header_lun{lun}.bin", rwmode, work, cancellationToken);
                if (backupHeaderPath == null)
                    throw new InvalidOperationException($"LUN{lun} backup GPT header read failed.");
                var backupHeader = await File.ReadAllBytesAsync(backupHeaderPath);
                if (backupHeader.Length < sectorSize || System.Text.Encoding.ASCII.GetString(backupHeader, 0, 8) != "EFI PART")
                    throw new InvalidDataException($"LUN{lun} backup GPT header is invalid.");

                var backupEntriesPath = await ReadSectorsAsync(port, lun, backupLba - entrySectors, entrySectors,
                    sectorSize, $"gpt_backup_entries_lun{lun}.bin", rwmode, work, cancellationToken);
                if (backupEntriesPath == null)
                    throw new InvalidOperationException($"LUN{lun} backup GPT entries read failed.");

                var backupOut = Path.Combine(outputDirectory, $"gpt_backup_lun{lun}.bin");
                await using (var output = File.Create(backupOut))
                {
                    await output.WriteAsync(backupHeader);
                    await using (var entries = File.OpenRead(backupEntriesPath))
                        await entries.CopyToAsync(output);
                }

                return new List<string> { primaryOut, backupOut };
            }
            finally
            {
                // Best-effort cleanup: a deletion failure must not replace the original exception.
                try { Directory.Delete(work, true); } catch { }
            }
        }

        public List<PartitionXmlInfo> ReadPartitionXmlInfo(string xmlPath) => ParseFullPartitionInfoFromXml(xmlPath);

        private List<PartitionXmlInfo> ParseFullPartitionInfoFromXml(string xmlPath)
        {
            var partitions = new List<PartitionXmlInfo>();
            var skipLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "PrimaryGPT", "BackupGPT"
            };

            try
            {
                if (!File.Exists(xmlPath))
                    throw new InvalidDataException($"rawprogram XML 不存在：{xmlPath}");
                var doc = System.Xml.Linq.XDocument.Load(xmlPath);
                var programs = doc.Descendants("program");
                foreach (var program in programs)
                {
                    var label = program.Attribute("label")?.Value ?? "";
                    var filename = program.Attribute("filename")?.Value ?? "";
                    var physicalPartitionNumber = int.TryParse(program.Attribute("physical_partition_number")?.Value, out var ppn) ? ppn : 0;
                    var startSector = ulong.TryParse(program.Attribute("start_sector")?.Value, out var ss) ? ss : 0;
                    var numPartitionSectors = ulong.TryParse(program.Attribute("num_partition_sectors")?.Value, out var nps) ? nps : 0;
                    var sectorSize = ulong.TryParse(program.Attribute("SECTOR_SIZE_IN_BYTES")?.Value, out var sz) ? sz : 0;

                    if (!skipLabels.Contains(label))
                    {
                        partitions.Add(new PartitionXmlInfo
                        {
                            label = label,
                            filename = filename,
                            physicalPartitionNumber = physicalPartitionNumber,
                            startSector = startSector,
                            numPartitionSectors = numPartitionSectors,
                            sectorSize = sectorSize
                        });
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"rawprogram XML 解析失败：{Path.GetFileName(xmlPath)}：{ex.Message}", ex);
            }
            return partitions;
        }

        public class PartitionXmlInfo
        {
            public string label { get; set; } = "";
            public string filename { get; set; } = "";
            public int physicalPartitionNumber { get; set; }
            public ulong startSector { get; set; }
            public ulong numPartitionSectors { get; set; }
            public ulong sectorSize { get; set; }
            public ulong EndSector => startSector + numPartitionSectors;
        }

        public async Task<bool> WritePatchXmlAsync(
            string port,
            string patchXmlPath,
            string rwmode,
            string? searchPath = null,
            CancellationToken cancellationToken = default)
        {
            if (!File.Exists(patchXmlPath))
            {
                onLine?.Invoke($"Patch file not found: {patchXmlPath}");
                return false;
            }

            if (UseNativeTransport)
            {
                var xml = await File.ReadAllTextAsync(patchXmlPath, cancellationToken);
                var programEntries = FirehoseProtocol.ParseProgramCommands(xml);
                var patchEntries = FirehosePatchCommand.Parse(xml);

                if (programEntries.Count == 0 && patchEntries.Count == 0)
                {
                    onLine?.Invoke("未在 XML 中找到可写入的 program 或 patch 条目");
                    return false;
                }

                var imageRoot = string.IsNullOrWhiteSpace(searchPath)
                    ? Path.GetDirectoryName(patchXmlPath) ?? GetWorkDir()
                    : Path.GetFullPath(searchPath);

                // rawprogram / raw_write documents carry <program> entries: validate every
                // entry before sending any write command so a bad late entry cannot leave
                // earlier partitions already modified on the device.
                var preparedPrograms = new List<(FirehoseProtocol.ProgramEntry Entry, string ImagePath, long Length)>(programEntries.Count);
                for (var index = 0; index < programEntries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = programEntries[index];
                    if (string.IsNullOrWhiteSpace(entry.FileName))
                    {
                        onLine?.Invoke($"写入条目 {index + 1} 缺少文件名，无法写入");
                        return false;
                    }
                    if (entry.NumSectors == 0)
                    {
                        onLine?.Invoke($"写入条目 {entry.FileName} 的扇区数为零，拒绝写入");
                        return false;
                    }
                    if (!string.IsNullOrWhiteSpace(entry.StartSectorExpression))
                    {
                        onLine?.Invoke($"写入条目 {entry.FileName} 的 start_sector 表达式未解析，拒绝写入：{entry.StartSectorExpression}");
                        return false;
                    }
                    if (!entry.HasStartSector)
                    {
                        onLine?.Invoke($"写入条目 {entry.FileName} 缺少 start_sector，拒绝写入");
                        return false;
                    }
                    if (!entry.HasValidSectorSize || entry.SectorSize <= 0)
                    {
                        onLine?.Invoke($"写入条目 {entry.FileName} 的扇区大小非法：{entry.SectorSize}");
                        return false;
                    }
                    if (entry.Sparse)
                    {
                        onLine?.Invoke($"写入条目 {entry.FileName} 标记为 sparse=\"true\"，当前不支持 sparse program 写入，拒绝写入");
                        return false;
                    }
                    if (entry.FileSectorOffset != 0)
                    {
                        onLine?.Invoke($"写入条目 {entry.FileName} 的 file_sector_offset 非零或非法，当前不支持，拒绝写入");
                        return false;
                    }
                    var imagePath = Path.Combine(imageRoot, entry.FileName);
                    if (!File.Exists(imagePath))
                    {
                        onLine?.Invoke($"镜像文件不存在：{entry.FileName}");
                        return false;
                    }
                    var imageInfo = new FileInfo(imagePath);
                    if (imageInfo.Length <= 0)
                    {
                        onLine?.Invoke($"镜像文件为空：{entry.FileName}");
                        return false;
                    }
                    if (imageInfo.Length % entry.SectorSize != 0)
                    {
                        onLine?.Invoke($"镜像未按 {entry.SectorSize} 字节扇区对齐：{entry.FileName}");
                        return false;
                    }
                    if (!EdlBounds.TrySectorBytes(entry.NumSectors, entry.SectorSize, out var rangeBytes))
                    {
                        onLine?.Invoke($"写入条目 {entry.FileName} 的扇区范围容量溢出，拒绝写入");
                        return false;
                    }
                    if ((ulong)imageInfo.Length > rangeBytes)
                    {
                        onLine?.Invoke($"镜像文件超过 program 声明的扇区范围：{entry.FileName}（{imageInfo.Length} > {rangeBytes}）");
                        return false;
                    }
                    preparedPrograms.Add((entry, imagePath, imageInfo.Length));
                }
                foreach (var prepared in preparedPrograms)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await using var stream = new FileStream(prepared.ImagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                    var ok = await RunNativeAsync(() => NativeTransport().WriteSectorsFromStreamAsync(
                        prepared.Entry.Lun, prepared.Entry.StartSector, stream, prepared.Length, prepared.Entry.SectorSize, cancellationToken));
                    if (!ok) return false;
                }

                // Real oplus patchN.xml documents carry <patch> entries: only DISK patches are
                // sent to the device as <data><patch .../></data> commands (qfil behavior);
                // local file patches (gpt_main0.bin, gpt_backup0.bin, ...) are skipped.
                if (patchEntries.Count > 0)
                {
                    var plan = FirehosePatchCommand.PlanDevicePatches(patchEntries);
                    foreach (var skipped in plan.SkippedLocalPatches)
                    {
                        var skippedName = string.IsNullOrWhiteSpace(skipped.FileName) ? "未提供文件名" : skipped.FileName;
                        var skippedWhat = string.IsNullOrWhiteSpace(skipped.What) ? "" : $"，说明：{skipped.What}";
                        onLine?.Invoke($"跳过本地文件补丁（不下发设备）：{skippedName}{skippedWhat}");
                    }
                    for (var index = 0; index < plan.DiskCommands.Count; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var patch = plan.DiskPatches[index];
                        var command = plan.DiskCommands[index];
                        var ok = await RunNativeAsync(() => NativeTransport().SendXmlAsync(command, cancellationToken));
                        if (!ok) return false;
                        onLine?.Invoke($"已下发设备补丁：sector {patch.StartSector}，偏移 {patch.ByteOffset}，长度 {patch.SizeInBytes}");
                    }
                    onLine?.Invoke($"补丁处理完成：下发 {plan.DiskCommands.Count} 条 DISK 补丁，跳过 {plan.SkippedLocalPatches.Count} 条本地文件补丁");
                }
                return true;
            }

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            

            var patchFileName = Path.GetFileName(patchXmlPath);
            onLine?.Invoke($"Writing patch: {patchFileName}...");
            var rwmodeArg = string.IsNullOrEmpty(rwmode) ? "" : $"--special_rw_mode={rwmode}";
            var searchArg = string.IsNullOrWhiteSpace(searchPath)
                ? ""
                : $"--search_path=\"{Path.GetFullPath(searchPath)}\"";
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{patchXmlPath}\" --mainoutputdir=\"{workDir}\" --skip_configure --showpercentagecomplete {rwmodeArg} {searchArg} --noprompt";
            
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);

            if (res.Item1 == 0)
            {
                onLine?.Invoke($"Patch {patchFileName} applied successfully");
                return true;
            }
            else
            {
                onLine?.Invoke($"Failed to apply patch {patchFileName}");
                return false;
            }
        }

        public sealed record PatchXmlResult(int Total, int Success, int Failed, int Missing);
        public sealed record PatchXmlPlan(int Total, int Missing, IReadOnlyList<string> PatchPaths);


        /// <summary>
        /// Preflights the patch set before any partition is written. A completely absent
        /// patch family is reported as "no patch needed"; a partially missing family is
        /// rejected instead of failing after the device was already flashed.
        /// </summary>
        public PatchXmlPlan InspectPatchXmls(IEnumerable<string> selectedRawProgramXmls, string imagesPath)
        {
            var numbers = CollectPatchNumbers(selectedRawProgramXmls);
            var paths = new List<string>(numbers.Count);
            var missing = 0;
            foreach (var number in numbers)
            {
                var path = Path.Combine(imagesPath, $"patch{number}.xml");
                paths.Add(path);
                if (!File.Exists(path)) missing++;
            }
            return new PatchXmlPlan(numbers.Count, missing, paths);
        }

        /// <summary>Reads labels from a patch XML. Patch entries without a label are ignored.</summary>
        public List<string> ReadPatchXmlLabels(string patchXmlPath)
        {
            var labels = new List<string>();
            try
            {
                var doc = System.Xml.Linq.XDocument.Load(patchXmlPath);
                foreach (var patch in doc.Descendants())
                {
                    if (patch.Name.LocalName != "patch") continue;
                    var label = patch.Attribute("label")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(label) && !labels.Contains(label, StringComparer.OrdinalIgnoreCase))
                        labels.Add(label);
                }
                return labels;
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"patch XML 解析失败：{Path.GetFileName(patchXmlPath)}：{ex.Message}");
            }
        }

        private static List<int> CollectPatchNumbers(IEnumerable<string> selectedRawProgramXmls)
        {
            var patchNumbers = new List<int>();
            foreach (var xmlPath in selectedRawProgramXmls)
            {
                var fileName = Path.GetFileName(xmlPath).ToLowerInvariant();
                if (!fileName.StartsWith("rawprogram") || !fileName.EndsWith(".xml")) continue;
                var numStr = fileName.Substring("rawprogram".Length, fileName.Length - "rawprogram".Length - ".xml".Length);
                if (int.TryParse(numStr, out int num) && !patchNumbers.Contains(num))
                    patchNumbers.Add(num);
            }
            patchNumbers.Sort();
            return patchNumbers;
        }

        public async Task<PatchXmlResult> WritePatchXmlsAsync(string port, IEnumerable<string> selectedRawProgramXmls, string imagesPath, string rwmode, CancellationToken cancellationToken = default)
        {
            int successCount = 0;
            int failedCount = 0;
            int missingCount = 0;
            var patchNumbers = CollectPatchNumbers(selectedRawProgramXmls);

            if (patchNumbers.Count == 0)
            {
                onLine?.Invoke("No patch files to apply");
                return new PatchXmlResult(0, 0, 0, 0);
            }

            onLine?.Invoke($"Applying {patchNumbers.Count} patch file(s): patch{string.Join(", patch", patchNumbers)}.xml");

            foreach (var num in patchNumbers)
            {
                var patchFileName = $"patch{num}.xml";
                var patchPath = Path.Combine(imagesPath, patchFileName);

                if (!File.Exists(patchPath))
                {
                    missingCount++;
                    onLine?.Invoke($"Patch file not found, aborting remaining patch files: {patchFileName}");
                    break;
                }

                var ok = await WritePatchXmlAsync(port, patchPath, rwmode, cancellationToken: cancellationToken);
                if (ok)
                {
                    successCount++;
                }
                else
                {
                    failedCount++;
                    onLine?.Invoke($"Failed to apply {patchFileName}, aborting remaining patch files");
                    break;
                }
            }

            onLine?.Invoke($"Patch application stopped: {successCount}/{patchNumbers.Count} successful, {failedCount} failed, {missingCount} missing");
            return new PatchXmlResult(patchNumbers.Count, successCount, failedCount, missingCount);
        }

        public async Task<bool> WriteRawImageAsync(
            string port, int lun, ulong startSector, byte[] image, string rwmode, CancellationToken cancellationToken = default)
        {
            if (image.Length == 0)
                throw new InvalidOperationException("Raw image is empty");

            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            if (image.Length % sectorSize != 0)
                throw new InvalidOperationException(
                    $"Raw image length {image.Length} is not aligned to sector size {sectorSize}.");

            var workDir = GetWorkDir();
            var id = Guid.NewGuid().ToString("N");
            var imageName = $"raw_write_{id}.bin";
            var xmlPath = Path.Combine(workDir, $"raw_write_{id}.xml");
            var imagePath = Path.Combine(workDir, imageName);
            await File.WriteAllBytesAsync(imagePath, image);

            var sectors = image.Length / sectorSize;
            var xml =
                "<?xml version=\"1.0\" ?><data>" +
                $"<program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" filename=\"{imageName}\" label=\"PrimaryGPT\" " +
                $"physical_partition_number=\"{lun}\" start_sector=\"{startSector}\" " +
                $"num_partition_sectors=\"{sectors}\" sparse=\"false\" />" +
                "</data>";
            await File.WriteAllTextAsync(xmlPath, xml);

            try
            {
                return await WritePatchXmlAsync(port, xmlPath, rwmode, cancellationToken: cancellationToken);
            }
            finally
            {
                try { File.Delete(xmlPath); } catch { }
                try { File.Delete(imagePath); } catch { }
            }
        }

        public async Task<byte[]?> ReadSectorRangeAsync(
            string port, int lun, ulong startSector, ulong numSectors, string rwmode, CancellationToken cancellationToken = default)
        {
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            var fileName = $"raw_read_{Guid.NewGuid():N}.bin";
            var path = await ReadSectorsAsync(port, lun, startSector, numSectors, sectorSize, fileName, rwmode, cancellationToken: cancellationToken);
            if (path == null || !File.Exists(path))
                return null;

            try
            {
                return await File.ReadAllBytesAsync(path);
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }

        /// <summary>
        /// Re-reads each LUN's primary and backup GPT after patches are applied and verifies
        /// that both headers and entry arrays are structurally valid and still point at each
        /// other. A mismatch throws so the caller can abort before rebooting the device.
        /// </summary>
        public async Task VerifyDeviceGptPairAsync(
            string port, IEnumerable<int> luns, string rwmode, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(luns);
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            foreach (var lun in luns.Distinct().OrderBy(l => l).ToList())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (lun < 0 || lun > 12)
                    throw new InvalidOperationException($"LUN{lun} 序号超出允许范围，无法复核设备 GPT");

                var primaryHeader = await ReadSectorRangeAsync(port, lun, 1UL, 1UL, rwmode, cancellationToken);
                if (primaryHeader == null || primaryHeader.Length < sectorSize ||
                    !HasGptHeaderSignature(primaryHeader))
                {
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 头读取失败或签名无效，拒绝重启");
                }
                var primary = await ParseDeviceGptAsync(port, lun, primaryHeader, true, sectorSize, rwmode, cancellationToken);
                if (primary.MyLba != 1UL)
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 头 MyLBA 异常：{primary.MyLba}");
                var backupLba = primary.AlternateLba;
                if (backupLba <= 1UL)
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 头 AlternateLBA 异常：{backupLba}");

                var backupHeader = await ReadSectorRangeAsync(port, lun, backupLba, 1UL, rwmode, cancellationToken);
                if (backupHeader == null || backupHeader.Length < sectorSize ||
                    !HasGptHeaderSignature(backupHeader))
                {
                    throw new InvalidOperationException($"LUN{lun} 备 GPT 头读取失败或签名无效，拒绝重启");
                }
                var backup = await ParseDeviceGptAsync(port, lun, backupHeader, false, sectorSize, rwmode, cancellationToken);
                if (!GptTableValidator.ValidateCandidatePair(lun, primary, backup, out var pairError))
                    throw new InvalidOperationException($"LUN{lun} 设备主备 GPT 复核失败：{pairError}");
            }
        }

        private static bool HasGptHeaderSignature(byte[] header) =>
            header.Length >= 8 && System.Text.Encoding.ASCII.GetString(header, 0, 8) == "EFI PART";

        private async Task<GptCandidateTable> ParseDeviceGptAsync(
            string port, int lun, byte[] header, bool isPrimary, int sectorSize, string rwmode,
            CancellationToken cancellationToken)
        {
            var copyName = isPrimary ? "主" : "备";
            if (!HasGptHeaderSignature(header))
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 头签名无效");
            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
            if (headerSize < 92 || headerSize > (uint)sectorSize)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 头长度异常：{headerSize}");
            var storedHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16, 4));
            var headerCopy = header.AsSpan(0, (int)headerSize).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(headerCopy.AsSpan(16, 4), 0);
            if (Crc32.Compute(headerCopy) != storedHeaderCrc)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 头 CRC32 校验失败");

            var myLba = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(24, 8));
            var altLba = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(32, 8));
            var entryLba = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(72, 8));
            var entryCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(84, 4));
            if (entryCount == 0 || entryCount > 4096 || entrySize < 128 || entrySize > 4096 || entrySize % 128 != 0)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 条目区元数据非法");

            long entryBytes;
            try { entryBytes = checked((long)entryCount * entrySize); }
            catch (OverflowException)
            {
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 条目区尺寸溢出");
            }
            const long MaxEntryBytes = 64L * 1024 * 1024;
            if (entryBytes > MaxEntryBytes - sectorSize)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 条目区尺寸异常：{entryBytes}");
            var entrySectors = ((ulong)entryBytes + (ulong)sectorSize - 1) / (ulong)sectorSize;
            if (entrySectors == 0 || entrySectors > (ulong)(MaxEntryBytes / sectorSize))
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 条目区扇区数异常");

            int entryOffset;
            if (isPrimary)
            {
                if (entryLba <= myLba)
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 条目区 LBA 异常：{entryLba}");
                var gap = entryLba - myLba;
                if (gap > (ulong)(MaxEntryBytes / sectorSize))
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 条目区偏移异常：{gap}");
                entryOffset = checked((int)(gap * (ulong)sectorSize));
                if (entryOffset > MaxEntryBytes - entryBytes)
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 条目区尺寸异常");
            }
            else
            {
                if (entryLba >= myLba || myLba - entryLba < entrySectors)
                    throw new InvalidOperationException($"LUN{lun} 备 GPT 条目区 LBA 异常：{entryLba}");
                entryOffset = sectorSize;
            }

            var entries = await ReadSectorRangeAsync(port, lun, entryLba, entrySectors, rwmode, cancellationToken);
            if (entries == null || entries.Length < entryBytes)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 条目区读取失败或不完整");

            var totalLength = entryOffset + entryBytes;
            if (totalLength > int.MaxValue)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 条目区尺寸异常");
            var data = new byte[(int)Math.Max(totalLength, sectorSize)];
            Buffer.BlockCopy(header, 0, data, 0, sectorSize);
            Buffer.BlockCopy(entries, 0, data, entryOffset, (int)entryBytes);
            if (!GptTableValidator.TryParseImage(data, sectorSize, out var table, out var parseError) || table == null)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 结构校验失败：{parseError}");
            if (table.MyLba != myLba || table.AlternateLba != altLba || table.EntryLba != entryLba)
                throw new InvalidOperationException($"LUN{lun} {copyName} GPT 头字段解析不一致");
            return table;
        }

        public async Task<bool> SendSetBootableStorageDriveAsync(string port, int value, CancellationToken cancellationToken = default)
        {
            if (value is < 0 or > 2)
                throw new InvalidOperationException("setbootablestoragedrive value must be 0, 1 or 2.");
            if (UseNativeTransport)
            {
                return await RunNativeAsync(() =>
                    NativeTransport().SendXmlAsync(
                        FirehoseProtocol.BuildSetBootableStorageDrive(value), cancellationToken));
            }

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var xml = Path.Combine(workDir, $"setbootable_cmd_{Guid.NewGuid():N}.xml");
            var content = $"<?xml version=\"1.0\" ?><data><setbootablestoragedrive value=\"{value}\" /></data>";
            await File.WriteAllTextAsync(xml, content);
            onLine?.Invoke($"Sending setbootablestoragedrive (value={value})...");
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --mainoutputdir=\"{workDir}\" --skip_configure --noprompt";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);

            try { File.Delete(xml); } catch { }

            if (res.Item1 == 0)
            {
                onLine?.Invoke("setbootablestoragedrive command sent successfully");
                return true;
            }

            onLine?.Invoke("Warning: Failed to send setbootablestoragedrive command");
            return false;
        }

        public async Task<bool> SendSetBootableStorageDriveAsync(string port, CancellationToken cancellationToken = default)
        {
            return await SendSetBootableStorageDriveAsync(port, StorageType == "emmc" ? 0 : 1, cancellationToken);
        }

        public async Task<bool> ErasePartitionAsync(string port, string rwmode, PartitionEntry part, CancellationToken cancellationToken = default)
        {
            if (part.FirstLBA == 0 || part.LastLBA < part.FirstLBA)
                throw new InvalidOperationException(
                    $"Invalid partition range for erase: {part.Name}. start={part.FirstLBA}, end={part.LastLBA}. Refusing to erase LBA 0.");

            var eraseSectorCount = EdlBounds.TrySectorCount(part.FirstLBA, part.LastLBA);
            if (eraseSectorCount is null)
                throw new InvalidOperationException(
                    $"Invalid partition range for erase: {part.Name}. start={part.FirstLBA}, end={part.LastLBA}.");

            var numSectors = eraseSectorCount.Value;
            var sectorSize = StorageType == "emmc" ? 512 : 4096;

            if (UseNativeTransport)
            {
                var eraseLabel = string.IsNullOrWhiteSpace(part.Name) ? "partition" : part.Name;
                return await RunNativeAsync(() => NativeTransport().EraseSectorsAsync(
                    part.Lun, eraseLabel, part.FirstLBA, numSectors, sectorSize, cancellationToken));
            }

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var xml = Path.Combine(workDir, "cmd.xml");
            var label = System.Security.SecurityElement.Escape(
                string.IsNullOrWhiteSpace(part.Name) ? "partition" : part.Name) ?? "partition";
            var content = $"<?xml version=\"1.0\" ?><data><erase SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" label=\"{label}\" physical_partition_number=\"{part.Lun}\" start_sector=\"{part.FirstLBA}\" num_partition_sectors=\"{numSectors}\" /></data>";
            await File.WriteAllTextAsync(xml, content);
            try
            {
                var device = BuildDevicePath(port);
                var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --mainoutputdir=\"{workDir}\" --skip_configure --showpercentagecomplete --special_rw_mode={rwmode} --noprompt";
                var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                    cancellationToken: cancellationToken);
                return res.Item1 == 0;
            }
            finally
            {
                try { File.Delete(xml); } catch { }
            }
        }

        public async Task<bool> RebootToEdlAsync(string port, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                var ok = await RunNativeAsync(() =>
                    NativeTransport().SendXmlAsync(FirehoseProtocol.BuildPowerReset(), cancellationToken));
                if (ok) ResetNativeTransport();
                return ok;
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var xml = Path.Combine(workDir, "reboot_cmd.xml");
            var content = "<?xml version=\"1.0\" ?><data><power value=\"reset\" /></data>";
            await File.WriteAllTextAsync(xml, content);
            onLine?.Invoke("Sending reboot command...");
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --mainoutputdir=\"{workDir}\" --skip_configure --noprompt";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);

            try { File.Delete(xml); } catch { }

            if (res.Item1 == 0)
            {
                onLine?.Invoke("Device is rebooting...");
                return true;
            }
            else
            {
                onLine?.Invoke("Failed to send reboot command");
                return false;
            }
        }

        /// <summary>Send the power reset command to reboot the EDL device (used for auto-reboot after flashing).</summary>
        public async Task<bool> ResetDeviceAsync(string port, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                var ok = await RunNativeAsync(() =>
                    NativeTransport().SendXmlAsync(FirehoseProtocol.BuildPowerReset(), cancellationToken));
                if (ok) ResetNativeTransport();
                return ok;
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var xml = Path.Combine(workDir, "reset_cmd.xml");
            var content = "<?xml version=\"1.0\" ?><data><power value=\"reset\" /></data>";
            await File.WriteAllTextAsync(xml, content);
            onLine?.Invoke("Sending reset command...");
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --mainoutputdir=\"{workDir}\" --skip_configure --noprompt";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            try { File.Delete(xml); } catch { }
            return res.Item1 == 0;
        }

        /// <summary>Format the specified LUN (zero the partition headers + erase primary/backup GPT).</summary>
        public async Task<bool> FormatLunAsync(string port, string rwmode, int lun, CancellationToken cancellationToken = default)
        {
            // Server-side fallback mirroring the bridge gate: read the device table and apply
            // the same classification. A missing/empty table fails closed instead of formatting blind;
            // it must not be treated as "no critical partitions present".
            var table = await ReadPartitionTableAsync(port, rwmode, cancellationToken);
            if (table == null || table.Count == 0)
                throw new InvalidOperationException($"无法读取设备分区表，拒绝格式化 LUN{lun}（fail-closed）");
            var entries = table.Where(p => p.Lun == lun).Select(p => p.Name).ToList();
            var rejectionReason = FormatLunRules.RejectionReason(lun, entries);
            if (rejectionReason != null)
                throw new InvalidOperationException(rejectionReason);

            if (UseNativeTransport)
            {
                return await RunNativeAsync(() =>
                    NativeTransport().SendXmlAsync(FirehoseProtocol.BuildFormat(lun), cancellationToken));
            }

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var xml = Path.Combine(workDir, "format_lun.xml");
            var content = $"<?xml version=\"1.0\" ?><data><format physical_partition_number=\"{lun}\" /></data>";
            await File.WriteAllTextAsync(xml, content);
            onLine?.Invoke($"Formatting LUN{lun} ...");
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xml}\" --mainoutputdir=\"{workDir}\" --skip_configure --showpercentagecomplete --noprompt";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            try { File.Delete(xml); } catch { }
            return res.Item1 == 0;
        }

        public async Task<(ulong startSector, ulong numSectors)?> ReadSuperPartitionInfoAsync(string port, string rwmode, CancellationToken cancellationToken = default)
        {
            if (UseNativeTransport)
            {
                var nativeSectorSize = StorageType == "emmc" ? 512 : 4096;
                var headerPath = await ReadSectorsAsync(port, 0, 1, 1UL, nativeSectorSize,
                    "super_gpt_header.bin", rwmode, cancellationToken: cancellationToken);
                if (headerPath == null)
                {
                    onLine?.Invoke("读取设备 GPT 头失败");
                    return null;
                }

                var header = await File.ReadAllBytesAsync(headerPath, cancellationToken);
                if (header.Length < 92 ||
                    System.Text.Encoding.ASCII.GetString(header, 0, 8) != "EFI PART")
                {
                    onLine?.Invoke("设备 GPT 头签名无效");
                    return null;
                }

                var peLba = BitConverter.ToUInt64(header, 72);
                var peCount = BitConverter.ToUInt32(header, 80);
                var peSize = BitConverter.ToUInt32(header, 84);
                if (peCount == 0 || peCount > 4096 || peSize < 128 || peSize > 4096 || peSize % 8 != 0)
                {
                    onLine?.Invoke("设备 GPT 条目区参数无效");
                    return null;
                }

                var entryBytes = (ulong)peCount * peSize;
                var entrySectors = (entryBytes + (ulong)nativeSectorSize - 1) / (ulong)nativeSectorSize;
                var entriesPath = await ReadSectorsAsync(port, 0, peLba, entrySectors, nativeSectorSize,
                    "super_gpt_entries.bin", rwmode, cancellationToken: cancellationToken);
                if (entriesPath == null)
                {
                    onLine?.Invoke("读取设备 GPT 条目区失败");
                    return null;
                }

                var entries = await File.ReadAllBytesAsync(entriesPath, cancellationToken);
                var blob = new byte[(ulong)nativeSectorSize * 2 + (ulong)entries.Length];
                Buffer.BlockCopy(header, 0, blob, nativeSectorSize, header.Length);
                Buffer.BlockCopy(entries, 0, blob, nativeSectorSize * 2, entries.Length);

                var parsed = UfsGptXml.ParseGptBlob(blob, nativeSectorSize);
                var super = UfsGptXml.FindSuper(parsed);
                if (super == null)
                {
                    onLine?.Invoke("super partition not found in GPT");
                    return null;
                }

                var superCount = EdlBounds.TrySectorCount(super.FirstLba, super.LastLba);
                return superCount is null ? null : (super.FirstLba, superCount.Value);
            }
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var sectorSize = StorageType == "emmc" ? 512 : 4096;

            var gptXml = Path.Combine(tools, "ufs_gpt.xml");
            if (!File.Exists(gptXml))
            {
                onLine?.Invoke("ufs_gpt.xml not found in Tools folder");
                return null;
            }

            var device = BuildDevicePath(port);
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{gptXml}\" --convertprogram2read --mainoutputdir=\"{workDir}\" --skip_configure --showpercentagecomplete --special_rw_mode={rwmode} --noprompt";
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            if (res.Item1 != 0)
            {
                onLine?.Invoke("Failed to read GPT from device");
                return null;
            }

            var gptPath = Path.Combine(workDir, "gpt_main0.bin");
            if (!File.Exists(gptPath))
            {
                onLine?.Invoke("gpt_main0.bin not found");
                return null;
            }

            return ParseSuperFromGpt(gptPath, sectorSize);
        }

        private (ulong startSector, ulong numSectors)? ParseSuperFromGpt(string gptPath, int sectorSize)
        {
            try
            {
                var data = File.ReadAllBytes(gptPath);
                int headerOffset = sectorSize;
                if (data.Length < headerOffset + 8)
                {
                    onLine?.Invoke("GPT file too small");
                    return null;
                }

                var signature = System.Text.Encoding.ASCII.GetString(data, headerOffset, 8);
                if (signature != "EFI PART")
                {
                    onLine?.Invoke($"Invalid GPT signature: {signature}");
                    return null;
                }

                uint declaredEntries = BitConverter.ToUInt32(data, headerOffset + 80);
                uint declaredEntrySize = BitConverter.ToUInt32(data, headerOffset + 84);
                if (declaredEntrySize < 128 || declaredEntrySize > (uint)sectorSize ||
                    (declaredEntrySize & (declaredEntrySize - 1)) != 0)
                {
                    onLine?.Invoke("Invalid GPT entry size");
                    return null;
                }

                int entrySize = (int)declaredEntrySize;
                long entryOffset = 2L * sectorSize;
                long capacityEntries = entryOffset <= data.Length
                    ? (data.Length - entryOffset) / entrySize
                    : 0;
                int maxEntries = (int)Math.Min((long)declaredEntries, capacityEntries);

                for (int i = 0; i < maxEntries; i++)
                {
                    int offset = (int)(entryOffset + i * entrySize);
                    if (offset + entrySize > data.Length)
                        break;
                    bool isEmpty = true;
                    for (int j = 0; j < 16; j++)
                    {
                        if (data[offset + j] != 0)
                        {
                            isEmpty = false;
                            break;
                        }
                    }
                    if (isEmpty) continue;
                    ulong firstLba = BitConverter.ToUInt64(data, offset + 32);
                    ulong lastLba = BitConverter.ToUInt64(data, offset + 40);
                    var nameBytes = new byte[72];
                    Array.Copy(data, offset + 56, nameBytes, 0, 72);
                    var name = System.Text.Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');

                    if (name.Equals("super", StringComparison.OrdinalIgnoreCase))
                    {
                        var superCount = EdlBounds.TrySectorCount(firstLba, lastLba);
                        if (superCount is null) continue;
                        ulong numSectors = superCount.Value;
                        onLine?.Invoke($"Found super partition: start={firstLba}, sectors={numSectors}, size={numSectors * (ulong)sectorSize / 1024 / 1024 / 1024} GB");
                        return (firstLba, numSectors);
                    }
                }

                onLine?.Invoke("super partition not found in GPT");
                return null;
            }
            catch (Exception ex)
            {
                onLine?.Invoke($"Error parsing GPT: {ex.Message}");
                return null;
            }
        }

        public static bool IsSuperPartition(PartitionEntry part)
        {
            return part.Name.Equals("super", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSuperPartition(string partitionName)
        {
            return partitionName.Equals("super", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<bool> FlashPartitionNormalAsync(string port, string rwmode, PartitionEntry partition, string filePath, CancellationToken cancellationToken = default)
        {
            if (partition.SizeBytes == 0 || partition.LastLBA < partition.FirstLBA || partition.FirstLBA == 0)
                throw new InvalidOperationException(
                    $"Invalid partition range for flash: {partition.Name}. start={partition.FirstLBA}, end={partition.LastLBA}, size={partition.SizeBytes}.");

            var flashSectorCount = EdlBounds.TrySectorCount(partition.FirstLBA, partition.LastLBA);
            if (flashSectorCount is null)
                throw new InvalidOperationException(
                    $"Invalid partition range for flash: {partition.Name}. start={partition.FirstLBA}, end={partition.LastLBA}.");

            var partitionSectors = flashSectorCount.Value;

            if (!File.Exists(filePath))
            {
                onLine?.Invoke($"[Error] File not found: {filePath}");
                return false;
            }

            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            var fileSize = new FileInfo(filePath).Length;
            if (fileSize <= 0)
                throw new InvalidOperationException($"镜像为空，拒绝写入: {filePath}");
            if ((ulong)fileSize > partition.SizeBytes)
                throw new InvalidOperationException(
                    $"镜像超出分区容量：{partition.Name} 分区 {partition.SizeBytes:N0} bytes，镜像 {fileSize:N0} bytes；已阻止写入");
            if ((ulong)fileSize % (ulong)sectorSize != 0)
                throw new InvalidOperationException(
                    $"镜像未按 {sectorSize} 字节扇区对齐：{partition.Name} 镜像 {fileSize:N0} bytes；已阻止写入");

            var actualNumSectors = (fileSize + sectorSize - 1) / sectorSize;
            if ((ulong)actualNumSectors > partitionSectors)
                throw new InvalidOperationException(
                    $"镜像扇区数超出分区边界：{partition.Name} 可用 {partitionSectors} sectors，镜像需要 {actualNumSectors} sectors；已阻止写入");

            if (UseNativeTransport)
            {
                await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                return await RunNativeAsync(() => NativeTransport().WriteSectorsFromStreamAsync(
                    partition.Lun, partition.FirstLBA, stream, fileSize, sectorSize, cancellationToken));
            }

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var fhLoader = Path.Combine(tools, "fh_loader.exe");
            var fileName = System.Security.SecurityElement.Escape(Path.GetFileName(filePath)) ?? "";
            var partitionName = System.Security.SecurityElement.Escape(partition.Name) ?? "";
            var xmlContent = $"<?xml version=\"1.0\" ?><data>" +
                $"<program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" " +
                $"filename=\"{fileName}\" " +
                $"label=\"{partitionName}\" " +
                $"num_partition_sectors=\"{actualNumSectors}\" " +
                $"physical_partition_number=\"{partition.Lun}\" " +
                $"sparse=\"false\" " +
                $"start_sector=\"{partition.FirstLBA}\" />" +
                $"</data>";

            var xmlPath = Path.Combine(workDir, $"flash_{partition.Name}_{Guid.NewGuid():N}.xml");
            await File.WriteAllTextAsync(xmlPath, xmlContent);
            try
            {
                var searchPath = Path.GetDirectoryName(filePath) ?? workDir;
                if (searchPath.EndsWith("\\")) searchPath = searchPath.TrimEnd('\\');
                if (searchPath.EndsWith(":")) searchPath += ".";
                var rwmodeArg = string.IsNullOrEmpty(rwmode) ? "" : $"--special_rw_mode={rwmode}";

                var args = $"--port=\"{device}\" --memoryname={StorageType} " +
                    $"--search_path=\"{searchPath}\" " +
                    $"--sendxml=\"{xmlPath}\" " +
                    $"--mainoutputdir=\"{workDir}\" " +
                    $"--skip_configure --showpercentagecomplete {rwmodeArg} --noprompt";

                var res = await ProcessRunner.RunAsync(fhLoader, args, workDir, onLine, onPercent,
                    cancellationToken: cancellationToken);

                try
                {
                    var traceFile = Path.Combine(workDir, "port_trace.txt");
                    if (File.Exists(traceFile))
                    {
                        var traceContent = await File.ReadAllTextAsync(traceFile);
                        var logFile = Path.Combine(workDir, "flash_full_log.txt");
                        await File.AppendAllTextAsync(logFile, $"\n\n========== {partition.Name} (Normal Write) ==========\n{traceContent}");
                    }
                }
                catch { }

                return res.Item1 == 0;
            }
            finally
            {
                try { File.Delete(xmlPath); } catch { }
            }
        }
    }
}
