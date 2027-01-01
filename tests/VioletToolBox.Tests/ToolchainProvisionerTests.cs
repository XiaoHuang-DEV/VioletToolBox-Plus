using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core.Platform;
using Xunit;

namespace VioletToolBox.Tests
{
    /// <summary>
    /// Offline coverage for the runtime toolchain provisioner: cache hits skip the
    /// network, digest mismatches and aborted fetches leave no partial artifacts,
    /// redirect chains stay fail-closed, and network failures surface a readable
    /// Chinese message instead of the raw exception.
    /// </summary>
    public sealed class ToolchainProvisionerTests : IDisposable
    {
        private static readonly string[] SingleLogicalName = { "adb" };

        private readonly string _root = Path.Combine(Path.GetTempPath(), "vtb-toolchain-" + Guid.NewGuid().ToString("N"));

        public ToolchainProvisionerTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { }
        }

        private static readonly Uri DefaultDownloadUri = new("https://dl.example.com/tool.bin");

        private static ToolchainArtifact MakeArtifact(
            string id,
            string? sha256 = null,
 Uri? downloadUri = null,
            ToolchainArchiveFormat format = ToolchainArchiveFormat.Raw,
            bool hasSource = true)
        {
            var source = hasSource
                ? new ToolchainArtifactSource(downloadUri ?? DefaultDownloadUri, sha256, "test digest source")
                : null;
            return new(
                id,
                "测试工具",
                source,
                source,
                format,
                SingleLogicalName,
                new Dictionary<string, string> { ["adb"] = "adb" },
                "MIT",
                "test license note",
                null);
        }

        private sealed class FakeRequester : IToolchainRequester
        {
            public int Calls { get; private set; }
            public Func<Uri, CancellationToken, ToolchainResponse>? Handler { get; set; }

            public Task<ToolchainResponse> GetAsync(Uri uri, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(Handler!(uri, cancellationToken));
            }
        }

        private sealed class FakeExtractor : IToolchainArchiveExtractor
        {
            public bool Throws { get; set; }

            public void Extract(string archivePath, string destinationRoot, ToolchainArchiveFormat format)
            {
                if (Throws)
                {
                    throw new InvalidOperationException("simulated extraction failure");
                }

                Directory.CreateDirectory(destinationRoot);
                File.WriteAllText(Path.Combine(destinationRoot, "adb"), "stub");
            }
        }

        private static ToolchainResponse OkBody(byte[] body) =>
            new(HttpStatusCode.OK, null, new MemoryStream(body));

        [Fact]
        public async Task CacheHitDoesNotCallRequester()
        {
            var requester = new FakeRequester();
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var installDir = Path.Combine(_root, "test-tool");
            Directory.CreateDirectory(installDir);
            File.WriteAllText(Path.Combine(installDir, "adb"), "cached");

            var result = await provisioner.EnsureAsync(MakeArtifact("test-tool"), null, CancellationToken.None);

            Assert.True(result.FromCache);
            Assert.Equal(0, requester.Calls);
            Assert.Equal(Path.GetFullPath(Path.Combine(installDir, "adb")), result.ResolvedPaths["adb"]);
        }

        [Fact]
        public async Task DigestMismatchLeavesNoPartialArtifact()
        {
            var requester = new FakeRequester { Handler = (_, _) => OkBody(System.Text.Encoding.UTF8.GetBytes("hello")) };
            var extractor = new FakeExtractor();
            var provisioner = new ToolchainProvisioner(_root, requester, extractor);

            var artifact = MakeArtifact("bad-digest", sha256: "0000000000000000000000000000000000000000000000000000000000000000");

            var ex = await Assert.ThrowsAsync<ToolchainProvisionException>(() => provisioner.EnsureAsync(artifact, null, CancellationToken.None));

            Assert.Contains("校验和不匹配", ex.Message);
            Assert.False(Directory.Exists(Path.Combine(_root, "bad-digest")));
            Assert.False(Directory.Exists(Path.Combine(_root, "bad-digest.work")));
            Assert.False(extractor.Throws);
        }

        [Fact]
        public async Task CrossHostRedirectIsRejected()
        {
            var requester = new FakeRequester
            {
                Handler = (_, _) => new ToolchainResponse(
                    HttpStatusCode.Found,
                    new Uri("https://other.example.com/next.bin"),
                    null),
            };
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var ex = await Assert.ThrowsAsync<ToolchainProvisionException>(
                () => provisioner.EnsureAsync(MakeArtifact("redirected"), null, CancellationToken.None));

            Assert.Contains("更换来源", ex.Message);
            Assert.Equal(1, requester.Calls);
            Assert.False(Directory.Exists(Path.Combine(_root, "redirected.work")));
        }

        [Fact]
        public async Task HttpSchemeRedirectIsRejected()
        {
            var requester = new FakeRequester
            {
                Handler = (_, _) => new ToolchainResponse(
                    HttpStatusCode.Found,
                    new Uri("http://dl.example.com/next.bin"),
                    null),
            };
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var ex = await Assert.ThrowsAsync<ToolchainProvisionException>(
                () => provisioner.EnsureAsync(MakeArtifact("http-redirect"), null, CancellationToken.None));

            Assert.Contains("HTTPS", ex.Message);
        }

        [Fact]
        public async Task OfflineFailureReturnsChineseErrorWithoutRawException()
        {
            var requester = new FakeRequester
            {
                Handler = (_, _) => throw new HttpRequestException("connection refused: remote endpoint unreachable"),
            };
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var ex = await Assert.ThrowsAsync<ToolchainProvisionException>(
                () => provisioner.EnsureAsync(MakeArtifact("offline"), null, CancellationToken.None));

            Assert.Contains("网络不可用", ex.Message);
            Assert.Contains("请检查网络连接后重试", ex.Message);
            Assert.DoesNotContain("HttpRequestException", ex.Message);
            Assert.NotNull(ex.InnerException);
            Assert.False(Directory.Exists(Path.Combine(_root, "offline.work")));
        }

        [Fact]
        public async Task ExtractionFailureCleansPartialStage()
        {
            var requester = new FakeRequester { Handler = (_, _) => OkBody(System.Text.Encoding.UTF8.GetBytes("archive")) };
            var extractor = new FakeExtractor { Throws = true };
            var provisioner = new ToolchainProvisioner(_root, requester, extractor);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => provisioner.EnsureAsync(
                    MakeArtifact("broken-extract", format: ToolchainArchiveFormat.Zip), null, CancellationToken.None));

            Assert.False(Directory.Exists(Path.Combine(_root, "broken-extract")));
            Assert.False(Directory.Exists(Path.Combine(_root, "broken-extract.work")));
        }

        [Fact]
        public async Task SuccessfulProvisionPublishesArtifactOnce()
        {
            var requester = new FakeRequester { Handler = (_, _) => OkBody(System.Text.Encoding.UTF8.GetBytes("archive")) };
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var result = await provisioner.EnsureAsync(MakeArtifact("ok-tool"), null, CancellationToken.None);

            Assert.False(result.FromCache);
            Assert.Equal(1, requester.Calls);
            Assert.True(File.Exists(result.ResolvedPaths["adb"]));

            var second = await provisioner.EnsureAsync(MakeArtifact("ok-tool"), null, CancellationToken.None);
            Assert.True(second.FromCache);
            Assert.Equal(1, requester.Calls);
        }

        [Fact]
        public async Task ExecutableBitRestoredOnNonWindows()
        {
            if (PlatformInfo.IsWindows)
            {
                return;
            }

            var requester = new FakeRequester { Handler = (_, _) => OkBody(System.Text.Encoding.UTF8.GetBytes("archive")) };
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var result = await provisioner.EnsureAsync(MakeArtifact("exec-tool"), null, CancellationToken.None);

#pragma warning disable CA1416
            var mode = File.GetUnixFileMode(result.ResolvedPaths["adb"]);
#pragma warning restore CA1416
            Assert.True(mode.HasFlag(UnixFileMode.UserExecute));
        }

        [Fact]
        public async Task ArtifactWithoutSourceRejectsBeforeFetch()
        {
            var requester = new FakeRequester();
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var ex = await Assert.ThrowsAsync<ToolchainProvisionException>(
                () => provisioner.EnsureAsync(MakeArtifact("no-source", hasSource: false), null, CancellationToken.None));

            Assert.Contains("上游未提供", ex.Message);
            Assert.Equal(0, requester.Calls);
            Assert.False(Directory.Exists(Path.Combine(_root, "no-source.work")));
        }

        [Fact]
        public async Task GitHubReleaseRedirectToAssetCdnIsAccepted()
        {
            var requester = new FakeRequester
            {
                Handler = (uri, _) => uri.Host == "github.com"
                    ? new ToolchainResponse(
                        HttpStatusCode.Found,
                        new Uri("https://objects.githubusercontent.com/release.bin?token=abc"),
                        null)
                    : OkBody(System.Text.Encoding.UTF8.GetBytes("archive")),
            };
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            var result = await provisioner.EnsureAsync(
                MakeArtifact("github-bin", downloadUri: new Uri("https://github.com/bmax121/KernelPatch/releases/download/v1/tool.bin")),
                null, CancellationToken.None);

            Assert.False(result.FromCache);
            Assert.Equal(2, requester.Calls);
        }

        [Fact]
        public async Task AlreadyCancelledTokenAbortsBeforeNetworkAndLeavesNoWorkDir()
        {
            var requester = new FakeRequester();
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => provisioner.EnsureAsync(MakeArtifact("cancelled"), null, cts.Token));

            Assert.Equal(0, requester.Calls);
            Assert.False(Directory.Exists(Path.Combine(_root, "cancelled")));
            Assert.False(Directory.Exists(Path.Combine(_root, "cancelled.work")));
        }

        [Fact]
        public async Task CancellationDuringDownloadCleansWorkDirectory()
        {
            using var cts = new CancellationTokenSource();
            var requester = new FakeRequester
            {
                Handler = (_, _) =>
                {
                    cts.Cancel();
                    return OkBody(System.Text.Encoding.UTF8.GetBytes("archive"));
                },
            };
            var provisioner = new ToolchainProvisioner(_root, requester, new FakeExtractor());

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => provisioner.EnsureAsync(MakeArtifact("cancelled-mid"), null, cts.Token));

            Assert.Equal(1, requester.Calls);
            Assert.False(Directory.Exists(Path.Combine(_root, "cancelled-mid")));
            Assert.False(Directory.Exists(Path.Combine(_root, "cancelled-mid.work")));
        }
    }
}
