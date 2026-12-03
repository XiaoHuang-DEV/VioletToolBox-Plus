using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2P offline fixtures for <see cref="HttpRangeReader"/>. Redirect policy and the
/// 206 probe are exercised against a loopback TCP listener on an ephemeral port; the
/// range-read validation path is driven through a custom <see cref="HttpMessageHandler"/>.
/// No external host, real device, wall-clock delay or randomness is involved.
/// </summary>
public sealed class R3P2PHttpRangeReaderTests : IDisposable
{
    private readonly List<LoopbackHttpFixture> _fixtures = new();

    private LoopbackHttpFixture StartServer(params Func<HttpRequestSpec, HttpResponseSpec>[] handlers)
    {
        var fixture = new LoopbackHttpFixture(handlers);
        _fixtures.Add(fixture);
        return fixture;
    }

    [Fact]
    public async Task SameHostRedirect_IsFollowedThenPartialContentServesSize()
    {
        var server = StartServer(
            _ => Redirect("/next"),
            _ => Partial(0, 0, 100, new byte[] { 0x58 }));

        await using var reader = await HttpRangeReader.CreateAsync(
            $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None);

        Assert.Equal(100, await reader.GetSizeAsync(CancellationToken.None));
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task CrossHostRedirect_IsRejected()
    {
        var server = StartServer(_ => Redirect("http://localhost/next"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("更换主机", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CrossPortRedirect_IsRejected()
    {
        var server = StartServer(_ => Redirect("http://127.0.0.1:9090/next"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("更换端口", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpToHttpsSchemeSwitch_IsRejected()
    {
        var server = StartServer(_ => Redirect("https://127.0.0.1/next"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("更换协议", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelativeLocation_ResolvesAgainstCurrentUri_AndFollows()
    {
        var server = StartServer(
            _ => Redirect("/next"),
            _ => Partial(0, 0, 100, new byte[] { 0x58 }));

        await using var reader = await HttpRangeReader.CreateAsync(
            $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None);

        Assert.Equal(100, await reader.GetSizeAsync(CancellationToken.None));
        Assert.Equal("/payload.bin", server.Requests[0].Path);
        Assert.Equal("/next", server.Requests[1].Path);
    }

    [Fact]
    public async Task RedirectChainBeyondFiveHops_IsRejected()
    {
        var handlers = Enumerable.Repeat(
            new Func<HttpRequestSpec, HttpResponseSpec>(_ => Redirect("/next")), 6).ToArray();
        var server = StartServer(handlers);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("超过 5 跳", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedirectWithoutLocationHeader_IsRejected()
    {
        var server = StartServer(_ => new HttpResponseSpec
        {
            Status = 301,
            Reason = "Moved Permanently"
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("Location", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedirectToNonHttpScheme_IsRejected()
    {
        var server = StartServer(_ => Redirect("file:///tmp/payload.bin"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("http/https", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://ota.example.com/payload.bin", "http://ota.example.com:80/next", true)]
    [InlineData("https://ota.example.com/payload.bin", "https://ota.example.com:443/next", true)]
    [InlineData("http://ota.example.com:8080/next", "http://ota.example.com:9090/next", false)]
    [InlineData("http://ota.example.com:8080/next", "http://cdn.example.net:8080/next", false)]
    [InlineData("http://ota.example.com:8080/next", "https://ota.example.com:8080/next", false)]
    public void RedirectOrigin_Comparison_MatchesBridgeRedirectPolicy(string original, string candidate, bool sameOrigin)
    {
        Assert.Equal(sameOrigin, HttpRangeReader.IsRedirectSameOrigin(new Uri(original), new Uri(candidate)));
    }

    [Fact]
    public async Task ProbeReturningPlainHttp_IsRejectedAsRangeUnsupported()
    {
        var server = StartServer(_ => new HttpResponseSpec
        {
            Status = 200,
            Reason = "OK",
            Body = Encoding.ASCII.GetBytes("x")
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("Range", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PartialContentWithoutTotalLength_IsRejected()
    {
        var spec = new HttpResponseSpec
        {
            Status = 206,
            Reason = "Partial Content",
            Body = new byte[] { 0x58 }
        };
        spec.Headers["Content-Range"] = "bytes 0-0/*";
        var server = StartServer(_ => spec);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HttpRangeReader.CreateAsync(
                $"http://127.0.0.1:{server.Port}/payload.bin", null, CancellationToken.None).AsTask());

        Assert.Contains("Content-Length", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HeaderValueWithCrLf_IsRejectedBeforeAnyNetworkCall()
    {
        var headers = new Dictionary<string, string>
        {
            ["X-Auth"] = "token\r\nX-Inject: 1"
        };

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeReader.CreateAsync("http://127.0.0.1/ignored", headers, CancellationToken.None).AsTask());

        Assert.Contains("换行", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyHeaderName_IsRejectedBeforeAnyNetworkCall()
    {
        var headers = new Dictionary<string, string>
        {
            [""] = "value"
        };

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpRangeReader.CreateAsync("http://127.0.0.1/ignored", headers, CancellationToken.None).AsTask());

        Assert.Contains("请求头名称", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RangeRead_ReturnsBodyMatchingContentRange()
    {
        var body = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        await using var reader = CreateReader(
            new StubHttpHandler(_ => PartialMessage(0, 7, 8, body)), size: 8);

        var buffer = new byte[8];
        int read = await reader.ReadAsync(0, buffer, CancellationToken.None);

        Assert.Equal(8, read);
        Assert.Equal(body, buffer.AsSpan(0, 8).ToArray());
    }

    [Fact]
    public async Task RangeRead_MissingContentRange_IsRejected()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(new byte[8])
        });
        await using var reader = CreateReader(handler, size: 8);

        var ex = await Assert.ThrowsAsync<IOException>(() =>
            reader.ReadAsync(0, new byte[8], CancellationToken.None).AsTask());

        Assert.Contains("Content-Range", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RangeRead_ContentRangeMismatchingRequest_IsRejected()
    {
        var handler = new StubHttpHandler(_ => PartialMessage(10, 17, 100, new byte[8]));
        await using var reader = CreateReader(handler, size: 8);

        var ex = await Assert.ThrowsAsync<IOException>(() =>
            reader.ReadAsync(0, new byte[8], CancellationToken.None).AsTask());

        Assert.Contains("Content-Range", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RangeRead_NonPartialContent_IsRejected()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[8])
        });
        await using var reader = CreateReader(handler, size: 8);

        var ex = await Assert.ThrowsAsync<IOException>(() =>
            reader.ReadAsync(0, new byte[8], CancellationToken.None).AsTask());

        Assert.Contains("206", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RangeRead_ShortBody_IsRejectedAsIncomplete()
    {
        var handler = new StubHttpHandler(_ => PartialMessage(0, 7, 8, new byte[] { 1, 2, 3 }));
        await using var reader = CreateReader(handler, size: 8);

        var ex = await Assert.ThrowsAsync<IOException>(() =>
            reader.ReadAsync(0, new byte[8], CancellationToken.None).AsTask());

        Assert.Contains("不完整", ex.Message, StringComparison.Ordinal);
    }

    private static HttpRangeReader CreateReader(HttpMessageHandler handler, long size)
    {
        var client = new HttpClient(handler);
        var uri = new Uri("http://127.0.0.1/payload.bin");
        return new HttpRangeReader(client, uri, size);
    }

    private static HttpResponseSpec Redirect(string location) => new()
    {
        Status = 302,
        Reason = "Found",
        Headers = { ["Location"] = location }
    };

    private static HttpResponseSpec Partial(long from, long to, long total, byte[] body)
    {
        var spec = new HttpResponseSpec
        {
            Status = 206,
            Reason = "Partial Content",
            Body = body
        };
        spec.Headers["Content-Range"] = $"bytes {from}-{to}/{total}";
        return spec;
    }

    private static HttpResponseMessage PartialMessage(long from, long to, long total, byte[] body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(body)
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, total);
        return response;
    }

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
        {
            fixture.Dispose();
        }
    }

    private sealed record HttpRequestSpec(string Method, string Path, string? Range);

    private sealed class HttpResponseSpec
    {
        public int Status { get; init; }

        public string Reason { get; init; } = string.Empty;

        public Dictionary<string, string> Headers { get; } = new();

        public byte[] Body { get; init; } = Array.Empty<byte>();
    }

    private sealed class LoopbackHttpFixture : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<HttpRequestSpec, HttpResponseSpec>[] _handlers;
        private readonly CancellationTokenSource _cts = new();
        private int _requestIndex;

        public LoopbackHttpFixture(Func<HttpRequestSpec, HttpResponseSpec>[] handlers)
        {
            _handlers = handlers;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync(_cts.Token);
        }

        public int Port { get; }

        public List<HttpRequestSpec> Requests { get; } = new();

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient? client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    return;
                }

                _ = HandleConnectionAsync(client, cancellationToken);
            }
        }

        private async Task HandleConnectionAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                stream.ReadTimeout = 3000;
                var request = await ReadRequestAsync(stream, cancellationToken).ConfigureAwait(false);
                int index = Interlocked.Increment(ref _requestIndex) - 1;
                Requests.Add(request);

                var handler = _handlers[Math.Min(index, _handlers.Length - 1)];
                var response = handler(request);
                await WriteResponseAsync(stream, response).ConfigureAwait(false);
            }
        }

        private static async Task<HttpRequestSpec> ReadRequestAsync(
            NetworkStream stream,
            CancellationToken cancellationToken)
        {
            var headerBytes = new List<byte>();
            var buffer = new byte[256];
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                headerBytes.AddRange(buffer.AsSpan(0, read).ToArray());
                var text = Encoding.ASCII.GetString(headerBytes.ToArray());
                if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    break;
                }
            }

            var lines = Encoding.ASCII.GetString(headerBytes.ToArray()).Split("\r\n");
            var first = lines[0].Split(' ');
            string method = first.Length > 0 ? first[0] : string.Empty;
            string path = first.Length > 1 ? first[1] : string.Empty;
            string? range = lines.Skip(1)
                .FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                ?.Split(':', 2)[1]?.Trim();

            return new HttpRequestSpec(method, path, range);
        }

        private static async Task WriteResponseAsync(NetworkStream stream, HttpResponseSpec spec)
        {
            var builder = new StringBuilder();
            builder.Append($"HTTP/1.1 {spec.Status} {spec.Reason}\r\n");
            foreach (var header in spec.Headers)
            {
                builder.Append($"{header.Key}: {header.Value}\r\n");
            }

            builder.Append($"Content-Length: {spec.Body.Length}\r\n\r\n");
            var headerBytes = Encoding.ASCII.GetBytes(builder.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);
            if (spec.Body.Length > 0)
            {
                await stream.WriteAsync(spec.Body, 0, spec.Body.Length).ConfigureAwait(false);
            }

            await stream.FlushAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(_responder(request));
        }
    }
}
