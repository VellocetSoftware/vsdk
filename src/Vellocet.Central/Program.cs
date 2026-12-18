// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using Avalonia;
using Vellocet.Central.Updates;

namespace Vellocet.Central;

internal static class Program
{
    private static string? _sdk, _vertex;
    internal static string? Map { get; private set; }
    internal static bool ShowSetup { get; private set; }
    internal static PackageLibrary Library { get; } = PackageLibrary.ForCurrentUser();

    internal static LauncherService Service(string? manifest = null) =>
        new(new LauncherPaths(manifest ?? _sdk, _vertex, Library));
    [STAThread]
    public static void Main(string[] args)
    {
#if STANDALONE
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        if (args is ["--check-standalone"])
        {
            Environment.ExitCode = StandaloneUpdate.CheckInstallation() ? 0 : 1;
            return;
        }
#else
        if (args is ["--check-steam-binding"])
        {
            // This call loads the Steam redistributable even on a builder without a Steam session.
            _ = Steamworks.SteamAPI.IsSteamRunning();
            return;
        }
#endif

        if (args is [CentralUpdateProtocol.CheckArgument, ..])
        {
            if (args is [_, var appId, var applicationDirectory] && CentralUpdateProtocol.IsSoftware(appId))
            {
                Library.RefreshCatalogAsync().GetAwaiter().GetResult();
                if (Library.IsUpdateAvailable(appId, applicationDirectory))
                    Environment.ExitCode = CentralUpdateProtocol.UpdateAvailable;
            }
            return;
        }

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is not ("--sdk" or "--vertex" or "--map")) continue;
            if (i + 1 == args.Length) throw new ArgumentException("Missing path after " + args[i]);
            var option = args[i++];
            if (option == "--sdk") _sdk = args[i];
            else if (option == "--map") Map = args[i];
            else _vertex = args[i];
        }
        if (args.Contains("--check"))
        {
            try
            {
                var status = Service().SetupStatusAsync().GetAwaiter().GetResult();
                Console.WriteLine($"{status.Name} SDK · {status.Engine} {status.Version} · " +
                    (status.Ready ? "setup complete" : "setup required"));
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); Environment.ExitCode = 1; }
            return;
        }
        ShowSetup = args.Contains("--setup") || Map != null || _sdk != null;
        try
        {
            if (Map != null && !args.Contains("--setup") && Service().SetupStatusAsync().GetAwaiter().GetResult().Ready)
            {
                Service().OpenVertex(Map);
                return;
            }
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
        CentralUpdateProtocol.RememberLauncher(Environment.ProcessPath);

#if STANDALONE
        var update = Task.Run(StandaloneUpdate.PrepareAsync);
#endif
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
#if STANDALONE
        if (update.IsCompletedSuccessfully) update.Result?.ApplyOnExit();
#endif
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect();

#if DEBUG
        builder = builder.WithDeveloperTools();
#endif

        return builder
            .LogToTrace();
    }
}
