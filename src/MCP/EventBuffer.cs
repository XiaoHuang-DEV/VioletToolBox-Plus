using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace WpfApp1.MCP;

/// <summary>Thread-safe bounded buffer for bridge events (log / progress / done / confirm).</summary>
internal sealed class EventBuffer
{
    private const int MaxEvents = 2000;
    private readonly ConcurrentQueue<(long Seq, string Method, object? Args)> _items = new();
    private long _seq;
    private long _dropped;

    public void Push(string method, object? args)
    {
        var seq = Interlocked.Increment(ref _seq);
        _items.Enqueue((seq, method, args));
        while (_items.Count > MaxEvents && _items.TryDequeue(out _))
            Interlocked.Increment(ref _dropped);
    }

    public object Snapshot(long afterSeq)
    {
        var list = new List<object>();
        long last = afterSeq;
        foreach (var (seq, method, args) in _items)
        {
            if (seq <= afterSeq) continue;
            last = seq;
            list.Add(new { seq, method, args });
        }
        var firstSeq = _items.TryPeek(out var first) ? first.Seq : 0;
        var dropped = Interlocked.Read(ref _dropped);
        var hasMore = dropped > 0 && firstSeq > 0 && afterSeq < firstSeq - 1;
        return new { events = list, lastSeq = last, hasMore };
    }
}
