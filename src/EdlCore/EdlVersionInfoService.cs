using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Edl;
using Yu.Modular.Qualcomm.Firehose.Parsers;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Reads build.prop metadata directly from physical partitions or from the
    /// logical partitions inside super. The byte reader is backed by raw EDL
    /// sector reads, so only the ext4/erofs metadata and build.prop blocks are
    /// transferred instead of the whole partition image.
    /// </summary>
    public sealed class EdlVersionInfoService
    {
        private const int MaxVersionPartitions = 7;
        private readonly EdlService _service;
        private readonly string _port;
        private readonly string _rwMode;
        private readonly Action<string, string> _log;
        private readonly int _sectorSize;

        public EdlVersionInfoService(
            EdlService service,
            string port,
            string rwMode,
            Action<string, string> log)
        {
            _service = service;
            _port = port;
            _rwMode = rwMode;
            _log = log;
            _sectorSize = service.StorageType == "emmc" ? 512 : 4096;
        }

        public async Task<BuildPropResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            var table = await _service.ReadPartitionTableAsync(_port, _rwMode, cancellationToken);
            if (table == null || table.Count == 0)
                throw new InvalidOperationException("读取设备分区表失败，无法读取版本信息。");

            var superPartition = table.FirstOrDefault(part =>
                    part.Name.Equals("super", StringComparison.OrdinalIgnoreCase))
                ?? table.FirstOrDefault(part =>
                    part.Name.Equals("super_a", StringComparison.OrdinalIgnoreCase));

            BuildPropResult result;
            if (superPartition != null)
            {
                _log("info", "解析 super 动态分区元数据...");
                var reader = CreatePartitionReader(superPartition, cancellationToken);
                var parser = new EdlBuildPropReader();
                result = parser.ReadFromSuper(
                    reader,
                    status => _log("info", "[VersionInfo] " + status),
                    (completed, total) =>
                    {
                        var percent = total <= 0
                            ? 10
                            : 10 + completed * 90.0 / total;
                        _service.ReportProgress((int)Math.Round(percent));
                    });
            }
            else
            {
                result = new BuildPropResult();
                var versionPartitions = table
                    .Where(part => IsVersionPartition(part.Name))
                    .OrderBy(part => PartitionPriority(part.Name))
                    .Take(MaxVersionPartitions)
                    .ToList();
                if (versionPartitions.Count == 0)
                    throw new InvalidOperationException("设备上未找到可读取版本信息的系统分区。");

                var parser = new EdlBuildPropReader();
                for (var index = 0; index < versionPartitions.Count; index++)
                {
                    var partition = versionPartitions[index];
                    _log("info", $"解析 {partition.Name} 版本信息...");
                    try
                    {
                        parser.ReadFromPhysical(
                            result,
                            partition.Name,
                            CreatePartitionReader(partition, cancellationToken),
                            status => _log("info", "[VersionInfo] " + status));
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException
                        or EndOfStreamException or ArgumentOutOfRangeException or OverflowException)
                    {
                        _log("warn", $"分区 {partition.Name} 损坏或格式不支持，已跳过: {ex.Message}");
                    }
                    _service.ReportProgress((int)Math.Round((index + 1) * 100.0 / versionPartitions.Count));
                }
            }

            if (result.Properties.Count == 0)
                throw new InvalidOperationException("未能从设备分区中读取到 build.prop。");

            LogSummary(result);
            _service.ReportProgress(100);
            return result;
        }

        private CachedByteReader CreatePartitionReader(PartitionEntry partition, CancellationToken cancellationToken)
        {
            return new CachedByteReader(
                (offset, length) => ReadAbsoluteBytes(partition, offset, length, cancellationToken),
                _sectorSize);
        }

        private byte[]? ReadAbsoluteBytes(
            PartitionEntry partition,
            long byteOffset,
            int byteLength,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (byteOffset < 0 || byteLength < 0)
                return null;
            if (byteLength == 0)
                return Array.Empty<byte>();

            var startSector = checked((long)partition.FirstLBA);
            var firstSector = startSector + byteOffset / _sectorSize;
            var lastSector = startSector +
                             checked((byteOffset + byteLength - 1)) / _sectorSize;
            if (!EdlBounds.IsWithinPartition(
                    firstSector, lastSector, partition.FirstLBA, partition.LastLBA))
                return null;

            var sectorCount = checked((ulong)(lastSector - firstSector + 1));
            var data = _service
                .ReadSectorRangeAsync(_port, partition.Lun, checked((ulong)firstSector), sectorCount, _rwMode, cancellationToken)
                .GetAwaiter()
                .GetResult();
            if (data == null || data.Length < byteLength)
                return null;

            var sourceOffset = (int)(byteOffset % _sectorSize);
            if (sourceOffset + byteLength > data.Length)
                return null;

            var result = new byte[byteLength];
            Buffer.BlockCopy(data, sourceOffset, result, 0, byteLength);
            return result;
        }

        private void LogSummary(BuildPropResult result)
        {
            var brand = result.Get(
                "ro.product.brand",
                "ro.product.odm.brand",
                "ro.product.vendor.brand");
            var marketName = result.Get(
                "ro.vendor.oplus.market.enname",
                "ro.vendor.oplus.market.name",
                "ro.config.marketing_name");
            var model = result.Get(
                "ro.product.model",
                "ro.product.odm.model",
                "ro.product.vendor.model");
            var device = result.Get(
                "ro.product.device",
                "ro.product.odm.device",
                "ro.vendor.product.device.oem");
            var project = result.Get(
                "ro.separate.soft",
                "ro.vendor.product.oem");
            var platform = result.Get(
                "ro.board.platform",
                "ro.product.oplus.cpuinfo");
            var android = result.Get(
                "ro.build.version.release",
                "ro.product.build.version.release",
                "ro.build.version.release_or_codename");
            var systemVersion = result.Get(
                "ro.build.display.id.show",
                "ro.build.display.id",
                "ro.build.version.oplusrom",
                "ro.build.version.oplusrom.display");
            var ota = result.Get(
                "ro.build.version.ota",
                "ro.build.display.ota");
            var securityPatch = result.Get(
                "ro.build.version.security_patch",
                "ro.vendor.build.security_patch");
            var region = result.Get(
                "ro.vendor.oplus.regionmark",
                "ro.oplus.image.system_ext.area");
            var buildDate = result.Get(
                "ro.build.date",
                "ro.product.build.date",
                "ro.system.build.date");
            var fingerprint = result.Get(
                "ro.build.fingerprint",
                "ro.product.build.fingerprint",
                "ro.system.build.fingerprint",
                "ro.vendor.build.fingerprint");

            var summary = JoinValues(" · ", marketName, model);
            if (!string.IsNullOrWhiteSpace(summary))
                _log("info", $"__EDL_VERSION_HEADER__|{summary}");
            LogRow("品牌", brand);
            LogRow("代号", JoinValues(" · ", device, Prefix("项目", project)));
            LogRow("平台", platform);
            LogRow("Android", JoinValues(
                " · ",
                android,
                result.FileSystems.Count > 0
                    ? string.Join(" / ", result.FileSystems.OrderBy(item => item))
                    : null));
            LogRow("系统版本", systemVersion);
            LogRow("OTA版本", ota);
            LogRow("安全补丁", securityPatch);
            LogRow("地区", region);
            LogRow("编译日期", buildDate);
            LogRow("系统指纹", fingerprint);
            _log("success", "__EDL_VERSION_DONE__");
        }

        private void LogRow(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                _log("info", $"__EDL_VERSION_ROW__|{name}|{value}");
        }

        private static string? Prefix(string label, string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : $"{label} {value}";
        }

        private static string JoinValues(string separator, params string?[] values)
        {
            return string.Join(
                separator,
                values.Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        private static readonly string[] VersionPartitions =
        {
            "my_manifest", "odm", "my_product", "vendor",
            "product", "system_ext", "system"
        };

        private static bool IsVersionPartition(string name)
        {
            var baseName = NormalizePartitionName(name);
            return VersionPartitions.Any(item =>
                item.Equals(baseName, StringComparison.OrdinalIgnoreCase));
        }

        private static int PartitionPriority(string name)
        {
            var baseName = NormalizePartitionName(name);
            var index = Array.FindIndex(
                VersionPartitions,
                item => item.Equals(baseName, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : VersionPartitions.Length;
        }

        private static string NormalizePartitionName(string name)
        {
            if (name.EndsWith("_a", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
                return name[..^2];
            return name;
        }
    }
}
