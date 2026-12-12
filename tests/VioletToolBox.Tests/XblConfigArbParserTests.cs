using System;
using System.IO;
using System.Text;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class XblConfigArbParserTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void TooShortInputThrows(int length)
    {
        Assert.Throws<InvalidDataException>(() => XblConfigArbParser.Parse(new byte[length]));
    }

    [Fact]
    public void NonElfMagicThrows()
    {
        var data = Encoding.ASCII.GetBytes("NOTANELF..............................................");
        Assert.Throws<InvalidDataException>(() => XblConfigArbParser.Parse(data));
    }

    [Fact]
    public void Elf32IsRejected()
    {
        var data = new byte[64];
        data[0] = 0x7F; data[1] = (byte)'E'; data[2] = (byte)'L'; data[3] = (byte)'F';
        data[4] = 1; // ELF32
        data[5] = 1;
        Assert.Throws<InvalidDataException>(() => XblConfigArbParser.Parse(data));
    }

    [Fact]
    public void ValidElf64WithHashSegmentReadsArbIndex()
    {
        var data = BuildSyntheticXblConfig(arbIndex: 7);
        var result = XblConfigArbParser.Parse(data);
        Assert.Equal(7, result.ArbIndex);
        Assert.Equal(1u, result.MajorVersion);
    }

    private static byte[] BuildSyntheticXblConfig(int arbIndex)
    {
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        // ELF64 header (64 bytes)
        bw.Write(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });
        bw.Write((byte)2); // ELF64
        bw.Write((byte)1); // little-endian
        bw.Write((byte)1); // version
        bw.Write(new byte[9]); // pad to 0x10
        bw.Seek(0x20, SeekOrigin.Begin);
        bw.Write(0x40UL); // e_phoff
        bw.Seek(0x34, SeekOrigin.Begin);
        bw.Write((ushort)64); // e_ehsize
        bw.Write((ushort)56); // e_phentsize
        bw.Write((ushort)1); // e_phnum

        // Program header at 0x40: PT_NULL (type 0) HASH segment
        bw.Seek(0x40, SeekOrigin.Begin);
        bw.Write(0u); // p_type PT_NULL
        bw.Write(0u); // p_flags
        bw.Write(0x100UL); // p_offset
        bw.Write(0UL); // p_vaddr
        bw.Write(0UL); // p_paddr
        bw.Write(0x2000UL); // p_filesz
        bw.Write(0x2000UL); // p_memsz
        bw.Write(0u); // p_align

        // HASH segment at 0x100: metadata header at segment offset 0
        bw.Seek(0x100, SeekOrigin.Begin);
        bw.Write(1u); // version
        bw.Write(0u); // commonSize
        bw.Write(0u); // qtiSize
        bw.Write(12u); // oemSize
        bw.Write(0u); // hashTableSize
        bw.Write(new byte[16]); // pad to +36

        // OEM metadata at segment offset 36 (file 0x124)
        bw.Seek(0x100 + 36, SeekOrigin.Begin);
        bw.Write(1u); // major
        bw.Write(0u); // minor
        bw.Write((uint)arbIndex);

        bw.Flush();
        ms.SetLength(0x2100); // HASH segment at 0x100 with size 0x2000 must fit inside the file.
        return ms.ToArray();
    }
}
