using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Payload_Dumper_C_.Core;
using VioletToolBox.Core;
using VioletToolBox.Edl;

namespace OplusEdlTool.Services
{
    public enum OplusRwMode
    {
        Normal,
        GptBackup,
        GptMain1,
        GptMain2
    }

    public class PartitionSlice
    {
        public ulong StartSector { get; set; }
        public ulong NumSectors { get; set; }
        public string Filename { get; set; } = "";
        public string Label { get; set; } = "";
        public int PhysicalPartitionNumber { get; set; }
        public long FileOffset { get; set; }  
        public long ByteSize { get; set; }    
    }

    public class LunFirstPartitionInfo
    {
        public int Lun { get; set; }
        public string Filename { get; set; } = "";
        public string Label { get; set; } = "";
        public ulong StartSector { get; set; }
    }

    public class EdlService
    {
        private readonly System.Action<string>? onLine;
        private readonly System.Action<int>? onPercent;
        public string StorageType { get; set; } = "ufs";
        private string? ToolsDirCache;
        private string? WorkDirCache;
        public EdlService(System.Action<string>? onLine = null, System.Action<int>? onPercent = null)
        {
            this.onLine = onLine;
            this.onPercent = onPercent;
        }

        public void ReportProgress(int percent)
        {
            onPercent?.Invoke(Math.Clamp(percent, 0, 100));
        }
        private string FindToolsDir()
        {
            if (ToolsDirCache != null) return ToolsDirCache;
            var dir = AppContext.BaseDirectory;
            for (int i = 0; i < 6; i++)
            {
                var candidate = Path.Combine(dir, "Tools");
                var full = Path.GetFullPath(candidate);
                if (Directory.Exists(full) && File.Exists(Path.Combine(full, "fh_loader.exe")))
                {
                    ToolsDirCache = full;
                    return full;
                }
                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            throw new DirectoryNotFoundException("Tools folder not found. Please ensure fh_loader.exe, QSaharaServer.exe, lsusb.exe are in the Tools folder.");
        }
        private string GetWorkDir()
        {
            if (WorkDirCache != null) return WorkDirCache;
            var workDir = WorkspacePaths.Combine("Edl");
            WorkDirCache = workDir;
            return workDir;
        }

        private string BuildDevicePath(string com) => "\\\\.\\" + com;
        
        public async Task<string> WaitForEdlPortAsync(CancellationToken cancellationToken = default)
        {
            var bin = FindToolsDir();
            while (!cancellationToken.IsCancellationRequested)
            {
                var res = await ProcessRunner.RunAsync(Path.Combine(bin, "lsusb.exe"), "", bin, null, onPercent,
                    cancellationToken: cancellationToken);
                var m = Regex.Match(res.Item2, @"Qualcomm HS-USB QDLoader 9008 \(COM(?<n>\d+)\)");
                if (m.Success) return "COM" + m.Groups["n"].Value;
                
                try
                {
                    await Task.Delay(1000, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            
            cancellationToken.ThrowIfCancellationRequested();
            return string.Empty;
        }
        public async Task<bool> SendProgrammerAsync(string port, string devprgPath, CancellationToken cancellationToken = default)
        {
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var args = $"-p \"{device}\" -s 13:\"{devprgPath}\"";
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

        private async Task<bool> SendSignedDigestTableAsync(string port, string tablePath, CancellationToken cancellationToken)
        {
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
                throw new InvalidOperationException("Read sector count must be greater than zero.");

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
                    throw new InvalidOperationException($"LUN{lun} GPT 头长度异常：{headerSize}。");
                var headerCrc = BitConverter.ToUInt32(hdr, 16);
                var headerCopy = hdr.AsSpan(0, (int)headerSize).ToArray();
                headerCopy[16] = 0; headerCopy[17] = 0; headerCopy[18] = 0; headerCopy[19] = 0;
                if (Crc32.Compute(headerCopy) != headerCrc)
                    throw new InvalidOperationException($"LUN{lun} GPT 头 CRC32 校验失败，拒绝采信分区表。");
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
                    throw new InvalidOperationException($"LUN{lun} GPT 条目区读取不完整，拒绝采信分区表。");
                if (Crc32.Compute(ent.AsSpan(0, (int)bytesToRead).ToArray()) != entryCrc)
                    throw new InvalidOperationException($"LUN{lun} GPT 条目区 CRC32 校验失败，拒绝采信分区表。");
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
                throw new InvalidOperationException($"无法读取设备分区表，已拒绝备份分区 {part.Name}。");

            var matches = deviceTable
                .Where(e => e.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 0)
                throw new InvalidOperationException($"分区 {part.Name} 不存在于设备 GPT，已拒绝备份。");
            if (matches.Count > 1)
                throw new InvalidOperationException($"分区 {part.Name} 在设备 GPT 中匹配到多个条目，已拒绝备份。");

            var actual = matches[0];
            if (actual.Lun != part.Lun ||
                actual.FirstLBA != part.FirstLBA ||
                actual.LastLBA != part.LastLBA ||
                actual.SizeBytes != part.SizeBytes)
            {
                throw new InvalidOperationException(
                    $"分区 {part.Name} 的 LUN/LBA/容量与设备 GPT 不一致" +
                    $"（请求 LUN{part.Lun} {part.FirstLBA}-{part.LastLBA}/{part.SizeBytes}B，" +
                    $"实际 LUN{actual.Lun} {actual.FirstLBA}-{actual.LastLBA}/{actual.SizeBytes}B），已拒绝备份。");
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
        public async Task<string?> ReadByXmlAsync(string port, List<string> xmls, string rwmode, CancellationToken cancellationToken = default)
        {
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var dirname = "readback_xml_" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var outDir = Path.Combine(workDir, dirname);
            Directory.CreateDirectory(outDir);
            var device = BuildDevicePath(port);
            var xmlArg = string.Join(",", xmls);
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xmlArg}\" --convertprogram2read --mainoutputdir=\"{outDir}\" --skip_configure --showpercentagecomplete --special_rw_mode={rwmode} --noprompt";
            
            // Debug log only in verbose mode
            if (ProcessRunner.VerboseLogging) onLine?.Invoke($"[DEBUG] fh_loader args: {args}");
            
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);
            return res.Item1 == 0 ? outDir : null;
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

        private List<(string label, string filename)> ParsePartitionInfoFromXml(string xmlPath)
        {
            var partitions = new List<(string label, string filename)>();
            var skipLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) 
            { 
                "PrimaryGPT", "BackupGPT"
            };
            
            try
            {
                if (!File.Exists(xmlPath)) return partitions;
                var doc = System.Xml.Linq.XDocument.Load(xmlPath);
                var programs = doc.Descendants("program");
                foreach (var program in programs)
                {
                    var label = program.Attribute("label")?.Value;
                    var filename = program.Attribute("filename")?.Value;
                    if (!string.IsNullOrEmpty(label) && !string.IsNullOrEmpty(filename) && !skipLabels.Contains(label))
                    {
                        partitions.Add((label, filename));
                    }
                }
            }
            catch { }
            return partitions;
        }
        
        private string? GenerateSinglePartitionXml(string sourceXmlPath, string targetLabel, string workDir)
        {
            try
            {
                var doc = System.Xml.Linq.XDocument.Load(sourceXmlPath);
                var dataElement = doc.Element("data");
                if (dataElement == null) return null;
                
                var programs = dataElement.Elements("program").ToList();
                var toRemove = new List<System.Xml.Linq.XElement>();
                
                foreach (var program in programs)
                {
                    var label = program.Attribute("label")?.Value ?? "";
                    if (!label.Equals(targetLabel, StringComparison.OrdinalIgnoreCase) &&
                        !label.Equals("PrimaryGPT", StringComparison.OrdinalIgnoreCase) &&
                        !label.Equals("BackupGPT", StringComparison.OrdinalIgnoreCase))
                    {
                        toRemove.Add(program);
                    }
                }
                
                foreach (var elem in toRemove)
                {
                    elem.Remove();
                }
                
                var outputPath = Path.Combine(workDir, $"single_{targetLabel}_{Guid.NewGuid():N}.xml");
                doc.Save(outputPath);
                return outputPath;
            }
            catch
            {
                return null;
            }
        }
        public async Task<bool> WritePatchXmlAsync(
            string port,
            string patchXmlPath,
            string rwmode,
            string? searchPath = null,
            CancellationToken cancellationToken = default)
        {
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            
            if (!File.Exists(patchXmlPath))
            {
                onLine?.Invoke($"Patch file not found: {patchXmlPath}");
                return false;
            }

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

        /// <summary>Resolves the patch XML that belongs to a rawprogram XML by its numeric index.</summary>
        public static string? FindPatchXmlPath(string rawProgramXmlPath, string imagesPath)
        {
            var fileName = Path.GetFileName(rawProgramXmlPath).ToLowerInvariant();
            if (!fileName.StartsWith("rawprogram") || !fileName.EndsWith(".xml")) return null;
            var numberText = fileName.Substring("rawprogram".Length, fileName.Length - "rawprogram".Length - ".xml".Length);
            if (!int.TryParse(numberText, out var number)) return null;
            return Path.Combine(imagesPath, $"patch{number}.xml");
        }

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
                    onLine?.Invoke($"Patch file not found, skipping: {patchFileName}");
                    continue;
                }

                var ok = await WritePatchXmlAsync(port, patchPath, rwmode, cancellationToken: cancellationToken);
                if (ok)
                {
                    successCount++;
                }
                else
                {
                    failedCount++;
                    onLine?.Invoke($"Warning: Failed to apply {patchFileName}, continuing with next patch...");
                }
            }

            onLine?.Invoke($"Patch application completed: {successCount}/{patchNumbers.Count} successful, {failedCount} failed, {missingCount} missing");
            return new PatchXmlResult(patchNumbers.Count, successCount, failedCount, missingCount);
        }

        public async Task<bool> WriteRawImageAsync(
            string port, int lun, ulong startSector, byte[] image, string rwmode, CancellationToken cancellationToken = default)
        {
            if (image.Length == 0)
                throw new InvalidOperationException("Raw image is empty.");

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

        public async Task<bool> SendSetBootableStorageDriveAsync(string port, int value, CancellationToken cancellationToken = default)
        {
            if (value is < 0 or > 2)
                throw new InvalidOperationException("setbootablestoragedrive value must be 0, 1 or 2.");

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

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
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
                throw new InvalidOperationException($"无法读取设备分区表，拒绝格式化 LUN{lun}（fail-closed）。");
            var entries = table.Where(p => p.Lun == lun).Select(p => p.Name).ToList();
            var rejectionReason = FormatLunRules.RejectionReason(lun, entries);
            if (rejectionReason != null)
                throw new InvalidOperationException(rejectionReason);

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
        private string CreateSuperPartitionXml(ulong startSector, ulong numSectors, int sectorSize, string outputFileName)
        {
            var workDir = GetWorkDir();
            var xmlPath = Path.Combine(workDir, "super_read.xml");
            var content = "<?xml version=\"1.0\" ?>\n" +
                          "<data>\n" +
                          $"  <program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" filename=\"{outputFileName}\" physical_partition_number=\"0\" label=\"super\" start_sector=\"{startSector}\" num_partition_sectors=\"{numSectors}\"/>\n" +
                          "</data>";
            File.WriteAllText(xmlPath, content);
            return xmlPath;
        }
        public async Task<string?> BackupSuperPartitionAsync(string port, string rwmode, string outputDir, CancellationToken cancellationToken = default)
        {
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            onLine?.Invoke("Reading GPT to get super partition info...");
            var superInfo = await ReadSuperPartitionInfoAsync(port, rwmode, cancellationToken);
            if (superInfo == null)
            {
                onLine?.Invoke("Failed to get super partition info");
                return null;
            }

            var (startSector, numSectors) = superInfo.Value;
            var outputFileName = "super.bin";
            var xmlPath = CreateSuperPartitionXml(startSector, numSectors, sectorSize, outputFileName);
            onLine?.Invoke($"Created super partition XML: start_sector={startSector}, num_sectors={numSectors}");
            var tools = FindToolsDir();
            var device = BuildDevicePath(port);
            var args = $"--port=\"{device}\" --memoryname={StorageType} --sendxml=\"{xmlPath}\" --convertprogram2read --mainoutputdir=\"{outputDir}\" --skip_configure --showpercentagecomplete --special_rw_mode={rwmode} --noprompt";

            onLine?.Invoke("Starting super partition backup (this may take a while)...");
            var res = await ProcessRunner.RunAsync(Path.Combine(tools, "fh_loader.exe"), args, tools, onLine, onPercent,
                cancellationToken: cancellationToken);
            
            if (res.Item1 != 0)
            {
                onLine?.Invoke("Failed to backup super partition");
                return null;
            }

            var outputPath = Path.Combine(outputDir, outputFileName);
            
            var portTraceFile = Path.Combine(outputDir, "port_trace.txt");
            if (File.Exists(portTraceFile))
            {
                try { File.Delete(portTraceFile); } catch { }
            }
            
            if (File.Exists(outputPath))
            {
                onLine?.Invoke($"Super partition backed up successfully: {outputPath}");
                return outputPath;
            }

            onLine?.Invoke("Super partition backup file not found");
            return null;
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

            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var fhLoader = Path.Combine(tools, "fh_loader.exe");
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            var fileSize = new FileInfo(filePath).Length;
            if (fileSize <= 0)
                throw new InvalidOperationException($"镜像为空，拒绝写入: {filePath}");
            if ((ulong)fileSize > partition.SizeBytes)
                throw new InvalidOperationException(
                    $"镜像超出分区容量：{partition.Name} 分区 {partition.SizeBytes:N0} bytes，镜像 {fileSize:N0} bytes。已阻止写入。");
            if ((ulong)fileSize % (ulong)sectorSize != 0)
                throw new InvalidOperationException(
                    $"镜像未按 {sectorSize} 字节扇区对齐：{partition.Name} 镜像 {fileSize:N0} bytes。已阻止写入。");

            var actualNumSectors = (fileSize + sectorSize - 1) / sectorSize;
            if ((ulong)actualNumSectors > partitionSectors)
                throw new InvalidOperationException(
                    $"镜像扇区数超出分区边界：{partition.Name} 可用 {partitionSectors} sectors，镜像需要 {actualNumSectors} sectors。已阻止写入。");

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

        private const long CHUNK_SIZE_64MB = 64 * 1024 * 1024; 
        private const int MODE_DETECT_DELAY_MS = 200; 

        public async Task<OplusRwMode> DetectRwModeAsync(string port, CancellationToken cancellationToken = default)
        {
            var (rwmode, gptmainMode) = await TestRwModeAsync(port, cancellationToken);
            await Task.Delay(MODE_DETECT_DELAY_MS, cancellationToken);
            
            if (rwmode == "oplus_gptbackup")
                return OplusRwMode.GptBackup;
            else if (rwmode == "oplus_gptmain" && gptmainMode == "1")
                return OplusRwMode.GptMain1;
            else if (rwmode == "oplus_gptmain" && gptmainMode == "2")
                return OplusRwMode.GptMain2;
            else
                return OplusRwMode.Normal;
        }

        private static string GetRwModeParam(OplusRwMode mode)
        {
            return mode switch
            {
                OplusRwMode.GptBackup => "oplus_gptbackup",
                OplusRwMode.GptMain1 => "oplus_gptmain",
                OplusRwMode.GptMain2 => "oplus_gptmain",
                _ => ""
            };
        }

        public Dictionary<int, LunFirstPartitionInfo> ParseLunFirstPartitions(List<string> xmlPaths, OplusRwMode mode)
        {
            var result = new Dictionary<int, LunFirstPartitionInfo>();
            ulong targetSector = mode == OplusRwMode.GptMain1 ? 6UL : 35UL;
            
            foreach (var xmlPath in xmlPaths)
            {
                try
                {
                    if (!File.Exists(xmlPath)) continue;
                    var doc = System.Xml.Linq.XDocument.Load(xmlPath);
                    var programs = doc.Descendants("program");
                    
                    foreach (var program in programs)
                    {
                        var label = program.Attribute("label")?.Value ?? "";
                        var filename = program.Attribute("filename")?.Value ?? "";
                        var ppnStr = program.Attribute("physical_partition_number")?.Value ?? "0";
                        var startSectorStr = program.Attribute("start_sector")?.Value ?? "0";
                        if (label == "PrimaryGPT" || label == "BackupGPT") continue;
                        
                        if (!int.TryParse(ppnStr, out int lun)) continue;
                        if (!ulong.TryParse(startSectorStr, out ulong startSector)) continue;
                        if (startSector == targetSector && !result.ContainsKey(lun))
                        {
                            result[lun] = new LunFirstPartitionInfo
                            {
                                Lun = lun,
                                Filename = filename,
                                Label = label,
                                StartSector = startSector
                            };
                            onLine?.Invoke($"[Mode] LUN {lun} first partition: {label} (filename={filename}, start_sector={startSector})");
                        }
                    }
                }
                catch (Exception ex)
                {
                    onLine?.Invoke($"[Warning] Failed to parse {Path.GetFileName(xmlPath)}: {ex.Message}");
                }
            }
            
            return result;
        }

        public List<PartitionSlice> GeneratePartitionSlices(
            PartitionXmlInfo partition,
            int sectorSize,
            OplusRwMode mode,
            LunFirstPartitionInfo? lunFirstPartition)
        {
            var slices = new List<PartitionSlice>();
            var lun = partition.physicalPartitionNumber;
            ulong specialSector = mode == OplusRwMode.GptMain1 ? 6UL : 34UL;
            ulong afterSpecialSector = specialSector + 1; 
            ulong partStart = partition.startSector;
            ulong partEnd = partition.startSector + partition.numPartitionSectors; 
            ulong currentSector = partStart;
            long currentFileOffset = 0;
            
            while (currentSector < partEnd)
            {
                ulong sliceStart = currentSector;
                ulong sliceEnd;
                string filename;
                string label;
                int ppn = lun;
                
                if (mode == OplusRwMode.GptBackup)
                {
                    ulong maxSectors = (ulong)(CHUNK_SIZE_64MB / sectorSize);
                    sliceEnd = Math.Min(currentSector + maxSectors, partEnd);
                    filename = $"gpt_backup{lun}.bin";
                    label = "BackupGPT";
                }
                else if (mode == OplusRwMode.GptMain1 || mode == OplusRwMode.GptMain2)
                {
                    if (currentSector == specialSector)
                    {
                        sliceEnd = currentSector + 1;
                        if (lunFirstPartition != null)
                        {
                            filename = lunFirstPartition.Filename;
                            label = lunFirstPartition.Label;
                            ppn = lunFirstPartition.Lun;
                        }
                        else
                        {
                            filename = partition.filename;
                            label = partition.label;
                        }
                    }
                    else if (currentSector < specialSector)
                    {
                        sliceEnd = Math.Min(specialSector, partEnd);
                        filename = $"gptmain{lun}.bin";
                        label = "PrimaryGPT";
                    }
                    else
                    {
                        ulong maxSectors = (ulong)(CHUNK_SIZE_64MB / sectorSize);
                        sliceEnd = Math.Min(currentSector + maxSectors, partEnd);
                        filename = $"gptmain{lun}.bin";
                        label = "PrimaryGPT";
                    }
                }
                else
                {
                    ulong maxSectors = (ulong)(CHUNK_SIZE_64MB / sectorSize);
                    sliceEnd = Math.Min(currentSector + maxSectors, partEnd);
                    filename = partition.filename;
                    label = partition.label;
                }
                
                ulong numSectors = sliceEnd - sliceStart;
                long byteSize = (long)numSectors * sectorSize;
                
                slices.Add(new PartitionSlice
                {
                    StartSector = sliceStart,
                    NumSectors = numSectors,
                    Filename = filename,
                    Label = label,
                    PhysicalPartitionNumber = ppn,
                    FileOffset = currentFileOffset,
                    ByteSize = byteSize
                });
                
                currentSector = sliceEnd;
                currentFileOffset += byteSize;
            }
            
            return slices;
        }

        private async Task<bool> FlashGptPartitionsAsync(
            string port,
            List<string> xmlPaths,
            string searchPath,
            OplusRwMode mode,
            CancellationToken cancellationToken)
        {
            var tools = FindToolsDir();
            var workDir = GetWorkDir();
            var device = BuildDevicePath(port);
            var fhLoader = Path.Combine(tools, "fh_loader.exe");
            var sectorSize = StorageType == "emmc" ? 512 : 4096;
            var rwmodeParam = GetRwModeParam(mode);
            
            var gptPartitions = new List<(PartitionXmlInfo partition, string xmlPath)>();
            
            foreach (var xmlPath in xmlPaths)
            {
                try
                {
                    if (!File.Exists(xmlPath)) continue;
                    var doc = System.Xml.Linq.XDocument.Load(xmlPath);
                    var programs = doc.Descendants("program");
                    
                    foreach (var program in programs)
                    {
                        var label = program.Attribute("label")?.Value ?? "";
                        if (label != "PrimaryGPT" && label != "BackupGPT") continue;
                        
                        var filename = program.Attribute("filename")?.Value ?? "";
                        var ppnStr = program.Attribute("physical_partition_number")?.Value ?? "0";
                        var startSectorStr = program.Attribute("start_sector")?.Value ?? "0";
                        var numSectorsStr = program.Attribute("num_partition_sectors")?.Value ?? "0";
                        
                        if (!int.TryParse(ppnStr, out int lun)) continue;
                        if (!ulong.TryParse(startSectorStr, out ulong startSector)) continue;
                        if (!ulong.TryParse(numSectorsStr, out ulong numSectors)) continue;
                        
                        gptPartitions.Add((new PartitionXmlInfo
                        {
                            label = label,
                            filename = filename,
                            physicalPartitionNumber = lun,
                            startSector = startSector,
                            numPartitionSectors = numSectors
                        }, xmlPath));
                    }
                }
                catch (Exception ex)
                {
                    // Log rather than swallow: a single GPT XML parse failure would miss flashing the corresponding partition
                    try
                    {
                        var logFile = Path.Combine(workDir, "flash_full_log.txt");
                        await File.AppendAllTextAsync(logFile, $"\n[EDL] GPT XML 解析失败: {xmlPath} :: {ex.Message}");
                    }
                    catch { }
                }
            }
            
            foreach (var (partition, xmlPath) in gptPartitions)
            {
                if (cancellationToken.IsCancellationRequested) return false;
                
                var lun = partition.physicalPartitionNumber;
                
                string? gptFilePath = null;
                string gptFilename;
                
                if (mode == OplusRwMode.GptMain1 || mode == OplusRwMode.GptMain2)
                {
                    var gptmainPath = Path.Combine(searchPath, $"gptmain{lun}.bin");
                    var gptBackupPath = Path.Combine(searchPath, $"gpt_backup{lun}.bin");
                    
                    if (File.Exists(gptmainPath))
                    {
                        gptFilePath = gptmainPath;
                        gptFilename = $"gptmain{lun}.bin";
                    }
                    else if (File.Exists(gptBackupPath))
                    {
                        gptFilePath = gptBackupPath;
                        gptFilename = $"gpt_backup{lun}.bin";
                        onLine?.Invoke($"[Info] gptmain{lun}.bin not found, using gpt_backup{lun}.bin");
                    }
                    else
                    {
                        var origPath = Path.Combine(searchPath, partition.filename);
                        if (File.Exists(origPath))
                        {
                            gptFilePath = origPath;
                            gptFilename = partition.filename;
                        }
                        else
                        {
                            onLine?.Invoke($"[Skip] GPT file not found for LUN {lun}");
                            continue;
                        }
                    }
                }
                else
                {
                    var gptBackupPath = Path.Combine(searchPath, $"gpt_backup{lun}.bin");
                    var gptmainPath = Path.Combine(searchPath, $"gptmain{lun}.bin");
                    
                    if (File.Exists(gptBackupPath))
                    {
                        gptFilePath = gptBackupPath;
                        gptFilename = $"gpt_backup{lun}.bin";
                    }
                    else if (File.Exists(gptmainPath))
                    {
                        gptFilePath = gptmainPath;
                        gptFilename = $"gptmain{lun}.bin";
                    }
                    else
                    {
                        var origPath = Path.Combine(searchPath, partition.filename);
                        if (File.Exists(origPath))
                        {
                            gptFilePath = origPath;
                            gptFilename = partition.filename;
                        }
                        else
                        {
                            onLine?.Invoke($"[Skip] GPT file not found for LUN {lun}");
                            continue;
                        }
                    }
                }
                
                onLine?.Invoke($"Flashing GPT: {partition.label} LUN{lun} ({gptFilename})");
                
                string spoofFilename;
                string spoofLabel;
                
                if (mode == OplusRwMode.GptBackup)
                {
                    spoofFilename = $"gpt_backup{lun}.bin";
                    spoofLabel = "BackupGPT";
                }
                else
                {
                    spoofFilename = $"gptmain{lun}.bin";
                    spoofLabel = "PrimaryGPT";
                }
                
                var spoofFilePath = Path.Combine(workDir, spoofFilename);
                try
                {
                    File.Copy(gptFilePath, spoofFilePath, true);
                }
                catch (Exception ex)
                {
                    onLine?.Invoke($"[Error] Failed to copy GPT file: {ex.Message}");
                    return false;
                }
                
                var fileSize = new FileInfo(gptFilePath).Length;
                var numSectors = (fileSize + sectorSize - 1) / sectorSize;
                
                var xmlContent = $"<?xml version=\"1.0\" ?><data>" +
                    $"<program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" " +
                    $"filename=\"{spoofFilename}\" " +
                    $"label=\"{spoofLabel}\" " +
                    $"num_partition_sectors=\"{numSectors}\" " +
                    $"physical_partition_number=\"{lun}\" " +
                    $"sparse=\"false\" " +
                    $"start_sector=\"{partition.startSector}\" />" +
                    $"</data>";
                
                var tempXmlPath = Path.Combine(workDir, $"gpt_{lun}_{Guid.NewGuid():N}.xml");
                await File.WriteAllTextAsync(tempXmlPath, xmlContent, cancellationToken);
                
                var rwmodeArg = string.IsNullOrEmpty(rwmodeParam) ? "" : $"--special_rw_mode={rwmodeParam}";
                var args = $"--port=\"{device}\" --memoryname={StorageType} " +
                    $"--search_path=\"{workDir}\" " +
                    $"--sendxml=\"{tempXmlPath}\" " +
                    $"--mainoutputdir=\"{workDir}\" " +
                    $"--skip_configure --showpercentagecomplete {rwmodeArg} --noprompt";
                
                var res = await ProcessRunner.RunAsync(fhLoader, args, workDir, onLine, onPercent,
                    cancellationToken: cancellationToken);

                try { File.Delete(tempXmlPath); } catch { }
                try { File.Delete(spoofFilePath); } catch { }
                
                if (res.Item1 != 0)
                {
                    onLine?.Invoke($"[Error] Failed to flash GPT LUN{lun}");
                    return false;
                }
            }
            
            return true;
        }

        private async Task<bool> FlashSliceAsync(
            string fhLoader,
            string device,
            string workDir,
            string searchPath,
            string sourceFilePath,
            PartitionSlice slice,
            int sectorSize,
            string rwmodeParam,
            CancellationToken cancellationToken)
        {
            var spoofFilePath = Path.Combine(workDir, slice.Filename);
            long remaining = slice.ByteSize;
            
            try
            {
                using (var sourceStream = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var destStream = new FileStream(spoofFilePath, FileMode.Create, FileAccess.Write))
                {
                    sourceStream.Seek(slice.FileOffset, SeekOrigin.Begin);
                    var buffer = new byte[1024 * 1024]; 
                    while (remaining > 0)
                    {
                        var toRead = (int)Math.Min(buffer.Length, remaining);
                        var read = await sourceStream.ReadAsync(buffer, 0, toRead, cancellationToken);
                        if (read == 0) break;
                        await destStream.WriteAsync(buffer, 0, read, cancellationToken);
                        remaining -= read;
                    }
                }

                if (remaining > 0)
                {
                    onLine?.Invoke($"[Error] Source truncated for slice {slice.Label}: expected {slice.ByteSize} bytes, read {slice.ByteSize - remaining}.");
                    if (File.Exists(spoofFilePath)) File.Delete(spoofFilePath);
                    return false;
                }
            }
            catch (Exception ex)
            {
                onLine?.Invoke($"[Error] Failed to extract slice: {ex.Message}");
                return false;
            }
            
            var xmlContent = $"<?xml version=\"1.0\" ?><data>" +
                $"<program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" " +
                $"filename=\"{slice.Filename}\" " +
                $"label=\"{slice.Label}\" " +
                $"num_partition_sectors=\"{slice.NumSectors}\" " +
                $"physical_partition_number=\"{slice.PhysicalPartitionNumber}\" " +
                $"sparse=\"false\" " +
                $"start_sector=\"{slice.StartSector}\" />" +
                $"</data>";
            
            var xmlPath = Path.Combine(workDir, $"slice_{slice.StartSector}_{Guid.NewGuid():N}.xml");
            await File.WriteAllTextAsync(xmlPath, xmlContent, cancellationToken);
            
            var rwmodeArg = string.IsNullOrEmpty(rwmodeParam) ? "" : $"--special_rw_mode={rwmodeParam}";
            var args = $"--port=\"{device}\" --memoryname={StorageType} " +
                $"--search_path=\"{workDir}\" " +
                $"--sendxml=\"{xmlPath}\" " +
                $"--mainoutputdir=\"{workDir}\" " +
                $"--skip_configure --showpercentagecomplete {rwmodeArg} --noprompt";
            
            var res = await ProcessRunner.RunAsync(fhLoader, args, workDir, onLine, onPercent,
                cancellationToken: cancellationToken);

            try { File.Delete(xmlPath); } catch { }
            try { File.Delete(spoofFilePath); } catch { }
            
            return res.Item1 == 0;
        }
    }
}
