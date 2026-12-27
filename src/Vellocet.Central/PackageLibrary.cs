// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vellocet.Central.Updates;

namespace Vellocet.Central;

internal readonly record struct InstallProgress(string Phase, int? Percent = null,
    double? BytesPerSecond = null, long RemainingBytes = 0);

internal enum PackageAccess { Public, Steam, License }

internal sealed record LibraryPackage(
    string Id, string Name, string Version, string Runtime, long Bytes, long UnpackedBytes,
    string Sha256, Uri Download, bool BrowserDownload,
    string? SdkManifest, string? VertexVersion,
    long? ReleasedAt = null, long? ReleaseOrder = null, long? VertexMinReleaseOrder = null, int? VertexSdkApi = null,
    bool? RequiresLicense = null)
{
    internal PackageAccess Access => AccessFor(Id, RequiresLicense);

    internal static PackageAccess AccessFor(string id, bool? requiresLicense = null) => id switch
    {
        "vertex" => PackageAccess.Public,
        "stereoform" or "synthmesc" => PackageAccess.License,
        _ => requiresLicense == true ? PackageAccess.License : PackageAccess.Steam
    };

    internal bool IsVertex => Id == "vertex";
    internal bool IsSoftware => CentralUpdateProtocol.IsSoftware(Id);

    internal string EntryPoint => SdkManifest ?? ((Id, Runtime) switch
    {
        ("vertex", "win-x64") => "Vertex.exe",
        ("vertex", _) => "Vertex.app/Contents/MacOS/Vertex",
        ("stereoform", "win-x64") => "Stereoform/Stereoform.Desktop.exe",
        ("stereoform", _) => "Stereoform.app/Contents/MacOS/Stereoform.Desktop",
        ("synthmesc", "win-x64") => "Synthmesc.exe",
        ("synthmesc", _) => "Synthmesc.app/Contents/MacOS/Synthmesc",
        _ => throw new InvalidDataException("The package has no supported application."),
    });

    internal bool HasWrapper => Id == "stereoform" && Runtime == "win-x64";
    internal string AppExecutable => HasWrapper ? Path.GetFileName(EntryPoint) : EntryPoint;

    internal bool IsNewerThan(LibraryPackage installed)
    {
        if (Sha256 == installed.Sha256) return false;
        if (IsVertex) return Version != installed.Version && ReleaseOrder > installed.ReleaseOrder;
        return ReleasedAt > installed.ReleasedAt;
    }
}

internal sealed record PackageCatalog(int FormatVersion, LibraryPackage[] Packages,
    string[]? BuildProducts = null, string[]? LicenseProducts = null);

internal sealed record GameBuildChoice(string Product, string Build)
{
    public override string ToString() => Product == "" ? "Automatic (installed game)" :
        (Product == "grimwar-playtest" ? "Grimwar Playtest · " : Product == "grimwar" ? "Grimwar · " : "") + "Build " + Build;
}

internal sealed partial class PackageLibrary
{
    private const string ReceiptName = "package.json";
    private const string CurrentName = "current.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Downloads = new();
    private readonly string _root;
    private static readonly SemaphoreSlim CatalogRefresh = new(1, 1);
    private const string CatalogOrigin = "https://central.vellocetsoftware.com/central";

    internal static string Runtime { get; } =
        (OperatingSystem.IsMacOS() ? "osx-" : OperatingSystem.IsWindows() ? "win-" : "linux-") +
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    internal PackageLibrary(string root, string apps, string plugins, string? shortcuts, string? systemPlugins = null)
    {
        _root = root;
        _apps = apps;
        _plugins = plugins;
        _systemPlugins = systemPlugins;
        _shortcuts = shortcuts;
    }

    private static readonly HttpClient CatalogClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 256 * 1024
    };

    internal async Task<bool> RefreshCatalogAsync()
    {
        await CatalogRefresh.WaitAsync().ConfigureAwait(false);
        try
        {
            var games = InstalledGameBuilds.Find();
            var targets = new Dictionary<string, GameBuildChoice>();
            foreach (var group in new[] { "aneurism-iv", "grimwar" })
            {
                var file = TargetFile(group);
                if (!File.Exists(file)) continue;
                var fields = File.ReadAllLines(file);
                if (fields.Length != 2 || !ProductsFor(group).Contains(fields[0]) || !ValidBuild(fields[1])) continue;
                games[fields[0]] = fields[1];
                targets[group] = new(fields[0], fields[1]);
            }
            var query = string.Join("&", games.Select(game => game.Key + "=" + game.Value));
            var json = await CatalogClient.GetStringAsync(CatalogOrigin + "/catalog?synthmesc=1" +
                (query.Length == 0 ? "" : "&" + query));
            if (!ApplyCatalog(json)) return false;
            GameBuilds = games;
            Targets = targets;
            return true;
        }
        catch (Exception error) when (CatalogError(error) || error is HttpRequestException or TaskCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
        finally { CatalogRefresh.Release(); }
    }

    private static bool ValidBuild(string build) => build.Length is > 0 and <= 19 && build[0] != '0' && build.All(char.IsAsciiDigit);

    private static string[] ProductsFor(string group) => group switch
    {
        "aneurism-iv" => ["aneurism-iv"],
        "grimwar" => ["grimwar", "grimwar-playtest"],
        _ => throw new ArgumentException("Unknown game.", nameof(group))
    };

    private string TargetFile(string group) => Path.Combine(_root, group, "target-build.txt");

    internal static async Task<GameBuildChoice[]> BuildChoicesAsync(string group)
    {
        var choices = new List<GameBuildChoice> { new("", "") };
        foreach (var product in ProductsFor(group))
        {
            var json = await CatalogClient.GetStringAsync(CatalogOrigin + "/builds/" + product);
            var builds = JsonSerializer.Deserialize<string[]>(json) ?? [];
            choices.AddRange(builds.Where(ValidBuild).Select(build => new GameBuildChoice(product, build)));
        }
        return choices.ToArray();
    }

    internal void ChooseBuild(string group, GameBuildChoice choice)
    {
        var products = ProductsFor(group);
        var path = TargetFile(group);
        if (choice.Product.Length == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        if (!products.Contains(choice.Product) || !ValidBuild(choice.Build)) throw new InvalidDataException("Invalid game build.");
        WriteLocalFile(path, choice.Product + Environment.NewLine + choice.Build + Environment.NewLine);
    }

    internal static void WriteLocalFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static bool CatalogError(Exception error) => error is JsonException or IOException or InvalidDataException or ArgumentException;

    internal bool ApplyCatalog(string json)
    {
        var catalog = JsonSerializer.Deserialize<PackageCatalog>(json, Json);
        if (catalog is not { FormatVersion: 1, Packages: not null } || catalog.Packages.Any(p => p == null)) return false;
        var updates = catalog.Packages.Where(p => p.Runtime == Runtime).ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var package in updates.Values)
        {
            Validate(package);
            if (!package.BrowserDownload || package.Download.GetLeftPart(UriPartial.Authority) != "https://central.vellocetsoftware.com" ||
                !package.Download.AbsolutePath.StartsWith("/central/download/", StringComparison.Ordinal)) return false;
        }
        BuildProducts = catalog.BuildProducts ?? [];
        Available = updates.Values.Select(package => package with
        {
            RequiresLicense = catalog.LicenseProducts?.Contains(package.Id)
        }).ToArray();
        return true;
    }

    internal IReadOnlyDictionary<string, GameBuildChoice> Targets { get; private set; } = new Dictionary<string, GameBuildChoice>();
    internal string[] BuildProducts { get; private set; } = [];

    internal IReadOnlyDictionary<string, string> GameBuilds { get; private set; } = new Dictionary<string, string>();

    internal LibraryPackage[] Available { get; private set; } = [];

    internal IEnumerable<LibraryPackage> Installed => Directory.Exists(_root)
        ? Directory.EnumerateDirectories(_root).Select(ReadInstalled)
            .OfType<LibraryPackage>()
        : [];

    internal string? InstalledEntry(LibraryPackage? package)
    {
        if (package is null) return null;
        if (package.IsSoftware && AppReceipt(AppDirectory(package.Id), package.Id) is { } installed)
        {
            var app = AppDirectory(package.Id);
            return installed.Sha256 == package.Sha256 && HasAppFiles(package, app) ? Path.Combine(app, package.AppExecutable) : null;
        }
        var files = Path.Combine(VersionDirectory(package), "files");
        return HasRequiredFiles(package, files) ? Path.Combine(files, package.EntryPoint) : null;
    }

    internal LibraryPackage? ExtensionFor(string? manifest) => manifest == null ? null :
        Installed.FirstOrDefault(package => !package.IsSoftware && InstalledEntry(package) == manifest);

    internal string? VertexExecutable(LibraryPackage? extension)
    {
        var editor = Installed.FirstOrDefault(package => package.IsVertex);
        if (editor == null || extension != null && (extension.VertexSdkApi != editor.VertexSdkApi ||
            !(editor.ReleaseOrder >= extension.VertexMinReleaseOrder))) return null;
        return InstalledEntry(editor);
    }

    internal bool IsUpdateAvailable(string id, string applicationDirectory)
    {
        if (!CentralUpdateProtocol.IsSoftware(id) || !Path.IsPathFullyQualified(applicationDirectory)) return false;

        var installed = ReadInstalled(Path.Combine(_root, id));
        var current = InstalledEntry(installed);
        var release = Available.FirstOrDefault(package => package.Id == id);
        if (installed?.Id != id || current == null || release == null || !release.IsNewerThan(installed)) return false;

        var runningDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory));
        return string.Equals(Path.GetDirectoryName(current), runningDirectory,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    internal async Task<string?> InstallAsync(LibraryPackage package, string? source, IProgress<InstallProgress> progress, CancellationToken cancellation, Uri? authorizedDownload = null)
    {
        if (!Available.Contains(package)) throw new InvalidDataException($"{package.Name} is unavailable for this computer.");
        if (source is null && package.Access != PackageAccess.Public && authorizedDownload is null)
            throw new InvalidOperationException($"Sign in to install {package.Name}.");

        var root = Path.Combine(_root, package.Id);
        Directory.CreateDirectory(root);
        RequireDirectory(root);
        using var installLock = LockInstallation(root);
        if (package.IsSoftware)
        {
            var warning = MaintainApp(root);
            if (ReadInstalled(root) is { } active)
            {
                if (active.Sha256 == package.Sha256 && active.Version == package.Version)
                {
                    if (InstalledEntry(active) != null) return warning;
                }
                else if (!package.IsNewerThan(active))
                    throw new InvalidOperationException("This release cannot replace the installed " + active.Name + ".");
                RequireClosed(active);
            }
        }

        var version = VersionDirectory(package);
        var staging = Path.Combine(root, "staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            if (package.IsSoftware || InstalledEntry(package) is null)
            {
                var zip = Path.Combine(staging, "download.zip");
                if (source is null)
                    await DownloadAsync(Downloads, authorizedDownload ?? package.Download, zip, package.Bytes, progress, cancellation)
                        .ConfigureAwait(false);
                else
                {
                    await using var input = File.OpenRead(source);
                    await using var output = File.Create(zip);
                    await CopyAsync(input, output, package.Bytes, progress, downloading: false, cancellation).ConfigureAwait(false);
                }

                var candidate = Path.Combine(staging, "candidate");
                var files = Path.Combine(candidate, "files");
                await Task.Run(() => Extract(package, zip, files, progress, cancellation), cancellation).ConfigureAwait(false);
                if (package.IsSoftware)
                {
                    cancellation.ThrowIfCancellationRequested();
                    progress.Report(new InstallProgress("Installing"));
                    ActivateApp(root, package, Payload(package, files));
                    try { return MaintainApp(root); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
                    {
                        // Activation committed. Maintenance will retry cleanup on the next refresh.
                        return error.Message;
                    }
                }
                File.WriteAllText(Path.Combine(candidate, ReceiptName), JsonSerializer.Serialize(package, Json));
                cancellation.ThrowIfCancellationRequested();
                if (Directory.Exists(version)) Directory.Move(version, Path.Combine(staging, "incomplete-version"));
                Directory.Move(candidate, version);
            }

            cancellation.ThrowIfCancellationRequested();
            progress.Report(new InstallProgress("Installing"));
            var receipt = Path.Combine(staging, CurrentName);
            File.WriteAllText(receipt, JsonSerializer.Serialize(package, Json));
            File.Move(receipt, Path.Combine(root, CurrentName), overwrite: true);
            return LinkExtension(root, package);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (IOException) { /* The staging directory is never treated as installed. */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static FileStream LockInstallation(string root) =>
        File.Open(Path.Combine(root, "install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    internal void Uninstall(LibraryPackage package, Action<string>? removePlugin = null)
    {
        Validate(package);
        var root = Path.Combine(_root, package.Id);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The installation folder is a link.");

        using var installLock = LockInstallation(root);
        if (package.IsSoftware)
        {
            RemoveApp(root, package, removePlugin);
            return;
        }
        var current = Path.Combine(root, CurrentName);
        var versions = ManagedVersions(root, package).ToArray();
        if (ReadInstalled(root) != package || !versions.Any(entry => entry.Sha256 == package.Sha256))
            throw new IOException("The installation changed. Refresh the library and try again.");

        var app = Installed.FirstOrDefault(p => p.IsVertex);
        if (app != null && (RunningSoftware(app) is not { } running || running.Count != 0))
            throw new InvalidOperationException($"Close {app.Name} and try again.");

        LinkExtension(root, package, remove: true);
        // Keep the active version usable if removing a retained version fails.
        foreach (var version in versions.OrderBy(entry => entry.Sha256 == package.Sha256))
            RemoveVersion(version);
        File.Delete(current);
    }

    private static IEnumerable<LibraryPackage> ManagedVersions(string root, LibraryPackage active)
    {
        foreach (var directory in new DirectoryInfo(root).EnumerateDirectories())
        {
            if (directory.Name.Length != 64 || !directory.Name.All(Uri.IsHexDigit) ||
                (directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var receipt = Path.Combine(directory.FullName, ReceiptName);
            var package = ReadPackage(receipt, validate: true);
            if (package?.Id == active.Id && package.Runtime == active.Runtime && package.Sha256 == directory.Name)
                yield return package;
        }
    }

    private void RemoveVersion(LibraryPackage package)
    {
        var directory = VersionDirectory(package);
        var files = Path.Combine(directory, "files");
        if (Directory.Exists(files))
        {
            if ((File.GetAttributes(files) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The package files folder is a link.");
            Directory.Delete(files, recursive: true);
        }
        File.Delete(Path.Combine(directory, ReceiptName));
        if (OperatingSystem.IsMacOS()) File.Delete(Path.Combine(directory, ".DS_Store"));
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    private static List<string>? RunningSoftware(LibraryPackage package)
    {
        var name = OperatingSystem.IsWindows() ? Path.GetFileNameWithoutExtension(package.EntryPoint) :
            Path.GetFileName(package.EntryPoint);
        var processes = new List<Process>();
        var running = new List<string>();
        try
        {
            processes.AddRange(Process.GetProcessesByName(name));
            // macOS can fall back to a truncated name if the executable path is inaccessible.
            if (OperatingSystem.IsMacOS() && name.Length > 15)
                processes.AddRange(Process.GetProcessesByName(name[..15]));
            foreach (var process in processes)
            {
                if (process.HasExited) continue;
                if (process.MainModule?.FileName is not { Length: > 0 } path) return null;
                running.Add(path);
            }
            return running;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            // A process may be starting, stopping, or inaccessible. Retry rather than assuming it is unused.
            return null;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    internal static async Task DownloadAsync(HttpClient client, Uri url, string path, long expectedBytes,
        IProgress<InstallProgress> progress, CancellationToken cancellation)
    {
        await using var output = File.Create(path);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                var offset = output.Position;
                if (offset > 0) request.Headers.Range = new(offset, null);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    var range = response.Content.Headers.ContentRange;
                    if (range is not { Unit: "bytes" } || range.From != offset || range.To != expectedBytes - 1 ||
                        range.Length != expectedBytes)
                        throw new InvalidDataException("The server returned an unexpected part of the download.");
                }
                else if (offset > 0)
                {
                    // A server that ignores Range sends the entire archive again.
                    output.SetLength(0);
                }

                await using var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
                await CopyAsync(input, output, expectedBytes, progress, downloading: true, cancellation).ConfigureAwait(false);
                return;
            }
            catch (HttpRequestException error) when (attempt < 3 && (error.HttpRequestError is
                HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded || error.InnerException is IOException))
            {
                cancellation.ThrowIfCancellationRequested();
                progress.Report(new InstallProgress("Reconnecting…"));
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellation).ConfigureAwait(false);
            }
        }
    }

    private static async Task CopyAsync(Stream input, FileStream output, long expectedBytes, IProgress<InstallProgress> progress,
        bool downloading, CancellationToken cancellation)
    {
        var buffer = new byte[128 * 1024];
        var bytes = output.Position;
        var percent = -1;
        var sample = Stopwatch.StartNew();
        var sampleBytes = bytes;
        double? speed = null;
        while (true)
        {
            int count;
            try { count = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false); }
            catch (IOException error) when (downloading)
            {
                cancellation.ThrowIfCancellationRequested();
                if (bytes == expectedBytes) return;
                throw new HttpRequestException(HttpRequestError.ResponseEnded, "Download interrupted.", error);
            }
            if (count == 0) break;
            bytes += count;
            if (bytes > expectedBytes) throw new InvalidDataException("The archive is larger than the published download.");
            await output.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
            var next = (int)(100.0 * bytes / expectedBytes);
            var elapsed = sample.Elapsed.TotalSeconds;
            if (next == percent && elapsed < 1) continue;
            if (elapsed >= 1)
            {
                var rate = (bytes - sampleBytes) / elapsed;
                speed = speed is double last ? last * 0.75 + rate * 0.25 : rate;
                sampleBytes = bytes;
                sample.Restart();
            }
            percent = next;
            progress.Report(new InstallProgress("Transferring", percent, speed, expectedBytes - bytes));
        }
        if (bytes == expectedBytes) return;
        if (downloading) throw new HttpRequestException(HttpRequestError.ResponseEnded, "Download interrupted.");
        throw new InvalidDataException("The archive is incomplete. Download it again.");
    }

    private static void Extract(LibraryPackage package, string zip, string files,
        IProgress<InstallProgress> progress, CancellationToken cancellation)
    {
        progress.Report(new InstallProgress("Verifying"));
        using var input = File.OpenRead(zip);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), Convert.FromHexString(package.Sha256)))
            throw new InvalidDataException("This archive does not match the published release.");
        progress.Report(new InstallProgress("Extracting"));
        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        long unpacked = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var mode = entry.ExternalAttributes >> 16;
            var path = entry.FullName.TrimEnd('/');
            if (path.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.Any(character => char.IsControl(character) || "\\:*?\"<>|".Contains(character))) ||
                !paths.Add(path) || (mode & 0xf000) is not (0 or 0x4000 or 0x8000))
                throw new InvalidDataException("The archive contains an invalid path or linked file.");
            if (entry.Length > package.UnpackedBytes - unpacked)
                throw new InvalidDataException("The archive exceeds the published install size.");
            unpacked += entry.Length;
            var destination = Path.Combine(files, path);
            if (Path.GetRelativePath(files, destination) != path.Replace('/', Path.DirectorySeparatorChar))
                throw new InvalidDataException("The archive contains an invalid path.");
            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination);
            if (!OperatingSystem.IsWindows() && (mode & 0x49) != 0)
                File.SetUnixFileMode(destination, File.GetUnixFileMode(destination) | (UnixFileMode)(mode & 0x49));
        }

        if (unpacked != package.UnpackedBytes || !HasRequiredFiles(package, files))
            throw new InvalidDataException($"The archive is missing files required by {package.Name}.");
    }

    private static bool HasRequiredFiles(LibraryPackage package, string files) => package.IsSoftware
        ? HasAppFiles(package, Payload(package, files))
        : File.Exists(Path.Combine(files, package.EntryPoint)) && Directory.Exists(Path.Combine(files, "Compiler")) &&
            File.Exists(Path.Combine(files, "Compiler.inputs.json"));

    private string VersionDirectory(LibraryPackage package) => Path.Combine(_root, package.Id, package.Sha256);

    private LibraryPackage? ReadInstalled(string root)
    {
        var id = Path.GetFileName(root);
        if (CentralUpdateProtocol.IsSoftware(id) && AppReceipt(AppDirectory(id), id) is { } app)
            return HasAppFiles(app, AppDirectory(id), allowPluginOnly: true) ? app : null;

        var package = ReadPackage(Path.Combine(root, CurrentName), validate: true);
        if (package?.Id != id || package.Runtime != Runtime) return null;
        if (package.IsSoftware)
            return HasAppFiles(package, Payload(package, Path.Combine(VersionDirectory(package), "files")), allowPluginOnly: true) ? package : null;
        return InstalledEntry(package) != null ? package : null;
    }

    private static LibraryPackage? ReadPackage(string path, bool validate = false)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var package = Read<LibraryPackage>(path);
            if (validate) Validate(package);
            return package;
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException("The package data is missing.");

    private static void Validate(LibraryPackage package)
    {
        if (package is null || string.IsNullOrWhiteSpace(package.Name) ||
            (package.IsVertex && (package.ReleaseOrder is null or <= 0 || package.VertexSdkApi is null or <= 0)) ||
            (package.IsSoftware && package.ReleasedAt is null or <= 0) ||
            (!package.IsSoftware && (package.VertexMinReleaseOrder is null or <= 0 || package.VertexSdkApi is null or <= 0)) ||
            !Regex.IsMatch(package.Id ?? "", "^[a-z][a-z0-9-]{0,47}$", RegexOptions.CultureInvariant) ||
            string.IsNullOrWhiteSpace(package.Version) || package.Runtime is not ("win-x64" or "osx-arm64") ||
            (package.ReleaseOrder != null && (package.ReleaseOrder <= 0 || package.ReleasedAt is null or <= 0)) ||
            package.Bytes <= 0 || package.UnpackedBytes <= 0 || package.Sha256 is not { Length: 64 } ||
            !package.Sha256.All(Uri.IsHexDigit) || package.Download is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } ||
            (package.IsSoftware ? package.SdkManifest != null || package.VertexVersion != null :
                package.SdkManifest is null || string.IsNullOrWhiteSpace(package.VertexVersion) ||
                !Regex.IsMatch(package.SdkManifest, "^[a-zA-Z0-9_-]+[.](?:vxsdk|vertexsdk)$", RegexOptions.CultureInvariant)))
            throw new InvalidDataException("The package catalog contains an invalid release.");
    }
}
