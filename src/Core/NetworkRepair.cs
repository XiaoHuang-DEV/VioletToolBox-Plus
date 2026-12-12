using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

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

        /// <summary>How long to wait for the user to answer the UAC prompt.</summary>
        public static readonly TimeSpan ElevationTimeout = TimeSpan.FromMinutes(3);

        /// <summary>Domain used to prove the new resolvers actually answer.</summary>
        public const string ProbeHost = "violettool.top";

        /// <summary>
        /// Resolves <see cref="ProbeHost"/> through the system resolver now that the
        /// adapters changed. Null means the lookup failed, timed out, or the machine is
        /// simply offline; the DNS change itself may still be in place.
        /// </summary>
        public static async Task<string?> ProbeAsync(TimeSpan timeout)
        {
            var lookup = Dns.GetHostAddressesAsync(ProbeHost);
            var finished = await Task.WhenAny(lookup, Task.Delay(timeout)).ConfigureAwait(false);
            if (finished != lookup)
            {
                return null;
            }

            try
            {
                var addresses = await lookup.ConfigureAwait(false);
                return addresses.Length == 0
                    ? null
                    : string.Join(", ", addresses.Select(a => a.ToString()).Distinct());
            }
            catch (SocketException)
            {
                return null;
            }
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
