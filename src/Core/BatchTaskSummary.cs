namespace VioletToolBox.Core;

/// <summary>
/// Accumulator for queued per-item device operations (batch push/pull, APK
/// install, freeze, clear data). Pure bookkeeping: the caller performs the work
/// and records each outcome; the summary exposes counts and the failed targets
/// for the completion payload and the log line.
/// </summary>
public sealed class BatchTaskSummary
{
    private readonly List<(string Target, bool Ok, string Error)> _items = new();

    public int Total => _items.Count;
    public int Success { get; private set; }
    public int Failed => Total - Success;

    public IReadOnlyList<string> FailedTargets =>
        _items.Where(i => !i.Ok).Select(i => i.Target).ToList();

    public void Add(string target, bool ok, string? error = null)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ArgumentException("Batch item target is required.", nameof(target));
        _items.Add((target, ok, error ?? ""));
        if (ok) Success++;
    }

    public IReadOnlyList<object> Items =>
        _items.Select(i => (object)new { target = i.Target, ok = i.Ok, error = i.Error }).ToList();

    public object ToReport() => new
    {
        total = Total,
        success = Success,
        failed = Failed,
        failedTargets = FailedTargets,
        items = Items
    };
}
