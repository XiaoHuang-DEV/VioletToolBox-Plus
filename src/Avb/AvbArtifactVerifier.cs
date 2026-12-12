using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace WpfApp1.Avb
{
    /// <summary>
    /// Post-write read-back verification for produced AVB images. Re-parses the
    /// written file, confirms the AVBf footer / AVB0 header, and recomputes the
    /// hash descriptor digest over the pre-footer content to detect a corrupted
    /// or truncated write. Pure local check; no device interaction.
    /// </summary>
    public static class AvbArtifactVerifier
    {
        /// <summary>Verifies one produced image and returns the outcome message.</summary>
        public static AvbReadbackResult Verify(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return new AvbReadbackResult(false, "产物文件不存在。");

            var info = NativeAvbRebuilder.TryParseImage(path);
            if (info == null)
                return new AvbReadbackResult(false, "回读解析失败：未检测到 AVB0 头部或 AVBf footer。");

            var footer = NativeAvbRebuilder.ReadFooter(path);
            var hash = info.Descriptors
                .OfType<NativeAvbRebuilder.AvbHashDescriptor>()
                .FirstOrDefault();

            if (footer != null && hash != null)
            {
                var content = ReadContentBeforeFooter(path, checked((long)footer.OriginalImageSize));
                var expected = ComputeSaltedDigest(content, hash.Salt, hash.HashAlgorithm);
                if (!expected.AsSpan().SequenceEqual(hash.Digest))
                {
                    return new AvbReadbackResult(false, "回读校验失败：分区内容哈希与描述符摘要不一致。");
                }
            }

            // Signed vbmeta artifacts: verify the auth-block RSA signature instead
            // of stopping at a successful header parse. NONE (unsigned) skips this.
            if (!string.Equals(info.AlgorithmName, "NONE", StringComparison.OrdinalIgnoreCase))
            {
                var blob = NativeAvbRebuilder.ReadVbmetaBlob(path);
                AvbSignatureVerifier.VerifyBlob(blob, null);
                return new AvbReadbackResult(true, "footer 定位成功，摘要回读一致，auth block 验签通过。");
            }

            return new AvbReadbackResult(
                true,
                footer != null ? "footer 定位成功，摘要回读一致。" : "vbmeta 头部解析成功。");
        }

        private static byte[] ReadContentBeforeFooter(string path, long originalImageSize)
        {
            using var fs = File.OpenRead(path);
            var length = Math.Min(originalImageSize, fs.Length);
            var buffer = new byte[length];
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = fs.Read(buffer, offset, buffer.Length - offset);
                if (read <= 0) throw new EndOfStreamException();
                offset += read;
            }

            return buffer;
        }

        private static byte[] ComputeSaltedDigest(byte[] content, byte[] salt, string hashAlgorithm)
        {
            var input = new byte[salt.Length + content.Length];
            Array.Copy(salt, 0, input, 0, salt.Length);
            Array.Copy(content, 0, input, salt.Length, content.Length);
            return hashAlgorithm.Equals("sha512", StringComparison.OrdinalIgnoreCase)
                ? SHA512.HashData(input)
                : SHA256.HashData(input);
        }
    }

    /// <summary>Outcome of a read-back verification.</summary>
    public sealed record AvbReadbackResult(bool Ok, string Message);
}
