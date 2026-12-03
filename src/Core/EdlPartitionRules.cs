using System;
using System.Collections.Generic;

namespace VioletToolBox.Core
{
    /// <summary>
    /// Pure validation rules shared by EDL bridge parsing and backup reads.
    /// Kept free of WPF/process dependencies so they can be unit-tested.
    /// </summary>
    public static class EdlPartitionRules
    {
        public const int MaxUfsLun = 12;
        public const int MaxEmmcLun = 0;

        public static int ValidateLun(int lun, int maxLun, string partitionName)
        {
            if (lun < 0 || lun > maxLun)
                throw new InvalidOperationException(
                    $"Partition {partitionName} LUN {lun} is outside the allowed range 0..{maxLun}.");
            return lun;
        }

        public static ulong MaxSizeBytes(ulong firstLba, ulong lastLba, int sectorSize, string partitionName)
        {
            if (sectorSize <= 0)
                throw new InvalidOperationException("Sector size must be greater than zero.");
            if (lastLba < firstLba)
                throw new InvalidOperationException(
                    $"Partition {partitionName} end LBA is smaller than start LBA ({firstLba}-{lastLba}).");

            var rangeSectors = lastLba - firstLba + 1;
            if (rangeSectors == 0)
                throw new InvalidOperationException($"Partition {partitionName} LBA range is empty.");
            if (rangeSectors > ulong.MaxValue / (ulong)sectorSize)
                throw new InvalidOperationException($"Partition {partitionName} LBA range is too large.");

            return rangeSectors * (ulong)sectorSize;
        }

        public static ulong SectorCount(ulong sizeBytes, int sectorSize)
        {
            if (sectorSize <= 0)
                throw new InvalidOperationException("Sector size must be greater than zero.");
            return sizeBytes / (ulong)sectorSize + (sizeBytes % (ulong)sectorSize == 0 ? 0UL : 1UL);
        }
    }

    /// <summary>
    /// Fail-closed classification for EDL LUN formatting. A LUN format erases partition
    /// headers and the primary/backup GPT, so LUN0 is always rejected, and a non-zero LUN
    /// passes only when every entry belongs to the data/state partition class.
    /// </summary>
    public static class FormatLunRules
    {
        private static readonly HashSet<string> GptTableEntryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "primarygpt", "backupgpt", "gpt", "gpt_main", "gpt_backup"
        };

        private static readonly HashSet<string> CriticalEntryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            // Dynamic containers and system images
            "super", "system", "system_ext", "vendor", "vendor_dlkm", "system_dlkm", "odm", "odm_dlkm", "product",
            // GPT / boot chain
            "gpt", "gpt_main", "gpt_backup", "abl", "abl_a", "abl_b", "xbl", "xbl_a", "xbl_b", "xbl_config",
            "lk", "sml", "sdi", "uefi", "tz", "hyp", "pmic", "rpm", "sec", "bootctrl",
            // Modem / security / boot images
            "modem", "dtbo", "dts", "vbmeta", "vbmeta_system", "vbmeta_vendor", "preloader", "sbl1",
            "devcfg", "keymaster", "storsec", "qupfw", "mdtp", "splash", "logfs", "apdp", "msadp",
            "dsp", "cp_eng", "multiimgoem", "oem", "limits", "battery", "devinfo", "frp_bak",
            "boot", "init_boot", "vendor_boot", "recovery", "cust", "dtb", "dtbdump", "ramdisk",
            // Irreplaceable calibration / security state: once erased or reformatted these
            // cannot be rebuilt from the firmware, so a LUN carrying them must not be formatted.
            "persist", "sns", "secdata"
        };

        private static readonly HashSet<string> DataStateEntryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "userdata", "metadata", "cache", "misc", "ddr", "resize",
            // frp holds only the factory-reset-protection lock flag; clearing it is the intended
            // outcome of a full data wipe and the flag is rewritten during account setup. It stays
            // eligible solely on a data-only LUN; the FORMAT-LUN{n} confirm word is still required.
            "frp"
        };

        public static bool IsGptTableEntry(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var trimmed = name.Trim();
            return GptTableEntryNames.Contains(trimmed)
                || trimmed.StartsWith("primarygpt", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("backupgpt", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("gpt_main", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("gpt_backup", StringComparison.OrdinalIgnoreCase);
        }

        public static string? TryGetReservedLunReason(int lun) =>
            lun <= 0
                ? "LUN0 承载主备 GPT 分区表与引导链，禁止格式化。"
                : null;

        public static string? RejectionReason(int lun, IReadOnlyList<string>? entryNames)
        {
            var reserved = TryGetReservedLunReason(lun);
            if (reserved != null) return reserved;

            if (entryNames == null || entryNames.Count == 0)
                return $"分区表中未识别到 LUN{lun} 条目，拒绝盲格式化。";

            foreach (var rawName in entryNames)
            {
                var name = (rawName ?? string.Empty).Trim();
                if (IsGptTableEntry(name))
                    return $"条目 {name} 为 GPT/主备分区表，格式化会清除分区表，已拒绝。";
                if (CriticalEntryNames.Contains(name))
                    return $"条目 {name} 为关键引导/动态/基带分区，禁止格式化，已拒绝。";
                if (!DataStateEntryNames.Contains(name))
                    return $"条目 {name} 不属于可格式化的数据/状态分区类别，按 fail-closed 拒绝。";
            }

            return null;
        }
    }
}
