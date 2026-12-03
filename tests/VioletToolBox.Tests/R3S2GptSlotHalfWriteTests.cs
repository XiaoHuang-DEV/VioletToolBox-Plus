using System.Linq;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Regression tests for R3-S2-01: the backup GPT entry array can be persisted while
/// the backup header write still fails. The planner must roll back every backup
/// stage that reached disk, and must not touch stages that were never written.
/// </summary>
public sealed class R3S2GptSlotHalfWriteTests
{
    private static GptGptOriginal MakeOriginal() => new(
        Lun: 0,
        PrimaryBytes: new byte[512],
        PrimaryLba: 1UL,
        BackupHeaderBytes: new byte[512],
        BackupHeaderLba: 100UL,
        BackupEntriesBytes: new byte[128],
        BackupEntryLba: 2UL);

    [Fact]
    public void PlanRestoresBackupEntriesButNotHeaderWhenHeaderWriteFailed()
    {
        // Entries persisted, header write failed: only the entry stage reached disk.
        var outcome = new GptWriteOutcome(true, false, true, false, true, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Contains(result.Targets, t => t.Role == "primary GPT");
        Assert.Contains(result.Targets, t => t.Role == "backup entries");
        Assert.DoesNotContain(result.Targets, t => t.Role == "backup header");
    }

    [Fact]
    public void PlanIsUnrestorableWhenBackupSnapshotIsMissingAfterHalfWrite()
    {
        var original = new GptGptOriginal(
            Lun: 0,
            PrimaryBytes: new byte[512],
            PrimaryLba: 1UL,
            BackupHeaderBytes: System.Array.Empty<byte>(),
            BackupHeaderLba: 0UL,
            BackupEntriesBytes: System.Array.Empty<byte>(),
            BackupEntryLba: 0UL);
        var outcome = new GptWriteOutcome(true, false, true, false, true, false);

        var result = GptSlotTransaction.Plan(original, outcome);

        Assert.True(result.Diverged);
        Assert.True(result.Unrestorable);
        Assert.Single(result.Targets);
        Assert.Equal("primary GPT", result.Targets[0].Role);
    }

    [Fact]
    public void PlanRestoresBothBackupStagesWhenBothReachedDiskAndCrcInvalid()
    {
        var outcome = new GptWriteOutcome(true, true, true, false, true, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.Contains(result.Targets, t => t.Role == "backup entries");
        Assert.Contains(result.Targets, t => t.Role == "backup header");
    }

    [Fact]
    public void CompatibilityConstructorMirrorsBackupStageFlagsFromBackupWritten()
    {
        var written = new GptWriteOutcome(true, true, true, true);
        Assert.True(written.BackupEntriesWritten);
        Assert.True(written.BackupHeaderWritten);

        var notWritten = new GptWriteOutcome(true, false, true, false);
        Assert.False(notWritten.BackupEntriesWritten);
        Assert.False(notWritten.BackupHeaderWritten);
    }
}
