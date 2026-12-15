// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Vellocet.Central.Views;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The window cancels and disposes its sign-in operation when it closes.")]
public partial class AccountSignInWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new(TimeSpan.FromMinutes(10));
    private Uri? _address;

    public AccountSignInWindow()
    {
        InitializeComponent();
        Opened += ConnectAsync;
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    private async void ConnectAsync(object? sender, EventArgs args)
    {
        var cancellation = _lifetime.Token;
        try
        {
            var request = await AccountPackageAccess.BeginAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            _address = new Uri(AccountPackageAccess.AccountUrl + $"?connect={request.Id:D}");
            Code.Text = request.Id.ToString("N")[..8].ToUpperInvariant();
            Code.IsVisible = ContinueButton.IsVisible = true;
            await OpenBrowserAsync();
            var token = await AccountPackageAccess.ExchangeAsync(request, cancellation);
            if (IsVisible) Close(token);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or
            InvalidDataException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (!IsVisible) return;
            ContinueButton.IsVisible = Code.IsVisible = false;
            Status.Text = cancellation.IsCancellationRequested ? "Sign-in expired. Close this window and try again." :
                error is InvalidOperationException ? error.Message : "Could not connect. Close this window and try again.";
        }
    }

    private async Task OpenBrowserAsync()
    {
        Status.Text = await OpenBrowserAsync(this, _address!)
            ? "Use your browser to sign in. Approve only if the codes match. This code expires in 10 minutes."
            : "Could not open your browser. Choose Open browser to try again.";
    }

    internal static async Task<bool> OpenBrowserAsync(Window window, Uri address)
    {
        try { return await window.Launcher.LaunchUriAsync(address); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private async void ContinueClicked(object? sender, RoutedEventArgs args) => await OpenBrowserAsync();
    private void CancelClicked(object? sender, RoutedEventArgs args) => Close();
}
