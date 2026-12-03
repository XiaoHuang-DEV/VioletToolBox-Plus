using System;
using System.Buffers;
using System.IO;
using System.Linq;

namespace VioletToolBox.Core;

/// <summary>
/// Filesystem path guard for archive extraction and device package output.
/// All paths are resolved against a trusted root and rejected when they escape it.
/// </summary>
internal static class SafePath
{
    private static readonly char[] InvalidSegmentChars = Path.GetInvalidFileNameChars();

    private static readonly SearchValues<char> PathSeparators = SearchValues.Create("/\\");

    private static readonly string[] ReservedDeviceNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly string[] SensitiveDirectoryNames =
    {
        "Startup",
        "Programs",
    };

    /// <summary>
    /// Validate a user-supplied output directory. The caller may choose any writable
    /// location (including another drive), but must not be able to target the program
    /// directory, Windows/Program Files, the Start Menu/Startup folder, or a drive root.
    /// </summary>
    public static string ValidateUserOutputDirectory(string? path, string parameterName = "outputDir")
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Output directory is required.", parameterName);

        var full = ResolveFullPath(path);
        if (Path.GetPathRoot(full)?.Equals(full, StringComparison.OrdinalIgnoreCase) == true)
            throw new InvalidOperationException($"拒绝写入盘符根目录：{path}");
        if (IsSensitivePath(full))
            throw new InvalidOperationException($"拒绝写入敏感目录：{path}");
        EnsureNoReparsePoints(full);
        return full;
    }

    /// <summary>Validate a user-supplied output file path and return its full path.</summary>
    public static string ValidateUserOutputFile(string? path, string parameterName = "path")
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Output file path is required.", parameterName);

        var full = ResolveFullPath(path);
        if (Directory.Exists(full))
            throw new InvalidOperationException($"输出路径必须是文件，不能是目录：{path}");
        if (IsSensitivePath(full))
            throw new InvalidOperationException($"拒绝写入敏感路径：{path}");
        EnsureNoReparsePoints(full);
        return full;
    }

    /// <summary>Validate a file path that must not already exist, preventing silent overwrite.</summary>
    public static string ValidateNewOutputFile(string? path, string parameterName = "path")
    {
        var full = ValidateUserOutputFile(path, parameterName);
        if (File.Exists(full))
            throw new InvalidOperationException($"目标文件已存在，拒绝静默覆盖：{path}");
        return full;
    }

    /// <summary>
    /// Return a single safe filename. Absolute paths and directory traversal are rejected
    /// instead of being silently reduced to their last segment.
    /// </summary>
    public static string GetSafeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("File name is required.", nameof(name));

        var trimmed = name.Trim();
        if (Path.IsPathRooted(trimmed) ||
            trimmed.AsSpan().IndexOfAny(PathSeparators) >= 0 ||
            trimmed.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException($"文件名包含路径片段：{name}");

        var fileName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Length > 255 ||
            fileName.IndexOfAny(InvalidSegmentChars) >= 0 ||
            fileName.Contains(':'))
            throw new InvalidOperationException($"文件名非法：{name}");
        if (IsReservedDeviceName(fileName))
            throw new InvalidOperationException($"文件名使用了保留设备名：{name}");

        return fileName;
    }

    // Normalize an input path for blacklist/suffix checks. The Win32 extended-length
    // prefix (`\\?\`, including the `\\?\UNC\` form) is stripped first; otherwise a
    // prefix-mangled path could bypass the sensitive-directory matching.
    private static string ResolveFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path ?? string.Empty;
        var trimmed = path.Trim();

        // The Win32 device namespace (\\.\) addresses devices directly and must never be
        // normalized as an ordinary filesystem path; reject it before any expansion.
        var devicePrefixed = trimmed.Replace('/', '\\');
        if (devicePrefixed.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Device namespace path (\\\\.\\ prefix) is not accepted: {path}");
        }

        if (trimmed.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed.Length > 4 ? trimmed[4..] : string.Empty;
            if (trimmed.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
                trimmed = @"\\" + trimmed[4..];
        }

        var full = Path.GetFullPath(trimmed);
        if (full.Replace('/', '\\').StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Device namespace path (\\\\.\\ prefix) is not accepted: {path}");
        }
        return full;
    }

    private static bool IsSensitivePath(string fullPath)
    {
        var normalized = Path.TrimEndingDirectorySeparator(fullPath);
        var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        if (IsSameOrUnder(normalized, baseDir)) return true;

        var windowsDir = Path.TrimEndingDirectorySeparator(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!string.IsNullOrWhiteSpace(windowsDir) && IsSameOrUnder(normalized, windowsDir)) return true;

        foreach (var specialFolder in new[]
                 {
                     Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.CommonApplicationData,
                     Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.LocalApplicationData,
                     Environment.SpecialFolder.Startup,
                 })
        {
            var root = Path.TrimEndingDirectorySeparator(
                Environment.GetFolderPath(specialFolder));
            if (!string.IsNullOrWhiteSpace(root) && IsSameOrUnder(normalized, root)) return true;
        }

        var userProfile = Path.TrimEndingDirectorySeparator(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var startMenu = Path.Combine(userProfile, "AppData", "Roaming", "Microsoft", "Windows", "Start Menu");
            if (IsSameOrUnder(normalized, startMenu)) return true;
        }

        var segments = normalized
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(segment =>
            SensitiveDirectoryNames.Contains(segment, StringComparer.OrdinalIgnoreCase) &&
            segments.Any(s => s.Equals("Start Menu", StringComparison.OrdinalIgnoreCase) ||
                              s.Equals("Startup", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsSameOrUnder(string candidate, string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        if (candidate.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureNoReparsePoints(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root)) return;

        var relative = fullPath[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (relative.Length == 0) return;

        var current = root;
        foreach (var segment in relative.Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current)) continue;
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"拒绝写入符号链接或重解析点：{current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public static string CombineUnderRoot(string root, string relativeName)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("Root directory is required.", nameof(root));
        if (string.IsNullOrWhiteSpace(relativeName))
            throw new ArgumentException("Relative path is required.", nameof(relativeName));

        var normalizedRoot = ResolveFullPath(root);
        if (Path.IsPathRooted(relativeName) || relativeName.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException($"Absolute or UNC path is not allowed: {relativeName}");

        var segments = relativeName
            .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length == 0)
            throw new InvalidOperationException($"Path has no valid segments: {relativeName}");

        foreach (var segment in segments)
        {
            if (segment is "." or "..")
                throw new InvalidOperationException($"Path traversal segment is not allowed: {relativeName}");
            if (segment.Contains(':'))
                throw new InvalidOperationException($"Alternate data stream is not allowed: {relativeName}");
            if (segment.Any(ch => ch < 32 || InvalidSegmentChars.Contains(ch)))
                throw new InvalidOperationException($"Path contains invalid characters: {relativeName}");
            if (segment.EndsWith(' ') || segment.EndsWith('.'))
                throw new InvalidOperationException($"Path segment must not end with a space or dot: {relativeName}");
            if (IsReservedDeviceName(segment))
                throw new InvalidOperationException($"Reserved device name is not allowed: {relativeName}");
        }

        var candidate = Path.GetFullPath(Path.Combine(normalizedRoot, relativeName));
        var rootWithSeparator = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;

        if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Path escapes the output root: {relativeName}");

        return candidate;
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var baseName = segment.Split('.')[0];
        return ReservedDeviceNames.Contains(baseName, StringComparer.OrdinalIgnoreCase);
    }

    public static string ValidatePartitionName(string partitionName)
    {
        if (string.IsNullOrWhiteSpace(partitionName))
            throw new InvalidOperationException("Partition name is required.");

        var name = partitionName.Trim();
        if (name.Length > 64 || !name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
            throw new InvalidOperationException($"Invalid partition name: {partitionName}");

        if (name is "." or ".." || name.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException($"Invalid partition name: {partitionName}");
        if (IsReservedDeviceName(name))
            throw new InvalidOperationException($"Reserved device name is not allowed: {partitionName}");

        return name;
    }
}
