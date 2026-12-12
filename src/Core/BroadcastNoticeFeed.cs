using System;
using System.Collections.Generic;
using System.Text.Json;

namespace VioletToolBox.Core;

/// <summary>One parsed broadcast notice entry.</summary>
public sealed record BroadcastNoticeItem(string Text, string? Url);

/// <summary>
/// Pure parsing for the home-page broadcast notice feed. Accepts a top-level JSON array
/// or an <c>{"items": [...]}</c> object; each entry needs a non-empty <c>text</c>, and an
/// optional <c>url</c> must be http/https. Malformed entries are skipped rather than
/// throwing, so a broken feed never pops an error dialog.
/// </summary>
public static class BroadcastNoticeFeed
{
    /// <summary>Default subscription address; overridable through VIOLET_NOTICE_FEED_URL.</summary>
    public const string DefaultFeedUrl = "https://violettool.top/notice.json";

    /// <summary>Fetch timeout; a slow or unreachable feed hides the bar silently.</summary>
    public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Parses the feed body; returns an empty list on null/empty/invalid JSON.</summary>
    public static IReadOnlyList<BroadcastNoticeItem> Parse(string? json)
    {
        var items = new List<BroadcastNoticeItem>();
        if (string.IsNullOrWhiteSpace(json)) return items;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            JsonElement array = root.ValueKind == JsonValueKind.Array
                ? root
                : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("items", out var itemsProp)
                    ? itemsProp
                    : default;

            if (array.ValueKind != JsonValueKind.Array) return items;

            foreach (var element in array.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;
                if (!element.TryGetProperty("text", out var textProp) ||
                    textProp.ValueKind != JsonValueKind.String) continue;

                var text = textProp.GetString()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(text)) continue;

                string? url = null;
                if (element.TryGetProperty("url", out var urlProp) &&
                    urlProp.ValueKind == JsonValueKind.String)
                {
                    var candidate = urlProp.GetString()?.Trim();
                    if (IsHttpOrHttps(candidate)) url = candidate;
                }

                items.Add(new BroadcastNoticeItem(text, url));
            }
        }
        catch (JsonException)
        {
            return new List<BroadcastNoticeItem>();
        }

        return items;
    }

    private static bool IsHttpOrHttps(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
