// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Vellocet.Central.Views;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The window cancels and disposes its sign-in operation when it closes.")]
public partial class AccountSignInWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private string? _email;

    public AccountSignInWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Input.Focus();
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    private async void ContinueClicked(object? sender, RoutedEventArgs args)
    {
        var value = Input.Text?.Trim() ?? "";
        var email = _email ?? value;
        var cancellation = _lifetime.Token;
        ContinueButton.IsEnabled = Restart.IsEnabled = Input.IsEnabled = false;
        Status.IsVisible = false;
        try
        {
            await AccountPackageAccess.SignInAsync(email, _email == null ? null : value, cancellation);
            if (cancellation.IsCancellationRequested) return;
            if (_email != null) { Close(true); return; }
            _email = email;
            Heading.Text = "Check your email";
            FieldLabel.Text = "Enter the sign-in code sent to " + email + ".";
            Input.Text = "";
            Input.MaxLength = 10;
            ContinueButton.Content = "Sign in";
            Restart.IsVisible = true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            Status.Text = error is InvalidOperationException ? error.Message : "Could not reach Vellocet Central. Try again.";
            Status.IsVisible = true;
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                ContinueButton.IsEnabled = Restart.IsEnabled = Input.IsEnabled = true;
                Input.Focus();
            }
        }
    }

    private void RestartClicked(object? sender, RoutedEventArgs args)
    {
        Input.MaxLength = 320;
        Input.Text = _email;
        _email = null;
        Heading.Text = "Sign in to Vellocet Central";
        FieldLabel.Text = "Email address";
        ContinueButton.Content = "Email me a code";
        Restart.IsVisible = Status.IsVisible = false;
        Input.Focus();
    }
}
