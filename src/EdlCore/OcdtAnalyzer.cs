using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Local TDCO/OCDT image analyzer. Ported from the upstream ocdt_tool.py analyze
    /// flow and MainWindow.xaml.cs AnalyzeOcdtButton_Click (upstream project licensed
    /// GPL-3.0; see repository LICENSE). Pure in-memory parsing: no device access,
    /// no network, no file writes.
    /// </summary>
    public static class OcdtAnalyzer
    {
        internal static readonly byte[] GeyixueKey = Encoding.ASCII.GetBytes("geyixue");

        /// <summary>Known device model -> numeric Project ID table (kept in sync with the upstream package).</summary>
        public static readonly IReadOnlyDictionary<string, int> ProjectIdMap = new Dictionary<string, int>
        {
            // OnePlus
            {"LE2100", 20828}, {"LE2110", 19825}, {"PGKM10", 21861}, {"PHP110", 22823},
            {"PJE110", 23801}, {"PGZ110", 22801},
            // OPPO
            {"PDEM10", 19065}, {"PDEM30", 19066}, {"PDHM00", 19161}, {"PDPM00", 19015},
            {"PDRM00", 20135}, {"PDSM00", 20131}, {"PDYM20", 20001}, {"PECM20", 20041},
            {"PEDM00", 20061}, {"PEFM00", 20091}, {"PEHM00", 20121}, {"PELM00", 20151},
            {"PENM00", 20161}, {"PEQM00", 20181}, {"PESM10", 21091}, {"PEYM00", 21061},
            {"PFCM00", 21081}, {"PFGM00", 21041}, {"PFJM10", 21031}, {"PFTM20", 21102},
            {"PFVM10", 21037}, {"PGAM10", 21125}, {"PGBM10", 21127}, {"PGCM10", 4256},
            {"PGFM10", 21135}, {"PGJM10", 21143}, {"PHJ110", 22083}, {"PHM110", 22055},
            {"PJB110", 22087}, {"PJU110", 23054}, {"PJV110", 23081},
            // Realme
            {"RMX2117", 20613}, {"RMX3031", 20615}, {"RMX3370", 21619}, {"RMX3372", 21623},
            {"RMX3461", 21644}, {"RMX3560", 21641}, {"RMX3610", 22604}, {"RMX3823", 23603}
        };

        /// <summary>Legacy MTK devices that require a valid OSIG signature.</summary>
        internal static readonly IReadOnlyDictionary<string, int> MtkWithOsig = new Dictionary<string, int>
        {
            {"PDYM20", 20001}, {"PECM20", 20041}, {"PDSM00", 20131}, {"PELM00", 20151}, {"RMX2117", 20613}
        };

        private const long MinFileLength = 0x44;
        private const long MaxFileLength = 64L * 1024 * 1024;

        /// <summary>geyixue decrypt: ROR4 then XOR with the repeating 7-byte key.</summary>
        public static byte[] GeyixueDecrypt(byte[] data)
        {
            var result = new byte[data.Length];
            for (var i = 0; i < data.Length; i++)
            {
                var rotated = ((data[i] >> 4) | (data[i] << 4)) & 0xFF;
                result[i] = (byte)(rotated ^ GeyixueKey[i % GeyixueKey.Length]);
            }
            return result;
        }

        /// <summary>geyixue encrypt: XOR with the repeating key then ROL4.</summary>
        public static byte[] GeyixueEncrypt(byte[] data)
        {
            var result = new byte[data.Length];
            for (var i = 0; i < data.Length; i++)
            {
                var xored = data[i] ^ GeyixueKey[i % GeyixueKey.Length];
                result[i] = (byte)(((xored << 4) | (xored >> 4)) & 0xFF);
            }
            return result;
        }

        /// <summary>Structured TDCO/OCDT analysis result.</summary>
        public sealed record OcdtAnalysis(
            ushort Version,
            uint DataOffset,
            uint DataLength,
            int ProjectId1,
            int ProjectId2,
            int ProjectId3,
            bool ProjectIdsMatch,
            bool ProjectIdEmpty,
            string Variant,
            string FileType,
            string? MatchedDevice,
            bool MtkNeedsOsig,
            bool HasOsig,
            uint? OsigVersion,
            string OsigDeviceId,
            string OsigMd5,
            bool HasTdcoCopy,
            bool HasRsaSignature,
            bool HasBackupOsig)
        {
            public bool Valid => !ProjectIdEmpty;
        }

        /// <summary>
        /// Parses a TDCO/OCDT image buffer. Throws <see cref="InvalidDataException"/> on
        /// length, magic, or header offset/length violations; returns the structured
        /// analysis otherwise.
        /// </summary>
        public static OcdtAnalysis Analyze(byte[] data, long fileLength)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (fileLength < MinFileLength)
                throw new InvalidDataException("OCDT镜像长度不足，无法读取TDCO配置。");
            if (fileLength > MaxFileLength)
                throw new InvalidDataException("所选文件超过64MB，不符合OCDT镜像特征。");
            if (data.Length < MinFileLength)
                throw new InvalidDataException("OCDT镜像长度不足，无法读取TDCO配置。");

            var magic = Encoding.ASCII.GetString(data, 0, 4);
            if (!string.Equals(magic, "TDCO", StringComparison.Ordinal))
                throw new InvalidDataException("无文件头，项目号为空，无效的OCDT。");

            var version = BitConverter.ToUInt16(data, 4);
            var dataOffset = BitConverter.ToUInt32(data, 8);
            var dataLength = BitConverter.ToUInt32(data, 12);
            var configEnd = (ulong)dataOffset + dataLength;
            if (dataOffset > (ulong)data.LongLength || configEnd > (ulong)data.LongLength)
                throw new InvalidDataException("TDCO配置偏移或长度超出文件范围。");

            var encryptedConfig = new byte[52];
            Buffer.BlockCopy(data, 0x10, encryptedConfig, 0, encryptedConfig.Length);
            var decryptedConfig = GeyixueDecrypt(encryptedConfig);

            var projId1 = decryptedConfig[0] | (decryptedConfig[1] << 8);
            var projId2 = decryptedConfig[4] | (decryptedConfig[5] << 8);
            var projId3 = decryptedConfig[8] | (decryptedConfig[9] << 8);
            var configAreaBlank = encryptedConfig.All(v => v == 0x00) || encryptedConfig.All(v => v == 0xFF);
            var projectIdEmpty = configAreaBlank || (projId1 == 0 && projId2 == 0 && projId3 == 0);
            var projectIdsMatch = projId1 == projId2 && projId1 == projId3;

            var variant = "standard";
            if (decryptedConfig[2] == 0x02)
            {
                variant = "fill02";
            }
            else if (decryptedConfig.Skip(22).Any(v => v != 0) &&
                     decryptedConfig.Skip(22).Take(GeyixueKey.Length).SequenceEqual(GeyixueKey))
            {
                variant = "geyixue_fill";
            }
            if (!projectIdsMatch)
            {
                variant = "mixed_projid";
            }

            var is8Mb = fileLength > 1024 * 1024;
            var hasOsig = data.LongLength >= 0x1200 &&
                           Encoding.ASCII.GetString(data, 0x1000, 4) == "OSIG";
            uint? osigVersion = hasOsig ? BitConverter.ToUInt32(data, 0x1004) : null;
            var fileType = is8Mb
                ? hasOsig ? "8MB MTK + OSIG" : "8MB MTK（无OSIG）"
                : "128KB 高通";

            string? matchedDevice = null;
            var mtkNeedsOsig = false;
            foreach (var kv in ProjectIdMap)
            {
                if (kv.Value != projId1) continue;
                matchedDevice = kv.Key;
                mtkNeedsOsig = MtkWithOsig.ContainsKey(kv.Key);
                break;
            }

            var osigDeviceId = "";
            var osigMd5 = "";
            var hasTdcoCopy = false;
            var hasRsaSignature = false;
            var hasBackupOsig = false;
            if (hasOsig)
            {
                var deviceId = new byte[16];
                Buffer.BlockCopy(data, 0x1010, deviceId, 0, deviceId.Length);
                osigDeviceId = Convert.ToHexString(deviceId).ToLowerInvariant();

                var md5Bytes = new byte[32];
                Buffer.BlockCopy(data, 0x1020, md5Bytes, 0, md5Bytes.Length);
                var md5Text = Encoding.ASCII.GetString(md5Bytes).TrimEnd('\0');
                osigMd5 = md5Text.All(c => c >= 32 && c <= 126) && !string.IsNullOrWhiteSpace(md5Text)
                    ? md5Text
                    : Convert.ToHexString(md5Bytes).ToLowerInvariant();

                var tdcoCopy = new byte[0x44];
                Buffer.BlockCopy(data, 0x1040, tdcoCopy, 0, tdcoCopy.Length);
                hasTdcoCopy = tdcoCopy.Any(v => v != 0);

                var signature = new byte[0x100];
                Buffer.BlockCopy(data, 0x1100, signature, 0, signature.Length);
                hasRsaSignature = signature.Any(v => v != 0);

                hasBackupOsig = data.LongLength >= 0x2200 &&
                                Encoding.ASCII.GetString(data, 0x2000, 4) == "OSIG";
            }

            return new OcdtAnalysis(
                version, dataOffset, dataLength,
                projId1, projId2, projId3,
                projectIdsMatch, projectIdEmpty,
                variant, fileType,
                matchedDevice, mtkNeedsOsig,
                hasOsig, osigVersion,
                osigDeviceId, osigMd5,
                hasTdcoCopy, hasRsaSignature, hasBackupOsig);
        }
    }
}
