// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Diagnostics;

namespace Vellocet.Central.Updates;

public static class CentralUpdateProtocol
{
    public const string CheckArgument = "--check-update";
    public const int UpdateAvailable = 10;
    public static string PackagesRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "Vellocet", "Central", "Packages");

    public static bool IsSoftware(string id) => id is "vertex" or "stereoform" or "synthmesc";

    private static string Registration => Path.Combine(PackagesRoot, "launcher.txt");

    public static void RememberLauncher(string? executable)
    {
        if (!IsCentralExecutable(executable)) return;
        try
        {
            Directory.CreateDirectory(PackagesRoot);
            WriteRegistration(Registration, executable!);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static string? FindLauncher()
    {
        try
        {
            var executable = File.ReadAllText(Registration);
            return IsCentralExecutable(executable) ? executable : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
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
            return Path.GetFileName(path).Equals("Vellocet Central.exe", StringComparison.OrdinalIgnoreCase);
        return OperatingSystem.IsMacOS() &&
            path.EndsWith("/Vellocet Central.app/Contents/MacOS/Vellocet Central", StringComparison.Ordinal);
    }
}
