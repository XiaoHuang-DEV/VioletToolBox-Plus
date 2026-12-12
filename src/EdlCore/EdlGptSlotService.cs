using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Reads and switches the Android A/B slot flags stored in the primary GPT
    /// entries. Qualcomm bootloaders encode the active slot in the upper nibble
    /// of the GPT attributes for boot_a/boot_b (and fall back to other _a/_b
    /// pairs when boot is absent).
    /// </summary>
    public sealed class EdlGptSlotService
    {
        private const int GptReadSectors = 256;
        private const ulong GptPrimaryStartSector = 0;
        private const int MaxUfsLun = 12;
        private const int MaxEntryCount = 4096;
        private const int MaxEntrySize = 4096;

        private readonly EdlService _service;
        private readonly string _port;
        private readonly string _rwMode;
        private readonly Action<string, string> _log;
        private readonly int _sectorSize;

        /// <summary>Per-LUN transaction outcome from the most recent slot switch.</summary>
        public IReadOnlyList<GptSlotTransactionResult>? LastResults { get; private set; }

        public EdlGptSlotService(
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

        public async Task<string> ReadCurrentSlotAsync(CancellationToken cancellationToken = default)
        {
            var images = await ReadSlotGptImagesAsync(cancellationToken);
            if (images.Count == 0)
                throw new InvalidOperationException("未在 GPT 中识别到 A/B 槽位信息。");

            var slots = images
                .Select(image => image.DetectedSlot)
                .Where(slot => !string.IsNullOrEmpty(slot))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (slots.Count == 0)
                throw new InvalidOperationException("未在 GPT 中识别到 A/B 槽位信息。");
            if (slots.Count > 1)
                throw new InvalidOperationException("各 LUN 的当前槽位不一致，已停止读取。");

            var current = slots[0]!.ToLowerInvariant();
            _log("info", $"当前槽位: {current.ToUpperInvariant()}");
            return current;
        }

        public async Task<string> SwitchSlotAsync(string targetSlot, CancellationToken cancellationToken = default)
        {
            var normalizedTarget = (targetSlot ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizedTarget != "a" && normalizedTarget != "b")
                throw new InvalidOperationException("目标槽位只能是 A 或 B。");

            var images = await ReadSlotGptImagesAsync(cancellationToken);
            if (images.Count == 0)
                throw new InvalidOperationException("未在 GPT 中识别到 A/B 槽位信息。");

            var slots = images
                .Select(image => image.DetectedSlot)
                .Where(slot => !string.IsNullOrEmpty(slot))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (slots.Count > 1)
                throw new InvalidOperationException("各 LUN 的当前槽位不一致，已停止切换。");

            var currentSlot = slots.FirstOrDefault()?.ToLowerInvariant() ?? string.Empty;
            if (!string.IsNullOrEmpty(currentSlot))
                _log("info", $"当前槽位: {currentSlot.ToUpperInvariant()}");
            if (currentSlot == normalizedTarget)
            {
                _log("info", $"当前已经是槽位 {normalizedTarget.ToUpperInvariant()}，无需切换。");
                return currentSlot;
            }

            var switchable = images.Where(image => image.HasSlotPairs).ToList();
            if (switchable.Count == 0)
                throw new InvalidOperationException("GPT 中不存在完整的 A/B 分区对，无法切换。");

            var primaryOriginals = new Dictionary<int, byte[]>();
            foreach (var image in switchable)
            {
                primaryOriginals[image.Lun] = (byte[])image.Image.Clone();

                var changedPairs = SwitchPrimaryGptSlot(image.Image, image.SectorSize, normalizedTarget);
                if (changedPairs <= 0)
                    throw new InvalidOperationException($"LUN{image.Lun} 未修改任何 A/B 分区条目。");

                var verifySlot = DetectSlotFromPrimaryGpt(
                    image.Image,
                    image.SectorSize,
                    out _,
                    out var verifyConflict);
                if (verifyConflict ||
                    !string.Equals(verifySlot, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"LUN{image.Lun} 修改后的 GPT 槽位校验失败。");
                }
                if (!ValidatePrimaryGptCrc(image.Image, image.SectorSize, out var crcError))
                    throw new InvalidOperationException($"LUN{image.Lun}: {crcError}");

                _log("info", $"修改 LUN{image.Lun} GPT...OK");
            }

            // Retain the untouched backup table bytes before any write so a failed
            // or corrupted switch can restore both primary and backup byte-for-byte.
            var backupSnapshots = new Dictionary<int, GptBackupSnapshot?>();
            foreach (var image in switchable)
            {
                backupSnapshots[image.Lun] = await TryCaptureBackupSnapshotAsync(image, cancellationToken);
            }

            _log("info", "写入修改后的 GPT...");
            var outcomes = new Dictionary<int, GptWriteOutcome>();
            foreach (var image in switchable)
            {
                GptWriteOutcome outcome;
                try
                {
                    var primaryWritten = await _service.WriteRawImageAsync(
                        _port,
                        image.Lun,
                        GptPrimaryStartSector,
                        image.Image,
                        _rwMode,
                        cancellationToken);
                    if (primaryWritten)
                        _log("success", $"LUN{image.Lun} 主 GPT 写入完成");
                    else
                        _log("error", $"LUN{image.Lun} 主 GPT 写入失败");

                    var mirrorState = primaryWritten
                        ? await TryMirrorBackupGptAsync(image, cancellationToken)
                        : BackupMirrorState.None;
                    var backupWritten = mirrorState != BackupMirrorState.None;
                    var backupEntriesWritten = mirrorState != BackupMirrorState.None;
                    var backupHeaderWritten = mirrorState == BackupMirrorState.Complete;

                    var primaryCrcValid = primaryWritten &&
                        await VerifyPrimaryCrcAsync(image, cancellationToken);
                    var snapshot = backupSnapshots[image.Lun];
                    var backupCrcValid = backupWritten && snapshot != null &&
                        await VerifyBackupCrcAsync(image, snapshot, cancellationToken);

                    outcome = new GptWriteOutcome(
                        primaryWritten, backupWritten, primaryCrcValid, backupCrcValid,
                        backupEntriesWritten, backupHeaderWritten);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Any failure inside this LUN must still reach the rollback pass below:
                    // the primary table may already be on disk. Report the primary as written
                    // so the planner restores it from the pre-write snapshot instead of
                    // assuming the sectors were left untouched.
                    _log("error", $"LUN{image.Lun} GPT 写入中断：{ex.Message}");
                    outcome = new GptWriteOutcome(true, false, false, false, false, false);
                }

                outcomes[image.Lun] = outcome;
            }

            var results = new List<GptSlotTransactionResult>();
            foreach (var image in switchable)
            {
                var snapshot = backupSnapshots[image.Lun];
                var original = new GptGptOriginal(
                    image.Lun,
                    primaryOriginals[image.Lun],
                    GptPrimaryStartSector,
                    snapshot?.Header ?? Array.Empty<byte>(),
                    snapshot?.HeaderLba ?? 0UL,
                    snapshot?.Entries ?? Array.Empty<byte>(),
                    snapshot?.EntryLba ?? 0UL);

                var plan = GptSlotTransaction.Plan(original, outcomes[image.Lun]);
                if (plan.NeedsRollback)
                {
                    await ExecuteRollbackAsync(plan, image, cancellationToken);
                    _log(plan.RollbackFailed ? "error" : "warn",
                        $"LUN{image.Lun} 切换未完成，已按快照回滚：{plan.Detail}");
                }
                results.Add(plan);
            }

            LastResults = results;

            if (results.Any(result => result.RollbackFailed))
            {
                throw new InvalidOperationException(
                    "部分 LUN GPT 回滚失败，主备表可能分叉，请重新进入 EDL 检查。");
            }
            if (results.Any(result => result.Unrestorable))
            {
                throw new InvalidOperationException(
                    "备表写入后校验失败且未捕获到原始备表，主备 GPT 已分叉，请重新进入 EDL 修复。");
            }
            if (results.Any(result => result.NeedsRollback))
            {
                throw new InvalidOperationException(
                    "槽位切换失败，原始 GPT 已按快照回滚，启动槽位未改动。");
            }

            var isUfs = !string.Equals(_service.StorageType, "emmc", StringComparison.OrdinalIgnoreCase);
            var bootValue = isUfs
                ? (normalizedTarget == "a" ? 1 : 2)
                : 0;
            if (!await _service.SendSetBootableStorageDriveAsync(_port, bootValue, cancellationToken))
                throw new InvalidOperationException($"设置启动槽位 value={bootValue} 失败。");

            _log("success",
                $"槽位已从 {currentSlot.ToUpperInvariant()} 切换到 {normalizedTarget.ToUpperInvariant()}，" +
                "请重新进入 EDL 或重启设备以生效。");
            return normalizedTarget;
        }

        private async Task<List<GptSlotImage>> ReadSlotGptImagesAsync(CancellationToken cancellationToken = default)
        {
            var maxLun = string.Equals(_service.StorageType, "emmc", StringComparison.OrdinalIgnoreCase)
                ? 0
                : MaxUfsLun;
            var images = new List<GptSlotImage>();
            var slots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var lun = 0; lun <= maxLun; lun++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _log("info", $"读取 LUN{lun} GPT 槽位信息...");
                var gptData = await _service.ReadSectorRangeAsync(
                    _port, lun, GptPrimaryStartSector, GptReadSectors, _rwMode, cancellationToken);
                if (gptData == null || gptData.Length < 512)
                {
                    _log("info", $"LUN{lun} 无 GPT，跳过");
                    continue;
                }

                if (!TryExtractPrimaryGptImage(
                        gptData,
                        _sectorSize,
                        out var gptImage,
                        out var detectedSectorSize,
                        out var gptSectors,
                        out var extractError))
                {
                    _log("warn", $"LUN{lun} GPT 解析失败：{extractError}");
                    continue;
                }

                if (!ValidatePrimaryGptCrc(gptImage, detectedSectorSize, out var crcError))
                {
                    _log("warn", $"LUN{lun} GPT CRC 校验失败：{crcError}");
                    continue;
                }

                var detectedSlot = DetectSlotFromPrimaryGpt(
                    gptImage,
                    detectedSectorSize,
                    out var hasSlotPairs,
                    out var slotConflict);
                if (slotConflict)
                    throw new InvalidOperationException("GPT 中的 A/B 槽位标记互相冲突。");
                if (string.IsNullOrEmpty(detectedSlot))
                {
                    _log("info", $"LUN{lun} 无 A/B 槽位标记，跳过");
                    continue;
                }

                slots.Add(detectedSlot!);
                images.Add(new GptSlotImage
                {
                    Lun = lun,
                    Image = gptImage,
                    SectorSize = detectedSectorSize,
                    SectorCount = gptSectors,
                    DetectedSlot = detectedSlot,
                    HasSlotPairs = hasSlotPairs
                });
                _log("success", $"读取 LUN{lun} GPT...OK");
            }

            if (slots.Count > 1)
                throw new InvalidOperationException("各 LUN 的当前槽位不一致，已停止操作。");
            return images;
        }

        private static string? DetectSlotFromPrimaryGpt(
            byte[] gptImage,
            int sectorSize,
            out bool hasSlotPairs,
            out bool conflict)
        {
            hasSlotPairs = false;
            conflict = false;
            if (!TryGetPrimaryGptSlotPairs(
                    gptImage,
                    sectorSize,
                    out var pairs,
                    out _,
                    out _,
                    out _))
                return null;

            hasSlotPairs = pairs.Count > 0;
            if (!hasSlotPairs)
                return null;

            if (pairs.TryGetValue("boot", out var bootPair) && bootPair.IsComplete)
            {
                var aPriority = GetGptSlotPriority(gptImage, bootPair.AAttributeOffset);
                var bPriority = GetGptSlotPriority(gptImage, bootPair.BAttributeOffset);
                if (aPriority != bPriority)
                    return aPriority > bPriority ? "a" : "b";
            }

            var aVotes = 0;
            var bVotes = 0;
            foreach (var pair in pairs.Values)
            {
                if (!pair.IsComplete)
                    continue;
                var aPriority = GetGptSlotPriority(gptImage, pair.AAttributeOffset);
                var bPriority = GetGptSlotPriority(gptImage, pair.BAttributeOffset);
                if (aPriority > bPriority)
                    aVotes++;
                else if (bPriority > aPriority)
                    bVotes++;
            }

            if (aVotes > 0 && bVotes > 0)
            {
                conflict = true;
                return null;
            }
            if (aVotes > 0)
                return "a";
            if (bVotes > 0)
                return "b";
            return null;
        }

        private static int SwitchPrimaryGptSlot(byte[] gptImage, int sectorSize, string targetSlot)
        {
            if (!TryGetPrimaryGptSlotPairs(
                    gptImage,
                    sectorSize,
                    out var pairs,
                    out var headerOffset,
                    out var entryArrayOffset,
                    out var entryArrayLength))
            {
                throw new InvalidOperationException("GPT 分区项结构异常。");
            }

            var changedPairs = 0;
            foreach (var item in pairs)
            {
                var pair = item.Value;
                if (!pair.IsComplete)
                    continue;

                var aEntryOffset = pair.AAttributeOffset - 48;
                var bEntryOffset = pair.BAttributeOffset - 48;

                // Partition type GUIDs must match across the two slots. Swapping them (the old
                // behaviour) is a no-op on the common layout and silently rewrites the
                // partition type on OEM layouts that use a different GUID per slot.
                if (!gptImage.AsSpan(aEntryOffset, 16).SequenceEqual(gptImage.AsSpan(bEntryOffset, 16)))
                {
                    throw new InvalidOperationException(
                        $"GPT 分区 {item.Key} 的 A/B 槽类型 GUID 不一致，拒绝自动切槽。");
                }

                var isBootPair = item.Key.Equals("boot", StringComparison.OrdinalIgnoreCase);
                var targetAttributes = isBootPair
                    ? 0x103F000000000000UL
                    : 0x1004000000000000UL;
                var otherAttributes = isBootPair
                    ? 0x103A000000000000UL
                    : 0UL;

                if (targetSlot == "a")
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(
                        gptImage.AsSpan(pair.AAttributeOffset, 8), targetAttributes);
                    BinaryPrimitives.WriteUInt64LittleEndian(
                        gptImage.AsSpan(pair.BAttributeOffset, 8), otherAttributes);
                }
                else
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(
                        gptImage.AsSpan(pair.AAttributeOffset, 8), otherAttributes);
                    BinaryPrimitives.WriteUInt64LittleEndian(
                        gptImage.AsSpan(pair.BAttributeOffset, 8), targetAttributes);
                }
                changedPairs++;
            }

            if (changedPairs > 0)
                UpdatePrimaryGptCrc(gptImage, headerOffset, entryArrayOffset, entryArrayLength);
            return changedPairs;
        }

        private static bool TryGetPrimaryGptSlotPairs(
            byte[] gptImage,
            int sectorSize,
            out Dictionary<string, GptSlotPair> pairs,
            out int headerOffset,
            out int entryArrayOffset,
            out int entryArrayLength)
        {
            pairs = new Dictionary<string, GptSlotPair>(StringComparer.OrdinalIgnoreCase);
            headerOffset = FindGptHeaderOffset(gptImage);
            entryArrayOffset = 0;
            entryArrayLength = 0;
            if (headerOffset < 0 || headerOffset + 92 > gptImage.Length)
                return false;

            var numberOfEntries = BinaryPrimitives.ReadUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 84, 4));
            var entryLba = BinaryPrimitives.ReadUInt64LittleEndian(
                gptImage.AsSpan(headerOffset + 72, 8));
            if (sectorSize <= 0 || numberOfEntries == 0 || numberOfEntries > MaxEntryCount ||
                entrySize < 128 || entrySize > MaxEntrySize || entrySize % 128 != 0 || entryLba == 0)
            {
                return false;
            }

            // Guard the products against wrap-around before the range check: a forged
            // header must not multiply back to a small offset that passes these bounds.
            if (entryLba > ulong.MaxValue / (ulong)sectorSize)
                return false;
            if ((ulong)numberOfEntries > ulong.MaxValue / entrySize)
                return false;
            var entryOffset64 = entryLba * (ulong)sectorSize;
            var entryLength64 = (ulong)numberOfEntries * entrySize;
            if (entryOffset64 > int.MaxValue ||
                entryLength64 > int.MaxValue ||
                checked(entryOffset64 + entryLength64) > (ulong)gptImage.Length)
            {
                return false;
            }

            entryArrayOffset = (int)entryOffset64;
            entryArrayLength = (int)entryLength64;
            for (var i = 0; i < numberOfEntries; i++)
            {
                var offset = entryArrayOffset + (long)i * entrySize;
                if (offset < 0 || offset + entrySize > gptImage.Length ||
                    IsAllZero(gptImage, (int)offset, 16))
                {
                    continue;
                }

                var name = Encoding.Unicode.GetString(gptImage, (int)offset + 56, 72).TrimEnd('\0');
                if (name.Length <= 2)
                    continue;

                var isA = name.EndsWith("_a", StringComparison.OrdinalIgnoreCase);
                var isB = name.EndsWith("_b", StringComparison.OrdinalIgnoreCase);
                if (!isA && !isB)
                    continue;

                var baseName = name[..^2];
                var pair = pairs.TryGetValue(baseName, out var existing)
                    ? existing
                    : new GptSlotPair(-1, -1);
                var attributeOffset = (int)(offset + 48);
                pairs[baseName] = isA
                    ? pair.WithA(attributeOffset)
                    : pair.WithB(attributeOffset);
            }

            foreach (var incomplete in pairs
                         .Where(item => !item.Value.IsComplete)
                         .Select(item => item.Key)
                         .ToList())
            {
                pairs.Remove(incomplete);
            }
            return true;
        }

        private static int GetGptSlotPriority(byte[] gptImage, int attributeOffset)
        {
            var attributes = BinaryPrimitives.ReadUInt64LittleEndian(
                gptImage.AsSpan(attributeOffset, 8));
            return (int)((attributes >> 48) & 0x0F);
        }

        private static bool ValidatePrimaryGptCrc(
            byte[] gptImage,
            int sectorSize,
            out string error)
        {
            error = string.Empty;
            if (!TryGetPrimaryGptSlotPairs(
                    gptImage,
                    sectorSize,
                    out _,
                    out var headerOffset,
                    out var entryArrayOffset,
                    out var entryArrayLength))
            {
                error = "GPT 结构不完整";
                return false;
            }

            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 12, 4));
            if (headerSize < 92 || headerSize > (uint)sectorSize ||
                headerOffset + headerSize > gptImage.Length)
            {
                error = "GPT 头大小异常";
                return false;
            }

            var storedEntryCrc = BinaryPrimitives.ReadUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 88, 4));
            var actualEntryCrc = ComputeGptCrc32(
                gptImage.AsSpan(entryArrayOffset, entryArrayLength));
            if (storedEntryCrc != actualEntryCrc)
            {
                error = "GPT 分区项 CRC 校验失败";
                return false;
            }

            var storedHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 16, 4));
            var header = gptImage.AsSpan(headerOffset, checked((int)headerSize)).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16, 4), 0);
            var actualHeaderCrc = ComputeGptCrc32(header);
            if (storedHeaderCrc != actualHeaderCrc)
            {
                error = "GPT 头 CRC 校验失败";
                return false;
            }
            return true;
        }

        private static void UpdatePrimaryGptCrc(
            byte[] gptImage,
            int headerOffset,
            int entryArrayOffset,
            int entryArrayLength)
        {
            var entryCrc = ComputeGptCrc32(
                gptImage.AsSpan(entryArrayOffset, entryArrayLength));
            BinaryPrimitives.WriteUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 88, 4), entryCrc);

            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 12, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 16, 4), 0);
            var headerCrc = ComputeGptCrc32(
                gptImage.AsSpan(headerOffset, checked((int)headerSize)));
            BinaryPrimitives.WriteUInt32LittleEndian(
                gptImage.AsSpan(headerOffset + 16, 4), headerCrc);
        }

        /// <summary>
        /// Mirrors the modified primary GPT entries into the backup GPT. The backup
        /// header LBA comes from the primary header and the backup entry-array LBA
        /// comes from the backup header itself; no disk geometry is inferred. When
        /// the backup cannot be located or its layout is inconsistent with the
        /// primary, nothing is written to the backup and the caller is warned that
        /// primary and backup may diverge.
        /// </summary>
        /// <summary>
        /// Stage reached while mirroring the modified primary GPT into the backup GPT.
        /// </summary>
        private enum BackupMirrorState
        {
            None,
            EntriesWritten,
            Complete
        }

        private async Task<BackupMirrorState> TryMirrorBackupGptAsync(GptSlotImage image, CancellationToken cancellationToken = default)
        {
            var gptImage = image.Image;
            var sectorSize = image.SectorSize;

            if (!TryGetPrimaryGptSlotPairs(gptImage, sectorSize, out _, out var headerOffset,
                    out var entryArrayOffset, out var entryArrayLength))
            {
                WarnBackupNotMirrored(image.Lun, "主 GPT 条目区解析失败");
                return BackupMirrorState.None;
            }

            var myLba = BinaryPrimitives.ReadUInt64LittleEndian(gptImage.AsSpan(headerOffset + 24, 8));
            var backupLba = BinaryPrimitives.ReadUInt64LittleEndian(gptImage.AsSpan(headerOffset + 32, 8));
            var entryLba = BinaryPrimitives.ReadUInt64LittleEndian(gptImage.AsSpan(headerOffset + 72, 8));
            var numberOfEntries = BinaryPrimitives.ReadUInt32LittleEndian(gptImage.AsSpan(headerOffset + 80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(gptImage.AsSpan(headerOffset + 84, 4));

            if (backupLba == 0 || entryLba == 0 || numberOfEntries == 0 || entrySize == 0)
            {
                WarnBackupNotMirrored(image.Lun, "主 GPT 头未给出可用的备份头/条目区位置");
                return BackupMirrorState.None;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var backupHeader = await _service.ReadSectorRangeAsync(
                _port, image.Lun, backupLba, 1UL, _rwMode, cancellationToken);
            if (backupHeader == null || backupHeader.Length < sectorSize)
            {
                WarnBackupNotMirrored(image.Lun, "备份 GPT 头读取失败");
                return BackupMirrorState.None;
            }
            if (System.Text.Encoding.ASCII.GetString(backupHeader, 0, 8) != "EFI PART")
            {
                WarnBackupNotMirrored(image.Lun, "备份 GPT 头签名不符");
                return BackupMirrorState.None;
            }

            var backupMyLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeader.AsSpan(24, 8));
            var backupAlternateLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeader.AsSpan(32, 8));
            var backupEntryLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeader.AsSpan(72, 8));
            var backupEntryCount = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(80, 4));
            var backupEntrySize = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(84, 4));
            var backupHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(12, 4));

            if (backupMyLba != backupLba || backupAlternateLba != myLba ||
                backupEntryCount != numberOfEntries || backupEntrySize != entrySize ||
                backupEntryLba == 0 || backupHeaderSize < 92 || backupHeaderSize > (uint)sectorSize)
            {
                WarnBackupNotMirrored(image.Lun, "备份 GPT 布局与主 GPT 不一致");
                return BackupMirrorState.None;
            }

            var entryByteCount = checked((ulong)numberOfEntries * entrySize);
            var entrySectors = (entryByteCount + (ulong)sectorSize - 1) / (ulong)sectorSize;

            // Pure-arithmetic consistency gates over the two headers already read back; no
            // disk geometry is inferred. The backup header must sit after both entry arrays,
            // the two entry arrays must not overlap, and the backup header must not reuse the
            // primary header LBA. A non-conforming header fails closed here: nothing is written
            // to the backup and the caller keeps the primary-only warning path.
            var primaryEntryEnd = checked(entryLba + entrySectors);
            var backupEntryEnd = checked(backupEntryLba + entrySectors);
            if (backupLba == myLba ||
                primaryEntryEnd > backupLba ||
                backupEntryEnd > backupLba ||
                IntervalsOverlap(entryLba, entrySectors, backupEntryLba, entrySectors))
            {
                WarnBackupNotMirrored(image.Lun, "备份 GPT 布局与主 GPT 不一致");
                return BackupMirrorState.None;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var backupEntries = await _service.ReadSectorRangeAsync(
                _port, image.Lun, backupEntryLba, entrySectors, _rwMode, cancellationToken);
            if (backupEntries == null || (ulong)backupEntries.Length < entryByteCount)
            {
                WarnBackupNotMirrored(image.Lun, "备份 GPT 条目区读取失败");
                return BackupMirrorState.None;
            }

            var entryBuffer = new byte[checked((int)(entrySectors * (ulong)sectorSize))];
            // fh_loader is expected to return exactly the requested sectors. Clamp anyway: a
            // longer reply used to throw out of the write loop after the primary table had
            // already reached the device, which skipped the rollback pass entirely.
            Buffer.BlockCopy(backupEntries, 0, entryBuffer, 0, Math.Min(backupEntries.Length, entryBuffer.Length));
            Buffer.BlockCopy(gptImage, entryArrayOffset, entryBuffer, 0, entryArrayLength);

            var entryCrc = ComputeGptCrc32(entryBuffer.AsSpan(0, entryArrayLength));
            BinaryPrimitives.WriteUInt32LittleEndian(backupHeader.AsSpan(88, 4), entryCrc);
            BinaryPrimitives.WriteUInt32LittleEndian(backupHeader.AsSpan(16, 4), 0);
            var headerCrc = ComputeGptCrc32(backupHeader.AsSpan(0, checked((int)backupHeaderSize)));
            BinaryPrimitives.WriteUInt32LittleEndian(backupHeader.AsSpan(16, 4), headerCrc);

            cancellationToken.ThrowIfCancellationRequested();
            var entriesOk = await _service.WriteRawImageAsync(
                _port, image.Lun, backupEntryLba, entryBuffer, _rwMode, cancellationToken);
            if (!entriesOk)
            {
                WarnBackupNotMirrored(image.Lun, "备份 GPT 条目区写入失败");
                return BackupMirrorState.None;
            }

            var headerOk = await _service.WriteRawImageAsync(
                _port, image.Lun, backupLba, backupHeader, _rwMode, cancellationToken);
            if (!headerOk)
            {
                WarnBackupNotMirrored(image.Lun, "备份 GPT 头写入失败");
                return BackupMirrorState.EntriesWritten;
            }

            _log("success", $"LUN{image.Lun} 备份 GPT 已同步");
            return BackupMirrorState.Complete;
        }

        private void WarnBackupNotMirrored(int lun, string reason)
        {
            _log("warn", $"LUN{lun}：仅更新主 GPT，备份 GPT 未同步，主备可能分叉（{reason}）。");
        }

        private sealed class GptBackupSnapshot
        {
            public ulong HeaderLba;
            public ulong EntryLba;
            public uint NumberOfEntries;
            public uint EntrySize;
            public byte[] Header = Array.Empty<byte>();
            public byte[] Entries = Array.Empty<byte>();
        }

        /// <summary>
        /// Reads and retains the untouched backup GPT header and entry array before
        /// any primary/backup write so a later rollback has the original bytes.
        /// </summary>
        private async Task<GptBackupSnapshot?> TryCaptureBackupSnapshotAsync(
            GptSlotImage image, CancellationToken cancellationToken)
        {
            var gptImage = image.Image;
            var sectorSize = image.SectorSize;

            if (!TryGetPrimaryGptSlotPairs(gptImage, sectorSize, out _, out var headerOffset, out _, out _))
                return null;

            var myLba = BinaryPrimitives.ReadUInt64LittleEndian(gptImage.AsSpan(headerOffset + 24, 8));
            var backupLba = BinaryPrimitives.ReadUInt64LittleEndian(gptImage.AsSpan(headerOffset + 32, 8));
            var entryLba = BinaryPrimitives.ReadUInt64LittleEndian(gptImage.AsSpan(headerOffset + 72, 8));
            var numberOfEntries = BinaryPrimitives.ReadUInt32LittleEndian(gptImage.AsSpan(headerOffset + 80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(gptImage.AsSpan(headerOffset + 84, 4));

            if (backupLba == 0 || entryLba == 0 || numberOfEntries == 0 || entrySize == 0)
                return null;

            cancellationToken.ThrowIfCancellationRequested();
            var backupHeader = await _service.ReadSectorRangeAsync(
                _port, image.Lun, backupLba, 1UL, _rwMode, cancellationToken);
            if (backupHeader == null || backupHeader.Length < sectorSize)
                return null;
            if (Encoding.ASCII.GetString(backupHeader, 0, 8) != "EFI PART")
                return null;

            var backupMyLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeader.AsSpan(24, 8));
            var backupAlternateLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeader.AsSpan(32, 8));
            var backupEntryLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeader.AsSpan(72, 8));
            var backupEntryCount = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(80, 4));
            var backupEntrySize = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(84, 4));
            var backupHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(12, 4));

            if (backupMyLba != backupLba || backupAlternateLba != myLba ||
                backupEntryCount != numberOfEntries || backupEntrySize != entrySize ||
                backupEntryLba == 0 || backupHeaderSize < 92 || backupHeaderSize > (uint)sectorSize)
                return null;

            var entryByteCount = checked((ulong)numberOfEntries * entrySize);
            var entrySectors = (entryByteCount + (ulong)sectorSize - 1) / (ulong)sectorSize;

            cancellationToken.ThrowIfCancellationRequested();
            var backupEntries = await _service.ReadSectorRangeAsync(
                _port, image.Lun, backupEntryLba, entrySectors, _rwMode, cancellationToken);
            if (backupEntries == null || (ulong)backupEntries.Length < entryByteCount)
                return null;

            var entries = new byte[checked((int)(entrySectors * (ulong)sectorSize))];
            Buffer.BlockCopy(backupEntries, 0, entries, 0, backupEntries.Length);

            return new GptBackupSnapshot
            {
                HeaderLba = backupLba,
                EntryLba = backupEntryLba,
                NumberOfEntries = numberOfEntries,
                EntrySize = entrySize,
                Header = backupHeader,
                Entries = entries
            };
        }

        private async Task<bool> VerifyPrimaryCrcAsync(
            GptSlotImage image, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var data = await _service.ReadSectorRangeAsync(
                _port, image.Lun, GptPrimaryStartSector, GptReadSectors, _rwMode, cancellationToken);
            if (data == null || data.Length < 512)
                return false;
            return ValidatePrimaryGptCrc(data, image.SectorSize, out _);
        }

        private async Task<bool> VerifyBackupCrcAsync(
            GptSlotImage image, GptBackupSnapshot snapshot, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var backupHeader = await _service.ReadSectorRangeAsync(
                _port, image.Lun, snapshot.HeaderLba, 1UL, _rwMode, cancellationToken);
            if (backupHeader == null || backupHeader.Length < image.SectorSize)
                return false;

            var entryByteCount = checked((ulong)snapshot.NumberOfEntries * snapshot.EntrySize);
            var entrySectors = (entryByteCount + (ulong)image.SectorSize - 1) / (ulong)image.SectorSize;
            var backupEntries = await _service.ReadSectorRangeAsync(
                _port, image.Lun, snapshot.EntryLba, entrySectors, _rwMode, cancellationToken);
            if (backupEntries == null || (ulong)backupEntries.Length < entryByteCount)
                return false;

            var actualEntryCrc = ComputeGptCrc32(backupEntries.AsSpan(0, checked((int)entryByteCount)));
            var storedEntryCrc = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(88, 4));
            if (storedEntryCrc != actualEntryCrc)
                return false;

            var backupHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(12, 4));
            if (backupHeaderSize < 92 || backupHeaderSize > (uint)image.SectorSize ||
                backupHeaderSize > backupHeader.Length)
                return false;

            var headerCopy = backupHeader.AsSpan(0, checked((int)backupHeaderSize)).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(headerCopy.AsSpan(16, 4), 0);
            var actualHeaderCrc = ComputeGptCrc32(headerCopy);
            var storedHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(backupHeader.AsSpan(16, 4));
            return storedHeaderCrc == actualHeaderCrc;
        }

        private async Task ExecuteRollbackAsync(
            GptSlotTransactionResult plan, GptSlotImage image, CancellationToken cancellationToken)
        {
            foreach (var target in plan.Targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (target.OriginalBytes.Length == 0)
                {
                    plan.RollbackFailed = true;
                    _log("error", $"LUN{image.Lun} 回滚 {target.Role} 缺少原始快照，无法还原。");
                    continue;
                }

                var ok = await _service.WriteRawImageAsync(
                    _port, image.Lun, target.Sector, target.OriginalBytes, _rwMode, cancellationToken);
                if (!ok)
                {
                    plan.RollbackFailed = true;
                    _log("error", $"LUN{image.Lun} 回滚 {target.Role} 写入失败。");
                    continue;
                }

                if (!await VerifyRollbackBytesAsync(target, image.SectorSize, cancellationToken))
                {
                    plan.RollbackFailed = true;
                    _log("error", $"LUN{image.Lun} 回滚 {target.Role} 读回校验不一致。");
                }
            }
            plan.RolledBack = !plan.RollbackFailed;
        }

        /// <summary>
        /// Reads back the sectors a rollback just wrote and compares them with the
        /// captured original bytes. A successful write status alone is not proof
        /// that the table was restored, so the comparison gates the final result.
        /// </summary>
        private async Task<bool> VerifyRollbackBytesAsync(
            GptRollbackTarget target, int sectorSize, CancellationToken cancellationToken)
        {
            if (sectorSize <= 0 || target.OriginalBytes.Length == 0) return false;

            ulong sectors = (ulong)((target.OriginalBytes.Length + sectorSize - 1) / sectorSize);
            var readBack = await _service.ReadSectorRangeAsync(
                _port, target.Lun, target.Sector, sectors, _rwMode, cancellationToken);
            return readBack != null &&
                   readBack.Length >= target.OriginalBytes.Length &&
                   readBack.AsSpan(0, target.OriginalBytes.Length).SequenceEqual(target.OriginalBytes);
        }

        private static bool IntervalsOverlap(ulong startA, ulong countA, ulong startB, ulong countB)
        {
            var endA = checked(startA + countA);
            var endB = checked(startB + countB);
            return startA < endB && startB < endA;
        }

        private static uint ComputeGptCrc32(ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFU;
            foreach (var value in data)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1U) != 0 ? 0xEDB88320U : 0U);
            }
            return ~crc;
        }

        private static bool TryExtractPrimaryGptImage(
            byte[] gptData,
            int defaultSectorSize,
            out byte[] gptImage,
            out int detectedSectorSize,
            out int gptSectors,
            out string error)
        {
            gptImage = Array.Empty<byte>();
            detectedSectorSize = defaultSectorSize > 0 ? defaultSectorSize : 4096;
            gptSectors = 0;
            error = string.Empty;

            var headerOffset = FindGptHeaderOffset(gptData);
            if (headerOffset < 0)
            {
                error = "未识别到 GPT 头";
                return false;
            }
            if (headerOffset + 92 > gptData.Length)
            {
                error = "GPT 头数据不完整";
                return false;
            }

            var myLba = BitConverter.ToUInt64(gptData, headerOffset + 24);
            if (myLba > 0 && headerOffset > 0)
            {
                var sectorSize = (int)(headerOffset / (long)myLba);
                if (sectorSize == 512 || sectorSize == 4096)
                    detectedSectorSize = sectorSize;
            }

            var entryLba = BitConverter.ToUInt64(gptData, headerOffset + 72);
            var numberOfEntries = BitConverter.ToUInt32(gptData, headerOffset + 80);
            var entrySize = BitConverter.ToUInt32(gptData, headerOffset + 84);
            if (entryLba == 0 || numberOfEntries == 0 || numberOfEntries > MaxEntryCount ||
                entrySize < 128 || entrySize > MaxEntrySize || entrySize % 128 != 0)
            {
                error = "GPT 分区表参数异常";
                return false;
            }

            if (entryLba > ulong.MaxValue / (ulong)detectedSectorSize ||
                (ulong)numberOfEntries > ulong.MaxValue / entrySize)
            {
                error = "GPT 主表条目区地址溢出";
                return false;
            }

            var entryOffsetBytes = entryLba * (ulong)detectedSectorSize;
            var entryLengthBytes = (ulong)numberOfEntries * entrySize;
            var requiredBytes = checked(entryOffsetBytes + entryLengthBytes);
            var alignedBytes = ((requiredBytes + (ulong)detectedSectorSize - 1) /
                                (ulong)detectedSectorSize) * (ulong)detectedSectorSize;
            if (alignedBytes == 0 ||
                alignedBytes > (ulong)gptData.Length ||
                alignedBytes > int.MaxValue)
            {
                error = "GPT 主表大小超出读取范围";
                return false;
            }

            gptImage = new byte[(int)alignedBytes];
            Array.Copy(gptData, 0, gptImage, 0, gptImage.Length);
            gptSectors = gptImage.Length / detectedSectorSize;
            if (gptSectors <= 0)
            {
                error = "GPT 主表扇区数异常";
                return false;
            }
            return true;
        }

        private static int FindGptHeaderOffset(byte[] data)
        {
            int[] searchOffsets = { 4096, 512, 0, 4096 * 2, 512 * 2 };
            foreach (var offset in searchOffsets)
            {
                if (offset + 92 <= data.Length && MatchGptSignature(data, offset))
                    return offset;
            }
            for (var i = 0; i <= data.Length - 92; i += 512)
            {
                if (MatchGptSignature(data, i))
                    return i;
            }
            return -1;
        }

        private static bool MatchGptSignature(byte[] data, int offset)
        {
            if (offset + 8 > data.Length)
                return false;
            return data[offset] == (byte)'E' &&
                   data[offset + 1] == (byte)'F' &&
                   data[offset + 2] == (byte)'I' &&
                   data[offset + 3] == (byte)' ' &&
                   data[offset + 4] == (byte)'P' &&
                   data[offset + 5] == (byte)'A' &&
                   data[offset + 6] == (byte)'R' &&
                   data[offset + 7] == (byte)'T';
        }

        private static bool IsAllZero(byte[] data, int offset, int length)
        {
            if (offset + length > data.Length)
                return true;
            for (var i = 0; i < length; i++)
            {
                if (data[offset + i] != 0)
                    return false;
            }
            return true;
        }

        private sealed class GptSlotImage
        {
            public int Lun { get; init; }
            public byte[] Image { get; init; } = Array.Empty<byte>();
            public int SectorSize { get; init; }
            public int SectorCount { get; init; }
            public string? DetectedSlot { get; init; }
            public bool HasSlotPairs { get; init; }
        }

        private readonly struct GptSlotPair
        {
            public int AAttributeOffset { get; }
            public int BAttributeOffset { get; }

            public GptSlotPair(int aAttributeOffset, int bAttributeOffset)
            {
                AAttributeOffset = aAttributeOffset;
                BAttributeOffset = bAttributeOffset;
            }

            public GptSlotPair WithA(int offset) => new(offset, BAttributeOffset);

            public GptSlotPair WithB(int offset) => new(AAttributeOffset, offset);

            public bool IsComplete => AAttributeOffset >= 0 && BAttributeOffset >= 0;
        }
    }
}
