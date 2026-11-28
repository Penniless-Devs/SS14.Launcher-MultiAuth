using Microsoft.Toolkit.Mvvm.ComponentModel;
using SS14.Launcher.Api;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.Logins;

namespace SS14.Launcher.ViewModels.Login;

public partial class ExpiredLoginViewModel (
    MainWindowLoginViewModel parentVm,
    DataManager cfg,
    AuthApi authApi,
    LoginManager loginMgr,
    LoggedInAccount account)
    : BaseLoginViewModel(parentVm)
{
    [ObservableProperty] private string _password = "";
    public LoggedInAccount Account { get; } = account;

    // The password goes to the auth server the login was made on, show which if it is not the launcher's own.
    public string? AuthServerText => Account.LoginInfo.AuthServer?.ToString();

    public async void OnLogInButtonPressed()
    {
        if (Busy)
            return;

        Busy = true;
        try
        {
            var request = new AuthApi.AuthenticateRequest(Account.UserId, Password);
            var server = Account.LoginInfo.AuthServer;
            var resp = await authApi.AuthenticateAsync(request, server);

            await LoginViewModel.DoLogin(this, request, server, resp, loginMgr, authApi);

            cfg.CommitConfig();
        }
        finally
        {
            Busy = false;
        }
    }

    public void OnLogOutButtonPressed()
    {
        cfg.RemoveLogin(Account.LoginInfo);
        cfg.CommitConfig();

        ParentVM.SwitchToLogin();
    }
}
