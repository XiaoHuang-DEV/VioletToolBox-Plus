using System;
using System.IO;
using System.IO.Compression;
using VioletToolBox.Core;

namespace WpfApp1
{
    /// <summary>
    /// Exposes the bundled Agent Skill files to the WebUI. The Markdown sources
    /// are embedded in the assembly so export works even after the installer
    /// strips standalone .md documents from the publish payload.
    /// </summary>
    public partial class WebUIWindow
    {
        private static readonly (string EntryPath, string ResourceName)[] BundledSkillFiles =
        {
            ("SKILL.md", "VioletToolBox.Skill.SKILL.md"),
            ("references/tools.md", "VioletToolBox.Skill.references_tools.md"),
            ("references/workflows.md", "VioletToolBox.Skill.references_workflows.md"),
            ("references/confirm-words.md", "VioletToolBox.Skill.references_confirm-words.md"),
        };

        private object SkillExport()
        {
            var assembly = typeof(WebUIWindow).Assembly;
            foreach (var (_, resourceName) in BundledSkillFiles)
            {
                if (assembly.GetManifestResourceStream(resourceName) is null)
                    return new { ok = false, error = "Bundled skill files are missing. Reinstall or rebuild the app." };
            }

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export Agent Skill",
                Filter = "ZIP archive (*.zip)|*.zip|All files (*.*)|*.*",
                FileName = "violet-toolbox-flash.zip",
                DefaultExt = ".zip",
                AddExtension = true
            };
            if (dlg.ShowDialog(this) != true) return new { ok = false, cancelled = true };

            try
            {
                var path = SafePath.ValidateUserOutputFile(dlg.FileName, "savePath");
                if (File.Exists(path)) File.Delete(path);

                using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var (entryPath, resourceName) in BundledSkillFiles)
                {
                    using var source = assembly.GetManifestResourceStream(resourceName)!;
                    var entry = archive.CreateEntry("violet-toolbox-flash/" + entryPath, CompressionLevel.Optimal);
                    using var target = entry.Open();
                    source.CopyTo(target);
                }
                return new { ok = true, path };
            }
            catch (Exception ex)
            {
                return new { ok = false, error = BridgeErrorText.Sanitize(ex.Message) };
            }
        }
    }
}