using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Builds the GPT-only rawprogram XML used by the GPT repair and whole-package
    /// flashing paths. Only PrimaryGPT/BackupGPT programs are kept and resolved
    /// <c>start_sector</c> values are written back as plain decimal sectors.
    /// </summary>
    public static class GptPackageXml
    {
        public static string GptProgramKey(int lun, string? fileName, bool isPrimary)
            => $"{lun}|{(isPrimary ? "main" : "backup")}|{fileName ?? ""}";

        private static string GptProgramKey(XElement program)
        {
            var label = (string?)program.Attribute("label") ?? "";
            var fileName = (string?)program.Attribute("filename") ?? "";
            var isPrimary = label.Equals("PrimaryGPT", StringComparison.OrdinalIgnoreCase) ||
                            label.StartsWith("gpt_main", StringComparison.OrdinalIgnoreCase) ||
                            fileName.StartsWith("gpt_main", StringComparison.OrdinalIgnoreCase) ||
                            fileName.StartsWith("gptmain", StringComparison.OrdinalIgnoreCase);
            var ppnText = (string?)program.Attribute("physical_partition_number");
            var lun = int.TryParse(ppnText, out var parsedLun) ? parsedLun : 0;
            return GptProgramKey(lun, fileName, isPrimary);
        }

        public static string? BuildGptOnlyXml(
            string sourcePath,
            string outputDirectory,
            IReadOnlyDictionary<string, ulong> resolvedStarts)
        {
            var document = XDocument.Load(sourcePath);
            var programs = document
                .Descendants("program")
                .Where(program =>
                {
                    var label = (string?)program.Attribute("label") ?? "";
                    var fileName = (string?)program.Attribute("filename") ?? "";
                    return label.Contains("GPT", StringComparison.OrdinalIgnoreCase) ||
                           Regex.IsMatch(
                               fileName,
                               @"gpt_(main|backup)|^gptmain",
                               RegexOptions.IgnoreCase);
                })
                .Select(program =>
                {
                    var clone = new XElement(program);
                    if (resolvedStarts.TryGetValue(GptProgramKey(program), out ulong resolvedStart))
                        clone.SetAttributeValue("start_sector", resolvedStart.ToString(CultureInfo.InvariantCulture));
                    return clone;
                })
                .ToList();

            if (programs.Count == 0)
                return null;
            foreach (var program in programs)
            {
                var startText = ((string?)program.Attribute("start_sector"))?.Trim();
                if (string.IsNullOrWhiteSpace(startText) || !ulong.TryParse(startText, out _))
                    throw new InvalidOperationException($"GPT 条目 start_sector 未解析：{(string?)program.Attribute("label")}");
            }

            var output = new XDocument(
                new XDeclaration("1.0", "utf-8", null),
                new XElement("data", programs));
            var name = Path.GetFileNameWithoutExtension(sourcePath) + "_gpt.xml";
            var path = Path.Combine(outputDirectory, name);
            output.Save(path);
            return path;
        }
    }
}
