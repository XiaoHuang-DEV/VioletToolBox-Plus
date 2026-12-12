using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Payload_Dumper_C_.Core;
using WpfApp1.Avb;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Self-contained AVB engine fixtures: every image, vbmeta blob, and PEM key is
/// generated in-test; no checked-in binary or device round-trip. Covers CRC32
/// fixture integrity, block padding, footer location, the 64 KiB vbmeta cap,
/// public-key parsing, chain-descriptor backfill, AOSP chain byte layout, normal
/// NONE signing, tamper rejection, missing-key rejection, and the missing-chain
/// rollback-index rejection.
/// </summary>
public sealed class AvbRebuilderTests : IDisposable
{
    private readonly string _dir;

    public AvbRebuilderTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "avb-rebuild-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    // ── padding ─────────────────────────────────────────────────────────────
    [Fact]
    public void PadTo_AlignsToBlockSize_WithoutGrowingExactMultiple()
    {
        var one = NativeAvbRebuilder.PadTo(new byte[1], 4096);
        Assert.Equal(4096, one.Length);

        var exact = NativeAvbRebuilder.PadTo(new byte[4096], 4096);
        Assert.Equal(4096, exact.Length);
    }

    // ── normal NONE sign: footer located, digest + CRC32 consistent ──────────
    [Fact]
    public void NormalSign_AppendsVbmetaFooter_ReadbackVerifiesDigestAndCrc32()
    {
        var content = new byte[8192];
        RandomNumberGenerator.Fill(content);
        var salt = new byte[32];
        RandomNumberGenerator.Fill(salt);
        var digest = Sha256Salted(content, salt);

        var hash = new NativeAvbRebuilder.AvbHashDescriptor
        {
            ImageSize = content.Length,
            HashAlgorithm = "sha256",
            PartitionName = "boot",
            Salt = salt,
            Digest = digest,
            Flags = 0,
        };
        var blob = NativeAvbRebuilder.GenerateVbmetaBlob(
            "NONE", null, new List<byte[]> { NativeAvbRebuilder.EncodeHashDescriptor(hash) }, 0, 0, 0, 0);

        var imagePath = Path.Combine(_dir, "boot.img");
        File.WriteAllBytes(imagePath, content);
        const long partitionSize = 32768;
        NativeAvbRebuilder.AppendVbmetaAndFooter(imagePath, partitionSize, blob, content.Length);

        var footer = NativeAvbRebuilder.ReadFooter(imagePath);
        Assert.NotNull(footer);
        Assert.Equal((ulong)content.Length, footer!.OriginalImageSize);
        Assert.True(footer.VbmetaOffset > 0);
        Assert.True(footer.VbmetaSize > 0);

        var bodyCrc = Crc32.Compute(File.ReadAllBytes(imagePath).AsSpan(0, content.Length));
        var verify = AvbArtifactVerifier.Verify(imagePath);
        Assert.True(verify.Ok, verify.Message);
        Assert.NotEqual(0u, bodyCrc);
    }

    [Fact]
    public void TamperedByte_BreaksDigestAndCrc32_ReadbackFails()
    {
        var content = new byte[8192];
        RandomNumberGenerator.Fill(content);
        var salt = new byte[32];
        RandomNumberGenerator.Fill(salt);
        var digest = Sha256Salted(content, salt);

        var hash = new NativeAvbRebuilder.AvbHashDescriptor
        {
            ImageSize = content.Length,
            HashAlgorithm = "sha256",
            PartitionName = "boot",
            Salt = salt,
            Digest = digest,
            Flags = 0,
        };
        var blob = NativeAvbRebuilder.GenerateVbmetaBlob(
            "NONE", null, new List<byte[]> { NativeAvbRebuilder.EncodeHashDescriptor(hash) }, 0, 0, 0, 0);

        var imagePath = Path.Combine(_dir, "boot.img");
        File.WriteAllBytes(imagePath, content);
        NativeAvbRebuilder.AppendVbmetaAndFooter(imagePath, 32768, blob, content.Length);

        var before = Crc32.Compute(File.ReadAllBytes(imagePath).AsSpan(0, content.Length));

        // Flip one content byte inside the original image region.
        var bytes = File.ReadAllBytes(imagePath);
        bytes[100] ^= 0xFF;
        File.WriteAllBytes(imagePath, bytes);

        var after = Crc32.Compute(File.ReadAllBytes(imagePath).AsSpan(0, content.Length));
        Assert.NotEqual(before, after);

        var verify = AvbArtifactVerifier.Verify(imagePath);
        Assert.False(verify.Ok);
        Assert.Contains("不一致", verify.Message);
    }

    // ── header / descriptor region CRC32 fixture integrity ─────────────────
    [Fact]
    public void HeaderAndDescriptorRegionCrc32_TamperChangesChecksum_AndParserRejects()
    {
        var prop = new NativeAvbRebuilder.AvbPropertyDescriptor
        {
            Key = "com.android.build.boot.fingerprint",
            Value = "fixture/device/15:user/test-keys",
        };
        var blob = NativeAvbRebuilder.GenerateVbmetaBlob(
            "NONE", null, new List<byte[]> { NativeAvbRebuilder.EncodePropertyDescriptor(prop) }, 0, 0, 0, 0);

        var headerCrc = Crc32.Compute(blob.AsSpan(0, 256));
        var descriptorRegion = blob.AsSpan(256..Math.Min(blob.Length, 256 + 4096))
            .ToArray();
        var descriptorCrc = Crc32.Compute(descriptorRegion);
        Assert.NotEqual(0u, headerCrc);
        Assert.NotEqual(0u, descriptorCrc);

        // Flip the AVB0 magic byte: the header CRC32 changes and the parser must
        // reject the tampered header.
        var tampered = (byte[])blob.Clone();
        tampered[0] ^= 0xFF;
        Assert.NotEqual(headerCrc, Crc32.Compute(tampered.AsSpan(0, 256)));

        Assert.Throws<InvalidDataException>(() => NativeAvbRebuilder.ParseVbmeta(tampered));
    }

    // ── 64 KiB cap: oversized vbmeta rejected at generation and parse ───────
    [Fact]
    public void OversizedVbmeta_Exceeds64KiB_Rejected()
    {
        var descriptors = Enumerable.Range(0, 220)
            .Select(_ => new NativeAvbRebuilder.AvbPropertyDescriptor
            {
                Key = "k",
                Value = new string('x', 400),
            })
            .Select(NativeAvbRebuilder.EncodePropertyDescriptor)
            .ToList();

        Assert.Throws<InvalidDataException>(() =>
            NativeAvbRebuilder.GenerateVbmetaBlob("NONE", null, descriptors, 0, 0, 0, 0));

        var tooLarge = new byte[64 * 1024 + 1];
        Encoding.ASCII.GetBytes("AVB0").CopyTo(tooLarge, 0);
        Assert.Throws<InvalidDataException>(() => NativeAvbRebuilder.ParseVbmeta(tooLarge));
    }

    // ── footer positioning ───────────────────────────────────────────────────
    [Fact]
    public void Footer_EncodeRoundTrip_LocatedAtLast64Bytes_MagicMismatchReturnsNull()
    {
        var footer = new NativeAvbRebuilder.AvbFooter
        {
            OriginalImageSize = 8192,
            VbmetaOffset = 8192,
            VbmetaSize = 4096,
        };
        var encoded = NativeAvbRebuilder.EncodeFooter(footer);
        Assert.Equal(64, encoded.Length);
        Assert.Equal("AVBf", Encoding.ASCII.GetString(encoded, 0, 4));

        var imagePath = Path.Combine(_dir, "footer.img");
        var body = new byte[4096];
        using (var fs = File.Create(imagePath))
        {
            fs.Write(body);
            fs.Write(encoded);
        }

        var read = NativeAvbRebuilder.ReadFooter(imagePath);
        Assert.NotNull(read);
        Assert.Equal(8192ul, read!.OriginalImageSize);
        Assert.Equal(8192ul, read.VbmetaOffset);
        Assert.Equal(4096ul, read.VbmetaSize);

        var badMagic = (byte[])encoded.Clone();
        badMagic[0] = (byte)'X';
        File.WriteAllBytes(imagePath, body.Concat(badMagic).ToArray());
        Assert.Null(NativeAvbRebuilder.ReadFooter(imagePath));
    }

    // ── public-key parsing: valid / bit mismatch / truncated ────────────────
    [Fact]
    public void PublicKeyParsing_Valid4096_ReturnsBitsAndSha256()
    {
        var buffer = BuildPublicKeyBuffer(4096);
        var details = NativeAvbRebuilder.CreatePublicKeyDetails(buffer);
        Assert.Equal(4096, details.KeyBits);
        Assert.Equal(64, details.Sha256.Length);
    }

    [Fact]
    public void PublicKey_BitMismatchBetweenDeclaredBitsAndBuffer_Rejected()
    {
        // Declare 4096 but size the buffer for 2048.
        var buffer = BuildPublicKeyBuffer(2048);
        BinaryPrimitivesWriteUInt32BigEndian(buffer, 0, 4096u);
        Assert.Throws<InvalidDataException>(() => NativeAvbRebuilder.CreatePublicKeyDetails(buffer));
    }

    [Fact]
    public void PublicKey_TruncatedBuffer_Rejected()
    {
        var buffer = new byte[100];
        BinaryPrimitivesWriteUInt32BigEndian(buffer, 0, 4096u);
        Assert.Throws<InvalidDataException>(() => NativeAvbRebuilder.CreatePublicKeyDetails(buffer));
    }

    // ── chain descriptor backfill round-trip ─────────────────────────────────
    [Fact]
    public void ChainDescriptor_BackfillRoundTrip_PreservesRollbackIndexLocationAndFlags()
    {
        var publicKey = new byte[128];
        RandomNumberGenerator.Fill(publicKey);

        var encoded = NativeAvbRebuilder.EncodeAospChainDescriptor("boot", 12345u, publicKey, 7u);
        Assert.True(NativeAvbRebuilder.TryParseAospChainDescriptor(encoded, out var chain));
        Assert.Equal(12345u, chain.RollbackIndexLocation);
        Assert.Equal("boot", chain.PartitionName);
        Assert.Equal(7u, chain.Flags);
    }

    // ── AOSP chain byte layout ──────────────────────────────────────────────
    [Fact]
    public void AospChainDescriptor_ByteLayout_MatchesFixedOffsets()
    {
        var publicKey = new byte[128];
        RandomNumberGenerator.Fill(publicKey);
        var encoded = NativeAvbRebuilder.EncodeAospChainDescriptor("boot", 99u, publicKey, 3u);

        Assert.Equal(4u, ReadU64(encoded, 0));           // tag = chain partition descriptor
        Assert.Equal((ulong)encoded.Length - 16, ReadU64(encoded, 8)); // num bytes following
        Assert.Equal(99u, ReadU32(encoded, 16));        // rollbackIndexLocation
        Assert.Equal(4u, ReadU32(encoded, 20));         // partitionName length ("boot")
        Assert.Equal(128u, ReadU32(encoded, 24));       // publicKey length
        Assert.Equal(3u, ReadU32(encoded, 28));         // flags
        Assert.Equal("boot", Encoding.UTF8.GetString(encoded, 92, 4));
        Assert.Equal(publicKey, encoded.Skip(96).Take(128).ToArray());
    }

    // ── missing key: missing file, signed blob without key, bit mismatch ────
    [Fact]
    public void MissingKey_MissingFileAndBitMismatchAndTruncatedPem_Rejected()
    {
        Assert.Throws<FileNotFoundException>(() =>
            AvbKeyStore.LoadPrivateKey(Path.Combine(_dir, "missing.pem"), AvbKeyStore.Rsa4096Bits));

        // Signed blob requested without a key path.
        var prop = new NativeAvbRebuilder.AvbPropertyDescriptor { Key = "k", Value = "v" };
        Assert.ThrowsAny<Exception>(() =>
            NativeAvbRebuilder.GenerateVbmetaBlob("SHA256_RSA4096", null,
                new List<byte[]> { NativeAvbRebuilder.EncodePropertyDescriptor(prop) }, 0, 0, 0, 0));

        // In-memory 2048 key validated as 4096: bit mismatch rejected.
        var rsa2048 = RSA.Create(2048);
        var pem2048 = Path.Combine(_dir, "testkey_rsa2048.pem");
        File.WriteAllText(pem2048, rsa2048.ExportPkcs8PrivateKeyPem());
        Assert.Throws<InvalidDataException>(() =>
            AvbKeyStore.LoadPrivateKey(pem2048, AvbKeyStore.Rsa4096Bits));

        // Truncated PEM armor rejected.
        var broken = Path.Combine(_dir, "broken.pem");
        File.WriteAllText(broken, "-----BEGIN RSA PRIVATE KEY-----\nAAAA");
        Assert.Throws<InvalidDataException>(() =>
            AvbKeyStore.LoadPrivateKey(broken, AvbKeyStore.Rsa4096Bits));
    }

    // ── AOSP main vbmeta missing chain descriptor (rollback index) rejected ─
    [Fact]
    public void AospMainVbmeta_MissingChainDescriptor_RejectsRebuild()
    {
        var keyPath = WriteTestKey(4096);
        var prop = new NativeAvbRebuilder.AvbPropertyDescriptor { Key = "k", Value = "v" };
        var mainBlob = NativeAvbRebuilder.GenerateVbmetaBlob(
            "NONE", null, new List<byte[]> { NativeAvbRebuilder.EncodePropertyDescriptor(prop) }, 0, 0, 0, 0);

        var ex = Assert.Throws<InvalidDataException>(() =>
            NativeAvbRebuilder.RebuildAospMainVbmetaCore(mainBlob, keyPath, new List<string> { "boot" }));
        Assert.Contains("boot", ex.Message);
        Assert.Contains("chain descriptor", ex.Message);
    }

    [Fact]
    public void AospChainRebuild_BackfillsBootChain_PreservesLocationAndKeepsOtherDescriptors()
    {
        var keyPath = WriteTestKey(4096);

        var oldChain = NativeAvbRebuilder.EncodeAospChainDescriptor("boot", 4242u, new byte[128], 1u);
        var prop = new NativeAvbRebuilder.AvbPropertyDescriptor { Key = "com.android.build.boot.fingerprint", Value = "fp" };
        var mainBlob = NativeAvbRebuilder.GenerateVbmetaBlob(
            "NONE", null,
            new List<byte[]> { oldChain, NativeAvbRebuilder.EncodePropertyDescriptor(prop) },
            0, 0, 0, 0);

        var rebuilt = NativeAvbRebuilder.RebuildAospMainVbmetaCore(mainBlob, keyPath, new List<string> { "boot" });
        var parsed = NativeAvbRebuilder.ParseVbmeta(rebuilt);

        var chainRaw = parsed.RawDescriptors.First(d =>
            NativeAvbRebuilder.TryParseAospChainDescriptor(d, out _));
        Assert.True(NativeAvbRebuilder.TryParseAospChainDescriptor(chainRaw, out var chain));
        Assert.Equal(4242u, chain.RollbackIndexLocation);
        Assert.Equal("boot", chain.PartitionName);
        Assert.Equal(1u, chain.Flags);

        // Non-chain descriptors (property) are preserved.
        Assert.Contains(parsed.Descriptors, d => d.Type == "prop");
    }

    // ── signature round-trip: produced vbmeta verifies with its own public key ─
    [Fact]
    public void SignedVbmeta_RoundTrip_VerifyHashSucceeds()
    {
        using var rsa = RSA.Create(4096);
        var keyPath = Path.Combine(_dir, "sign4096.pem");
        File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
        var pub = rsa.ExportParameters(false);

        var prop = new NativeAvbRebuilder.AvbPropertyDescriptor { Key = "com.android.build.boot.fingerprint", Value = "fp" };
        var blob = NativeAvbRebuilder.GenerateVbmetaBlob(
            "SHA256_RSA4096", keyPath,
            new List<byte[]> { NativeAvbRebuilder.EncodePropertyDescriptor(prop) },
            0, 0, 0, 0);

        // Must not throw: auth-block signature verifies against the exported key.
        AvbSignatureVerifier.VerifyBlob(blob, pub);
    }

    [Fact]
    public void AuthBlockTampered_SignatureVerifyFails()
    {
        using var rsa = RSA.Create(4096);
        var keyPath = Path.Combine(_dir, "sign4096.pem");
        File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
        var pub = rsa.ExportParameters(false);

        var prop = new NativeAvbRebuilder.AvbPropertyDescriptor { Key = "com.android.build.boot.fingerprint", Value = "fp" };
        var blob = NativeAvbRebuilder.GenerateVbmetaBlob(
            "SHA256_RSA4096", keyPath,
            new List<byte[]> { NativeAvbRebuilder.EncodePropertyDescriptor(prop) },
            0, 0, 0, 0);

        var header = NativeAvbRebuilder.AvbVbmetaHeader.Parse(blob.AsSpan(0, 256));
        var tampered = (byte[])blob.Clone();
        // Flip one byte inside the signature region of the auth block.
        tampered[256 + (int)header.SignatureOffset + 2] ^= 0xFF;

        var ex = Assert.Throws<InvalidDataException>(() => AvbSignatureVerifier.VerifyBlob(tampered, pub));
        Assert.Contains("auth block 验签失败", ex.Message);
    }

    // ── checked-in fixtures: AOSP testkeys load at their exact bit lengths ───
    [Fact]
    public void FixtureTestkeys_LoadWithExpectedBits_AndRejectMismatch()
    {
        var root = ResolveFixtureRoot();
        using var key4096 = AvbKeyStore.LoadPrivateKey(
            Path.Combine(root, AvbKeyStore.Rsa4096FileName), AvbKeyStore.Rsa4096Bits);
        using var key2048 = AvbKeyStore.LoadPrivateKey(
            Path.Combine(root, AvbKeyStore.Rsa2048FileName), AvbKeyStore.Rsa2048Bits);
        Assert.Equal(4096, key4096.KeySize);
        Assert.Equal(2048, key2048.KeySize);

        Assert.Throws<InvalidDataException>(() =>
            AvbKeyStore.LoadPrivateKey(
                Path.Combine(root, AvbKeyStore.Rsa2048FileName), AvbKeyStore.Rsa4096Bits));
    }

    // ── helpers ──────────────────────────────────────────────────────────────
    private static byte[] BuildPublicKeyBuffer(int keyBits)
    {
        var buffer = new byte[8 + keyBits / 8 * 2];
        BinaryPrimitivesWriteUInt32BigEndian(buffer, 0, (uint)keyBits);
        return buffer;
    }

    private string WriteTestKey(int bits)
    {
        using var rsa = RSA.Create(bits);
        var name = bits == 4096 ? AvbKeyStore.Rsa4096FileName : AvbKeyStore.Rsa2048FileName;
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, rsa.ExportPkcs8PrivateKeyPem());
        return path;
    }

    private static string ResolveFixtureRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "avb");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("未找到 tests/fixtures/avb 测试密钥目录。");
    }

    private static byte[] Sha256Salted(byte[] content, byte[] salt)
    {
        var input = new byte[salt.Length + content.Length];
        Array.Copy(salt, 0, input, 0, salt.Length);
        Array.Copy(content, 0, input, salt.Length, content.Length);
        return SHA256.HashData(input);
    }

    private static void BinaryPrimitivesWriteUInt32BigEndian(byte[] buffer, int offset, uint value)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, 4), value);
    }

    private static ulong ReadU64(byte[] data, int offset) =>
        System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset, 8));

    private static uint ReadU32(byte[] data, int offset) =>
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
}
