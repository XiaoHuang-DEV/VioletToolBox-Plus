using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using VioletToolBox.Edl;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class EdlCloudCatalogTests : IDisposable
{
    private readonly string _tempRoot;

    public EdlCloudCatalogTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "vtb-edl-cloud-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) => _handler = handler;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    [Fact]
    public void ParseManifestAcceptsArrayAndObjectForms()
    {
        var fromArray = EdlCloudCatalog.ParseManifest(
            "[{\"displayName\":\"[云端] Find X7\",\"brand\":\"oppo\",\"folder\":\"findx7\",\"url\":\"https://violettool.top/firehose/oppo/findx7.zip\"}]");
        var entry = Assert.Single(fromArray);
        Assert.Equal("findx7", entry.FolderName);
        Assert.Equal("oppo", entry.BrandName);

        var fromObject = EdlCloudCatalog.ParseManifest(
            "{\"loaders\":[{\"name\":\"OnePlus 13\",\"folder\":\"oneplus13\",\"brand\":\"oneplus\",\"enabled\":true},{\"name\":\"Disabled\",\"folder\":\"x\",\"brand\":\"oppo\",\"enabled\":false}]}");
        var only = Assert.Single(fromObject);
        Assert.Equal("oneplus13", only.FolderName);
    }

    [Fact]
    public void ParseFoldersAndFirstUrlFromHtml()
    {
        var html = "<a href=\"../\">..</a><a href=\"findx7/\">findx7</a><a href=\"/firehose/oneplus/other/\">other</a>";
        var folders = EdlCloudCatalog.ParseFoldersFromHtml(html, EdlCloudCatalog.OnePlusBaseUrl);
        Assert.Contains("findx7", folders);
        Assert.Contains("other", folders);

        var folderHtml = "<a href=\"prog_firehose_ddr.elf\">prog</a><a href=\"oplus_firehose_x.zip\">zip</a>";
        var url = EdlCloudCatalog.ParseFirstUrlFromHtml(folderHtml, "https://violettool.top/firehose/oneplus/findx7/", preferZip: true);
        Assert.Equal("https://violettool.top/firehose/oneplus/findx7/oplus_firehose_x.zip", url);
    }

    [Fact]
    public void SignerOnlySignsProtectedFirehosePaths()
    {
        Assert.True(EdlCloudUrlSigner.TryGetProtectedPath("https://violettool.top/firehose/oppo/a.zip", out var path));
        Assert.Equal("oppo/a.zip", path);
        Assert.False(EdlCloudUrlSigner.TryGetProtectedPath("https://example.com/firehose/oppo/a.zip", out _));
        Assert.False(EdlCloudUrlSigner.TryGetProtectedPath("https://violettool.top/other/a.zip", out _));

        var signed = EdlCloudUrlSigner.Apply("https://violettool.top/firehose/oppo/a.zip");
        Assert.StartsWith("https://violettool.top/firehose/oppo/a.zip?sign=", signed);
        Assert.Equal("https://example.com/a.zip", EdlCloudUrlSigner.Apply("https://example.com/a.zip"));
    }

    [Fact]
    public async Task FetchOptionsParsesManifestAndResolvesEntry()
    {
        var manifest = "{\"loaders\":[{\"displayName\":\"[云端] Find X7\",\"brand\":\"oppo\",\"folder\":\"findx7\",\"url\":\"https://violettool.top/firehose/oppo/findx7.zip\",\"enabled\":true}]}";
        using var client = new HttpClient(new StubHandler(request =>
        {
            var uri = request.RequestUri!.ToString();
            if (request.Method == HttpMethod.Head) return new HttpResponseMessage(HttpStatusCode.OK);
            if (uri.Contains("manifest.php", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var options = await EdlCloudCatalog.FetchOptionsAsync(client);
        var entry = Assert.Single(options);
        Assert.Equal("Find X7", entry.DisplayName);
        Assert.Equal("oppo", entry.BrandName);
        Assert.Equal("findx7", entry.FolderName);
        Assert.False(entry.RequiresOplusPackage);
    }

    [Fact]
    public async Task FetchOptionsFailsLoudlyWhenServerUnreachable()
    {
        using var client = new HttpClient(new StubHandler(_ => throw new HttpRequestException("offline")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => EdlCloudCatalog.FetchOptionsAsync(client));
    }

    [Theory]
    [InlineData("http://violettool.top/firehose/a.zip")]
    [InlineData("https://example.com/firehose/a.zip")]
    [InlineData("")]
    public void DownloaderRejectsUntrustedUrls(string url)
    {
        Assert.Throws<InvalidOperationException>(() => EdlCloudDownloader.ValidateDownloadUrl(url));
    }

    [Fact]
    public async Task DownloaderCachesAndReusesExtractedLoader()
    {
        var zipPath = Path.Combine(_tempRoot, "payload.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("prog_firehose_ddr.elf");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("stub-firehose");
        }
        var payload = File.ReadAllBytes(zipPath);
        const string etag = "\"v1\"";

        using var client = new HttpClient(new StubHandler(request =>
        {
            if (request.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                head.Headers.ETag = new EntityTagHeaderValue(etag);
                head.Content.Headers.ContentLength = payload.Length;
                return head;
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            response.Headers.ETag = new EntityTagHeaderValue(etag);
            return response;
        }));

        var option = new EdlCloudLoaderEntry(
            "Test Loader", "oppo", "test", "https://violettool.top/firehose/oppo/test.zip",
            false, 1, "single", "generic_direct", "none");

        var cacheRoot = Path.Combine(_tempRoot, "cache");
        var first = await EdlCloudDownloader.ResolveAsync(option, client, cacheRoot);
        Assert.False(first.FromCache);
        Assert.True(File.Exists(first.ProgrammerPath));
        Assert.True(File.Exists(Path.Combine(cacheRoot, "Test Loader", "test.zip")));

        var second = await EdlCloudDownloader.ResolveAsync(option, client, cacheRoot);
        Assert.True(second.FromCache);
        Assert.Equal(first.ProgrammerPath, second.ProgrammerPath);
    }
}