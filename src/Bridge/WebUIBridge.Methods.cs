using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using Payload_Dumper_C_.Core;
using SmartTool;
using VioletToolBox.Core;
using VioletToolBox.Core.Firehose;
using VioletToolBox.Core.Platform;
using VioletToolBox.Edl;
using WpfApp1.Rom;
using WpfApp1.Ouga;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Business method implementations for the message bridge (same partial class as WebUIBridge.xaml.cs).
    /// Long-running tasks always return immediately; progress/log events go through PushEvent.
    /// </summary>
    public partial class WebUIBridge
    {
        private static readonly JsonSerializerOptions BridgeJson = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly HttpClient BridgeHttp = new()
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        // Reused resolver for flyme.com 302 probes; redirects are resolved manually from the
        // Location header, so auto-redirect must stay disabled on this client.
        private static readonly HttpClient FlymeResolveHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        // JSON/query responses must stay bounded so a malformed or hostile endpoint cannot
        // force the bridge to buffer an unbounded body.
        private const long MaxHttpJsonBodyBytes = 8 * 1024 * 1024;

        private static async Task<string> ReadBoundedStringAsync(HttpResponseMessage response)
        {
            var content = response.Content;
            if (content.Headers.ContentLength is long declared && declared > MaxHttpJsonBodyBytes)
                throw new InvalidOperationException("响应大小超过 8 MiB 上限，已拒绝读取");

            await using var source = await content.ReadAsStreamAsync();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(chunk)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxHttpJsonBodyBytes)
                    throw new InvalidOperationException("响应大小超过 8 MiB 上限，已中止读取");
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        private static async Task<string> GetBoundedStringAsync(HttpClient client, string url)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            return await ReadBoundedStringAsync(response);
        }

        // ── download task handles (Windows: aria2c process; other platforms: built-in engine) ──
        private static readonly ConcurrentDictionary<Guid, Process> DownloadProcesses = new();
        private static readonly ConcurrentDictionary<Guid, byte> DownloadPausedProcesses = new();
        private static readonly ConcurrentDictionary<Guid, BuiltinDownloadHandle> BuiltinDownloadHandles = new();
        // ── EDL long-task cancellation ──
        private CancellationTokenSource? _edlCts;
        private CancellationTokenSource? _firehoseCts;
        private readonly EdlSessionRegistry _edlSession = new();
        private CancellationTokenSource? _downgradeCts;
        private CancellationTokenSource? _mirrorCts;
        private readonly object _mirrorGate = new();
        private Process? _mirrorProcess;
        // Periodic mirror watchdog shared by auto-reconnect and full auto-mirror.
        // Auto-reconnect relaunches the tracked process with the stored arguments
        // after exit; auto-mirror (upstream AutoMirrorCheckBox) launches with the
        // stored arguments once an ADB device is connected while no scrcpy runs.
        private readonly object _mirrorAutoGate = new();
        private System.Threading.Timer? _mirrorAutoTimer;
        private bool _mirrorAutoEnabled;
        private List<string>? _mirrorAutoArgs;
        private bool _mirrorAutoMirrorEnabled;
        private List<string>? _mirrorAutoMirrorArgs;
        private int _mirrorAutoLaunching;
        private static readonly char[] WindowTitleForbiddenChars = { '"', '\r', '\n' };
        private static readonly AsyncLocal<CancellationToken> EdlCurrentToken = new();

        private static long _longOperationSequence;

        // Every long-running device task gets a monotonically increasing id. Completion events
        // carry it so a late event from a cancelled task cannot resolve the next task's UI waiter.
        private static long NextLongOperationId()
            => Interlocked.Increment(ref _longOperationSequence);

        /// <summary>
        /// Creates the cancellation source for a long-running task and installs it into the
        /// shared slot before the background body starts, so a stop request issued in the
        /// startup window still reaches the task. The previous source is cancelled and disposed;
        /// the new source is released by the background finally block via
        /// <see cref="ReleaseLongTaskCts"/>.
        /// </summary>
        // Guards all shared long-task CTS slots so a replace/release cannot race with
        // another caller installing a replacement source.
        private static readonly object _longTaskCtsGate = new();

        private CancellationTokenSource RegisterLongTaskCts(ref CancellationTokenSource? slot, bool rejectIfActive = false)
        {
            var cts = new CancellationTokenSource();
            lock (_longTaskCtsGate)
            {
                if (rejectIfActive && slot != null)
                {
                    cts.Dispose();
                    throw new InvalidOperationException("已有任务正在执行，请等待完成或先停止后再提交");
                }
                var previous = slot;
                slot = cts;
                if (previous != null)
                {
                    try { previous.Cancel(); } catch { }
                    try { previous.Dispose(); } catch { }
                }
            }
            return cts;
        }

        /// <summary>Releases the source owned by a finished long-running task, clearing the slot only when it still matches.</summary>
        private void ReleaseLongTaskCts(ref CancellationTokenSource? slot, CancellationTokenSource cts)
        {
            lock (_longTaskCtsGate)
            {
                if (ReferenceEquals(slot, cts)) slot = null;
            }
            try { cts.Dispose(); } catch { }
        }

        /// <summary>Thread-safe event push (long-task worker threads may call back as well).</summary>
        private void PushEventSafe(string method, object? args)
        {
            EventPushSafe.Invoke(() =>
            {
                // MCP mode: the event sink is a thread-safe callback; deliver directly.
                // Note: do not use Dispatcher.Invoke — in MCP mode the UI thread is blocked in the stdio service loop,
                // the WPF message pump is not running, and events queued through the dispatcher would be lost forever.
                var sink = McpEventSink;
                if (sink != null) { sink(method, args); return; }

                Host.TryInvokeOnUiThread(() => PushEvent(method, args));
            });
        }

        private void LogEvent(string channel, string level, string message)
        {
            SessionLogBuffer.RecordUi(channel, level, message);
            PushEventSafe("log", new { channel, level, message });
        }

        private static string Str(JsonElement args, string name, string def = "")
            => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : def;

        private static bool Bool(JsonElement args, string name, bool def = false)
            => args.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : def;

        private static int Int(JsonElement args, string name, int def = 0)
            => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : def;

        private static long Long(JsonElement args, string name, long def = 0)
            => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : def;

        private static bool BoolArgOrOptions(JsonElement args, string name, bool def = false)
        {
            if (args.TryGetProperty(name, out var top) && top.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return top.GetBoolean();

            if (args.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Object &&
                options.TryGetProperty(name, out var nested) && nested.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return nested.GetBoolean();

            return def;
        }

        // ════════════════════════ General basics ════════════════════════

        private object GetToolPaths()
        {
            var fastboot = ResolveCached(ToolNames.Fastboot).FullPath ?? ToolResolver.ExpectedPath(ToolNames.Fastboot);
            // scrcpy ships with platform-tools but is probed separately: the mirror page must
            // not infer its presence from the EDL Tools folder, which is now user-supplied.
            return new { adb = _adbExe, fastboot, scrcpy = ResolveScrcpy(), toolsDir = FindToolsDir() };
        }

        /// <summary>First existing scrcpy among the supported layouts; null when absent.</summary>
        private string? ResolveScrcpy() => ResolveCached(ToolNames.Scrcpy).FullPath;

        private object OpenExternal(JsonElement args)
        {
            var url = Str(args, "url");
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("缺少 url");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("仅允许打开 http/https 链接");
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
            return new { ok = true };
        }

        private async Task<object> OpenCmdConsoleAsync()
        {
            // CMD.bat and Device Manager are Windows shell entry points; other hosts
            // reject the request instead of starting a binary that cannot exist there.
            if (!PlatformInfo.IsWindows)
                throw new InvalidOperationException("命令行控制台仅支持 Windows");
            var bat = ShellLaunch.ResolveCmdConsolePath(AppDomain.CurrentDomain.BaseDirectory);
            if (string.IsNullOrEmpty(bat)) throw new InvalidOperationException("未找到随包 CMD.bat 文件");
            // UseShellExecute hands off to the shell and can block for hundreds of
            // milliseconds; keep it off the UI thread so the title-bar button stays responsive.
            await Task.Run(() => Process.Start(ShellLaunch.CreateCmdConsoleStartInfo(bat)));
            return new { ok = true };
        }

        private object OpenDeviceManager()
        {
            if (!PlatformInfo.IsWindows)
                throw new InvalidOperationException("设备管理器仅支持 Windows");
            try
            {
                Process.Start(ShellLaunch.CreateDeviceManagerStartInfo(elevated: true));
            }
            catch
            {
                // Elevation was declined or is unsupported; retry without admin rights.
                Process.Start(ShellLaunch.CreateDeviceManagerStartInfo(elevated: false));
            }
            return new { ok = true };
        }

        // ════════════════════════ ROM zone / offline patch directory ════════════════════════

        private static string RomApiBase
        {
            get
            {
                var configured = Environment.GetEnvironmentVariable("VIOLET_ROM_API_BASE");
                return (string.IsNullOrWhiteSpace(configured) ? "https://violettool.top/rom-api" : configured).Trim().TrimEnd('/');
            }
        }

        private static string Esc(string v) => Uri.EscapeDataString(v ?? "");

        private async Task<object> RomCatalogAsync(JsonElement args, string endpoint, bool includeBrand, bool includeSeries, bool forceAfterSales = false)
        {
            var packageType = forceAfterSales ? "afterSales" : Str(args, "packageType", "full");
            var brand = Str(args, "brand");
            var series = Str(args, "series");
            RomBrandPolicy.RequireKnown(packageType, brand);
            var path = $"/{endpoint}?packageType={Esc(packageType)}&brand={Esc(brand)}";
            if (includeSeries) path += $"&series={Esc(series)}";
            var json = await GetBoundedStringAsync(BridgeHttp, RomApiBase + path);
            using var doc = UpstreamCatalogGuard.Parse(json);
            var items = new List<string>();
            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in arr.EnumerateArray())
                {
                    var s = it.ValueKind == JsonValueKind.String ? it.GetString() : (it.TryGetProperty("name", out var n) ? n.GetString() : null);
                    if (!string.IsNullOrWhiteSpace(s)) items.Add(s);
                }
            }
            return items.ToArray();
        }

        private async Task<object> RomVersionsAsync(JsonElement args)
        {
            var packageType = Str(args, "packageType", "full");
            var brand = Str(args, "brand");
            var series = Str(args, "series");
            var device = Str(args, "device");
            RomBrandPolicy.RequireKnown(packageType, brand);
            var path = $"/versions?packageType={Esc(packageType)}&brand={Esc(brand)}&series={Esc(series)}&device={Esc(device)}";
            var json = await GetBoundedStringAsync(BridgeHttp, RomApiBase + path);
            using var doc = UpstreamCatalogGuard.Parse(json);
            var items = new List<string>();
            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in arr.EnumerateArray())
                {
                    var s = it.ValueKind == JsonValueKind.String ? it.GetString() : (it.TryGetProperty("name", out var n) ? n.GetString() : null);
                    if (!string.IsNullOrWhiteSpace(s)) items.Add(s!);
                }
            }
            return items.ToArray();
        }

        private async Task<object> RomDownloadLinkAsync(JsonElement args)
        {
            var (links, headers, resolveRoute, linkOptions) = await FetchRomLinkCandidatesAsync(
                Str(args, "packageType", "full"), Str(args, "brand"), Str(args, "series"),
                Str(args, "device"), Str(args, "version"), CancellationToken.None);

            // ── Follow 302 redirects on Meizu entry links to resolve direct URLs; C16 dynamic direct links via local service ──
            var enhanced = new List<string>();
            foreach (var link in links)
            {
                var resolved = await ResolveRomDownloadLinkBridgeAsync(link, headers);
                if (!string.IsNullOrWhiteSpace(resolved)) enhanced.Add(resolved);
            }

            // ROM-03: for Meizu, prefer a direct link that is neither the flyme entry page
            // nor an unsigned firmware-res link; the preferred candidate moves to the front.
            if (string.Equals(Str(args, "brand"), "魅族", StringComparison.OrdinalIgnoreCase))
            {
                var preferred = RomLinkClassifier.PreferMeizuDirectLink(enhanced);
                if (!string.IsNullOrWhiteSpace(preferred))
                {
                    enhanced.RemoveAll(x => string.Equals(x, preferred, StringComparison.OrdinalIgnoreCase));
                    enhanced.Insert(0, preferred);
                }
            }

            return new { links = enhanced.ToArray(), requestHeaders = headers, resolveRoute, linkOptions = linkOptions.ToArray() };
        }

        /// <summary>
        /// Fetches the raw <c>/download-link</c> candidates (links, requestHeaders,
        /// resolveRoute, linkOptions) without redirect resolution. Shared by the link
        /// panel and the remote partition extraction entry.
        /// </summary>
        private async Task<(List<string> Links, Dictionary<string, string> Headers, string ResolveRoute, List<object> LinkOptions)>
            FetchRomLinkCandidatesAsync(string packageType, string brand, string series, string device, string version, CancellationToken ct)
        {
            RomBrandPolicy.RequireKnown(packageType, brand);
            var req = new { packageType, brand, series, device, version };
            using var content = new StringContent(JsonSerializer.Serialize(req), Encoding.UTF8, "application/json");
            using var resp = await BridgeHttp.PostAsync(RomApiBase + "/download-link", content, ct);
            var body = await ReadBoundedStringAsync(resp);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(UpstreamCatalogGuard.StatusFailureMessage((int)resp.StatusCode));
            using var doc = UpstreamCatalogGuard.Parse(body);
            var links = new List<string>();
            if (doc.RootElement.TryGetProperty("links", out var la) && la.ValueKind == JsonValueKind.Array)
                foreach (var l in la.EnumerateArray()) links.Add(l.GetString() ?? "");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (doc.RootElement.TryGetProperty("requestHeaders", out var ha) && ha.ValueKind == JsonValueKind.Object)
                foreach (var p in ha.EnumerateObject()) headers[p.Name] = p.Value.GetString() ?? "";
            var resolveRoute = doc.RootElement.TryGetProperty("resolveRoute", out var ra) ? ra.GetString() ?? "" : "";

            var linkOptions = new List<object>();
            if (doc.RootElement.TryGetProperty("linkOptions", out var lo) && lo.ValueKind == JsonValueKind.Array)
            {
                foreach (var opt in lo.EnumerateArray())
                {
                    if (opt.ValueKind != JsonValueKind.Object) continue;
                    var label = opt.TryGetProperty("label", out var lb) ? lb.GetString()
                        : opt.TryGetProperty("Label", out var lb2) ? lb2.GetString() : null;
                    var url = opt.TryGetProperty("url", out var u) ? u.GetString()
                        : opt.TryGetProperty("Url", out var u2) ? u2.GetString() : null;
                    var isPrimary = (opt.TryGetProperty("isPrimary", out var ip) && ip.ValueKind == JsonValueKind.True)
                        || (opt.TryGetProperty("IsPrimary", out var ip2) && ip2.ValueKind == JsonValueKind.True);
                    linkOptions.Add(new { label = label ?? "", url = url ?? "", isPrimary });
                }
            }

            return (links, headers, resolveRoute, linkOptions);
        }

        /// <summary>Resolve the 302 redirect of the Meizu flyme.com/zh/download?key= entry; C16 downloadCheck links go through the local resolution service.</summary>
        private async Task<string> ResolveRomDownloadLinkBridgeAsync(string url, IReadOnlyDictionary<string, string> headers)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;
            try
            {
                // Meizu entry link
                if (url.Contains("flyme.com/zh/download?key=", StringComparison.OrdinalIgnoreCase))
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    foreach (var h in headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    using var resp = await FlymeResolveHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                    if (resp.Headers.Location != null)
                    {
                        var loc = resp.Headers.Location.IsAbsoluteUri
                            ? resp.Headers.Location
                            : new Uri(new Uri(url), resp.Headers.Location);
                        try
                        {
                            return Payload_Dumper_C_.Core.RomRedirectSafety.ValidateMeizuRedirect(new Uri(url), loc).ToString();
                        }
                        catch (InvalidOperationException ex)
                        {
                            // An answer outside the vendor domains is dropped instead of being
                            // handed to the downloader; the caller reports the empty candidate.
                            LogEvent("rom", "warn", BridgeErrorText.Sanitize(ex.Message));
                            return "";
                        }
                    }
                }

                // C16: contains downloadCheck and the local resolution service is reachable (legacy _enableC16Dynamic + 127.0.0.1)
                if (url.Contains("downloadCheck", StringComparison.OrdinalIgnoreCase))
                {
                    var probe = new StringContent(
                        JsonSerializer.Serialize(new { url, deviceCode = "", otaVersion = "", saveToStore = true }),
                        Encoding.UTF8, "application/json");
                    using var resp = await BridgeHttp.PostAsync("http://127.0.0.1/api/downloadcheck/resolve", probe);
                    if (resp.IsSuccessStatusCode)
                    {
                        var body = await ReadBoundedStringAsync(resp);
                        using var d = JsonDocument.Parse(body);
                        if (d.RootElement.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                        {
                            var final = u.GetString();
                            if (string.IsNullOrWhiteSpace(final)) return url;
                            try
                            {
                                return Payload_Dumper_C_.Core.RomRedirectSafety.ValidateResolvedDownload(new Uri(final)).ToString();
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
                            {
                                LogEvent("rom", "warn", "解析结果未通过校验:" + BridgeErrorText.Sanitize(ex.Message));
                                return "";
                            }
                        }
                    }
                }
            }
            catch { /* On resolution failure, return the original link*/ }
            return url;
        }

        private static string TruncateBridge(string s, int max)
            => string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max) + "…";

        private static string ComputeSha256(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }

        /// <summary>Removes a partial download together with its aria2 control file so it cannot be resumed later.</summary>
        private static void CleanupDownloadArtifacts(string outputPath)
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
            try { var controlFile = outputPath + ".aria2"; if (File.Exists(controlFile)) File.Delete(controlFile); } catch { }
        }

        // ════════════════════════ Resumable download (aria2c) ════════════════════════

        private static readonly Regex DlPctRegex = new(@"\((?<v>\d{1,3})%\)", RegexOptions.Compiled);
        private static readonly Regex DlSpeedRegex = new(@"DL:(?<v>[^\s\]]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex DlEtaRegex = new(@"ETA:(?<v>[^\s\]]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex DlConnRegex = new(@"CN:(?<v>\d+)", RegexOptions.Compiled);

        private object DownloadEngineStatus()
        {
            if (!PlatformInfo.IsWindows)
                return new { found = true, path = (string?)null };
            var path = Aria2DownloadService.ResolveExecutablePath();
            return new { found = path != null, path };
        }

        private const long DefaultMaxDownloadBytes = 16L * 1024 * 1024 * 1024;
        private const long MaxDownloadBytesAllowed = 64L * 1024 * 1024 * 1024;

        private async Task<object> DownloadStart(JsonElement args)
        {
            var url = Str(args, "url");
            var outputDir = Str(args, "outputDir");
            var split = Int(args, "split", 16);
            var expectedSha256 = Str(args, "sha256").Trim();
            var maxBytes = Long(args, "maxBytes", DefaultMaxDownloadBytes);
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("缺少下载链接");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("下载链接仅支持 http/https 协议");
            var explicitPath = args.TryGetProperty("outputPath", out var opEl) && opEl.ValueKind == JsonValueKind.String
                ? opEl.GetString()?.Trim() ?? ""
                : "";
            if (string.IsNullOrWhiteSpace(outputDir) && string.IsNullOrWhiteSpace(explicitPath))
                throw new InvalidOperationException("缺少保存目录");
            if (string.IsNullOrWhiteSpace(expectedSha256) ||
                !Regex.IsMatch(expectedSha256, "^[0-9a-fA-F]{64}$"))
                throw new InvalidOperationException("缺少或非法的 SHA-256：下载必须提供 64 位十六进制哈希");
            if (maxBytes <= 0 || maxBytes > MaxDownloadBytesAllowed)
                throw new InvalidOperationException($"下载大小上限必须在 1 字节到 {MaxDownloadBytesAllowed} 字节之间");
            string? aria2 = null;
            if (PlatformInfo.IsWindows)
            {
                aria2 = Aria2DownloadService.ResolveExecutablePath();
                if (aria2 == null) return new { ok = false, error = "缺少下载组件，请按提示放置后重试" };
            }

            var headers = new List<string>();
            if (args.TryGetProperty("headers", out var ha) && ha.ValueKind == JsonValueKind.Array)
                foreach (var h in ha.EnumerateArray()) { var s = h.GetString(); if (!string.IsNullOrWhiteSpace(s)) headers.Add(s); }

            // ROM-38: the save location may be a directory or a full file path with an
            // explicit output name. Directory mode infers the name from the URL path;
            // the fixed download.bin fallback only remains when the URL carries no name.
            string fileName;
            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                var fullExplicit = Path.GetFullPath(explicitPath);
                if (RomOutputPath.EndsWithDirectorySeparator(explicitPath) || Directory.Exists(fullExplicit))
                {
                    outputDir = SafePath.ValidateUserOutputDirectory(fullExplicit, "outputPath");
                    fileName = RomOutputPath.GuessFileNameFromUrl(uri.AbsolutePath);
                    if (string.IsNullOrWhiteSpace(fileName)) fileName = "download.bin";
                }
                else
                {
                    RomOutputPath.SplitDirectoryAndFile(fullExplicit, out var parentDir, out var explicitName);
                    outputDir = SafePath.ValidateUserOutputDirectory(parentDir, "outputPath");
                    fileName = SafePath.GetSafeFileName(explicitName);
                }
            }
            else
            {
                outputDir = SafePath.ValidateUserOutputDirectory(outputDir, "outputDir");
                fileName = RomOutputPath.GuessFileNameFromUrl(uri.AbsolutePath);
                if (string.IsNullOrWhiteSpace(fileName)) fileName = "download.bin";
            }

            fileName = SafePath.GetSafeFileName(fileName);
            var outputPath = SafePath.CombineUnderRoot(outputDir, fileName);

            var declaredLength = await TryGetDeclaredDownloadLengthAsync(url, headers);
            if (declaredLength is > 0 && declaredLength > maxBytes)
                throw new InvalidOperationException($"目标文件大小 {declaredLength} 字节，超过允许上限 {maxBytes} 字节，已拒绝下载");

            Directory.CreateDirectory(outputDir);
            var requiredFreeBytes = declaredLength is > 0
                ? checked(declaredLength.Value + (256L * 1024 * 1024))
                : checked(maxBytes + (256L * 1024 * 1024));
            var root = Path.GetPathRoot(outputDir);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var available = new DriveInfo(root).AvailableFreeSpace;
                if (available < requiredFreeBytes)
                    throw new InvalidOperationException(
                        $"磁盘剩余空间不足：需要至少 {requiredFreeBytes} 字节，当前可用 {available} 字节，已拒绝下载");
            }

            if (!PlatformInfo.IsWindows)
                return StartBuiltinDownload(url, outputPath, split, expectedSha256, maxBytes, headers, declaredLength);

            var arguments = Aria2DownloadService.BuildArguments(url, outputDir, fileName, split, headers);

            var psi = Aria2DownloadService.BuildStartInfo(aria2!, arguments, outputDir);
            var process = new Process { StartInfo = psi, EnableRaisingEvents = false };
            Guid downloadId = Guid.NewGuid();

            void OnLine(string? line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                var l = line.Trim();
                var pm = DlPctRegex.Match(l);
                var sm = DlSpeedRegex.Match(l);
                var em = DlEtaRegex.Match(l);
                var cm = DlConnRegex.Match(l);
                if (pm.Success || sm.Success || em.Success || cm.Success)
                {
                    if (!double.TryParse(pm.Groups["v"].Value, out double pct)) pct = 0;
                    PushEventSafe("download.progress", new
                    {
                        percent = Math.Clamp(pct, 0, 100),
                        speed = sm.Success ? sm.Groups["v"].Value : "",
                        eta = em.Success ? em.Groups["v"].Value : "",
                        connections = cm.Success && int.TryParse(cm.Groups["v"].Value, out var conns) ? conns : 0
                    });
                }
                PushEventSafe("download.log", new { level = "info", channel = "download", message = l });
            }

            var exited = 0;
            void OnExited()
            {
                if (Interlocked.Exchange(ref exited, 1) != 0) return;
                var code = 0;
                try { code = process.ExitCode; } catch { }
                DownloadProcesses.TryRemove(downloadId, out _);
                var paused = DownloadPausedProcesses.TryRemove(downloadId, out _) && code != 0;
                if (paused)
                {
                    PushEventSafe("download.exited", new { exitCode = code, ok = false, verified = false, paused = true });
                    try { process.Dispose(); } catch { }
                    return;
                }
                var verified = false;

                if (code == 0)
                {
                    try
                    {
                        var actual = ComputeSha256(outputPath);
                        verified = string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
                        PushEventSafe("download.verified", new
                        {
                            ok = verified,
                            expected = expectedSha256,
                            actual,
                            path = outputPath
                        });
                        if (!verified)
                        {
                            PushEventSafe("download.log", new { level = "error", channel = "download", message = "下载文件 SHA-256 校验失败，已删除该文件及控制文件" });
                            CleanupDownloadArtifacts(outputPath);
                        }
                        else
                        {
                            var actualSize = new FileInfo(outputPath).Length;
                            if (actualSize > maxBytes)
                            {
                                verified = false;
                                PushEventSafe("download.log", new { level = "error", channel = "download", message = $"下载文件超过大小上限 {maxBytes} 字节，已删除该文件及控制文件" });
                                CleanupDownloadArtifacts(outputPath);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        PushEventSafe("download.verified", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), path = outputPath });
                        LogEvent("download", "error", "下载校验异常:" + ex);
                        CleanupDownloadArtifacts(outputPath);
                    }
                }
                else
                {
                    PushEventSafe("download.log", new { level = "error", channel = "download", message = $"aria2c 退出码 {code}，已清理半成品与 .aria2 控制文件" });
                    CleanupDownloadArtifacts(outputPath);
                }

                PushEventSafe("download.exited", new { exitCode = code, ok = code == 0 && verified, verified });
                try { process.Dispose(); } catch { }
            }

            process.OutputDataReceived += (_, e) => OnLine(e.Data);
            process.ErrorDataReceived += (_, e) => OnLine(e.Data);
            process.Exited += (_, _) => OnExited();

            DownloadProcesses[downloadId] = process;
            try
            {
                if (!process.Start())
                {
                    DownloadProcesses.TryRemove(downloadId, out _);
                    process.Dispose();
                    return new { ok = false, error = "下载组件启动失败，请重试" };
                }
            }
            catch
            {
                DownloadProcesses.TryRemove(downloadId, out _);
                process.Dispose();
                throw;
            }

            // Start draining before enabling Exited: a very fast aria2c process must not race
            // with BeginOutputReadLine() and cause a disposed-process exception.
            try
            {
                if (!process.HasExited)
                {
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                }
            }
            finally
            {
                try
                {
                    process.EnableRaisingEvents = true;
                    if (process.HasExited) OnExited();
                }
                catch (ObjectDisposedException)
                {
                    // The Exited handler already finalized this very fast process.
                }
            }
            return new { ok = true };
        }

        private static async Task<long?> TryGetDeclaredDownloadLengthAsync(string url, IReadOnlyCollection<string> headers)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return null;

            var originalUri = uri;
            try
            {
                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

                for (var hop = 0; ; hop++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Head, uri);
                    foreach (var header in headers)
                    {
                        var separator = header.IndexOf(':');
                        if (separator <= 0) continue;
                        var name = header[..separator].Trim();
                        var value = header[(separator + 1)..].Trim();
                        if (!string.IsNullOrEmpty(name)) request.Headers.TryAddWithoutValidation(name, value);
                    }
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

                    if (IsRedirectStatusCode(response.StatusCode))
                    {
                        if (!RedirectPolicy.IsRedirectHopAllowed(hop))
                        {
                            throw new InvalidOperationException(
                                $"重定向链超过 {RedirectPolicy.MaxRedirectHops} 跳，已拒绝");
                        }

                        var location = response.Headers.Location
                            ?? throw new InvalidOperationException(
                                $"服务器返回 {(int)response.StatusCode} 跳转但缺少 Location 头，已拒绝");
                        uri = RedirectPolicy.ResolveAndValidate(originalUri, uri, location);
                        continue;
                    }
                    return response.Content.Headers.ContentLength;
                }
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
            statusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;

        private object StartBuiltinDownload(
            string url,
            string outputPath,
            int split,
            string expectedSha256,
            long maxBytes,
            List<string> headers,
            long? declaredLength)
        {
            var downloadId = Guid.NewGuid();
            var handle = BuiltinDownloadService.Start(
                url,
                outputPath,
                split,
                progress => PushEventSafe("download.progress", new
                {
                    percent = Math.Clamp(progress.Percentage, 0, 100),
                    speed = progress.SpeedText,
                    eta = progress.EtaText,
                    connections = progress.ConnectionCount
                }),
                message => PushEventSafe("download.log", new { level = "info", channel = "download", message }),
                CancellationToken.None,
                expectedSize: declaredLength,
                headers: headers,
                maxBytes: maxBytes);
            BuiltinDownloadHandles[downloadId] = handle;
            _ = FinalizeBuiltinDownloadAsync(downloadId, handle, outputPath, expectedSha256, maxBytes);
            return new { ok = true };
        }

        private async Task FinalizeBuiltinDownloadAsync(
            Guid downloadId,
            BuiltinDownloadHandle handle,
            string outputPath,
            string expectedSha256,
            long maxBytes)
        {
            BuiltinDownloadResult result;
            try
            {
                result = await handle.Completion.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                result = new BuiltinDownloadResult
                {
                    Succeeded = false,
                    ExitCode = 1,
                    ErrorMessage = BridgeErrorText.Sanitize(ex.Message)
                };
            }
            BuiltinDownloadHandles.TryRemove(downloadId, out _);

            var paused = handle.State == BuiltinDownloadState.Paused;
            var verified = false;
            if (result.Succeeded)
            {
                try
                {
                    var actualSize = new FileInfo(outputPath).Length;
                    if (actualSize > maxBytes)
                    {
                        PushEventSafe("download.verified", new
                        {
                            ok = false,
                            error = $"下载文件超过大小上限 {maxBytes} 字节",
                            path = outputPath
                        });
                        PushEventSafe("download.log", new
                        {
                            level = "error",
                            channel = "download",
                            message = $"下载文件超过大小上限 {maxBytes} 字节，已删除该文件及控制文件"
                        });
                        CleanupBuiltinDownloadArtifacts(outputPath);
                    }
                    else
                    {
                        var actual = ComputeSha256(outputPath);
                        verified = string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
                        PushEventSafe("download.verified", new
                        {
                            ok = verified,
                            expected = expectedSha256,
                            actual,
                            path = outputPath
                        });
                        if (!verified)
                        {
                            PushEventSafe("download.log", new
                            {
                                level = "error",
                                channel = "download",
                                message = "下载文件 SHA-256 校验失败，已删除该文件及控制文件"
                            });
                            CleanupBuiltinDownloadArtifacts(outputPath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    PushEventSafe("download.verified", new
                    {
                        ok = false,
                        error = BridgeErrorText.Sanitize(ex.Message),
                        path = outputPath
                    });
                    LogEvent("download", "error", "下载校验异常:" + ex);
                    CleanupBuiltinDownloadArtifacts(outputPath);
                }
            }
            else if (!paused)
            {
                PushEventSafe("download.log", new
                {
                    level = "error",
                    channel = "download",
                    message = $"下载失败：{BridgeErrorText.Sanitize(result.ErrorMessage)}"
                });
                CleanupBuiltinDownloadArtifacts(outputPath);
            }

            PushEventSafe("download.exited", new
            {
                exitCode = result.ExitCode ?? 1,
                ok = result.Succeeded && verified,
                verified,
                paused
            });
        }

        private static void CleanupBuiltinDownloadArtifacts(string outputPath)
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
            try { var partial = outputPath + ".partial"; if (File.Exists(partial)) File.Delete(partial); } catch { }
            try { var control = outputPath + ".aria2"; if (File.Exists(control)) File.Delete(control); } catch { }
        }

        private object DownloadPause()
        {
            if (!PlatformInfo.IsWindows)
            {
                var handles = BuiltinDownloadHandles.Values.ToArray();
                if (handles.Length == 0) return new { ok = true };
                foreach (var handle in handles) handle.Pause();
                try
                {
                    Task.WhenAll(handles.Select(h => h.Completion)).Wait(3000);
                }
                catch (AggregateException)
                {
                    // Completion tasks report failures as results; exceptions are only defensive.
                }
                var stillRunning = handles.Count(h => h.IsRunning);
                return stillRunning == 0
                    ? new { ok = true }
                    : new { ok = false, error = "部分下载任务未能停止，请重新打开下载页后重试" };
            }

            var failedStops = 0;
            foreach (var entry in DownloadProcesses)
            {
                bool stopped = false;
                bool markedPaused = false;
                try
                {
                    if (entry.Value.HasExited)
                    {
                        stopped = true;
                    }
                    else
                    {
                        DownloadPausedProcesses.TryAdd(entry.Key, 0);
                        markedPaused = true;
                        entry.Value.Kill(entireProcessTree: true);
                        stopped = entry.Value.WaitForExit(3000);
                    }
                }
                catch (Exception ex)
                {
                    // The detail stays local; the user only needs the outcome.
                    Debug.WriteLine($"[download] stop failed: {BridgeErrorText.Sanitize(ex.Message)}");
                }

                if (!stopped && markedPaused) DownloadPausedProcesses.TryRemove(entry.Key, out _);
                if (stopped) DownloadProcesses.TryRemove(entry.Key, out _);
                else failedStops++;
            }

            return failedStops == 0
                ? new { ok = true }
                : new { ok = false, error = "部分下载任务未能停止，请重新打开下载页后重试" };
        }

        // ════════════════════════ Download zone ════════════════════════

        private static readonly Dictionary<string, string> DownloadZoneSources = new()
        {
            ["driver"] = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/qudong.json",
            ["root"] = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/rootmanager.json",
            ["kernel4"] = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/kernel4.json",
            ["oneplusak3"] = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/oneplusak3",
            ["oujiaak3"] = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/oujia.json",
            ["androidak3"] = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/android.json",
            ["software"] = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/apk.json",
            ["userupload"] = "https://violettool.top/public.json"
        };

        private async Task<object> DownloadZoneFetchListAsync(JsonElement args)
        {
            var category = Str(args, "category");
            if (!DownloadZoneSources.TryGetValue(category, out var source))
                return new { ok = false, items = Array.Empty<object>(), error = "未知的资源分类" };

            // ROM-28: Gitee blob/raw dual-source fallback; HTML / human-verification pages
            // are skipped instead of being parsed as an empty list.
            var candidates = DriverListParser.BuildSourceCandidates(source);
            List<DriverFileItem>? parsed = null;
            string? lastBlockedText = null;

            foreach (var url in candidates)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) SmartTool");
                    req.Headers.TryAddWithoutValidation("Accept", "application/json,text/plain,*/*");
                    using var resp = await BridgeHttp.SendAsync(req);
                    var text = await ReadBoundedStringAsync(resp);
                    if (!resp.IsSuccessStatusCode || string.IsNullOrWhiteSpace(text)) continue;

                    if (text.Contains("<html", StringComparison.OrdinalIgnoreCase))
                    {
                        lastBlockedText = text;
                        continue;
                    }

                    var items = DriverListParser.Parse(text);
                    if (items.Count > 0)
                    {
                        parsed = items;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    LogEvent("downloadZone", "warn", $"列表源 {url} 读取失败: {BridgeErrorText.Sanitize(ex.Message)}");
                }
            }

            if (parsed == null)
            {
                var blocked = lastBlockedText != null && (
                    lastBlockedText.Contains("无法连接", StringComparison.OrdinalIgnoreCase) ||
                    lastBlockedText.Contains("人机验证", StringComparison.OrdinalIgnoreCase) ||
                    lastBlockedText.Contains("Failed to fetch", StringComparison.OrdinalIgnoreCase));
                return new
                {
                    ok = false,
                    items = Array.Empty<object>(),
                    error = blocked
                        ? "列表源返回了人机验证/网络错误提示，暂时无法解析"
                        : "列表解析失败：严格 JSON / 宽松 JSON / 键值文本均未解析到条目"
                };
            }

            var zoneItems = parsed.Select(p => new { name = p.Name, url = p.Url }).ToArray();
            return new { ok = true, items = zoneItems, error = (string?)null };
        }

        private object DownloadZoneLaunchExe(JsonElement args)
        {
            var name = Str(args, "name");
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var candidates = name == "neko"
                ? new[] { Path.Combine(baseDir, "exe", "Neko.exe") }
                : new[] { Path.Combine(baseDir, "NDM.exe"), Path.Combine(baseDir, "exe", "NDM.exe") };
            var exe = candidates.FirstOrDefault(File.Exists);
            if (exe == null)
                return new
                {
                    ok = false,
                    error = ProprietaryTools.DownloaderMissingMessage()
                };
            Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = false });
            return new { ok = true };
        }


        // ════════════════════════ Screen mirroring (scrcpy) ════════════════════════
        /// <summary>
        /// Captures the screen through `adb shell screencap`, pulls the PNG into the
        /// user's Pictures folder, then removes the copy on the device. The capture is
        /// read-only, so it runs outside the destructive-operation gate; only the
        /// serial is sanitized because it ends up on the adb command line.
        /// </summary>
        private async Task<object> MirrorScreenshotImpl(JsonElement args)
        {
            var serial = Str(args, "serial");
            if (!string.IsNullOrEmpty(serial) && !Regex.IsMatch(serial, @"^[A-Za-z0-9._:-]+$"))
                return new { ok = false, error = "serial 包含非法字符，已拒绝" };

            var now = DateTime.Now;
            var remote = ScreenshotPath.Remote(now);
            var prefix = string.IsNullOrEmpty(serial) ? new List<string>() : new List<string> { "-s", serial };

            try
            {
                var capture = new List<string>(prefix) { "shell", "screencap", "-p", remote };
                var (code, _, err) = await RunProcessWithArgsAsync(_adbExe, capture, timeoutSeconds: 30);
                if (code != 0)
                    return new { ok = false, error = BridgeErrorText.Sanitize(err) };

                var directory = ScreenshotDirectory();
                Directory.CreateDirectory(directory);
                var local = Path.Combine(directory, ScreenshotPath.LocalFileName(now));

                var pull = new List<string>(prefix) { "pull", remote, local };
                var (pullCode, _, pullErr) = await RunProcessWithArgsAsync(_adbExe, pull, timeoutSeconds: 60);
                if (pullCode != 0)
                    return new { ok = false, error = BridgeErrorText.Sanitize(pullErr) };
                if (!File.Exists(local) || new FileInfo(local).Length == 0)
                {
                    await RunProcessWithArgsAsync(_adbExe, new List<string>(prefix) { "shell", "rm", "-f", remote }, timeoutSeconds: 15);
                    return new { ok = false, error = "截图为空或未产出，请重试" };
                }

                var cleanup = new List<string>(prefix) { "shell", "rm", "-f", remote };
                await RunProcessWithArgsAsync(_adbExe, cleanup, timeoutSeconds: 15);

                return new { ok = true, path = local };
            }
            catch (Exception ex)
            {
                return new { ok = false, error = BridgeErrorText.Sanitize(ex.Message) };
            }
        }

        /// <summary>Pictures\VioletToolBox, falling back to the profile folder when Pictures is unavailable.</summary>
        private static string ScreenshotDirectory()
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(pictures))
                pictures = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(pictures, "VioletToolBox");
        }

        private object MirrorStart(JsonElement args)
        {
            var scrcpyResolution = ToolResolver.Resolve(ToolNames.Scrcpy);
            if (!scrcpyResolution.Found)
            {
                return new { ok = false, error = scrcpyResolution.MissingReason ?? ToolchainCatalog.MissingToolHint(ToolNames.Scrcpy) };
            }

            var scrcpy = scrcpyResolution.FullPath;

            var serial = Str(args, "serial");
            if (!string.IsNullOrEmpty(serial) && !Regex.IsMatch(serial, @"^[A-Za-z0-9._:-]+$"))
                return new { ok = false, error = "设备序列号包含非法字符，已拒绝" };

            var bitrate = Int(args, "bitrateMbps", 8);
            if (bitrate is < 1 or > 1000) return new { ok = false, error = "码率需在 1–1000 Mbps 之间" };
            var maxFps = Int(args, "maxFps", 30);
            if (maxFps is < 1 or > 240) return new { ok = false, error = "帧率需在 1–240 之间" };
            var maxSize = Int(args, "maxSize", 0);
            if (maxSize != 0 && maxSize is < 160 or > 4096) return new { ok = false, error = "分辨率上限需为 0 或 160–4096" };
            var captureOrientation = Int(args, "captureOrientation", 0);
            if (captureOrientation is not (0 or 90 or 180 or 270)) return new { ok = false, error = "屏幕方向仅支持 0/90/180/270" };

            var windowWidth = 0;
            if (args.TryGetProperty("windowWidth", out var wv) && wv.ValueKind == JsonValueKind.Number)
            {
                windowWidth = wv.GetInt32();
                if (windowWidth != 0 && windowWidth is < 160 or > 7680) return new { ok = false, error = "窗口宽度需为 0 或 160–7680" };
            }
            var windowHeight = 0;
            if (args.TryGetProperty("windowHeight", out var hv) && hv.ValueKind == JsonValueKind.Number)
            {
                windowHeight = hv.GetInt32();
                if (windowHeight != 0 && windowHeight is < 160 or > 7680) return new { ok = false, error = "窗口高度需为 0 或 160–7680" };
            }

            var targetArgs = BuildMirrorArguments(args, serial, bitrate, maxFps, maxSize, windowWidth, windowHeight, captureOrientation);
            var windowTitle = BuildMirrorWindowTitle(args);
            if (!string.IsNullOrWhiteSpace(windowTitle))
            {
                targetArgs.Add("--window-title");
                targetArgs.Add(windowTitle);
            }

            StopMirrorProcess();
            var cts = RegisterLongTaskCts(ref _mirrorCts);

            lock (_mirrorAutoGate)
            {
                if (Bool(args, "autoReconnect", false))
                {
                    _mirrorAutoEnabled = true;
                    _mirrorAutoArgs = targetArgs;
                    StartMirrorAutoTimer();
                }
                if (_mirrorAutoMirrorEnabled)
                {
                    _mirrorAutoMirrorArgs = targetArgs;
                    StartMirrorAutoTimer();
                }
            }

            return LaunchScrcpy(scrcpy, targetArgs, cts);
        }

        /// <summary>Builds the scrcpy argument list from the validated start parameters.</summary>
        private static List<string> BuildMirrorArguments(JsonElement args, string serial, int bitrate, int maxFps, int maxSize, int windowWidth, int windowHeight, int captureOrientation)
        {
            var targetArgs = new List<string>();
            if (!string.IsNullOrEmpty(serial))
            {
                targetArgs.Add("-s");
                targetArgs.Add(serial);
            }
            targetArgs.Add("--video-bit-rate");
            targetArgs.Add($"{bitrate}M");
            targetArgs.Add("--max-fps");
            targetArgs.Add(maxFps.ToString());
            if (maxSize > 0)
            {
                targetArgs.Add("--max-size");
                targetArgs.Add(maxSize.ToString());
            }
            if (windowWidth > 0)
            {
                targetArgs.Add("--window-width");
                targetArgs.Add(windowWidth.ToString());
            }
            if (windowHeight > 0)
            {
                targetArgs.Add("--window-height");
                targetArgs.Add(windowHeight.ToString());
            }
            if (!Bool(args, "clipboardSync", true)) targetArgs.Add("--no-clipboard-autosync");
            if (Bool(args, "stayAwake")) targetArgs.Add("--stay-awake");
            if (Bool(args, "fullscreen")) targetArgs.Add("--fullscreen");
            if (Bool(args, "topmost")) targetArgs.Add("--always-on-top");
            if (captureOrientation != 0)
            {
                targetArgs.Add("--capture-orientation");
                targetArgs.Add(captureOrientation.ToString());
            }
            return targetArgs;
        }

        /// <summary>
        /// Assembles the custom window title from the selected device-info fields
        /// (titleFields: [{key, value}]). Missing values are dropped by
        /// <see cref="MirrorTitleBuilder"/>; an empty selection yields no title flag.
        /// </summary>
        private static string BuildMirrorWindowTitle(JsonElement args)
        {
            var parts = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (args.TryGetProperty("titleFields", out var fields) && fields.ValueKind == JsonValueKind.Array)
            {
                foreach (var field in fields.EnumerateArray())
                {
                    if (field.ValueKind != JsonValueKind.Object) continue;
                    var key = field.TryGetProperty("key", out var k) ? k.GetString() : null;
                    var value = field.TryGetProperty("value", out var v) ? v.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(key)) parts[key] = value;
                }
            }
            if (parts.Count == 0) return "";
            var title = MirrorTitleBuilder.Build(parts);
            if (title.Length > 200 || title.IndexOfAny(WindowTitleForbiddenChars) >= 0)
                throw new InvalidOperationException("窗口标题过长或包含非法字符，已拒绝");
            return title;
        }

        /// <summary>Starts scrcpy with the prepared argument list and tracks the process.</summary>
        private object LaunchScrcpy(string scrcpy, List<string> targetArgs, CancellationTokenSource cts)
        {
            Process? process = null;
            try
            {
                process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = scrcpy,
                        UseShellExecute = false,
                        CreateNoWindow = false
                    },
                    EnableRaisingEvents = true
                };
                foreach (var argument in targetArgs)
                    process.StartInfo.ArgumentList.Add(argument);
                process.Exited += (_, _) =>
                {
                    RunningProcesses.TryRemove(process.Id, out _);
                    lock (_mirrorGate)
                    {
                        if (ReferenceEquals(_mirrorProcess, process)) _mirrorProcess = null;
                    }
                    PushEventSafe("cast.stopped", new { });
                    try { process.Dispose(); } catch { }
                };
                if (!process.Start())
                {
                    ReleaseMirrorProcess(process, cts);
                    return new { ok = false, error = "投屏组件启动失败，请重试" };
                }
                RunningProcesses.TryAdd(process.Id, process);
                lock (_mirrorGate) { _mirrorProcess = process; }
                return new { ok = true };
            }
            catch
            {
                ReleaseMirrorProcess(process, cts);
                throw;
            }
        }

        // ── mirror.keyEvent: whitelisted virtual navigation keys ──
        private async Task<object> MirrorKeyEventImpl(JsonElement args)
        {
            var keycode = Int(args, "keycode", 0);
            if (!MirrorKeycode.IsAllowed(keycode))
                throw new InvalidOperationException("仅允许发送主页(3)/返回(4)/多任务(187)按键");
            var serial = await RequireSingleAdbSerialAsync();
            var (code, out_, err) = await RunProcessAsync(_adbExe,
                $"-s {serial} shell input keyevent {keycode}", timeoutSeconds: 10);
            if (code != 0)
                throw new InvalidOperationException($"按键发送失败: {BridgeErrorText.Sanitize((out_ + err).Trim())}");
            LogEvent("cast", "success", $"已发送{MirrorKeycode.Label(keycode)}");
            return new { ok = true, keycode, label = MirrorKeycode.Label(keycode) };
        }

        // ── mirror.autoReconnect: watchdog start/stop around the tracked process ──
        private object MirrorAutoReconnect(JsonElement args)
        {
            var enabled = Bool(args, "enabled", false);
            lock (_mirrorAutoGate)
            {
                _mirrorAutoEnabled = enabled;
                if (enabled)
                {
                    if (args.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object)
                    {
                        var stored = BuildStoredMirrorArguments(p);
                        if (stored.Count > 0) _mirrorAutoArgs = stored;
                    }
                    StartMirrorAutoTimer();
                }
                else if (!_mirrorAutoMirrorEnabled)
                {
                    StopMirrorAutoTimer();
                }
            }
            return new { ok = true, enabled };
        }

        // ── mirror.autoMirror: full auto-mirror switch (upstream AutoMirrorCheckBox) ──
        private object MirrorAutoMirror(JsonElement args)
        {
            var enabled = Bool(args, "enabled", false);
            lock (_mirrorAutoGate)
            {
                _mirrorAutoMirrorEnabled = enabled;
                if (enabled)
                {
                    if (args.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object)
                    {
                        var stored = BuildStoredMirrorArguments(p);
                        if (stored.Count > 0) _mirrorAutoMirrorArgs = stored;
                    }
                    StartMirrorAutoTimer();
                }
                else if (!_mirrorAutoEnabled)
                {
                    StopMirrorAutoTimer();
                }
            }
            return new { ok = true, enabled };
        }

        /// <summary>Rebuilds the stored scrcpy argument list from a parameters object.</summary>
        private static List<string> BuildStoredMirrorArguments(JsonElement p)
        {
            var stored = BuildMirrorArguments(p, Str(p, "serial"), Int(p, "bitrateMbps", 8),
                Int(p, "maxFps", 30), Int(p, "maxSize", 0),
                p.TryGetProperty("windowWidth", out var wv) && wv.ValueKind == JsonValueKind.Number ? wv.GetInt32() : 0,
                p.TryGetProperty("windowHeight", out var hv) && hv.ValueKind == JsonValueKind.Number ? hv.GetInt32() : 0,
                Int(p, "captureOrientation", 0));
            var title = BuildMirrorWindowTitle(p);
            if (!string.IsNullOrWhiteSpace(title))
            {
                stored.Add("--window-title");
                stored.Add(title);
            }
            return stored;
        }

        private void StartMirrorAutoTimer()
        {
            _mirrorAutoTimer ??= new System.Threading.Timer(_ => _ = MirrorAutoTickAsync(), null,
                TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }

        private void StopMirrorAutoTimer()
        {
            _mirrorAutoTimer?.Dispose();
            _mirrorAutoTimer = null;
        }

        private bool IsTrackedMirrorRunning()
        {
            lock (_mirrorGate)
            {
                try { return _mirrorProcess != null && !_mirrorProcess.HasExited; }
                catch { return false; }
            }
        }

        private static bool IsAnyScrcpyRunning()
        {
            try
            {
                var processes = Process.GetProcessesByName("scrcpy");
                var any = processes.Length > 0;
                foreach (var process in processes)
                {
                    try { process.Dispose(); } catch { }
                }
                return any;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Returns a connected ADB serial matching the stored <c>-s</c> argument, if any.</summary>
        private async Task<string?> FindAutoMirrorSerialAsync(List<string>? args)
        {
            if (string.IsNullOrEmpty(_adbExe) || !File.Exists(_adbExe)) return null;
            string? wanted = null;
            if (args != null)
            {
                var serialIndex = args.IndexOf("-s");
                if (serialIndex >= 0 && serialIndex + 1 < args.Count) wanted = args[serialIndex + 1];
            }
            var (code, outText, _) = await RunProcessAsync(_adbExe, "devices", timeoutSeconds: 10);
            if (code != 0) return null;
            foreach (var line in outText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || parts[1] != "device") continue;
                if (wanted == null || string.Equals(parts[0], wanted, StringComparison.Ordinal))
                    return parts[0];
            }
            return null;
        }

        private async Task MirrorAutoTickAsync()
        {
            bool autoMirror, autoReconnect;
            List<string>? mirrorArgs, reconnectArgs;
            lock (_mirrorAutoGate)
            {
                autoMirror = _mirrorAutoMirrorEnabled;
                autoReconnect = _mirrorAutoEnabled;
                mirrorArgs = _mirrorAutoMirrorArgs;
                reconnectArgs = _mirrorAutoArgs;
            }
            if (!autoMirror && !autoReconnect) return;

            if (autoMirror && mirrorArgs is { Count: > 0 })
            {
                if (MirrorAutoMirrorPolicy.Decide(true, false, IsTrackedMirrorRunning(), IsAnyScrcpyRunning(), true)
                    != MirrorAutoMirrorPolicy.AutoMirror)
                    return;
                if (Interlocked.CompareExchange(ref _mirrorAutoLaunching, 1, 0) != 0) return;
                try
                {
                    var serial = await FindAutoMirrorSerialAsync(mirrorArgs);
                    lock (_mirrorAutoGate)
                    {
                        if (!_mirrorAutoMirrorEnabled) return;
                    }
                    if (serial == null) return;
                    if (MirrorAutoMirrorPolicy.Decide(true, false, IsTrackedMirrorRunning(), IsAnyScrcpyRunning(), true)
                        != MirrorAutoMirrorPolicy.AutoMirror)
                        return;
                    LaunchStoredMirror(mirrorArgs, "自动投屏：检测到已连接设备，按当前参数自动启动", "自动投屏启动失败");
                }
                finally
                {
                    Interlocked.Exchange(ref _mirrorAutoLaunching, 0);
                }
                return;
            }

            if (!autoReconnect || reconnectArgs is not { Count: > 0 }) return;
            if (MirrorAutoMirrorPolicy.Decide(false, true, IsTrackedMirrorRunning(), false, true)
                != MirrorAutoMirrorPolicy.AutoReconnect)
                return;
            if (Interlocked.CompareExchange(ref _mirrorAutoLaunching, 1, 0) != 0) return;
            try
            {
                LaunchStoredMirror(reconnectArgs, "自动重连：scrcpy 已退出，按原参数重启", "自动重连失败");
            }
            finally
            {
                Interlocked.Exchange(ref _mirrorAutoLaunching, 0);
            }
        }

        private void LaunchStoredMirror(List<string> args, string infoMessage, string failurePrefix)
        {
            PushEventSafe("log", new { channel = "cast", level = "info", message = infoMessage });
            var scrcpy = ResolveScrcpy();
            if (scrcpy == null)
            {
                PushEventSafe("log", new { channel = "cast", level = "error", message = $"{failurePrefix}：未找到 {PlatformInfo.ToolFileName(ToolNames.Scrcpy)}" });
                return;
            }
            var cts = RegisterLongTaskCts(ref _mirrorCts);
            try
            {
                LaunchScrcpy(scrcpy, args, cts);
            }
            catch (Exception ex)
            {
                PushEventSafe("log", new { channel = "cast", level = "error", message = $"{failurePrefix}：{BridgeErrorText.Sanitize(ex.Message)}" });
            }
        }

        private void ReleaseMirrorProcess(Process? process, CancellationTokenSource cts)
        {
            if (process != null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(3000);
                    }
                }
                catch { }
                finally { process.Dispose(); }
            }
            ReleaseLongTaskCts(ref _mirrorCts, cts);
        }

        private object MirrorStop(JsonElement args)
        {
            // A manual stop also disengages both watchdogs: otherwise the tick would
            // relaunch the process the user just asked to quit.
            lock (_mirrorAutoGate)
            {
                _mirrorAutoEnabled = false;
                _mirrorAutoMirrorEnabled = false;
                StopMirrorAutoTimer();
            }
            StopMirrorProcess();
            lock (_longTaskCtsGate)
            {
                var previous = _mirrorCts;
                _mirrorCts = null;
                if (previous != null)
                {
                    try { previous.Cancel(); } catch { }
                    try { previous.Dispose(); } catch { }
                }
            }
            return new { ok = true, autoMirror = false };
        }

        /// <summary>Kills the tracked scrcpy process, removes it from the process registry, and disposes it.</summary>
        private void StopMirrorProcess()
        {
            Process? process;
            lock (_mirrorGate)
            {
                process = _mirrorProcess;
                _mirrorProcess = null;
            }
            if (process == null) return;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
                RunningProcesses.TryRemove(process.Id, out _);
            }
            catch { }
            finally
            {
                try { process.Dispose(); } catch { }
            }
        }

        // ════════════════════════ Ouga fastboot flash ════════════════════════

        private async Task<object> OugaDetectAsync()
        {
            var fastboot = ToolResolver.Resolve(ToolNames.Fastboot);
            if (!fastboot.Found) return new { serials = Array.Empty<string>() };
            var (code, out_, _) = await RunProcessAsync(fastboot.FullPath!, "devices", timeoutSeconds: 15);
            var serials = code == 0 ? AdbInvocation.ParseFastbootSerials(out_) : new List<string>();
            return new { serials = serials.ToArray() };
        }

        private object OugaLoadImageFolder(JsonElement args)
        {
            var dir = Str(args, "dir");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                throw new InvalidOperationException("目录不存在");
            // OUGA-14: recursive hierarchy parse. IMAGES/ and RADIO/ win over the special
            // my_* / oplus_engineering carrier subdirectories, which win over the root;
            // config/marker files are excluded so subdirectory partitions are never missed.
            var root = Path.GetFullPath(dir);
            var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories);
            var catalog = AfterSalesImageCatalog.Collect(root, files);
            var partitions = catalog.Select(entry => new
            {
                name = entry.Partition,
                file = entry.FilePath,
                size = entry.Size,
                dir = entry.RelativeDir,
                selected = true
            }).ToList();
            return new { partitions = partitions.ToArray() };
        }

        // ════════════════════════ Visible flashing / EDL ════════════════════════

        private async Task<object> VfLoadRomFolder(JsonElement args)
        {
            var dir = Str(args, "dir");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                throw new InvalidOperationException("ROM 目录不存在");
            var imagesDir = dir;
            // Handle the common images subdirectory layout
            var subImages = Path.Combine(dir, "images");
            if (Directory.Exists(subImages)) imagesDir = subImages;
            await MergeEdlSuperImagesBridge(dir, imagesDir);

            var xmlFiles = new List<object>();
            foreach (var xml in Directory.EnumerateFiles(dir, "*.xml", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(xml);
                if (name.StartsWith("rawprogram", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("rawprogram_unsparse", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("rawprogram", StringComparison.OrdinalIgnoreCase))
                {
                    xmlFiles.Add(new { name, path = xml });
                }
            }
            return new { romPath = dir, imagesPath = imagesDir, isThirdParty = false, xmlFiles = xmlFiles.ToArray() };
        }

        private async Task<object> EdlReadTableAsync(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            // Register this short read-table pass in the shared EDL stop slot so an
            // edl.stop request cancels it directly; ProcessRunner.KillAllOwned("edl")
            // is the outer fallback and never touches another channel's children.
            var cts = RegisterLongTaskCts(ref _edlCts, rejectIfActive: true);
            var ct = cts.Token;
            using var ownerScope = ProcessRunner.WithOwner("edl");
            var gateAcquired = false;
            try
            {
                await DeviceOperationGate.WaitAsync(ct);
                gateAcquired = true;
                var svc = new EdlService(
                    line => { var safe = BridgeErrorText.Sanitize(line); SessionLogBuffer.RecordComm(safe); LogEvent("edl", "info", safe); },
                    percent => PushEventSafe("progress", new { percent }));
                svc.StorageType = storage;
                if (!await svc.ConfigureAsync(port, ct))
                    throw new InvalidOperationException("Firehose 存储配置失败");
                _edlSession.Mark(port);
                var (rwmode, _) = await svc.TestRwModeAsync(port, ct);
                var entries = await svc.ReadPartitionTableAsync(port, rwmode, ct);
                if (entries == null || entries.Count == 0)
                    throw new InvalidOperationException("读取分区表失败：设备未返回任何分区，已拒绝按空表继续操作");
                var rows = new List<object>();
                foreach (var e in entries)
                {
                    rows.Add(new
                    {
                        name = e.Name,
                        lun = e.Lun.ToString(),
                        start = e.FirstLBA.ToString(),
                        end = e.LastLBA.ToString(),
                        size = e.SizeBytes.ToString(),
                        file = "",
                        selected = false
                    });
                }
                return rows.ToArray();
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
                ReleaseLongTaskCts(ref _edlCts, cts);
            }
        }

        private async Task<List<string>> DetectEdlPortsAsync()
        {
            if (PlatformInfo.UseNativeEdlTransport)
            {
                var count = await Task.Run(() => LibUsbTransport.CountDevices(
                    EdlTransport.EdlVendorId, EdlTransport.EdlProductId));
                if (count <= 0) return new List<string>();
                if (count == 1) return new List<string> { "USB" };
                throw new EdlTransportException(
                    $"检测到 {count} 台 9008 设备，当前仅支持单台设备连接，请断开多余设备后重试");
            }

            var bin = FindToolsDir();
            if (bin == null) return new List<string>();
            var (code, out_, _) = await RunProcessAsync(Path.Combine(bin, "lsusb.exe"), "", timeoutSeconds: 15);
            if (code != 0) return new List<string>();
            var ports = Regex.Matches(out_, @"Qualcomm HS-USB QDLoader 9008 \(COM(?<n>\d+)\)")
                .Select(m => "COM" + m.Groups["n"].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return ports;
        }

        private async Task<string> ResolveEdlPortAsync(string? port)
        {
            if (!string.IsNullOrWhiteSpace(port))
            {
                var requested = NormalizeEdlPort(port);
                // A Firehose session keeps the same COM number but the device is no
                // longer in Sahara, so a fresh lsusb scan can miss it. Trust the
                // session registry for that exact port; otherwise re-probe before
                // every task so a stale UI snapshot cannot target a different phone.
                if (_edlSession.IsActive(requested)) return requested;

                var detected = await DetectEdlPortsAsync();
                var available = detected.Select(NormalizeEdlPort).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (!available.Contains(requested, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"端口 {requested} 已不在当前 9008 设备列表中（当前：{string.Join(", ", available)}），请重新检测端口");
                return requested;
            }

            var portsNow = (await DetectEdlPortsAsync())
                .Select(NormalizeEdlPort)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (portsNow.Count == 0)
                throw new InvalidOperationException("未检测到 9008 端口，请确认设备处于 EDL 模式并连接 USB");
            if (portsNow.Count > 1)
                throw new InvalidOperationException(
                    $"检测到多个 9008 端口（{string.Join(", ", portsNow)}），请显式选择目标端口，拒绝盲操作");
            return portsNow[0];
        }

        private static List<PartitionEntry> ParsePartitionsArg(JsonElement args, int maxLun)
        {
            var list = new List<PartitionEntry>();
            if (args.TryGetProperty("partitions", out var pa) && pa.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pa.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    var name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    name = SafePath.ValidatePartitionName(name);

                    var lun = RequiredLun(p, name, maxLun);

                    var firstLba = RequiredUlong(p, "start", name);
                    var lastLba = RequiredUlong(p, "end", name);
                    var sizeBytes = RequiredUlong(p, "size", name);
                    if (lastLba < firstLba)
                        throw new InvalidOperationException($"分区 {name} 的结束 LBA 小于起始 LBA（{firstLba}-{lastLba}）");
                    if (sizeBytes == 0)
                        throw new InvalidOperationException($"分区 {name} 的 size 为 0，拒绝生成刷写/擦除/备份参数");
                    var numSectors = lastLba - firstLba + 1;
                    if (numSectors == 0)
                        throw new InvalidOperationException($"分区 {name} 的 LBA 范围为空");

                    list.Add(new PartitionEntry
                    {
                        Name = name,
                        Lun = lun,
                        FirstLBA = firstLba,
                        LastLBA = lastLba,
                        SizeBytes = sizeBytes
                    });
                }
            }
            return list;
        }

        private static int RequiredLun(JsonElement item, string partitionName, int maxLun)
        {
            if (!item.TryGetProperty("lun", out var value))
                throw new InvalidOperationException($"分区 {partitionName} 缺少 lun 字段，无法继续");

            int lun;
            if (value.ValueKind == JsonValueKind.Number)
            {
                try { lun = value.GetInt32(); }
                catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException)
                {
                    throw new InvalidOperationException($"分区 {partitionName} 的 lun 不是有效的整数");
                }
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                if (!int.TryParse(value.GetString(), out lun))
                    throw new InvalidOperationException($"分区 {partitionName} 的 lun 不是有效的整数");
            }
            else
            {
                throw new InvalidOperationException($"分区 {partitionName} 的 lun 不是有效的整数");
            }

            return EdlPartitionRules.ValidateLun(lun, maxLun, partitionName);
        }

        private static int MaxLunForStorage(string storage) =>
            storage == "emmc" ? EdlPartitionRules.MaxEmmcLun : EdlPartitionRules.MaxUfsLun;

        private static bool IsGptPartitionName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var trimmed = name.Trim();
            return trimmed.Equals("gpt", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("primarygpt", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("backupgpt", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("gpt_main", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("gpt_backup", StringComparison.OrdinalIgnoreCase);
        }

        private static ulong RequiredUlong(JsonElement item, string field, string partitionName)
        {
            if (!item.TryGetProperty(field, out var value))
                throw new InvalidOperationException($"分区 {partitionName} 缺少 {field} 字段，无法继续");

            if (value.ValueKind == JsonValueKind.Number)
            {
                try { return value.GetUInt64(); }
                catch (InvalidOperationException) { }
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (ulong.TryParse(text, out var parsed)) return parsed;
            }

            throw new InvalidOperationException($"分区 {partitionName} 的 {field} 不是有效的无符号整数");
        }

        private static string? ResolvePartitionFilePath(string? file, string imagesPath)
        {
            if (string.IsNullOrWhiteSpace(file)) return null;

            if (Path.IsPathRooted(file))
            {
                var absolute = Path.GetFullPath(file);
                if (!BridgePathPolicy.IsRegularFile(absolute)) return null;
                return absolute;
            }

            if (string.IsNullOrWhiteSpace(imagesPath)) return null;

            var root = Path.GetFullPath(imagesPath);
            var candidate = Path.GetFullPath(Path.Combine(root, file));
            var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                return null;
            if (!BridgePathPolicy.IsRegularFile(candidate)) return null;
            return candidate;
        }

        /// <summary>
        /// Fail before the package GPT is replaced when any explicitly selected image is
        /// missing, empty, or larger than the partition it targets. The package-GPT writer
        /// validates the rawprogram rows, but the selected rows are resolved here first;
        /// otherwise an oversized or missing file would only fail after the new table was
        /// already written to the device.
        /// </summary>
        private static void ValidateSelectedImagesBeforeWrite(
            IReadOnlyList<PartitionEntry> parts,
            Dictionary<string, string> files,
            string imagesPath,
            int sectorSize)
        {
            var duplicateNames = parts
                .GroupBy(p => p.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (duplicateNames.Count > 0)
                throw new InvalidOperationException(
                    $"分区列表包含重复项：{string.Join(", ", duplicateNames)}，已在写入 GPT 前拒绝");

            foreach (var part in parts)
            {
                if (part.FirstLBA == 0)
                    throw new InvalidOperationException($"分区 {part.Name} 的起始 LBA 为 0，已在写入 GPT 前拒绝");
                if (part.LastLBA < part.FirstLBA)
                    throw new InvalidOperationException(
                        $"分区 {part.Name} 的 LBA 范围无效（{part.FirstLBA}-{part.LastLBA}），已在写入 GPT 前拒绝");
                if (part.SizeBytes == 0)
                    throw new InvalidOperationException($"分区 {part.Name} 的容量为 0，已在写入 GPT 前拒绝");
                var partitionSectors = EdlBounds.TrySectorCount(part.FirstLBA, part.LastLBA)
                    ?? throw new InvalidOperationException($"分区 {part.Name} 的 LBA 范围无效，已在写入 GPT 前拒绝");
                var rangeBytes = EdlPartitionRules.MaxSizeBytes(part.FirstLBA, part.LastLBA, sectorSize, part.Name);
                if (part.SizeBytes > rangeBytes)
                    throw new InvalidOperationException(
                        $"分区 {part.Name} 声明容量 {part.SizeBytes:N0} 超过 LBA 范围容量 {rangeBytes:N0}，已在写入 GPT 前拒绝");

                if (!files.TryGetValue(part.Name, out var file) || string.IsNullOrWhiteSpace(file))
                    throw new InvalidOperationException(
                        $"分区 {part.Name} 缺少镜像文件，已在写入 GPT 前拒绝");

                var resolved = ResolvePartitionFilePath(file, imagesPath)
                    ?? throw new InvalidOperationException(
                        $"分区 {part.Name} 的镜像文件不存在或不是常规文件：{file}，已在写入 GPT 前拒绝");

                var length = new FileInfo(resolved).Length;
                if (length <= 0)
                    throw new InvalidOperationException(
                        $"分区 {part.Name} 的镜像为空：{resolved}，已在写入 GPT 前拒绝");

                if ((ulong)length > part.SizeBytes)
                    throw new InvalidOperationException(
                        $"镜像超出分区容量：{part.Name} 分区 {part.SizeBytes:N0} bytes，镜像 {length:N0} bytes，已在写入 GPT 前拒绝");
                if ((ulong)length % (ulong)sectorSize != 0)
                    throw new InvalidOperationException(
                        $"镜像未按 {sectorSize} 字节扇区对齐：{part.Name} 镜像 {length:N0} bytes，已在写入 GPT 前拒绝");
                var actualSectors = ((ulong)length + (ulong)sectorSize - 1) / (ulong)sectorSize;
                if (actualSectors > partitionSectors)
                    throw new InvalidOperationException(
                        $"镜像扇区数超出分区边界：{part.Name} 可用 {partitionSectors} sectors，镜像需要 {actualSectors} sectors，已在写入 GPT 前拒绝");
            }
        }

        private static Dictionary<string, string> ParsePartitionFiles(JsonElement args)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (args.TryGetProperty("partitions", out var pa) && pa.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pa.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    var name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var file = p.TryGetProperty("file", out var f) ? f.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(name)) map[name] = file;
                }
            }
            return map;
        }

        private static string StorageArg(JsonElement args)
        {
            var storage = Str(args, "storage", "ufs").Trim().ToLowerInvariant();
            if (storage is not ("ufs" or "emmc"))
                throw new InvalidOperationException("storage 仅支持 ufs 或 emmc");
            return storage;
        }

        private long EdlLongTaskAsync(string port, Func<EdlService, string, Task> body, string storage = "ufs")
            => EdlLongTaskAsyncCore(port, (svc, rwmode, _) => body(svc, rwmode), storage);

        private long EdlLongTaskAsync(string port, Func<EdlService, string, CancellationToken, Task> body, string storage = "ufs")
            => EdlLongTaskAsyncCore(port, body, storage);

        private long EdlLongTaskAsyncCore(string port, Func<EdlService, string, CancellationToken, Task> body, string storage)
        {
            var cts = RegisterLongTaskCts(ref _edlCts, rejectIfActive: true);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var edlTail = DoneEventContract.Tail(DoneEventContract.OperationEdl);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                EdlCurrentToken.Value = ct;
                using var ownerScope = ProcessRunner.WithOwner("edl");
                var gateAcquired = false;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    port = await ResolveEdlPortAsync(port);
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    var svc = new EdlService(
                        line => { var safe = BridgeErrorText.Sanitize(line); SessionLogBuffer.RecordComm(safe); LogEvent("edl", "info", safe); },
                        percent => PushEventSafe("progress", new { percent, operationId }));
                    svc.StorageType = storage;
                    if (!await svc.ConfigureAsync(port, ct))
                        throw new InvalidOperationException("Firehose 存储配置失败");
                    _edlSession.Mark(port);
                    var (rwmode, _) = await svc.TestRwModeAsync(port, ct);
                    await body(svc, rwmode, ct);
                    LogEvent("edl", "success", "操作完成");
                    PushEventSafe("edl.done", new { ok = true, operationId, operation = edlTail.Operation, epoch = edlTail.Epoch });
                }
                catch (OperationCanceledException)
                {
                    _edlSession.Clear();
                    LogEvent("edl", "warn", "操作已取消");
                    PushEventSafe("edl.done", new { ok = false, error = "操作已取消", operationId, operation = edlTail.Operation, epoch = edlTail.Epoch });
                }
                catch (Exception ex)
                {
                    _edlSession.Clear();
                    LogEvent("edl", "error", "操作失败:" + ex);
                    PushEventSafe("edl.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = edlTail.Operation, epoch = edlTail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _edlCts, cts);
                }
            }, ct);
            return operationId;
        }

        private async Task<object> EdlBackupPartitions(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var destDir = Str(args, "destDir");
            var exportXml = Bool(args, "exportXml", false);
            if (string.IsNullOrEmpty(destDir)) throw new InvalidOperationException("缺少备份目录");
            destDir = SafePath.ValidateUserOutputDirectory(destDir, "destDir");
            var xmlPath = exportXml
                ? SafePath.ValidateNewOutputFile(Path.Combine(destDir, "rawprogram_backup.xml"), "xmlPath")
                : null;
            var storage = StorageArg(args);
            var parts = ParsePartitionsArg(args, MaxLunForStorage(storage));
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                Directory.CreateDirectory(destDir);
                long requiredBytes = 0;
                foreach (var part in parts)
                {
                    if (part.SizeBytes > (ulong)(long.MaxValue - requiredBytes))
                        throw new InvalidOperationException("备份总大小超出支持范围，已拒绝");
                    requiredBytes += (long)part.SizeBytes;
                }
                var root = Path.GetPathRoot(Path.GetFullPath(destDir)) ?? string.Empty;
                if (!string.IsNullOrEmpty(root))
                {
                    var available = new DriveInfo(root).AvailableFreeSpace;
                    // Keep headroom for filesystem metadata and the XML export.
                    if (available < requiredBytes + 256L * 1024 * 1024)
                        throw new InvalidOperationException(
                            $"备份目录空间不足：需要约 {requiredBytes + 256L * 1024 * 1024:N0} bytes，可用 {available:N0} bytes");
                }
                var preExistingBackup = new HashSet<string>(
                    Directory.EnumerateFiles(destDir), StringComparer.OrdinalIgnoreCase);
                var exported = new List<(PartitionEntry part, string file)>();
                try
                {
                    foreach (var part in parts)
                    {
                        ctCheck();
                        LogEvent("edl", "info", $"备份分区 {part.Name}");
                        var file = await svc.BackupPartitionAsync(port, rwmode, part, destDir, ct);
                        if (!string.IsNullOrEmpty(file) && File.Exists(file))
                        {
                            exported.Add((part, file));
                        }
                    }
                    if (exported.Count == 0)
                        throw new InvalidOperationException("没有成功备份任何分区");
                    if (exported.Count != parts.Count)
                        throw new InvalidOperationException(
                            $"备份未全部成功：成功 {exported.Count}，失败 {parts.Count - exported.Count}");
                    if (exportXml && exported.Count > 0)
                    {
                        LogEvent("edl", "info", "导出 rawprogram XML 备份清单");
                        var sb = new StringBuilder();
                        var sectorSize = storage == "emmc" ? 512UL : 4096UL;
                        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
                        sb.AppendLine("<data>");
                        foreach (var (part, file) in exported)
                        {
                            var numSectors = (part.SizeBytes + sectorSize - 1) / sectorSize;
                            var xmlName = System.Security.SecurityElement.Escape(Path.GetFileName(file)) ?? "";
                            var xmlLabel = System.Security.SecurityElement.Escape(part.Name) ?? "";
                            sb.AppendLine(
                                $"  <program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" file_sector_offset=\"0\" filename=\"{xmlName}\" label=\"{xmlLabel}\" num_partition_sectors=\"{numSectors}\" physical_partition_number=\"{part.Lun}\" start_sector=\"{part.FirstLBA}\" />");
                        }
                        sb.AppendLine("</data>");
                        await File.WriteAllTextAsync(xmlPath!, sb.ToString());
                        LogEvent("edl", "success", $"已导出备份清单 -> {xmlPath}");
                    }
                }
                catch
                {
                    // Roll back only images created by this backup run; pre-existing user files stay.
                    foreach (var file in Directory.EnumerateFiles(destDir))
                    {
                        if (preExistingBackup.Contains(file)) continue;
                        try { File.Delete(file); } catch { }
                    }
                    throw;
                }
            }, storage);
            return new { ok = true, operationId };
        }

        /// <summary>
        /// Read-only static preflight for edl.flashSelected. It never touches the device or
        /// writes files, and wrong confirm words are reported in the result instead of
        /// aborting the call.
        /// </summary>
        private FlashPreflight.Result EdlFlashPreflight(JsonElement args)
        {
            var protectLun5 = BoolArgOrOptions(args, "protectLun5", false);
            var formatDataAfter = BoolArgOrOptions(args, "formatDataAfter", false);
            var imagesPath = Str(args, "imagesPath", "");

            string storage;
            List<PartitionEntry> parts;
            Dictionary<string, string> files;
            try
            {
                storage = StorageArg(args);
                parts = ParsePartitionsArg(args, MaxLunForStorage(storage));
                files = ParsePartitionFiles(args);
            }
            catch (Exception ex)
            {
                return FlashPreflight.ArgumentError(ex.Message);
            }

            return FlashPreflight.Check(
                parts, files, imagesPath, protectLun5, formatDataAfter, Str(args, "confirm"), storage);
        }

        private async Task<object> EdlFlashSelected(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var protectLun5 = BoolArgOrOptions(args, "protectLun5", false);
            var autoReboot = BoolArgOrOptions(args, "autoReboot", false);
            var formatDataAfter = BoolArgOrOptions(args, "formatDataAfter", false);
            var imagesPath = Str(args, "imagesPath", "");
            var storage = StorageArg(args);
            var expectedProduct = Str(args, "expectedProduct", "");
            var parts = ParsePartitionsArg(args, MaxLunForStorage(storage));
            var files = ParsePartitionFiles(args);
            // Fail-closed preflight before any EDL session or write: every selected partition
            // must pass the partition gate, image existence/size/alignment checks, confirm
            // grammar and package manifest verification. Runs off the UI thread because
            // manifest verification hashes every listed file.
            var preflight = await Task.Run(() => FlashPreflight.Check(
                parts, files, imagesPath, protectLun5, formatDataAfter, Str(args, "confirm"), storage));
            if (!preflight.Ok || !preflight.Ready)
                throw new InvalidOperationException(string.Join("；", preflight.Errors));
            if (formatDataAfter)
            {
                // Post-flash data wipe reuses the factory-reset erase channel: the same
                // GuardPartitionErase allow-list (userdata/metadata/frp) plus the ERASE word.
                foreach (var target in new[] { "userdata", "metadata", "frp" })
                    GuardPartitionErase(target);
            }
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var table = await svc.ReadPartitionTableAsync(port, rwmode, ct);
                if (table == null || table.Count == 0)
                    throw new InvalidOperationException("无法读取设备 GPT，已拒绝按调用方提供的 LBA 盲刷");
                ValidatePartitionsAgainstDevice(parts, table);

                var flashNames = parts.Select(p => p.Name).ToList();
                if (EdlPackageRequiresProductBinding(flashNames))
                {
                    var packageRoot = imagesPath;
                    if (string.IsNullOrWhiteSpace(packageRoot))
                    {
                        // "Flash selected" normally receives no imagesPath; derive the package
                        // root from the chosen image so Projectconfig.mk can still anchor the check.
                        var firstFile = files.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                        if (!string.IsNullOrWhiteSpace(firstFile) && Path.IsPathRooted(firstFile))
                            packageRoot = Path.GetDirectoryName(firstFile) ?? string.Empty;
                    }
                    var packageProjectIds = FirmwarePackageClassifier.ReadPackageProjectIds(packageRoot);
                    string? deviceProject = null;
                    var deviceReadSucceeded = true;
                    try
                    {
                        var versionService = new EdlVersionInfoService(svc, port, rwmode,
                            (level, message) => LogEvent("edl", level, message));
                        var buildProp = await versionService.ReadAsync(ct);
                        deviceProject = buildProp.Get("ro.separate.soft", "ro.vendor.product.oem");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        deviceReadSucceeded = false;
                        LogEvent("edl", "warn", $"读取设备机型/项目号失败：{BridgeErrorText.Sanitize(ex.Message)}");
                    }

                    VerifyEdlPackageProduct(flashNames, packageProjectIds, deviceReadSucceeded, deviceProject,
                        expectedProduct, out var humanResponsible);
                    if (humanResponsible)
                        LogEvent("edl", "warn", "人工担责路径：设备机型不可读，按显式声明 expectedProduct 放行引导分区写入");
                }

                int eligible = 0, flashed = 0, failed = 0;
                foreach (var part in parts)
                {
                    ctCheck();
                    if (protectLun5 && part.Name.Equals("userdata", StringComparison.OrdinalIgnoreCase))
                    {
                        LogEvent("edl", "warn", $"保护 LUN5 已开启，跳过 {part.Name}");
                        continue;
                    }
                    eligible++;
                    if (!files.TryGetValue(part.Name, out var file) || string.IsNullOrEmpty(file))
                    {
                        failed++;
                        LogEvent("edl", "error", $"分区 {part.Name} 缺少镜像文件，无法刷写");
                        continue;
                    }
                    var resolved = ResolvePartitionFilePath(file, imagesPath);
                    if (resolved == null)
                    {
                        failed++;
                        LogEvent("edl", "error", $"分区 {part.Name} 的镜像文件不存在：{file}");
                        continue;
                    }
                    LogEvent("edl", "info", $"刷写分区 {part.Name} <- {Path.GetFileName(resolved)}");
                    var ok = await svc.FlashPartitionNormalAsync(port, rwmode, part, resolved, ct);
                    if (ok) flashed++; else failed++;
                }
                if (eligible == 0)
                    throw new InvalidOperationException("所有选定分区都被保护规则跳过，未执行刷写");
                if (flashed == 0 || failed > 0)
                    throw new InvalidOperationException($"刷写未全部成功：成功 {flashed}，失败 {failed}");
                if (formatDataAfter)
                {
                    foreach (var name in new[] { "userdata", "metadata", "frp" })
                    {
                        ctCheck();
                        var part = table.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                        if (part == null)
                        {
                            LogEvent("edl", "warn", $"刷后格式化：分区 {name} 未在分区表中找到，跳过");
                            continue;
                        }
                        LogEvent("edl", "warn", $"刷后格式化：擦除 {name}");
                        if (!await svc.ErasePartitionAsync(port, rwmode, part, ct))
                            throw new InvalidOperationException($"刷后格式化 {name} 失败，已中止");
                    }
                }
                if (autoReboot)
                {
                    LogEvent("edl", "info", "刷后自动重启设备");
                    if (!await svc.ResetDeviceAsync(port, ct))
                        throw new InvalidOperationException("设备复位命令失败，无法确认设备已重启");
                    _edlSession.Clear();
                }
            }, storage);
            return new { ok = true, operationId };
        }

        private async Task<object> EdlErasePartitions(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            var parts = ParsePartitionsArg(args, MaxLunForStorage(storage));
            // Safety gate: critical/boot partitions are rejected for erase
            foreach (var part in parts) GuardPartitionErase(part.Name);
            RequireConfirm(args, "ERASE");
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var table = await svc.ReadPartitionTableAsync(port, rwmode, ct);
                if (table == null || table.Count == 0)
                    throw new InvalidOperationException("无法读取设备 GPT，已拒绝按调用方提供的 LBA 盲擦");
                ValidatePartitionsAgainstDevice(parts, table);

                int erased = 0, failed = 0;
                foreach (var part in parts)
                {
                    ctCheck();
                    LogEvent("edl", "warn", $"擦除分区 {part.Name}");
                    var ok = await svc.ErasePartitionAsync(port, rwmode, part, ct);
                    if (ok) erased++; else failed++;
                }
                if (erased == 0 || failed > 0)
                    throw new InvalidOperationException($"擦除未全部成功：成功 {erased}，失败 {failed}");
            }, storage);
            return new { ok = true, operationId };
        }

        private void ctCheck()
        {
            EdlCurrentToken.Value.ThrowIfCancellationRequested();
        }

        private void VerifyPackageIntegrity(string packageRoot)
        {
            if (!FirmwareIntegrityVerifier.HasManifest(packageRoot))
            {
                var fingerprint = FirmwareIntegrityVerifier.ComputeFingerprint(packageRoot);
                LogEvent("edl", "warn",
                    $"未找到 {FirmwareIntegrityVerifier.ManifestName}，跳过整包 MD5；已计算内容指纹 {fingerprint} 用于审计追踪");
                return;
            }
            var integrity = FirmwareIntegrityVerifier.Verify(packageRoot);
            if (!integrity.Ok)
            {
                var detail = string.Join("；", integrity.Errors.Take(10));
                throw new InvalidOperationException(
                    $"固件清单校验失败：{integrity.Errors.Count} 项错误（共 {integrity.Entries} 条）；{detail}");
            }
            LogEvent("edl", "success", $"固件清单校验通过：{integrity.Verified}/{integrity.Entries} 个文件");
        }

        private object EdlFlashRom(JsonElement args)
        {
            var devprg = Str(args, "devprg");
            var digest = Str(args, "digest");
            var sig = Str(args, "sig");
            var requireDigest = Bool(args, "requireDigest", true);
            var verify = Bool(args, "verify", true);
            if (EdlProgrammerLocator.IsPackageDirectory(devprg))
            {
                // Directory / extracted package: locate the programmer inside; explicit
                // digest/sig values supplied by the caller still win over package picks.
                var located = EdlProgrammerLocator.ResolvePackageDirectory(devprg, requiresOplusPackage: requireDigest);
                devprg = located.ProgrammerPath;
                if (requireDigest)
                {
                    digest = string.IsNullOrWhiteSpace(digest) ? located.DigestPath ?? string.Empty : BridgePathPolicy.EnsureRegularFile(digest, "digest");
                    sig = string.IsNullOrWhiteSpace(sig) ? located.SignaturePath ?? string.Empty : BridgePathPolicy.EnsureRegularFile(sig, "sig");
                }
            }
            else
            {
                devprg = BridgePathPolicy.EnsureRegularFile(devprg, "devprg");
                if (requireDigest)
                {
                    digest = BridgePathPolicy.EnsureRegularFile(digest, "digest");
                    sig = BridgePathPolicy.EnsureRegularFile(sig, "sig");
                }
            }
            // Safety gate: full-package flashing overwrites all partitions (including GPT/boot); confirm word FLASH-ROM is required.
            RequireConfirm(args, "FLASH-ROM");
            var protectLun5 = BoolArgOrOptions(args, "protectLun5", false);
            var skipPatch = BoolArgOrOptions(args, "skipPatch", false);
            var autoReboot = BoolArgOrOptions(args, "autoReboot", false);
            var storage = StorageArg(args);
            var parsedParts = ParsePartitionsArg(args, MaxLunForStorage(storage));
            // GPT rows are applied by the dedicated package-GPT writer. Leaving them in
            // the normal partition list would make the post-GPT live-table check fail
            // after the table was already replaced.
            var parts = parsedParts
                .Where(part => !IsGptPartitionName(part.Name))
                .ToList();
            var files = ParsePartitionFiles(args);
            var imagesPath = Str(args, "imagesPath", "");
            var expectedProduct = Str(args, "expectedProduct", "");
            if (parts.Count == 0 && !args.TryGetProperty("xmls", out _))
                throw new InvalidOperationException("整包刷写至少需要提供分区列表或 rawprogram XML，拒绝空任务");
            var xmls = new List<string>();
            if (args.TryGetProperty("xmls", out var xa) && xa.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in xa.EnumerateArray())
                {
                    string? s = null;
                    if (x.ValueKind == JsonValueKind.String)
                        s = x.GetString();
                    else if (x.ValueKind == JsonValueKind.Object &&
                             x.TryGetProperty("path", out var pp) && pp.ValueKind == JsonValueKind.String)
                        s = pp.GetString();

                    if (!string.IsNullOrEmpty(s))
                    {
                        s = BridgePathPolicy.EnsureRegularFile(s, "xml");
                        xmls.Add(s);
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(imagesPath) && xmls.Count > 0)
                imagesPath = Path.GetDirectoryName(xmls[0]) ?? imagesPath;
            if (!skipPatch && xmls.Count > 0 && !Directory.Exists(imagesPath))
                throw new InvalidOperationException("已提供 rawprogram XML，但缺少有效的镜像目录，拒绝继续");

            // Verify the package manifest after the images directory is resolved (including
            // the XML-directory fallback), so MCP callers without imagesPath still get the
            // same fail-closed checksum gate.
            var packageRoot = !string.IsNullOrWhiteSpace(imagesPath)
                ? imagesPath
                : Path.GetDirectoryName(devprg) ?? string.Empty;
            VerifyPackageIntegrity(packageRoot);

            // Resolve every selected image before any Firehose or GPT write. This is the
            // preflight that must run before WritePackageGptAsync, not inside the flash loop.
            var sectorSizeForStorage = storage == "emmc" ? 512 : 4096;
            ValidateSelectedImagesBeforeWrite(parts, files, imagesPath, sectorSizeForStorage);

            // Validate rawprogram XML ranges against the live GPT before writing; otherwise the
            // XML-only path could still bypass the explicit partition validation below.
            var xmlParts = new List<PartitionEntry>();
            var xmlReader = new EdlService();
            foreach (var xml in xmls)
            {
                foreach (var info in xmlReader.ReadPartitionXmlInfo(xml))
                {
                    // GPT rows are written by the dedicated package-GPT writer, regardless
                    // of whether the XML labels them PrimaryGPT/BackupGPT or gpt_main*/gpt_backup*.
                    if (IsGptPartitionName(info.label) ||
                        Regex.IsMatch(info.filename ?? "", @"gpt_(main|backup)|^gptmain", RegexOptions.IgnoreCase))
                        continue;
                    if (string.IsNullOrWhiteSpace(info.label) || info.numPartitionSectors == 0)
                        throw new InvalidOperationException($"rawprogram XML 分区条目缺少 label 或 num_partition_sectors: {xml}");
                    if (info.sectorSize == 0)
                        throw new InvalidOperationException($"rawprogram XML 缺少 SECTOR_SIZE_IN_BYTES，无法确定分区尺寸，已拒绝: {xml}");
                    var sectorSize = info.sectorSize;
                    var firstLba = info.startSector;
                    var lastLbaOrNull = EdlBounds.TryLastLba(firstLba, info.numPartitionSectors);
                    if (lastLbaOrNull is null)
                        throw new InvalidOperationException($"分区 {info.label} 的 LBA 范围超出无符号整数上限，已拒绝");
                    var lastLba = lastLbaOrNull.Value;
                    var sizeBytes = checked(info.numPartitionSectors * sectorSize);
                    if (!string.IsNullOrWhiteSpace(info.filename))
                    {
                        var resolvedImage = ResolvePartitionFilePath(info.filename, imagesPath);
                        if (resolvedImage == null)
                            throw new InvalidOperationException(
                                $"rawprogram XML 引用的镜像不存在：{info.label} <- {info.filename}，已拒绝继续");
                        var actualBytes = (ulong)new FileInfo(resolvedImage).Length;
                        if (actualBytes > sizeBytes)
                            throw new InvalidOperationException(
                                $"rawprogram XML 声明的分区容量小于实际镜像：{info.label} 声明 {sizeBytes:N0} bytes，镜像 {actualBytes:N0} bytes");
                    }
                    xmlParts.Add(new PartitionEntry
                    {
                        Name = SafePath.ValidatePartitionName(info.label),
                        Lun = EdlPartitionRules.ValidateLun(info.physicalPartitionNumber, MaxLunForStorage(storage), info.label),
                        FirstLBA = firstLba,
                        LastLBA = lastLba,
                        SizeBytes = sizeBytes
                    });
                }
            }

            var duplicateXmlRows = xmlParts
                .GroupBy(p => $"{p.Lun}:{p.Name}", StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (duplicateXmlRows.Count > 0)
                throw new InvalidOperationException(
                    $"rawprogram XML 包含重复分区行：{string.Join(", ", duplicateXmlRows)}，已在写入 GPT 前拒绝");
            foreach (var group in xmlParts.GroupBy(p => p.Lun))
            {
                PartitionEntry? previous = null;
                foreach (var row in group.OrderBy(p => p.FirstLBA))
                {
                    if (previous != null && row.FirstLBA <= previous.LastLBA)
                        throw new InvalidOperationException(
                            $"rawprogram XML 中分区 {previous.Name} 与 {row.Name} 的 LBA 范围重叠，已在写入 GPT 前拒绝");
                    if (row.FirstLBA == 0 || row.LastLBA < row.FirstLBA || row.SizeBytes == 0)
                        throw new InvalidOperationException(
                            $"rawprogram XML 中分区 {row.Name} 的 LBA/容量无效，已在写入 GPT 前拒绝");
                    previous = row;
                }
            }

            // Preflight patch XML: a package with no patch family is a normal no-patch
            // package, while a partially missing family must fail before any write.
            var packageGptPrograms = xmls.Count > 0
                ? CollectGptPrograms(xmls)
                : new List<GptTableValidator.GptProgramDescriptor>();
            var packageHasGpt = packageGptPrograms.Count > 0;
            var applyPatch = !skipPatch && xmls.Count > 0;
            var patchLabels = new List<string>();
            var patchPaths = new List<string>();
            if (applyPatch)
            {
                var patchPlan = xmlReader.InspectPatchXmls(xmls, imagesPath);
                if (patchPlan.Total > 0 && patchPlan.Missing == patchPlan.Total)
                {
                    if (packageHasGpt)
                        throw new InvalidOperationException(
                            "固件包含 GPT 条目但缺少全部 patch XML，无法修正设备端 GPT 校验信息，已在写入前拒绝");
                    LogEvent("edl", "warn", $"未找到 patch XML（共 {patchPlan.Total} 个），按无补丁包继续");
                    applyPatch = false;
                }
                else if (patchPlan.Missing > 0)
                {
                    throw new InvalidOperationException(
                        $"patch XML 不完整：缺失 {patchPlan.Missing}/{patchPlan.Total} 个，已在写入前拒绝");
                }
                patchPaths = patchPlan.PatchPaths.Where(File.Exists).ToList();
                foreach (var patchPath in patchPaths)
                    patchLabels.AddRange(xmlReader.ReadPatchXmlLabels(patchPath));
            }
            if (packageHasGpt)
            {
                if (!applyPatch)
                    throw new InvalidOperationException(
                        "固件包含 GPT 条目，不能跳过 patch XML，已在写入前拒绝");
                if (CountDiskPatches(patchPaths) == 0)
                    throw new InvalidOperationException(
                        "固件包含 GPT 条目，但 patch XML 中不含设备端 DISK 补丁，无法在写入后修正设备 GPT，已在写入前拒绝");
            }
            var flashPartitionNames = parts.Select(p => p.Name)
                .Concat(xmlParts.Select(p => p.Name))
                .Concat(patchLabels)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // XML-only submissions were accepted by the UI but the write loop only
            // consumes explicit partition rows. Reject them before any Firehose/GPT
            // action instead of writing a new table and then failing with no data.
            if (parts.Count == 0)
                throw new InvalidOperationException(
                    "未勾选任何带镜像的分区，仅凭 rawprogram XML 不会下发写盘；请先加载 XML 预览并勾选要刷入的分区");

            if (packageHasGpt)
            {
                var packageTargets = xmlParts.ToDictionary(
                    part => $"{part.Lun}:{part.Name}", StringComparer.OrdinalIgnoreCase);
                foreach (var part in parts)
                {
                    if (!packageTargets.TryGetValue($"{part.Lun}:{part.Name}", out var target))
                        throw new InvalidOperationException(
                            $"所选分区 {part.Lun}:{part.Name} 不在包内 rawprogram 中；含 GPT 的整包不允许混入表外分区，已在写入前拒绝");
                    if (part.FirstLBA != target.FirstLBA ||
                        part.LastLBA != target.LastLBA ||
                        part.SizeBytes != target.SizeBytes)
                        throw new InvalidOperationException(
                            $"所选分区 {part.Name} 的 LBA/容量与包内 rawprogram 不一致，已在写入 GPT 前拒绝");
                }
            }

            // Whole-package flashing intentionally covers boot/system partitions, so it
            // cannot use GuardPartitionWrite's hard reject. Keep a shared-list warning as
            // the second-line signal and leave the operation's FLASH-ROM confirmation intact.
            var criticalTargets = flashPartitionNames
                .Where(IsCriticalPartition)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (criticalTargets.Count > 0)
                LogEvent("edl", "warn", $"整包将覆盖关键分区: {string.Join(", ", criticalTargets)}");

            // Cancel any running EDL task before replacing the shared cancellation source.
            var cts = RegisterLongTaskCts(ref _edlCts, rejectIfActive: true);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var edlTail = DoneEventContract.Tail(DoneEventContract.OperationEdl);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                EdlCurrentToken.Value = ct;
                using var ownerScope = ProcessRunner.WithOwner("edl");
                var gateAcquired = false;
                IReadOnlyList<string> skippedRomPartitions = Array.Empty<string>();
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;

                    // Auto-detect the 9008 port when the page does not pass a port
                    var port = await ResolveEdlPortAsync(Str(args, "port", ""));

                    var svc = new EdlService(
                        line => { var safe = BridgeErrorText.Sanitize(line); SessionLogBuffer.RecordComm(safe); LogEvent("edl", "info", safe); },
                        percent => PushEventSafe("progress", new { percent, operationId }));
                    svc.StorageType = storage;

                    var reuseSession = _edlSession.IsActive(port);
                    if (reuseSession)
                    {
                        LogEvent("edl", "info", $"复用已建立的 Firehose 会话（{port}），跳过重复发送编程器");
                    }
                    else
                    {
                        LogEvent("edl", "info", $"发送编程器 {Path.GetFileName(devprg)}");
                        if (!await svc.SendProgrammerAsync(port, devprg, ct))
                            throw new InvalidOperationException("发送编程器失败");
                        if (!string.IsNullOrEmpty(digest) && File.Exists(digest))
                        {
                            LogEvent("edl", "info", "发送摘要");
                            if (!await svc.SendDigestsAsync(port, digest, ct))
                                throw new InvalidOperationException("发送摘要失败");
                        }
                        if (verify && !await svc.SendVerifyAsync(port, ct))
                            throw new InvalidOperationException("Firehose 连接校验失败");
                        if (!string.IsNullOrEmpty(sig) && File.Exists(sig))
                        {
                            LogEvent("edl", "info", "发送签名表");
                            if (!await svc.SendSignatureAsync(port, sig, ct))
                                throw new InvalidOperationException("发送签名表失败");
                        }
                        if (verify && !await svc.SendSha256InitAsync(port, ct))
                            throw new InvalidOperationException("Firehose SHA256 初始化失败");
                    }
                    LogEvent("edl", "info", $"配置存储 ({storage})");
                    if (!await svc.ConfigureAsync(port, ct))
                    {
                        if (reuseSession) _edlSession.Clear();
                        throw new InvalidOperationException(reuseSession
                            ? "Firehose 会话已失效，请重新进入 Firehose 后再刷写"
                            : "Firehose 存储配置失败");
                    }
                    _edlSession.Mark(port);
                    var (rwmode, _) = await svc.TestRwModeAsync(port, ct);

                    // Model/project binding must be decided before writing GPT: a package
                    // for another model must not get as far as a partition-table write.
                    if (EdlPackageRequiresProductBinding(flashPartitionNames))
                    {
                        var productPackageRoot = !string.IsNullOrWhiteSpace(imagesPath)
                            ? imagesPath
                            : Path.GetDirectoryName(devprg) ?? string.Empty;
                        var packageProjectIds = FirmwarePackageClassifier.ReadPackageProjectIds(productPackageRoot);
                        string? deviceProject = null;
                        var deviceReadSucceeded = true;
                        try
                        {
                            var versionService = new EdlVersionInfoService(svc, port, rwmode,
                                (level, message) => LogEvent("edl", level, message));
                            var buildProp = await versionService.ReadAsync(ct);
                            deviceProject = buildProp.Get("ro.separate.soft", "ro.vendor.product.oem");
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            deviceReadSucceeded = false;
                            LogEvent("edl", "warn", $"读取设备机型/项目号失败：{BridgeErrorText.Sanitize(ex.Message)}");
                        }

                        VerifyEdlPackageProduct(flashPartitionNames, packageProjectIds, deviceReadSucceeded,
                            deviceProject, expectedProduct, out var humanResponsible);
                        if (humanResponsible)
                            LogEvent("edl", "warn", "人工担责路径：设备机型不可读，按显式声明 expectedProduct 放行引导分区写入");
                    }

                    // Package GPT entries are written through a validated GPT-only XML before
                    // the normal partitions. The table is re-read below, so every subsequent
                    // LBA check runs against the new table rather than the old one.
                    if (xmls.Count > 0)
                    {
                        var gptSectorSize = storage == "emmc" ? 512 : 4096;
                        await WritePackageGptAsync(svc, port, rwmode, xmls, xmlParts, imagesPath, gptSectorSize, ct);
                    }

                    if (parts.Count > 0 || xmlParts.Count > 0)
                    {
                        var table = await svc.ReadPartitionTableAsync(port, rwmode, ct);
                        if (table == null || table.Count == 0)
                            throw new InvalidOperationException("无法读取设备 GPT，已拒绝按调用方提供的 LBA 盲刷");
                        if (parts.Count > 0) ValidatePartitionsAgainstDevice(parts, table);
                        if (xmlParts.Count > 0) ValidatePartitionsAgainstDevice(xmlParts, table);

                        var capacities = table.ToDictionary(p => p.Name, p => p.SizeBytes, StringComparer.OrdinalIgnoreCase);
                        var packageImages = new List<(string Name, ulong ImageSize)>();
                        foreach (var part in parts)
                        {
                            ulong imageSize = 0;
                            if (files.TryGetValue(part.Name, out var romFile) && !string.IsNullOrEmpty(romFile))
                            {
                                var resolvedRom = ResolvePartitionFilePath(romFile, imagesPath);
                                if (resolvedRom != null) imageSize = (ulong)new FileInfo(resolvedRom).Length;
                            }
                            packageImages.Add((part.Name, imageSize));
                        }
                        foreach (var part in xmlParts) packageImages.Add((part.Name, part.SizeBytes));

                        var romPolicy = WholeRomPolicy.Evaluate(packageImages, capacities);
                        if (romPolicy.Blocked)
                            throw new InvalidOperationException(romPolicy.RejectReason ?? "整包策略拒绝刷写");
                        skippedRomPartitions = romPolicy.SkippedPartitions;
                        if (skippedRomPartitions.Count > 0)
                            LogEvent("edl", "warn", $"整包策略跳过受保护分区: {string.Join(", ", skippedRomPartitions)}");
                    }

                    int eligible = 0, flashed = 0, failed = 0;
                    foreach (var part in parts)
                    {
                        ctCheck();
                        if (skippedRomPartitions.Contains(part.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            LogEvent("edl", "warn", $"整包策略跳过受保护分区 {part.Name}");
                            continue;
                        }
                        if (protectLun5 && part.Name.Equals("userdata", StringComparison.OrdinalIgnoreCase))
                        {
                            LogEvent("edl", "warn", $"保护 LUN5 已开启，跳过 {part.Name}");
                            continue;
                        }
                        eligible++;
                        if (!files.TryGetValue(part.Name, out var file) || string.IsNullOrEmpty(file))
                        {
                            failed++;
                            LogEvent("edl", "error", $"分区 {part.Name} 缺少镜像文件，无法刷写");
                            continue;
                        }
                        var resolved = ResolvePartitionFilePath(file, imagesPath);
                        if (resolved == null)
                        {
                            failed++;
                            LogEvent("edl", "error", $"分区 {part.Name} 的镜像文件不存在：{file}");
                            continue;
                        }
                        LogEvent("edl", "info", $"刷写分区 {part.Name} <- {Path.GetFileName(resolved)}");
                        var ok = await svc.FlashPartitionNormalAsync(port, rwmode, part, resolved, ct);
                        if (ok) flashed++; else failed++;
                    }
                    if (eligible == 0)
                        throw new InvalidOperationException("所有选定分区都被保护规则跳过，未执行刷写");
                    if (flashed == 0 || failed > 0)
                        throw new InvalidOperationException($"整包刷写未全部成功：成功 {flashed}，失败 {failed}");

                    if (applyPatch)
                    {
                        LogEvent("edl", "info", $"应用 Patch XML（{xmls.Count} 个，镜像目录 {imagesPath}）");
                        var patchResult = await svc.WritePatchXmlsAsync(port, xmls, imagesPath, rwmode, ct);
                        if (patchResult.Failed > 0 || patchResult.Missing > 0)
                            throw new InvalidOperationException(
                                $"Patch XML 应用失败：失败 {patchResult.Failed} 个，成功 {patchResult.Success} 个，缺失 {patchResult.Missing} 个（共 {patchResult.Total} 个）");
                    }
                    if (packageHasGpt)
                    {
                        var gptLuns = packageGptPrograms.Select(p => p.Lun).Distinct().OrderBy(l => l).ToList();
                        await svc.VerifyDeviceGptPairAsync(port, gptLuns, rwmode, ct);
                        LogEvent("edl", "info", "设备主备 GPT 结构复核通过");
                    }
                    if (autoReboot)
                    {
                        LogEvent("edl", "info", "刷后自动重启设备");
                        if (!await svc.ResetDeviceAsync(port, ct))
                            throw new InvalidOperationException("设备复位命令失败，无法确认设备已重启");
                        _edlSession.Clear();
                    }
                    LogEvent("edl", "success", "所有操作完成");
                    PushEventSafe("edl.done", new { ok = true, operationId, skipped = skippedRomPartitions.ToArray(), operation = edlTail.Operation, epoch = edlTail.Epoch });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("edl", "warn", "操作已取消");
                    PushEventSafe("edl.done", new { ok = false, error = "操作已取消", operationId, operation = edlTail.Operation, epoch = edlTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("edl", "error", "刷入失败:" + ex);
                    PushEventSafe("edl.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = edlTail.Operation, epoch = edlTail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _edlCts, cts);
                }
            }, ct);
            return new { ok = true, operationId, epoch = edlTail.Epoch };
        }

        private object EdlStop()
        {
            try { _edlCts?.Cancel(); } catch { }
            try { _firehoseCts?.Cancel(); } catch { }
            _edlSession.Clear();
            // Scope the kill to EDL-owned children; another channel may be flashing
            // or transferring at the same time.
            ProcessRunner.KillAllOwned("edl");
            return new { ok = true };
        }

        // ════════════════════════ Downgrade assistant ════════════════════════

        private object DowngradeRun(JsonElement args)
        {
            var tool = new DowngradeTool(msg => LogEvent("downgrade", "info", msg));
            tool.OnDownloadProgress = (pct, speed, text) =>
                PushEventSafe("downgrade.progress", new { pct, speed, text });
            tool.OnPackagesFound = list =>
                PushEventSafe("downgrade.packages", new
                {
                    packages = list.Select(p => new
                    {
                        index = p.Index,
                        colorosVersion = p.ColorOSVersion,
                        androidVersionDisplay = p.AndroidVersionDisplay,
                        otaVersion = p.OtaVersion,
                        sizeGb = p.SizeGB,
                        downloadUrl = p.DownloadUrl
                    }).ToArray()
                });
            var options = new DowngradeTool.DowngradeOptions
            {
                Port = Int(args, "port", 8500),
                PkgIndex = Int(args, "pkgIndex", 0),
                DownloadDir = Str(args, "downloadDir"),
                QueryOnly = Bool(args, "queryOnly"),
                PushOnlyFile = Str(args, "pushOnlyFile"),
                ApkPath = Str(args, "apkPath"),
                InstallApkBeforeQuery = Bool(args, "installApkBeforeQuery")
            };
            if (options.QueryOnly && options.InstallApkBeforeQuery)
                throw new InvalidOperationException("仅查询模式不允许安装 APK：安装会修改设备状态，已拒绝");
            if (!string.IsNullOrWhiteSpace(options.DownloadDir))
                options.DownloadDir = SafePath.ValidateUserOutputDirectory(options.DownloadDir, "downloadDir");
            if (!options.QueryOnly)
            {
                if (!string.IsNullOrWhiteSpace(options.PushOnlyFile))
                {
                    if (!File.Exists(options.PushOnlyFile))
                        throw new InvalidOperationException($"指定的本地降级包不存在：{options.PushOnlyFile}");
                    options.PushOnlyFile = BridgePathPolicy.EnsureRegularFile(
                        SafePath.ValidateUserOutputFile(options.PushOnlyFile, "pushOnlyFile"), "pushOnlyFile");
                }
                if (!string.IsNullOrWhiteSpace(options.ApkPath))
                {
                    if (!File.Exists(options.ApkPath))
                        throw new InvalidOperationException($"指定的 APK 不存在：{options.ApkPath}");
                    options.ApkPath = BridgePathPolicy.EnsureRegularFile(
                        SafePath.ValidateUserOutputFile(options.ApkPath, "apkPath"), "apkPath");
                }
            }
            // Safety gate: confirmation is required only when the downgrade flash actually runs (queryOnly inspection does not touch the device)
            if (!options.QueryOnly) RequireConfirm(args, "DOWNGRADE");
            var cts = RegisterLongTaskCts(ref _downgradeCts);
            var ct = cts.Token;
            var downgradeTail = DoneEventContract.Tail(DoneEventContract.OperationDowngrade);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    var ok = await tool.RunAsync(options, ct);
                    PushEventSafe("downgrade.done", ok
                        ? new { ok = true, operation = downgradeTail.Operation, epoch = downgradeTail.Epoch }
                        : new { ok = false, error = "降级流程未完成，请查看日志中的失败原因", operation = downgradeTail.Operation, epoch = downgradeTail.Epoch });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("downgrade", "warn", "降级流程已取消");
                    PushEventSafe("downgrade.done", new { ok = false, error = "已取消", operation = downgradeTail.Operation, epoch = downgradeTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("downgrade", "error", "降级流程异常:" + ex);
                    PushEventSafe("downgrade.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operation = downgradeTail.Operation, epoch = downgradeTail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _downgradeCts, cts);
                }
            }, ct);
            return new { ok = true };
        }

        private object DowngradeCancel()
        {
            CancellationTokenSource? cts;
            lock (_longTaskCtsGate) cts = _downgradeCts;

            var outcome = LongTaskCancelHelper.Cancel(cts);
            var cancelled = outcome.Cancelled;
            LogEvent("downgrade", "warn", cancelled ? "已发送降级任务取消信号" : "没有正在执行的降级任务");
            return new
            {
                ok = outcome.Ok,
                cancelled,
                message = cancelled ? "已发送取消信号" : "没有正在执行的降级任务"
            };
        }

        /// <summary>
        /// Read-only pre-download metadata inspection for a cloud downgrade package: opens the
        /// remote URL (Meizu entry links resolve through the Referer header chain), reads the
        /// OTA metadata text and fills the display name from the device-code table when the
        /// package omits the model. Failures return ok=false with a sanitized reason instead of
        /// throwing, so the caller can keep downloading without blocking.
        /// </summary>
        private async Task<object> DowngradePackageMetadataImpl(JsonElement args)
        {
            var url = Str(args, "url");
            if (string.IsNullOrWhiteSpace(url))
                return new { ok = false, error = "缺少 url" };

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                var (sourceUrl, headers, needsResolve) = MeizuPayloadSource.PrepareRemoteSource(url);
                if (needsResolve)
                {
                    var resolved = await MeizuPayloadSource.ResolveEntryAsync(sourceUrl, headers, cts.Token);
                    if (!string.IsNullOrWhiteSpace(resolved))
                        sourceUrl = MeizuPayloadSource.NormalizeUrlForRequest(resolved);
                }

                await using IRandomAccessReader source =
                    await PayloadProcessing.OpenSourceAsync(sourceUrl, cts.Token, headers);
                var text = await PayloadProcessing.ReadAndroidMetadataTextAsync(source, cts.Token);
                var meta = FillModelFromDeviceCode(ParseAndroidMetadataText(text));

                return new
                {
                    ok = true,
                    resolvedUrl = sourceUrl,
                    metadata = new
                    {
                        model = meta.Model,
                        productName = meta.ProductName,
                        androidVersion = meta.AndroidVersion,
                        versionName = meta.VersionName,
                        securityPatch = meta.SecurityPatch
                    }
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, error = BridgeErrorText.Sanitize(ex.Message) };
            }
        }
    }
}
