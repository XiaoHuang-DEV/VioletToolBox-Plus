using System;
using System.Text;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Pure builder for the 2048-byte Android <c>bootloader_message</c> (misc) block layout:
    /// <c>command[32]</c>, <c>status[32]</c>, <c>recovery[768]</c>, <c>stage[32]</c>,
    /// <c>reserved[1184]</c>. Only the two fixed reboot commands (<c>boot-recovery</c>,
    /// <c>boot-fastboot</c>) are produced; user-supplied images are never accepted.
    /// No device, network, or filesystem dependency; the caller owns the write.
    /// </summary>
    public static class MiscImageBuilder
    {
        /// <summary>Total misc block size in bytes (bootloader_message struct).</summary>
        public const int TotalSize = 2048;

        public const int CommandOffset = 0;
        public const int CommandLength = 32;
        public const int StatusOffset = 32;
        public const int StatusLength = 32;
        public const int RecoveryOffset = 64;
        public const int RecoveryLength = 768;
        public const int StageOffset = 832;
        public const int StageLength = 32;
        public const int ReservedOffset = 864;
        public const int ReservedLength = 1184;

        /// <summary>Boots recovery (recovery mode) on the next boot.</summary>
        public const string CommandRecovery = "boot-recovery";

        /// <summary>Boots fastbootd (userspace fastboot) on the next boot.</summary>
        public const string CommandFastbootd = "boot-fastboot";

        /// <summary>Builds the fixed <c>boot-recovery</c> misc image.</summary>
        public static byte[] BuildRecovery() => Build(CommandRecovery);

        /// <summary>Builds the fixed <c>boot-fastboot</c> misc image.</summary>
        public static byte[] BuildFastbootd() => Build(CommandFastbootd);

        /// <summary>
        /// Builds a zero-filled 2048-byte misc image carrying the given ASCII command in
        /// the command field. Empty commands and commands longer than 31 bytes (one NUL
        /// terminator must fit in the 32-byte field) are rejected; every other field stays
        /// zero.
        /// </summary>
        public static byte[] Build(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
                throw new InvalidOperationException("misc 命令不能为空。");

            var bytes = Encoding.ASCII.GetBytes(command.Trim());
            if (bytes.Length == 0)
                throw new InvalidOperationException("misc 命令不能为空。");
            if (bytes.Length > CommandLength - 1)
                throw new InvalidOperationException(
                    $"misc 命令长度 {bytes.Length} 字节超出命令字段 {CommandLength - 1} 字节上限。");

            var image = new byte[TotalSize];
            bytes.CopyTo(image, CommandOffset);
            return image;
        }

        /// <summary>
        /// True only for a 2048-byte image carrying exactly <see cref="CommandRecovery"/> or
        /// <see cref="CommandFastbootd"/> in the command field, with status/recovery/stage/
        /// reserved all zero. This is the source marker the partition write gate relies on:
        /// user files or patched bytes never match.
        /// </summary>
        public static bool IsBuiltinMiscImage(byte[]? image)
        {
            if (image is null || image.Length != TotalSize) return false;

            var command = ReadAscii(image, CommandOffset, CommandLength);
            if (command != CommandRecovery && command != CommandFastbootd) return false;

            return AllZero(image, StatusOffset, StatusLength) &&
                   AllZero(image, RecoveryOffset, RecoveryLength) &&
                   AllZero(image, StageOffset, StageLength) &&
                   AllZero(image, ReservedOffset, ReservedLength);
        }

        /// <summary>
        /// Compares the first <see cref="TotalSize"/> bytes of a read-back buffer against the
        /// expected built-in image. A short read-back fails instead of comparing partial data.
        /// </summary>
        public static bool ReadbackMatches(byte[] expected, byte[] readback)
        {
            if (expected is null || readback is null) return false;
            if (expected.Length != TotalSize || readback.Length < TotalSize) return false;
            for (var i = 0; i < TotalSize; i++)
            {
                if (expected[i] != readback[i]) return false;
            }
            return true;
        }

        private static string ReadAscii(byte[] image, int offset, int length)
        {
            var end = offset;
            while (end < offset + length && image[end] != 0) end++;
            return Encoding.ASCII.GetString(image, offset, end - offset);
        }

        private static bool AllZero(byte[] image, int offset, int length)
        {
            for (var i = offset; i < offset + length; i++)
            {
                if (image[i] != 0) return false;
            }
            return true;
        }
    }
}
