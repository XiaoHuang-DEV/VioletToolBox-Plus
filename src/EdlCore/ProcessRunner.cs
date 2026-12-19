using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core;

namespace OplusEdlTool.Services
{
    public static class ProcessRunner
    {
        private const int MaxLogChars = 4 * 1024 * 1024;
        private const int MaxTraceRoundBytes = 64 * 1024;
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(45);

        private static readonly Regex PercentCompleteRegex =
            new(@"(?i)percentage\s*complete\D*(\d{1,3})", RegexOptions.Compiled);
        private static readonly Regex PercentRegex =
            new(@"(\d{1,3})\s*%", RegexOptions.Compiled);
        private static readonly Regex PartitionLabelRegex =
            new(@"label\s*[=:]\s*[""']?([a-zA-Z0-9_]+)[""']?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PartitionForRegex =
            new(@"for\s+['""]([a-zA-Z0-9_]+)['""]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PartitionPhraseRegex =
            new(@"partition\s+['""]([a-zA-Z0-9_]+)['""]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PartitionActionRegex =
            new(@"(?:Writing|Flashing|Programming)\s+['""]?([a-zA-Z0-9_]+)['""]?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly string[] SkipPartitionLabels = { "PrimaryGPT", "BackupGPT", "test", "read", "write", "ping" };

        public static bool VerboseLogging { get; set; } = false;

        private sealed record TrackedProcess(Process Process, string Owner);

        private static readonly ConcurrentDictionary<Guid, TrackedProcess> RunningProcesses = new();
        private static readonly AsyncLocal<string?> CurrentOwner = new();

        /// <summary>
        /// Marks every child process started inside the returned scope as belonging to
        /// <paramref name="owner"/>. Stop handlers can then terminate only their own
        /// channel instead of every process in the application.
        /// </summary>
        public static IDisposable WithOwner(string owner)
        {
            var previous = CurrentOwner.Value;
            CurrentOwner.Value = owner;
            return new OwnerScope(previous);
        }

        private sealed class OwnerScope : IDisposable
        {
            private readonly string? _previous;
            private bool _disposed;

            public OwnerScope(string? previous) => _previous = previous;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                CurrentOwner.Value = _previous;
            }
        }

        /// <summary>Terminates every tracked child process. Used only during application shutdown.</summary>
        public static void KillAll()
        {
            foreach (var entry in RunningProcesses)
            {
                KillEntry(entry.Value);
            }
        }

        /// <summary>Terminates only child processes started under <paramref name="owner"/>.</summary>
        public static void KillAllOwned(string owner)
        {
            foreach (var entry in RunningProcesses)
            {
                if (string.Equals(entry.Value.Owner, owner, StringComparison.Ordinal))
                    KillEntry(entry.Value);
            }
        }

        private static void KillEntry(TrackedProcess tracked)
        {
            try
            {
                if (!tracked.Process.HasExited)
                {
                    tracked.Process.Kill(entireProcessTree: true);
                    tracked.Process.WaitForExit(3000);
                }
            }
            catch
            {
                // Process may already be gone.
            }
        }

        private static string GetWorkDir()
        {
            return WorkspacePaths.Combine("Edl");
        }

        public static Task<(int, string)> RunAsync(
            string fileName,
            string args,
            string workingDir,
            System.Action<string>? onLine = null,
            System.Action<int>? onPercent = null,
            TimeSpan? timeout = null,
            System.Collections.Generic.IReadOnlyDictionary<string, string>? envOverrides = null,
            CancellationToken cancellationToken = default)
        {
            var psi = BuildRawStartInfo(fileName, args, workingDir);
            ApplyEnvOverrides(psi, envOverrides);
            return RunCoreAsync(psi, onLine, onPercent, timeout, cancellationToken);
        }

        public static Task<(int, string)> RunAsync(
            string fileName,
            System.Collections.Generic.IEnumerable<string> arguments,
            string workingDir,
            System.Action<string>? onLine = null,
            System.Action<int>? onPercent = null,
            TimeSpan? timeout = null,
            System.Collections.Generic.IReadOnlyDictionary<string, string>? envOverrides = null,
            CancellationToken cancellationToken = default)
        {
            var psi = BuildStartInfo(fileName, workingDir, arguments);
            ApplyEnvOverrides(psi, envOverrides);
            return RunCoreAsync(psi, onLine, onPercent, timeout, cancellationToken);
        }

        /// <summary>
        /// Raw-argument overload: callers pass a pre-joined argument string, so it must land in
        /// <see cref="ProcessStartInfo.Arguments"/> untouched instead of ArgumentList quoting.
        /// Both pipes are locked onto UTF-8 so loader output with Chinese characters decodes
        /// without the OEM code page. Kept internal for the encoding contract tests.
        /// </summary>
        internal static ProcessStartInfo BuildRawStartInfo(string fileName, string args, string workingDir)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            ProcessOutputEncoding.Apply(psi);
            return psi;
        }

        /// <summary>
        /// Argument-list overload: each token goes through ArgumentList so the shell quoting
        /// stays explicit. Both pipes are locked onto UTF-8; kept internal for the encoding
        /// contract tests.
        /// </summary>
        internal static ProcessStartInfo BuildStartInfo(
            string fileName,
            string workingDir,
            System.Collections.Generic.IEnumerable<string>? arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            if (arguments != null)
            {
                foreach (var argument in arguments)
                {
                    psi.ArgumentList.Add(argument ?? string.Empty);
                }
            }
            ProcessOutputEncoding.Apply(psi);
            return psi;
        }

        /// <summary>
        /// Applies per-child environment variables without touching the parent process environment.
        /// A null or empty override set leaves the inherited environment untouched.
        /// </summary>
        private static void ApplyEnvOverrides(
            ProcessStartInfo psi,
            System.Collections.Generic.IReadOnlyDictionary<string, string>? envOverrides)
        {
            if (envOverrides == null) return;
            foreach (var entry in envOverrides)
            {
                if (string.IsNullOrWhiteSpace(entry.Key)) continue;
                psi.Environment[entry.Key] = entry.Value ?? string.Empty;
            }
        }

        private static async Task<(int, string)> RunCoreAsync(
            ProcessStartInfo psi,
            System.Action<string>? onLine,
            System.Action<int>? onPercent,
            TimeSpan? timeout,
            CancellationToken cancellationToken)
        {
            using var p = new Process { StartInfo = psi };
            var owner = CurrentOwner.Value ?? "global";
            var sb = new StringBuilder();
            var sbLock = new object();

            void Append(string line)
            {
                lock (sbLock)
                {
                    if (sb.Length >= MaxLogChars) return;
                    var remaining = MaxLogChars - sb.Length;
                    if (line.Length > remaining)
                    {
                        sb.Append(line.AsSpan(0, Math.Max(0, remaining)));
                        return;
                    }
                    sb.AppendLine(line);
                }
            }

            string? lastFlashedPartition = null;
            void ParseLine(string line) => ParseAndLogPartition(line, onLine, ref lastFlashedPartition);

            using var cts = new CancellationTokenSource();
            Task? traceMonitorTask = null;
            var started = false;
            using var processCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var effectiveTimeout = timeout ?? DefaultTimeout;
            if (effectiveTimeout > TimeSpan.Zero)
                processCts.CancelAfter(effectiveTimeout);

            p.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null)
                {
                    Append(e.Data);
                    try
                    {
                        var line = e.Data;

                        if (VerboseLogging && onLine != null && !string.IsNullOrWhiteSpace(line))
                        {
                            onLine.Invoke("[fh_loader] " + line);
                        }

                        ParseLine(line);

                        if (onPercent != null && TryParsePercent(line, out var percent))
                        {
                            onPercent.Invoke(percent);
                        }
                    }
                    catch (Exception ex)
                    {
                        Append("[line parse error] " + ex.Message);
                    }
                }
            };
            p.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null)
                {
                    Append(e.Data);
                    if (VerboseLogging && onLine != null && !string.IsNullOrWhiteSpace(e.Data))
                    {
                        onLine.Invoke("[fh_loader ERR] " + e.Data);
                    }
                }
            };

            p.EnableRaisingEvents = true;
            Guid runId = Guid.NewGuid();
            p.Exited += (_, _) => RunningProcesses.TryRemove(runId, out _);
            try
            {
                RunningProcesses[runId] = new TrackedProcess(p, owner);
                p.Start();
                started = true;
                traceMonitorTask = MonitorPortTraceAsync(ParseLine, Append, cts.Token);
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                await p.WaitForExitAsync(processCts.Token);
                p.WaitForExit();
            }
            catch (OperationCanceledException)
            {
                var exitedAfterKill = !started;
                if (started)
                {
                    try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
                    try
                    {
                        await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
                        exitedAfterKill = true;
                    }
                    catch
                    {
                        // The process may ignore termination; report it instead of waiting forever.
                    }
                }
                Append(cancellationToken.IsCancellationRequested
                    ? "[process cancelled]"
                    : $"[process timeout after {effectiveTimeout.TotalSeconds:F0}s]");
                if (started && !exitedAfterKill)
                    Append("[process did not exit within 5s after kill]");
                return (-1, sb.ToString());
            }
            finally
            {
                cts.Cancel();
                if (traceMonitorTask != null)
                {
                    try { await traceMonitorTask; } catch { }
                }
                RunningProcesses.TryRemove(runId, out _);
            }

            try { if (p.ExitCode == 0) onPercent?.Invoke(100); } catch { }
            return (p.ExitCode, sb.ToString());
        }

        internal static bool TryParsePercent(string line, out int percent)
        {
            percent = 0;

            var match = PercentCompleteRegex.Match(line);
            if (!match.Success)
            {
                match = PercentRegex.Match(line);
            }

            if (!match.Success || !int.TryParse(match.Groups[1].ValueSpan, out var parsed))
            {
                return false;
            }

            percent = Math.Max(0, Math.Min(100, parsed));
            return true;
        }

        internal static void ParseAndLogPartition(string line, Action<string>? onLine, ref string? lastPartition)
        {
            if (onLine == null || string.IsNullOrWhiteSpace(line)) return;

            string? partition = null;

            var m1 = PartitionLabelRegex.Match(line);
            if (m1.Success) partition = m1.Groups[1].Value;

            if (partition == null)
            {
                var m2 = PartitionForRegex.Match(line);
                if (m2.Success) partition = m2.Groups[1].Value;
            }

            if (partition == null)
            {
                var m3 = PartitionPhraseRegex.Match(line);
                if (m3.Success) partition = m3.Groups[1].Value;
            }

            if (partition == null)
            {
                var m4 = PartitionActionRegex.Match(line);
                if (m4.Success) partition = m4.Groups[1].Value;
            }

            if (partition != null)
            {
                foreach (var skip in SkipPartitionLabels)
                {
                    if (partition.Equals(skip, StringComparison.OrdinalIgnoreCase))
                        return;
                }

                if (partition != lastPartition)
                {
                    lastPartition = partition;
                    onLine.Invoke($"Flashing: {partition}");
                }
            }
        }

        private static Task MonitorPortTraceAsync(Action<string> parseLine, Action<string> append, CancellationToken ct)
        {
            var traceFile = Path.Combine(GetWorkDir(), "port_trace.txt");
            return MonitorTraceFileAsync(traceFile, parseLine, append, ct);
        }

        internal static async Task MonitorTraceFileAsync(string traceFile, Action<string> parseLine, Action<string> append, CancellationToken ct)
        {
            long lastPosition = 0;

            if (File.Exists(traceFile))
            {
                try { lastPosition = new FileInfo(traceFile).Length; } catch { }
            }

            var buffer = new byte[MaxTraceRoundBytes];
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(100, ct);

                    if (!File.Exists(traceFile)) continue;

                    var fileInfo = new FileInfo(traceFile);
                    var length = fileInfo.Length;
                    if (length < lastPosition)
                    {
                        // Trace file was truncated or recreated; restart scanning from the head.
                        lastPosition = 0;
                        continue;
                    }
                    if (length == lastPosition) continue;

                    var available = length - lastPosition;
                    var toRead = (int)Math.Min(available, MaxTraceRoundBytes);
                    using var fs = new FileStream(
                        traceFile,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite,
                        1,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    fs.Seek(lastPosition, SeekOrigin.Begin);
                    var read = await fs.ReadAsync(buffer.AsMemory(0, toRead), ct);
                    if (read <= 0) continue;
                    lastPosition += read;

                    var newContent = Encoding.UTF8.GetString(buffer, 0, read);

                    var lines = newContent.Split('\n');
                    foreach (var line in lines)
                    {
                        parseLine(line);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    append("[trace monitor error] " + ex.Message);
                }
            }
        }
    }
}
