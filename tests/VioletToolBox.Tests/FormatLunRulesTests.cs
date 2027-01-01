using System.Text.Json;
using OplusEdlTool.Services;
using VioletToolBox.Core;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// G5-1 regression: formatting a LUN must fail closed. LUN0 (holds the primary/backup
/// GPT and the boot chain) is always rejected, and a non-zero LUN is accepted only when
/// every entry belongs to the data/state partition class. The guard runs before any
/// FormatLunAsync dispatch; a correct confirm word cannot replace this hard precondition.
/// </summary>
public sealed class FormatLunRulesTests
{
    private static readonly IReadOnlyList<string> EmptyNames = Array.Empty<string>();
    private static readonly IReadOnlyList<string> GptName = new[] { "PRIMARYGPT" };
    private static readonly IReadOnlyList<string> DataNames = new[] { "USERDATA", "METADATA" };
    private static readonly IReadOnlyList<string> FrpDataNames = new[] { "frp", "userdata" };

    private static PartitionEntry Entry(string name, int lun) => new()
    {
        Name = name,
        Lun = lun,
        FirstLBA = 10,
        LastLBA = 20,
        SizeBytes = 11 * 4096
    };

    [Fact]
    public void GuardRejectsLun0EvenWhenEntriesLookLikeDataPartitions()
    {
        // The hard gate rejects LUN0 before the service FormatLunAsync call site is reached;
        // a correct FORMAT-LUN0 confirm word does not waive this precondition.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardFormatLun(0, new[] { Entry("userdata", 0) }));
        Assert.Contains("LUN0", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PrimaryGPT")]
    [InlineData("BackupGPT")]
    [InlineData("gpt_main")]
    [InlineData("gpt_backup")]
    public void GuardRejectsLunCarryingGptOrBackupTableEntry(string gptEntry)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardFormatLun(1, new[] { Entry(gptEntry, 1) }));
        Assert.Contains("GPT", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("super")]
    [InlineData("system")]
    [InlineData("vendor")]
    [InlineData("abl_a")]
    [InlineData("xbl_b")]
    [InlineData("tz")]
    [InlineData("hyp")]
    [InlineData("vbmeta")]
    [InlineData("boot")]
    [InlineData("vendor_boot")]
    [InlineData("modem")]
    [InlineData("dtbo")]
    public void GuardRejectsLunCarryingCriticalBootOrDynamicEntry(string criticalEntry)
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardFormatLun(1, new[] { Entry(criticalEntry, 1) }));
    }

    [Fact]
    public void GuardAllowsPureDataStateLun()
    {
        WebUIBridge.GuardFormatLun(5, new[]
        {
            Entry("userdata", 5),
            Entry("metadata", 5),
            Entry("frp", 5)
        });
    }

    [Fact]
    public void GuardRejectsLunWithNoRecognizedEntries()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardFormatLun(5, Array.Empty<PartitionEntry>()));
    }

    [Fact]
    public void GuardRejectsUnknownPartitionClassFailClosed()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardFormatLun(5, new[] { Entry("vendor_cache_unknown", 5) }));
        Assert.Contains("fail-closed", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RuleIsCaseInsensitiveForGptAndDataNames()
    {
        Assert.NotNull(FormatLunRules.RejectionReason(1, GptName));
        Assert.Null(FormatLunRules.RejectionReason(5, DataNames));
    }

    [Fact]
    public void ServerReservedLunGuardRejectsLun0WithoutDeviceTable()
    {
        Assert.NotNull(FormatLunRules.TryGetReservedLunReason(0));
        Assert.Null(FormatLunRules.TryGetReservedLunReason(1));
    }

    [Fact]
    public void RuleRejectsWhenTableReadYieldsNoEntriesForTheLun()
    {
        Assert.NotNull(FormatLunRules.RejectionReason(5, EmptyNames));
        Assert.NotNull(FormatLunRules.RejectionReason(5, null!));
    }

    [Theory]
    [InlineData("persist")]
    [InlineData("sns")]
    [InlineData("secdata")]
    public void GuardRejectsLunCarryingIrreplaceableStateEntry(string stateEntry)
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardFormatLun(1, new[] { Entry(stateEntry, 1) }));
    }

    [Fact]
    public void GuardKeepsFrpOnDataOnlyLunAsDesigned()
    {
        // frp only holds the reset-protection lock flag; it stays eligible on a data-only LUN,
        // still gated by the FORMAT-LUN{n} confirm word.
        Assert.Null(FormatLunRules.RejectionReason(5, FrpDataNames));
    }

    [Fact]
    public void RequireConfirmRejectsWrongOrMissingWord()
    {
        Assert.Throws<InvalidOperationException>(() => InvokeConfirm(new { confirm = "WRONG" }, "FORMAT-LUN0"));
        Assert.Throws<InvalidOperationException>(() => InvokeConfirm(new { }, "FORMAT-LUN0"));
    }

    [Fact]
    public void RequireConfirmAcceptsExactWord()
    {
        InvokeConfirm(new { confirm = "FORMAT-LUN0" }, "FORMAT-LUN0");
    }

    private static void InvokeConfirm(object request, string expected)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
        WebUIBridge.RequireConfirm(doc.RootElement, expected);
    }
}
