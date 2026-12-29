using System.Diagnostics;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vellocet.ModRuntime;
using Vellocet.VMod;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Vertex.Contracts;
using Vertex.Core;
using Vellocet.Sdk.Addons;

return Run(args);

static int Run(string[] args)
{
    try
    {
        Vellocet.Sdk.SdkGame.Register(new ResourceGame());
        if (args.Length < 2) throw new ArgumentException("Usage: VMod SDK create <folder> | validate <mod.json> [--map] | validate-map <snapshots.json> | build|test <mod.json> <output> [--release] [--game executable]");
        var action = args[0];
        for (var i = action is "build" or "test" ? 3 : 2; i < args.Length; i++)
        {
            if (args[i] == "--map" && action == "validate" || args[i] == "--release" && action is "build" or "test") continue;
            if (args[i] == "--game" && action == "test" && i + 1 < args.Length) { i++; continue; }
            if (args[i] == "--addon-root" && action is "validate" or "build" or "test" or "preview" && i + 1 < args.Length) { i++; continue; }
            if (args[i] == "--sdk" && action is "validate" or "build" or "test" or "preview" && i + 1 < args.Length) { i++; continue; }
            throw new ArgumentException("Unknown SDK option: " + args[i]);
        }
        if (action == "create")
        {
            Console.WriteLine(SdkResources.Create(VModResourceDefinition.Create(), args[1]));
            return 0;
        }
        if (action == "validate-map")
        {
            var resources = BuildProtocol.Read<SdkResourceSnapshot[]>(args[1]);
            if (resources.Length > 64) throw new InvalidDataException("Too many map scripts.");
            var graph = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var resource in resources)
            {
                resource.Validate();
                if (resource.Type != VModResourceDefinition.TypeId || resource.Manifest != "mod.json") throw new InvalidDataException("Unknown map script format.");
                var captured = resource.Files.ToDictionary(file => file.Path, file => file.Data, StringComparer.OrdinalIgnoreCase);
                using var json = JsonDocument.Parse(captured[resource.Manifest]);
                Validate(json.RootElement, captured, true);
                if (captured.Count != Strings(json.RootElement, "sourceFiles").Length + 1) throw new InvalidDataException("Map script contains undeclared files.");
                if (!graph.TryAdd(Text(json.RootElement, "id"), Strings(json.RootElement, "dependencies"))) throw new InvalidDataException("Duplicate map script ID.");
            }
            var complete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in graph.Keys) Visit(id);
            Console.WriteLine("Map scripts validated.");
            return 0;

            void Visit(string id)
            {
                if (complete.Contains(id) || !graph.TryGetValue(id, out var dependencies)) return;
                if (!visiting.Add(id)) throw new InvalidDataException("Map script dependency cycle: " + id);
                foreach (var dependency in dependencies) Visit(dependency);
                visiting.Remove(id); complete.Add(id);
            }
        }
        if (action is not ("validate" or "build" or "test" or "preview")) throw new ArgumentException("Unknown SDK action.");
        var source = Path.GetFullPath(args[1]);
        var mediaOnly = Path.GetFileName(source) == ContentManifest.FileName;
        var files = mediaOnly ? new Dictionary<string, byte[]>() : SdkResources.Read(VModResourceDefinition.Create(), source);
        using var document = JsonDocument.Parse(mediaOnly ? ContentManifest.Load(source).Serialize() : files["mod.json"]);
        var mod = document.RootElement;
        if (!mediaOnly) Validate(mod, files, args.Contains("--map"));
        var addonRootIndex = Array.IndexOf(args, "--addon-root");
        var content = MediaBuild.Capture(source, Text(mod, "id"), addonRootIndex < 0 ? null : args[addonRootIndex + 1]);
        if (action == "validate") { Console.WriteLine("Source and content checks passed."); return 0; }
        if (action == "preview")
        {
            if (!mediaOnly || content == null) throw new InvalidDataException("Choose content.json to build previews.");
            var all = ContentManifest.Load(source);
            content = ContentSources.Plan(source, all.Assets.Select(all.Key), AddonMedia.Types(),
                ContentSources.Installed(addonRootIndex < 0 ? null : args[addonRootIndex + 1]));
            var index = Array.IndexOf(args, "--sdk");
            if (index < 0) throw new InvalidDataException("Choose an SDK for content previews.");
            var expected = DocumentFile.Fingerprint(source);
            var previews = Vertex.Engine.Unity.UnityContentBuild.CookAsync(args[index + 1], content, false,
                (_, message) => Console.WriteLine(message), default, previewOnly: true).GetAwaiter().GetResult();
            var authored = ContentManifest.Load(source);
            foreach (var preview in previews.Previews)
            {
                var file = previews.Files.Single(file => file.File.Path == preview.Preview.Path);
                var destination = BuildFiles.Destination(Path.GetDirectoryName(source)!, file.File.Path);
                if (!File.Exists(destination)) ContentSources.CopyAsync(file, destination).GetAwaiter().GetResult();
                else if (ContentSources.Hash(destination) != file.File.Sha256) throw new IOException("A preview cache file was modified: " + destination);
                authored.Assets.Single(asset => asset.Id == preview.Id).Preview = preview.Preview;
            }
            DocumentFile.SaveBytesProtected(authored.Serialize(), source, expected);
            Console.WriteLine("Content previews ready."); return 0;
        }
        if (args.Length < 3 || args[2].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("Choose an output directory outside the source folder.");
        var sdkIndex = Array.IndexOf(args, "--sdk");
        var native = content != null && content.Catalogs.Single(catalog => !catalog.External).Manifest.Assets.Any(asset => asset.Type.StartsWith("unity.", StringComparison.Ordinal))
            ? sdkIndex < 0 ? throw new InvalidDataException("Build native media through VSDK, or supply --sdk Game.vxsdk.")
                : Vertex.Engine.Unity.UnityContentBuild.CookAsync(args[sdkIndex + 1], content, args.Contains("--release"),
                    (_, message) => Console.WriteLine(message), default).GetAwaiter().GetResult()
            : new Vertex.Engine.Unity.NativeContentOutput([], []);
        var package = Build(mod, files, source, args[2], args.Contains("--release"), content, mediaOnly, native);
        if (action == "test")
        {
            var gameIndex = Array.IndexOf(args, "--game");
            if (gameIndex < 0 || gameIndex + 1 == args.Length) throw new ArgumentException("Choose the installed game executable to playtest.");
            using var metadata = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "sdk-build.json")));
            var appId = metadata.RootElement.TryGetProperty("steamAppId", out var steam) ? steam.GetUInt32() : 0;
            var start = GameLaunch.Command(args[gameIndex + 1], ["--addon-root", Path.GetDirectoryName(package)!], appId);
            using var process = Process.Start(start) ?? throw new IOException("The game could not start.");
        }
        Console.WriteLine(package);
        return 0;
    }
    catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); return 1; }
}

static string Text(JsonElement item, string name, int maximum = 128)
{
    if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
        string.IsNullOrWhiteSpace(value.GetString()) || value.GetString()!.Length > maximum || value.GetString()!.Any(char.IsControl))
        throw new InvalidDataException("Invalid mod.json field: " + name);
    return value.GetString()!.Trim();
}

static string[] Strings(JsonElement item, string name, int maximum = 64)
{
    if (!item.TryGetProperty(name, out var value)) return [];
    if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > maximum ||
        value.EnumerateArray().Any(entry => entry.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetString())))
        throw new InvalidDataException("Invalid mod.json list: " + name);
    var items = value.EnumerateArray().Select(entry => entry.GetString()!).ToArray();
    if (items.Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Length) throw new InvalidDataException("Duplicate " + name + " entry.");
    return items;
}

static bool Id(string value) => Regex.IsMatch(value, "^[a-z0-9][a-z0-9._-]{0,95}$", RegexOptions.CultureInvariant);

static void Validate(JsonElement mod, IReadOnlyDictionary<string, byte[]> files, bool map)
{
    var id = Text(mod, "id", 96);
    if (!Id(id)) throw new InvalidDataException("Use a lowercase, portable VMod ID.");
    _ = Text(mod, "name"); _ = Text(mod, "version", 64);
    var entry = Text(mod, "entryPoint", 256);
    var api = mod.GetProperty("apiVersion").GetInt32();
    if (api != ModApiVersion.Current) throw new InvalidDataException("Unsupported VMod API version.");
    if (!Enum.TryParse<ModKind>(Text(mod, "kind"), true, out var kind) || !Enum.IsDefined(kind)) throw new InvalidDataException("Unknown VMod kind.");
    if (!mod.TryGetProperty("serverOnly", out var server) || server.ValueKind != JsonValueKind.True) throw new InvalidDataException("VMods must declare serverOnly=true.");
    if (mod.TryGetProperty("enabled", out var enabled) && enabled.ValueKind != JsonValueKind.True) throw new InvalidDataException("Enable this VMod before building it.");
    var dependencies = Strings(mod, "dependencies");
    if (dependencies.Any(dependency => !Id(dependency) || dependency == id)) throw new InvalidDataException("Invalid VMod dependency.");
    if (Strings(mod, "requires").Any(dependency => !Id(dependency) || dependency == id)) throw new InvalidDataException("Invalid add-on dependency.");
    if (map && (kind == ModKind.Admin || Strings(mod, "permissions", 256).Length > 0 || Strings(mod, "capabilities", 16).Length > 0 ||
        (mod.TryGetProperty("externalResources", out var external) && external.GetArrayLength() > 0)))
        throw new InvalidDataException("Map scripts cannot request administrative permissions or external capabilities. Install privileged VMods separately.");
    if (kind == ModKind.GameMode && (!mod.TryGetProperty("gameMode", out var mode) || !Id(Text(mode, "id"))))
        throw new InvalidDataException("Game-mode VMods require gameMode.id.");
    var paths = Strings(mod, "sourceFiles");
    if (paths.Length == 0 || files["mod.json"].Length > 256 * 1024) throw new InvalidDataException("Invalid manifest or empty source list.");
    var utf8 = new UTF8Encoding(false, true);
    var sources = paths.Select(path =>
    {
        if ((!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".csx", StringComparison.OrdinalIgnoreCase)) ||
            files[path].Length > 512 * 1024) throw new InvalidDataException("Invalid or oversized C# source: " + path);
        return utf8.GetString(files[path]);
    }).ToArray();
    if (paths.Sum(path => (long)files[path].Length) > 2 * 1024 * 1024) throw new InvalidDataException("VMod sources exceed 2 MiB.");
    if (!ModSourceGuard.Validate(api, paths, sources, out var policyErrors)) throw new InvalidDataException(string.Join("\n", policyErrors));
    var trees = sources.Select((source, index) => CSharpSyntaxTree.ParseText(source, path: paths[index]));
    var references = new[] { "References/netstandard.dll", "Vellocet.VMod.dll" }.Select(path =>
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, path)));
    var compilation = CSharpCompilation.Create(id, trees, references,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: false));
    var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToArray();
    if (errors.Length > 0) throw new InvalidDataException(string.Join("\n", errors.Select(error => error.ToString())));
    var type = compilation.GetTypeByMetadataName(entry);
    if (type == null || type.IsAbstract || type.DeclaredAccessibility != Accessibility.Public ||
        !type.AllInterfaces.Any(contract => contract.ToDisplayString() == "Vellocet.VMod.IMod") ||
        !type.InstanceConstructors.Any(ctor => ctor.Parameters.Length == 0 && ctor.DeclaredAccessibility == Accessibility.Public))
        throw new InvalidDataException("entryPoint must be a public, concrete IMod class with a public parameterless constructor.");
}

static string Build(JsonElement mod, IReadOnlyDictionary<string, byte[]> files, string source, string output, bool release,
    ContentPlan content, bool mediaOnly, Vertex.Engine.Unity.NativeContentOutput native)
{
    var id = Text(mod, "id");
    var name = Text(mod, mediaOnly ? "title" : "name");
    var author = Text(mod, "author");
    var destination = BuildFiles.Destination(Path.GetFullPath(output), id);
    var sourceRoot = Path.GetDirectoryName(source)! + Path.DirectorySeparatorChar;
    if ((destination + Path.DirectorySeparatorChar).StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase) ||
        sourceRoot.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("Build output must be separate from the source folder.");
    if (Directory.Exists(destination))
    {
        var previous = BuildFiles.Destination(destination, "addon.json");
        using var existing = JsonDocument.Parse(ProfileFiles.Read(previous));
        if (existing.RootElement.GetProperty("id").GetString() != id)
            throw new InvalidDataException("Output belongs to a different add-on.");
        if (existing.RootElement.GetProperty("contents").EnumerateArray().Any(content => content.GetProperty("kind").GetString() is not (AddonManifest.ModContentKind or AddonManifest.AudioContentKind or AddonManifest.MediaContentKind)))
            throw new InvalidDataException("This output contains other content. Choose a separate standalone build directory.");
    }
    using var sdk = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "sdk-build.json")));
    var thumbnail = mod.TryGetProperty("thumbnail", out var picture) ? picture.GetString() : null;
    byte[] artwork = null;
    if (!string.IsNullOrWhiteSpace(thumbnail))
    {
        if (!thumbnail.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Use a PNG thumbnail.");
        artwork = ProfileFiles.Read(BuildFiles.Destination(Path.GetDirectoryName(source)!, thumbnail), 2 * 1024 * 1024);
        if (artwork.Length < 24 || !artwork.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10})) throw new InvalidDataException("Invalid PNG thumbnail.");
        if (release && (BinaryPrimitives.ReadInt32BigEndian(artwork.AsSpan(16, 4)) != 1920 || BinaryPrimitives.ReadInt32BigEndian(artwork.AsSpan(20, 4)) != 1080))
            throw new InvalidDataException("Release artwork must be 1920 × 1080 pixels.");
    }
    if (release && artwork == null) throw new InvalidDataException("Set thumbnail in mod.json to a PNG before publishing a release.");
    var manifest = new AddonManifest
    {
        schemaVersion = AddonManifest.CurrentSchemaVersion, id = id, title = name, author = author,
        gameId = Vellocet.Sdk.SdkGame.Current.Id,
        audioRuntime = string.IsNullOrEmpty(Vellocet.Sdk.SdkGame.Current.AudioRuntimeCapability) ? null : Vellocet.Sdk.SdkGame.Current.AudioRuntimeCapability,
        version = Text(mod, "version"), distributionProfile = release ? AddonDistributionPolicy.ReleaseProfile : AddonDistributionPolicy.DevelopmentProfile,
        distributionPolicy = release ? AddonDistributionPolicy.ReleasePolicyV1 : null,
        buildId = Guid.NewGuid().ToString("N"), createdUtc = DateTime.UtcNow.ToString("O"),
        sdkVersion = sdk.RootElement.GetProperty("sdkVersion").GetString(), unityVersion = sdk.RootElement.GetProperty("unityVersion").GetString(),
        requires = Strings(mod, "requires").Concat(content?.Catalogs.Single(catalog => !catalog.External).Manifest.Requires ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
        addonThumbnail = artwork == null ? null : "thumbnail.png",
        contents = mediaOnly ? [] : [new AddonManifest.ContentEntry { kind = AddonManifest.ModContentKind, id = id, title = name, mod = new AddonManifest.ModContent { manifest = "mod.json" } }]
    };
    if (!AddonDistributionPolicy.TryValidateManifestMetadata(manifest, release, out var error)) throw new InvalidDataException(error);
    var stage = destination + ".building-" + manifest.buildId;
    var backup = destination + ".previous-" + manifest.buildId;
    try
    {
        Directory.CreateDirectory(stage);
        foreach (var (path, bytes) in files) BuildFiles.Publish(BuildFiles.Destination(stage, path), bytes);
        manifest.contents = manifest.contents.Concat(MediaBuild.Write(content, stage, native)).ToArray();
        foreach (var entry in manifest.contents.Where(entry => entry.kind == AddonManifest.MediaContentKind)) AddonMedia.Read(stage, manifest, entry);
        if (Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories).Take(AddonFilePolicy.MaximumFilesPerPackage + 1).Count() + 2 > AddonFilePolicy.MaximumFilesPerPackage)
            throw new InvalidDataException("The add-on exceeds its file-count limit.");
        if (!AddonDistributionPolicy.TryValidateManifestMetadata(manifest, release, out error)) throw new InvalidDataException(error);
        if (artwork != null) File.WriteAllBytes(Path.Combine(stage, "thumbnail.png"), artwork);
        File.WriteAllBytes(Path.Combine(stage, "addon.json"), JsonSerializer.SerializeToUtf8Bytes(manifest,
            new JsonSerializerOptions { IncludeFields = true, WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
        if (Directory.Exists(destination)) Directory.Move(destination, backup);
        try { Directory.Move(stage, destination); }
        catch { if (Directory.Exists(backup)) Directory.Move(backup, destination); throw; }
        if (Directory.Exists(backup)) Directory.Delete(backup, true);
    }
    finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    return destination;
}
