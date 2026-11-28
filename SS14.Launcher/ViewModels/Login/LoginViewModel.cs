using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Toolkit.Mvvm.ComponentModel;
using Splat;
using SS14.Launcher.Api;
using SS14.Launcher.Localization;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.Logins;
using SS14.Launcher.Models.Steam;
using SS14.Launcher.Utility;

namespace SS14.Launcher.ViewModels.Login;

/// <summary>
/// The ways to sign in offered on the login screen.
/// </summary>
public enum LoginMethod
{
    /// <summary>Nothing picked yet, the user is shown the choice.</summary>
    None,
    Ss14,
    Steam,
    Discord
}

public partial class LoginViewModel : BaseLoginViewModel
{
    private readonly AuthApi _authApi;
    private readonly LoginManager _loginMgr;
    private readonly DataManager _dataManager;
    private readonly LocalizationManager _loc = LocalizationManager.Instance;

    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _isInputValid;

    [ObservableProperty] private LoginMethod _method;

    // The auth server the user picked for the login they are filling in, null for the launcher's own.
    // Deliberately not remembered between logins: using another one is something to be sure about every time.
    [ObservableProperty] private Uri? _customAuthServer;

    public LoginViewModel(MainWindowLoginViewModel parentVm, AuthApi authApi,
        LoginManager loginMgr, DataManager dataManager) : base(parentVm)
    {
        BusyText = _loc.GetString("login-login-busy-logging-in");
        _authApi = authApi;
        _loginMgr = loginMgr;
        _dataManager = dataManager;

        PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(Username):
                case nameof(Password):
                    IsInputValid = !string.IsNullOrEmpty(Username) && !string.IsNullOrEmpty(Password);
                    break;

                case nameof(Method):
                    OnPropertyChanged(nameof(Title));
                    OnPropertyChanged(nameof(IsChoosing));
                    OnPropertyChanged(nameof(IsSs14));
                    OnPropertyChanged(nameof(IsSteam));
                    OnPropertyChanged(nameof(IsDiscord));
                    goto case nameof(CustomAuthServer);

                case nameof(CustomAuthServer):
                    OnPropertyChanged(nameof(AuthServerText));
                    OnPropertyChanged(nameof(HasAuthServer));
                    OnPropertyChanged(nameof(AccountLinksVisible));
                    OnPropertyChanged(nameof(CustomAccountNoteVisible));
                    break;
            }
        };
    }

    public string Title => _loc.GetString(Method switch
    {
        LoginMethod.Ss14 => "login-login-button-ss14",
        LoginMethod.Steam => "login-login-button-steam",
        LoginMethod.Discord => "login-login-button-discord",
        _ => "login-login-title"
    });

    public bool IsChoosing => Method == LoginMethod.None;
    public bool IsSs14 => Method == LoginMethod.Ss14;
    public bool IsSteam => Method == LoginMethod.Steam;
    public bool IsDiscord => Method == LoginMethod.Discord;

    /// <summary>
    /// The address of the auth server the launcher uses for the selected kind of login unless the user picks another.
    /// Empty if there is none, which can only be the case for Steam and Discord.
    /// </summary>
    public string DefaultAuthServerText => Method switch
    {
        LoginMethod.None => "",
        LoginMethod.Ss14 => ConfigConstants.AuthUrl.Urls[0],
        _ => ConfigConstants.AltAuthUrl?.ToString() ?? ""
    };

    public string AuthServerText => CustomAuthServer?.ToString() ?? DefaultAuthServerText;

    // Regular logins always have the launcher's own auth server to fall back to, Steam and Discord ones might not.
    private Uri? AltAuthServer => CustomAuthServer ?? ConfigConstants.AltAuthUrl;
    public bool HasAuthServer => IsSs14 || AltAuthServer != null;

    // Registering and the like happen on the website that goes with an auth server. We only know our own.
    public bool AccountLinksVisible => IsSs14 && CustomAuthServer == null;
    public bool CustomAccountNoteVisible => IsSs14 && CustomAuthServer != null;

    public void ChooseSs14() => Choose(LoginMethod.Ss14);
    public void ChooseSteam() => Choose(LoginMethod.Steam);
    public void ChooseDiscord() => Choose(LoginMethod.Discord);
    public void BackPressed() => Choose(LoginMethod.None);

    private void Choose(LoginMethod method)
    {
        if (Busy)
            return;

        StartOver();
        Method = method;
    }

    /// <summary>
    /// Go back to the choice of how to sign in, forgetting what was entered.
    /// </summary>
    private void StartOver()
    {
        // An auth server picked for one login must not silently carry over to the next.
        CustomAuthServer = null;
        Password = "";
        Method = LoginMethod.None;
    }

    /// <summary>
    /// Use another auth server for the login being filled in.
    /// </summary>
    /// <param name="server">The auth server, or null to go back to the launcher's own.</param>
    public void SetAuthServer(Uri? server)
    {
        var isDefault = AltAuthApi.TryParseServer(DefaultAuthServerText, out var defaultServer) && server == defaultServer;
        CustomAuthServer = isDefault ? null : server;
    }

    public async void OnLogInButtonPressed()
    {
        if (!IsSs14 || !IsInputValid || Busy)
        {
            return;
        }

        Busy = true;
        try
        {
            var server = CustomAuthServer;
            var request = new AuthApi.AuthenticateRequest(Username, Password);
            var resp = await _authApi.AuthenticateAsync(request, server);

            if (await DoLogin(this, request, server, resp, _loginMgr, _authApi))
            {
                Username = "";
                StartOver();
            }

            _dataManager.CommitConfig();
        }
        finally
        {
            Busy = false;
        }
    }

    /// <param name="server">The auth server <paramref name="resp"/> came from, null for the launcher's own.</param>
    public static async Task<bool> DoLogin<T>(
        T vm,
        AuthApi.AuthenticateRequest request,
        Uri? server,
        AuthenticateResult resp,
        LoginManager loginMgr,
        AuthApi authApi)
        where T : BaseLoginViewModel, IErrorOverlayOwner
    {
        var loc = LocalizationManager.Instance;
        if (resp.IsSuccess)
        {
            var loginInfo = resp.LoginInfo;
            var oldLogin = loginMgr.Logins.Lookup(loginInfo.UserId);
            if (oldLogin.HasValue)
            {
                // Already had this login, apparently.
                // Thanks user.
                //
                // Log the OLD token out since we don't need two of them.
                // This also has the upside of re-available-ing the account
                // if the user used the main login prompt on an account we already had, but as expired.

                // The old token goes to the auth server it came from, which need not be the one just logged in to.
                var oldInfo = oldLogin.Value.LoginInfo;
                await authApi.LogoutTokenAsync(oldInfo.Token.Token, oldInfo.AuthServer);
                oldInfo.AuthServer = loginInfo.AuthServer;
                loginMgr.ActiveAccountId = loginInfo.UserId;
                loginMgr.UpdateToNewToken(loginMgr.ActiveAccount!, loginInfo.Token);
                return true;
            }

            loginMgr.AddFreshLogin(loginInfo);
            loginMgr.ActiveAccountId = loginInfo.UserId;
            return true;
        }

        if (resp.Code == AuthApi.AuthenticateDenyResponseCode.TfaRequired)
        {
            vm.ParentVM.SwitchToAuthTfa(request, server);
            return false;
        }

        var errors = AuthErrorsOverlayViewModel.AuthCodeToErrors(resp.Errors, resp.Code);
        vm.OverlayControl = new AuthErrorsOverlayViewModel(vm, loc.GetString("login-login-error-title"), errors);
        return false;
    }

    public async void OnSteamLogInButtonPressed()
    {
        if (!IsSteam || Busy || AltAuthServer is not { } server)
            return;

        Busy = true;
        try
        {
            var customServer = CustomAuthServer;
            await EnsureProviderOffered(server, LoginInfo.ProviderSteam);

            var loginInfo = await Task.Run(() =>
            {
                var steam = SteamClient.Connect();
                return LoginInfo.ForSteam(steam.SteamId, steam.PersonaName, customServer);
            });

            if (!_loginMgr.Logins.Lookup(loginInfo.UserId).HasValue)
                _loginMgr.AddFreshLogin(loginInfo);

            _loginMgr.ActiveAccountId = loginInfo.UserId;
            _dataManager.CommitConfig();
            StartOver();
        }
        catch (Exception e) when (e is SteamException or AltAuthException)
        {
            OverlayControl = new AuthErrorsOverlayViewModel(this, _loc.GetString("login-login-error-title"), [e.Message]);
        }
        finally
        {
            Busy = false;
        }
    }

    public async void OnDiscordLogInButtonPressed()
    {
        if (!IsDiscord || Busy || AltAuthServer is not { } server)
            return;

        Busy = true;
        BusyText = _loc.GetString("login-login-busy-browser");
        try
        {
            var customServer = CustomAuthServer;
            var altAuthApi = await EnsureProviderOffered(server, LoginInfo.ProviderDiscord);

            var session = await altAuthApi.DiscordLoginAsync(server, CancellationToken.None);

            var loginInfo = LoginInfo.ForDiscord(customServer);
            if (_loginMgr.Logins.Lookup(loginInfo.UserId) is { HasValue: true } existing)
                loginInfo = existing.Value.LoginInfo;
            else
                _loginMgr.AddFreshLogin(loginInfo);

            // The session is kept so that connecting to servers does not need the browser again.
            _dataManager.SetAltSession(loginInfo, server, session);
            _dataManager.SetLoginUsername(loginInfo, session.Username);

            _loginMgr.ActiveAccountId = loginInfo.UserId;
            _dataManager.CommitConfig();
            StartOver();
        }
        catch (AltAuthException e)
        {
            OverlayControl = new AuthErrorsOverlayViewModel(this, _loc.GetString("login-login-error-title"), [e.Message]);
        }
        finally
        {
            BusyText = _loc.GetString("login-login-busy-logging-in");
            Busy = false;
        }
    }

    /// <summary>
    /// Make sure an alt auth server can be reached and does the kind of login the user picked,
    /// so that they find out now and not when they connect to a game server.
    /// </summary>
    /// <exception cref="AltAuthException">Thrown if it cannot be reached or does not do this kind of login.</exception>
    private async Task<AltAuthApi> EnsureProviderOffered(Uri server, string provider)
    {
        var altAuthApi = new AltAuthApi(Locator.Current.GetRequiredService<HttpClient>());
        if (!await altAuthApi.SupportsProviderAsync(server, provider, CancellationToken.None))
        {
            throw new AltAuthException(_loc.GetString(
                "login-login-error-provider-unavailable",
                ("server", server.Authority),
                ("provider", _loc.GetString($"login-provider-{provider}"))));
        }

        return altAuthApi;
    }

    public void RegisterPressed()
    {
        // Registration is purely via website now, sorry.
        Helpers.OpenUri(ConfigConstants.AccountRegisterUrl);
    }

    public void ResendConfirmationPressed()
    {
        // Resending confirmation is purely via website now, sorry.
        Helpers.OpenUri(ConfigConstants.AccountResendConfirmationUrl);
    }

    public void ForgotPasswordPressed()
    {
        // Forgot password is purely via website now, sorry.
        Helpers.OpenUri(ConfigConstants.AccountForgotPasswordUrl);
    }
}
