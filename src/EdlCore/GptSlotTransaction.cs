using System.Collections.Generic;

namespace OplusEdlTool.Services;

/// <summary>
/// Immutable snapshot of the primary and backup GPT bytes captured on a LUN
/// before the slot switch writes anything. Both tables are retained so a failed
/// or corrupted write can be restored byte-for-byte.
/// </summary>
public sealed record GptGptOriginal(
    int Lun,
    byte[] PrimaryBytes,
    ulong PrimaryLba,
    byte[] BackupHeaderBytes,
    ulong BackupHeaderLba,
    byte[] BackupEntriesBytes,
    ulong BackupEntryLba);

/// <summary>
/// Write status and post-write CRC verification observed for one LUN. The
/// backup flags track the two backup write stages separately: the entry array
/// can be persisted while the backup header write still fails, which leaves a
/// half-written backup table that must be rolled back by stage.
/// </summary>
public sealed record GptWriteOutcome(
    bool PrimaryWritten,
    bool BackupWritten,
    bool PrimaryCrcValid,
    bool BackupCrcValid,
    bool BackupEntriesWritten = false,
    bool BackupHeaderWritten = false)
{
    /// <summary>
    /// Compatibility constructor for callers that do not model the backup write
    /// stages; both backup stages are assumed to match the overall backup flag.
    /// </summary>
    public GptWriteOutcome(bool primaryWritten, bool backupWritten, bool primaryCrcValid, bool backupCrcValid)
        : this(primaryWritten, backupWritten, primaryCrcValid, backupCrcValid, backupWritten, backupWritten)
    {
    }
}

/// <summary>
/// A sector range that must be restored from the pre-write snapshot.
/// </summary>
public sealed record GptRollbackTarget(int Lun, ulong Sector, byte[] OriginalBytes, string Role);

/// <summary>
/// Pure decision and result record for one LUN's GPT slot switch. The planner
/// decides which original sectors must be restored; the device service performs
/// the writes and reports back whether rollback succeeded.
/// </summary>
public sealed class GptSlotTransactionResult
{
    public int Lun { get; init; }

    /// <summary>True when at least one captured sector must be restored.</summary>
    public bool NeedsRollback { get; init; }

    /// <summary>Set by the service after every planned target was written back.</summary>
    public bool RolledBack { get; set; }

    /// <summary>Set by the service when a rollback write did not complete.</summary>
    public bool RollbackFailed { get; set; }

    /// <summary>True when the primary and backup tables are known to differ.</summary>
    public bool Diverged { get; set; }

    public IReadOnlyList<GptRollbackTarget> Targets { get; init; } =
        System.Array.Empty<GptRollbackTarget>();

    /// <summary>
    /// True when a backup stage reached the device but no original bytes were captured
    /// for it, so the divergence cannot be repaired automatically. This is tracked
    /// explicitly: a rollback target for the primary table must not mask it.
    /// </summary>
    public bool Unrestorable { get; init; }

    public string Detail { get; init; } = string.Empty;
}

public static class GptSlotTransaction
{
    /// <summary>
    /// Decides which original GPT sectors must be restored after a switch
    /// attempt. Pure arithmetic over the snapshot and outcome; no device calls.
    /// </summary>
    public static GptSlotTransactionResult Plan(GptGptOriginal original, GptWriteOutcome outcome)
    {
        var targets = new List<GptRollbackTarget>();
        var reasons = new List<string>();
        var diverged = false;
        var unrestorable = false;

        void AddBackupEntryStage()
        {
            if (!outcome.BackupEntriesWritten)
            {
                return;
            }
            if (original.BackupEntriesBytes.Length == 0)
            {
                unrestorable = true;
                return;
            }
            targets.AddRange(BackupEntryTargets(original));
        }

        void AddBackupHeaderStage()
        {
            if (!outcome.BackupHeaderWritten)
            {
                return;
            }
            if (original.BackupHeaderBytes.Length == 0)
            {
                unrestorable = true;
                return;
            }
            targets.AddRange(BackupHeaderTargets(original));
        }

        void AddBackupStageTargets()
        {
            AddBackupEntryStage();
            AddBackupHeaderStage();
        }

        if (!outcome.PrimaryWritten)
        {
            // A reported write failure does not prove the sectors were left untouched:
            // the device may have accepted a partial transfer. Restore the captured
            // primary bytes unconditionally instead of trusting the status flag.
            reasons.Add("primary GPT write failed");
            targets.Add(new GptRollbackTarget(
                original.Lun, original.PrimaryLba, original.PrimaryBytes, "primary GPT"));
            diverged = true;
            AddBackupStageTargets();
        }
        else
        {
            if (!outcome.PrimaryCrcValid)
            {
                reasons.Add("primary GPT CRC mismatch");
                targets.Add(new GptRollbackTarget(
                    original.Lun, original.PrimaryLba, original.PrimaryBytes, "primary GPT"));
                AddBackupStageTargets();
                diverged = true;
            }
            else if (!outcome.BackupWritten)
            {
                diverged = true;
                reasons.Add("backup GPT not mirrored");
                targets.Add(new GptRollbackTarget(
                    original.Lun, original.PrimaryLba, original.PrimaryBytes, "primary GPT"));
                // The backup entry array may already have been persisted even though the
                // backup header write did not finish; restore every stage that reached disk.
                AddBackupStageTargets();
            }
            else if (!outcome.BackupCrcValid)
            {
                reasons.Add("backup GPT CRC mismatch");
                AddBackupStageTargets();
                diverged = true;
            }
        }

        return new GptSlotTransactionResult
        {
            Lun = original.Lun,
            NeedsRollback = targets.Count > 0,
            Diverged = diverged,
            Unrestorable = unrestorable,
            Targets = targets,
            Detail = string.Join("; ", reasons)
        };
    }

    private static IEnumerable<GptRollbackTarget> BackupEntryTargets(GptGptOriginal original)
    {
        if (original.BackupEntriesBytes.Length == 0)
            yield break;

        yield return new GptRollbackTarget(
            original.Lun, original.BackupEntryLba, original.BackupEntriesBytes, "backup entries");
    }

    private static IEnumerable<GptRollbackTarget> BackupHeaderTargets(GptGptOriginal original)
    {
        if (original.BackupHeaderBytes.Length == 0)
            yield break;

        yield return new GptRollbackTarget(
            original.Lun, original.BackupHeaderLba, original.BackupHeaderBytes, "backup header");
    }
}
