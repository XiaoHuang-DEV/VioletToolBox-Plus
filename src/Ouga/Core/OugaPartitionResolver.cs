using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace WpfApp1.Ouga
{
    /// <summary>
    /// Resolves a package image name to the partition name the device actually
    /// exposes, mirroring the upstream Ouga flash model:
    ///  - `getvar all` supplies the real partition table (`partition-size:` lines);
    ///  - a `_a`/`_b` suffix on the image file is only a source-name detail, the write
    ///    target always follows the current slot;
    ///  - a base name that has `_a`/`_b` on the device is slotted, otherwise it is
    ///    slotless;
    ///  - an image whose target does not exist is rejected before any write instead
    ///    of being sent to fastboot blindly.
    /// Pure: no process or file access, so the rules are directly testable.
    /// </summary>
    public static class OugaPartitionResolver
    {
        public const string SlotA = "a";
        public const string SlotB = "b";

        private static readonly Regex PartitionSizeLine = new(
            @"partition-size:(?<name>[A-Za-z0-9_.\-]+)\s*:",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ImageSlotSuffix = new(
            @"_(?<slot>[ab])$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Strips a trailing `_a`/`_b` from an image or partition name.</summary>
        public static string NormalizeBaseName(string imageName)
        {
            if (string.IsNullOrWhiteSpace(imageName))
                throw new ArgumentException("分区名不能为空", nameof(imageName));

            var name = imageName.Trim();
            var extension = Path.GetExtension(name);
            if (extension is ".img" or ".bin" or ".raw")
                name = Path.GetFileNameWithoutExtension(name);
            var match = ImageSlotSuffix.Match(name);
            return match.Success ? name[..match.Index] : name;
        }

        /// <summary>Collects every partition name reported by `fastboot getvar all`.</summary>
        public static HashSet<string> ParsePartitionNames(string? getvarAll)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(getvarAll)) return names;

            foreach (Match match in PartitionSizeLine.Matches(getvarAll))
                names.Add(match.Groups["name"].Value);
            return names;
        }

        /// <summary>True when the device exposes either slot of the base partition.</summary>
        public static bool HasSlotPair(string baseName, IReadOnlySet<string> available)
        {
            if (string.IsNullOrWhiteSpace(baseName) || available == null) return false;
            return available.Contains(baseName + "_a") || available.Contains(baseName + "_b");
        }

        /// <summary>
        /// Resolves the write target. Throws when the device does not expose the
        /// partition, so a wrong slot or a missing partition never reaches fastboot.
        /// </summary>
        public static OugaTargetPartition Resolve(
            string imageName,
            string slot,
            IReadOnlySet<string> available)
        {
            ArgumentNullException.ThrowIfNull(available);
            var normalizedSlot = (slot ?? "").Trim().TrimStart('_').ToLowerInvariant();
            if (normalizedSlot is not (SlotA or SlotB))
                throw new InvalidOperationException("目标槽位必须为 a 或 b");

            var baseName = NormalizeBaseName(imageName);
            if (HasSlotPair(baseName, available))
            {
                var target = $"{baseName}_{normalizedSlot}";
                if (!available.Contains(target))
                    throw new InvalidOperationException(
                        $"设备分区表中不存在目标分区: {target}（当前槽位 {normalizedSlot}）");
                return new OugaTargetPartition(baseName, target, false);
            }

            if (available.Contains(baseName))
                return new OugaTargetPartition(baseName, baseName, true);

            throw new InvalidOperationException(
                $"设备分区表中不存在目标分区: {baseName}（也未找到 {baseName}_a/_b）");
        }

        /// <summary>COW snapshot partitions reported by `getvar all`; they must be deleted before fastbootd writes.</summary>
        public static IReadOnlyList<string> ParseCowPartitions(string? getvarAll)
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(getvarAll)) return names;

            foreach (Match match in PartitionSizeLine.Matches(getvarAll))
            {
                var name = match.Groups["name"].Value;
                if (name.Contains("cow", StringComparison.OrdinalIgnoreCase))
                    names.Add(name);
            }
            return names;
        }

        /// <summary>
        /// Qualcomm modem images carry both slots in one file: the first half is
        /// `modem_a`, the remainder is `modem_b`. An odd byte goes to the second half.
        /// </summary>
        public static (long FirstHalf, long SecondHalf) SplitModemHalves(long totalLength)
        {
            if (totalLength < 2)
                throw new InvalidOperationException("modem 镜像过小，无法按槽拆分");
            var first = totalLength / 2;
            return (first, totalLength - first);
        }
    }

    /// <summary>Resolved write target for one package image.</summary>
    public sealed record OugaTargetPartition(string BaseName, string TargetName, bool IsSlotless);
}
