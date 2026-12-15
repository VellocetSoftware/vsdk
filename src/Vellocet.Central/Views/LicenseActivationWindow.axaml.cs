// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using Avalonia.Controls;

namespace Vellocet.Central.Views;

public partial class LicenseActivationWindow : Window
{
    public LicenseActivationWindow()
    {
        InitializeComponent();
        Opened += (_, _) => KeyInput.Focus();
        Cancel.Click += (_, _) => Close(false);
        Closing += (_, args) => args.Cancel = !Submit.IsEnabled && args.CloseReason == WindowCloseReason.WindowClosing;
        Closed += (_, _) => KeyInput.Clear();
    }

    internal Task<bool> PromptAsync(Window owner, string email, string? product, Func<string, Task<string?>> activate)
    {
        Heading.Text = product == null ? "Activate license" : $"Activate {product} license";
        Email.Text = email;
        Submit.Click += async (_, _) =>
        {
            var key = KeyInput.Text?.Trim() ?? "";
            Error.IsVisible = false;
            KeyInput.IsEnabled = Cancel.IsEnabled = Submit.IsEnabled = false;
            Submit.Content = "Activating…";
            var message = key.Length == 32 ? await activate(key) : "Enter a 32-character license key.";
            if (!IsVisible) return;
            KeyInput.IsEnabled = Cancel.IsEnabled = Submit.IsEnabled = true;
            Submit.Content = "Activate license";
            if (message == null) { Close(true); return; }
            Error.Text = message;
            Error.IsVisible = true;
            KeyInput.Focus();
            KeyInput.SelectAll();
        };
        return ShowDialog<bool>(owner);
    }
}
