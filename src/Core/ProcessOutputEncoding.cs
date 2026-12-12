using System.Diagnostics;
using System.Text;

namespace VioletToolBox.Core;

/// <summary>
/// Shared output decoding policy for redirected child processes. adb, fastboot,
/// aria2c and EDL loaders emit UTF-8; leaving the encoding unset makes .NET fall
/// back to the system OEM code page, which garbles non-ASCII output on Chinese
/// Windows (GBK/936).
/// </summary>
public static class ProcessOutputEncoding
{
    /// <summary>UTF-8 decoder used for both standard output and standard error.</summary>
    public static readonly Encoding Utf8 = Encoding.UTF8;

    /// <summary>Locks both redirected pipes onto UTF-8 decoding.</summary>
    public static void Apply(ProcessStartInfo startInfo)
    {
        startInfo.StandardOutputEncoding = Utf8;
        startInfo.StandardErrorEncoding = Utf8;
    }
}
