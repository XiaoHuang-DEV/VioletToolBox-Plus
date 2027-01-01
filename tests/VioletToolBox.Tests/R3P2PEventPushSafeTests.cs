using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3-P2P coverage for the best-effort bridge event dispatch. A listener that
/// throws must not crash the background long task; the failure is captured and
/// recorded instead of escaping the push path.
/// </summary>
public sealed class R3P2PEventPushSafeTests
{
    [Fact]
    public void Invoke_ListenerThrows_DoesNotEscapeAndRecordsFailure()
    {
        Exception? recorded = null;

        Assert.Null(Record.Exception(() => EventPushSafe.Invoke(
            () => throw new InvalidOperationException("boom"),
            ex => recorded = ex)));

        Assert.NotNull(recorded);
        Assert.Equal("boom", recorded!.Message);
    }

    [Fact]
    public void Invoke_Success_DoesNotInvokeFailureRecorder()
    {
        var pushed = false;
        var recorderInvoked = false;

        EventPushSafe.Invoke(() => pushed = true, _ => recorderInvoked = true);

        Assert.True(pushed);
        Assert.False(recorderInvoked);
    }
}
