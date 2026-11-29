// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Vellocet.Central.Updates;

namespace Vellocet.Central.Views;

internal sealed record LibraryItem(
    bool IsExtension, string? Entry, LibraryPackage? Release, LibraryPackage? Installed)
{
    public Bitmap? Icon { get; } = IsExtension ? LoadIcon(Entry) : null;
    public string Name => Release?.Name ?? Installed?.Name ??
        Path.GetFileNameWithoutExtension(Entry)!.Replace('_', ' ') + " SDK";
    public bool IsInstalled => Entry != null;
    public bool CanDownload => Release != null && (Installed == null ||
        (IsExtension ? Release.Sha256 != Installed.Sha256 : Release.IsNewerThan(Installed)));
    public bool CanImport => CanDownload && Release!.BrowserDownload;
    public string DownloadLabel => IsInstalled ? "Update" : "Download";
    public string DownloadName => DownloadLabel + " " + Name;
    public string OpenLabel => IsExtension ? "Manage SDK" : "Open " + Name;
    public string OpenName => IsExtension ? "Manage " + Name : OpenLabel;
    public string ImportName => "Install " + Name + " archive";
    public string Description => IsInstalled ? "Installed · Authoring assets and compiler" : "Authoring assets and compiler";

    private static Bitmap? LoadIcon(string? manifest)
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
            // Optional artwork must not prevent opening the SDK.
            return null;
        }
    }
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The install operation owns its cancellation source. Closing the window cancels the operation.")]
public partial class LibraryWindow : Window
{
    private LauncherService _service;
    private LibraryItem[] _sdks = [];
    private LibraryPackage? _vertexRelease;
    private CancellationTokenSource? _download;
    private bool _closed;

    public LibraryWindow() : this(Program.Service()) { }

    internal LibraryWindow(LauncherService service)
    {
        _service = service;
        InitializeComponent();
        Refresh();
        if (Program.Library.Notice is { } notice) ShowStatus(notice);
        Closed += (_, _) =>
        {
            _closed = true;
            _download?.Cancel();
            foreach (var sdk in _sdks) sdk.Icon?.Dispose();
        };
    }

    private void Refresh()
    {
        var library = Program.Library;
        var installed = library.Installed.ToArray();
        var vertex = installed.FirstOrDefault(package => package.IsVertex);
        _vertexRelease = library.Available.FirstOrDefault(package => package.IsVertex);
        OpenEditor.IsVisible = File.Exists(_service.Paths.OpenEditorExecutable);
        DownloadEditor.IsVisible = _vertexRelease != null && (vertex != null || !OpenEditor.IsVisible) &&
            (vertex == null || _vertexRelease.IsNewerThan(vertex));
        DownloadEditor.Content = vertex == null ? "Download Vertex" : "Update Vertex";
        ImportEditor.IsVisible = DownloadEditor.IsVisible && _vertexRelease!.BrowserDownload;
        VertexStatus.Text = OpenEditor.IsVisible ? "Installed · Map editor" :
            DownloadEditor.IsVisible ? "Map editor" : "Map editor · Download unavailable";

        var software = library.Available.Concat(installed).Where(package => package.IsSoftware && !package.IsVertex)
            .Select(package => package.Id).Distinct(StringComparer.Ordinal);
        SoftwareList.ItemsSource = software.Select(id =>
        {
            var local = installed.FirstOrDefault(package => package.Id == id);
            return new LibraryItem(false, library.InstalledEntry(local),
                library.Available.FirstOrDefault(package => package.Id == id), local);
        }).ToArray();

        var sdks = library.Available.Where(package => !package.IsSoftware).Select(package =>
        {
            var local = installed.FirstOrDefault(entry => entry.Id == package.Id);
            return new LibraryItem(true, library.InstalledEntry(local), package, local);
        }).ToList();
        foreach (var manifest in _service.Paths.Manifests.Where(path => sdks.All(sdk => sdk.Entry != path)))
            sdks.Add(new LibraryItem(true, manifest, null, installed.FirstOrDefault(pkg => library.InstalledEntry(pkg) == manifest)));
        var previous = _sdks;
        _sdks = sdks.ToArray();
        SdkList.ItemsSource = _sdks;
        EmptyLibrary.IsVisible = _sdks.Length == 0;
        foreach (var sdk in previous) sdk.Icon?.Dispose();
    }

    private void OpenEditorClicked(object? sender, RoutedEventArgs args)
    {
        try { _service.OpenEditor(); ShowStatus("Opened Vertex."); }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private async void OpenItemClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: LibraryItem { Entry: { } entry } item }) return;
        try
        {
            if (item.IsExtension)
            {
                var service = Program.Service(entry);
                service.Inspect();
                await new MainWindow(service).ShowDialog(this);
            }
            else LauncherService.OpenApplication(entry, item.Name);
        }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private async void DownloadEditorClicked(object? sender, RoutedEventArgs args)
    {
        if (_vertexRelease is { } package) await DownloadAsync(package);
    }

    private async void ImportEditorClicked(object? sender, RoutedEventArgs args)
    {
        if (_vertexRelease is { } package) await ImportAsync(package);
    }

    private async void DownloadClicked(object? sender, RoutedEventArgs args)
    {
        if (PackageFrom(sender) is { } package) await DownloadAsync(package);
    }

    private async void ImportClicked(object? sender, RoutedEventArgs args)
    {
        if (PackageFrom(sender) is { } package) await ImportAsync(package);
    }

    private static LibraryPackage? PackageFrom(object? sender) =>
        ((sender as Button)?.DataContext as LibraryItem)?.Release;

    private async Task DownloadAsync(LibraryPackage package)
    {
        if (!package.BrowserDownload)
        {
            await InstallAsync(package, null);
            return;
        }
        await OpenBrowserAsync(package.Download,
            "Once the download finishes in your browser, choose Install archive.");
    }

    private async void AccountClicked(object? sender, RoutedEventArgs args) =>
        await OpenBrowserAsync(new Uri("https://nexus.vellocetsoftware.com/central/account"));

    private async Task OpenBrowserAsync(Uri address, string? status = null)
    {
        try
        {
            if (!await Launcher.LaunchUriAsync(address))
                ShowStatus("Could not open the browser.");
            else if (status != null)
                ShowStatus(status);
        }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private async Task ImportAsync(LibraryPackage package)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the " + package.Name + " archive",
                FileTypeFilter = [new FilePickerFileType("Vellocet package") { Patterns = ["*.vellocetpackage", "*.zip"] }]
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await InstallAsync(package, path);
        }
        catch (Exception error) { ShowStatus(error.Message); }
    }

    private async Task InstallAsync(LibraryPackage package, string? source)
    {
        if (_download != null || _closed) return;

        using var operation = new CancellationTokenSource();
        _download = operation;
        LibraryActions.IsEnabled = false;
        CancelDownload.IsVisible = DownloadProgress.IsVisible = true;
        DownloadProgress.Value = 0;
        ShowStatus("Installing " + package.Name + "…");
        try
        {
            await Program.Library.InstallAsync(package, source, new Progress<int>(percent =>
            {
                if (!_closed && _download == operation) DownloadProgress.Value = percent;
            }), operation.Token);
            if (_closed) return;

            CentralUpdateProtocol.RememberLauncher(package.Id, Environment.ProcessPath);
            _service = Program.Service();
            Refresh();
            ShowStatus(package.Name + " is installed.");
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (!_closed) ShowStatus("Install cancelled.");
        }
        catch (HttpRequestException)
        {
            if (!_closed) ShowStatus("Download failed. Check your connection and try again.");
        }
        catch (Exception error)
        {
            if (!_closed) ShowStatus(error.Message);
        }
        finally
        {
            _download = null;
            if (!_closed)
            {
                LibraryActions.IsEnabled = true;
                CancelDownload.IsVisible = DownloadProgress.IsVisible = false;
            }
        }
    }

    private void CancelClicked(object? sender, RoutedEventArgs args) => _download?.Cancel();

    private void ShowStatus(string message)
    {
        LibraryStatus.Text = message;
        LibraryStatus.IsVisible = true;
    }
}
