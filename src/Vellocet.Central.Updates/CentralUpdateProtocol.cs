// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vellocet.Central.Updates;

public static class CentralUpdateProtocol
{
    public const string CheckArgument = "--check-update";
    public const int UpdateAvailable = 10;
    public const string CatalogName = "central-library.json";
    public static string PackagesRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "Vellocet", "Central", "Packages");

    public static bool IsSoftware(string id) => id is "vertex" or "stereoform";

    public static string CatalogPath(string executableDirectory)
    {
        for (var location = new DirectoryInfo(executableDirectory); location.Parent != null; location = location.Parent)
            if (location.Name == "Launcher")
                return Path.Combine(location.Parent.FullName, CatalogName);
        return Path.Combine(executableDirectory, CatalogName);
    }

    public static void RememberLauncher(string id, string? executablePath, bool replace = true) =>
        RememberLauncher(PackagesRoot, id, executablePath, replace);

    internal static void RememberLauncher(string packagesRoot, string id, string? executablePath, bool replace)
    {
        if (!IsSoftware(id) || !IsCentralExecutable(executablePath)) return;
        var executable = Path.GetFullPath(executablePath!);
        var folder = Path.Combine(packagesRoot, id);
        var registry = Path.Combine(folder, "launchers");
        var identity = OperatingSystem.IsWindows() ? executable.ToUpperInvariant() : executable;
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".txt";
        try
        {
            Directory.CreateDirectory(registry);
            WriteRegistration(Path.Combine(registry, name), executable);
            // Older editors still read this entry.
            var legacy = Path.Combine(folder, "central-launcher.txt");
            if (replace || ReadLauncher(legacy) == null) WriteRegistration(legacy, executable);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static IEnumerable<string> FindLaunchers(string id, string? packagesRoot = null)
    {
        if (!IsSoftware(id)) yield break;
        var folder = Path.Combine(packagesRoot ?? PackagesRoot, id);
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var registration in RegisteredFiles(Path.Combine(folder, "launchers"))
                     .Append(Path.Combine(folder, "central-launcher.txt")))
        {
            var launcher = ReadLauncher(registration);
            if (launcher != null && seen.Add(launcher)) yield return launcher;
        }
    }

    private static string[] RegisteredFiles(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).GetFiles("*.txt")
                .OrderByDescending(file => file.LastWriteTimeUtc).Select(file => file.FullName).ToArray();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static string? ReadLauncher(string path)
    {
        try
        {
            var executable = File.ReadAllText(path);
            if (!IsCentralExecutable(executable)) return null;
            using var catalog = JsonDocument.Parse(File.ReadAllBytes(CatalogPath(Path.GetDirectoryName(executable)!)));
            return catalog.RootElement.ValueKind == JsonValueKind.Object &&
                   catalog.RootElement.TryGetProperty("startupUpdates", out var support) && support.ValueKind == JsonValueKind.True
                ? executable : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private static void WriteRegistration(string path, string executable)
    {
        var staging = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(staging, executable);
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static ProcessStartInfo Command(string executable) => new(executable)
    {
        UseShellExecute = false,
        WorkingDirectory = Path.GetDirectoryName(executable)!,
    };

    private static bool IsCentralExecutable(string? path)
    {
        if (path == null || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;

        if (OperatingSystem.IsWindows())
        {
            var name = Path.GetFileName(path);
            return name.Equals("Vellocet Central.exe", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("VSDK.exe", StringComparison.OrdinalIgnoreCase);
        }

        return OperatingSystem.IsMacOS() &&
            (path.EndsWith("/Vellocet Central.app/Contents/MacOS/Vellocet Central", StringComparison.Ordinal) ||
             path.EndsWith("/VSDK.app/Contents/MacOS/VSDK", StringComparison.Ordinal));
    }
}
