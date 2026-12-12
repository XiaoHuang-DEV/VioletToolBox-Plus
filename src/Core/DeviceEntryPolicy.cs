using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace VioletToolBox.Core;

/// <summary>
/// Pure validation and parsing rules for Android-side directory entries exposed
/// by the file-transfer bridge. Kept free of WPF / process dependencies so the
/// test assembly can exercise the rules directly.
/// </summary>
public static class DeviceEntryPolicy
{
    /// <summary>Maximum length of a single entry name, in UTF-8 bytes.</summary>
    public const int MaxEntryNameBytes = 255;

    /// <summary>Hard cap for image preview payloads (raw bytes before base64).</summary>
    public const long PreviewMaxBytes = 4L * 1024 * 1024;

    private static readonly char[] NameMetachars =
    {
        '/', '\\', '\0', '\r', '\n', '\t',
        ';', '&', '|', '$', '`', '>', '<', '"', '\'', '{', '}', '*', '?', '(', ')'
    };

    private static readonly HashSet<string> ProtectedExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "/", "/system", "/system_ext", "/data", "/data/adb", "/vendor", "/vendor_dlkm", "/product",
        "/odm", "/odm_dlkm", "/dev", "/proc", "/sys", "/sdcard", "/storage", "/storage/emulated",
        "/storage/emulated/0", "/cache", "/firmware", "/recovery", "/mnt", "/root", "/sbin", "/etc",
        "/apex", "/boot", "/bootloader", "/vbmeta", "/vbmeta_system", "/dtbo"
    };

    private static readonly string[] ProtectedPrefixes =
    {
        "/system/", "/system_ext/", "/data/adb/", "/vendor/", "/vendor_dlkm/", "/product/", "/odm/",
        "/odm_dlkm/", "/dev/", "/proc/", "/sys/", "/sbin/", "/etc/", "/apex/", "/firmware/", "/mnt/",
        "/boot/", "/bootloader/", "/vbmeta/", "/vbmeta_system/", "/dtbo/"
    };

    // Read-only system partitions for the create guard. Unlike the delete table, writable
    // data directories (/data/adb, /sdcard, /storage, /cache) stay allowed; only the
    // read-only system images and kernel/device-namespace locations are blocked.
    private static readonly HashSet<string> ReadOnlySystemExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "/", "/system", "/system_ext", "/vendor", "/vendor_dlkm", "/product", "/odm", "/odm_dlkm",
        "/boot", "/bootloader", "/proc", "/sys", "/sbin", "/etc", "/apex", "/vbmeta", "/vbmeta_system",
        "/dtbo", "/dev"
    };

    private static readonly string[] ReadOnlySystemPrefixes =
    {
        "/system/", "/system_ext/", "/vendor/", "/vendor_dlkm/", "/product/", "/odm/", "/odm_dlkm/",
        "/boot/", "/bootloader/", "/proc/", "/sys/", "/sbin/", "/etc/", "/apex/", "/vbmeta",
        "/vbmeta_system/", "/dtbo/", "/dev/"
    };

    private static readonly HashSet<string> PreviewExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif"
    };

    /// <summary>
    /// Validates a single-segment entry name. Rejects empty names, traversal
    /// segments, path separators, shell metacharacters, control characters and
    /// over-length names.
    /// </summary>
    public static bool IsValidEntryName(string? name, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(name))
        {
            reason = "名称不能为空";
            return false;
        }

        var trimmed = name.Trim();
        if (trimmed is "." or "..")
        {
            reason = "名称不能为 . 或 ..";
            return false;
        }
        if (trimmed.IndexOfAny(NameMetachars) >= 0)
        {
            reason = "名称包含非法字符";
            return false;
        }
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                reason = "名称包含控制字符";
                return false;
            }
        }
        if (Encoding.UTF8.GetByteCount(trimmed) > MaxEntryNameBytes)
        {
            reason = $"名称超出 {MaxEntryNameBytes} 字节";
            return false;
        }
        return true;
    }

    /// <summary>Joins a validated parent directory and a single-segment name into an absolute device path.</summary>
    public static string CombineDevicePath(string parent, string name)
    {
        if (string.IsNullOrWhiteSpace(parent) || !parent.StartsWith('/'))
            throw new ArgumentException("父目录必须是绝对设备路径", nameof(parent));
        var trimmedParent = parent.TrimEnd('/');
        return trimmedParent.Length == 0 ? "/" + name : trimmedParent + "/" + name;
    }

    /// <summary>
    /// True when the path is a system location that must never be deleted through
    /// the bridge, even under root.
    /// </summary>
    public static bool IsProtectedDevicePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        var normalized = NormalizeDevicePath(path);
        if (ProtectedExact.Contains(normalized)) return true;
        foreach (var prefix in ProtectedPrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// True when the path sits on a read-only system partition that must not be written
    /// through fs.create. Writable data directories such as /data/adb and user storage are
    /// allowed here; the stricter <see cref="IsProtectedDevicePath"/> still governs deletes.
    /// </summary>
    public static bool IsReadOnlySystemPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        var normalized = NormalizeDevicePath(path);
        if (ReadOnlySystemExact.Contains(normalized)) return true;
        foreach (var prefix in ReadOnlySystemPrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// Collapses repeated separators and drops a trailing separator so that
    /// <c>//system/bin</c> and <c>/system//bin/</c> compare equal to <c>/system/bin</c>.
    /// Android treats those as the same path, so the protected-path check must too.
    /// </summary>
    private static string NormalizeDevicePath(string path)
    {
        var source = path.Replace('\\', '/');
        var builder = new StringBuilder(source.Length);
        var previousWasSeparator = false;
        foreach (var ch in source)
        {
            if (ch == '/')
            {
                if (previousWasSeparator) continue;
                previousWasSeparator = true;
            }
            else
            {
                previousWasSeparator = false;
            }
            builder.Append(ch);
        }

        var result = builder.ToString();
        return result.Length > 1 ? result.TrimEnd('/') : result;
    }

    public static bool IsPreviewableImage(string? extension) =>
        !string.IsNullOrWhiteSpace(extension) && PreviewExtensions.Contains(extension);

    public static string PreviewMime(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".bmp" => "image/bmp",
        ".gif" => "image/gif",
        _ => "application/octet-stream"
    };

    /// <summary>Returns the final path segment of an absolute device path.</summary>
    public static string FileNameOf(string devicePath)
    {
        var index = devicePath.LastIndexOf('/');
        return index >= 0 ? devicePath[(index + 1)..] : devicePath;
    }

    /// <summary>
    /// Parses one `stat -c '%n|%Y|%f'` line. Returns null for malformed output.
    /// </summary>
    public static DeviceEntry? TryParseStatLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var parts = line.Split('|');
        if (parts.Length != 3) return null;

        var path = parts[0].Trim();
        if (path.Length == 0) return null;
        if (!long.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch))
            return null;
        if (!int.TryParse(parts[2].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var mode))
            return null;

        var name = FileNameOf(path);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var isDir = (mode & 0xF000) == 0x4000;
        return new DeviceEntry(
            name, path, isDir, epoch, mode, ext,
            !isDir && IsPreviewableImage(ext));
    }
}

/// <summary>One directory entry reported by the file browser.</summary>
public sealed record DeviceEntry(
    string Name,
    string Path,
    bool IsDir,
    long Modified,
    int Mode,
    string Ext,
    bool Previewable);
