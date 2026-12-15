// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Vellocet.Central.Updates;

namespace Vellocet.Central.Views;

internal sealed record RecentProject(string Path, LibraryItem App)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

internal sealed record LibraryItem(
    string Id, bool IsExtension, string? Entry, LibraryPackage[] Releases, LibraryPackage? Installed,
    Bitmap? BundledIcon, Bitmap? InstalledIcon = null, GameBuildChoice? Target = null, Bitmap? Banner = null) : INotifyPropertyChanged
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
    public bool HasFiles => Entry != null || Installed != null;
    public bool HasOptions => HasFiles || CanInstall || CanChooseBuild || CanActivate;
    private PackageAccess? Access => (Release ?? Installed)?.Access;
    public bool CanActivate => Access == PackageAccess.License && !_licensed;
    public bool HasAccessLabel => AccessLabel != null;
    public string? AccessLabel { get; private set; }
    private bool _licensed;
    private bool _checkingAccount;

    internal void UpdateAccess(LicenseList? profile, bool connected, bool checking)
    {
        _checkingAccount = checking && Access == PackageAccess.License;
        _licensed = profile?.Products.Contains(Id) == true;
        AccessLabel = Access switch
        {
            PackageAccess.Steam => "Steam ownership required",
            PackageAccess.License when _licensed => "License active",
            PackageAccess.License when profile != null => "License required",
            PackageAccess.License when checking => "Checking license…",
            PackageAccess.License when connected => "License status unavailable",
            PackageAccess.License => "Sign in to check license",
            _ => null
        };
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    public bool CanManage => !Busy && !Blocked && !_checkingAccount;
    public bool CanAct => CanInstall ? CanManage : CanOpen;
    public bool AlsoOpen => CanInstall && CanOpen && !Busy;
    public bool Current => !IsExtension && CanOpen && !CanInstall && Releases.Length != 0;
    public string OpenName => "Open " + Name;
    public static string RevealLabel => OperatingSystem.IsMacOS() ? "Show in Finder" : "Show in Explorer";
    public Bitmap? Icon => InstalledIcon ?? BundledIcon;
    public bool UsesFallbackIcon => Icon == null;
    private string? Version => Installed?.Version ?? Release?.Version;
    public string? DisplayVersion => Version is { Length: 40 } id && id.All(char.IsAsciiHexDigit) ? null : Version;
    public string? VersionInfo => HasUpdate
        ? $"Installed  {Version}\nAvailable  {Release!.Version}"
        : Version;
    public string ActionLabel => (CanInstall, CanOpen) switch
    {
        (true, _) when Failed => "Retry",
        (true, _) => HasUpdate ? "Update" : "Install",
        (_, true) => IsExtension ? "Manage SDK" : "Open",
        _ => "Unavailable"
    };
    public bool Blocked { get; private set; }
    public bool Busy { get; private set; }
    public bool Failed => HasStatus && !Busy;
    public bool HasStatus => Status != null;
    public string? Status { get; private set; }
    public bool Indeterminate => Percent == null;
    public int? Percent { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Report(string? message, int? percent = null, bool busy = false, bool blocked = false)
    {
        Status = percent == null ? message : $"{message} · {percent}%";
        Percent = percent;
        Busy = busy;
        Blocked = blocked;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public string ActionName => ActionLabel + " " + Name;
    public string OptionsName => Name + " options";

    public string RowDetail => !IsExtension || (CanInstall && !HasFiles && Target == null)
        ? AccessLabel ?? Detail : Detail;

    public string Detail => Id switch
    {
        "vertex" => "Map and game content editor",
        "stereoform" => "Game audio authoring",
        _ when Target != null && (CanOpen || CanInstall) => Target.ToString(),
        _ when IsExtension && !CanOpen && !CanInstall => "No compatible build available",
        _ when CanChooseBuild => "Automatic build",
        _ => "Vertex game extension"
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
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, (string Message, bool FromFile)> _failures = new();
    private readonly HashSet<string> _completed = [];
    private static readonly string RecentPath = Path.Combine(Path.GetDirectoryName(CentralUpdateProtocol.PackagesRoot)!, "recent.json");
    private readonly List<string> _projects = [];
    private IEnumerable<LibraryItem> Packages => _software.Concat(_sdks);

    public LibraryWindow()
    {
        var assembly = typeof(LibraryWindow).Assembly.GetName().Name;
        var assets = new Uri($"avares://{assembly}/Assets/");
        const string suffix = "-library-icon.png";
        foreach (var uri in AssetLoader.GetAssets(assets, null))
        {
            var file = Path.GetFileName(uri.AbsolutePath);
            var key = file.EndsWith(suffix, StringComparison.Ordinal) ? file[..^suffix.Length] :
                file.EndsWith("-splash.png", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(file) : null;
            if (key == null) continue;
            using var image = AssetLoader.Open(uri);
            _bundledIcons.Add(key, new Bitmap(image));
        }
        InitializeComponent();
        Navigation.SelectionChanged += (_, _) =>
        {
            PageScroll.ScrollToHome();
            ShowPage();
        };
        Navigation.SelectedIndex = 0;
        LoadProjects();
        Refresh();
        var poll = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        poll.Tick += RefreshCatalog;
        CheckUpdates.Click += RefreshCatalog;
        Opened += (_, _) => poll.Start();
        Opened += RestoreAccount;
        Activated += RefreshAccount;
        Opened += RefreshCatalog;
        Activated += RefreshCatalog;
        Closed += (_, _) =>
        {
            poll.Stop();
            _closed = true;
            _install?.Cancel();
            _lifetime.Cancel();
            _lifetime.Dispose();
            foreach (var icon in _bundledIcons.Values) icon.Dispose();
            foreach (var sdk in _sdks) sdk.InstalledIcon?.Dispose();
        };
    }

    private bool _refreshing;
    private bool _catalogLoaded;
    private bool _offline;
    private DateTime _lastCheck;
    private async void RefreshCatalog(object? sender, EventArgs args)
    {
        if (_refreshing || _closed || _install != null ||
            (sender != CheckUpdates && DateTime.UtcNow - _lastCheck < TimeSpan.FromSeconds(30))) return;
        _refreshing = true;
        CheckUpdates.IsEnabled = false;
        CheckUpdates.Content = "Checking…";
        try
        {
            await Task.Run(Program.Library.PruneSoftware);
            if (_closed || _install != null) return;
            var loaded = await Program.Library.RefreshCatalogAsync();
            if (!_closed && _install == null)
            {
                _offline = !loaded;
                if (loaded)
                {
                    _catalogLoaded = true;
                    Refresh();
                    if (sender == CheckUpdates) ShowStatus("Checked for updates.");
                }
                else ShowPage();
            }
            _lastCheck = DateTime.UtcNow;
        }
        finally
        {
            _refreshing = false;
            CheckUpdates.IsEnabled = _install == null;
            CheckUpdates.Content = "Check for updates";
        }
    }

    private void Refresh()
    {
        var library = Program.Library;
        var paths = Program.Service().Paths;
        var local = library.Installed.ToDictionary(package => package.Id, StringComparer.Ordinal);
        var releases = library.Available.ToDictionary(package => package.Id, StringComparer.Ordinal);
        var editor = paths.OpenEditorExecutable;
        var vertex = new LibraryItem("vertex", false, File.Exists(editor) ? editor : null,
            SelectReleases(releases, ["vertex"]), local.GetValueOrDefault("vertex"), _bundledIcons.GetValueOrDefault("vertex"),
            Banner: _bundledIcons["vertex-splash"]);
        _software = [vertex, .. releases.Values.Concat(local.Values)
            .Where(package => package.IsSoftware && !package.IsVertex).Select(package => package.Id)
            .Distinct(StringComparer.Ordinal).Select(id =>
            {
                var installed = local.GetValueOrDefault(id);
                return new LibraryItem(id, false, library.InstalledEntry(installed),
                    SelectReleases(releases, [id]), installed, _bundledIcons.GetValueOrDefault(id),
                    Banner: _bundledIcons.GetValueOrDefault(id + "-splash"));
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
        UpdatePackageActions();
        Apps.ItemsSource = _software;
        ShowProjects();
        ShowPage();
        foreach (var sdk in previous) sdk.InstalledIcon?.Dispose();
    }

    private static LibraryPackage[] SelectReleases(Dictionary<string, LibraryPackage> releases, string[] ids) =>
        ids.Select(id => releases.GetValueOrDefault(id)).OfType<LibraryPackage>().ToArray();

    private void ShowPage()
    {
        var page = Navigation.SelectedIndex;
        PageTitle.Text = page switch { 0 => "Apps", 1 => "Extensions", 2 => "Updates", _ => "Account" };
        Apps.IsVisible = RecentPanel.IsVisible = OpenProject.IsVisible = page == 0;
        PackageList.IsVisible = page is 1 or 2;
        CheckUpdates.IsVisible = page == 2;
        AccountPanel.IsVisible = page == -1;
        AccountNavigation.Classes.Set("selected", page == -1);
        LibraryStatus.IsVisible = false;
        if (_offline && page >= 0) ShowStatus("Could not refresh the library. Check your connection and try again.");
        var pending = Packages.Where(item => item.HasUpdate).ToArray();
        UpdateCount.Text = pending.Length.ToString(System.Globalization.CultureInfo.CurrentCulture);
        UpdateBadge.IsVisible = pending.Length > 0;
        PackageList.ItemsSource = page switch { 1 => _sdks, 2 => pending, _ => null };
        var completed = Packages.Where(item => item.CanOpen && !item.CanInstall && item.Installed != null &&
            _completed.Contains(item.Installed.Sha256)).ToArray();
        CompletedPanel.IsVisible = page == 2 && completed.Length > 0;
        Completed.ItemsSource = CompletedPanel.IsVisible ? completed : null;
        EmptyLibrary.IsVisible = page == 1 && _sdks.Length == 0 || page == 2 && pending.Length == 0 && !_offline;
        EmptyLibrary.Text = page == 1 ? "No extensions are available." :
            _catalogLoaded ? "Everything is up to date." : "Check for updates to refresh the library.";
        UpdateSession();
    }

    private async void PackageActionClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: LibraryItem item }) return;
        if (item.CanInstall)
            await InstallAsync(item, _failures.GetValueOrDefault(item.Releases[0].Sha256).FromFile);
        else if (item.CanOpen)
            await OpenAsync(item);
    }

    private async void OpenPackageClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: LibraryItem { CanOpen: true } item }) await OpenAsync(item);
    }

    private static string InstalledEntry(LibraryItem item)
    {
        var library = Program.Library;
        var entry = item.Id == "vertex" ? Program.Service().Paths.OpenEditorExecutable :
            item.Installed == null ? item.Entry :
            library.InstalledEntry(library.Installed.FirstOrDefault(p => p.Id == item.Installed.Id));
        return entry != null && File.Exists(entry) ? entry :
            throw new FileNotFoundException(item.Name + " installation could not be found.");
    }

    private async Task OpenAsync(LibraryItem item)
    {
        try
        {
            if (item.IsExtension)
            {
                var service = Program.Service(InstalledEntry(item));
                service.Inspect();
                await new MainWindow(service).ShowDialog(this);
            }
            else if (item.Id == "vertex") Program.Service().OpenEditor();
            else LauncherService.OpenApplication(InstalledEntry(item), item.Name);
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
            if (_closed || _install != null) return;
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
        UpdateSession();
        CheckUpdates.IsEnabled = false;
        UpdatePackageActions();
        var release = item.Releases[0];
        item.Report("Preparing", busy: true);
        ActiveInstall.DataContext = item;

        try
        {
            var package = release;
            string? source = null;
            Uri? download = null;
            if (fromFile)
            {
                source = await PickPackageAsync(item.Name);
                if (source == null) return;
                package = await MatchPackageAsync(item.Releases, source, operation.Token);
            }
            else if (package.Access == PackageAccess.License)
            {
                item.Report("Checking license…", busy: true);
                try
                {
                    download = await _account.DownloadAsync(package, operation.Token);
                    if (download == null)
                    {
                        if (!await SignInAsync()) return;
                        download = await _account.DownloadAsync(package, operation.Token);
                    }
                }
                catch (LicenseRequiredException)
                {
                    if (!await PromptForLicenseAsync(item)) return;
                    download = await _account.DownloadAsync(package, operation.Token);
                }
                if (download == null) throw new InvalidOperationException("Your session expired. Sign in again.");
            }
            else if (package.Access == PackageAccess.Steam)
            {
                item.Report("Checking Steam access…", busy: true);
                (package, download) = await SteamPackageAccess.AuthorizeAsync(item.Releases, operation.Token);
            }

            operation.Token.ThrowIfCancellationRequested();
            item.Report(fromFile ? "Reading package…" : "Downloading…", busy: true);
            var progress = new Progress<(string Phase, int? Percent)>(step =>
            {
                if (_closed || _install != operation) return;
                var phase = step.Percent == null ? step.Phase : fromFile ? "Reading" : "Downloading";
                item.Report(phase, step.Percent, busy: true);
            });
            await Program.Library.InstallAsync(package, source, progress, operation.Token, download);
            if (_closed) return;
            CentralUpdateProtocol.RememberLauncher(Environment.ProcessPath);
            _failures.Remove(release.Sha256);
            if (item.HasUpdate) _completed.Add(package.Sha256);
            Refresh();
            if (Navigation.SelectedIndex == 2 && !EmptyLibrary.IsVisible) ShowStatus(item.Name + (item.HasUpdate ? " updated." : " installed."));
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            _failures.Remove(release.Sha256);
        }
        catch (Exception error)
        {
            var message = error is HttpRequestException or OperationCanceledException
                ? "Download interrupted. Check your connection." : error.Message;
            _failures[release.Sha256] = (message, fromFile);
            if (Navigation.SelectedIndex == -1) ShowStatus(item.Name + " download failed. See Apps or Extensions.");
        }
        finally
        {
            _install = null;
            ActiveInstall.DataContext = null;
            if (!_closed)
            {
                CheckUpdates.IsEnabled = !_refreshing;
                UpdatePackageActions();
                UpdateSession();
            }
        }
    }

    private void UpdatePackageActions()
    {
        foreach (var item in Packages)
        {
            var error = item.CanInstall ? _failures.GetValueOrDefault(item.Releases[0].Sha256).Message : null;
            item.Report(error, blocked: _install != null);
        }
    }

    private void ActiveInstallClicked(object? sender, RoutedEventArgs args)
    {
        if (ActiveInstall.DataContext is not LibraryItem item) return;
        Navigation.SelectedIndex = item.HasUpdate ? 2 : item.IsExtension ? 1 : 0;
        var list = Apps.IsVisible ? Apps : PackageList;
        Dispatcher.UIThread.Post(() => list.ContainerFromItem(item)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void CancelClicked(object? sender, RoutedEventArgs args) => _install?.Cancel();

    private void ShowStatus(string message)
    {
        if (_closed) return;
        LibraryStatus.Text = message;
        LibraryStatus.IsVisible = true;
    }

    private async void LocationClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { DataContext: LibraryItem item } command) return;
        try
        {
            var entry = InstalledEntry(item);
            var target = LauncherService.ApplicationBundle(entry) ?? entry;
            if (command.Tag as string == "copy")
            {
                if (Clipboard == null) throw new InvalidOperationException("Clipboard is unavailable.");
                await Clipboard.SetTextAsync(Path.GetDirectoryName(target)!);
                ShowStatus(item.Name + " install path copied.");
                return;
            }
            var reveal = OperatingSystem.IsMacOS()
                ? new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-R", target } }
                : new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "explorer.exe")) { ArgumentList = { "/select,", target } };
            using var process = Process.Start(reveal);
        }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private static string? ProjectApp(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".vxmap" => "vertex",
        ".sfproject" or ".stereoform" => "stereoform",
        _ => null
    };

    private void LoadProjects()
    {
        try
        {
            if (File.Exists(RecentPath))
            {
                var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentPath)) ?? [];
                _projects.AddRange(paths.Where(path => path != null && Path.IsPathFullyQualified(path) && ProjectApp(path) != null).Take(12));
                return;
            }
            // Start with existing editor histories. Central owns subsequent edits to its list.
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vellocet");
            foreach (var (file, field) in new[] { ("Vertex/recent.json", "Maps"), ("Stereoform/Preferences.json", "RecentProjects") })
            {
                var path = Path.Combine(root, file);
                if (!File.Exists(path)) continue;
                using var history = JsonDocument.Parse(File.ReadAllBytes(path));
                if (!history.RootElement.TryGetProperty(field, out var entries)) continue;
                foreach (var entry in entries.EnumerateArray().Take(6))
                {
                    var project = (field == "Maps" ? entry.GetProperty("Path") : entry).GetString();
                    if (project != null && Path.IsPathFullyQualified(project) && ProjectApp(project) != null)
                        _projects.Add(project);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            ShowStatus("Could not load recent projects.");
        }
    }

    private void ShowProjects()
    {
        var rows = (from path in _projects
                    join app in _software on ProjectApp(path) equals app.Id
                    select new RecentProject(path, app)).ToArray();
        RecentProjects.ItemsSource = rows;
        NoProjects.IsVisible = rows.Length == 0;
    }

    private void SaveProjects()
    {
        ShowProjects();
        try
        {
            PackageLibrary.WriteLocalFile(RecentPath, JsonSerializer.Serialize(_projects));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus("Could not save recent projects.");
        }
    }

    private void ForgetClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: RecentProject project } && _projects.Remove(project.Path)) SaveProjects();
    }

    private async void ProjectClicked(object? sender, RoutedEventArgs args)
    {
        var previous = (sender as Control)?.DataContext as RecentProject;
        var path = previous?.Path;
        try
        {
            if (sender is MenuItem || path == null || !File.Exists(path))
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = path == null ? "Open project" : "Locate " + previous!.Name,
                    FileTypeFilter = [new FilePickerFileType("Vertex and Stereoform projects")
                        { Patterns = ["*.vxmap", "*.sfproject", "*.stereoform"] }]
                });
                path = files.Count == 0 ? null : files[0].TryGetLocalPath();
                if (path == null || _closed) return;
            }
            var id = ProjectApp(path) ?? throw new InvalidDataException("Choose a Vertex map or Stereoform project.");
            var app = _software.FirstOrDefault(item => item.Id == id);
            if (app?.Entry == null)
                throw new FileNotFoundException(id == "vertex" ? "Install Vertex to open this map." : "Install Stereoform to open this project.");
            LauncherService.OpenApplication(InstalledEntry(app), app.Name, path);
            if (previous != null) _projects.Remove(previous.Path);
            _projects.Remove(path);
            _projects.Insert(0, path);
            if (_projects.Count > 12) _projects.RemoveRange(12, _projects.Count - 12);
            SaveProjects();
        }
        catch (Exception error) { ShowStatus(error.Message); }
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
