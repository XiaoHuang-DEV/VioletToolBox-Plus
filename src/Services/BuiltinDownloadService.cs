using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Bridge;

namespace SmartTool
{
    /// <summary>Lifecycle of a built-in download handle.</summary>
    internal enum BuiltinDownloadState
    {
        Running,
        Paused,
        Canceled,
        Completed,
        Faulted
    }

    /// <summary>Throttled snapshot reported to the caller while bytes flow to disk.</summary>
    internal sealed class BuiltinDownloadProgress
    {
        public double Percentage { get; init; }
        public double SpeedMegabytesPerSecond { get; init; }
        public string SpeedText { get; init; } = string.Empty;
        public string EtaText { get; init; } = string.Empty;
        public int ConnectionCount { get; init; } = 1;
        public long BytesDownloaded { get; init; }
        public long TotalBytes { get; init; }
    }

    /// <summary>Outcome of a built-in download attempt.</summary>
    internal sealed class BuiltinDownloadResult
    {
        public bool Succeeded { get; init; }
        public int? ExitCode { get; init; }
        public string ErrorMessage { get; init; } = string.Empty;
    }

    /// <summary>
    /// A managed, platform-independent download handle. Replaces the aria2c process model
    /// on non-Windows platforms: the bridge keeps one handle per active download instead of
    /// tracking a child process. <see cref="Pause"/> keeps the partial file for later resume;
    /// <see cref="Cancel"/> drops the partial file and stops immediately.
    /// </summary>
    internal sealed class BuiltinDownloadHandle
    {
        private readonly CancellationTokenSource _stopCts;
        private readonly Action<BuiltinDownloadProgress>? _progressCallback;
        private readonly Action<string>? _logCallback;
        private readonly TaskCompletionSource<BuiltinDownloadResult> _completionSource =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _stateLock = new();
        private volatile BuiltinDownloadState _state = BuiltinDownloadState.Running;

#pragma warning disable CA1068 // Aligned with the aria2 DownloadAsync entry point; later call sites bind the token by name.
        internal BuiltinDownloadHandle(
            string url,
            string outputPath,
            int splitCount,
            Action<BuiltinDownloadProgress>? progressCallback,
            Action<string>? logCallback,
            CancellationToken externalToken,
            long? expectedSize,
            IEnumerable<string>? headers,
            long? maxBytes)
#pragma warning restore CA1068
        {
            Id = Guid.NewGuid();
            Url = url;
            OutputPath = Path.GetFullPath(outputPath);
            PartialPath = OutputPath + ".partial";
            SplitCount = splitCount;
            ExpectedSize = expectedSize;
            MaxBytes = maxBytes is > 0 ? maxBytes : null;
            Headers = headers?
                .Where(h => !string.IsNullOrWhiteSpace(h))
                .Select(h => h.Trim())
                .ToList();
            _progressCallback = progressCallback;
            _logCallback = logCallback;
            ExternalToken = externalToken;
            _stopCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            StopToken = _stopCts.Token;
        }

        public Guid Id { get; }
        public string Url { get; }
        public string OutputPath { get; }
        public string PartialPath { get; }
        public int SplitCount { get; }
        public long? ExpectedSize { get; }
        public long? MaxBytes { get; }
        public IReadOnlyList<string>? Headers { get; }
        public CancellationToken ExternalToken { get; }
        public CancellationToken StopToken { get; }

        public Task<BuiltinDownloadResult> Completion => _completionSource.Task;

        public BuiltinDownloadState State
        {
            get { lock (_stateLock) { return _state; } }
        }

        public bool IsRunning
        {
            get { lock (_stateLock) { return _state == BuiltinDownloadState.Running; } }
        }

        /// <summary>Stops the download but preserves the partial file for a later resume.</summary>
        public void Pause()
        {
            lock (_stateLock)
            {
                if (_state != BuiltinDownloadState.Running) return;
                _state = BuiltinDownloadState.Paused;
            }
            _stopCts.Cancel();
        }

        /// <summary>Stops the download and schedules the partial file for deletion.</summary>
        public void Cancel()
        {
            lock (_stateLock)
            {
                if (_state != BuiltinDownloadState.Running) return;
                _state = BuiltinDownloadState.Canceled;
            }
            _stopCts.Cancel();
        }

        internal void ReportProgress(BuiltinDownloadProgress progress) =>
            _progressCallback?.Invoke(progress);

        internal void Log(string message) => _logCallback?.Invoke(message);

        internal void Complete(BuiltinDownloadResult result)
        {
            lock (_stateLock)
            {
                if (_state == BuiltinDownloadState.Running)
                {
                    _state = result.Succeeded
                        ? BuiltinDownloadState.Completed
                        : BuiltinDownloadState.Faulted;
                }
            }
            _completionSource.TrySetResult(result);
            _stopCts.Dispose();
        }
    }

    /// <summary>
    /// Pure-managed HTTP download engine. No external executable and no platform-specific
    /// dependency; it runs on every OS. The caller decides on which platform to use it
    /// instead of aria2c.
    /// </summary>
    internal static class BuiltinDownloadService
    {
        /// <summary>Overall budget for one download; the built-in engine never relies on a child process.</summary>
        public static TimeSpan OverallTimeout { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>Transient network / 5xx retry count, aligned with aria2's --max-tries=5.</summary>
        public static int MaxRetries { get; set; } = 5;

        /// <summary>Wait between retry attempts, aligned with aria2's --retry-wait=2.</summary>
        public static TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

        private static readonly ConcurrentDictionary<Guid, BuiltinDownloadHandle> Active = new();
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> TargetLocks =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly Regex ContentRangeRegex = new(
            @"bytes\s+(?<start>\d+)-(?<end>\d+)(?:/(?<total>\d+))?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>The managed engine has no external dependency and is always available.</summary>
        public static bool IsEngineAvailable => true;

        public static int ActiveCount => Active.Count;

        public static IReadOnlyCollection<BuiltinDownloadHandle> ActiveHandles =>
            Active.Values.ToArray();

        /// <summary>
        /// Starts a task-managed download. The returned handle exposes its completion task,
        /// progress and log callbacks, and <see cref="BuiltinDownloadHandle.Pause"/> /
        /// <see cref="BuiltinDownloadHandle.Cancel"/> for bridge-side control.
        /// </summary>
#pragma warning disable CA1068 // Aligned with the aria2 DownloadAsync entry point; later call sites bind the token by name.
        public static BuiltinDownloadHandle Start(
            string url,
            string outputPath,
            int splitCount,
            Action<BuiltinDownloadProgress>? progressCallback = null,
            Action<string>? logCallback = null,
            CancellationToken cancellationToken = default,
            long? expectedSize = null,
            IEnumerable<string>? headers = null,
            long? maxBytes = null)
#pragma warning restore CA1068
        {
            var handle = new BuiltinDownloadHandle(
                url, outputPath, splitCount, progressCallback, logCallback,
                cancellationToken, expectedSize, headers, maxBytes);
            Active[handle.Id] = handle;
            _ = RunAsync(handle);
            return handle;
        }

        /// <summary>
        /// One-shot download aligned with the aria2 entry point. Blocks until the file is
        /// complete, failed, or stopped. A caller-side cancellation surfaces as an
        /// <see cref="OperationCanceledException"/>; engine-side pause/cancel returns a
        /// failed result instead of throwing.
        /// </summary>
#pragma warning disable CA1068 // Aligned with the aria2 DownloadAsync entry point; later call sites bind the token by name.
        public static async Task<BuiltinDownloadResult> DownloadAsync(
            string url,
            string outputPath,
            int splitCount,
            Action<BuiltinDownloadProgress>? progressCallback = null,
            CancellationToken cancellationToken = default,
            long? expectedSize = null,
            IEnumerable<string>? headers = null,
            long? maxBytes = null)
#pragma warning restore CA1068
        {
            BuiltinDownloadHandle handle = Start(
                url, outputPath, splitCount, progressCallback, null,
                cancellationToken, expectedSize, headers, maxBytes);
            BuiltinDownloadResult result = await handle.Completion.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }

        /// <summary>Pauses every active download while keeping its partial file.</summary>
        public static void PauseAll()
        {
            foreach (BuiltinDownloadHandle handle in Active.Values)
            {
                handle.Pause();
            }
        }

        /// <summary>Pauses every active download and waits for them to finish stopping.</summary>
        public static async Task PauseAllAsync()
        {
            BuiltinDownloadHandle[] handles = Active.Values.ToArray();
            foreach (BuiltinDownloadHandle handle in handles)
            {
                handle.Pause();
            }
            await Task.WhenAll(handles.Select(h => h.Completion)).ConfigureAwait(false);
        }

        private static async Task RunAsync(BuiltinDownloadHandle handle)
        {
            BuiltinDownloadResult result;
            SemaphoreSlim? gate = null;
            bool gateAcquired = false;
            try
            {
                gate = TargetLocks.GetOrAdd(handle.OutputPath, _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(handle.StopToken).ConfigureAwait(false);
                gateAcquired = true;
                result = await ExecuteAsync(handle).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = handle.State is BuiltinDownloadState.Paused or BuiltinDownloadState.Canceled
                    ? StoppedResult(handle)
                    : Failed("下载超时或已中止");
            }
            catch (Exception ex)
            {
                result = new BuiltinDownloadResult
                {
                    Succeeded = false,
                    ExitCode = 1,
                    ErrorMessage = string.IsNullOrWhiteSpace(ex.Message)
                        ? "下载发生未知错误"
                        : ex.Message
                };
            }
            finally
            {
                if (gateAcquired && gate is not null)
                {
                    gate.Release();
                    if (gate.CurrentCount == 1)
                    {
                        TargetLocks.TryRemove(handle.OutputPath, out _);
                    }
                }
                Active.TryRemove(handle.Id, out _);
            }

            handle.Complete(result);
        }

        private static async Task<BuiltinDownloadResult> ExecuteAsync(BuiltinDownloadHandle handle)
        {
            string? lastError = null;
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                handle.ExternalToken, handle.StopToken);
            linkedCts.CancelAfter(OverallTimeout);
            CancellationToken ct = linkedCts.Token;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(handle.OutputPath) ?? ".");
            }
            catch (Exception ex)
            {
                return Failed($"下载目录创建失败: {ex.Message}");
            }

            for (int attempt = 0; attempt <= MaxRetries; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    BuiltinDownloadResult? attemptResult = await AttemptOnceAsync(handle, ct).ConfigureAwait(false);
                    if (attemptResult is not null)
                    {
                        return attemptResult;
                    }
                }
                catch (OperationCanceledException) when (handle.State is BuiltinDownloadState.Paused
                    or BuiltinDownloadState.Canceled)
                {
                    return StoppedResult(handle);
                }
                catch (OperationCanceledException)
                {
                    return Failed("下载超时或已中止");
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    if (!IsRetryable(ex))
                    {
                        break;
                    }
                }

                if (attempt < MaxRetries)
                {
                    try
                    {
                        await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return handle.State is BuiltinDownloadState.Paused or BuiltinDownloadState.Canceled
                            ? StoppedResult(handle)
                            : Failed("下载超时或已中止");
                    }
                }
            }

            return Failed(string.IsNullOrWhiteSpace(lastError) ? "下载失败" : lastError);
        }

        private static async Task<BuiltinDownloadResult?> AttemptOnceAsync(
            BuiltinDownloadHandle handle,
            CancellationToken ct)
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            // Read inactivity and header timeouts are enforced per operation so large files are
            // not cancelled by a whole-request client timeout while bytes are still flowing.
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

            if (!Uri.TryCreate(handle.Url, UriKind.Absolute, out Uri? startUri) ||
                (startUri.Scheme != Uri.UriSchemeHttp && startUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException("下载链接仅支持 http/https 协议");
            }

            Uri originalUri = startUri;
            Uri currentUri = startUri;
            long existing = File.Exists(handle.PartialPath)
                ? new FileInfo(handle.PartialPath).Length
                : 0;
            if (handle.MaxBytes is { } existingLimit && existing > existingLimit)
            {
                throw new InvalidOperationException(
                    $"下载文件超过大小上限：已下载 {existing} 字节，上限 {existingLimit} 字节");
            }
            if (handle.MaxBytes is { } expectedLimit &&
                handle.ExpectedSize is { } declaredSize && declaredSize > expectedLimit)
            {
                throw new InvalidOperationException(
                    $"下载文件超过大小上限：声明 {declaredSize} 字节，上限 {expectedLimit} 字节");
            }

            HttpResponseMessage response;
            for (int hop = 0; ; hop++)
            {
                ct.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                AddHeaders(request, handle.Headers);
                if (existing > 0)
                {
                    request.Headers.Range = new RangeHeaderValue(existing, null);
                }

                response = await client.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .WaitAsync(TimeSpan.FromSeconds(60), ct)
                    .ConfigureAwait(false);

                if (!IsRedirectStatusCode(response.StatusCode))
                {
                    break;
                }

                using (response)
                {
                    if (!RedirectPolicy.IsRedirectHopAllowed(hop))
                    {
                        throw new InvalidOperationException(
                            $"重定向链超过 {RedirectPolicy.MaxRedirectHops} 跳，已拒绝");
                    }

                    Uri? location = response.Headers.Location
                        ?? throw new InvalidOperationException(
                            $"服务器返回 {(int)response.StatusCode} 跳转但缺少 Location 头，已拒绝");
                    currentUri = RedirectPolicy.ResolveAndValidate(originalUri, currentUri, location);
                }
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    if (handle.ExpectedSize is { } expected && expected > 0 && existing == expected)
                    {
                        MoveToOutput(handle);
                        return Succeeded();
                    }

                    TryDeletePartial(handle.PartialPath);
                    return null; // Restart from an empty partial on the next attempt.
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        $"服务器返回 HTTP {(int)response.StatusCode}", null, response.StatusCode);
                }

                bool resume = existing > 0 &&
                              response.StatusCode == HttpStatusCode.PartialContent;
                long? total = response.Content.Headers.ContentLength;
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    if (!TryParseContentRange(response, out long start, out long contentRangeTotal))
                    {
                        throw new InvalidOperationException(
                            "服务器返回缺少 Content-Range 头，已停止");
                    }
                    if (start != existing)
                    {
                        throw new InvalidOperationException(
                            "服务器返回的分片起始位置与本地断点不一致，已停止");
                    }

                    // Content-Length on a 206 is the remaining slice length; the full total
                    // only comes from Content-Range. Fall back to existing + slice when absent.
                    total = contentRangeTotal > 0
                        ? contentRangeTotal
                        : existing + total.GetValueOrDefault(0);
                }
                else
                {
                    // A 200 response ignores the Range header: truncate and re-download fully.
                    existing = 0;
                }

                if (handle.MaxBytes is { } totalLimit && total is { } knownTotal && knownTotal > totalLimit)
                {
                    throw new InvalidOperationException(
                        $"下载文件超过大小上限：服务器声明 {knownTotal} 字节，上限 {totalLimit} 字节");
                }

                await WriteBodyToPartialAsync(handle, response, existing, total, resume, ct).ConfigureAwait(false);

                long finalLength = new FileInfo(handle.PartialPath).Length;
                if (handle.ExpectedSize is { } expectedSize && expectedSize > 0 && finalLength != expectedSize)
                {
                    return Failed(
                        $"下载文件大小不一致：声明 {expectedSize} 字节，实际 {finalLength} 字节");
                }

                MoveToOutput(handle);
                return Succeeded();
            }
        }

        private static async Task WriteBodyToPartialAsync(
            BuiltinDownloadHandle handle,
            HttpResponseMessage response,
            long resumeOffset,
            long? total,
            bool resume,
            CancellationToken ct)
        {
            await using Stream httpStream = await response.Content
                .ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var file = new FileStream(
                handle.PartialPath,
                resume ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None);

            var buffer = new byte[81920];
            long downloaded = resumeOffset;
            long lastReported = downloaded;
            var stopwatch = ValueStopwatch.StartNew();
            long lastTick = 0;

            int read;
            while ((read = await httpStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)
                       .AsTask()
                       .WaitAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (handle.MaxBytes is { } maxBytes && downloaded + read > maxBytes)
                {
                    throw new InvalidOperationException(
                        $"下载文件超过大小上限：已接收 {downloaded + read} 字节，上限 {maxBytes} 字节");
                }
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                downloaded += read;

                long now = stopwatch.ElapsedMilliseconds;
                if (now - lastTick >= 250)
                {
                    ReportProgress(handle, downloaded, total, downloaded - lastReported,
                        Math.Max((now - lastTick) / 1000.0, 0.001));
                    lastReported = downloaded;
                    lastTick = now;
                }
            }

            await file.FlushAsync(ct).ConfigureAwait(false);
            ReportProgress(handle, downloaded, total, downloaded - lastReported,
                Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001));
        }

        private static void ReportProgress(
            BuiltinDownloadHandle handle,
            long downloaded,
            long? total,
            long intervalBytes,
            double intervalSeconds)
        {
            long totalBytes = total ?? 0;
            double percentage = totalBytes > 0
                ? Math.Clamp(downloaded * 100.0 / totalBytes, 0, 100)
                : 0;
            double speedBytesPerSecond = intervalBytes / intervalSeconds;
            double speedMegabytes = speedBytesPerSecond / (1024.0 * 1024);
            string speedText = FormatSize(speedBytesPerSecond);
            string etaText = speedBytesPerSecond > 0 && totalBytes > downloaded
                ? FormatEta((totalBytes - downloaded) / speedBytesPerSecond)
                : string.Empty;

            handle.ReportProgress(new BuiltinDownloadProgress
            {
                Percentage = percentage,
                SpeedMegabytesPerSecond = speedMegabytes,
                SpeedText = speedText,
                EtaText = etaText,
                ConnectionCount = 1,
                BytesDownloaded = downloaded,
                TotalBytes = totalBytes
            });
        }

        private static void AddHeaders(HttpRequestMessage request, IReadOnlyList<string>? headers)
        {
            if (headers is null) return;
            foreach (string header in headers)
            {
                int separator = header.IndexOf(':');
                if (separator <= 0) continue;
                string name = header[..separator].Trim();
                string value = header[(separator + 1)..].Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }
            }
        }

        private static void MoveToOutput(BuiltinDownloadHandle handle)
        {
            if (File.Exists(handle.OutputPath))
            {
                File.Delete(handle.OutputPath);
            }
            File.Move(handle.PartialPath, handle.OutputPath, overwrite: true);
        }

        private static void TryDeletePartial(string partialPath)
        {
            try
            {
                if (File.Exists(partialPath)) File.Delete(partialPath);
            }
            catch
            {
                // Keeping a stale partial is preferable to failing the stop path.
            }
        }

        private static bool IsRetryable(Exception ex)
        {
            return ex switch
            {
                HttpRequestException http => IsRetryableStatus(http.StatusCode),
                IOException => true,
                TimeoutException => true,
                _ => false
            };
        }

        private static bool IsRetryableStatus(HttpStatusCode? statusCode)
        {
            return statusCode is HttpStatusCode.RequestTimeout
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout
                or (HttpStatusCode)429;
        }

        private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
            statusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;

        private static bool TryParseContentRange(
            HttpResponseMessage response,
            out long start,
            out long total)
        {
            start = -1;
            total = 0;
            string? contentRange = response.Content.Headers.ContentRange?.ToString();
            if (string.IsNullOrEmpty(contentRange)) return false;

            Match match = ContentRangeRegex.Match(contentRange);
            if (!match.Success) return false;

            start = long.Parse(match.Groups["start"].Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture);
            if (match.Groups["total"].Success &&
                long.TryParse(match.Groups["total"].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out long parsedTotal))
            {
                total = parsedTotal;
            }
            return true;
        }

        private static BuiltinDownloadResult Succeeded() =>
            new() { Succeeded = true, ExitCode = 0, ErrorMessage = string.Empty };

        private static BuiltinDownloadResult Failed(string errorMessage) =>
            new() { Succeeded = false, ExitCode = 1, ErrorMessage = errorMessage };

        private static BuiltinDownloadResult StoppedResult(BuiltinDownloadHandle handle)
        {
            if (handle.State == BuiltinDownloadState.Canceled)
            {
                TryDeletePartial(handle.PartialPath);
                return new BuiltinDownloadResult
                {
                    Succeeded = false,
                    ExitCode = 1,
                    ErrorMessage = "下载已取消"
                };
            }

            return new BuiltinDownloadResult
            {
                Succeeded = false,
                ExitCode = 1,
                ErrorMessage = handle.State == BuiltinDownloadState.Paused ? "下载已暂停" : "下载已中止"
            };
        }

        private static string FormatSize(double bytes)
        {
            if (bytes < 1024) return $"{bytes:0.#}B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024:0.#}KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024 * 1024):0.#}MB";
            return $"{bytes / (1024.0 * 1024 * 1024):0.#}GB";
        }

        private static string FormatEta(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) return string.Empty;
            TimeSpan eta = TimeSpan.FromSeconds(seconds);
            return eta.TotalHours >= 1
                ? $"{(int)eta.TotalHours}:{eta.Minutes:00}:{eta.Seconds:00}"
                : $"{eta.Minutes}:{eta.Seconds:00}";
        }
    }

    internal readonly struct ValueStopwatch
    {
        private readonly long _startTimestamp;

        private ValueStopwatch(long startTimestamp) => _startTimestamp = startTimestamp;

        public static ValueStopwatch StartNew() => new(Environment.TickCount64);

        public long ElapsedMilliseconds => Environment.TickCount64 - _startTimestamp;

        public TimeSpan Elapsed => TimeSpan.FromMilliseconds(ElapsedMilliseconds);
    }
}
