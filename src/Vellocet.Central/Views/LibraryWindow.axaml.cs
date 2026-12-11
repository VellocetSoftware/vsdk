// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Vellocet.Central.Updates;

namespace Vellocet.Central.Views;

internal sealed record LibraryItem(
    string Id, bool IsExtension, string? Entry, LibraryPackage[] Releases, LibraryPackage? Installed,
    Bitmap? BundledIcon, Bitmap? InstalledIcon = null, GameBuildChoice? Target = null)
{
    private LibraryPackage? Release => Releases.Length == 0 ? null : Releases[0];

    public string Name => Id switch
    {
        "grimwar" => "Grimwar SDK",
        "aneurism-iv" => "ANEURISM IV SDK",
        _ => Release?.Name ?? Installed?.Name ?? (Id == "vertex" ? "Vertex" :
            Path.GetFileNameWithoutExtension(Entry)!.Replace('_', ' ') + " SDK")
    };
    public bool CanOpen => Entry != null && (!IsExtension || Release == null || Installed?.Sha256 == Release.Sha256);
    public bool CanInstall => Release != null && (Entry == null || Installed != null &&
        (IsExtension ? Release.Sha256 != Installed.Sha256 : Release.IsNewerThan(Installed)));
    public bool HasUpdate => CanInstall && Installed != null;
    public bool CanChooseBuild => IsExtension && Id is "aneurism-iv" or "grimwar";
    public bool HasOptions => CanInstall || CanChooseBuild;
    public bool CanAct => CanOpen || CanInstall;
    public Bitmap? Icon => InstalledIcon ?? BundledIcon;
    public bool UsesFallbackIcon => Icon == null;
    public string ActionLabel => CanInstall ? HasUpdate ? "Update" : "Install" : CanOpen ? "Open" : "Unavailable";
    public string ActionName => ActionLabel + " " + Name;
    public string OptionsName => Name + " options";

    public string Detail => Id switch
    {
        "vertex" => "Map and game content editor",
        "stereoform" => "Game audio authoring",
        _ when Target != null && CanAct => Target.ToString(),
        _ when IsExtension && !CanAct => "No compatible download has been published yet.",
        _ => "Authoring assets and configurations"
    };
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The window closes the icons and cancels the active installation.")]
public partial class LibraryWindow : Window
{
    private readonly Dictionary<string, Bitmap> _bundledIcons = new(StringComparer.Ordinal);
    private LibraryItem[] _software = [];
    private LibraryItem[] _sdks = [];
    private CancellationTokenSource? _install;
    private bool _closed;

    public LibraryWindow()
    {
        var assembly = typeof(LibraryWindow).Assembly.GetName().Name;
        var assets = new Uri($"avares://{assembly}/Assets/");
        const string suffix = "-library-icon.png";
        foreach (var uri in AssetLoader.GetAssets(assets, null))
        {
            var file = Path.GetFileName(uri.AbsolutePath);
            if (!file.EndsWith(suffix, StringComparison.Ordinal)) continue;
            using var image = AssetLoader.Open(uri);
            _bundledIcons.Add(file[..^suffix.Length], new Bitmap(image));
        }
        InitializeComponent();
        Navigation.SelectionChanged += (_, _) => ShowPage();
        Navigation.SelectedIndex = 0;
        Refresh();
        var poll = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        poll.Tick += RefreshCatalog;
        Opened += (_, _) => poll.Start();
        Opened += RefreshCatalog;
        Activated += RefreshCatalog;
        Closed += (_, _) =>
        {
            poll.Stop();
            _closed = true;
            _install?.Cancel();
            foreach (var icon in _bundledIcons.Values) icon.Dispose();
            foreach (var sdk in _sdks) sdk.InstalledIcon?.Dispose();
        };
    }

    private bool _refreshing;
    private bool _catalogLoaded;
    private DateTime _lastCheck;
    private async void RefreshCatalog(object? sender, EventArgs args)
    {
        if (_refreshing || _closed || _install != null || DateTime.UtcNow - _lastCheck < TimeSpan.FromSeconds(30)) return;
        _refreshing = true;
        try
        {
            await Task.Run(Program.Library.PruneSoftware);
            if (_closed) return;
            var loaded = await Program.Library.RefreshCatalogAsync();
            if (!_closed)
            {
                if (loaded)
                {
                    _catalogLoaded = true;
                    Refresh();
                }
                else ShowStatus("Could not refresh your library. Check your connection and try again.");
            }
            _lastCheck = DateTime.UtcNow;
        }
        finally { _refreshing = false; }
    }

    private void Refresh()
    {
        var library = Program.Library;
        var paths = Program.Service().Paths;
        var local = library.Installed.ToDictionary(package => package.Id, StringComparer.Ordinal);
        var releases = library.Available.ToDictionary(package => package.Id, StringComparer.Ordinal);
        var editor = paths.OpenEditorExecutable;
        var vertex = new LibraryItem("vertex", false, File.Exists(editor) ? editor : null,
            SelectReleases(releases, ["vertex"]), local.GetValueOrDefault("vertex"), _bundledIcons.GetValueOrDefault("vertex"));
        _software = [vertex, .. releases.Values.Concat(local.Values)
            .Where(package => package.IsSoftware && !package.IsVertex).Select(package => package.Id)
            .Distinct(StringComparer.Ordinal).Select(id =>
            {
                var installed = local.GetValueOrDefault(id);
                return new LibraryItem(id, false, library.InstalledEntry(installed),
                    SelectReleases(releases, [id]), installed, _bundledIcons.GetValueOrDefault(id));
            })];

        var sdks = releases.Values.Concat(local.Values).Where(package => !package.IsSoftware)
            .GroupBy(package => package.Id == "grimwar-playtest" ? "grimwar" : package.Id, StringComparer.Ordinal)
            .Select(group =>
        {
            var variants = group.Select(package => package.Id).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToArray();
            var target = library.Targets.GetValueOrDefault(group.Key);
            if (target != null) variants = [target.Product];
            var installed = variants.Select(id => local.GetValueOrDefault(id))
                .FirstOrDefault(package => library.InstalledEntry(package) != null);
            var choices = SelectReleases(releases, variants);
            if (installed != null) choices = choices.OrderByDescending(p => p.Id == installed.Id).ToArray();
            var entry = installed != null && library.GameBuilds.ContainsKey(installed.Id) &&
                !releases.ContainsKey(installed.Id) ? null : library.InstalledEntry(installed);
            return new LibraryItem(group.Key, true, entry, choices,
                installed, _bundledIcons.GetValueOrDefault(group.Key), LoadSdkIcon(entry), target);
        }).ToList();
        foreach (var manifest in paths.Manifests.Where(path => library.ExtensionFor(path) == null))
        {
            sdks.Add(new LibraryItem("", true, manifest, [], null, null, LoadSdkIcon(manifest)));
        }

        var hostExtension = Environment.GetEnvironmentVariable("SteamAppId") switch
        {
            "5775610" => "aneurism-iv",
            "4620290" => "grimwar",
            _ => null
        };
        if (_catalogLoaded)
        {
            foreach (var id in library.BuildProducts.Append(hostExtension)
                .Select(id => id == "grimwar-playtest" ? "grimwar" : id).Distinct(StringComparer.Ordinal))
                if (id is "aneurism-iv" or "grimwar" && sdks.All(item => item.Id != id))
                    sdks.Add(new LibraryItem(id, true, null, [], null, _bundledIcons.GetValueOrDefault(id),
                        Target: library.Targets.GetValueOrDefault(id)));
        }

        var previous = _sdks;
        _sdks = sdks.ToArray();
        AppsUpdates.IsVisible = _software.Any(item => item.HasUpdate);
        ExtensionsUpdates.IsVisible = _sdks.Any(item => item.HasUpdate);
        ShowPage();
        foreach (var sdk in previous) sdk.InstalledIcon?.Dispose();
    }

    private static LibraryPackage[] SelectReleases(Dictionary<string, LibraryPackage> releases, string[] ids) =>
        ids.Select(id => releases.GetValueOrDefault(id)).OfType<LibraryPackage>().ToArray();

    private void ShowPage()
    {
        var page = Navigation.SelectedIndex;
        PageTitle.Text = page switch { 1 => "Extensions", 2 => "Account", _ => "Apps" };
        PageDescription.Text = page switch
        {
            1 => "Add game authoring tools to Vertex.",
            2 => "Manage your Vellocet account.",
            _ => "Install and open your Vellocet apps."
        };
        PackageList.ItemsSource = page == 1 ? _sdks : _software;
        PackageList.IsVisible = page != 2;
        EmptyLibrary.IsVisible = page == 1 && _sdks.Length == 0;
        AccountPanel.IsVisible = page == 2;
        var email = AccountPackageAccess.Email;
        AccountEmail.IsVisible = email != null;
        AccountEmail.Text = email;
        SessionAction.Content = email == null ? "Sign in" : "Sign out";
    }

    private async void PackageActionClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: LibraryItem item }) return;
        if (item.CanInstall)
            await InstallAsync(item, fromFile: false);
        else if (item.CanOpen)
            await OpenAsync(item);
    }

    private async void OpenPackageClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: LibraryItem { CanOpen: true } item }) await OpenAsync(item);
    }

    private async Task OpenAsync(LibraryItem item)
    {
        try
        {
            if (item.IsExtension)
            {
                var service = Program.Service(item.Entry);
                service.Inspect();
                await new MainWindow(service).ShowDialog(this);
            }
            else if (item.Id == "vertex") Program.Service().OpenEditor();
            else
            {
                var library = Program.Library;
                var entry = library.InstalledEntry(library.Installed.FirstOrDefault(package => package.Id == item.Id));
                LauncherService.OpenApplication(entry ?? throw new FileNotFoundException(item.Name + " is unavailable."), item.Name);
            }
        }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private async void ChooseBuildClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { DataContext: LibraryItem { CanChooseBuild: true } item } || _install != null) return;
        try
        {
            var library = Program.Library;
            var choices = await PackageLibrary.BuildChoicesAsync(item.Id);
            if (choices.Length == 1 && item.Target == null)
            {
                ShowStatus("No builds have a published " + item.Name + " yet.");
                return;
            }
            var picker = new ComboBox { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(c => c == item.Target) ?? choices[0],
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            var use = new Button { Content = "Use this build", Classes = { "primary" } };
            var dialog = new Window { Title = item.Name + " · Game build", Width = 380, SizeToContent = SizeToContent.Height,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 14, Children =
                    { new TextBlock { Text = "Game build", FontSize = 18 }, picker, use } } };
            use.Click += (_, _) => dialog.Close(true);
            if (!await dialog.ShowDialog<bool>(this) || picker.SelectedItem is not GameBuildChoice selected) return;
            library.ChooseBuild(item.Id, selected);
            if (await library.RefreshCatalogAsync()) Refresh();
            else ShowStatus("Could not refresh your library. Check your connection and try again.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or
            TaskCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowStatus("Could not load game builds. " + error.Message);
        }
    }

    private async void ImportPackageClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: LibraryItem { CanInstall: true } item })
            await InstallAsync(item, fromFile: true);
    }

    private async void SessionClicked(object? sender, RoutedEventArgs args)
    {
        if (AccountPackageAccess.Email == null) await new AccountSignInWindow().ShowDialog<bool>(this);
        else AccountPackageAccess.SignOut();
        ShowPage();
    }

    private async void AccountClicked(object? sender, RoutedEventArgs args)
    {
        try { await OpenBrowserAsync(AccountPackageAccess.AccountUrl); }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private async Task OpenBrowserAsync(Uri address)
    {
        if (!await Launcher.LaunchUriAsync(address))
            throw new InvalidOperationException("Could not open your browser.");
    }

    private async Task<string?> PickPackageAsync(string name)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an install file for " + name,
            FileTypeFilter = [new FilePickerFileType("Vellocet install file") { Patterns = ["*.vcp"] }]
        });
        using var file = files.Count == 0 ? null : files[0];
        return file?.TryGetLocalPath();
    }

    private static async Task<LibraryPackage> MatchPackageAsync(
        LibraryPackage[] packages, string source, CancellationToken cancellation)
    {
        var length = new FileInfo(source).Length;
        var matches = packages.Where(package => package.Bytes == length).ToArray();
        if (matches.Length == 1) return matches[0];
        if (matches.Length > 1)
        {
            await using var file = File.OpenRead(source);
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellation));
            var match = Array.Find(matches, package => package.Sha256.Equals(digest, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }
        throw new InvalidDataException("The file does not match an available release.");
    }

    private async Task InstallAsync(LibraryItem item, bool fromFile)
    {
        if (_install != null || _closed) return;
        using var operation = new CancellationTokenSource();
        _install = operation;
        PackageList.IsEnabled = false;

        try
        {
            var package = item.Releases[0];
            string? source = null;
            Uri? download = null;
            if (fromFile)
            {
                source = await PickPackageAsync(item.Name);
                if (source == null) return;
                CancelInstall.IsVisible = true;
                package = await MatchPackageAsync(item.Releases, source, operation.Token);
            }
            else if (package.RequiresAuthorization && package.Id == "stereoform")
            {
                download = await AccountPackageAccess.DownloadAsync(package, operation.Token);
                if (download == null)
                {
                    if (!await new AccountSignInWindow().ShowDialog<bool>(this)) return;
                    download = await AccountPackageAccess.DownloadAsync(package, operation.Token)
                        ?? throw new InvalidOperationException("Your session expired. Sign in again.");
                }
            }
            else if (package.RequiresAuthorization)
            {
                CancelInstall.IsVisible = true;
                ShowStatus("Checking access with Steam…");
                (package, download) = await SteamPackageAccess.AuthorizeAsync(item.Releases, operation.Token);
            }

            operation.Token.ThrowIfCancellationRequested();
            CancelInstall.IsVisible = InstallProgress.IsVisible = true;
            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 0;
            ShowStatus((item.CanOpen ? "Updating " : "Installing ") + item.Name + "…");
            await Program.Library.InstallAsync(package, source, new Progress<int>(percent =>
            {
                if (_closed || _install != operation) return;
                InstallProgress.Value = percent;
                InstallProgress.IsIndeterminate = percent == 100;
            }), operation.Token, download);
            if (_closed) return;

            CentralUpdateProtocol.RememberLauncher(Environment.ProcessPath);
            Refresh();
            ShowStatus(item.Name + (item.CanOpen ? " is up to date." : " is installed."));
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            ShowStatus("Installation cancelled.");
        }
        catch (HttpRequestException)
        {
            ShowStatus($"Could not download {item.Name}. Check your connection and try again.");
        }
        catch (Exception error) { ShowStatus(error.Message); }
        finally
        {
            _install = null;
            if (!_closed)
            {
                PackageList.IsEnabled = true;
                CancelInstall.IsVisible = InstallProgress.IsVisible = false;
            }
        }
    }

    private void CancelClicked(object? sender, RoutedEventArgs args) => _install?.Cancel();

    private void ShowStatus(string message)
    {
        if (_closed) return;
        LibraryStatus.Text = message;
        Activity.IsVisible = true;
    }

    private static Bitmap? LoadSdkIcon(string? manifest)
    {
        if (manifest == null) return null;
        var path = Path.Combine(Path.GetDirectoryName(manifest)!, "library-icon.png");
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
