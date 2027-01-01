using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

using VioletToolBox.Bridge;
namespace VioletToolBox.Tests;

/// <summary>
/// Guards against "backend finished, frontend never wired" drift: every bridge route the
/// dispatcher accepts must be named somewhere under <c>frontend/src</c>. A route that is
/// genuinely backend-only has to be declared in <see cref="FrontendExemptions"/> with a
/// reason, and stale exemptions fail the test so the list cannot rot.
/// </summary>
public sealed class BridgeRouteContractTests
{
    /// <summary>Routes with no frontend caller, each with the reason it stays backend-only.</summary>
    private static readonly Dictionary<string, string> FrontendExemptions = new(StringComparer.Ordinal);

    private static readonly Regex RoutePattern = new(
        "\"(?<route>[A-Za-z][A-Za-z0-9]*\\.[A-Za-z0-9.]+)\"\\s*=>",
        RegexOptions.Compiled);

    [Fact]
    public void EveryBridgeRouteHasAFrontendCaller()
    {
        var repoRoot = FindRepoRoot();
        var dispatcher = File.ReadAllText(Path.Combine(repoRoot, "src", "Bridge", "WebUIBridge.Device.cs"));
        var routes = RoutePattern.Matches(dispatcher)
            .Select(m => m.Groups["route"].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();
        Assert.True(routes.Count > 100, $"Bridge route scan found only {routes.Count} routes; the dispatcher format likely changed.");

        var frontend = string.Join("\n", Directory
            .EnumerateFiles(Path.Combine(repoRoot, "frontend", "src"), "*.*", SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".ts", StringComparison.Ordinal) || p.EndsWith(".tsx", StringComparison.Ordinal))
            .Select(File.ReadAllText));

        var orphans = routes
            .Where(r => !frontend.Contains("\"" + r + "\"", StringComparison.Ordinal))
            .Where(r => !FrontendExemptions.ContainsKey(r))
            .ToList();

        Assert.True(
            orphans.Count == 0,
            "Bridge routes without a frontend caller (add a page/API wrapper, or list them in " +
            "FrontendExemptions with a reason): " + string.Join(", ", orphans));
    }

    [Fact]
    public void ExemptionsStillPointAtRealRoutes()
    {
        if (FrontendExemptions.Count == 0) return;

        var repoRoot = FindRepoRoot();
        var dispatcher = File.ReadAllText(Path.Combine(repoRoot, "src", "Bridge", "WebUIBridge.Device.cs"));
        var routes = RoutePattern.Matches(dispatcher)
            .Select(m => m.Groups["route"].Value)
            .ToHashSet(StringComparer.Ordinal);

        var stale = FrontendExemptions.Keys.Where(k => !routes.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "Exempted routes no longer exist in the dispatcher: " + string.Join(", ", stale));
    }

    /// <summary>Walks up from the test binary until the repository root is found.</summary>
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "Bridge", "WebUIBridge.Device.cs"))
                && Directory.Exists(Path.Combine(dir.FullName, "frontend", "src")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "Repository root not found above " + AppContext.BaseDirectory);
    }
}
