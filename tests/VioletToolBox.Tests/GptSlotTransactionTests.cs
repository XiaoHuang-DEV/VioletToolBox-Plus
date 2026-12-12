using System.Linq;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class GptSlotTransactionTests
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
    public void PlanDoesNotRollBackWhenBothTablesVerify()
    {
        var outcome = new GptWriteOutcome(true, true, true, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.False(result.NeedsRollback);
        Assert.False(result.Diverged);
        Assert.Empty(result.Targets);
    }

    [Fact]
    public void PlanRollsBackBothTablesWhenPrimaryWriteFailed()
    {
        var outcome = new GptWriteOutcome(false, true, false, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Equal(3, result.Targets.Count);
        Assert.Contains(result.Targets, target => target.Role == "primary GPT");
        Assert.Contains(result.Targets, target => target.Role == "backup entries");
        Assert.Contains(result.Targets, target => target.Role == "backup header");
    }

    [Fact]
    public void PlanStillRestoresPrimaryWhenOnlyPrimaryWriteFailed()
    {
        var outcome = new GptWriteOutcome(false, false, false, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        var target = Assert.Single(result.Targets);
        Assert.Equal("primary GPT", target.Role);
    }

    [Fact]
    public void PlanMarksDivergedAndRestoresPrimaryWhenBackupNotMirrored()
    {
        var outcome = new GptWriteOutcome(true, false, true, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        var target = Assert.Single(result.Targets);
        Assert.Equal("primary GPT", target.Role);
    }

    [Fact]
    public void PlanRestoresPrimaryForTheUnverifiedOutcomeTheWriterReportsOnAbort()
    {
        // EdlGptSlotService reports this shape when one LUN aborts mid-write: the primary may
        // already be on the device, nothing was verified, and no backup stage ran. The
        // planner must turn that into a primary restore rather than a silent no-op.
        var outcome = new GptWriteOutcome(true, false, false, false, false, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        var target = Assert.Single(result.Targets);
        Assert.Equal("primary GPT", target.Role);
    }

    [Fact]
    public void PlanRestoresBothTablesOnPrimaryCrcMismatch()
    {
        var outcome = new GptWriteOutcome(true, true, false, true);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Equal(3, result.Targets.Count);
        Assert.Contains(result.Targets, target => target.Role == "primary GPT");
    }

    [Fact]
    public void PlanRollsBackBackupOnBackupCrcMismatch()
    {
        var outcome = new GptWriteOutcome(true, true, true, false);

        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        Assert.True(result.NeedsRollback);
        Assert.True(result.Diverged);
        Assert.Equal(2, result.Targets.Count);
    }

    [Fact]
    public void RollbackFailedMarkerIsSetByServiceAfterPlanning()
    {
        var outcome = new GptWriteOutcome(true, true, false, true);
        var result = GptSlotTransaction.Plan(MakeOriginal(), outcome);

        result.RollbackFailed = true;

        Assert.True(result.RollbackFailed);
        Assert.False(result.RolledBack);
    }

    [Fact]
    public void DivergenceWithoutCapturedBackupIsUnrestorable()
    {
        var original = new GptGptOriginal(
            Lun: 0,
            PrimaryBytes: new byte[512],
            PrimaryLba: 1UL,
            BackupHeaderBytes: System.Array.Empty<byte>(),
            BackupHeaderLba: 0UL,
            BackupEntriesBytes: System.Array.Empty<byte>(),
            BackupEntryLba: 0UL);
        var outcome = new GptWriteOutcome(true, true, true, false);

        var result = GptSlotTransaction.Plan(original, outcome);

        Assert.True(result.Diverged);
        Assert.False(result.NeedsRollback);
        Assert.True(result.Unrestorable);
    }
}
