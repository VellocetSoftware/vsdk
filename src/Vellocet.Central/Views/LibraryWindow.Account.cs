// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace Vellocet.Central.Views;

internal sealed record ActiveLicense(string Name, Bitmap? Icon);

public partial class LibraryWindow
{
    private readonly AccountPackageAccess _account = new();
    private bool _checking = true;
    private bool _unverified;
    private DateTime _lastRefresh;

    private async void RestoreAccount(object? sender, EventArgs args)
    {
        await _account.RestoreAsync();
        _checking = false;
        if (_closed) return;
        UpdateSession();
        if (_account.Connected) await LoadLicensesAsync();
    }

    private async void RefreshAccount(object? sender, EventArgs args)
    {
        if (_account.Connected && _install == null && DateTime.UtcNow - _lastRefresh > TimeSpan.FromSeconds(15))
            await LoadLicensesAsync();
    }

    private string ProductName(string id) => Packages.FirstOrDefault(item => item.Id == id)?.Name ??
        (id switch { "stereoform" => "Stereoform", "synthmesc" => "Synthmesc", _ => id });

    private void UpdateSession()
    {
        var connected = _account.Connected;
        var profile = _account.Profile;
        SignIn.IsEnabled = SessionAction.IsEnabled = !_checking && _install == null;
        ActivateLicense.IsEnabled = SessionAction.IsEnabled && profile != null && !_unverified;
        SessionState.Text = _checking && profile == null ? "Checking…" : !connected ? "Signed out" :
            _unverified ? "Unverified" : "Signed in";
        SignedOut.IsVisible = !connected;
        Profile.IsVisible = connected;
        SignInCaption.Text = _install != null ? "Sign in when the installation finishes." :
            _checking ? "Checking account…" : "Sign-in continues in your browser.";
        AccountEmail.Text = profile?.Email ?? (_checking ? "Checking account…" : "Reconnect to verify your account.");
        StorageWarning.Text = _account.StorageWarning;
        StorageWarning.IsVisible = _account.StorageWarning != null;
        Activation.IsVisible = connected;
        var products = _unverified ? null : profile?.Products;
        Licenses.IsVisible = products is { Length: > 0 };
        Licenses.ItemsSource = products?.Select(id => new ActiveLicense(ProductName(id), _bundledIcons.GetValueOrDefault(id))).ToArray();
        LicenseState.IsVisible = !Licenses.IsVisible;
        LicenseState.Text = _checking ? "Checking licenses…" :
            _unverified ? "License status unavailable." : "No active licenses.";
        ActivateLicense.Classes.Set("primary", !Licenses.IsVisible);
        ActivateLicense.Classes.Set("outline", Licenses.IsVisible);
        foreach (var item in Packages) item.UpdateAccess(_unverified ? null : profile, connected, _checking);
    }

    private async void AccountPageClicked(object? sender, RoutedEventArgs args)
    {
        Navigation.SelectedIndex = -1;
        UpdateSession();
        if (_account.Connected && _install == null) await LoadLicensesAsync();
    }

    private async void ProductLicenseClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { DataContext: LibraryItem { CanActivate: true } item } && !_checking && _install == null)
            await PromptForLicenseAsync(item);
    }

    private async void LicenseClicked(object? sender, RoutedEventArgs args) => await PromptForLicenseAsync();

    private async Task<bool> PromptForLicenseAsync(LibraryItem? item = null)
    {
        if (_closed || _checking) return false;
        if (!_account.Connected && !await SignInAsync()) return false;
        if (_account.Profile == null || _unverified || item != null && _account.Profile.Products.Contains(item.Id))
            await LoadLicensesAsync();
        if (_closed || _unverified || _account.Profile is not { } profile) return false;
        if (item != null && profile.Products.Contains(item.Id)) return true;

        _checking = true;
        UpdateSession();
        try
        {
            var accepted = await new LicenseActivationWindow().PromptAsync(this, profile.Email, item?.Name,
                key => RequestLicensesAsync(key, item?.Id));
            if (_closed || !accepted || _account.Profile?.Activated is not { } product) return false;
            ShowStatus(ProductName(product) + " license activated.");
            return true;
        }
        finally
        {
            _checking = false;
            if (!_closed) UpdateSession();
        }
    }

    private async Task LoadLicensesAsync()
    {
        if (_checking || _closed || !_account.Connected) return;
        _checking = true;
        UpdateSession();
        var error = await RequestLicensesAsync(null, null);
        _checking = false;
        if (_closed) return;
        UpdateSession();
        if (error != null) ShowStatus(error);
    }

    private async Task<string?> RequestLicensesAsync(string? key, string? product)
    {
        try
        {
            var result = await _account.LicensesAsync(key, product, _lifetime.Token);
            _unverified = false;
            if (key != null && (result.Activated == null || product != null && result.Activated != product ||
                !result.Products.Contains(result.Activated)))
                return "Could not confirm activation. Check your licenses and try again.";
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException
            or InvalidDataException or JsonException)
        {
            if (key == null) _unverified = true;
            return error is InvalidOperationException ? error.Message : "Could not check licenses. Try again.";
        }
        finally { _lastRefresh = DateTime.UtcNow; }
    }

    private async Task<bool> SignInAsync()
    {
        _checking = true;
        UpdateSession();
        var token = await new AccountSignInWindow().ShowDialog<string?>(this);
        if (!_closed && token != null) await _account.SaveAsync(token);
        _checking = false;
        if (_closed) return false;
        UpdateSession();
        if (token == null) return false;
        await LoadLicensesAsync();
        return !_closed && _account.Connected;
    }

    private async void SessionClicked(object? sender, RoutedEventArgs args)
    {
        if (!_account.Connected)
        {
            await SignInAsync();
            return;
        }

        _checking = true;
        UpdateSession();
        try { await _account.SignOutAsync(_lifetime.Token); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            ShowStatus("Could not revoke this session online. Use Manage account to sign out all desktops.");
        }
        finally
        {
            _checking = false;
            if (!_closed) UpdateSession();
        }
    }

    private async void AccountClicked(object? sender, RoutedEventArgs args)
    {
        _lastRefresh = default;
        if (!await AccountSignInWindow.OpenBrowserAsync(this, AccountPackageAccess.AccountUrl))
            ShowStatus("Could not open your browser.");
    }
}
