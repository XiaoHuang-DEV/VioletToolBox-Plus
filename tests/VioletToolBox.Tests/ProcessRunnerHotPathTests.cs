using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class ProcessRunnerHotPathTests
{
    private static readonly string[] ReservedSkipLabels =
        { "PrimaryGPT", "BackupGPT", "test", "read", "write", "ping", "primarygpt" };
    private static readonly string[] DeduplicatedSystemLogs = { "Flashing: system", "Flashing: system_a" };
    private static readonly string[] PrecedenceLogs = { "Flashing: dtbo" };
    private static readonly string[] AppendedTraceLines = { "first", "second", "" };
    private static readonly string[] PrintLinesArguments =
        { "-c", "printf 'label=boot\npercentage complete 42\n'" };

    [Theory]
    [InlineData("label=system", "system")]
    [InlineData("label: \"userdata\"", "userdata")]
    [InlineData("for \"boot\"", "boot")]
    [InlineData("partition 'vendor'", "vendor")]
    [InlineData("Writing 'super'", "super")]
    [InlineData("FLASHING boot", "boot")]
    [InlineData("Programming \"odm\"", "odm")]
    public void ParseAndLogPartitionRecognizesLoaderShapes(string line, string expected)
    {
        var logged = new List<string>();
        string? last = null;

        ProcessRunner.ParseAndLogPartition(line, logged.Add, ref last);

        Assert.Equal(new[] { $"Flashing: {expected}" }, logged);
        Assert.Equal(expected, last);
    }

    [Fact]
    public void ParseAndLogPartitionSkipsReservedLabelsAndKeepsLastPartition()
    {
        var logged = new List<string>();
        string? last = null;

        ProcessRunner.ParseAndLogPartition("label=system", logged.Add, ref last);
        foreach (var skip in ReservedSkipLabels)
        {
            ProcessRunner.ParseAndLogPartition("label=" + skip, logged.Add, ref last);
        }
        ProcessRunner.ParseAndLogPartition("label=system", logged.Add, ref last);
        ProcessRunner.ParseAndLogPartition("label=system_a", logged.Add, ref last);

        Assert.Equal(DeduplicatedSystemLogs, logged);
        Assert.Equal("system_a", last);
    }

    [Fact]
    public void ParseAndLogPartitionKeepsPatternPrecedence()
    {
        var logged = new List<string>();
        string? last = null;

        ProcessRunner.ParseAndLogPartition("label=dtbo for 'boot'", logged.Add, ref last);

        Assert.Equal(PrecedenceLogs, logged);
    }

    [Fact]
    public void ParseAndLogPartitionIgnoresNullCallbackAndBlankLines()
    {
        string? last = "boot";

        ProcessRunner.ParseAndLogPartition("label=system", null, ref last);
        ProcessRunner.ParseAndLogPartition("   ", _ => throw new InvalidOperationException(), ref last);

        Assert.Equal("boot", last);
    }

    [Theory]
    [InlineData("percentage complete 42", true, 42)]
    [InlineData("Percentage Complete ... 7 (88%)", true, 7)]
    [InlineData("Progress 88%", true, 88)]
    [InlineData("Progress 100 %", true, 100)]
    [InlineData("999%", true, 100)]
    [InlineData("0%", true, 0)]
    [InlineData("no percentage here", false, 0)]
    public void TryParsePercentMatchesLegacyRules(string line, bool expected, int expectedPercent)
    {
        var parsed = ProcessRunner.TryParsePercent(line, out var percent);

        Assert.Equal(expected, parsed);
        Assert.Equal(expectedPercent, percent);
    }

    [Fact]
    public async Task MonitorTraceFileSkipsExistingBytesAndReadsAppendedLines()
    {
        var dir = CreateTempDir();
        var traceFile = Path.Combine(dir, "port_trace.txt");
        File.WriteAllText(traceFile, "stale line\n");
        var parsed = new ConcurrentQueue<string>();
        using var cts = new CancellationTokenSource();
        var monitor = ProcessRunner.MonitorTraceFileAsync(traceFile, parsed.Enqueue, _ => { }, cts.Token);
        try
        {
            File.AppendAllText(traceFile, "first\nsecond\n");

            await WaitUntilAsync(() => parsed.Count >= 3, "Trace monitor did not read appended content");

            Assert.Equal(AppendedTraceLines, parsed.ToArray());
        }
        finally
        {
            cts.Cancel();
            await monitor;
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task MonitorTraceFileRestartsFromHeadAfterTruncation()
    {
        var dir = CreateTempDir();
        var traceFile = Path.Combine(dir, "port_trace.txt");
        File.WriteAllText(traceFile, "stale line\n");
        var parsed = new ConcurrentQueue<string>();
        using var cts = new CancellationTokenSource();
        var monitor = ProcessRunner.MonitorTraceFileAsync(traceFile, parsed.Enqueue, _ => { }, cts.Token);
        try
        {
            File.AppendAllText(traceFile, "second line\n");
            await WaitUntilAsync(() => parsed.Contains("second line"), "Trace monitor did not read appended content");

            File.WriteAllText(traceFile, "tiny\n");
            await WaitUntilAsync(() => parsed.Contains("tiny"), "Trace monitor did not restart after truncation");

            Assert.Contains("second line", parsed);
            Assert.Contains("tiny", parsed);
        }
        finally
        {
            cts.Cancel();
            await monitor;
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task MonitorTraceFileReadsLargeOutputInBoundedChunks()
    {
        var dir = CreateTempDir();
        var traceFile = Path.Combine(dir, "port_trace.txt");
        File.WriteAllText(traceFile, string.Empty);
        var chunks = new ConcurrentQueue<string>();
        using var cts = new CancellationTokenSource();
        var monitor = ProcessRunner.MonitorTraceFileAsync(traceFile, chunks.Enqueue, _ => { }, cts.Token);
        try
        {
            var payload = new string('a', 140_000);
            File.WriteAllText(traceFile, payload);

            await WaitUntilAsync(
                () => chunks.Sum(chunk => chunk.Length) == payload.Length,
                "Trace monitor did not read the whole trace payload");

            var sizes = chunks.Select(chunk => chunk.Length).ToArray();
            Assert.All(sizes, size => Assert.InRange(size, 1, 64 * 1024));
            Assert.Equal(payload.Length, sizes.Sum());
            Assert.True(sizes.Length >= 2);
        }
        finally
        {
            cts.Cancel();
            await monitor;
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task RunAsyncReportsPercentAndPartitionLinesFromStdout()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

        var dir = CreateTempDir();
        try
        {
            var logged = new ConcurrentQueue<string>();
            var percents = new ConcurrentQueue<int>();
            var (exitCode, output) = await ProcessRunner.RunAsync(
                "/bin/sh",
                PrintLinesArguments,
                dir,
                onLine: logged.Enqueue,
                onPercent: percents.Enqueue);

            Assert.Equal(0, exitCode);
            Assert.Contains("Flashing: boot", logged);
            Assert.Contains(42, percents);
            Assert.Contains(100, percents);
            Assert.Contains("percentage complete 42", output, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vtb_process_runner_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }
            await Task.Delay(20);
        }

        Assert.True(condition(), message);
    }
}