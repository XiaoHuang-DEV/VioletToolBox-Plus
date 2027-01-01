using System;
using System.Text.Json;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Fallback guard for upstream catalog responses. An empty body, non-JSON payload or
    /// upstream 5xx is translated into a Chinese structured error; the .NET JSON parser
    /// text and any raw upstream HTML/body are never propagated to the bridge caller.
    /// </summary>
    internal static class UpstreamCatalogGuard
    {
        /// <summary>Chinese fallback message when the upstream payload cannot be parsed as JSON.</summary>
        public const string ParseFailureMessage = "上游接口返回的数据无法解析，请稍后重试";

        /// <summary>Parses <paramref name="json"/> and wraps JSON/argument failures in a Chinese error.</summary>
        public static JsonDocument Parse(string? json)
        {
            try
            {
                return JsonDocument.Parse(json ?? string.Empty);
            }
            catch (JsonException)
            {
                throw new InvalidOperationException(ParseFailureMessage);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException(ParseFailureMessage);
            }
        }

        /// <summary>Builds a Chinese error for a non-success upstream HTTP status, without echoing the body.</summary>
        public static string StatusFailureMessage(int statusCode) =>
            $"上游接口返回错误（HTTP {statusCode}），请稍后重试";
    }
}
