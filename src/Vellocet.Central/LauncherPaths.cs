// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

namespace Vellocet.Central;

internal sealed class LauncherPaths
{
    public LauncherPaths(string executableDirectory, string? sdk = null, string? vertex = null, PackageLibrary? packages = null)
    {
        var library = FindLibrary(executableDirectory);
        if (sdk != null && Directory.Exists(sdk))
        {
            var directory = Path.GetFullPath(sdk);
            var apps = Path.Combine(directory, "Apps");
            if (Directory.Exists(apps))
            {
                library = apps;
                Manifests = LibraryManifests(apps);
            }
            else Manifests = LocalManifests(directory);
            if (Manifests.Length == 0) throw new FileNotFoundException("No SDK manifest found in " + sdk);
        }
        else if (sdk != null) Manifests = [Path.GetFullPath(sdk)];
        else if (library != null) Manifests = LibraryManifests(library);
        else
        {
            Manifests = [];
            var current = new DirectoryInfo(executableDirectory);
            for (var i = 0; Manifests.Length == 0 && i < 8 && current != null; i++, current = current.Parent)
                Manifests = LocalManifests(current.FullName);
        }

        if (sdk == null && packages != null)
        {
            Manifests = Manifests.Concat(packages.Installed.Where(package => !package.IsSoftware)
                    .Select(packages.InstalledEntry).OfType<string>()).Distinct(StringComparer.Ordinal).ToArray();
        }

        var sdkFolder = Manifests.Length == 1 ? Directory.GetParent(Manifests[0]) : null;
        if (sdkFolder?.Parent?.Name == "Apps") library = sdkFolder.Parent.FullName;
        var editors = library == null ? Path.Combine(sdkFolder?.FullName ?? executableDirectory, "Editor")
            : Path.Combine(library, "Vertex");
        var executableName = OperatingSystem.IsMacOS() ? "Vertex.app" : OperatingSystem.IsWindows() ? "Vertex.exe" : "Vertex";
        var bundled = Path.Combine(editors, PackageLibrary.Runtime, executableName);
        var extension = packages?.ExtensionFor(sdkFolder == null ? null : Manifests[0]);
        var active = packages?.VertexExecutable(null);
        var matching = extension is null ? active : packages?.VertexExecutable(extension);
        var installed = matching ?? active;
        var editor = vertex ?? bundled;
        if (vertex == null && installed != null &&
            (extension != null || !File.Exists(bundled) && !Directory.Exists(bundled)))
        {
            editor = OperatingSystem.IsMacOS()
                ? new FileInfo(installed).Directory!.Parent!.Parent!.FullName
                : installed;
        }
        editor = Path.TrimEndingDirectorySeparator(Path.GetFullPath(editor));
        RequiredVertexVersion = vertex == null && matching == null ? extension?.VertexVersion : null;
        VertexApplication = OperatingSystem.IsMacOS() && editor.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? editor : null;
        VertexExecutable = VertexApplication == null ? editor : Path.Combine(editor, "Contents", "MacOS", "Vertex");
        OpenEditorExecutable = vertex is null && extension != null && active != null ? active : VertexExecutable;
    }

    private static string? FindLibrary(string directory)
    {
        var parent = FindLauncher(directory)?.Parent;
        var apps = parent == null ? null : Path.Combine(parent.FullName, "Apps");
        return Directory.Exists(apps) ? apps : null;
    }

    internal static DirectoryInfo? FindLauncher(string directory)
    {
        for (var current = new DirectoryInfo(directory); current?.Parent != null; current = current.Parent)
            if (current.Name == "Launcher")
                return current;
        return null;
    }

    private static string[] LibraryManifests(string library) =>
        Directory.EnumerateDirectories(library).SelectMany(folder => SdkManifests(folder))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();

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
