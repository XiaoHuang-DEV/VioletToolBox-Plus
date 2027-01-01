using System;
using System.IO;
using VioletToolBox.Desktop.Web;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class HostOriginPolicyTests
{
    private static readonly string WebRoot = Path.Combine(Path.GetTempPath(), "vtb-webui");
    private static readonly string OtherRoot = Path.Combine(Path.GetTempPath(), "vtb-other");
    private const string VirtualHost = "app.violet";
    private static readonly Uri Loopback = new("http://127.0.0.1:41234/abc123/");

    private static HostOriginContext Context() => new(WebRoot, VirtualHost, Loopback);

    [Fact]
    public void AboutBlankIsTrustedNavigation()
    {
        Assert.True(HostOriginPolicy.IsTrustedNavigation(new Uri("about:blank"), Context()));
    }

    [Fact]
    public void FileInsideWebRootIsTrusted()
    {
        var uri = new Uri(Path.Combine(WebRoot, "index.html"));
        Assert.True(HostOriginPolicy.IsTrustedOrigin(uri, Context()));
    }

    [Fact]
    public void FileOutsideWebRootIsRejected()
    {
        var uri = new Uri(Path.Combine(OtherRoot, "index.html"));
        Assert.False(HostOriginPolicy.IsTrustedOrigin(uri, Context()));
    }

    [Fact]
    public void VirtualHostHttpsIsTrusted()
    {
        Assert.True(HostOriginPolicy.IsTrustedOrigin(new Uri("https://app.violet/index.html"), Context()));
    }

    [Fact]
    public void VirtualHostNonDefaultPortIsRejected()
    {
        Assert.False(HostOriginPolicy.IsTrustedOrigin(new Uri("https://app.violet:8443/index.html"), Context()));
    }

    [Fact]
    public void OtherHttpsHostIsRejected()
    {
        Assert.False(HostOriginPolicy.IsTrustedOrigin(new Uri("https://evil.example/index.html"), Context()));
    }

    [Fact]
    public void LoopbackOriginWithMatchingPortIsTrusted()
    {
        var uri = new Uri("http://127.0.0.1:41234/abc123/index.html");
        Assert.True(HostOriginPolicy.IsTrustedOrigin(uri, Context()));
    }

    [Fact]
    public void LoopbackOriginWithDifferentPortIsRejected()
    {
        var uri = new Uri("http://127.0.0.1:9999/abc123/index.html");
        Assert.False(HostOriginPolicy.IsTrustedOrigin(uri, Context()));
    }

    [Fact]
    public void LocalhostHostIsRejected()
    {
        var uri = new Uri("http://localhost:41234/abc123/index.html");
        Assert.False(HostOriginPolicy.IsTrustedOrigin(uri, Context()));
    }

    [Fact]
    public void LoopbackOriginWithoutServerContextIsRejected()
    {
        var context = new HostOriginContext(WebRoot, VirtualHost, null);
        Assert.False(HostOriginPolicy.IsTrustedOrigin(Loopback, context));
    }

    [Fact]
    public void NullOriginIsRejected()
    {
        Assert.False(HostOriginPolicy.IsTrustedNavigation(null, Context()));
        Assert.False(HostOriginPolicy.IsTrustedOrigin(null, Context()));
    }
}
