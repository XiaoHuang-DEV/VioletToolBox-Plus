using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

public class ProcessRunnerEnvOverrideTests
{
    [Fact]
    public async Task WithEnvOverridesAppliesChildTempVarsToScratchUnderWorkDir()
    {
        var root = Path.Combine(Path.GetTempPath(), "vtb_env_" + Guid.NewGuid().ToString("N"));
        var scratch = Path.Combine(root, "scratch");
        Directory.CreateDirectory(scratch);
        try
        {
            var (fileName, arguments) = GetPrintEnvCommand();
            var envOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TEMP"] = scratch,
                ["TMP"] = scratch,
                ["TMPDIR"] = scratch
            };

            var (exitCode, output) = await ProcessRunner.RunAsync(
                fileName, arguments, root, envOverrides: envOverrides);

            Assert.Equal(0, exitCode);
            // The child must report the overridden value for every temp variable it prints,
            // so each printed line equals the scratch directory and none falls back to the host temp.
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(3, lines.Length);
            Assert.All(lines, line => Assert.Equal(scratch, line));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task WithoutEnvOverridesDoesNotInjectScratchTempVars()
    {
        var root = Path.Combine(Path.GetTempPath(), "vtb_env_" + Guid.NewGuid().ToString("N"));
        var scratch = Path.Combine(root, "scratch");
        Directory.CreateDirectory(scratch);
        try
        {
            var (fileName, arguments) = GetPrintEnvCommand();

            var (_, output) = await ProcessRunner.RunAsync(fileName, arguments, root);

            Assert.DoesNotContain(scratch, output);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static (string FileName, string[] Arguments) GetPrintEnvCommand()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return ("cmd.exe", new[] { "/c", "echo %TEMP%& echo %TMP%& echo %TMPDIR%" });
        return ("/bin/sh", new[] { "-c", "printf '%s\\n%s\\n%s\\n' \"$TEMP\" \"$TMP\" \"$TMPDIR\"" });
    }
}
