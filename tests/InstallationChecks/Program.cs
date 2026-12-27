// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Vellocet.Central;

var sandbox = Directory.CreateTempSubdirectory("Central install checks & updates ");
try
{
    var root = Path.Combine(sandbox.FullName, "Packages");
    var apps = Path.Combine(sandbox.FullName, "Apps");
    var plugins = Path.Combine(sandbox.FullName, "VST3");
    var shortcuts = OperatingSystem.IsMacOS() ? Path.Combine(sandbox.FullName, "Applications") : null;
    var system = Path.Combine(sandbox.FullName, "Common Files", "VST3");
    var library = new PackageLibrary(root, apps, plugins, shortcuts, system);
    var zip = Path.Combine(sandbox.FullName, "release.zip");
    var progress = new Progress<InstallProgress>();
    string Legacy(LibraryPackage package) => Path.Combine(root, package.Id, package.Sha256);
    string Entry(LibraryPackage package) => library.InstalledEntry(package) ?? throw new Exception("Missing installed entry");
    string[] pluginLibraries = ["Synthmesc.vst3", "SynthmescCore.dll", "libSkiaSharp.dll", "libHarfBuzzSharp.dll"];
    LibraryPackage Release(string id, string name, int number, bool pluginOnly = false)
    {
        var package = new LibraryPackage(id, name, "release-" + number, PackageLibrary.Runtime, 1, 1,
            "", new Uri("https://central.vellocetsoftware.com/central/download/release.zip"), true,
            id == "grimwar" ? "Grimwar.vxsdk" : null, id == "grimwar" ? "vertex" : null,
            number, number, VertexMinReleaseOrder: 1, VertexSdkApi: 1, RequiresLicense: id != "vertex");
        File.Delete(zip);
        var paths = new List<string>();
        if (!pluginOnly) paths.Add(package.EntryPoint);
        if (!package.IsSoftware) paths.AddRange(["Compiler/data", "Compiler.inputs.json"]);
        if (id == "synthmesc" && OperatingSystem.IsMacOS()) paths.Add("Synthmesc.vst3/Contents/MacOS/Synthmesc");
        if (id == "synthmesc" && OperatingSystem.IsWindows())
            paths.AddRange(pluginLibraries.Select(file => "Synthmesc.vst3/Contents/x86_64-win/" + file));
        using (var output = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var path in paths)
                using (var stream = output.CreateEntry(path).Open()) stream.WriteByte((byte)number);
        var data = File.ReadAllBytes(zip);
        package = package with { Bytes = data.Length, UnpackedBytes = paths.Count,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(data)) };
        Check(library.ApplyCatalog(JsonSerializer.Serialize(new PackageCatalog(1, [package]))), "catalog");
        return library.Available.Single();
    }

    var stereoform = Release("stereoform", "Stereoform", 1);
    var original = File.ReadAllBytes(zip);
    foreach (var supportsRange in new[] { true, false })
    {
        using var client = new HttpClient(new InterruptedDownload(original, supportsRange));
        var download = Path.Combine(sandbox.FullName, "download.zip");
        await PackageLibrary.DownloadAsync(client, stereoform.Download, download, original.Length, progress, default);
        Check(File.ReadAllBytes(download).SequenceEqual(original), "recovered archive");
    }
    Console.WriteLine("Interrupted download resume and full restart passed");

    foreach (var (id, name) in new[] { ("vertex", "Vertex"), ("stereoform", "Stereoform"), ("synthmesc", "Synthmesc") })
    {
        var current = Release(id, name, 1);
        var legacy = Legacy(current);
        var files = Path.Combine(legacy, "files");
        ZipFile.ExtractToDirectory(zip, files);
        var json = JsonSerializer.Serialize(current);
        File.WriteAllText(Path.Combine(legacy, "package.json"), json);
        File.WriteAllText(Path.Combine(root, id, "current.json"), json);
        var oldPath = Entry(current);
        Check(library.MaintainInstallations() == null, "offline migration");
        var app = Path.Combine(apps, name);
        var entry = Entry(current);
        Check(entry.StartsWith(app + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            File.Exists(oldPath) && library.Installed.Single() == current, "old and new paths");
        Check(library.MaintainInstallations() == null, "idempotent migration");
        if (shortcuts != null) Check(Directory.Exists(Path.Combine(shortcuts, name + ".app")), "Finder shortcut");
        Directory.Move(app, Path.Combine(root, id, "Previous"));
        Check(library.MaintainInstallations() == null && File.Exists(entry), "interrupted rename recovery");

        var update = Release(id, name, 2);
        Check(library.IsUpdateAvailable(id, Path.GetDirectoryName(entry)!), "startup check");
        var valid = File.ReadAllBytes(zip);
        File.WriteAllBytes(zip, new byte[valid.Length]);
        try { await library.InstallAsync(update, zip, progress, default); throw new Exception("accepted bad checksum"); }
        catch (InvalidDataException) { }
        Check(library.Installed.Single() == current && File.ReadAllBytes(entry)[0] == 1, "failed update keeps current");
        File.WriteAllBytes(zip, valid);
        var project = Path.Combine(app, "custom project");
        File.WriteAllText(project, "keep");
        try { await library.InstallAsync(update, zip, progress, default); throw new Exception("removed user data"); }
        catch (IOException) { }
        Check(File.ReadAllText(project) == "keep", "user file preservation");
        File.Delete(project);
        await library.InstallAsync(update, zip, progress, default);
        Check(library.Installed.Single() == update && Entry(update) == entry && File.ReadAllBytes(oldPath)[0] == 2,
            "stable update and compatibility link");
        if (id == "synthmesc")
        {
            var link = Path.Combine(plugins, "Synthmesc.vst3");
            Check(Directory.Exists(link) && library.PluginLocation == link, "plug-in registration");
            Directory.Delete(link);
            Directory.CreateDirectory(link);
            File.WriteAllText(Path.Combine(link, "manual"), "keep");
            Check(library.MaintainInstallations() != null, "manual plug-in conflict");
        }
        library.Uninstall(update);
        Check(!Directory.Exists(app) && !File.Exists(oldPath) && !library.Installed.Any(), "clean uninstall");
        if (id == "synthmesc")
            Check(File.Exists(Path.Combine(plugins, "Synthmesc.vst3", "manual")), "manual plug-in preserved");
        Console.WriteLine($"{name} migration, recovery, update and uninstall passed");
    }
    Directory.Delete(Path.Combine(plugins, "Synthmesc.vst3"), true);
    if (OperatingSystem.IsWindows())
    {
        var old = Release("synthmesc", "Synthmesc", 1, pluginOnly: true);
        var files = Path.Combine(Legacy(old), "files");
        ZipFile.ExtractToDirectory(zip, files);
        var json = JsonSerializer.Serialize(old);
        File.WriteAllText(Path.Combine(Legacy(old), "package.json"), json);
        File.WriteAllText(Path.Combine(root, old.Id, "current.json"), json);
        Check(library.MaintainInstallations() == null && library.Installed.Single() == old &&
            library.InstalledEntry(old) == null && Directory.Exists(library.PluginLocation), "migrate plug-in only");
        var update = Release("synthmesc", "Synthmesc", 2);
        await library.InstallAsync(update, zip, progress, default);
        Check(File.Exists(Entry(update)) && File.Exists(Path.Combine(files, "Synthmesc.exe")), "upgrade to standalone");
        library.Uninstall(update);
    }
    var fresh = Release("synthmesc", "Synthmesc", 3);
    var windows = fresh with { Runtime = "win-x64" };
    var fixture = Path.Combine(sandbox.FullName, "Windows");
    var binary = Path.Combine(fixture, "Synthmesc.vst3/Contents/x86_64-win");
    Directory.CreateDirectory(binary);
    foreach (var file in pluginLibraries) File.WriteAllText(Path.Combine(binary, file), "library");
    Check(windows.EntryPoint == "Synthmesc.exe" && !PackageLibrary.HasAppFiles(windows, fixture),
        "a VST3 alone cannot launch as the Windows instrument");
    File.WriteAllText(Path.Combine(fixture, windows.EntryPoint), "standalone");
    Check(PackageLibrary.HasAppFiles(windows, fixture), "complete Windows VST3");
    foreach (var file in pluginLibraries)
    {
        File.Delete(Path.Combine(binary, file));
        Check(!PackageLibrary.HasAppFiles(windows, fixture), "missing " + file);
        File.WriteAllText(Path.Combine(binary, file), "library");
    }
    await library.InstallAsync(fresh, zip, progress, default);
    Check(!Directory.Exists(Legacy(fresh)) && Directory.Exists(library.PluginLocation), "fresh app without hash folder");
    var userPlugin = library.PluginLocation;
    if (OperatingSystem.IsWindows())
    {
        var executable = Entry(fresh);
        Check(Path.GetFileName(executable) == "Synthmesc.exe", "Open launches the Windows standalone");
        File.Delete(executable);
        Check(library.Installed.Single() == fresh && library.InstalledEntry(fresh) == null, "plug-in only upgrade");
        await library.InstallAsync(fresh, zip, progress, default);
        Check(Entry(fresh) == executable, "standalone repair");
        var core = Path.Combine(userPlugin, "Contents/x86_64-win/SynthmescCore.dll");
        File.Delete(core);
        Check(!library.Installed.Any(), "incomplete user VST3 detected");
        await library.InstallAsync(fresh, zip, progress, default);
        Check(File.Exists(core) && library.Installed.Single() == fresh, "repaired missing plug-in DLL");
    }
    var shared = Path.Combine(system, "Synthmesc.vst3");
    Directory.CreateDirectory(Path.GetDirectoryName(system)!);
    static void Copy(string source, string target) =>
        Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source, target, overwrite: true);
    try { library.InstallSystemPlugin(fresh, (_, _) => throw new OperationCanceledException()); throw new Exception("ignored cancel"); }
    catch (OperationCanceledException) { }
    Check(library.PluginLocation == userPlugin && Directory.Exists(userPlugin), "cancel preserves user plug-in");
    Directory.CreateDirectory(shared);
    try { library.InstallSystemPlugin(fresh, Copy); throw new Exception("overwrote manual system install"); }
    catch (IOException) { }
    Directory.Delete(shared);
    Directory.Delete(system);
    library.InstallSystemPlugin(fresh, Copy);
    Check(library.PluginLocation == shared && new DirectoryInfo(shared).LinkTarget == null &&
        !Directory.Exists(userPlugin) && library.MaintainInstallations() == null && !Directory.Exists(userPlugin),
        "one physical system plug-in survives maintenance");
    var newer = Release("synthmesc", "Synthmesc", 4);
    Check(await library.InstallAsync(newer, zip, progress, default) != null, "shared copy needs explicit update");
    library.InstallSystemPlugin(newer, Copy);
    Check(library.MaintainInstallations() == null && library.PluginLocation == shared, "shared copy updated");
    var manual = Path.Combine(shared, "manual");
    File.WriteAllText(manual, "keep");
    try { library.InstallSystemPlugin(newer, Copy); throw new Exception("replaced modified system plug-in"); }
    catch (IOException) { }
    library.Uninstall(newer, path => Directory.Delete(path, true));
    Check(File.ReadAllText(manual) == "keep", "shared files preserved on user uninstall");
    Directory.Delete(shared, true);
    await library.InstallAsync(newer, zip, progress, default);
    library.InstallSystemPlugin(newer, Copy);
    library.Uninstall(newer, path => Directory.Delete(path, true));
    Check(!Directory.Exists(shared), "uninstall removes unchanged system plug-in");
    Check(new DirectoryInfo(Path.Combine(plugins, "Synthmesc.vst3")).LinkTarget == null, "no leftover plug-in link");
    Console.WriteLine("Fresh installation, system VST3 registration, update and manual copy protection passed");

    var first = Release("grimwar", "Grimwar SDK", 1);
    await library.InstallAsync(first, zip, progress, default);
    var pin = Entry(first);
    var alias = library.ExtensionLocation(first, pin);
    Check(alias != pin && library.ResolveManifest(alias) == pin, "SDK alias");
    var second = Release("grimwar", "Grimwar SDK", 2);
    await library.InstallAsync(second, zip, progress, default);
    Check(library.ExtensionLocation(second, Entry(second)) == alias && library.ResolveManifest(alias) == Entry(second)
        && File.ReadAllBytes(alias)[0] == 2 && File.ReadAllBytes(pin)[0] == 1, "SDK selection preserves map pin");
    library.Uninstall(second);
    Check(new DirectoryInfo(Path.GetDirectoryName(alias)!).LinkTarget == null, "SDK link cleanup");
    Console.WriteLine("SDK link, map pin and cleanup passed");

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var publicKey = key.ExportSubjectPublicKeyInfo();
    var archive = File.ReadAllBytes(zip);
    var payload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
    {
        [PackageLibrary.Runtime] = new { Assets = new[] { new {
            PackageId = "Vellocet.Central", Version = "1.0.2", Type = "Full",
            FileName = "Vellocet.Central-1.0.2-full.nupkg", Size = archive.Length,
            SHA256 = Convert.ToHexString(SHA256.HashData(archive))
        } } }
    });
    var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    byte[] Envelope() => JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
    var asset = SignedSource.Verify(Envelope(), PackageLibrary.Runtime, publicKey).Assets.Single();
    Check(StandaloneUpdate.MatchesRelease(zip, asset), "signed release");
    archive[0] ^= 1;
    File.WriteAllBytes(zip, archive);
    Check(!StandaloneUpdate.MatchesRelease(zip, asset), "damaged cached update");
    payload[^1] ^= 1;
    try { SignedSource.Verify(Envelope(), PackageLibrary.Runtime, publicKey); throw new Exception("accepted changed feed"); }
    catch (InvalidDataException) { }
    Console.WriteLine("Standalone release signature and cached package verification passed");
}
finally { sandbox.Delete(true); }

static void Check(bool passed, string message)
{
    if (!passed) throw new Exception(message);
}

sealed class InterruptedDownload(byte[] data, bool supportsRange) : HttpMessageHandler
{
    private bool _interrupted;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var split = data.Length / 2;
        if (!_interrupted)
        {
            _interrupted = true;
            var prefix = data[..split];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = supportsRange ? new StreamContent(new DisconnectedStream(prefix)) : new ByteArrayContent(prefix)
            });
        }

        if (request.Headers.Range?.Ranges.Single().From != split) throw new Exception("Wrong resume offset");
        if (!supportsRange) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
        var content = new ByteArrayContent(data[split..]);
        content.Headers.ContentRange = new(split, data.Length - 1, data.Length);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
    }

    private sealed class DisconnectedStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position == Length ? throw new IOException("Connection closed") : base.ReadAsync(buffer, cancellationToken);
    }
}
