using System.Linq;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2P state-matrix fixtures for <see cref="GptSlotTransaction.Plan"/>. Every case is a
/// pure snapshot/outcome combination: primary write failure, primary CRC failure, backup
/// half-write by stage, missing snapshot bytes, and inconsistent two-stage flags. Target
/// roles, sectors, snapshot bytes and the explicit <see cref="GptSlotTransactionResult.Unrestorable"/>
/// marker are asserted exactly.
/// </summary>
public sealed class R3P2PGptSlotTransactionTests
{
    private static GptGptOriginal MakeOriginal(byte[]? entries = null, byte[]? header = null) => new(
        Lun: 0,
        PrimaryBytes: new byte[512],
        PrimaryLba: 1UL,
        BackupHeaderBytes: header ?? new byte[512],
        BackupHeaderLba: 100UL,
        BackupEntriesBytes: entries ?? new byte[128],
        BackupEntryLba: 2UL);

    private static IEnumerable<string> Roles(GptSlotTransactionResult result) =>
        result.Targets.Select(target => target.Role);

    [Fact]
    public void PrimaryWriteFailed_BothBackupStagesReachedDisk_RollsBackAllThreeSectors()
    {
        var outcome = new GptWriteOutcome(false, true, false, false, true, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.False(result.Unrestorable);
        Assert.Equal(3, result.Targets.Count);
        Assert.Contains(result.Targets, t => t.Role == "primary GPT");
        Assert.Contains(result.Targets, t => t.Role == "backup entries");
        Assert.Contains(result.Targets, t => t.Role == "backup header");
    }

    [Fact]
    public void PrimaryCrcFailed_BothBackupStagesWritten_RollsBackPrimaryAndBothBackupStages()
    {
        var outcome = new GptWriteOutcome(true, true, false, true, true, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.False(result.Unrestorable);
        Assert.Equal(3, result.Targets.Count);
        Assert.Contains(result.Targets, t => t.Role == "primary GPT");
    }

    [Fact]
    public void BackupEntriesWrittenHeaderFailed_RollsBackPrimaryAndEntriesOnly()
    {
        var outcome = new GptWriteOutcome(true, false, true, false, true, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Equal(2, result.Targets.Count);
        Assert.Contains(result.Targets, t => t.Role == "primary GPT");
        Assert.Contains(result.Targets, t => t.Role == "backup entries");
        Assert.DoesNotContain(result.Targets, t => t.Role == "backup header");
    }

    [Fact]
    public void BackupHeaderWrittenEntriesNot_RollsBackPrimaryAndHeaderOnly()
    {
        var outcome = new GptWriteOutcome(true, false, true, false, false, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Equal(2, result.Targets.Count);
        Assert.Contains(result.Targets, t => t.Role == "primary GPT");
        Assert.Contains(result.Targets, t => t.Role == "backup header");
        Assert.DoesNotContain(result.Targets, t => t.Role == "backup entries");
    }

    [Fact]
    public void BackupCrcInvalid_BothStagesWritten_RollsBackBackupStagesWithoutPrimary()
    {
        var outcome = new GptWriteOutcome(true, true, true, false, true, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Equal(2, result.Targets.Count);
        Assert.DoesNotContain(result.Targets, t => t.Role == "primary GPT");
        Assert.Contains(result.Targets, t => t.Role == "backup entries");
        Assert.Contains(result.Targets, t => t.Role == "backup header");
    }

    [Fact]
    public void PrimaryFailed_EntriesSnapshotMissing_MarkedUnrestorableWithoutEntryTarget()
    {
        var original = MakeOriginal(entries: Array.Empty<byte>());
        var outcome = new GptWriteOutcome(false, false, false, false, true, false);

        var result = GptSlotTransaction.Plan(original, outcome);

        Assert.True(result.Unrestorable);
        Assert.Single(result.Targets);
        Assert.Equal("primary GPT", result.Targets[0].Role);
        Assert.DoesNotContain(result.Targets, t => t.Role == "backup entries");
    }

    [Fact]
    public void HeaderSnapshotMissing_AfterHeaderWrite_MarkedUnrestorable()
    {
        var original = MakeOriginal(header: Array.Empty<byte>());
        var outcome = new GptWriteOutcome(true, true, true, false, false, true);

        var result = GptSlotTransaction.Plan(original, outcome);

        Assert.True(result.Unrestorable);
        Assert.DoesNotContain(result.Targets, t => t.Role == "backup header");
    }

    [Fact]
    public void SuccessPath_StageFlagsAreIgnoredAndNothingRollsBack()
    {
        var outcome = new GptWriteOutcome(true, true, true, true, true, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.False(result.NeedsRollback);
        Assert.False(result.Diverged);
        Assert.False(result.Unrestorable);
        Assert.Empty(result.Targets);
    }

    [Fact]
    public void UnknownCombo_BackupNotMirroredNeitherStageReported_TargetsPrimaryOnly()
    {
        var outcome = new GptWriteOutcome(true, false, true, false, false, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Single(result.Targets);
        Assert.Equal("primary GPT", result.Targets[0].Role);
    }

    [Fact]
    public void TargetsCarrySnapshotBytesSectorAndRole()
    {
        var original = MakeOriginal();
        var outcome = new GptWriteOutcome(false, true, false, false, true, true);

        var result = GptSlotTransaction.Plan(original, outcome);

        var primary = Assert.Single(result.Targets, t => t.Role == "primary GPT");
        Assert.Equal(original.Lun, primary.Lun);
        Assert.Equal(original.PrimaryLba, primary.Sector);
        Assert.Equal(original.PrimaryBytes, primary.OriginalBytes);

        var entries = Assert.Single(result.Targets, t => t.Role == "backup entries");
        Assert.Equal(original.BackupEntryLba, entries.Sector);
        Assert.Equal(original.BackupEntriesBytes, entries.OriginalBytes);

        var header = Assert.Single(result.Targets, t => t.Role == "backup header");
        Assert.Equal(original.BackupHeaderLba, header.Sector);
        Assert.Equal(original.BackupHeaderBytes, header.OriginalBytes);
    }

    [Fact]
    public void PrimaryFailed_HeaderSnapshotMissing_MarkedUnrestorable()
    {
        var original = MakeOriginal(header: Array.Empty<byte>());
        var outcome = new GptWriteOutcome(false, true, false, false, false, true);

        var result = GptSlotTransaction.Plan(original, outcome);

        Assert.True(result.Unrestorable);
        Assert.Contains(result.Targets, t => t.Role == "primary GPT");
        Assert.DoesNotContain(result.Targets, t => t.Role == "backup header");
    }

    [Fact]
    public void DetailRecordsPrimaryWriteFailureReason()
    {
        var result = GptSlotTransaction.Plan(
            MakeOriginal(),
            new GptWriteOutcome(false, false, false, false));

        Assert.Contains("primary GPT write failed", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void DetailRecordsPrimaryCrcMismatchReason()
    {
        var result = GptSlotTransaction.Plan(
            MakeOriginal(),
            new GptWriteOutcome(true, true, false, true));

        Assert.Contains("primary GPT CRC mismatch", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void BothBackupSnapshotsMissing_BackupCrcInvalid_UnrestorableWithNoTargets()
    {
        var original = MakeOriginal(Array.Empty<byte>(), Array.Empty<byte>());
        var outcome = new GptWriteOutcome(true, true, true, false, true, true);

        var result = GptSlotTransaction.Plan(original, outcome);

        Assert.True(result.Diverged);
        Assert.True(result.Unrestorable);
        Assert.Empty(result.Targets);
    }

    [Fact]
    public void EntriesSnapshotMissing_EntriesWrittenHeaderNot_MarkedUnrestorable()
    {
        var original = MakeOriginal(entries: Array.Empty<byte>());
        var outcome = new GptWriteOutcome(true, false, true, false, true, false);

        var result = GptSlotTransaction.Plan(original, outcome);

        Assert.True(result.Unrestorable);
        Assert.Contains(result.Targets, t => t.Role == "primary GPT");
        Assert.DoesNotContain(result.Targets, t => t.Role == "backup entries");
    }
}
