// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

namespace Vellocet.Central;

internal sealed class LauncherPaths
{
    public LauncherPaths(string? sdk, string? vertex, PackageLibrary packages)
    {
        if (sdk == null)
            Manifests = packages.Installed.Where(p => !p.IsSoftware).Select(packages.InstalledEntry).OfType<string>().ToArray();
        else if (Directory.Exists(sdk))
        {
            Manifests = LocalManifests(Path.GetFullPath(sdk));
            if (Manifests.Length == 0) throw new FileNotFoundException("No SDK manifest found in " + sdk);
        }
        else Manifests = [Path.GetFullPath(sdk)];

        if (sdk != null) Manifests = Manifests.Select(packages.ResolveManifest).ToArray();
        var extension = Manifests.Length == 1 ? packages.ExtensionFor(Manifests[0]) : null;
        var active = packages.VertexExecutable(null);
        var matching = packages.VertexExecutable(extension);
        RequiredVertexVersion = vertex == null && matching == null ? extension?.VertexVersion : null;
        var editor = vertex == null ? matching : Path.TrimEndingDirectorySeparator(Path.GetFullPath(vertex));
        VertexApplication = OperatingSystem.IsMacOS() && editor != null
            ? editor.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? editor :
                editor.EndsWith("/Contents/MacOS/Vertex", StringComparison.Ordinal) ? new FileInfo(editor).Directory!.Parent!.Parent!.FullName : null
            : null;
        VertexExecutable = VertexApplication == null ? editor ?? "" : Path.Combine(VertexApplication, "Contents", "MacOS", "Vertex");
        OpenEditorExecutable = vertex == null ? active ?? "" : VertexExecutable;
    }

    private static string[] LocalManifests(string directory)
    {
        var manifests = SdkManifests(directory).ToList();
        var workspace = Path.Combine(directory, "Vertex");
        if (Directory.Exists(workspace)) manifests.AddRange(SdkManifests(workspace));
        return manifests.ToArray();
    }

    private static IEnumerable<string> SdkManifests(string directory)
    {
        var files = Directory.EnumerateFiles(directory).ToArray();
        var canonical = files.Where(file => file.EndsWith(".vxsdk", StringComparison.OrdinalIgnoreCase)).ToArray();
        var names = canonical.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return canonical.Concat(files.Where(file => file.EndsWith(".vertexsdk", StringComparison.OrdinalIgnoreCase) &&
                                                    !names.Contains(Path.GetFileNameWithoutExtension(file))));
    }

    public string[] Manifests { get; }
    public string Manifest => Manifests.Length switch
    {
        1 => Manifests[0],
        0 => throw new FileNotFoundException("Install an extension in Vellocet Central or choose a local SDK."),
        _ => throw new InvalidDataException("Multiple SDK manifests found. Select one with --sdk.")
    };
    public string InstallRoot => Path.GetDirectoryName(Manifest)!;
    public string VertexExecutable { get; }
    public string OpenEditorExecutable { get; }
    public string? VertexApplication { get; }
    public string? RequiredVertexVersion { get; }
}
