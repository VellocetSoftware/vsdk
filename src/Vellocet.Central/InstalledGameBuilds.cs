// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Vellocet.Central;

internal static partial class InstalledGameBuilds
{
    private static readonly (string Product, string App)[] Games =
        [("aneurism-iv", "2773280"), ("grimwar", "4219460"), ("grimwar-playtest", "4617740")];

    internal static Dictionary<string, string> Find()
    {
        var root = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Application Support/Steam")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                if (steam?.GetValue("SteamPath") is string path && Path.IsPathFullyQualified(path)) root = path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return Find(root);
    }

    internal static Dictionary<string, string> Find(string root)
    {
        var libraries = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { root };
        foreach (var line in ReadLines(Path.Combine(root, "steamapps", "libraryfolders.vdf")))
        {
            var match = Field().Match(line.Trim());
            if (match.Success && match.Groups[1].Value == "path")
            {
                var path = match.Groups[2].Value.Replace(@"\\", @"\", StringComparison.Ordinal);
                if (Path.IsPathFullyQualified(path)) libraries.Add(path);
            }
        }
        var games = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            foreach (var (product, app) in Games)
            {
                var depth = 0;
                string? id = null, build = null, folder = null;
                foreach (var line in ReadLines(Path.Combine(library, "steamapps", $"appmanifest_{app}.acf")))
                {
                    var value = line.Trim();
                    if (value == "{") depth++;
                    else if (value == "}") depth--;
                    else if (depth == 1 && Field().Match(value) is { Success: true } match)
                    {
                        switch (match.Groups[1].Value)
                        {
                            case "appid": id = match.Groups[2].Value; break;
                            case "buildid": build = match.Groups[2].Value; break;
                            case "installdir": folder = match.Groups[2].Value; break;
                        }
                    }
                }
                if (id != app || string.IsNullOrWhiteSpace(folder) || folder is "." or ".." ||
                    folder.IndexOfAny(['/', '\\', ':']) >= 0 || !Directory.Exists(Path.Combine(library, "steamapps", "common", folder)))
                    continue;
                games.TryAdd(product, build is { Length: > 0 and <= 19 } && build[0] != '0' && build.All(char.IsAsciiDigit)
                    ? build : "unknown");
            }
        }
        return games;
    }

    private static string[] ReadLines(string path)
    {
        try { return new FileInfo(path) is { Exists: true, Length: <= 1048576 } ? File.ReadAllLines(path) : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    [GeneratedRegex("^\"(appid|buildid|installdir|path)\"\\s+\"([^\"]+)\"$", RegexOptions.CultureInvariant)]
    private static partial Regex Field();
}
