using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Loads a Qualcomm Sahara programmer manifest (sahara_config.xml) and maps each
    /// image_id to its local image file. Ported from the upstream SaharaProgrammerManifest.cs.
    /// Pure parsing: no device access, no network.
    /// </summary>
    public sealed record SaharaProgrammerImage(int ImageId, string FilePath);

    public static class SaharaProgrammerManifest
    {
        /// <summary>True when the file looks like a Sahara XML manifest rather than a raw programmer image.</summary>
        public static bool IsManifest(string programmerPath)
        {
            if (string.IsNullOrWhiteSpace(programmerPath)) return false;
            if (!programmerPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                if (!File.Exists(programmerPath)) return false;
                var doc = XDocument.Load(programmerPath);
                return doc.Root?.Name.LocalName.Equals("sahara_config", StringComparison.OrdinalIgnoreCase) == true;
            }
            catch (XmlException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Loads and validates the manifest. Throws <see cref="InvalidDataException"/> on
        /// missing/invalid fields; returns the image list otherwise.
        /// </summary>
        public static IReadOnlyList<SaharaProgrammerImage> Load(string manifestPath)
        {
            if (string.IsNullOrWhiteSpace(manifestPath))
                throw new InvalidDataException("缺少 sahara_config.xml 路径。");
            if (!File.Exists(manifestPath))
                throw new InvalidDataException($"sahara_config.xml 不存在: {manifestPath}");

            XDocument doc;
            try
            {
                doc = XDocument.Load(manifestPath);
            }
            catch (XmlException ex)
            {
                throw new InvalidDataException($"sahara_config.xml 解析失败: {ex.Message}", ex);
            }

            var root = doc.Root;
            if (root == null || !root.Name.LocalName.Equals("sahara_config", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("sahara_config.xml 根节点不是 sahara_config。");

            var images = new List<SaharaProgrammerImage>();
            var seenIds = new HashSet<int>();
            foreach (var element in root.Elements())
            {
                if (!element.Name.LocalName.Equals("image", StringComparison.OrdinalIgnoreCase)) continue;

                var idAttr = element.Attribute("image_id");
                if (idAttr == null || !int.TryParse(idAttr.Value, out var imageId))
                    throw new InvalidDataException("sahara_config.xml 存在缺少或非法 image_id 的 image 项。");

                var pathAttr = element.Attribute("image_path");
                if (pathAttr == null || string.IsNullOrWhiteSpace(pathAttr.Value))
                    throw new InvalidDataException($"sahara_config.xml 中 image_id={imageId} 缺少 image_path。");

                if (!seenIds.Add(imageId))
                    throw new InvalidDataException($"sahara_config.xml 中 image_id={imageId} 重复。");

                var imagePath = pathAttr.Value.Trim();
                if (imagePath.Contains('"', StringComparison.Ordinal) || imagePath.IndexOfAny(['\r', '\n']) >= 0)
                {
                    throw new InvalidDataException(
                        $"sahara_config.xml 中 image_id={imageId} 的 image_path 含非法字符，无法安全拼进命令行。");
                }

                images.Add(new SaharaProgrammerImage(imageId, imagePath));
            }

            if (images.Count == 0)
                throw new InvalidDataException("sahara_config.xml 中没有可用的 image 项。");

            return images;
        }

        /// <summary>Builds the QSaharaServer -s argument list for the manifest images.</summary>
        public static string BuildArguments(IReadOnlyList<SaharaProgrammerImage> images)
        {
            if (images == null || images.Count == 0)
                throw new ArgumentException("manifest 镜像列表为空。", nameof(images));

            var parts = new List<string>(images.Count);
            foreach (var image in images)
            {
                if (image.FilePath.Contains('"', StringComparison.Ordinal) || image.FilePath.IndexOfAny(['\r', '\n']) >= 0)
                {
                    throw new ArgumentException(
                        $"镜像路径含非法字符，拒绝拼接命令行: image_id={image.ImageId}", nameof(images));
                }
                parts.Add($"-s {image.ImageId}:\"{image.FilePath}\"");
            }

            return string.Join(" ", parts);
        }
    }
}
