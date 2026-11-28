using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SS14.Launcher.Api;
using SS14.Launcher.Localization;

namespace SS14.Launcher.Views.Login;

/// <summary>
/// Asks which auth server to use for a login, making sure the user knows what that means.
/// </summary>
public partial class AuthServerDialog : Window
{
    private readonly string _defaultAddress;

    public AuthServerDialog() : this("", "", external: false)
    {
    }

    /// <param name="address">The address to start with.</param>
    /// <param name="defaultAddress">The auth server the launcher uses by itself, empty if it has none.</param>
    /// <param name="external">Whether the login is one through Steam or Discord, instead of a username and password.</param>
    public AuthServerDialog(string address, string defaultAddress, bool external)
    {
        _defaultAddress = defaultAddress;

        InitializeComponent();

        Warning.Text = LocalizationManager.Instance.GetString(
            external ? "auth-server-dialog-warning-external" : "auth-server-dialog-warning-ss14");

        DefaultButton.IsVisible = defaultAddress != "";

        AddressBox.TextChanged += (_, _) => UpdateSubmitValid();
        AddressBox.Text = address;
        UpdateSubmitValid();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
        }

        base.OnKeyDown(e);
    }

    private void UpdateSubmitValid()
    {
        var empty = string.IsNullOrWhiteSpace(AddressBox.Text);
        var valid = !empty && AltAuthApi.TryParseServer(AddressBox.Text!.Trim(), out _);

        SubmitButton.IsEnabled = valid;
        InvalidLabel.IsVisible = !valid && !empty;
    }

    private void TrySubmit(object? sender, RoutedEventArgs e)
    {
        if (AltAuthApi.TryParseServer(AddressBox.Text?.Trim() ?? "", out var server))
            Close(new AuthServerDialogResult(server));
    }

    private void UseDefault(object? sender, RoutedEventArgs e)
    {
        Close(new AuthServerDialogResult(null));
    }

    private void Cancel(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }
}

/// <param name="Server">The auth server picked, null for the one the launcher uses by itself.</param>
public sealed record AuthServerDialogResult(Uri? Server);
