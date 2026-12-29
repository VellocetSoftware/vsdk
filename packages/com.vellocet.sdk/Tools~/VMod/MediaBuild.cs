using System.Text.Json;
using Vertex.Contracts;
using Vertex.Core;
using Vellocet.Sdk.Addons;

internal static class MediaBuild
{
    internal static ContentPlan Capture(string source, string owner, string installed)
    {
        var path = Path.Combine(Path.GetDirectoryName(source)!, ContentManifest.FileName);
        if (!File.Exists(path)) return null;
        var plan = ContentSources.Plan(path, [], AddonMedia.Types(), ContentSources.Installed(installed));
        if (plan.Catalogs.Single(catalog => !catalog.External).Manifest.Id != owner)
            throw new InvalidDataException("content.json must use the owning add-on ID: " + owner);
        foreach (var file in plan.Files)
            if (!AddonFilePolicy.TryValidateFileSize(file.File.Path, file.File.Bytes, out var error))
                throw new InvalidDataException(error);
        return plan;
    }

    internal static AddonManifest.ContentEntry[] Write(ContentPlan plan, string stage, Vertex.Engine.Unity.NativeContentOutput native)
    {
        if (plan == null) return [];
        var content = plan.Catalogs.Single(catalog => !catalog.External).Manifest;
        foreach (var preview in native.Previews) content.Assets.Single(asset => asset.Id == preview.Id).Preview = preview.Preview;
        foreach (var file in plan.Files.Where(file => !native.Files.Any(compiled => compiled.File.Path == file.File.Path)))
            ContentSources.CopyAsync(file, BuildFiles.Destination(stage, file.File.Path)).GetAwaiter().GetResult();
        foreach (var file in native.Files)
            ContentSources.CopyAsync(file, BuildFiles.Destination(stage, file.File.Path)).GetAwaiter().GetResult();
        content.Platforms = native.Platforms;
        content.Files = content.Files.Where(file => !native.Files.Any(compiled => compiled.File.Path == file.Path)).Concat(native.Files.Select(file => file.File)).ToArray();
        var bytes = content.Serialize();
        BuildFiles.Publish(Path.Combine(stage, ContentManifest.FileName), bytes);
        var entries = new List<AddonManifest.ContentEntry> { AddonMedia.Entry(content, bytes) };
        var audio = AddonMedia.AudioCatalog(content);
        if (audio.cues.Length > 0)
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(audio, new JsonSerializerOptions { IncludeFields = true, WriteIndented = true });
            BuildFiles.Publish(Path.Combine(stage, "audio.json"), data);
            var sources = audio.cues.Select(cue => cue.media).ToHashSet(StringComparer.Ordinal);
            entries.Add(new AddonManifest.ContentEntry { kind = AddonManifest.AudioContentKind, id = "content_audio", title = content.Title,
                audio = new AddonManifest.AudioContent { catalog = "audio.json", files = content.Files.Where(file => sources.Contains(file.Path))
                    .Select(file => new AddonManifest.PlatformFile { path = file.Path, size = file.Bytes, sha256 = file.Sha256 })
                    .Append(new AddonManifest.PlatformFile { path = "audio.json", size = data.Length, sha256 = AssetCatalog.Hash(data) }).ToArray() } });
        }
        return [.. entries];
    }
}
