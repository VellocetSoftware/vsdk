// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Vellocet.Central.Updates;

namespace Vellocet.Central;

internal sealed record LibraryPackage(
    string Id, string Name, string Version, string Runtime, long Bytes, long UnpackedBytes,
    string Sha256, Uri Download, [property: JsonPropertyName("browserDownload")] bool RequiresAuthorization,
    string? SdkManifest, string? VertexVersion,
    long? ReleasedAt = null, long? ReleaseOrder = null, long? VertexMinReleaseOrder = null, int? VertexSdkApi = null)
{
    internal bool IsVertex => Id == "vertex";
    internal bool IsSoftware => CentralUpdateProtocol.IsSoftware(Id);

    internal string EntryPoint => SdkManifest ?? ((Id, Runtime) switch
    {
        ("vertex", "win-x64") => "Vertex.exe",
        ("vertex", _) => "Vertex.app/Contents/MacOS/Vertex",
        ("stereoform", "win-x64") => "Stereoform/Stereoform.Desktop.exe",
        ("stereoform", _) => "Stereoform.app/Contents/MacOS/Stereoform.Desktop",
        _ => throw new InvalidDataException("The package has no supported application."),
    });

    internal bool IsNewerThan(LibraryPackage installed)
    {
        if (Sha256 == installed.Sha256) return false;
        if (IsVertex)
        {
            if (Version == installed.Version || ReleaseOrder is not { } order) return false;
            if (installed.ReleaseOrder is { } current) return order > current;
            // Older receipts only hold a packaging timestamp. A later source date can safely migrate them.
        }
        return ReleasedAt is { } released && released > (installed.ReleasedAt ?? 0);
    }
}

internal sealed record PackageCatalog(int FormatVersion, LibraryPackage[] Packages);

internal sealed class PackageLibrary
{
    internal const string CatalogName = CentralUpdateProtocol.CatalogName;
    private const string ReceiptName = "package.json";
    private const string CurrentName = "current.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Downloads = new();
    private readonly string _root;
    private readonly LibraryPackage? _bootstrapVertex;

    internal static string Runtime { get; } =
        (OperatingSystem.IsMacOS() ? "osx-" : OperatingSystem.IsWindows() ? "win-" : "linux-") +
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    internal PackageLibrary(string executableDirectory, string root)
    {
        _root = root;
        var path = CentralUpdateProtocol.CatalogPath(executableDirectory);
        if (!File.Exists(path)) return;

        try
        {
            var catalog = Read<PackageCatalog>(path);
            if (catalog.FormatVersion != 1 || catalog.Packages is null)
                throw new InvalidDataException("Update Vellocet Central to read this download catalog.");
            Available = catalog.Packages.Where(package => package.Runtime == Runtime &&
                package.Runtime is "win-x64" or "osx-arm64").ToArray();
            foreach (var package in Available) Validate(package);
            _bootstrapVertex = Available.FirstOrDefault(p => p.IsVertex);
            if (Available.Select(package => package.Id).Distinct(StringComparer.Ordinal).Count() != Available.Length)
                throw new InvalidDataException("The download catalog lists more than one release for a package.");
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            Available = [];
            Notice = "Central could not read the download catalog. Verify the launcher installation.";
        }
        try
        {
            var cache = Path.Combine(_root, CatalogName);
            if (File.Exists(cache)) ApplyCatalog(File.ReadAllText(cache));
        }
        catch (Exception error) when (CatalogError(error) || error is UnauthorizedAccessException) { }
    }

    private static readonly HttpClient CatalogClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 256 * 1024
    };

    internal async Task<bool> RefreshCatalogAsync()
    {
        try
        {
            var json = await CatalogClient.GetStringAsync("https://central.vellocetsoftware.com/central/catalog");
            if (!ApplyCatalog(json)) return false;
            Directory.CreateDirectory(_root);
            var cache = Path.Combine(_root, CatalogName);
            var temporary = cache + "." + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllTextAsync(temporary, json);
                File.Move(temporary, cache, overwrite: true);
            }
            finally { File.Delete(temporary); }
            return true;
        }
        catch (Exception error) when (CatalogError(error) || error is HttpRequestException or TaskCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool CatalogError(Exception error) => error is JsonException or IOException or InvalidDataException or ArgumentException;

    private bool ApplyCatalog(string json)
    {
        var catalog = JsonSerializer.Deserialize<PackageCatalog>(json, Json);
        if (catalog is not { FormatVersion: 1, Packages: not null } || catalog.Packages.Any(p => p == null)) return false;
        var updates = catalog.Packages.Where(p => p.Runtime == Runtime).ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var package in updates.Values)
        {
            Validate(package);
            if (!package.RequiresAuthorization || package.Download.GetLeftPart(UriPartial.Authority) != "https://central.vellocetsoftware.com" ||
                !package.Download.AbsolutePath.StartsWith("/central/download/", StringComparison.Ordinal)) return false;
        }
        if (updates.Count == 0) return false;
        Available = Available.Where(p => !updates.ContainsKey(p.Id)).Concat(updates.Values).ToArray();
        return true;
    }

    internal LibraryPackage[] Available { get; private set; } = [];
    internal string? Notice { get; }

    internal IEnumerable<LibraryPackage> Installed => Directory.Exists(_root)
        ? Directory.EnumerateDirectories(_root).Select(path => ReadInstalled(Path.Combine(path, CurrentName)))
            .OfType<LibraryPackage>()
        : [];

    internal string? InstalledEntry(LibraryPackage? package)
    {
        if (package is null) return null;
        var files = Path.Combine(VersionDirectory(package), "files");
        return HasRequiredFiles(package, files) ? Path.Combine(files, package.EntryPoint) : null;
    }

    internal LibraryPackage? ExtensionFor(string? manifest) => manifest == null ? null :
        Installed.FirstOrDefault(package => !package.IsSoftware && InstalledEntry(package) == manifest);

    internal string? VertexExecutable(LibraryPackage? extension)
    {
        if (extension is null) return InstalledEntry(Installed.FirstOrDefault(package => package.IsVertex));

        var active = Installed.FirstOrDefault(package => package.IsVertex);
        var minimum = extension.VertexMinReleaseOrder ?? _bootstrapVertex?.ReleaseOrder;
        if (active != null && minimum != null && active.ReleaseOrder >= minimum && active.VertexSdkApi == (extension.VertexSdkApi ?? 1) &&
            (extension.VertexMinReleaseOrder != null || extension.VertexVersion == _bootstrapVertex?.Version))
            return InstalledEntry(active);

        var vertexRoot = Path.Combine(_root, "vertex");
        if (!Directory.Exists(vertexRoot)) return null;
        return Directory.EnumerateDirectories(vertexRoot)
            .Select(path => ReadInstalled(Path.Combine(path, ReceiptName)))
            .FirstOrDefault(package => package is { IsVertex: true } && package.Version == extension.VertexVersion)
            is { } vertex ? InstalledEntry(vertex) : null;
    }

    internal bool IsUpdateAvailable(string id, string applicationDirectory)
    {
        if (!CentralUpdateProtocol.IsSoftware(id) || !Path.IsPathFullyQualified(applicationDirectory)) return false;

        var installed = ReadInstalled(Path.Combine(_root, id, CurrentName));
        var current = InstalledEntry(installed);
        var release = Available.FirstOrDefault(package => package.Id == id);
        if (installed?.Id != id || current == null || release == null || !release.IsNewerThan(installed)) return false;

        var runningDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory));
        return string.Equals(Path.GetDirectoryName(current), runningDirectory,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    internal async Task InstallAsync(LibraryPackage package, string? source, IProgress<int> progress, CancellationToken cancellation, Uri? authorizedDownload = null)
    {
        if (!Available.Contains(package)) throw new InvalidDataException("This package is unavailable for this computer.");
        if (source is null && package.RequiresAuthorization && authorizedDownload is null)
            throw new InvalidOperationException("This package requires Steam authorization.");

        var root = Path.Combine(_root, package.Id);
        Directory.CreateDirectory(root);
        using var installLock = File.Open(Path.Combine(root, "install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (package.IsSoftware && ReadInstalled(Path.Combine(root, CurrentName)) is { } active)
        {
            if (active.Sha256 == package.Sha256 && (active.ReleaseOrder is not null || package.ReleaseOrder is null))
                return;
            if (active.Sha256 != package.Sha256 && !package.IsNewerThan(active))
                throw new InvalidOperationException("This release cannot replace the installed " + active.Name + ".");
        }

        var version = VersionDirectory(package);
        var staging = Path.Combine(root, "staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            if (InstalledEntry(package) is null)
            {
                var zip = Path.Combine(staging, "download.zip");
                if (source is null)
                {
                    using var response = await Downloads.GetAsync(authorizedDownload ?? package.Download, HttpCompletionOption.ResponseHeadersRead, cancellation)
                        .ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    await using var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
                    await CopyAsync(input, zip, package.Bytes, progress, cancellation).ConfigureAwait(false);
                }
                else
                {
                    await using var input = File.OpenRead(source);
                    await CopyAsync(input, zip, package.Bytes, progress, cancellation).ConfigureAwait(false);
                }

                var candidate = Path.Combine(staging, "candidate");
                var files = Path.Combine(candidate, "files");
                await Task.Run(() => Extract(package, zip, files, cancellation), cancellation).ConfigureAwait(false);
                File.WriteAllText(Path.Combine(candidate, ReceiptName), JsonSerializer.Serialize(package, Json));
                cancellation.ThrowIfCancellationRequested();
                if (Directory.Exists(version)) Directory.Move(version, Path.Combine(staging, "incomplete-version"));
                Directory.Move(candidate, version);
            }

            cancellation.ThrowIfCancellationRequested();
            var receipt = Path.Combine(staging, CurrentName);
            File.WriteAllText(receipt, JsonSerializer.Serialize(package, Json));
            File.Move(receipt, Path.Combine(root, CurrentName), overwrite: true);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (IOException) { /* The staging directory is never treated as installed. */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task CopyAsync(Stream input, string path, long expectedBytes, IProgress<int> progress,
        CancellationToken cancellation)
    {
        await using var output = File.Create(path);
        var buffer = new byte[128 * 1024];
        long bytes = 0;
        int count;
        var percent = -1;
        while ((count = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            bytes += count;
            if (bytes > expectedBytes) throw new InvalidDataException("The archive is larger than the published download.");
            await output.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
            var next = (int)(100.0 * bytes / expectedBytes);
            if (next != percent)
            {
                percent = next;
                progress.Report(percent);
            }
        }
        if (bytes != expectedBytes) throw new InvalidDataException("The archive is incomplete. Download it again.");
    }

    private static void Extract(LibraryPackage package, string zip, string files, CancellationToken cancellation)
    {
        using var input = File.OpenRead(zip);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), Convert.FromHexString(package.Sha256)))
            throw new InvalidDataException("This archive does not match the published release.");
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
            throw new InvalidDataException("The archive is missing files required by this package.");
    }

    private static bool HasRequiredFiles(LibraryPackage package, string files) =>
        File.Exists(Path.Combine(files, package.EntryPoint)) &&
        (package.IsSoftware || Directory.Exists(Path.Combine(files, "Compiler")) &&
            File.Exists(Path.Combine(files, "Compiler.inputs.json")));

    private string VersionDirectory(LibraryPackage package) => Path.Combine(_root, package.Id, package.Sha256);

    private LibraryPackage? ReadInstalled(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var package = Read<LibraryPackage>(path);
            Validate(package);
            return package.Runtime == Runtime && InstalledEntry(package) != null ? package : null;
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
