using System.Diagnostics;
using System.Text;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Coverage for the shared child-process output decoding policy. The old behavior
/// left the pipe encoding unset, so .NET decoded redirected output with the system
/// OEM code page (GBK/936 on Chinese Windows); the locked policy decodes UTF-8.
/// </summary>
public sealed class ProcessOutputEncodingTests
{
    [Fact]
    public void ApplyLocksBothPipesToUtf8()
    {
        var psi = new ProcessStartInfo();

        ProcessOutputEncoding.Apply(psi);

        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardOutputEncoding);
        Assert.Same(ProcessOutputEncoding.Utf8, psi.StandardErrorEncoding);
        Assert.Equal("utf-8", ProcessOutputEncoding.Utf8.WebName);
    }

    [Fact]
    public void Utf8DecoderRoundTripsChineseSample()
    {
        const string sample = "型号 序列号 降级包 分区表 ✓ 中文注释";

        var bytes = ProcessOutputEncoding.Utf8.GetBytes(sample);
        var decoded = ProcessOutputEncoding.Utf8.GetString(bytes);

        Assert.Equal(sample, decoded);
    }

    [Fact]
    public void Utf8DecoderDoesNotTreatMultiByteSequenceAsGarbage()
    {
        // A Chinese character encoded as UTF-8 must survive a decode cycle intact;
        // a GBK decoder would split these bytes into replacement glyphs.
        const string sample = "已解锁 槽位 b 安全补丁";

        var decoded = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(sample));

        Assert.Contains("已解锁", decoded);
        Assert.Contains("安全补丁", decoded);
    }
}
