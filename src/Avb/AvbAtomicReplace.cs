using System.IO;

namespace WpfApp1.Avb;

/// <summary>
/// Atomic file replacement helpers used by AVB rebuild flows. A working copy is
/// mutated first and promoted over the target only after every write and
/// validation step succeeds. On failure the working copy is removed and the
/// original file is left untouched.
/// </summary>
public static class AvbAtomicReplace
{
    /// <summary>Creates a same-directory working copy next to the target.</summary>
    public static string PrepareWorkingCopy(string targetPath)
    {
        string tempPath = targetPath + ".avbtmp";
        File.Copy(targetPath, tempPath, overwrite: true);
        return tempPath;
    }

    /// <summary>Promotes the working copy over the target with an atomic move.</summary>
    public static void Promote(string tempPath, string targetPath)
    {
        File.Move(tempPath, targetPath, overwrite: true);
    }

    /// <summary>Best-effort removal of a working copy; never touches the target.</summary>
    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Cleanup is best-effort; the original target is left intact.
        }
    }
}
