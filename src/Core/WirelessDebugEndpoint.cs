using System;
using System.Globalization;

namespace VioletToolBox.Core;

/// <summary>
/// Pure validation for the wired-to-wireless debug endpoint (<c>adb tcpip &lt;port&gt;</c>
/// then <c>adb connect &lt;ip&gt;:&lt;port&gt;</c>). Accepts <c>ip:port</c> or
/// <c>ip port</c>, checks an IPv4 address and a 1-65535 port; no process or network
/// access here so the rules can be unit-tested.
/// </summary>
public static class WirelessDebugEndpoint
{
    /// <summary>
    /// Parses and validates the user-entered endpoint. Returns false with a Chinese
    /// reason for empty input, malformed text, a non-IPv4 address or an out-of-range port.
    /// </summary>
    public static bool TryParse(string? input, out string ip, out int port, out string reason)
    {
        ip = string.Empty;
        port = 0;
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            reason = "请输入设备 IP 地址和端口";
            return false;
        }

        var text = input.Trim();
        var separatorIndex = text.IndexOf(':');
        if (separatorIndex < 0)
        {
            var spaceIndex = text.IndexOf(' ');
            if (spaceIndex < 0)
            {
                reason = "格式应为 IP:端口，例如 192.168.1.10:5555";
                return false;
            }

            separatorIndex = spaceIndex;
        }

        var candidateIp = text[..separatorIndex].Trim();
        var candidatePort = text[(separatorIndex + 1)..].Trim();

        if (!TryParseIpv4(candidateIp, out ip))
        {
            reason = "IP 地址格式无效，请输入 IPv4 地址，例如 192.168.1.10";
            return false;
        }

        if (!int.TryParse(candidatePort, NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
            || port < 1 || port > 65535)
        {
            reason = "端口必须是 1-65535 之间的数字";
            return false;
        }

        return true;
    }

    private static bool TryParseIpv4(string text, out string ip)
    {
        ip = string.Empty;
        var parts = text.Split('.');
        if (parts.Length != 4) return false;

        var octets = new string[4];
        for (var i = 0; i < 4; i++)
        {
            var part = parts[i];
            if (part.Length == 0 || part.Length > 3) return false;
            foreach (var ch in part)
            {
                if (ch is < '0' or > '9') return false;
            }

            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var octet)
                || octet > 255)
            {
                return false;
            }

            octets[i] = octet.ToString(CultureInfo.InvariantCulture);
        }

        ip = string.Join('.', octets);
        return true;
    }
}
