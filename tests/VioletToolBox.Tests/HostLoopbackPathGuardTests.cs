using VioletToolBox.Desktop.Web;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class HostLoopbackPathGuardTests
{
    private const string WebRoot = "/srv/webui";

    [Fact]
    public void RelativeAssetResolvesInsideRoot()
    {
        Assert.Equal("/srv/webui/index.html", LoopbackPathGuard.TryResolve(WebRoot, "index.html"));
        Assert.Equal("/srv/webui/assets/app.js", LoopbackPathGuard.TryResolve(WebRoot, "assets/app.js"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void EmptyPathIsRejected(string? path)
    {
        Assert.Null(LoopbackPathGuard.TryResolve(WebRoot, path));
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("assets/../secret.txt")]
    [InlineData("%2e%2e/secret.txt")]
    [InlineData("%2e%2e%2fsecret.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("assets\\secret.txt")]
    [InlineData("file:///etc/passwd")]
    public void TraversalAndAbsolutePathsAreRejected(string path)
    {
        Assert.Null(LoopbackPathGuard.TryResolve(WebRoot, path));
    }

    [Fact]
    public void QueryAndFragmentAreStrippedBeforeResolution()
    {
        var resolved = LoopbackPathGuard.TryResolve(WebRoot, "index.html?v=1#frag");
        Assert.Equal("/srv/webui/index.html", resolved);
    }

    [Theory]
    [InlineData("app.js", "application/javascript; charset=utf-8")]
    [InlineData("app.css", "text/css; charset=utf-8")]
    [InlineData("icon.svg", "image/svg+xml")]
    [InlineData("font.woff2", "font/woff2")]
    [InlineData("module.wasm", "application/wasm")]
    public void KnownAssetExtensionsMapToContentType(string fileName, string expected)
    {
        Assert.Equal(expected, LoopbackPathGuard.ContentTypeFor("/srv/webui/" + fileName));
    }

    [Theory]
    [InlineData("app.exe")]
    [InlineData("config.dll")]
    public void UnknownExtensionsHaveNoContentType(string fileName)
    {
        Assert.Null(LoopbackPathGuard.ContentTypeFor("/srv/webui/" + fileName));
    }
}
