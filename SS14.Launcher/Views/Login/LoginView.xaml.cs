using Avalonia.Controls;
using Avalonia.Interactivity;
using SS14.Launcher.ViewModels.Login;

namespace SS14.Launcher.Views.Login;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
    }

    private void ToggleShowPassword(object? sender, RoutedEventArgs e)
    {
        PasswordBox.RevealPassword = ShowPassword.IsChecked ?? false;
    }

    private async void ChangeAuthServer(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LoginViewModel vm || TopLevel.GetTopLevel(this) is not Window window)
            return;

        var dialog = new AuthServerDialog(vm.AuthServerText, vm.DefaultAuthServerText, external: !vm.IsSs14);
        if (await dialog.ShowDialog<AuthServerDialogResult?>(window) is { } result)
            vm.SetAuthServer(result.Server);
    }
}
