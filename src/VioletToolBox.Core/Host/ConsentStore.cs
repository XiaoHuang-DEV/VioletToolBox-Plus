using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace VioletToolBox.Core.Host
{
    /// <summary>
    /// Versioned, per-user record of the liability disclaimer. The GUI writes it
    /// after acceptance; headless MCP stdio starts only when it is present.
    /// </summary>
    public static class ConsentStore
    {
        // Bump this when the disclaimer text changes so old consent cannot
        // silently authorize a materially different agreement.
        public const string TermsVersion = "2026-11-21.1";

        private static string StateDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VioletToolBox");

        private static string StatePath => Path.Combine(StateDirectory, "consent.json");

        public static bool IsAccepted()
        {
            try
            {
                if (!File.Exists(StatePath)) return false;
                using var doc = JsonDocument.Parse(File.ReadAllText(StatePath, Encoding.UTF8));
                var root = doc.RootElement;
                return root.TryGetProperty("accepted", out var accepted) &&
                       accepted.ValueKind == JsonValueKind.True &&
                       root.TryGetProperty("termsVersion", out var version) &&
                       version.ValueKind == JsonValueKind.String &&
                       string.Equals(version.GetString(), TermsVersion, StringComparison.Ordinal);
            }
            catch
            {
                // A damaged or unreadable record is treated as no consent.
                return false;
            }
        }

        public static bool TryAccept()
        {
            try
            {
                Directory.CreateDirectory(StateDirectory);
                var payload = JsonSerializer.Serialize(new
                {
                    accepted = true,
                    termsVersion = TermsVersion,
                    acceptedAt = DateTimeOffset.Now.ToString("O")
                });
                var tempPath = StatePath + ".tmp";
                File.WriteAllText(tempPath, payload, Encoding.UTF8);
                File.Move(tempPath, StatePath, true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
