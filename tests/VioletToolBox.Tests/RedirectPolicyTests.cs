using System;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Unit coverage for the fail-closed redirect policy shared by the Ouga download
/// bridge. All cases run against pure URI comparisons; no network call is made.
/// </summary>
public sealed class RedirectPolicyTests
{
    private static readonly Uri Original = new("http://ota.example.com:8080/payload.bin");

    [Fact]
    public void SameHostSchemePort_RelativeLocation_IsFollowed()
    {
        var resolved = RedirectPolicy.ResolveAndValidate(Original, Original, new Uri("/next", UriKind.Relative));

        Assert.Equal(new Uri("http://ota.example.com:8080/next"), resolved);
    }

    [Fact]
    public void SameHostSchemePort_AbsoluteLocation_IsFollowed()
    {
        var target = new Uri("http://ota.example.com:8080/next/payload.bin");

        var resolved = RedirectPolicy.ResolveAndValidate(Original, Original, target);

        Assert.Equal(target, resolved);
    }

    [Fact]
    public void CrossHostRedirect_IsRejected()
    {
        var crossHost = new Uri("http://cdn.example.net:8080/next");

        var ex = Assert.Throws<InvalidOperationException>(
            () => RedirectPolicy.ResolveAndValidate(Original, Original, crossHost));

        Assert.Contains("更换来源", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HttpToHttpsSchemeSwitch_IsRejected()
    {
        var https = new Uri("https://ota.example.com:8080/next");

        var ex = Assert.Throws<InvalidOperationException>(
            () => RedirectPolicy.ResolveAndValidate(Original, Original, https));

        Assert.Contains("更换来源", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HttpsToHttpSchemeSwitch_IsRejected()
    {
        var secureOriginal = new Uri("https://ota.example.com/next");
        var http = new Uri("http://ota.example.com/next");

        var ex = Assert.Throws<InvalidOperationException>(
            () => RedirectPolicy.ResolveAndValidate(secureOriginal, secureOriginal, http));

        Assert.Contains("更换来源", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CrossPortRedirect_IsRejected()
    {
        var crossPort = new Uri("http://ota.example.com:9090/next");

        var ex = Assert.Throws<InvalidOperationException>(
            () => RedirectPolicy.ResolveAndValidate(Original, Original, crossPort));

        Assert.Contains("更换来源", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonHttpScheme_IsRejected()
    {
        var file = new Uri("file:///tmp/payload.bin");

        var ex = Assert.Throws<InvalidOperationException>(
            () => RedirectPolicy.ResolveAndValidate(Original, Original, file));

        Assert.Contains("http/https", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    public void HopLimit_IsEnforced(int hop, bool allowed)
    {
        Assert.Equal(allowed, RedirectPolicy.IsRedirectHopAllowed(hop));
    }
}
