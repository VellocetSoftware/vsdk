// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using Vellocet.Central.Updates;

namespace Vellocet.Central;

internal sealed partial class PackageLibrary
{
    private const string AppReceiptName = ".central.json";
    private const string Plugin = "Synthmesc.vst3";
    private const string WindowsBinaries = "Synthmesc.vst3/Contents/x86_64-win";
    private static readonly string[] PluginBinaries = [Plugin, "SynthmescCore.dll", "libSkiaSharp.dll", "libHarfBuzzSharp.dll"];
    private readonly string _apps;
    private readonly string _plugins;
    private readonly string? _systemPlugins;
    private readonly string? _shortcuts;

    internal static PackageLibrary ForCurrentUser()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        var root = CentralUpdateProtocol.PackagesRoot;
        return OperatingSystem.IsWindows()
            ? new(root, Path.Combine(programs, "Vellocet"), Path.Combine(programs, "Common", "VST3"), null,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "VST3"))
            : new(root, Path.Combine(Path.GetDirectoryName(root)!, "Apps"),
                Path.Combine(home, "Library", "Audio", "Plug-Ins", "VST3"), Path.Combine(home, "Applications", "Vellocet"));
    }

    private string AppDirectory(string id) => Path.Combine(_apps, id switch
    {
        "vertex" => "Vertex",
        "stereoform" => "Stereoform",
        "synthmesc" => "Synthmesc",
        _ => throw new ArgumentException("Unknown app.", nameof(id))
    });

    // The Windows Stereoform archive already has a top-level Stereoform directory.
    private static string Payload(LibraryPackage package, string files) =>
        package.HasWrapper ? Path.Combine(files, "Stereoform") : files;

    internal static bool HasAppFiles(LibraryPackage package, string directory, bool allowPluginOnly = false)
    {
        var executable = File.Exists(Path.Combine(directory, package.AppExecutable));
        if (package.Id != "synthmesc") return executable;
        // Before 0.38 Windows shipped only the VST3. Migrate those installs without treating them as launchable.
        if (package.Runtime == "win-x64")
            return (executable || allowPluginOnly) && PluginBinaries.All(name => File.Exists(Path.Combine(directory, WindowsBinaries, name)));
        return executable && File.Exists(Path.Combine(directory, "Synthmesc.vst3/Contents/MacOS/Synthmesc"));
    }

    private static void RequireDirectory(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Central cannot replace a linked folder: {path}");
    }

    private static LibraryPackage? AppReceipt(string directory, string id)
    {
        if (!Directory.Exists(directory) || new DirectoryInfo(directory).LinkTarget != null) return null;
        var path = Path.Combine(directory, AppReceiptName);
        var receipt = ReadPackage(path, validate: true);
        return receipt?.Id == id && receipt.Runtime == Runtime && new FileInfo(path).LinkTarget == null ? receipt : null;
    }

    private void RequireClosed(LibraryPackage package)
    {
        var app = AppDirectory(package.Id) + Path.DirectorySeparatorChar;
        var legacy = Path.Combine(_root, package.Id) + Path.DirectorySeparatorChar;
        if (RunningSoftware(package) is not { } running || running.Any(path =>
            path.StartsWith(app, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(legacy, StringComparison.OrdinalIgnoreCase) ||
            (_shortcuts != null && path.StartsWith(_shortcuts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException($"Close {package.Name} and try again.");
    }

    // Never replace a manual installation. Only remove a link if its destination still matches.
    private static bool PointsTo(string path, string target) =>
        new DirectoryInfo(path).LinkTarget is { } link && Path.IsPathFullyQualified(link) &&
        string.Equals(Path.GetFullPath(link), Path.GetFullPath(target),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void Unlink(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.Delete(path);
        else File.Delete(path);
    }

    private static void Link(string path, string target)
    {
        if (PointsTo(path, target)) return;
        if (Path.Exists(path) || new DirectoryInfo(path).LinkTarget != null)
            throw new IOException($"Another installation already exists at {path}. Move it aside and check for updates.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        // Junctions work without Developer Mode or administrator privileges.
        var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /v:off /c mklink /J \"%CENTRAL_LINK%\" \"%CENTRAL_TARGET%\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            Environment = { ["CENTRAL_LINK"] = path, ["CENTRAL_TARGET"] = target }
        };
        using var process = Process.Start(command) ?? throw new IOException("Could not create an app junction.");
        process.WaitForExit();
        if (process.ExitCode != 0 || !PointsTo(path, target)) throw new IOException($"Could not link {path}.");
    }

    private IEnumerable<(string Path, string Target)> AppLinks(LibraryPackage package)
    {
        var directory = AppDirectory(package.Id);
        if (package.Id == "synthmesc")
            yield return (Path.Combine(_plugins, Plugin), Path.Combine(directory, Plugin));
        if (_shortcuts != null)
        {
            var bundle = Path.GetFileName(directory) + ".app";
            yield return (Path.Combine(_shortcuts, bundle), Path.Combine(directory, bundle));
        }
    }

    internal string RevealTarget(string entry)
    {
        if (_shortcuts == null) return entry;
        var shortcut = Path.Combine(_shortcuts, Path.GetFileName(entry));
        return PointsTo(shortcut, entry) ? shortcut : entry;
    }

    internal string PluginLocation
    {
        get
        {
            if (SystemPluginInstalled) return Path.Combine(_systemPlugins!, Plugin);
            var target = Path.Combine(AppDirectory("synthmesc"), Plugin);
            var path = Path.Combine(_plugins, Plugin);
            return PointsTo(path, target) ? path : target;
        }
    }

    private string SystemReceipt => Path.Combine(_root, "synthmesc", "system-vst3.json");
    internal bool SystemPluginInstalled => _systemPlugins != null && File.Exists(SystemReceipt) &&
        Directory.Exists(Path.Combine(_systemPlugins, Plugin));

    private static string BundleManifest(string folder)
    {
        RequireDirectory(folder);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Cannot copy a linked plug-in file: {item.FullName}");
            if (item is not FileInfo file) continue;
            using var stream = file.OpenRead();
            files.Add(Path.GetRelativePath(folder, file.FullName), Convert.ToHexString(SHA256.HashData(stream)));
        }
        return JsonSerializer.Serialize(files);
    }

    internal void InstallSystemPlugin(LibraryPackage package, Action<string, string> copy)
    {
        if (_systemPlugins == null || !Path.IsPathFullyQualified(_systemPlugins) || package.Id != "synthmesc")
            throw new InvalidOperationException("System VST3 installation is unavailable.");
        var root = Path.Combine(_root, package.Id);
        RequireDirectory(root);
        using var installLock = LockInstallation(root);
        var app = AppDirectory(package.Id);
        RequireDirectory(_apps);
        if (AppReceipt(app, package.Id) != package || !HasAppFiles(package, app, allowPluginOnly: true) || !UnchangedSize(app, package))
            throw new IOException("Check the Synthmesc installation before copying the VST3.");
        var source = Path.Combine(app, Plugin);
        var target = Path.Combine(_systemPlugins, Plugin);
        var manifest = BundleManifest(source);
        if (Directory.Exists(_systemPlugins)) RequireDirectory(_systemPlugins);
        if (Path.Exists(target) || new DirectoryInfo(target).LinkTarget != null)
        {
            var previous = SystemPluginInstalled ? File.ReadAllText(SystemReceipt) : null;
            if (previous == null || previous != BundleManifest(target))
                throw new IOException($"Move the existing or modified plug-in aside first: {target}");
            if (previous == manifest) return;
        }

        if (Directory.Exists(_systemPlugins))
            copy(source, target);
        else
        {
            // The shell copy requires an existing parent, even on the first VST3 installation.
            var staging = Directory.CreateTempSubdirectory();
            try
            {
                FileSystem.CopyDirectory(source, Path.Combine(staging.FullName, Plugin));
                copy(staging.FullName, _systemPlugins);
            }
            finally { staging.Delete(true); }
        }
        if (BundleManifest(target) != manifest)
            throw new IOException($"The system copy is incomplete. Move it aside and try again: {target}");
        WriteLocalFile(SystemReceipt, manifest);
        var link = Path.Combine(_plugins, Plugin);
        if (PointsTo(link, source)) Unlink(link);
    }

    // Vertex pins exact SDK manifests in maps. A movable display link must never replace a project pin.
    private string? ExtensionLink(string id)
    {
        var name = id switch
        {
            "aneurism-iv" => "ANEURISM IV SDK",
            "grimwar" => "Grimwar SDK",
            "grimwar-playtest" => "Grimwar Playtest SDK",
            _ => null
        };
        return name == null ? null : Path.Combine(Path.GetDirectoryName(_root)!, "Extensions", name);
    }

    internal string ExtensionLocation(LibraryPackage package, string manifest)
    {
        var link = ExtensionLink(package.Id);
        return link != null && PointsTo(link, Path.GetDirectoryName(manifest)!)
            ? Path.Combine(link, Path.GetFileName(manifest)) : manifest;
    }

    internal string ResolveManifest(string manifest)
    {
        foreach (var package in Installed.Where(p => !p.IsSoftware))
        {
            if (InstalledEntry(package) is { } pinned &&
                string.Equals(manifest, ExtensionLocation(package, pinned),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return pinned;
        }
        return manifest;
    }

    private string? LinkExtension(string root, LibraryPackage package, bool remove = false)
    {
        if (ExtensionLink(package.Id) is not { } link || InstalledEntry(package) is not { } entry) return null;
        var target = Path.GetDirectoryName(entry)!;
        if (!remove && PointsTo(link, target)) return null;
        try
        {
            if (ManagedVersions(root, package).Any(version =>
                PointsTo(link, Path.Combine(VersionDirectory(version), "files")))) Unlink(link);
            if (!remove) Link(link, target);
            return null;
        }
        catch (Exception error) when (!remove && error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return error.Message;
        }
    }

    internal string? MaintainInstallations()
    {
        string? notice = null;
        foreach (var id in new[] { "vertex", "stereoform", "synthmesc", "aneurism-iv", "grimwar", "grimwar-playtest" })
        {
            var root = Path.Combine(_root, id);
            if (!Directory.Exists(root)) continue;
            try
            {
                RequireDirectory(root);
                using var installLock = LockInstallation(root);
                var warning = CentralUpdateProtocol.IsSoftware(id) ? MaintainApp(root) :
                    ReadInstalled(root) is { } sdk ? LinkExtension(root, sdk) : null;
                notice ??= warning;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                notice ??= error.Message;
            }
        }
        return notice;
    }

    private string? MaintainApp(string root)
    {
        var id = Path.GetFileName(root);
        var directory = AppDirectory(id);
        var backup = Path.Combine(root, "Previous");
        if (Directory.Exists(_apps)) RequireDirectory(_apps);
        var prior = AppReceipt(backup, id);
        if (prior != null && !Directory.Exists(directory) && HasAppFiles(prior, backup, allowPluginOnly: true))
            Directory.Move(backup, directory);

        var app = AppReceipt(directory, id);
        if (app == null)
        {
            var legacy = ReadInstalled(root);
            if (legacy == null) return null;
            var version = VersionDirectory(legacy);
            RequireDirectory(version);
            if (ReadPackage(Path.Combine(version, ReceiptName), validate: true) != legacy)
                throw new IOException($"Cannot verify the existing {legacy.Name} installation.");
            var files = Path.Combine(version, "files");
            if (legacy.HasWrapper) RequireDirectory(files);
            RequireDirectory(Payload(legacy, files));
            ActivateApp(root, legacy, Payload(legacy, files));
            app = legacy;
        }
        if (!HasAppFiles(app, directory, allowPluginOnly: true)) return $"Reinstall {app.Name} to restore its missing files.";
        if (prior != null && Directory.Exists(backup)) DeleteApp(backup, prior);
        var current = Path.Combine(root, CurrentName);
        var legacyReceipt = Path.Combine(root, "legacy.json");
        if (File.Exists(current) && !File.Exists(legacyReceipt)) File.Move(current, legacyReceipt);
        var old = ReadPackage(legacyReceipt, validate: true);
        foreach (var version in ManagedVersions(root, app))
        {
            var files = Path.Combine(VersionDirectory(version), "files");
            if (old?.Sha256 == version.Sha256 && old.Id == id)
            {
                // Preserve existing shortcuts and saved host paths, without another copy of the app.
                if (version.HasWrapper && Directory.Exists(files)) RequireDirectory(files);
                var link = Payload(version, files);
                if (!Directory.Exists(link) && new DirectoryInfo(link).LinkTarget == null) Link(link, directory);
                continue;
            }
            if (!Directory.Exists(files) || new DirectoryInfo(files).LinkTarget != null ||
                SoftwareOrder(version).CompareTo(SoftwareOrder(app)) > 0) continue;
            RequireClosed(app);
            if (UnchangedSize(files, version)) RemoveVersion(version);
        }

        if (id == "synthmesc" && SystemPluginInstalled)
        {
            RequireDirectory(_systemPlugins!);
            var manifest = File.ReadAllText(SystemReceipt);
            if (BundleManifest(PluginLocation) != manifest)
                return $"The system VST3 has changed. Check {PluginLocation} before updating.";
            var link = Path.Combine(_plugins, Plugin);
            if (PointsTo(link, Path.Combine(directory, Plugin))) Unlink(link);
            return BundleManifest(Path.Combine(directory, Plugin)) == manifest
                ? null : "Choose Repair plug-in in Synthmesc’s menu to update the installed plug-in.";
        }
        string? warning = null;
        foreach (var (path, target) in AppLinks(app))
        {
            try { Link(path, target); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                warning ??= error.Message;
            }
        }
        return warning;
    }

    // Moving a verified directory also moves its receipt. A crash between the two renames
    // leaves Previous recoverable before the next library refresh, even when offline.
    private void ActivateApp(string root, LibraryPackage package, string files)
    {
        var directory = AppDirectory(package.Id);
        Directory.CreateDirectory(_apps);
        RequireDirectory(_apps);
        var backup = Path.Combine(root, "Previous");
        var existing = AppReceipt(directory, package.Id);
        if (Directory.Exists(directory) && existing == null)
            throw new IOException($"Central does not own {directory}. Move it aside before installing.");
        RequireClosed(package);
        if (package.Id == "synthmesc" && package.Runtime == "win-x64" && existing?.Sha256 == package.Sha256 &&
            !HasAppFiles(package, directory))
        {
            // Restore missing siblings only from the same verified release, without replacing user files.
            var binary = Path.Combine(directory, WindowsBinaries);
            RequireDirectory(Path.Combine(directory, Plugin));
            RequireDirectory(Path.Combine(directory, Plugin, "Contents"));
            RequireDirectory(binary);
            foreach (var name in PluginBinaries)
                if (!File.Exists(Path.Combine(binary, name)))
                    File.Copy(Path.Combine(files, WindowsBinaries, name), Path.Combine(binary, name));
            var executable = Path.Combine(directory, package.AppExecutable);
            if (!File.Exists(executable)) File.Copy(Path.Combine(files, package.AppExecutable), executable);
            return;
        }
        if (existing != null && !UnchangedSize(directory, existing))
            throw new IOException($"Files have changed in {directory}. Move your files out before updating.");
        var receipt = Path.Combine(files, AppReceiptName);
        if (!File.Exists(receipt))
        {
            using var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(stream, package, Json);
        }
        if (AppReceipt(files, package.Id) != package)
            throw new IOException($"Cannot verify the {package.Name} installation receipt.");
        if (existing != null) Directory.Move(directory, backup);
        try
        {
            Directory.Move(files, directory);
        }
        catch
        {
            if (existing != null) Directory.Move(backup, directory);
            throw;
        }
    }

    private static (long Order, long ReleasedAt) SoftwareOrder(LibraryPackage package) =>
        (package.IsVertex ? package.ReleaseOrder.GetValueOrDefault() : 0, package.ReleasedAt.GetValueOrDefault());

    private static bool UnchangedSize(string directory, LibraryPackage package)
    {
        long bytes = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            if (item is FileInfo file && file.Name != ".DS_Store" && file.FullName != Path.Combine(directory, AppReceiptName))
                bytes += file.Length;
        }
        return bytes == package.UnpackedBytes;
    }

    private static void DeleteApp(string directory, LibraryPackage package)
    {
        if (AppReceipt(directory, package.Id) != package || !UnchangedSize(directory, package))
            throw new IOException($"Central left modified files in {directory}.");
        Directory.Delete(directory, recursive: true);
    }

    private void RemoveApp(string root, LibraryPackage package, Action<string>? removePlugin)
    {
        if (ReadInstalled(root) != package)
            throw new IOException("The installation changed. Refresh the library and try again.");
        RequireClosed(package);
        if (Directory.Exists(_apps)) RequireDirectory(_apps);
        var directory = AppDirectory(package.Id);
        var backup = Path.Combine(root, "Previous");
        if (AppReceipt(backup, package.Id) is { } prior) DeleteApp(backup, prior);
        if (AppReceipt(directory, package.Id) != null && !UnchangedSize(directory, package))
            throw new IOException($"Files have changed in {directory}. Move your files out before uninstalling.");
        var versions = ManagedVersions(root, package).ToArray();
        if (AppReceipt(directory, package.Id) == null && !versions.Contains(package))
            throw new IOException($"Cannot verify the existing {package.Name} installation.");
        if (package.Id == "synthmesc" && SystemPluginInstalled && removePlugin != null)
        {
            RequireDirectory(_systemPlugins!);
            var target = PluginLocation;
            if (BundleManifest(target) == File.ReadAllText(SystemReceipt))
            {
                removePlugin(target);
                if (Path.Exists(target)) throw new IOException($"Could not remove {target}.");
            }
            File.Delete(SystemReceipt);
        }
        foreach (var version in versions)
        {
            var files = Path.Combine(VersionDirectory(version), "files");
            if (version.HasWrapper && Directory.Exists(files)) RequireDirectory(files);
            var link = Payload(version, files);
            if (PointsTo(link, directory))
            {
                Unlink(link);
                if (version.HasWrapper && Directory.EnumerateFileSystemEntries(files).Any())
                    throw new IOException($"Central left other files in {files}.");
            }
            else if (new DirectoryInfo(files).LinkTarget != null || Directory.Exists(files) && !UnchangedSize(files, version))
                throw new IOException($"Central left modified files in {files}.");
            RemoveVersion(version);
        }
        if (AppReceipt(directory, package.Id) != null) DeleteApp(directory, package);
        foreach (var (path, target) in AppLinks(package))
            if (PointsTo(path, target)) Unlink(path);
        File.Delete(Path.Combine(root, CurrentName));
        File.Delete(Path.Combine(root, "legacy.json"));
    }
}
