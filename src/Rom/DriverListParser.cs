using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WpfApp1.Rom
{
    /// <summary>One downloadable resource entry parsed from a remote list document.</summary>
    internal sealed class DriverFileItem
    {
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
    }

    /// <summary>
    /// Three-tier resource-list parser ported from upstream <c>MainWindow.xaml.cs</c>
    /// (:9077-9108 strict JSON, :9171-9199 loose regex JSON, :9234-9272 key-value
    /// text) plus the Gitee blob/raw dual-source candidate builder (:8979-8998,
    /// :9000-9058). Pure text processing; network probing stays in the bridge.
    /// </summary>
    internal static class DriverListParser
    {
        private static readonly Regex LooseObjectRegex = new(
            "\\{[^\\{\\}]*?\"name\"\\s*:\\s*\"(?<name>[^\"]+)\"[^\\{\\}]*?\"url\"\\s*:\\s*\"(?<url>[^\"]+)\"[^\\{\\}]*?\\}",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex NameLineRegex = new(
            @"^\s*name\s*[:：]\s*(.+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UrlLineRegex = new(
            @"^\s*url\s*[:：]\s*(.+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Builds the fetch candidate order for a Gitee source: the raw URL derived from a
        /// blob link first, then the original URL. Identical candidates are de-duplicated.
        /// Non-Gitee / already-raw URLs are returned as-is.
        /// </summary>
        public static IReadOnlyList<string> BuildSourceCandidates(string? sourceUrl)
        {
            var original = CleanParsedValue(sourceUrl);
            if (string.IsNullOrWhiteSpace(original)) return Array.Empty<string>();

            var raw = ToGiteeRawUrl(original);
            var result = new List<string> { raw, original };
            return result
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Converts a Gitee <c>/blob/</c> link to its <c>/raw/</c> equivalent;
        /// leaves already-raw and non-Gitee URLs untouched.</summary>
        public static string ToGiteeRawUrl(string? url)
        {
            var value = CleanParsedValue(url);
            if (string.IsNullOrWhiteSpace(value)) return value;

            if (value.Contains("/raw/", StringComparison.OrdinalIgnoreCase)) return value;

            var index = value.IndexOf("/blob/", StringComparison.OrdinalIgnoreCase);
            if (index < 0) return value;

            return value[..index] + "/raw/" + value[(index + "/blob/".Length)..];
        }

        /// <summary>Strict JSON → loose regex JSON → key-value text; empty list on total failure.</summary>
        public static List<DriverFileItem> Parse(string? text)
        {
            var items = TryParseFromJson(text);
            if (items.Count > 0) return items;

            items = TryParseFromLooseJson(text);
            if (items.Count > 0) return items;

            return ParseFromKeyValueText(text);
        }

        private static List<DriverFileItem> TryParseFromJson(string? text)
        {
            var items = new List<DriverFileItem>();
            if (string.IsNullOrWhiteSpace(text)) return items;

            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.Array)
                {
                    CollectFromJsonArray(root, items);
                    return items;
                }

                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetArrayProperty(root, out var files, "files", "items", "drivers", "list", "data"))
                    {
                        CollectFromJsonArray(files, items);
                        return items;
                    }

                    var single = ParseFromJsonObject(root);
                    if (single != null) items.Add(single);
                }
            }
            catch (JsonException)
            {
            }

            return items;
        }

        private static void CollectFromJsonArray(JsonElement array, List<DriverFileItem> items)
        {
            foreach (var el in array.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var item = ParseFromJsonObject(el);
                if (item == null) continue;
                if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Url)) continue;
                items.Add(item);
            }
        }

        private static DriverFileItem? ParseFromJsonObject(JsonElement obj)
        {
            var name = CleanParsedValue(TryGetStringProperty(obj, "name", "Name", "filename", "fileName", "title"));
            var url = CleanParsedValue(TryGetStringProperty(obj, "url", "Url", "link", "downloadUrl", "download"));

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) return null;
            return new DriverFileItem { Name = name, Url = url };
        }

        private static List<DriverFileItem> TryParseFromLooseJson(string? text)
        {
            var items = new List<DriverFileItem>();
            if (string.IsNullOrWhiteSpace(text)) return items;

            try
            {
                foreach (Match m in LooseObjectRegex.Matches(text))
                {
                    var name = CleanParsedValue(m.Groups["name"].Value);
                    var url = CleanParsedValue(m.Groups["url"].Value);
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
                    items.Add(new DriverFileItem { Name = name, Url = url });
                }
            }
            catch (RegexMatchTimeoutException)
            {
            }

            return items;
        }

        private static List<DriverFileItem> ParseFromKeyValueText(string? text)
        {
            var items = new List<DriverFileItem>();
            if (string.IsNullOrWhiteSpace(text)) return items;

            string? currentName = null;
            string? currentUrl = null;

            foreach (var rawLine in Regex.Split(text, "\r\n|\r|\n"))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;

                var nameMatch = NameLineRegex.Match(line);
                if (nameMatch.Success)
                {
                    currentName = nameMatch.Groups[1].Value.Trim().Trim('`', '"', '\'');
                }

                var urlMatch = UrlLineRegex.Match(line);
                if (urlMatch.Success)
                {
                    currentUrl = urlMatch.Groups[1].Value.Trim().Trim('`', '"', '\'');
                }
                else if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    currentUrl = line.Trim('`', '"', '\'');
                }

                if (!string.IsNullOrWhiteSpace(currentName) && !string.IsNullOrWhiteSpace(currentUrl))
                {
                    items.Add(new DriverFileItem { Name = currentName, Url = currentUrl });
                    currentName = null;
                    currentUrl = null;
                }
            }

            return items;
        }

        private static bool TryGetArrayProperty(JsonElement obj, out JsonElement array, params string[] names)
        {
            foreach (var name in names)
            {
                if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Array)
                {
                    array = prop;
                    return true;
                }
            }

            array = default;
            return false;
        }

        private static string? TryGetStringProperty(JsonElement obj, params string[] names)
        {
            foreach (var name in names)
            {
                if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    return prop.GetString();
                }
            }

            return null;
        }

        internal static string CleanParsedValue(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var v = value.Trim().Trim('`', '"', '\'');
            if (v.Contains('`')) v = v.Replace("`", string.Empty).Trim();
            return v;
        }
    }
}
