using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Local TDCO/OCDT image generator. Ported from the upstream ocdt_tool.py
    /// generate_8mb_ocdt / generate_128kb_ocdt / generate_ocdt_config flow and
    /// MainWindow.xaml.cs GenerateOcdtButton_Click (upstream project licensed
    /// GPL-3.0; see repository LICENSE). Pure byte-level construction: no device
    /// access, no network; the caller owns file writes through BridgePathPolicy.
    /// </summary>
    public static class OcdtGenerator
    {
        /// <summary>
        /// Per-string-Project-ID special config templates (hex), kept in sync with the
        /// upstream PROJECT_ID_MAP / SPECIAL_CONFIG_DB region.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> SpecialConfigDb =
            new Dictionary<string, string>
            {
                // OnePlus
                {"LE2100", "34528253080000000082530800000000000000000000000000000000000000000000000000000000000000000000"},
                {"LE2110", "314D4A5308000000314D4A5308000000314D4A530800000000000000000000000000000000000000000000000000"},
                {"PGKM10", "65551E550800000065551E550800000065551E550800000000000000000000000000000000000000000000000000"},
                {"PHP110", "37592455080000003759245508000000375924550800000000000000000000000000000000000000000000000000"},
                {"PJE110", "795C2E5508000000795C2E5508000000795C2E550800000000000000000000000000000000000000000000000000"},
                {"PGZ110", "01592455080000000159245508000000015924550800000000000000000000000000000000000000000000000000"},
                // OPPO
                {"PDEM10", "114A4A5308000000114A4A5308000000114A4A530800000000000000000000000000000000000000000000000000"},
                {"PDEM30", "124A4A5308000000124A4A5308000000124A4A530800000000000000000000000000000000000000000000000000"},
                {"PDHM00", "614A4B5308000000614A4B5308000000614A4B530800000000000000000000000000000000000000000000000000"},
                {"PDPM00", "67494A530800000067494A530800000067494A530800000000000000000000000000000000000000000000000000"},
                {"PDRM00", "274E4E5308000000274E4E5308000000274E4E530800000000000000000000000000000000000000000000000000"},
                {"PDSM00", "634E4E5308000000634E4E5308000000634E4E530800000000000000000000000000000000000000000000000000"},
                {"PDYM20", "114E4E5308000000114E4E5308000000114E4E530800000000000000000000000000000000000000000000000000"},
                {"PECM20", "294E4E5308000000294E4E5308000000294E4E530800000000000000000000000000000000000000000000000000"},
                {"PEDM00", "3D4E4E53080000003D4E4E53080000003D4E4E530800000000000000000000000000000000000000000000000000"},
                {"PEFM00", "654E4E5308000000654E4E5308000000654E4E530800000000000000000000000000000000000000000000000000"},
                {"PEHM00", "794E4E5308000000794E4E5308000000794E4E530800000000000000000000000000000000000000000000000000"},
                {"PELM00", "674E4E5308000000674E4E5308000000674E4E530800000000000000000000000000000000000000000000000000"},
                {"PENM00", "714E4E5308000000714E4E5308000000714E4E530800000000000000000000000000000000000000000000000000"},
                {"PEQM00", "894E4E5308000000894E4E5308000000894E4E530800000000000000000000000000000000000000000000000000"},
                {"PESM10", "65504E530800000065504E530800000065504E530800000000000000000000000000000000000000000000000000"},
                {"PEYM00", "654E4E5308000000654E4E5308000000654E4E530800000000000000000000000000000000000000000000000000"},
                {"PFCM00", "614E4E5308000000614E4E5308000000614E4E530800000000000000000000000000000000000000000000000000"},
                {"PFGM00", "294E4E5308000000294E4E5308000000294E4E530800000000000000000000000000000000000000000000000000"},
                {"PFJM10", "194E4E5308000000194E4E5308000000194E4E530800000000000000000000000000000000000000000000000000"},
                {"PFTM20", "424E4E5308000000424E4E5308000000424E4E530800000000000000000000000000000000000000000000000000"},
                {"PFVM10", "254E4E5308000000254E4E5308000000254E4E530800000000000000000000000000000000000000000000000000"},
                {"PGAM10", "81514E530800000081514E530800000081514E530800000000000000000000000000000000000000000000000000"},
                {"PGBM10", "87514E530800000087514E530800000087514E530800000000000000000000000000000000000000000000000000"},
                {"PGCM10", "00101111080000000010111108000000001011110800000000000000000000000000000000000000000000000000"},
                {"PGFM10", "27524E530800000027524E530800000027524E530800000000000000000000000000000000000000000000000000"},
                {"PGJM10", "37524E530800000037524E530800000037524E530800000000000000000000000000000000000000000000000000"},
                {"PHJ110", "63564E530800000063564E530800000063564E530800000000000000000000000000000000000000000000000000"},
                {"PHM110", "57554E530800000057554E530800000057554E530800000000000000000000000000000000000000000000000000"},
                {"PJB110", "67564E530800000067564E530800000067564E530800000000000000000000000000000000000000000000000000"},
                {"PJU110", "525A4E5308000000525A4E5308000000525A4E530800000000000000000000000000000000000000000000000000"},
                {"PJV110", "715C4E5308000000715C4E5308000000715C4E530800000000000000000000000000000000000000000000000000"},
                // Realme
                {"RMX2117", "65504B530800000065504B530800000065504B530800000000000000000000000000000000000000000000000000"},
                {"RMX3031", "69504B530800000069504B530800000069504B530800000000000000000000000000000000000000000000000000"},
                {"RMX3370", "33544B530800000033544B530800000033544B530800000000000000000000000000000000000000000000000000"},
                {"RMX3372", "37544B530800000037544B530800000037544B530800000000000000000000000000000000000000000000000000"},
                {"RMX3461", "5C544B53080000005C544B53080000005C544B530800000000000000000000000000000000000000000000000000"},
                {"RMX3560", "49544B530800000049544B530800000049544B530800000000000000000000000000000000000000000000000000"},
                {"RMX3610", "6C594B53080000006C594B53080000006C594B530800000000000000000000000000000000000000000000000000"},
                {"RMX3823", "635C4B5308000000635C4B5308000000635C4B530800000000000000000000000000000000000000000000000000"}
            };

        /// <summary>
        /// Builds the 52-byte geyixue-encrypted config block for a numeric Project ID.
        /// </summary>
        public static byte[] BuildConfig(int projIdNum, string? strId, string variant)
        {
            byte[] config;
            if (!string.IsNullOrWhiteSpace(strId) && SpecialConfigDb.TryGetValue(strId, out var specialHex))
            {
                config = HexStringToByteArray(specialHex);
            }
            else if (variant == "mixed_projid")
            {
                var match = OcdtAnalyzer.ProjectIdMap.FirstOrDefault(kv => kv.Value == projIdNum);
                config = match.Key != null && SpecialConfigDb.TryGetValue(match.Key, out var mixedHex)
                    ? HexStringToByteArray(mixedHex)
                    : new byte[52];
            }
            else
            {
                config = new byte[52];
                config[0] = (byte)(projIdNum & 0xFF);
                config[1] = (byte)((projIdNum >> 8) & 0xFF);
                config[4] = (byte)(projIdNum & 0xFF);
                config[5] = (byte)((projIdNum >> 8) & 0xFF);
                config[8] = (byte)(projIdNum & 0xFF);
                config[9] = (byte)((projIdNum >> 8) & 0xFF);

                if (variant == "fill02")
                {
                    config[2] = 0x02;
                    config[6] = 0x02;
                    config[10] = 0x02;
                }
                else if (variant == "geyixue_fill")
                {
                    for (var i = 22; i < 52; i++)
                        config[i] = OcdtAnalyzer.GeyixueKey[i % OcdtAnalyzer.GeyixueKey.Length];
                }
            }

            return OcdtAnalyzer.GeyixueEncrypt(config);
        }

        /// <summary>Builds an 8MB MTK OCDT image.</summary>
        public static byte[] Build8Mb(int projIdNum, string variant, string? strId, byte[]? osigBackup)
        {
            var data = new byte[8 * 1024 * 1024];

            // TDCO header.
            Encoding.ASCII.GetBytes("TDCO", 0, 4, data, 0);
            BitConverter.GetBytes((ushort)0x0001).CopyTo(data, 4);
            BitConverter.GetBytes((ushort)0x0000).CopyTo(data, 6);
            BitConverter.GetBytes(0x10u).CopyTo(data, 8);
            BitConverter.GetBytes(0x34u).CopyTo(data, 12);

            // Config block.
            var config = BuildConfig(projIdNum, strId, variant);
            Buffer.BlockCopy(config, 0, data, 0x10, config.Length);

            // Legacy MTK devices need an OSIG block at 0x1000.
            var needsOsig =
                (!string.IsNullOrWhiteSpace(strId) && OcdtAnalyzer.MtkWithOsig.ContainsKey(strId)) ||
                OcdtAnalyzer.MtkWithOsig.Values.Contains(projIdNum);
            if (needsOsig)
            {
                if (osigBackup != null && osigBackup.Length >= 0x1200)
                {
                    Buffer.BlockCopy(osigBackup, 0x1000, data, 0x1000, 0x200);
                }
                else
                {
                    var osigBlock = new byte[0x200];
                    Encoding.ASCII.GetBytes("OSIG", 0, 4, osigBlock, 0);
                    BitConverter.GetBytes(0u).CopyTo(osigBlock, 4);
                    var deviceId = HexStringToByteArray("30000000000000000000000000000000");
                    Buffer.BlockCopy(deviceId, 0, osigBlock, 0x10, deviceId.Length);
                    Buffer.BlockCopy(osigBlock, 0, data, 0x1000, osigBlock.Length);
                }
            }

            return data;
        }

        /// <summary>Builds a 128KB Qualcomm OCDT image.</summary>
        public static byte[] Build128Kb(int projIdNum, string variant, byte[]? osigData)
        {
            var data = new byte[128 * 1024];

            // TDCO header.
            Encoding.ASCII.GetBytes("TDCO", 0, 4, data, 0);
            BitConverter.GetBytes((ushort)0x0001).CopyTo(data, 4);
            BitConverter.GetBytes((ushort)0x0000).CopyTo(data, 6);
            BitConverter.GetBytes(0x10u).CopyTo(data, 8);
            BitConverter.GetBytes(0x34u).CopyTo(data, 12);

            // Config block.
            var config = BuildConfig(projIdNum, null, variant);
            Buffer.BlockCopy(config, 0, data, 0x10, config.Length);

            // OSIG block, copied to 0x1000 and 0x2000.
            var osigBlock = new byte[512];
            if (osigData != null && osigData.Length > 0)
            {
                var copy = Math.Min(osigData.Length, 512);
                Buffer.BlockCopy(osigData, 0, osigBlock, 0, copy);
            }
            else
            {
                Encoding.ASCII.GetBytes("OSIG", 0, 4, osigBlock, 0);
                var deviceId = HexStringToByteArray("30000000000000000000000000000000");
                Buffer.BlockCopy(deviceId, 0, osigBlock, 0x10, deviceId.Length);
                Encoding.ASCII.GetBytes("TDCO", 0, 4, osigBlock, 0x50);
                BitConverter.GetBytes(0x0001u).CopyTo(osigBlock, 0x54);
                BitConverter.GetBytes(0x10u).CopyTo(osigBlock, 0x58);
                BitConverter.GetBytes(0x34u).CopyTo(osigBlock, 0x5C);
            }

            Buffer.BlockCopy(osigBlock, 0, data, 0x1000, osigBlock.Length);
            Buffer.BlockCopy(osigBlock, 0, data, 0x2000, osigBlock.Length);

            return data;
        }

        internal static byte[] HexStringToByteArray(string hex)
        {
            var clean = hex.Replace(" ", "");
            var bytes = new byte[clean.Length / 2];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }
    }
}
