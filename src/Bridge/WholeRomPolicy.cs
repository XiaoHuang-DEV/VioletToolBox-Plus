using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Pure strategy for a whole-ROM flash package: decide which package partitions are
    /// accepted, which protected partitions are skipped, and which are rejected outright.
    /// This is a narrow skip/reject layer on top of the dedicated flash bridges; it does
    /// not replace the per-partition write guard used by single-partition operations.
    /// </summary>
    public static class WholeRomPolicy
    {
        // Partitions that hold irreplaceable device state and are never overwritten during
        // a whole-ROM flash. Matching is case-insensitive and ignores the _a/_b slot suffix.
        private static readonly HashSet<string> NeverWritePartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "persist", "nvdata", "nvdata2", "modemst1", "modemst2", "fsg", "fsc",
            "sec", "frp", "frp_bak", "devinfo", "apdp", "msadp"
        };

        private static readonly HashSet<string> CriticalPartitions = new(StringComparer.OrdinalIgnoreCase)
        {
            "boot", "init_boot", "vendor_boot", "dtbo", "recovery", "vbmeta", "vbmeta_system",
            "vbmeta_vendor", "super", "system", "system_ext", "vendor", "product", "odm", "abl", "xbl"
        };

        public enum Verdict
        {
            Accepted,
            Skipped,
            Rejected
        }

        public sealed record Decision(
            string Partition,
            Verdict Verdict,
            string Reason,
            ulong ImageSize,
            ulong Capacity);

        public sealed record Evaluation(
            IReadOnlyList<Decision> Decisions,
            IReadOnlyList<string> SkippedPartitions,
            bool Blocked,
            string? RejectReason);

        /// <summary>Returns whether the partition name matches the protected skip list.</summary>
        public static bool IsNeverWrite(string? partition) =>
            NeverWritePartitions.Contains(BaseName(partition));

        /// <summary>
        /// Evaluates every package partition against the reported device capacities.
        /// Unknown partitions are rejected (never silently skipped); protected partitions
        /// are skipped and collected; oversized images are rejected.
        /// </summary>
        public static Evaluation Evaluate(
            IReadOnlyList<(string Name, ulong ImageSize)> packagePartitions,
            IReadOnlyDictionary<string, ulong> deviceCapacities)
        {
            var decisions = new List<Decision>();
            var skipped = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (packagePartitions is null || packagePartitions.Count == 0)
            {
                return new Evaluation(decisions, skipped, true, "整包分区列表为空，拒绝刷写");
            }

            foreach (var (rawName, imageSize) in packagePartitions)
            {
                var name = (rawName ?? string.Empty).Trim();
                if (name.Length == 0)
                {
                    decisions.Add(new Decision(name, Verdict.Rejected, "整包分区名称为空，拒绝刷写", imageSize, 0));
                    continue;
                }
                if (IsGptEntry(name))
                {
                    decisions.Add(new Decision(name, Verdict.Rejected,
                        $"分区 {name} 属于 GPT 表条目，整包策略不允许作为普通镜像写入", imageSize, 0));
                    continue;
                }
                if (!seen.Add(name))
                {
                    decisions.Add(new Decision(name, Verdict.Rejected,
                        $"分区 {name} 在整包中重复出现，拒绝刷写", imageSize, 0));
                    continue;
                }
                if (IsCriticalPartition(name) && imageSize == 0)
                {
                    decisions.Add(new Decision(name, Verdict.Rejected,
                        $"关键分区 {name} 的镜像为空（0 字节），拒绝刷写", imageSize, 0));
                    continue;
                }
                if (IsNeverWrite(name))
                {
                    decisions.Add(new Decision(name, Verdict.Skipped, "受保护分区，整包策略跳过", imageSize, 0));
                    if (!skipped.Contains(name, StringComparer.OrdinalIgnoreCase)) skipped.Add(name);
                    continue;
                }

                if (!TryGetCapacity(deviceCapacities, name, out var capacity))
                {
                    decisions.Add(new Decision(name, Verdict.Rejected,
                        $"分区 {name} 不存在于设备分区表，拒绝整包刷写", imageSize, 0));
                    continue;
                }

                if (imageSize > capacity)
                {
                    decisions.Add(new Decision(name, Verdict.Rejected,
                        $"镜像 {imageSize} 字节超过分区 {name} 容量 {capacity} 字节，拒绝刷写", imageSize, capacity));
                    continue;
                }

                decisions.Add(new Decision(name, Verdict.Accepted, string.Empty, imageSize, capacity));
            }

            var rejected = decisions.Where(d => d.Verdict == Verdict.Rejected).ToList();
            var rejectReason = rejected.Count > 0
                ? "整包策略拒绝：" + string.Join("；", rejected.Select(d => d.Reason))
                : null;

            return new Evaluation(decisions, skipped, rejected.Count > 0, rejectReason);
        }

        private static bool IsGptEntry(string name) =>
            Regex.IsMatch(name, @"^(PrimaryGPT|BackupGPT|gpt_main\w*|gpt_boot\w*|gpt_backup\w*)$", RegexOptions.IgnoreCase);

        private static bool IsCriticalPartition(string name)
        {
            var baseName = BaseName(name);
            return CriticalPartitions.Contains(baseName);
        }

        private static bool TryGetCapacity(
            IReadOnlyDictionary<string, ulong> capacities, string name, out ulong capacity)
        {
            if (capacities is not null && capacities.TryGetValue(name, out capacity)) return true;

            var targetBase = BaseName(name);
            foreach (var entry in capacities ?? new Dictionary<string, ulong>())
            {
                if (string.Equals(BaseName(entry.Key), targetBase, StringComparison.OrdinalIgnoreCase))
                {
                    capacity = entry.Value;
                    return true;
                }
            }

            capacity = 0;
            return false;
        }

        private static string BaseName(string? partition)
        {
            var trimmed = (partition ?? string.Empty).Trim();
            var slot = Regex.Match(trimmed, @"_[ab]$", RegexOptions.IgnoreCase);
            return slot.Success ? trimmed[..slot.Index] : trimmed;
        }
    }
}
