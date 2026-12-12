using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WpfApp1.Ouga;

/// <summary>One partition line in the generated flash.bat.</summary>
public sealed record FlashScriptEntry(string Partition, string ImagePath, string Slot = "");

/// <summary>
/// Pure flash.bat generator (OUGA-19). Emits a Windows batch that flashes the listed
/// partitions; no device write happens here. Partition names are restricted to safe
/// identifier characters so a name beginning with `-` cannot be parsed as a fastboot
/// option, and every image path is double-quoted so spaces and Chinese characters
/// survive cmd.exe parsing.
/// </summary>
public static class FlashScriptGenerator
{
    private static readonly Regex SafePartitionName = new(
        "^[A-Za-z0-9_.-]{1,64}$", RegexOptions.Compiled);

    public static void ValidatePartitionName(string partition)
    {
        if (string.IsNullOrWhiteSpace(partition))
            throw new InvalidOperationException("分区名为空。");
        if (partition.StartsWith('-'))
            throw new InvalidOperationException($"分区名以 '-' 开头，存在选项注入风险，已拒绝: {partition}");
        if (!SafePartitionName.IsMatch(partition))
            throw new InvalidOperationException($"分区名含非法字符: {partition}");
    }

    private static string QuotedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("镜像路径为空。");
        if (path.Contains('"'))
            throw new InvalidOperationException($"镜像路径含双引号，已拒绝: {path}");
        return $"\"{path}\"";
    }

    private static string FlashTarget(FlashScriptEntry entry)
    {
        ValidatePartitionName(entry.Partition);
        var slot = entry.Slot;
        if (string.IsNullOrEmpty(slot)) return entry.Partition;
        if (slot is not ("a" or "b"))
            throw new InvalidOperationException($"槽位仅允许 a/b，收到: {slot}");
        return $"{entry.Partition}_{slot}";
    }

    /// <summary>
    /// Builds the batch text. <paramref name="setActiveSlot"/> optionally appends
    /// <c>fastboot --set-active=&lt;slot&gt;</c>; pass null to skip it.
    /// </summary>
    public static string Generate(IReadOnlyList<FlashScriptEntry> entries, string? setActiveSlot = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
            throw new InvalidOperationException("分区列表为空，未生成脚本。");

        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001>nul");
        sb.AppendLine("setlocal enabledelayedexpansion");
        sb.AppendLine("echo 请将手机重启到 fastboot 模式");
        sb.AppendLine("echo 正在检测 fastboot 设备...");
        sb.AppendLine(":wait_device");
        sb.AppendLine("fastboot devices | findstr /R /C:\"^[0-9A-Za-z]\" >nul");
        sb.AppendLine("if errorlevel 1 (");
        sb.AppendLine("  echo 未检测到设备，3 秒后重试...");
        sb.AppendLine("  timeout /t 3 /nobreak >nul");
        sb.AppendLine("  goto wait_device");
        sb.AppendLine(")");
        sb.AppendLine("echo 已检测到 fastboot 设备，开始刷入...");
        sb.AppendLine();

        foreach (var entry in entries)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"fastboot flash {FlashTarget(entry)} {QuotedPath(entry.ImagePath)}");
        }

        if (!string.IsNullOrWhiteSpace(setActiveSlot))
        {
            if (setActiveSlot is not ("a" or "b"))
                throw new InvalidOperationException($"激活槽位仅允许 a/b，收到: {setActiveSlot}");
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"fastboot --set-active={setActiveSlot}");
        }

        sb.AppendLine();
        sb.AppendLine("echo 所有分区刷入完成");
        sb.AppendLine("echo 操作完成");
        sb.AppendLine("pause");
        return sb.ToString();
    }

    /// <summary>Writes the script with CRLF normalization; returns the written path.</summary>
    public static string Write(string directory, string fileName, string content)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("输出目录为空。");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, string.IsNullOrWhiteSpace(fileName) ? "flash.bat" : fileName);
        File.WriteAllText(path, content.Replace("\n", "\r\n"), Encoding.UTF8);
        return path;
    }
}
