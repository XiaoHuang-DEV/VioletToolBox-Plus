using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// <c>LongTaskCancelHelper.ActiveDetachedTaskCount</c> is a process-wide counter, so tests that
/// assert on it must not run next to other classes that start detached bodies. Putting those
/// classes in one non-parallel collection keeps the counter stable for the duration of a test.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DetachedTaskCounterGroup
{
    public const string Name = "DetachedTaskCounter";
}
