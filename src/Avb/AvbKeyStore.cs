using System;
using System.IO;
using System.Security.Cryptography;

namespace WpfApp1.Avb
{
    /// <summary>
    /// Loads and validates AVB RSA private keys. Release builds do not bundle any
    /// private key: the AOSP testkeys live only under <c>tests/fixtures/avb/</c>
    /// for unit tests. A missing file, malformed PEM armor, unsupported PKCS#8
    /// DER container, or a modulus that does not match the expected bit length is
    /// rejected outright; signing never falls back to an empty or unvalidated key.
    /// </summary>
    public static class AvbKeyStore
    {
        public const int Rsa4096Bits = 4096;
        public const int Rsa2048Bits = 2048;

        public const string Rsa4096FileName = "testkey_rsa4096.pem";
        public const string Rsa2048FileName = "testkey_rsa2048.pem";

        private const string RsaPrivateKeyArmor = "-----BEGIN RSA PRIVATE KEY-----";
        private const string Pkcs8PrivateKeyArmor = "-----BEGIN PRIVATE KEY-----";

        /// <summary>
        /// Message raised when no bundled testkey directory can be resolved: the
        /// release package intentionally ships no AOSP test private key.
        /// </summary>
        public const string MissingBundledKeyMessage =
            "本发布包不随附 AOSP 测试私钥，请自选 vbmeta 签名密钥文件（.pem/.pk8）。";

        /// <summary>
        /// Ordered candidate roots for the legacy bundled PEM directory: published
        /// layout first, then the dev-layout <c>vendor/tools/pem</c> under the base
        /// directory, then an upward parent walk so a source checkout resolves.
        /// </summary>
        public static string[] CandidatePemRoots(string? baseDirectory)
        {
            var baseDir = baseDirectory ?? AppContext.BaseDirectory;
            var roots = new System.Collections.Generic.List<string>
            {
                Path.Combine(baseDir, "Tools", "pem"),
                Path.Combine(baseDir, "tools", "pem"),
                Path.Combine(baseDir, "vendor", "tools", "pem"),
            };

            var dir = new DirectoryInfo(baseDir);
            for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                roots.Add(Path.Combine(dir.FullName, "vendor", "tools", "pem"));
                roots.Add(Path.Combine(dir.FullName, "Tools", "pem"));
            }

            return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>Finds an existing legacy PEM root; throws naming the searched candidates.</summary>
        public static string ResolvePemRoot(string? baseDirectory)
        {
            foreach (var root in CandidatePemRoots(baseDirectory))
            {
                if (Directory.Exists(root)) return root;
            }

            throw new DirectoryNotFoundException(MissingBundledKeyMessage);
        }

        /// <summary>
        /// Resolves one legacy testkey file by name inside the resolved PEM root and
        /// validates it through <see cref="LoadPrivateKey(string, int)"/>.
        /// </summary>
        public static RSA LoadTestKey(string pemRoot, string fileName, int expectedBits)
        {
            var path = Path.Combine(pemRoot, fileName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(MissingBundledKeyMessage, path);
            }

            return LoadPrivateKey(path, expectedBits);
        }

        /// <summary>
        /// Validates the PEM armor or PKCS#8 DER container, imports the RSA private
        /// key, and checks the modulus bit length against <paramref name="expectedBits"/>
        /// when it is greater than zero. Throws on every rejection; never returns a
        /// key that was not fully validated. The caller owns the returned
        /// <see cref="RSA"/> and must dispose it.
        /// </summary>
        public static RSA LoadPrivateKey(string pemPath, int expectedBits)
        {
            if (string.IsNullOrWhiteSpace(pemPath))
                throw new ArgumentException("缺少 PEM 私钥路径。", nameof(pemPath));
            if (!File.Exists(pemPath))
                throw new FileNotFoundException("未找到 AVB 私钥文件。", pemPath);

            var bytes = File.ReadAllBytes(pemPath);
            var text = System.Text.Encoding.ASCII.GetString(bytes);

            RSA? rsa = null;
            try
            {
                if (text.Contains(RsaPrivateKeyArmor, StringComparison.Ordinal) ||
                    text.Contains(Pkcs8PrivateKeyArmor, StringComparison.Ordinal))
                {
                    rsa = RSA.Create();
                    rsa.ImportFromPem(text);
                }
                else
                {
                    throw new InvalidDataException(
                        $"私钥格式不支持（{Path.GetFileName(pemPath)}）：仅接受 PEM 装甲的 RSA/PKCS#8 私钥（.pem）；原始 DER .pk8 请先转为 PEM。");
                }
            }
            catch (Exception ex)
            {
                rsa?.Dispose();
                throw new InvalidDataException($"私钥解析失败（{Path.GetFileName(pemPath)}）：{ex.Message}", ex);
            }

            var actualBits = rsa.KeySize;
            if (expectedBits > 0 && actualBits != expectedBits)
            {
                rsa.Dispose();
                throw new InvalidDataException(
                    $"AVB 私钥位数不符：期望 {expectedBits} 位，实际 {actualBits} 位（{Path.GetFileName(pemPath)}），已拒绝。");
            }

            return rsa;
        }
    }
}
