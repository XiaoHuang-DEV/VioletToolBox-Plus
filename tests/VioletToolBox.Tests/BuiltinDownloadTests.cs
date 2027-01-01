using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SmartTool;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class BuiltinDownloadTests
{
    private const string Loopback = "127.0.0.1";

    [Fact]
    public async Task NormalDownloadWritesExactBytesAndProgressMonotonicTo100()
    {
        byte[] content = MakeContent(200_000);
        using var server = new LoopbackServer(req => new TestHttpResponse(200, content));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        var progress = new List<BuiltinDownloadProgress>();

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16,
            progressCallback: p => progress.Add(p),
            expectedSize: content.Length);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(content, File.ReadAllBytes(output));
        Assert.NotEmpty(progress);

        double previous = 0;
        foreach (BuiltinDownloadProgress snapshot in progress)
        {
            Assert.InRange(snapshot.Percentage, 0, 100);
            Assert.True(snapshot.Percentage >= previous);
            previous = snapshot.Percentage;
            Assert.Equal(1, snapshot.ConnectionCount);
            Assert.True(snapshot.SpeedMegabytesPerSecond >= 0);
            Assert.NotEmpty(snapshot.SpeedText);
            Assert.Matches(SpeedTextPattern, snapshot.SpeedText);
            Assert.Equal(content.Length, snapshot.TotalBytes);
        }
        Assert.Equal(100, progress[^1].Percentage);
        Assert.Equal(content.Length, progress[^1].BytesDownloaded);
        Assert.False(File.Exists(output + ".partial"));
    }

    [Fact]
    public async Task ResumePartialExistsServerReturns206RangeStartMatches()
    {
        byte[] content = MakeContent(12_000);
        const int resumeOffset = 512;
        using var server = new LoopbackServer(req =>
        {
            byte[] slice = req.Range is not null
                ? content[resumeOffset..]
                : content;
            string contentRange = "bytes " + resumeOffset + "-" + (content.Length - 1) + "/" + content.Length;
            return new TestHttpResponse(req.Range is not null ? 206 : 200, slice, contentRange);
        });

        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        string partial = output + ".partial";
        await File.WriteAllBytesAsync(partial, content[..resumeOffset]);

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, expectedSize: content.Length);

        Assert.True(result.Succeeded);
        Assert.Equal(content, File.ReadAllBytes(output));
        Assert.Equal("bytes=512-", server.Requests[0].Range);
        Assert.False(File.Exists(partial));
    }

    [Fact]
    public async Task Resume206UsesContentRangeFullTotalForPercentage()
    {
        const int totalSize = 4096;
        const int resumeOffset = 2048;
        byte[] content = MakeContent(totalSize);
        byte[] slice = content[resumeOffset..];
        using var server = new LoopbackServer(req => new TestHttpResponse(
            206,
            slice,
            "bytes " + resumeOffset + "-" + (totalSize - 1) + "/" + totalSize));

        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        string partial = output + ".partial";
        await File.WriteAllBytesAsync(partial, content[..resumeOffset]);
        var progress = new List<BuiltinDownloadProgress>();

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16,
            progressCallback: p => progress.Add(p),
            expectedSize: totalSize);

        Assert.True(result.Succeeded);
        Assert.Equal(content, File.ReadAllBytes(output));
        Assert.NotEmpty(progress);
        foreach (BuiltinDownloadProgress snapshot in progress)
        {
            Assert.Equal(totalSize, snapshot.TotalBytes);
            Assert.InRange(snapshot.Percentage, 0, 100);
            double expectedPercentage = snapshot.BytesDownloaded * 100.0 / totalSize;
            Assert.True(
                Math.Abs(snapshot.Percentage - expectedPercentage) <= 1.5,
                $"percentage {snapshot.Percentage} inconsistent with {snapshot.BytesDownloaded}/{totalSize}");
        }
        Assert.Equal(100, progress[^1].Percentage);
        Assert.Equal(totalSize, progress[^1].BytesDownloaded);
        Assert.False(File.Exists(partial));
    }

    [Fact]
    public async Task ResumeServerIgnoresRangeReturns200TruncatesAndRedownloadsCorrectly()
    {
        byte[] content = MakeContent(9_000);
        using var server = new LoopbackServer(req => new TestHttpResponse(200, content));

        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        string partial = output + ".partial";
        await File.WriteAllBytesAsync(partial, new byte[512]);

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, expectedSize: content.Length);

        Assert.True(result.Succeeded);
        Assert.Equal(content, File.ReadAllBytes(output));
    }

    [Fact]
    public async Task CallerCancellationThrowsOperationCanceledException()
    {
        var hold = new TaskCompletionSource();
        using var server = new LoopbackServer(
            req => new TestHttpResponse(200, MakeContent(4_000)),
            beforeRespond: async _ => await hold.Task);
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        using var cts = new CancellationTokenSource();

        Task<BuiltinDownloadResult> download = BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, cancellationToken: cts.Token);
        await WaitActiveAsync(1);

        cts.Cancel();
        hold.SetResult();

        await Assert.ThrowsAsync<OperationCanceledException>(() => download);
    }

    [Fact]
    public async Task HandlePauseKeepsPartialCanResumeLater()
    {
        byte[] content = MakeContent(8_000);
        var hold = new TaskCompletionSource();
        using var server = new LoopbackServer(
            req =>
            {
                byte[] slice = req.Range is not null ? content[512..] : content;
                string contentRange = "bytes 512-" + (content.Length - 1) + "/" + content.Length;
                return new TestHttpResponse(req.Range is not null ? 206 : 200, slice, contentRange);
            },
            beforeRespond: async _ => await hold.Task);

        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        string partial = output + ".partial";
        await File.WriteAllBytesAsync(partial, content[..512]);

        BuiltinDownloadHandle handle = BuiltinDownloadService.Start(
            server.Url("/payload.bin"), output, 16);
        await WaitActiveAsync(1);

        handle.Pause();
        BuiltinDownloadResult paused = await handle.Completion;

        Assert.False(paused.Succeeded);
        Assert.Contains("暂停", paused.ErrorMessage);
        Assert.True(File.Exists(partial));
        Assert.False(File.Exists(output));

        hold.SetResult();
        BuiltinDownloadResult resumed = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, expectedSize: content.Length);

        Assert.True(resumed.Succeeded);
        Assert.Equal(content, File.ReadAllBytes(output));
    }

    [Fact]
    public async Task HandleCancelDeletesPartialDoesNotLeaveOutput()
    {
        using var server = new LoopbackServer(
            req => new TestHttpResponse(200, MakeContent(4_000)),
            beforeRespond: async _ => await Task.Delay(50));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        string partial = output + ".partial";
        await File.WriteAllBytesAsync(partial, new byte[256]);

        BuiltinDownloadHandle handle = BuiltinDownloadService.Start(
            server.Url("/payload.bin"), output, 16);
        await WaitActiveAsync(1);

        handle.Cancel();
        BuiltinDownloadResult result = await handle.Completion;

        Assert.False(result.Succeeded);
        Assert.Contains("取消", result.ErrorMessage);
        Assert.False(File.Exists(partial));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task NotFoundReturnsChineseErrorDoesNotProduceOutput()
    {
        using var server = new LoopbackServer(
            req => new TestHttpResponse(404, Encoding.UTF8.GetBytes("not found")));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/missing.bin"), output, 16);

        Assert.False(result.Succeeded);
        Assert.Contains("404", result.ErrorMessage);
        Assert.False(File.Exists(output));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ServerErrorRetriesUpToConfiguredAttemptsThenFails()
    {
        BuiltinDownloadService.MaxRetries = 2;
        BuiltinDownloadService.RetryDelay = TimeSpan.FromMilliseconds(1);
        try
        {
            using var server = new LoopbackServer(
                req => new TestHttpResponse(500, Encoding.UTF8.GetBytes("boom")));
            string dir = NewTempDir();
            string output = Path.Combine(dir, "payload.bin");

            BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
                server.Url("/payload.bin"), output, 16);

            Assert.False(result.Succeeded);
            Assert.Contains("500", result.ErrorMessage);
            Assert.False(File.Exists(output));
            Assert.Equal(3, server.Requests.Length);
        }
        finally
        {
            BuiltinDownloadService.MaxRetries = 5;
            BuiltinDownloadService.RetryDelay = TimeSpan.FromSeconds(2);
        }
    }

    [Fact]
    public async Task ExpectedSizeMismatchFailsDoesNotProduceOutput()
    {
        byte[] body = MakeContent(100);
        using var server = new LoopbackServer(req => new TestHttpResponse(200, body));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, expectedSize: 999);

        Assert.False(result.Succeeded);
        Assert.Contains("大小不一致", result.ErrorMessage);
        Assert.False(File.Exists(output));
        Assert.True(File.Exists(output + ".partial"));
    }

    [Fact]
    public async Task ContentLengthExceedsMaxBytesFailsBeforeWriting()
    {
        byte[] body = MakeContent(4_000);
        using var server = new LoopbackServer(req => new TestHttpResponse(200, body));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, maxBytes: 1_000);

        Assert.False(result.Succeeded);
        Assert.Contains("大小上限", result.ErrorMessage);
        Assert.False(File.Exists(output));
        Assert.False(File.Exists(output + ".partial"));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ExistingPartialExceedsMaxBytesFailsBeforeRequest()
    {
        using var server = new LoopbackServer(req => new TestHttpResponse(200, MakeContent(100)));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        await File.WriteAllBytesAsync(output + ".partial", MakeContent(2_000));

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, maxBytes: 1_000);

        Assert.False(result.Succeeded);
        Assert.Contains("大小上限", result.ErrorMessage);
        Assert.False(File.Exists(output));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task CustomHeadersAndUserAgentReachServer()
    {
        using var server = new LoopbackServer(req => new TestHttpResponse(200, MakeContent(500)));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");
        string[] headers =
        {
            "User-Agent: BuiltinTest/1.0",
            "X-Custom-Value: halo"
        };

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/payload.bin"), output, 16, headers: headers);

        Assert.True(result.Succeeded);
        Assert.Equal("BuiltinTest/1.0", server.Requests[0].Headers["User-Agent"]);
        Assert.Equal("halo", server.Requests[0].Headers["X-Custom-Value"]);
    }

    [Fact]
    public async Task SameOriginRedirectIsFollowed()
    {
        using var server = new LoopbackServer(req => req.Path == "/start"
            ? new TestHttpResponse(302, Array.Empty<byte>(),
                ExtraHeaders: new Dictionary<string, string> { ["Location"] = "/file" })
            : new TestHttpResponse(200, MakeContent(3_000)));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/start"), output, 16);

        Assert.True(result.Succeeded);
        Assert.Equal(2, server.Requests.Length);
    }

    [Fact]
    public async Task CrossOriginRedirectIsRejected()
    {
        using var server = new LoopbackServer(req => new TestHttpResponse(302, Array.Empty<byte>(),
            ExtraHeaders: new Dictionary<string, string> { ["Location"] = "http://127.0.0.1:9/next" }));
        string dir = NewTempDir();
        string output = Path.Combine(dir, "payload.bin");

        BuiltinDownloadResult result = await BuiltinDownloadService.DownloadAsync(
            server.Url("/start"), output, 16);

        Assert.False(result.Succeeded);
        Assert.Contains("拒绝", result.ErrorMessage);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task PauseAllPausesEveryActiveTask()
    {
        var hold = new TaskCompletionSource();
        using var server = new LoopbackServer(
            req => new TestHttpResponse(200, MakeContent(4_000)),
            beforeRespond: async _ => await hold.Task);
        string dir = NewTempDir();
        string outputA = Path.Combine(dir, "a.bin");
        string outputB = Path.Combine(dir, "b.bin");
        await File.WriteAllBytesAsync(outputA + ".partial", new byte[128]);
        await File.WriteAllBytesAsync(outputB + ".partial", new byte[128]);

        BuiltinDownloadHandle handleA = BuiltinDownloadService.Start(
            server.Url("/a.bin"), outputA, 16);
        BuiltinDownloadHandle handleB = BuiltinDownloadService.Start(
            server.Url("/b.bin"), outputB, 16);
        await WaitActiveAsync(2);

        await BuiltinDownloadService.PauseAllAsync();

        BuiltinDownloadResult resultA = await handleA.Completion;
        BuiltinDownloadResult resultB = await handleB.Completion;

        Assert.Equal(0, BuiltinDownloadService.ActiveCount);
        Assert.False(resultA.Succeeded);
        Assert.False(resultB.Succeeded);
        Assert.True(File.Exists(outputA + ".partial"));
        Assert.True(File.Exists(outputB + ".partial"));
        hold.SetResult();
    }

    [Fact]
    public async Task TwoConcurrentTasksBothSucceed()
    {
        byte[] contentA = MakeContent(15_000);
        byte[] contentB = MakeContent(17_000);
        using var server = new LoopbackServer(req => req.Path == "/a.bin"
            ? new TestHttpResponse(200, contentA)
            : new TestHttpResponse(200, contentB));
        string dir = NewTempDir();
        string outputA = Path.Combine(dir, "a.bin");
        string outputB = Path.Combine(dir, "b.bin");

        Task<BuiltinDownloadResult> taskA = BuiltinDownloadService.DownloadAsync(
            server.Url("/a.bin"), outputA, 16);
        Task<BuiltinDownloadResult> taskB = BuiltinDownloadService.DownloadAsync(
            server.Url("/b.bin"), outputB, 16);
        await Task.WhenAll(taskA, taskB);

        BuiltinDownloadResult resultA = await taskA;
        BuiltinDownloadResult resultB = await taskB;

        Assert.True(resultA.Succeeded);
        Assert.True(resultB.Succeeded);
        Assert.Equal(contentA, File.ReadAllBytes(outputA));
        Assert.Equal(contentB, File.ReadAllBytes(outputB));
    }

    private static readonly Regex SpeedTextPattern = new(@"^\d+(\.\d+)?(B|KB|MB|GB)$");

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "builtin_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task WaitActiveAsync(int count, int timeoutMs = 5000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (BuiltinDownloadService.ActiveCount < count)
        {
            if (stopwatch.ElapsedMilliseconds > timeoutMs)
            {
                break;
            }
            await Task.Delay(20);
        }
    }

    private static byte[] MakeContent(int length)
    {
        var random = new Random(42);
        var bytes = new byte[length];
        random.NextBytes(bytes);
        return bytes;
    }

    private sealed record TestHttpRequest(
        string Method,
        string Path,
        Dictionary<string, string> Headers,
        string? Range);

    private sealed record TestHttpResponse(
        int StatusCode,
        byte[] Body,
        string? ContentRange = null,
        Dictionary<string, string>? ExtraHeaders = null);

    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<TestHttpRequest, TestHttpResponse> _handler;
        private readonly Func<TestHttpRequest, Task>? _beforeRespond;
        private readonly ConcurrentQueue<TestHttpRequest> _requests = new();

        public LoopbackServer(
            Func<TestHttpRequest, TestHttpResponse> handler,
            Func<TestHttpRequest, Task>? beforeRespond = null)
        {
            _handler = handler;
            _beforeRespond = beforeRespond;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync(_cts.Token);
        }

        public int Port { get; }

        public TestHttpRequest[] Requests => _requests.ToArray();

        public string Url(string path) => "http://" + Loopback + ":" + Port + path;

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch
                {
                    return;
                }
                _ = HandleOneAsync(client, ct);
            }
        }

        private async Task HandleOneAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                TestHttpRequest request;
                try
                {
                    request = await ReadRequestAsync(stream, ct);
                }
                catch
                {
                    return;
                }
                _requests.Enqueue(request);

                TestHttpResponse response;
                try
                {
                    response = _handler(request);
                }
                catch (Exception ex)
                {
                    response = new TestHttpResponse(
                        500, Encoding.UTF8.GetBytes(ex.Message));
                }

                if (_beforeRespond is not null)
                {
                    await _beforeRespond(request);
                }
                await WriteResponseAsync(stream, response, ct);
            }
        }

        private static async Task<TestHttpRequest> ReadRequestAsync(
            NetworkStream stream,
            CancellationToken ct)
        {
            var headerBytes = new List<byte>();
            var buffer = new byte[256];
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)
                    .AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(10), ct);
                if (read == 0)
                {
                    break;
                }
                headerBytes.AddRange(buffer.AsSpan(0, read).ToArray());
                string text = Encoding.ASCII.GetString(headerBytes.ToArray());
                if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    break;
                }
            }

            string headerBlock = Encoding.ASCII.GetString(headerBytes.ToArray())
                .Split("\r\n\r\n", StringSplitOptions.RemoveEmptyEntries)[0];
            string[] lines = headerBlock.Split("\r\n");
            string[] first = lines[0].Split(' ');
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? range = null;
            foreach (string line in lines.Skip(1))
            {
                int separator = line.IndexOf(':');
                if (separator <= 0) continue;
                string name = line[..separator].Trim();
                string value = line[(separator + 1)..].Trim();
                headers[name] = value;
                if (string.Equals(name, "Range", StringComparison.OrdinalIgnoreCase))
                {
                    range = value;
                }
            }

            return new TestHttpRequest(
                first.Length > 0 ? first[0] : "GET",
                first.Length > 1 ? first[1] : "/",
                headers,
                range);
        }

        private static async Task WriteResponseAsync(
            NetworkStream stream,
            TestHttpResponse response,
            CancellationToken ct)
        {
            var builder = new StringBuilder();
            builder.Append("HTTP/1.1 ");
            builder.Append(response.StatusCode.ToString(CultureInfo.InvariantCulture));
            builder.Append(' ');
            builder.Append(ReasonPhrase(response.StatusCode));
            builder.Append("\r\n");
            builder.Append("Content-Length: ");
            builder.Append(response.Body.Length.ToString(CultureInfo.InvariantCulture));
            builder.Append("\r\n");
            builder.Append("Connection: close\r\n");
            if (!string.IsNullOrEmpty(response.ContentRange))
            {
                builder.Append("Content-Range: ");
                builder.Append(response.ContentRange);
                builder.Append("\r\n");
            }
            if (response.ExtraHeaders is not null)
            {
                foreach (KeyValuePair<string, string> header in response.ExtraHeaders)
                {
                    builder.Append(header.Key);
                    builder.Append(": ");
                    builder.Append(header.Value);
                    builder.Append("\r\n");
                }
            }
            builder.Append("\r\n");

            await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), ct)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (response.Body.Length > 0)
            {
                await stream.WriteAsync(response.Body, ct)
                    .AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
            await stream.FlushAsync(ct);
        }

        private static string ReasonPhrase(int statusCode) => statusCode switch
        {
            200 => "OK",
            206 => "Partial Content",
            302 => "Found",
            404 => "Not Found",
            500 => "Internal Server Error",
            _ => "Status"
        };

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
