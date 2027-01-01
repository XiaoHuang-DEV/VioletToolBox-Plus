using System;

namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Fail-closed validation for manually followed redirect chains in the runtime
    /// toolchain downloader. A redirect is accepted only when it keeps the HTTPS
    /// scheme and the same origin (host and port) as the request that started the
    /// chain; cross-host hops are additionally allowed only for the GitHub release
    /// asset CDN that github.com itself hands off to. Anything else is rejected
    /// outright instead of being continued. This is the Core-level counterpart of
    /// the bridge redirect policy; the Core layer must not depend on Bridge types.
    /// </summary>
    public static class ToolchainRedirectPolicy
    {
        /// <summary>Maximum number of redirect hops allowed before the chain is rejected.</summary>
        public const int MaxRedirectHops = 5;

        /// <summary>Returns whether the hop index (zero-based) is still inside the hop limit.</summary>
        public static bool IsRedirectHopAllowed(int hop) => hop < MaxRedirectHops;

        /// <summary>
        /// Resolves a Location header against the current URI and validates it against
        /// the original chain endpoint. Throws <see cref="ToolchainProvisionException"/>
        /// when the redirect leaves HTTPS or the allowed origin.
        /// </summary>
        public static Uri ResolveAndValidate(Uri original, Uri current, Uri? location)
        {
            if (location is null)
            {
                throw new ToolchainProvisionException("下载响应缺少 Location 跳转地址，已拒绝");
            }

            var resolved = location.IsAbsoluteUri ? location : new Uri(current, location);

            if (resolved.Scheme != Uri.UriSchemeHttps)
            {
                throw new ToolchainProvisionException(
                    $"下载链接重定向到非 HTTPS 协议（{resolved.Scheme}），已拒绝");
            }

            if (!SameOrigin(original, resolved) && !IsTrustedReleasePair(original, resolved))
            {
                throw new ToolchainProvisionException(
                    $"下载重定向更换来源: {Describe(original)} -> {Describe(resolved)}，已拒绝");
            }

            return resolved;
        }

        private static bool SameOrigin(Uri a, Uri b) =>
            string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
            GetPort(a) == GetPort(b);

        private static bool IsTrustedReleasePair(Uri original, Uri candidate) =>
            string.Equals(original.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(candidate.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase);

        private static int GetPort(Uri uri) =>
            uri.IsDefaultPort ? DefaultPort(uri.Scheme) : uri.Port;

        private static int DefaultPort(string scheme) =>
            scheme == Uri.UriSchemeHttps ? 443 : 80;

        private static string Describe(Uri uri) =>
            $"{uri.Scheme}://{uri.Host}:{GetPort(uri)}";
    }
}
