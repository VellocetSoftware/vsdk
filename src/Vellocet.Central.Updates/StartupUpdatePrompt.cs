// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Vellocet.Central.Updates;

public static class StartupUpdatePrompt
{
    private static int _checked;

    public static async Task CheckAsync(Window owner, string appId, string appName)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (Interlocked.Exchange(ref _checked, 1) != 0) return;

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        void OnClosed(object? sender, EventArgs args) => cancellation.Cancel();

        owner.Closed += OnClosed;
        try
        {
            var launcher = await Task.Run(() => CheckCentralAsync(appId, cancellation.Token), cancellation.Token);
            if (launcher != null && owner.IsVisible && !cancellation.IsCancellationRequested)
                await ShowAsync(owner, launcher, appName);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException)
        {
            // Startup and project access are available when Central is absent or unavailable.
        }
        finally
        {
            owner.Closed -= OnClosed;
        }
    }

    private static async Task<string?> CheckCentralAsync(string appId, CancellationToken cancellation)
    {
        var launchers = CentralUpdateProtocol.FindLaunchers(appId).ToArray();
        for (var index = 0; index < launchers.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var launcher = launchers[index];
            try
            {
                using var check = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                if (index < launchers.Length - 1) check.CancelAfter(TimeSpan.FromSeconds(1.5));
                if (await OffersUpdateAsync(launcher, appId, check.Token).ConfigureAwait(false)) return launcher;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
            {
                // The launcher may have been moved or removed since discovery.
            }
        }
        return null;
    }

    private static async Task<bool> OffersUpdateAsync(string launcher, string appId, CancellationToken cancellation)
    {
        var start = CentralUpdateProtocol.Command(launcher);
        start.CreateNoWindow = true;
        start.ArgumentList.Add(CentralUpdateProtocol.CheckArgument);
        start.ArgumentList.Add(appId);
        start.ArgumentList.Add(AppContext.BaseDirectory);
        using var process = Process.Start(start);
        if (process == null) return false;
        try
        {
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            return process.ExitCode == CentralUpdateProtocol.UpdateAvailable;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            throw;
        }
    }

    private static Task ShowAsync(Window owner, string launcher, string appName)
    {
        var message = new TextBlock { Text = $"A new version of {appName} is available.", TextWrapping = TextWrapping.Wrap };
        var later = new Button { Content = "Later", IsCancel = true };
        var open = new Button { Content = "Open Vellocet Central", IsDefault = true };
        var dialog = new Window
        {
            Title = "Update available",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(24), Spacing = 16,
                Children =
                {
                    message,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
                        Children = { later, open },
                    },
                },
            },
        };
        later.Click += (_, _) => dialog.Close();
        open.Click += (_, _) =>
        {
            try
            {
                var start = CentralUpdateProtocol.Command(launcher);
                if (OperatingSystem.IsMacOS())
                {
                    start.FileName = "/usr/bin/open";
                    start.ArgumentList.Add("-a");
                    start.ArgumentList.Add(new FileInfo(launcher).Directory!.Parent!.Parent!.FullName);
                }
                using var process = Process.Start(start) ?? throw new IOException("Could not start Central.");
                dialog.Close();
            }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
            {
                message.Text = "Open Vellocet Central from Steam to install the update.";
                open.IsEnabled = false;
            }
        };
        return dialog.ShowDialog(owner);
    }
}
