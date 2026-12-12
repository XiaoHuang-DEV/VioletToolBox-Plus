using System;
using System.Diagnostics;
using System.Text;

namespace VioletToolBox.Core
{
    /// <summary>
    /// Repoints the host DNS at public resolvers and flushes the resolver cache.
    /// Changing adapter settings requires elevation, so the work is handed to a
    /// separate elevated PowerShell process; the caller only sees the exit code.
    /// </summary>
    internal static class NetworkRepair
    {
        /// <summary>Confirm word the bridge gate expects before touching system settings.</summary>
        public const string ConfirmWord = "NETWORK-REPAIR";

        /// <summary>Resolvers written to every adapter that is up and physical.</summary>
        public static readonly string[] Servers = { "223.5.5.5", "1.1.1.1" };

        /// <summary>
        /// Elevated script. Only adapters that are up and not virtual are touched, so
        /// VPN / Hyper-V / WSL adapters keep their own configuration. Exit code 0 means
        /// every adapter was rewritten and the cache flushed.
        /// </summary>
        internal const string Script = """
            $ErrorActionPreference = 'Stop'
            try {
                $adapters = Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and -not $_.Virtual }
                if (-not $adapters) {
                    throw 'No connected physical network adapter was found.'
                }
                foreach ($adapter in $adapters) {
                    Set-DnsClientServerAddress -InterfaceIndex $adapter.ifIndex -ServerAddresses @('223.5.5.5', '1.1.1.1')
                }
                ipconfig /flushdns | Out-Null
                exit 0
            }
            catch {
                exit 1
            }
            """;

        /// <summary>
        /// PowerShell transports -EncodedCommand as UTF-16LE base64; keeping the
        /// encoding here means no quoting rules leak into the argument string.
        /// </summary>
        public static string EncodeScript()
        {
            return Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
        }

        /// <summary>Start info for the elevated helper; the UAC prompt is the only visible part.</summary>
        public static ProcessStartInfo CreateStartInfo()
        {
            return new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + EncodeScript(),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
        }
    }
}
