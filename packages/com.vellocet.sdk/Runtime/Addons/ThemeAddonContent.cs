using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Vellocet.Sdk.Utilities;

namespace Vellocet.Sdk.Addons
{
    public static class ThemeAddonContent
    {
        public const string FileName = "theme.json";
        public const string PanelImagesDirectory = "ui";
        public const string BackgroundsDirectory = "backgrounds";
        public const long MaximumDefinitionBytes = 64 * 1024;

        public static bool IsImage(string path) =>
            path != null && (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                             path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                             path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase));

        internal static void Validate(string root, AddonManifest manifest, AddonManifest.ContentEntry entry)
        {
            if (entry.kind != AddonManifest.ThemeContentKind ||
                manifest.contents.Count(content => string.Equals(content?.kind, entry.kind,
                    StringComparison.OrdinalIgnoreCase)) != 1)
                throw new InvalidDataException("An addon can declare one theme using the 'theme' content kind.");

            var paths = new List<string> { FileName };
            foreach (var directory in new[] { string.Empty, PanelImagesDirectory, BackgroundsDirectory })
            {
                var folder = Path.Combine(root, directory);
                if (!Directory.Exists(folder)) continue;

                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    if (!IsImage(file)) continue;
                    var name = Path.GetFileName(file);
                    var path = directory.Length == 0 ? name : directory + "/" + name;
                    if (!string.Equals(path, manifest.addonThumbnail, StringComparison.OrdinalIgnoreCase))
                        paths.Add(path);
                }
            }
            paths.Sort(StringComparer.Ordinal);

            var files = new List<AddonManifest.PlatformFile>(paths.Count);
            foreach (var path in paths)
            {
                if (!AddonHelper.TryResolvePath(root, path, out var resolved, out _) || !File.Exists(resolved))
                    throw new InvalidDataException("Missing or unsafe theme file: " + path);
                using var stream = File.OpenRead(resolved);
                var size = stream.Length;
                if (!AddonFilePolicy.TryValidateFileSize(path, size, out var error))
                    throw new InvalidDataException(error);
                if (path == FileName && size > MaximumDefinitionBytes)
                    throw new InvalidDataException("Theme definition exceeds its size limit.");
                if (!SdkFileHashUtility.TryComputeSha256(stream, out var hash) || stream.Length != size)
                    throw new InvalidDataException("Theme file changed while reading: " + path);
                files.Add(new AddonManifest.PlatformFile { path = path, size = size, sha256 = hash });
            }

            if (entry.theme?.files is { } declared)
            {
                var expected = declared.OrderBy(file => file?.path, StringComparer.Ordinal).ToArray();
                if (expected.Length != files.Count || !files.Select((file, index) =>
                        expected[index] is { } other && file.path == other.path && file.size == other.size &&
                        file.sha256 == other.sha256).All(matches => matches))
                    throw new InvalidDataException("Theme files disagree with the inventory in addon.json.");
            }

            entry.theme = new AddonManifest.ThemeContent { files = files.ToArray() };
        }
    }
}
