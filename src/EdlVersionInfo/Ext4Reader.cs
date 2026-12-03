using System.Text;

namespace Yu.Modular.Qualcomm.Firehose.Parsers;

/// <summary>
/// ext4 file system read-only parser - reads sector by sector through IByteReader; locates and reads the file at the given path
/// Supports only the extent-based layout (Android default); 64-bit feature supported
/// </summary>
public class Ext4Reader
{
    private const ushort EXT4_MAGIC = 0xEF53;
    private const int SUPERBLOCK_OFFSET = 1024;
    private const uint ROOT_INODE = 2;
    private const uint INCOMPAT_EXTENTS = 0x0040;
    private const uint INCOMPAT_64BIT = 0x0080;
    private const ushort EXTENT_MAGIC = 0xF30A;
    private const int ExtentHeaderSize = 12;
    private const int ExtentEntrySize = 12;
    private const int MaxExtentDepth = 8;

    private readonly IByteReader _reader;

    // Superblock fields
    private int _blockSize;
    private int _inodeSize;
    private int _inodesPerGroup;
    private int _descSize;
    private bool _has64Bit;
    private bool _hasExtents;
    private bool _valid;

    public bool IsValid => _valid;

    public Ext4Reader(IByteReader reader)
    {
        _reader = reader;
        ParseSuperblock();
    }

    /// <summary>
    /// Detect whether the data is an ext4 file system
    /// </summary>
    public static bool Detect(IByteReader reader)
    {
        var magic = reader.ReadBytes(SUPERBLOCK_OFFSET + 0x38, 2);
        if (magic == null) return false;
        return BitConverter.ToUInt16(magic, 0) == EXT4_MAGIC;
    }

    /// <summary>
    /// Read the content of the file at the given path (e.g. "build.prop" or "etc/build.prop")
    /// </summary>
    public byte[]? ReadFile(string path)
    {
        if (!_valid) return null;

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        uint currentInode = ROOT_INODE;

        for (var i = 0; i < parts.Length; i++)
        {
            var dirData = ReadInodeData(currentInode);
            if (dirData == null) return null;

            var found = FindDirEntry(dirData, parts[i]);
            if (found == null) return null;

            currentInode = found.Value;
        }

        return ReadInodeData(currentInode);
    }

    private void ParseSuperblock()
    {
        var sb = _reader.ReadBytes(SUPERBLOCK_OFFSET, 256);
        if (sb == null) return;

        var magic = BitConverter.ToUInt16(sb, 0x38);
        if (magic != EXT4_MAGIC) return;

        var logBlockSize = BitConverter.ToUInt32(sb, 0x18);
        if (logBlockSize > 6)
            return;
        _blockSize = 1024 << (int)logBlockSize;
        _inodesPerGroup = (int)BitConverter.ToUInt32(sb, 0x28);
        if (_inodesPerGroup <= 0)
            return;
        _inodeSize = BitConverter.ToUInt16(sb, 0x58);
        if (_inodeSize == 0) _inodeSize = 128;
        if (_inodeSize < 128 || _inodeSize > 4096)
            return;

        var featureIncompat = BitConverter.ToUInt32(sb, 0x60);
        _hasExtents = (featureIncompat & INCOMPAT_EXTENTS) != 0;
        _has64Bit = (featureIncompat & INCOMPAT_64BIT) != 0;
        _descSize = _has64Bit ? BitConverter.ToUInt16(sb, 0xFE) : 32;
        if (_descSize < 32 || _descSize > _blockSize)
            return;

        _valid = true;
    }

    private byte[]? ReadInodeData(uint inodeNum)
    {
        var inode = ReadInode(inodeNum);
        if (inode == null) return null;

        var sizeLo = BitConverter.ToUInt32(inode, 0x04);
        var sizeHi = BitConverter.ToUInt32(inode, 0x6C);
        var fileSize = (long)sizeLo | ((long)sizeHi << 32);
        if (fileSize <= 0 || fileSize > 64 * 1024 * 1024)
            return fileSize == 0 ? Array.Empty<byte>() : null;

        var flags = BitConverter.ToUInt32(inode, 0x20);
        var iBlock = new byte[60];
        Buffer.BlockCopy(inode, 0x28, iBlock, 0, 60);

        if (_hasExtents && (flags & 0x00080000) != 0)
            return ReadExtentData(iBlock, fileSize);
        else
            return ReadDirectBlockData(iBlock, fileSize);
    }

    private static int ValidEntryCount(byte[] block)
    {
        if (block.Length < ExtentHeaderSize) return 0;
        return (block.Length - ExtentHeaderSize) / ExtentEntrySize;
    }

    private byte[]? ReadExtentData(byte[] extentBlock, long fileSize)
    {
        return ReadExtentData(extentBlock, fileSize, 0, -1, -1);
    }

    private byte[]? ReadExtentData(byte[] extentBlock, long fileSize, int depth, long currentBlock, long parentBlock)
    {
        var result = new byte[fileSize];
        var written = 0L;

        var ehMagic = BitConverter.ToUInt16(extentBlock, 0);
        if (ehMagic != EXTENT_MAGIC) return null;

        var ehEntries = BitConverter.ToUInt16(extentBlock, 2);
        var ehDepth = BitConverter.ToUInt16(extentBlock, 6);
        if (ehEntries > ValidEntryCount(extentBlock)) return null;

        if (ehDepth == 0)
        {
            for (var i = 0; i < ehEntries && written < fileSize; i++)
            {
                var off = ExtentHeaderSize + i * ExtentEntrySize;
                var eeLen = BitConverter.ToUInt16(extentBlock, off + 4);
                var eeStartHi = BitConverter.ToUInt16(extentBlock, off + 6);
                var eeStartLo = BitConverter.ToUInt32(extentBlock, off + 8);
                var physBlock = (long)eeStartLo | ((long)eeStartHi << 32);
                var blockCount = eeLen > 32768 ? eeLen - 32768 : eeLen;

                for (var b = 0; b < blockCount && written < fileSize; b++)
                {
                    var toRead = (int)Math.Min(_blockSize, fileSize - written);
                    var data = _reader.ReadBytes(checked((physBlock + b) * _blockSize), toRead);
                    if (data == null) return null;
                    Buffer.BlockCopy(data, 0, result, (int)written, toRead);
                    written += toRead;
                }
            }
        }
        else
        {
            if (depth >= MaxExtentDepth) return null;
            for (var i = 0; i < ehEntries && written < fileSize; i++)
            {
                var off = ExtentHeaderSize + i * ExtentEntrySize;
                var leafLo = BitConverter.ToUInt32(extentBlock, off + 4);
                var leafHi = BitConverter.ToUInt16(extentBlock, off + 8);
                var leafBlock = (long)leafLo | ((long)leafHi << 32);

                if (leafBlock == currentBlock || leafBlock == parentBlock) return null;

                var childData = _reader.ReadBytes(checked(leafBlock * _blockSize), _blockSize);
                if (childData == null) return null;

                var childResult = ReadExtentDataFromBlock(childData, fileSize - written, depth + 1, leafBlock, currentBlock);
                if (childResult == null) return null;
                Buffer.BlockCopy(childResult, 0, result, (int)written, childResult.Length);
                written += childResult.Length;
            }
        }

        return result;
    }

    private byte[]? ReadExtentDataFromBlock(byte[] block, long maxSize, int depth, long currentBlock, long parentBlock)
    {
        var ehMagic = BitConverter.ToUInt16(block, 0);
        if (ehMagic != EXTENT_MAGIC) return null;

        var ehEntries = BitConverter.ToUInt16(block, 2);
        var ehDepth = BitConverter.ToUInt16(block, 6);
        if (ehEntries > ValidEntryCount(block)) return null;

        if (ehDepth == 0)
        {
            var leafResult = new MemoryStream();
            for (var i = 0; i < ehEntries && leafResult.Length < maxSize; i++)
            {
                var off = ExtentHeaderSize + i * ExtentEntrySize;
                var eeLen = BitConverter.ToUInt16(block, off + 4);
                var eeStartHi = BitConverter.ToUInt16(block, off + 6);
                var eeStartLo = BitConverter.ToUInt32(block, off + 8);
                var physBlock = (long)eeStartLo | ((long)eeStartHi << 32);
                var blockCount = eeLen > 32768 ? eeLen - 32768 : eeLen;

                for (var b = 0; b < blockCount && leafResult.Length < maxSize; b++)
                {
                    var toRead = (int)Math.Min(_blockSize, maxSize - leafResult.Length);
                    var data = _reader.ReadBytes(checked((physBlock + b) * _blockSize), toRead);
                    if (data == null) return null;
                    leafResult.Write(data, 0, toRead);
                }
            }
            return leafResult.ToArray();
        }

        if (depth >= MaxExtentDepth) return null;

        var result = new MemoryStream();
        for (var i = 0; i < ehEntries && result.Length < maxSize; i++)
        {
            var off = ExtentHeaderSize + i * ExtentEntrySize;
            var leafLo = BitConverter.ToUInt32(block, off + 4);
            var leafHi = BitConverter.ToUInt16(block, off + 8);
            var leafBlock = (long)leafLo | ((long)leafHi << 32);

            if (leafBlock == currentBlock || leafBlock == parentBlock) return null;

            var childData = _reader.ReadBytes(checked(leafBlock * _blockSize), _blockSize);
            if (childData == null) return null;

            var childResult = ReadExtentDataFromBlock(childData, maxSize - result.Length, depth + 1, leafBlock, currentBlock);
            if (childResult == null) return null;
            result.Write(childResult, 0, childResult.Length);
        }
        return result.ToArray();
    }

    private byte[]? ReadDirectBlockData(byte[] iBlock, long fileSize)
    {
        var result = new byte[fileSize];
        var written = 0L;

        for (var i = 0; i < 12 && written < fileSize; i++)
        {
            var blockNum = BitConverter.ToUInt32(iBlock, i * 4);
            if (blockNum == 0) break;
            var toRead = (int)Math.Min(_blockSize, fileSize - written);
            var data = _reader.ReadBytes(checked((long)blockNum * _blockSize), toRead);
            if (data == null) return null;
            Buffer.BlockCopy(data, 0, result, (int)written, toRead);
            written += toRead;
        }

        return result;
    }

    private byte[]? ReadInode(uint inodeNum)
    {
        if (!_valid || inodeNum < 1u || _inodesPerGroup <= 0 || _blockSize <= 0) return null;

        var group = (int)((inodeNum - 1u) / (uint)_inodesPerGroup);
        var indexInGroup = (int)((inodeNum - 1u) % (uint)_inodesPerGroup);

        var descBlockStart = _blockSize == 1024 ? 2 * _blockSize : _blockSize;
        var descOffset = checked(descBlockStart + checked(group * _descSize));
        var desc = _reader.ReadBytes(descOffset, _descSize);
        if (desc == null) return null;

        var inodeTableLo = BitConverter.ToUInt32(desc, 8);
        var inodeTableBlock = (long)inodeTableLo;
        if (_has64Bit && _descSize >= 64)
        {
            var inodeTableHi = BitConverter.ToUInt32(desc, 40);
            inodeTableBlock |= (long)inodeTableHi << 32;
        }

        var inodeOffset = checked(checked(inodeTableBlock * _blockSize) + checked((long)indexInGroup * _inodeSize));
        return _reader.ReadBytes(inodeOffset, _inodeSize);
    }

    private uint? FindDirEntry(byte[] dirData, string name)
    {
        var pos = 0;
        while (pos + 8 <= dirData.Length)
        {
            var inode = BitConverter.ToUInt32(dirData, pos);
            var recLen = BitConverter.ToUInt16(dirData, pos + 4);
            var nameLen = dirData[pos + 6];

            if (recLen < 8 || pos + recLen > dirData.Length) break;
            if (recLen == 0) break;

            if (inode != 0 && nameLen > 0 && pos + 8 + nameLen <= dirData.Length)
            {
                var entryName = Encoding.UTF8.GetString(dirData, pos + 8, nameLen);
                if (entryName == name)
                    return inode;
            }

            pos += recLen;
        }
        return null;
    }
}
