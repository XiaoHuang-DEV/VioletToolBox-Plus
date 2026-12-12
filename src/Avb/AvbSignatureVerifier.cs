using System;
using System.Security.Cryptography;
using WpfApp1.Avb;

namespace WpfApp1.Avb
{
    /// <summary>
    /// Real RSA signature verification for a produced vbmeta blob. Recomputes the
    /// signed-data digest over header + auxiliary block and checks the auth-block
    /// signature with RSA.VerifyHash (PKCS#1 v1.5; SHA-256/SHA-512 per algorithm).
    /// A mismatch throws instead of reporting a structural-only pass.
    /// </summary>
    internal static class AvbSignatureVerifier
    {
        private const int VbmetaHeaderSize = 256;

        /// <summary>
        /// Verifies the auth-block signature of a vbmeta blob. When
        /// <paramref name="expectedPublic"/> is supplied it must match the signing
        /// key; otherwise the public key embedded in the auxiliary block is used.
        /// AlgorithmType 0 (NONE, unsigned) has no signature to check.
        /// </summary>
        public static void VerifyBlob(byte[] vbmetaBlob, RSAParameters? expectedPublic)
        {
            if (vbmetaBlob == null || vbmetaBlob.Length < VbmetaHeaderSize)
            {
                throw new InvalidDataException("auth block 验签失败：vbmeta 内容不足一个 AVB0 头部。");
            }

            var header = NativeAvbRebuilder.AvbVbmetaHeader.Parse(vbmetaBlob.AsSpan(0, VbmetaHeaderSize));
            if (header.AlgorithmType == 0)
            {
                return;
            }

            var alg = NativeAvbRebuilder.AlgorithmSpec.FromType(header.AlgorithmType);
            var authBase = checked(VbmetaHeaderSize + (int)header.AuthenticationDataBlockSize);
            var auxBase = checked(authBase + (int)header.AuxiliaryDataBlockSize);
            if (auxBase > vbmetaBlob.Length)
            {
                throw new InvalidDataException("auth block 验签失败：辅助块超出 vbmeta 长度。");
            }

            var signedData = new byte[VbmetaHeaderSize + (int)header.AuxiliaryDataBlockSize];
            Buffer.BlockCopy(vbmetaBlob, 0, signedData, 0, VbmetaHeaderSize);
            Buffer.BlockCopy(vbmetaBlob, authBase, signedData, VbmetaHeaderSize, (int)header.AuxiliaryDataBlockSize);

            var digest = alg.HashName.Equals("sha512", StringComparison.OrdinalIgnoreCase)
                ? SHA512.HashData(signedData)
                : SHA256.HashData(signedData);

            var sigOffset = checked((int)header.SignatureOffset);
            var sigSize = checked((int)header.SignatureSize);
            if (sigOffset + sigSize > (int)header.AuthenticationDataBlockSize)
            {
                throw new InvalidDataException("auth block 验签失败：签名区域越界。");
            }

            var signature = new byte[sigSize];
            Buffer.BlockCopy(vbmetaBlob, VbmetaHeaderSize + sigOffset, signature, 0, sigSize);

            using var rsa = RSA.Create();
            rsa.ImportParameters(expectedPublic ?? DecodeEmbeddedPublicKey(vbmetaBlob, header, authBase));

            var hashName = alg.HashName.Equals("sha512", StringComparison.OrdinalIgnoreCase)
                ? HashAlgorithmName.SHA512
                : HashAlgorithmName.SHA256;
            if (!rsa.VerifyHash(digest, signature, hashName, RSASignaturePadding.Pkcs1))
            {
                throw new InvalidDataException(
                    "auth block 验签失败：RSA 签名与重算摘要不一致（PKCS#1 v1.5），签名或摘要已被篡改。");
            }
        }

        private static RSAParameters DecodeEmbeddedPublicKey(byte[] blob, NativeAvbRebuilder.AvbVbmetaHeader header, int auxBase)
        {
            var pubOffset = checked(auxBase + (int)header.PublicKeyOffset);
            var pubSize = checked((int)header.PublicKeySize);
            if (pubSize <= 0 || pubOffset + pubSize > blob.Length)
            {
                throw new InvalidDataException("auth block 验签失败：内嵌公钥区域缺失或越界。");
            }

            var numBits = (int)BigIntegerExtensions.ReadUInt32BigEndian(blob.AsSpan(pubOffset, 4));
            var modulusLen = numBits / 8;
            if (8 + modulusLen > pubSize)
            {
                throw new InvalidDataException("auth block 验签失败：内嵌公钥模数长度越界。");
            }

            var modulus = new byte[modulusLen];
            Buffer.BlockCopy(blob, pubOffset + 8, modulus, 0, modulusLen);
            return new RSAParameters
            {
                Modulus = modulus,
                Exponent = new byte[] { 0x01, 0x00, 0x01 }
            };
        }
    }

    internal static class BigIntegerExtensions
    {
        public static uint ReadUInt32BigEndian(ReadOnlySpan<byte> data)
        {
            return ((uint)data[0] << 24) | ((uint)data[1] << 16) | ((uint)data[2] << 8) | data[3];
        }
    }
}
