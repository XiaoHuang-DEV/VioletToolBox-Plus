using System;
using System.Collections.Generic;
using System.Text.Json;

namespace WpfApp1.Rom
{
    /// <summary>
    /// Read-only snapshot of one Lenovo flashing package entry, parsed from the
    /// <c>getPadFlashingMachine</c> response. Field names follow the upstream
    /// <c>LenovoPackageInfo</c> model (RomDownload.cs:1130-1144).
    /// </summary>
    internal sealed class LenovoPackageEntry
    {
        public string ProductName { get; set; } = string.Empty;
        public string MarketName { get; set; } = string.Empty;
        public string LatestVersion { get; set; } = string.Empty;
        public string ServerVersionName { get; set; } = string.Empty;
        public string Platform { get; set; } = string.Empty;
        public string FlashingMethod { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public string Mtm { get; set; } = string.Empty;
    }

    /// <summary>
    /// Pure Lenovo package selection and preset data, ported from upstream
    /// <c>RomDownload.cs</c>: the MTM preset map (:59-66), the archive password
    /// constant (:58) and <c>PickLenovoPackageByMtm</c> (:1156-1170).
    /// </summary>
    internal static class LenovoPackageMatcher
    {
        /// <summary>
        /// Archive password the vendor publishes alongside every Lenovo tablet package
        /// (upstream constant, surfaced in the query summary at :1306). It unlocks the
        /// downloaded firmware archive and is shown to the user on purpose; it is not
        /// an account, service or per-user credential.
        /// </summary>
        public const string PackagePassword = "FC(fv:SknR";

        /// <summary>Preset tablet model name -> MTM, case-insensitive (:59-66).</summary>
        public static readonly IReadOnlyDictionary<string, string> PresetMtmMap =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Y700二代"] = "ZACW0006CN",
                ["Y700三代"] = "ZAEF0029CN",
                ["Y700四代"] = "ZAG40005CN",
                ["Y700五代"] = "ZAH20097CN"
            };

        /// <summary>Resolves a preset display name to its MTM; falls back to the raw value.</summary>
        public static string ResolvePresetMtm(string? presetName)
        {
            var name = Clean(presetName);
            return PresetMtmMap.TryGetValue(name, out var mapped) ? mapped : name;
        }

        /// <summary>
        /// Matches the requested MTM against the comma-separated MTM blob of every
        /// package entry (case-insensitive). Returns the first matching entry, or the
        /// first entry as fallback when nothing matches. Returns null for a non-array
        /// element or an empty list.
        /// </summary>
        public static LenovoPackageEntry? PickByMtm(JsonElement packagesEl, string? mtm)
        {
            if (packagesEl.ValueKind != JsonValueKind.Array) return null;

            var normalizedMtm = Clean(mtm).ToUpperInvariant();
            LenovoPackageEntry? fallback = null;

            foreach (var item in packagesEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var parsed = Parse(item);
                fallback ??= parsed;

                var mtmBlob = Clean(TryGetStringAny(item, "mtm", "MTM"));
                var mtmList = mtmBlob.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant());
                if (normalizedMtm.Length > 0 && mtmList.Contains(normalizedMtm))
                {
                    parsed.Mtm = normalizedMtm;
                    return parsed;
                }
            }

            return fallback;
        }

        /// <summary>Parses one package object without matching against a query MTM.</summary>
        public static LenovoPackageEntry Parse(JsonElement el)
        {
            return new LenovoPackageEntry
            {
                ProductName = Clean(TryGetStringAny(el, "product_name", "productName")),
                MarketName = Clean(TryGetStringAny(el, "market_name", "marketName")),
                LatestVersion = Clean(TryGetStringAny(el, "latest_version", "latestVersion")),
                ServerVersionName = Clean(TryGetStringAny(el, "server_version_name", "serverVersionName")),
                Platform = Clean(TryGetStringAny(el, "platform")),
                FlashingMethod = Clean(TryGetStringAny(el, "flashing_machine_method", "flashingMachineMethod")),
                DownloadUrl = Clean(TryGetStringAny(el, "download_url", "downloadUrl")),
                Mtm = Clean(TryGetStringAny(el, "mtm", "MTM"))
            };
        }

        private static string TryGetStringAny(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (el.ValueKind == JsonValueKind.Object &&
                    el.TryGetProperty(name, out var prop) &&
                    prop.ValueKind == JsonValueKind.String)
                {
                    return prop.GetString() ?? string.Empty;
                }
            }
            return string.Empty;
        }

        private static string Clean(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return value.Trim().Trim('`', '"', '\'', ' ').Trim();
        }
    }
}
