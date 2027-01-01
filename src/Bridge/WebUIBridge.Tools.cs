using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core.Platform;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Tool availability status bridge: exposes per-tool resolution, source and
    /// structured missing reason to the WebUI and the MCP catalog without leaking
    /// raw file or exception details. Also owns the runtime download entry that
    /// feeds the provisioner from the page and from MCP.
    /// </summary>
    public sealed partial class WebUIBridge
    {
        private static readonly ToolchainProvisioner ToolchainInstaller = new();

        private CancellationTokenSource? _toolInstallCts;

        /// <summary>
        /// Returns the full tool status snapshot. Each entry carries the resolved
        /// path when present, the source bucket, the Chinese missing reason and the
        /// repair hint; the top-level platform lets the shell hide Windows-only
        /// entry points. Property order is part of the wire contract.
        /// </summary>
        private object GetToolStatuses()
        {
            var tools = ToolStatusCatalog.Build(resolver: ResolveCached)
                .Select(s => new
                {
                    name = s.Name,
                    available = s.Available,
                    resolvedPath = s.ResolvedPath,
                    source = s.Source,
                    missingReason = s.MissingReason,
                    hint = s.Hint,
                    provisionable = s.Provisionable,
                })
                .ToArray();
            var platform = PlatformInfo.IsWindows ? "windows" : PlatformInfo.IsMacOS ? "macos" : "linux";

            return new { tools, platform };
        }

        /// <summary>
        /// Downloads one runtime tool and waits until the artifact is published. The
        /// candidate is re-resolved at call time so the policy rejects unknown names,
        /// Windows, already-present tools and entries without a macOS binary before any
        /// network access. Progress is pushed as <c>toolInstall.progress</c>; a
        /// <c>tool.installCancel</c> request aborts the download and removes its work
        /// directory.
        /// </summary>
        private async Task<object> ToolInstallAsync(JsonElement args)
        {
            var name = Str(args, "name").Trim();
            var decision = ToolInstallPolicy.Evaluate(name, ToolResolver.Resolve(name));
            if (!decision.Allowed)
            {
                throw new InvalidOperationException(decision.Message);
            }

            var artifact = ToolchainCatalog.FindByLogicalName(name)
                ?? throw new InvalidOperationException($"未登记的工具名 {name}");
            var operationId = NextLongOperationId();
            var cts = RegisterLongTaskCts(ref _toolInstallCts, rejectIfActive: true);
            try
            {
                var progress = new DelegateProgress<ToolchainProgress>(
                    CreateToolInstallProgressReporter(operationId, name));
                var result = await ToolchainInstaller
                    .EnsureAsync(artifact, progress, cts.Token)
                    .ConfigureAwait(false);

                // The bridge caches the adb executable at construction; adopt the freshly
                // downloaded path so device commands work without restarting the shell. Drop the
                // whole resolution cache so fastboot/scrcpy shipped in the same artifact re-resolve.
                InvalidateToolResolutionCache();
                if (result.ResolvedPaths.TryGetValue(ToolNames.Adb, out var adbPath) &&
                    !string.IsNullOrWhiteSpace(adbPath))
                {
                    _adbExe = adbPath;
                }

                return new
                {
                    ok = true,
                    name,
                    operationId,
                    fromCache = result.FromCache,
                    installDirectory = result.InstallDirectory,
                    resolvedPaths = result.ResolvedPaths,
                };
            }
            catch (ToolchainProvisionException ex)
            {
                throw new InvalidOperationException(BridgeErrorText.Sanitize(ex.Message), ex);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("已取消下载");
            }
            finally
            {
                ReleaseLongTaskCts(ref _toolInstallCts, cts);
            }
        }

        /// <summary>Requests cancellation of the running tool download; safe when idle.</summary>
        private object ToolInstallCancel()
        {
            CancellationTokenSource? cts;
            lock (_longTaskCtsGate)
            {
                cts = _toolInstallCts;
            }

            var outcome = LongTaskCancelHelper.Cancel(cts);
            return new { ok = outcome.Ok, cancelled = outcome.Cancelled };
        }

        /// <summary>
        /// Builds the throttled progress sink for one download: whole-percent steps while
        /// the total size is known, one-megabyte steps when it is not, so an 80 KB chunk
        /// loop cannot flood the event buffer.
        /// </summary>
        private Action<ToolchainProgress> CreateToolInstallProgressReporter(long operationId, string name)
        {
            var lastPercent = -1;
            long lastUnboundedBytes = -1;

            return p =>
            {
                var percent = p.Fraction is double fraction
                    ? (int)Math.Clamp(fraction * 100, 0, 100)
                    : (int?)null;

                if (percent is int value)
                {
                    if (value < 100 && value - lastPercent < 1)
                    {
                        return;
                    }

                    lastPercent = value;
                }
                else
                {
                    if (lastUnboundedBytes >= 0 && p.DownloadedBytes - lastUnboundedBytes < 1024 * 1024)
                    {
                        return;
                    }

                    lastUnboundedBytes = p.DownloadedBytes;
                }

                PushEventSafe("toolInstall.progress", new
                {
                    operationId,
                    name,
                    stage = p.Stage,
                    downloadedBytes = p.DownloadedBytes,
                    totalBytes = p.TotalBytes,
                    percent,
                });
            };
        }

        /// <summary>Adapter that turns a callback into <see cref="IProgress{T}"/> without a sync context hop.</summary>
        private sealed class DelegateProgress<T> : IProgress<T>
        {
            private readonly Action<T> _report;

            public DelegateProgress(Action<T> report) => _report = report;

            public void Report(T value) => _report(value);
        }
    }
}
