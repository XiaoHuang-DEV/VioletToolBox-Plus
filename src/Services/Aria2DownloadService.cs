using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core;

namespace SmartTool
{
    internal sealed class Aria2DownloadProgress
    {
        public double Percentage { get; init; }
        public double SpeedMegabytesPerSecond { get; init; }
        public string SpeedText { get; init; } = string.Empty;
        public string EtaText { get; init; } = string.Empty;
        public int ConnectionCount { get; init; }
    }

    internal sealed class Aria2DownloadResult
    {
        public bool Succeeded { get; init; }
        public int? ExitCode { get; init; }
        public string ErrorMessage { get; init; } = string.Empty;
    }

    internal static class Aria2DownloadService
    {
        private static readonly Regex PercentRegex =
            new(@"\((?<value>\d{1,3})%\)", RegexOptions.Compiled);

        private static readonly Regex SpeedRegex =
            new(@"DL:(?<value>[^\s\]]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex EtaRegex =
            new(@"ETA:(?<value>[^\s\]]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ConnectionRegex =
            new(@"CN:(?<value>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SizeValueRegex =
            new(@"^(?<number>\d+(?:\.\d+)?)(?<unit>[KMGTP]?i?B)$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string? ResolveExecutablePath()
        {
            var candidates = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "exe", "aria2c.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aria2c.exe"),
                // Development fallback: src\bin\<Configuration>\net10.0-windows resolves to the repository root.
                Path.GetFullPath(Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "..", "..", "..", "..", "vendor", "exe", "aria2c.exe"))
            };

            return candidates.FirstOrDefault(File.Exists);
        }

        /// <summary>
        /// Builds the redirected start info for an aria2c child process. Both pipes are locked
        /// onto UTF-8; aria2c progress/log lines may carry non-ASCII text, and leaving the
        /// encoding unset falls back to the system OEM code page. Kept internal so the encoding
        /// contract can be exercised from the test assembly; the bridge download launcher reuses
        /// the same factory.
        /// </summary>
        internal static ProcessStartInfo BuildStartInfo(string aria2Path, string arguments, string workingDirectory)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = aria2Path,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory
            };
            ProcessOutputEncoding.Apply(startInfo);
            return startInfo;
        }

        public static string BuildArguments(
            string url,
            string outputDirectory,
            string outputFileName,
            int splitCount = 16,
            IEnumerable<string>? headers = null)
        {
            int split = Math.Clamp(splitCount, 1, 32);
            int maxConnectionPerServer = Math.Min(split, 16);
            var arguments = new List<string>
            {
                "--continue=true",
                "--allow-overwrite=false",
                "--auto-file-renaming=false",
                "--file-allocation=none",
                "--summary-interval=1",
                "--console-log-level=notice",
                "--max-tries=5",
                "--retry-wait=2",
                "--connect-timeout=15",
                "--timeout=30",
                $"--split={split}",
                $"--max-connection-per-server={maxConnectionPerServer}",
                "--min-split-size=1M",
                $"--dir={QuoteArgument(outputDirectory)}"
            };

            if (!string.IsNullOrWhiteSpace(outputFileName))
            {
                arguments.Add($"--out={QuoteArgument(outputFileName)}");
            }

            if (headers != null)
            {
                foreach (string header in headers.Where(value => !string.IsNullOrWhiteSpace(value)))
                {
                    arguments.Add($"--header={QuoteArgument(header.Trim())}");
                }
            }

            arguments.Add(QuoteArgument(url));
            return string.Join(" ", arguments);
        }

        private static readonly TimeSpan OverallDownloadTimeout = TimeSpan.FromMinutes(30);
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> TargetLocks =
            new(StringComparer.OrdinalIgnoreCase);

        public static async Task<Aria2DownloadResult> DownloadAsync(
            string url,
            string outputPath,
            int splitCount,
            Action<Aria2DownloadProgress>? progressCallback = null,
            CancellationToken cancellationToken = default,
            long? expectedSize = null,
            IEnumerable<string>? headers = null)
        {
            string? aria2Path = ResolveExecutablePath();
            if (aria2Path == null)
            {
                return new Aria2DownloadResult
                {
                    ErrorMessage = "未找到 aria2c.exe"
                };
            }

            string fullOutputPath = Path.GetFullPath(outputPath);
            string outputDirectory = Path.GetDirectoryName(fullOutputPath)
                ?? throw new InvalidOperationException("下载文件的保存目录无效。");
            string outputFileName = Path.GetFileName(fullOutputPath);
            Directory.CreateDirectory(outputDirectory);

            var gate = TargetLocks.GetOrAdd(fullOutputPath, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var startInfo = BuildStartInfo(
                    aria2Path,
                    BuildArguments(url, outputDirectory, outputFileName, splitCount, headers),
                    outputDirectory);

                using var process = new Process
                {
                    StartInfo = startInfo
                };

                var recentOutput = new Queue<string>();
                object outputLock = new();

                void HandleOutput(string line)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        return;
                    }

                    lock (outputLock)
                    {
                        recentOutput.Enqueue(line.Trim());
                        while (recentOutput.Count > 12)
                        {
                            recentOutput.Dequeue();
                        }
                    }

                    if (TryParseProgress(line, out Aria2DownloadProgress progress))
                    {
                        progressCallback?.Invoke(progress);
                    }
                }

                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                linkedCts.CancelAfter(OverallDownloadTimeout);

                Task? stdoutTask = null;
                Task? stderrTask = null;
                try
                {
                    if (!process.Start())
                    {
                        return new Aria2DownloadResult
                        {
                            ErrorMessage = "aria2c 进程启动失败"
                        };
                    }

                    stdoutTask = ConsumeOutputAsync(
                        process.StandardOutput,
                        HandleOutput,
                        linkedCts.Token);
                    stderrTask = ConsumeOutputAsync(
                        process.StandardError,
                        HandleOutput,
                        linkedCts.Token);

                    using CancellationTokenRegistration registration = linkedCts.Token.Register(() =>
                    {
                        try
                        {
                            if (!process.HasExited)
                            {
                                process.Kill(entireProcessTree: true);
                            }
                        }
                        catch
                        {
                        }
                    });

                    await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

                    int exitCode = process.ExitCode;
                    bool succeeded = exitCode == 0 && SizeMatches(fullOutputPath, expectedSize);
                    string errorMessage = string.Empty;
                    if (!succeeded)
                    {
                        lock (outputLock)
                        {
                            errorMessage = recentOutput.Count > 0
                                ? string.Join(" | ", recentOutput)
                                : $"aria2c 退出码：{exitCode}";
                        }
                    }

                    return new Aria2DownloadResult
                    {
                        Succeeded = succeeded,
                        ExitCode = exitCode,
                        ErrorMessage = errorMessage
                    };
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    await DrainOutputsAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                    return new Aria2DownloadResult
                    {
                        ErrorMessage = "aria2c 下载整体超时（30 分钟）"
                    };
                }
                catch (OperationCanceledException)
                {
                    await DrainOutputsAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                    throw;
                }
                catch (Exception ex)
                {
                    await DrainOutputsAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                    return new Aria2DownloadResult
                    {
                        ErrorMessage = ex.Message
                    };
                }
            }
            finally
            {
                gate.Release();
                if (gate.CurrentCount == 1)
                {
                    TargetLocks.TryRemove(fullOutputPath, out _);
                }
            }
        }

        private static bool SizeMatches(string path, long? expectedSize)
        {
            if (expectedSize is not { } size || size <= 0)
            {
                return true;
            }

            return File.Exists(path) && new FileInfo(path).Length == size;
        }

        private static async Task DrainOutputsAsync(Task? stdoutTask, Task? stderrTask)
        {
            Task[] tasks = new Task?[] { stdoutTask, stderrTask }
                .Where(t => t is not null)
                .Select(t => t!)
                .ToArray();
            if (tasks.Length == 0)
            {
                return;
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
        }

        private static async Task ConsumeOutputAsync(
            StreamReader reader,
            Action<string> outputCallback,
            CancellationToken cancellationToken)
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null)
                {
                    return;
                }

                outputCallback(line);
            }
        }

        private static bool TryParseProgress(
            string line,
            out Aria2DownloadProgress progress)
        {
            Match percentMatch = PercentRegex.Match(line);
            Match speedMatch = SpeedRegex.Match(line);
            Match etaMatch = EtaRegex.Match(line);
            Match connectionMatch = ConnectionRegex.Match(line);

            if (!percentMatch.Success && !speedMatch.Success &&
                !etaMatch.Success && !connectionMatch.Success)
            {
                progress = null!;
                return false;
            }

            double percentage = 0;
            if (percentMatch.Success)
            {
                double.TryParse(
                    percentMatch.Groups["value"].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out percentage);
            }

            string speedText = speedMatch.Success
                ? speedMatch.Groups["value"].Value
                : string.Empty;
            string etaText = etaMatch.Success
                ? etaMatch.Groups["value"].Value
                : string.Empty;
            int connectionCount = 0;
            if (connectionMatch.Success)
            {
                int.TryParse(
                    connectionMatch.Groups["value"].Value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out connectionCount);
            }

            progress = new Aria2DownloadProgress
            {
                Percentage = Math.Clamp(percentage, 0, 100),
                SpeedMegabytesPerSecond = ConvertSizeTextToMegabytes(speedText),
                SpeedText = speedText,
                EtaText = etaText,
                ConnectionCount = connectionCount
            };
            return true;
        }

        private static double ConvertSizeTextToMegabytes(string value)
        {
            Match match = SizeValueRegex.Match(value.Trim());
            if (!match.Success ||
                !double.TryParse(
                    match.Groups["number"].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double number))
            {
                return 0;
            }

            return match.Groups["unit"].Value.ToUpperInvariant() switch
            {
                "B" => number / (1024 * 1024),
                "KB" or "KIB" => number / 1024,
                "MB" or "MIB" => number,
                "GB" or "GIB" => number * 1024,
                "TB" or "TIB" => number * 1024 * 1024,
                "PB" or "PIB" => number * 1024 * 1024 * 1024,
                _ => 0
            };
        }

        private static string QuoteArgument(string value)
        {
            var quoted = new StringBuilder(value.Length + 2);
            quoted.Append('"');

            int pendingBackslashes = 0;
            foreach (char character in value)
            {
                if (character == '\\')
                {
                    pendingBackslashes++;
                    continue;
                }

                if (character == '"')
                {
                    quoted.Append('\\', pendingBackslashes * 2 + 1);
                    quoted.Append('"');
                    pendingBackslashes = 0;
                    continue;
                }

                quoted.Append('\\', pendingBackslashes);
                pendingBackslashes = 0;
                quoted.Append(character);
            }

            quoted.Append('\\', pendingBackslashes * 2);
            quoted.Append('"');
            return quoted.ToString();
        }
    }
}
