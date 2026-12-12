using System;

namespace VioletToolBox.Core;

/// <summary>
/// Pure decision helpers for the fs.delete bridge: stat exit-code interpretation,
/// directory detection from <c>stat -c %f</c> mode, and the recursive-delete gate.
/// Kept free of process access so the test assembly can simulate stat results.
/// </summary>
public static class FsOperationPolicy
{
    /// <summary>A stat exit code of 0 means the target exists; anything else means missing.</summary>
    public static bool StatExists(int statCode) => statCode == 0;

    /// <summary>
    /// True when the shell error text says the path is absent (toybox <c>stat</c> and
    /// <c>ls</c> both print "No such file or directory"). Used only after both probes fail,
    /// so an unsupported option or a denied <c>su</c> is never mistaken for a missing file.
    /// </summary>
    public static bool IsMissingHint(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return false;
        return stderr.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("does not exist", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when the <c>stat -c %f</c> mode word denotes a directory (S_IFDIR 0x4000).</summary>
    public static bool StatIsDirectory(int mode) => (mode & 0xF000) == 0x4000;

    /// <summary>
    /// True when a directory delete failed because the mount rejects the operation with
    /// EBUSY. Some FUSE-backed /sdcard mounts (notably emulators) return this for
    /// <c>rm -rf</c> even on app-created folders; callers can fall back to
    /// <c>find -delete</c> plus <c>rmdir</c>.
    /// </summary>
    public static bool IsBusyDeleteError(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return false;
        return stderr.Contains("Text file busy", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Device or resource busy", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("EBUSY", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A directory delete requires an explicit recursive flag; files do not.</summary>
    public static bool NeedsRecursive(bool isDir, bool recursive) => isDir && !recursive;

    /// <summary>
    /// Adds a trailing slash so <c>find</c> follows a symlink argument such as
    /// <c>/sdcard</c>; without it toybox lists the link itself and returns no children.
    /// </summary>
    public static string ListRoot(string path)
    {
        if (string.IsNullOrEmpty(path)) return "/";
        return path.EndsWith('/') ? path : path + "/";
    }
}
