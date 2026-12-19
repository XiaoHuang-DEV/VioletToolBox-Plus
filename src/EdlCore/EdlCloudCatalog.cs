using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OplusEdlTool.Services;

namespace VioletToolBox.Edl
{
    /// <summary>One cloud loader entry advertised by the Firehose manifest.</summary>
    public sealed record EdlCloudLoaderEntry(
        [property: JsonPropertyName("displayName")] string DisplayName,
        [property: JsonPropertyName("brandName")] string BrandName,
        [property: JsonPropertyName("folderName")] string FolderName,
        [property: JsonPropertyName("downloadUrl")] string DownloadUrl,
        [property: JsonPropertyName("requiresOplusPackage")] bool RequiresOplusPackage,
        [property: JsonPropertyName("sortOrder")] int SortOrder,
        [property: JsonPropertyName("loaderType")] string LoaderType,
        [property: JsonPropertyName("firehoseProfile")] string FirehoseProfile,
        [property: JsonPropertyName("authType")] string AuthType);

    /// <summary>Result of resolving a cached or freshly downloaded cloud loader package.</summary>
    public sealed record EdlCloudLoaderResult(
        string ProgrammerPath,
        string? DigestPath,
        string? SignaturePath,
        string CacheDirectory,
        bool FromCache);

    /// <summary>
    /// URL signer for violettool.top Firehose paths, matching the upstream
    /// ApplyViolettoolSignIfNeeded / BuildSignedUrl implementation.
    /// </summary>
    public static class EdlCloudUrlSigner
    {
        public const string Host = "violettool.top";
        private const string Secret = "g28q7yMH8dEEM07jA648Z6C9";
        private const string ParamName = "sign";

        public static bool TryGetProtectedPath(string url, out string relativePath)
        {
            relativePath = string.Empty;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            if (!uri.Host.Equals(Host, StringComparison.OrdinalIgnoreCase)) return false;
            const string prefix = "/firehose/";
            if (!uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            relativePath = Uri.UnescapeDataString(uri.AbsolutePath[prefix.Length..].TrimStart('/'));
            return !string.IsNullOrWhiteSpace(relativePath);
        }

        public static string Apply(string url)
        {
            if (!TryGetProtectedPath(url, out _)) return url;
            try
            {
                var uri = new Uri(url);
                var signedPath = BuildSignedPath(uri.AbsolutePath);
                return $"{uri.Scheme}://{uri.Authority}{signedPath}";
            }
            catch
            {
                return url;
            }
        }

        public static string BuildSignedPath(string path, DateTimeOffset? now = null)
        {
            var timestamp = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
            var rand = GenerateRandomString(12);
            const string uid = "0";
            var raw = path + "-" + timestamp.ToString(CultureInfo.InvariantCulture) + "-" + rand + "-" + uid + "-" + Secret;
#pragma warning disable CA5351 // Upstream violettool.top URL signing protocol requires MD5.
            var hash = MD5.HashData(Encoding.UTF8.GetBytes(raw));
#pragma warning restore CA5351
            var digest = Convert.ToHexStringLower(hash);
            var sign = timestamp.ToString(CultureInfo.InvariantCulture) + "-" + rand + "-" + uid + "-" + digest;
            return $"{path}?{ParamName}={sign}";
        }

        private static string GenerateRandomString(int length)
        {
            const string chars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
            var bytes = new byte[length];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(bytes);
            var sb = new StringBuilder(length);
            for (var i = 0; i < length; i++) sb.Append(chars[bytes[i] % chars.Length]);
            return sb.ToString();
        }
    }

    /// <summary>
    /// Fetches and parses the cloud loader catalog from https://violettool.top/firehose/,
    /// including the legacy oneplus directory fallback (upstream FetchEdlCloudLoaderOptionsAsync).
    /// </summary>
    public static class EdlCloudCatalog
    {
        public const string BaseUrl = "https://violettool.top/firehose/";
        public const string OnePlusBaseUrl = BaseUrl + "oneplus/";
        private static readonly string[] ManifestNames = { "manifest.php", "index.json", "loaders.json", "manifest.json" };

        public static string AddCacheBuster(string url)
        {
            var separator = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            return url + separator + "_v=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        public static async Task<List<EdlCloudLoaderEntry>> FetchOptionsAsync(
            HttpClient client,
            string baseUrl = BaseUrl,
            string onePlusBaseUrl = OnePlusBaseUrl,
            CancellationToken ct = default)
        {
            var merged = new Dictionary<string, EdlCloudLoaderEntry>(StringComparer.OrdinalIgnoreCase);
            var baseUri = new Uri(baseUrl);
            var anyReached = false;
            foreach (var manifestName in ManifestNames)
            {
                var manifestUrl = AddCacheBuster(new Uri(baseUri, manifestName).ToString());
                var (reached, json) = await TryGetStringStatusAsync(client, manifestUrl, ct).ConfigureAwait(false);
                if (reached) anyReached = true;
                if (string.IsNullOrWhiteSpace(json)) continue;
                foreach (var entry in ParseManifest(json))
                {
                    var brand = NormalizeFolderName(entry.BrandName);
                    var folder = NormalizeFolderName(entry.FolderName);
                    if (string.IsNullOrWhiteSpace(brand) || string.IsNullOrWhiteSpace(folder)) continue;
                    merged[brand + "/" + folder] = entry with { BrandName = brand, FolderName = folder };
                }
            }

            var entries = merged.Values.ToList();
            if (entries.Count == 0)
            {
                var (legacyEntries, legacyReached) = await FetchLegacyOnePlusEntriesAsync(client, onePlusBaseUrl, ct).ConfigureAwait(false);
                entries = legacyEntries;
                if (legacyReached) anyReached = true;
            }
            if (!anyReached)
                throw new InvalidOperationException("无法连接云端引导服务，请检查网络后重试");

            var options = new List<EdlCloudLoaderEntry>();
            foreach (var entry in entries)
            {
                var brand = NormalizeFolderName(entry.BrandName);
                var folder = NormalizeFolderName(entry.FolderName);
                if (string.IsNullOrWhiteSpace(brand) || string.IsNullOrWhiteSpace(folder)) continue;

                var brandBaseUrl = new Uri(new Uri(baseUrl), brand.TrimEnd('/') + "/").ToString();
                var displayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? folder : entry.DisplayName.Trim();
                if (displayName.StartsWith("[云端]", StringComparison.OrdinalIgnoreCase))
                    displayName = displayName[4..].TrimStart();

                var downloadUrl = entry.DownloadUrl;
                if (!string.IsNullOrWhiteSpace(downloadUrl) && !Uri.TryCreate(downloadUrl, UriKind.Absolute, out _))
                {
                    // Relative zip/file name from the manifest: resolve against brand/folder.
                    downloadUrl = new Uri(new Uri(brandBaseUrl), folder.TrimEnd('/') + "/" + downloadUrl.TrimStart('/')).ToString();
                }

                if (string.IsNullOrWhiteSpace(downloadUrl))
                    downloadUrl = await ResolveLoaderFileUrlAsync(client, brandBaseUrl, folder,
                        brand.Equals("oneplus", StringComparison.OrdinalIgnoreCase), ct).ConfigureAwait(false);
                else if (!await UrlExistsAsync(client, downloadUrl, ct).ConfigureAwait(false))
                    downloadUrl = await ResolveLoaderFileUrlAsync(client, brandBaseUrl, folder,
                        brand.Equals("oneplus", StringComparison.OrdinalIgnoreCase), ct).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(downloadUrl)) continue;

                var isOplus = entry.LoaderType.Equals("oplus_vip", StringComparison.OrdinalIgnoreCase) ||
                              entry.LoaderType.Equals("oplus", StringComparison.OrdinalIgnoreCase) ||
                              brand.Equals("oneplus", StringComparison.OrdinalIgnoreCase);
                options.Add(entry with
                {
                    DisplayName = displayName,
                    BrandName = brand,
                    FolderName = folder,
                    DownloadUrl = downloadUrl,
                    RequiresOplusPackage = isOplus,
                    LoaderType = string.IsNullOrWhiteSpace(entry.LoaderType) ? (isOplus ? "oplus_vip" : "single") : entry.LoaderType,
                    FirehoseProfile = string.IsNullOrWhiteSpace(entry.FirehoseProfile) ? (isOplus ? "oplus_vip_adaptive" : "generic_direct") : entry.FirehoseProfile,
                    AuthType = string.IsNullOrWhiteSpace(entry.AuthType) ? (isOplus ? "oplus_vip" : "none") : entry.AuthType
                });
            }

            return options
                .OrderBy(o => o.SortOrder)
                .ThenBy(o => o.DisplayName, StringComparer.OrdinalIgnoreCase)
                .GroupBy(o => o.BrandName + "/" + o.FolderName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        private static async Task<(List<EdlCloudLoaderEntry> Entries, bool Reached)> FetchLegacyOnePlusEntriesAsync(
            HttpClient client, string onePlusBaseUrl, CancellationToken ct)
        {
            var baseUri = new Uri(onePlusBaseUrl);
            var anyReached = false;
            foreach (var manifestName in new[] { "manifest.json", "loaders.json", "index.json" })
            {
                var manifestUrl = AddCacheBuster(new Uri(baseUri, manifestName).ToString());
                var (reached, json) = await TryGetStringStatusAsync(client, manifestUrl, ct).ConfigureAwait(false);
                if (reached) anyReached = true;
                if (string.IsNullOrWhiteSpace(json)) continue;
                var parsed = ParseManifest(json);
                if (parsed.Count > 0)
                    return (parsed.Select(e => e with
                    {
                        BrandName = "oneplus",
                        LoaderType = string.IsNullOrWhiteSpace(e.LoaderType) ? "oplus_vip" : e.LoaderType,
                        FirehoseProfile = string.IsNullOrWhiteSpace(e.FirehoseProfile) ? "oplus_vip_adaptive" : e.FirehoseProfile,
                        AuthType = string.IsNullOrWhiteSpace(e.AuthType) ? "oplus_vip" : e.AuthType
                    }).ToList(), true);
            }

            var (htmlReached, html) = await TryGetStringStatusAsync(client, AddCacheBuster(onePlusBaseUrl), ct).ConfigureAwait(false);
            if (htmlReached) anyReached = true;
            if (string.IsNullOrWhiteSpace(html)) return (new List<EdlCloudLoaderEntry>(), anyReached);
            var folders = ParseFoldersFromHtml(html, onePlusBaseUrl)
                .Select(folder => new EdlCloudLoaderEntry(folder, "oneplus", folder, string.Empty, true, 0, "oplus_vip", "oplus_vip_adaptive", "oplus_vip"))
                .ToList();
            return (folders, anyReached);
        }

        private static async Task<string?> ResolveLoaderFileUrlAsync(
            HttpClient client, string brandBaseUrl, string folderName, bool preferZip, CancellationToken ct)
        {
            var folderUrl = new Uri(new Uri(brandBaseUrl), folderName.TrimEnd('/') + "/").ToString();
            var html = await TryGetStringAsync(client, folderUrl, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(html))
            {
                var fromHtml = ParseFirstUrlFromHtml(html, folderUrl, preferZip);
                if (!string.IsNullOrWhiteSpace(fromHtml)) return fromHtml;
            }

            foreach (var candidate in BuildFileNameCandidates(folderName, preferZip))
            {
                var url = new Uri(new Uri(folderUrl), candidate).ToString();
                if (await UrlExistsAsync(client, url, ct).ConfigureAwait(false)) return url;
            }
            return null;
        }

        /// <summary>Parses array or {loaders|items|folders: [...]} manifest JSON (upstream ParseEdlCloudLoaderManifest).</summary>
        public static List<EdlCloudLoaderEntry> ParseManifest(string json)
        {
            var entries = new List<EdlCloudLoaderEntry>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                    AddManifestArrayEntries(root, entries);
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    foreach (var propertyName in new[] { "loaders", "items", "folders" })
                    {
                        if (root.TryGetProperty(propertyName, out var array) && array.ValueKind == JsonValueKind.Array)
                        {
                            AddManifestArrayEntries(array, entries);
                            break;
                        }
                    }
                }
            }
            catch
            {
                /* Malformed manifest: treat as empty so the next candidate can be tried. */
            }
            return entries;
        }

        private static void AddManifestArrayEntries(JsonElement array, List<EdlCloudLoaderEntry> entries)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var folderValue = item.GetString();
                    if (!string.IsNullOrWhiteSpace(folderValue))
                        entries.Add(new EdlCloudLoaderEntry(folderValue, string.Empty, folderValue, string.Empty, false, 0, string.Empty, string.Empty, string.Empty));
                    continue;
                }
                if (item.ValueKind != JsonValueKind.Object) continue;

                var displayName = TryGetString(item, "displayName") ?? TryGetString(item, "name") ?? TryGetString(item, "title");
                var folderName = TryGetString(item, "folder") ?? TryGetString(item, "folderName") ?? TryGetString(item, "name");
                var zipFile = TryGetString(item, "zip") ?? TryGetString(item, "zipFile") ?? TryGetString(item, "file");
                var downloadUrl = TryGetString(item, "url") ?? TryGetString(item, "downloadUrl");
                var brandName = TryGetString(item, "brand") ?? TryGetString(item, "brandName");
                var loaderType = TryGetString(item, "loaderType") ?? TryGetString(item, "loader_type");
                var packageType = TryGetString(item, "package") ?? TryGetString(item, "packageType") ?? TryGetString(item, "type");
                var firehoseProfile = TryGetString(item, "firehoseProfile") ?? TryGetString(item, "firehose_profile");
                var authType = TryGetString(item, "authType") ?? TryGetString(item, "auth_type");
                var enabled = TryGetBool(item, "enabled") ?? true;
                var sortOrder = TryGetInt(item, "order") ?? TryGetInt(item, "sort") ?? TryGetInt(item, "sortOrder") ?? 0;

                if (string.IsNullOrWhiteSpace(folderName) && !string.IsNullOrWhiteSpace(downloadUrl))
                {
                    var uri = new Uri(downloadUrl, UriKind.RelativeOrAbsolute);
                    var parts = uri.IsAbsoluteUri
                        ? uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                        : downloadUrl.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2) folderName = Uri.UnescapeDataString(parts[^2]);
                }

                if (string.IsNullOrWhiteSpace(folderName)) continue;
                if (!enabled) continue;

                if (!string.IsNullOrWhiteSpace(zipFile) && string.IsNullOrWhiteSpace(downloadUrl))
                    downloadUrl = zipFile; // Resolved relative to brand/folder by the caller.

                if (string.IsNullOrWhiteSpace(loaderType) && packageType?.Equals("oplus", StringComparison.OrdinalIgnoreCase) == true)
                    loaderType = "oplus_vip";

                entries.Add(new EdlCloudLoaderEntry(
                    displayName ?? folderName,
                    brandName ?? string.Empty,
                    folderName,
                    downloadUrl ?? string.Empty,
                    false,
                    sortOrder,
                    loaderType ?? string.Empty,
                    firehoseProfile ?? string.Empty,
                    authType ?? string.Empty));
            }
        }

        private static string? TryGetString(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static int? TryGetInt(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String &&
                int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
            return null;
        }

        private static bool? TryGetBool(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.True) return true;
            if (value.ValueKind == JsonValueKind.False) return false;
            if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var result)) return result;
            return null;
        }

        public static List<string> ParseFoldersFromHtml(string html, string baseUrl)
        {
            var baseUri = new Uri(baseUrl);
            var folders = new List<string>();
            foreach (Match match in Regex.Matches(html, "href\\s*=\\s*[\"'](?<href>[^\"']+)[\"']", RegexOptions.IgnoreCase))
            {
                var href = System.Net.WebUtility.HtmlDecode(match.Groups["href"].Value);
                if (string.IsNullOrWhiteSpace(href) || href.StartsWith("../", StringComparison.Ordinal) || href.StartsWith('#'))
                    continue;
                Uri uri;
                try { uri = new Uri(baseUri, href); } catch { continue; }
                var relative = Uri.UnescapeDataString(baseUri.MakeRelativeUri(uri).ToString());
                if (string.IsNullOrWhiteSpace(relative) || relative.StartsWith("../", StringComparison.Ordinal)) continue;
                relative = relative.Split('?', '#')[0].Trim('/');
                if (string.IsNullOrWhiteSpace(relative) || relative.Contains('/')) continue;
                if (!Path.GetExtension(relative).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    folders.Add(relative);
            }
            return folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static string? ParseFirstUrlFromHtml(string html, string folderUrl, bool preferZip)
        {
            var folderUri = new Uri(folderUrl);
            var files = new List<string>();
            foreach (Match match in Regex.Matches(html, "href\\s*=\\s*[\"'](?<href>[^\"']+)[\"']", RegexOptions.IgnoreCase))
            {
                var href = System.Net.WebUtility.HtmlDecode(match.Groups["href"].Value);
                var cleanPath = href.Split('?', '#')[0].TrimEnd('/');
                var fileName = Uri.UnescapeDataString(Path.GetFileName(cleanPath));
                var extension = Path.GetExtension(fileName);
                var supported = extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
                    || extension.Equals(".elf", StringComparison.OrdinalIgnoreCase)
                    || extension.Equals(".melf", StringComparison.OrdinalIgnoreCase)
                    || extension.Equals(".mbn", StringComparison.OrdinalIgnoreCase)
                    || (string.IsNullOrEmpty(extension) && !string.IsNullOrWhiteSpace(fileName) && !fileName.Equals("..", StringComparison.Ordinal));
                if (!supported) continue;
                try { files.Add(new Uri(folderUri, href).ToString()); } catch { }
            }
            return files
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(url => preferZip && Path.GetExtension(new Uri(url).AbsolutePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(url => Path.GetFileName(new Uri(url).AbsolutePath).Contains("firehose", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(url => Path.GetExtension(new Uri(url).AbsolutePath).Equals(".melf", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
        }

        public static IEnumerable<string> BuildFileNameCandidates(string folderName, bool preferZip)
        {
            var token = folderName.Trim().Trim('/');
            if (token.StartsWith("OnePlus_", StringComparison.OrdinalIgnoreCase))
                token = token["OnePlus_".Length..];
            token = Regex.Replace(token.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
            if (string.IsNullOrWhiteSpace(token)) token = "firehose";

            var candidates = new List<string>
            {
                $"oplus_firehose_{token}.zip",
                $"oneplus_firehose_{token}.zip",
                $"firehose_{token}.zip",
                folderName.Trim().Trim('/') + ".zip",
                "firehose.zip",
                folderName.Trim().Trim('/'),
                folderName.Trim().Trim('/') + ".melf",
                folderName.Trim().Trim('/') + ".elf",
                "prog_firehose_ddr.elf",
                "prog_firehose_ddr.melf",
                "prog_firehose_ddr.mbn"
            };
            IEnumerable<string> ordered = preferZip
                ? candidates
                : candidates.OrderBy(name => Path.GetExtension(name).Equals(".zip", StringComparison.OrdinalIgnoreCase));
            return ordered.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        public static string NormalizeFolderName(string? folderName)
        {
            if (string.IsNullOrWhiteSpace(folderName)) return string.Empty;
            var value = folderName.Trim().Trim('/');
            if (value.Contains("://", StringComparison.Ordinal))
            {
                try
                {
                    var parts = new Uri(value).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    value = parts.LastOrDefault() ?? string.Empty;
                }
                catch { }
            }
            return Uri.UnescapeDataString(value);
        }

        private static async Task<(bool Reached, string? Body)> TryGetStringStatusAsync(HttpClient client, string url, CancellationToken ct)
        {
            try
            {
                using var response = await client.GetAsync(EdlCloudUrlSigner.Apply(url), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return (true, null);
                return (true, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            catch
            {
                return (false, null);
            }
        }

        private static async Task<string?> TryGetStringAsync(HttpClient client, string url, CancellationToken ct)
        {
            var (reached, body) = await TryGetStringStatusAsync(client, url, ct).ConfigureAwait(false);
            return reached ? body : null;
        }

        private static async Task<bool> UrlExistsAsync(HttpClient client, string url, CancellationToken ct)
        {
            try
            {
                using var head = new HttpRequestMessage(HttpMethod.Head, EdlCloudUrlSigner.Apply(url));
                using var headResponse = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (headResponse.IsSuccessStatusCode) return true;
            }
            catch { }
            try
            {
                using var response = await client.GetAsync(EdlCloudUrlSigner.Apply(url), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                return response.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Downloads, extracts and caches a cloud loader package under LocalAppData/VioletTool/qc_cache.
    /// Cache entries are revalidated with the server's ETag / Last-Modified / Content-Length.
    /// </summary>
    public static class EdlCloudDownloader
    {
        private const long MaxDownloadBytes = 512L * 1024 * 1024;

        public sealed class CacheMetadata
        {
            [JsonPropertyName("downloadUrl")] public string? DownloadUrl { get; set; }
            [JsonPropertyName("eTag")] public string? ETag { get; set; }
            [JsonPropertyName("lastModified")] public string? LastModified { get; set; }
            [JsonPropertyName("contentLength")] public long? ContentLength { get; set; }
        }

        public static string DefaultCacheRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VioletTool", "qc_cache");

        public static void ValidateDownloadUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps ||
                (!uri.Host.Equals(EdlCloudUrlSigner.Host, StringComparison.OrdinalIgnoreCase) &&
                 !uri.Host.EndsWith("." + EdlCloudUrlSigner.Host, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("云端引导下载地址仅允许 violettool.top 的 HTTPS 链接");
        }

        public static async Task<EdlCloudLoaderResult> ResolveAsync(
            EdlCloudLoaderEntry option,
            HttpClient client,
            string? cacheRoot = null,
            Action<double>? progress = null,
            CancellationToken ct = default)
        {
            ValidateDownloadUrl(option.DownloadUrl);
            var root = cacheRoot ?? DefaultCacheRoot;
            var safeName = SanitizeFileName(option.DisplayName);
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "loader";
            var itemDir = Path.Combine(root, safeName);
            var remoteFileName = SanitizeFileName(Uri.UnescapeDataString(Path.GetFileName(new Uri(option.DownloadUrl).AbsolutePath)));
            if (string.IsNullOrWhiteSpace(remoteFileName)) remoteFileName = "loader.bin";
            var downloadPath = Path.Combine(itemDir, remoteFileName);
            var extractDir = Path.Combine(itemDir, "extract");
            var metadataPath = Path.Combine(itemDir, "cache-metadata.json");

            var cached = TryResolveCached(option, downloadPath, extractDir);
            if (cached != null)
            {
                var state = await GetCacheStateAsync(client, option.DownloadUrl, metadataPath, ct).ConfigureAwait(false);
                if (state != "stale") return cached with { CacheDirectory = extractDir };
                try
                {
                    if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
                    if (File.Exists(downloadPath)) File.Delete(downloadPath);
                    if (File.Exists(metadataPath)) File.Delete(metadataPath);
                }
                catch { }
            }

            Directory.CreateDirectory(itemDir);
            var metadata = new CacheMetadata { DownloadUrl = option.DownloadUrl };
            using (var request = new HttpRequestMessage(HttpMethod.Get, EdlCloudUrlSigner.Apply(option.DownloadUrl)))
            {
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                if (total is > MaxDownloadBytes)
                    throw new InvalidOperationException($"云端引导包超过 {MaxDownloadBytes / 1024 / 1024} MB 上限，已拒绝下载");
                metadata.ETag = response.Headers.ETag?.Tag;
                metadata.LastModified = response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture);
                metadata.ContentLength = total;
                await using var remote = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var local = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[128 * 1024];
                long readBytes = 0;
                while (true)
                {
                    var read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    readBytes += read;
                    if (readBytes > MaxDownloadBytes)
                        throw new InvalidOperationException($"云端引导包超过 {MaxDownloadBytes / 1024 / 1024} MB 上限，已中止下载");
                    await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if (total is > 0) progress?.Invoke(readBytes * 100.0 / total.Value);
                }
                progress?.Invoke(100);
            }

            string[] files;
            if (Path.GetExtension(downloadPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
                Directory.CreateDirectory(extractDir);
                ZipFile.ExtractToDirectory(downloadPath, extractDir);
                files = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories);
            }
            else
            {
                files = new[] { downloadPath };
            }

            await File.WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(metadata), Encoding.UTF8, ct).ConfigureAwait(false);

            var located = EdlProgrammerLocator.Locate(files, option.RequiresOplusPackage);
            if (!located.Found)
                throw new InvalidOperationException("云端引导包中未找到 firehose/programmer 文件");
            if (option.RequiresOplusPackage)
            {
                if (string.IsNullOrWhiteSpace(located.DigestPath))
                    throw new InvalidOperationException("云端引导包中未找到 digest/design 文件");
                if (string.IsNullOrWhiteSpace(located.SignaturePath))
                    throw new InvalidOperationException("云端引导包中未找到 sign/sig 文件");
            }
            return new EdlCloudLoaderResult(
                located.ProgrammerPath,
                located.DigestPath,
                located.SignaturePath,
                extractDir,
                false);
        }

        private static EdlCloudLoaderResult? TryResolveCached(EdlCloudLoaderEntry option, string downloadPath, string extractDir)
        {
            string[] files;
            if (Path.GetExtension(downloadPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(extractDir)) return null;
                files = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories);
            }
            else
            {
                if (!File.Exists(downloadPath)) return null;
                files = new[] { downloadPath };
            }

            var located = EdlProgrammerLocator.Locate(files, option.RequiresOplusPackage);
            if (!located.Found) return null;
            if (option.RequiresOplusPackage &&
                (string.IsNullOrWhiteSpace(located.DigestPath) || string.IsNullOrWhiteSpace(located.SignaturePath)))
                return null;
            return new EdlCloudLoaderResult(
                located.ProgrammerPath,
                located.DigestPath,
                located.SignaturePath,
                extractDir,
                true);
        }

        private static async Task<string> GetCacheStateAsync(HttpClient client, string downloadUrl, string metadataPath, CancellationToken ct)
        {
            CacheMetadata? local;
            try
            {
                if (!File.Exists(metadataPath)) return "stale";
                local = JsonSerializer.Deserialize<CacheMetadata>(await File.ReadAllTextAsync(metadataPath, ct).ConfigureAwait(false));
                if (local == null || !string.Equals(local.DownloadUrl, downloadUrl, StringComparison.OrdinalIgnoreCase))
                    return "stale";
            }
            catch
            {
                return "stale";
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, EdlCloudUrlSigner.Apply(downloadUrl));
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return "unknown";

                var remoteETag = response.Headers.ETag?.Tag;
                var remoteModified = response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture);
                var remoteLength = response.Content.Headers.ContentLength;
                var comparable = false;
                if (!string.IsNullOrWhiteSpace(local.ETag) && !string.IsNullOrWhiteSpace(remoteETag))
                {
                    comparable = true;
                    if (!string.Equals(local.ETag, remoteETag, StringComparison.Ordinal)) return "stale";
                }
                if (!string.IsNullOrWhiteSpace(local.LastModified) && !string.IsNullOrWhiteSpace(remoteModified))
                {
                    comparable = true;
                    if (!string.Equals(local.LastModified, remoteModified, StringComparison.OrdinalIgnoreCase)) return "stale";
                }
                if (local.ContentLength.HasValue && remoteLength.HasValue)
                {
                    comparable = true;
                    if (local.ContentLength.Value != remoteLength.Value) return "stale";
                }
                return comparable ? "current" : "unknown";
            }
            catch
            {
                return "unknown";
            }
        }

        private static string SanitizeFileName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (var ch in name)
                sb.Append(Array.IndexOf(invalid, ch) >= 0 || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : ch);
            var sanitized = sb.ToString().Trim().TrimEnd('.');
            return sanitized.Length > 80 ? sanitized[..80] : sanitized;
        }
    }
}