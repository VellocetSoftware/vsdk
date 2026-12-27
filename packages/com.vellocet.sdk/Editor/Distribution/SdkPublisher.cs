using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.PackageManager;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Vellocet.Sdk;
using Vellocet.Sdk.Editor.Maps;
using Vertex.Contracts;
using Vertex.Unity.Editor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Vellocet.Sdk.Editor.Distribution
{
    /// <summary>One self-contained SDK compiler and authoring catalog. Never distributes the game project.</summary>
    public abstract class SdkPublisher
    {
        private static readonly string[] SupportedRuntimes = { "win-x64", "osx-arm64" };

        internal static string HostRuntime => Application.platform switch
        {
            RuntimePlatform.WindowsEditor => "win-x64",
            RuntimePlatform.OSXEditor when System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                System.Runtime.InteropServices.Architecture.Arm64 => "osx-arm64",
            _ => throw new PlatformNotSupportedException("SDK tools require Windows x64 or an Apple silicon Mac.")
        };

        protected abstract string GamePackage { get; }
        protected abstract VertexAssetCatalogProfile EnsureAssetProfile();
        protected abstract GameProfile ExportGameProfile(VertexAssetCatalogProfile profile, string destination);
        protected virtual SdkTool[] ResourceTools => Array.Empty<SdkTool>();
        protected virtual void PrepareCompiler(string compiler, GameProfile game) { }
        /// <summary>Repository-relative folder that distributions must be written inside (never the folder itself).</summary>
        protected virtual string DistributionRoot => "Builds";

        /// <summary>Incrementally prepares the same isolated compiler used by distributed SDKs.</summary>
        public string PrepareDeveloper(Action<string> progress = null)
        {
            var output = DistributionRoot + "/DeveloperSDK";
            var manifest = SdkArtifactPathUtility.ToAbsolutePath(output + "/" + SdkGame.Current.DisplayName.Replace(' ', '_') + VertexFileNames.Sdk);
            var stamp = Path.Combine(Path.GetDirectoryName(manifest), "developer-source.json");
            progress?.Invoke("Checking the add-on compiler inputs…");
            var fingerprint = DeveloperFingerprint();
            if (!File.Exists(manifest) || !File.Exists(stamp) ||
                BuildProtocol.Read<CompilerSourceInputs>(stamp).Fingerprint != fingerprint ||
                !File.Exists(Path.Combine(Path.GetDirectoryName(manifest), "Compiler.inputs.json")) ||
                !Directory.Exists(Path.Combine(Path.GetDirectoryName(manifest), "Compiler")))
            {
                try { Build(output, null, progress); }
                catch (CompilerInputsChangedException)
                {
                    progress?.Invoke("SDK inputs changed during preparation. Capturing the current inputs…");
                    Build(output, null, progress);
                }
            }
            return manifest;
        }

        protected virtual IEnumerable<string> DeveloperCompilerInputs => Array.Empty<string>();
        protected virtual string DeveloperAuthoringCache => null;

        private static string LibraryIconPath => SdkArtifactPathUtility.ToAbsolutePath("Vertex/library-icon.png");

        private string DeveloperFingerprint() => DeveloperSources().CurrentFingerprint(Hash);

        private CompilerSourceInputs DeveloperSources()
        {
            // Metadata reuses known hashes; identical asset re-saves do not invalidate the compiler.
            // Maps and their generated scenes are deliberately outside the SDK-owned source roots.
            var roots = Constants.SdkAssetRootMappings.Select(mapping => mapping.SourceRoot)
                .Concat(new[] { "ProjectSettings/ProjectVersion.txt", "ProjectSettings/TagManager.asset",
                    "ProjectSettings/DynamicsManager.asset", "ProjectSettings/NavMeshAreas.asset",
                    "ProjectSettings/AudioManager.asset", "ProjectSettings/GraphicsSettings.asset",
                    "ProjectSettings/QualitySettings.asset", "StereoformTools", "Tools/Sdk" })
                .Concat(DeveloperCompilerInputs).Select(Path.GetFullPath).ToList();
            roots.AddRange(PackageInfo.GetAllRegisteredPackages().Where(package => package.source != PackageSource.BuiltIn)
                .Select(package => Path.GetFullPath(package.resolvedPath)));
            if (File.Exists(LibraryIconPath)) roots.Add(LibraryIconPath);
            roots.Add(Path.GetFullPath("Packages/manifest.json"));
            var inputs = new CompilerSourceInputs { Paths = roots.Distinct(StringComparer.Ordinal).ToArray(), ScriptRoot = Path.GetFullPath("Assets") };
            var prior = SdkArtifactPathUtility.ToAbsolutePath(DistributionRoot + "/DeveloperSDK/developer-source.json");
            if (File.Exists(prior)) inputs.Files = BuildProtocol.Read<CompilerSourceInputs>(prior).Files;
            return inputs;
        }

        public void Build(string outputRoot, string toolsRoot, Action<string> progress = null)
        {
            var output = SdkArtifactPathUtility.ToAbsolutePath(outputRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            SdkArtifactPathUtility.EnsurePathWithinRepository(output);
            var root = SdkArtifactPathUtility.ToAbsolutePath(DistributionRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!output.StartsWith(root, StringComparison.Ordinal))
                throw new InvalidDataException($"SDK distributions must be written inside {DistributionRoot}/.");
            var toolchain = toolsRoot == null ? new JObject() : JObject.Parse(File.ReadAllText(Path.Combine(toolsRoot, "toolchain.json")));
            if (toolsRoot != null) ValidateTools(toolsRoot);
            toolchain[SdkGame.Current.Id] = SourceRevision();
            var displayName = SdkGame.Current.DisplayName;
            if (string.IsNullOrWhiteSpace(displayName) || displayName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                displayName.Contains('/') || displayName.Contains('\\'))
                throw new InvalidDataException("The game display name must be a valid folder name.");
            var name = displayName.Replace(' ', '_');
            progress?.Invoke("Preparing the game's SDK content…");
            var profile = EnsureAssetProfile();
            var sourceInputs = toolsRoot == null ? DeveloperSources() : null;
            if (sourceInputs != null) sourceInputs.Fingerprint = sourceInputs.CurrentFingerprint(Hash);
            var stage = output + ".staging-" + Guid.NewGuid().ToString("N");
            var relativeSdk = toolsRoot == null ? "" : Path.Combine("Apps", displayName + " SDK");
            var sdkRoot = Path.Combine(stage, relativeSdk);
            var previous = output + ".previous";
            try
            {
                Directory.CreateDirectory(sdkRoot);
                if (File.Exists(LibraryIconPath)) File.Copy(LibraryIconPath, Path.Combine(sdkRoot, "library-icon.png"));
                // Reuse the developer connection's current previews before considering the previous SDK's cache.
                var authoringCache = toolsRoot == null && DeveloperAuthoringCache != null
                    ? SdkArtifactPathUtility.ToAbsolutePath(DeveloperAuthoringCache) : null;
                if (authoringCache == null || !Directory.Exists(authoringCache)) authoringCache = Path.Combine(output, relativeSdk, "Authoring");
                if (Directory.Exists(authoringCache)) CopyTree(authoringCache, sdkRoot + "/Authoring");
                var content = sdkRoot + "/Content";
                var compiler = sdkRoot + "/Compiler";
                var package = compiler + "/Packages/com.vellocet.sdk";
                progress?.Invoke("Exporting SDK-owned content for the add-on compiler…");
                var exported = SdkContentExporter.ExportToOutputRoot(SdkArtifactPathUtility.ToRepositoryRelativePath(content));
                if (!exported.Succeeded) throw new InvalidDataException(SdkContentExporter.BuildSummary(exported));
                var validation = SdkContentExporter.ValidateOutputRoot(SdkArtifactPathUtility.ToRepositoryRelativePath(content));
                if (!validation.Succeeded) throw new InvalidDataException(SdkContentExporter.BuildValidationSummary(validation));
                progress?.Invoke("Exporting compiler assemblies…");
                var sdk = SdkPackageExporter.ExportToOutputRoot(SdkArtifactPathUtility.ToRepositoryRelativePath(package));
                if (!sdk.Succeeded) throw new InvalidDataException(SdkPackageExporter.BuildSummary(sdk));
                Directory.Move(content + "/Assets", compiler + "/Assets");
                Directory.CreateDirectory(compiler + "/ProjectSettings");
                File.Copy(content + "/" + Constants.SdkContentManifestFileName,
                    compiler + "/ProjectSettings/VellocetSdkContentOwnership.json");
                Directory.Delete(content, true);
                progress?.Invoke("Preparing compiler dependencies…");
                EmbedPackages(compiler);
                if (SdkGame.Current.AudioRuntimeCapability == Vellocet.Sdk.Audio.AddonAudioBanks.Capability)
                {
                    if (toolsRoot == null)
                    {
                        // Local preparation uses the same installed host compiler as game map compilation.
                        var runtime = HostRuntime;
                        var host = Path.GetFullPath(Path.Combine("StereoformTools", runtime));
                        if (!File.Exists(Path.Combine(host, "Stereoform.Compiler" + (Application.platform == RuntimePlatform.WindowsEditor ? ".exe" : ""))))
                            throw new FileNotFoundException("Install the matching Stereoform host compiler before preparing the developer SDK: " + host);
                        CopyTree(host, compiler + "/StereoformTools/" + runtime);
                    }
                    else
                    {
                        var audioInputs = Path.GetFullPath(Path.Combine(SdkArtifactPathUtility.GetRepositoryRoot(), "Incoming/Stereoform"));
                        var audioBuild = JObject.Parse(File.ReadAllText(Path.Combine(audioInputs, "runtime-build.json")));
                        if ((int)audioBuild["abi"] != 2) throw new InvalidDataException("Incompatible Stereoform SDK artifact.");
                        toolchain["stereoform"] = audioBuild["revision"];
                        foreach (var runtime in SupportedRuntimes)
                            CopyTree(Path.Combine(audioInputs, "Compiler", runtime), compiler + "/StereoformTools/" + runtime);
                    }
                    File.Copy("ProjectSettings/AudioManager.asset", compiler + "/ProjectSettings/AudioManager.asset");
                }
                foreach (var setting in new[] { "ProjectVersion.txt", "TagManager.asset", "DynamicsManager.asset", "NavMeshAreas.asset" })
                    File.Copy("ProjectSettings/" + setting, compiler + "/ProjectSettings/" + setting);

                Directory.CreateDirectory(compiler + "/Assets/CustomContent");
                File.WriteAllText(compiler + "/Assets/CustomContent/.keep", "");
                var gamePath = sdkRoot + "/Authoring/game.json";
                Directory.CreateDirectory(Path.GetDirectoryName(gamePath));
                progress?.Invoke("Publishing compiler authoring catalogs…");
                var game = ExportGameProfile(profile, gamePath);
                game.Build.JsonBuildMetadata = true;
                if (toolsRoot != null) game.Build.EditorSaveLabel = null;
                PrepareCompiler(compiler, game);
                WriteAssetProfile(profile, compiler);
                WriteRenderingSettings(compiler);
                File.WriteAllBytes(gamePath, game.Serialize());
                File.WriteAllBytes(compiler + "/" + VertexSdkProject.GamePath, game.Serialize());
                WriteInstalledAddresses(compiler);
                File.Copy(package + "/LICENSE.txt", stage + "/LICENSE.txt");
                // Developer preparation needs the compiler, not copies of every desktop distribution.
                if (toolsRoot != null)
                {
                    foreach (var runtime in SupportedRuntimes)
                    {
                        CopyTree(Path.Combine(toolsRoot, "Editor", runtime), stage + "/Apps/Vertex/" + runtime);
                        CopyTree(Path.Combine(toolsRoot, "Launcher", runtime), stage + "/Launcher/" + runtime);
                    }
                }
                File.WriteAllText(stage + "/toolchain.json", toolchain.ToString());

                progress?.Invoke("Verifying the prepared compiler…");
                var inventory = new BuildInputs { Files = Directory.GetFiles(compiler, "*", SearchOption.AllDirectories)
                    .Select(path => new BuildFile { Path = Path.GetRelativePath(compiler, path).Replace('\\', '/'),
                        Bytes = new FileInfo(path).Length, Sha256 = Hash(path) }).OrderBy(file => file.Path, StringComparer.Ordinal).ToArray() };
                inventory.Validate();
                File.WriteAllBytes(sdkRoot + "/Compiler.inputs.json", BuildProtocol.Serialize(inventory));
                File.WriteAllBytes(sdkRoot + "/" + name + VertexFileNames.Sdk, new SdkInstallation
                {
                    Game = new ProfileReference { Id = game.Id, Version = game.Version, Path = "Authoring/game.json" },
                    CompilerProject = "Compiler", CompilerInputs = "Compiler.inputs.json",
                    ResourceTools = ResourceTools
                }.Serialize());
                if (sourceInputs != null)
                {
                    if (sourceInputs.CurrentFingerprint(Hash) != sourceInputs.Fingerprint) throw new CompilerInputsChangedException();
                    File.WriteAllBytes(sdkRoot + "/developer-source.json", BuildProtocol.Serialize(sourceInputs));
                }
                if (Directory.Exists(previous)) Directory.Delete(previous, true);
                if (Directory.Exists(output)) Directory.Move(output, previous);
                try { Directory.Move(stage, output); }
                catch { if (Directory.Exists(previous)) Directory.Move(previous, output); throw; }
                if (Directory.Exists(previous)) Directory.Delete(previous, true);
                Debug.Log("VERTEX_SDK_PUBLISHED: " + output + " (" + inventory.Files.Length + " verified compiler files)");
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }

        private sealed class CompilerInputsChangedException : IOException
        {
            public CompilerInputsChangedException() : base("SDK inputs changed while preparing the add-on compiler. Let the current asset changes finish, then export again.") { }
        }

        internal static void ValidateTools(string toolsRoot)
        {
            foreach (var runtime in SupportedRuntimes)
            foreach (var tool in new[]
                     {
                         "Editor/" + runtime + (runtime == "win-x64" ? "/Vertex.exe" : "/Vertex.app/Contents/MacOS/Vertex"),
                         "Launcher/" + runtime + (runtime == "win-x64" ? "/Vellocet Central.exe" : "/Vellocet Central.app/Contents/MacOS/Vellocet Central")
                     })
            {
                var path = Path.Combine(toolsRoot, tool);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                    throw new FileNotFoundException("Incomplete Vellocet Central toolkit: " + path + ". Pass the complete toolkit with -sdkToolsRoot.", path);
            }
        }

        private static string SourceRevision()
        {
            var command = new System.Diagnostics.ProcessStartInfo("git")
                { UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = SdkArtifactPathUtility.GetRepositoryRoot() };
            command.ArgumentList.Add("rev-parse"); command.ArgumentList.Add("HEAD");
            using var process = System.Diagnostics.Process.Start(command) ?? throw new IOException("Cannot read the SDK source revision.");
            var revision = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            if (process.ExitCode != 0 || revision.Length != 40) throw new IOException("Cannot read the SDK source revision.");
            return revision;
        }

        private void EmbedPackages(string compiler)
        {
            var registered = PackageInfo.GetAllRegisteredPackages().ToDictionary(package => package.name, StringComparer.Ordinal);
            var pending = new Queue<string>(new[] { "com.vellocet.sdk", GamePackage, "com.vellocet.vertex", "com.unity.render-pipelines.universal" });
            // Engine modules are part of Unity, not copied game code or remotely resolved packages.
            foreach (var package in registered.Values.Where(package => package.source == PackageSource.BuiltIn)) pending.Enqueue(package.name);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var dependencies = new JObject();
            while (pending.Count > 0)
            {
                var name = pending.Dequeue();
                if (!seen.Add(name) || name.StartsWith("com.unity.test-framework", StringComparison.Ordinal)) continue;
                if (!registered.TryGetValue(name, out var package)) throw new InvalidDataException("SDK dependency is not installed: " + name);
                foreach (var dependency in package.dependencies) pending.Enqueue(dependency.name);
                if (package.source == PackageSource.BuiltIn) dependencies[name] = package.version;
                else
                {
                    var destination = compiler + "/Packages/" + name;
                    if (name != Constants.PackageId) CopyTree(package.resolvedPath, destination);
                    var manifestPath = destination + "/package.json";
                    var manifest = JObject.Parse(File.ReadAllText(manifestPath));
                    if (manifest["dependencies"] is JObject requirements)
                        foreach (var dependency in requirements.Properties().Where(property =>
                                     property.Name.StartsWith("com.unity.test-framework", StringComparison.Ordinal)).ToArray())
                            dependency.Remove();
                    File.WriteAllText(manifestPath, manifest.ToString());
                    dependencies[name] = "file:" + name;
                }
            }
            File.WriteAllText(compiler + "/Packages/manifest.json", new JObject { ["dependencies"] = dependencies }.ToString());
        }

        private void WriteAssetProfile(VertexAssetCatalogProfile original, string compiler)
        {
            // The compiler needs asset authorization, not references to editor-only preview assets.
            var copy = ScriptableObject.CreateInstance<VertexAssetCatalogProfile>();
            copy.catalogId = original.catalogId;
            copy.catalogVersion = original.catalogVersion;
            var temporary = "Assets/VertexSdkExport-" + Guid.NewGuid().ToString("N") + ".asset";
            try
            {
                copy.folders = Constants.SdkAssetRootMappings.Where(mapping => Directory.Exists(compiler + "/" + mapping.InstalledRoot))
                    .Select(mapping => new VertexAssetFolder { folder = mapping.InstalledRoot, ownership = "base", textures = true, audio = true, text = true, data = true })
                    .Concat(new[] { "Assets/VertexSdk/BaseScripts", "Packages/" + GamePackage + "/Runtime/VSig/Libraries" }
                        .Where(folder => Directory.Exists(compiler + "/" + folder)).Select(folder => new VertexAssetFolder
                            { folder = folder, ownership = "base", materials = false, models = false, prefabs = false, text = true }))
                    .Append(new VertexAssetFolder { folder = "Assets/CustomContent", ownership = "custom", textures = true, audio = true, text = true, data = true }).ToArray();
                AssetDatabase.CreateAsset(copy, temporary);
                AssetDatabase.SaveAssetIfDirty(copy);
                Directory.CreateDirectory(compiler + "/Assets/VertexSdk");
                File.Copy(temporary, compiler + "/Assets/VertexSdk/Assets.asset");
                File.Copy(temporary + ".meta", compiler + "/Assets/VertexSdk/Assets.asset.meta");
            }
            finally { AssetDatabase.DeleteAsset(temporary); }
        }

        private static void WriteRenderingSettings(string compiler)
        {
            var pipelines = Enumerable.Range(0, QualitySettings.names.Length)
                .Select(QualitySettings.GetRenderPipelineAssetAt).Prepend(GraphicsSettings.defaultRenderPipeline)
                .Where(asset => asset).Distinct().Cast<UniversalRenderPipelineAsset>().ToArray();
            if (pipelines.Length == 0 || !GraphicsSettings.defaultRenderPipeline)
                throw new InvalidDataException("The game must supply its default URP pipeline before publishing the SDK.");
            var temporary = "Assets/VertexSdkRendering-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(temporary));
            var renderers = new Dictionary<ScriptableRendererData, ScriptableRendererData>();
            try
            {
                for (var i = 0; i < pipelines.Length; i++)
                {
                    var pipeline = UnityEngine.Object.Instantiate(pipelines[i]);
                    AssetDatabase.CreateAsset(pipeline, temporary + (i == 0 ? "/Pipeline.asset" : "/Quality-" + i + ".asset"));
                    var serialized = new SerializedObject(pipeline);
                    var list = serialized.FindProperty("m_RendererDataList");
                    for (var j = 0; j < list.arraySize; j++)
                    {
                        var slot = list.GetArrayElementAtIndex(j);
                        if (slot.objectReferenceValue is not ScriptableRendererData source) continue;
                        if (!renderers.TryGetValue(source, out var renderer))
                        {
                            renderer = UnityEngine.Object.Instantiate(source);
                            renderer.rendererFeatures.Clear();
                            AssetDatabase.CreateAsset(renderer, temporary + "/Renderer-" + renderers.Count + ".asset");
                            // Game scripts can join the URP assembly through an asmref.
                            foreach (var feature in source.rendererFeatures.Where(feature => feature &&
                                         feature.GetType().Assembly == typeof(UniversalRendererData).Assembly &&
                                         AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(feature))?.StartsWith(
                                             "Packages/com.unity.render-pipelines.universal/", StringComparison.Ordinal) == true))
                            {
                                var copy = UnityEngine.Object.Instantiate(feature);
                                AssetDatabase.AddObjectToAsset(copy, renderer);
                                renderer.rendererFeatures.Add(copy);
                            }
                            var rendererSettings = new SerializedObject(renderer);
                            rendererSettings.FindProperty("m_RendererFeatureMap").ClearArray();
                            rendererSettings.ApplyModifiedPropertiesWithoutUndo();
                            EditorUtility.SetDirty(renderer);
                            renderers.Add(source, renderer);
                        }
                        slot.objectReferenceValue = renderer;
                    }
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(pipeline);
                }
                AssetDatabase.SaveAssets();
                // Never pull game scripts or effects into the public compiler through a renderer dependency.
                foreach (var dependency in AssetDatabase.GetDependencies(Directory.GetFiles(temporary, "*.asset"), true))
                    if (!dependency.StartsWith(temporary + "/", StringComparison.Ordinal) &&
                        (!dependency.StartsWith("Packages/", StringComparison.Ordinal) ||
                         !(File.Exists(compiler + "/" + dependency) || PackageInfo.FindForAssetPath(dependency)?.source == PackageSource.BuiltIn)))
                        throw new InvalidDataException("Unpublished SDK rendering dependency: " + dependency);
                var destination = compiler + "/Assets/VertexSdk/Rendering";
                CopyTree(temporary, destination);
                // Preserve pipeline GUIDs so Unity's quality settings retain every supported graphics tier.
                for (var i = 0; i < pipelines.Length; i++)
                    File.Copy(AssetDatabase.GetAssetPath(pipelines[i]) + ".meta",
                        destination + (i == 0 ? "/Pipeline.asset.meta" : "/Quality-" + i + ".asset.meta"), true);
                File.Copy("ProjectSettings/QualitySettings.asset", compiler + "/ProjectSettings/QualitySettings.asset");
            }
            finally { AssetDatabase.DeleteAsset(temporary); }
        }

        private static void WriteInstalledAddresses(string compiler)
        {
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            if (!settings) throw new InvalidDataException("The game needs its installed base Addressables before publishing the SDK.");
            var assets = new List<VertexSdkProject.InstalledAddress>();
            foreach (var meta in Directory.GetFiles(compiler + "/Assets", "*.meta", SearchOption.AllDirectories)
                         .Concat(new[] { compiler + "/" + VertexDeveloperTextureImporter.AssetPath + ".meta" }))
            {
                if (!File.Exists(meta.Substring(0, meta.Length - 5))) continue;
                var line = File.ReadLines(meta).FirstOrDefault(value => value.StartsWith("guid: ", StringComparison.Ordinal));
                if (line == null) continue;
                var guid = line.Substring(6).Trim();
                var entry = settings.FindAssetEntry(guid);
                if (entry != null) assets.Add(new VertexSdkProject.InstalledAddress { guid = guid, address = entry.address });
            }
            File.WriteAllText(compiler + "/ProjectSettings/VertexBaseAddresses.json", JsonUtility.ToJson(new VertexSdkProject.InstalledAddresses { assets = assets.ToArray() }, true));
        }

        private static string Hash(string file)
        {
            if (!Vellocet.Sdk.Utilities.SdkFileHashUtility.TryComputeSha256(file, out var hash))
                throw new IOException("Could not hash compiler input: " + file);
            return hash;
        }

        protected static void CopyTree(string source, string destination)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new IOException("SDK distribution cannot contain directory links: " + source);
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source))
            {
                if (SdkPackageExporter.ShouldSkipPackagePath(Path.GetFileName(file))) continue;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("SDK distribution cannot contain file links: " + file);
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            }
            foreach (var directory in Directory.GetDirectories(source))
            {
                var name = Path.GetFileName(directory);
                if (SdkPackageExporter.ShouldSkipPackagePath(name)) continue;
                CopyTree(directory, Path.Combine(destination, name));
            }
        }
    }
}
