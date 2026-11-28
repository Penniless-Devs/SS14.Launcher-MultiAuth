using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Toolkit.Mvvm.ComponentModel;

namespace SS14.Launcher.Models.Data;

public partial class LoginInfo : ObservableObject
{
    public const string ProviderSteam = "steam";
    public const string ProviderDiscord = "discord";

    public Guid UserId;
    public string? Username;
    [ObservableProperty] private LoginToken _token;

    /// <summary>
    /// Null for a regular account on the main auth server.
    /// Otherwise the external identity (e.g. <see cref="ProviderSteam"/>) this login uses.
    /// </summary>
    /// <remarks>
    /// External logins have no token here. When connecting, the launcher logs in to their alt auth server
    /// instead, and <see cref="UserId"/> is only a local identifier.
    /// </remarks>
    public string? Provider;

    /// <summary>
    /// The auth server the user picked for this login.
    /// Null to use the launcher's own: <see cref="ConfigConstants.AuthUrl"/> for regular accounts,
    /// <see cref="ConfigConstants.AltAuthUrl"/> for external ones.
    /// </summary>
    public Uri? AuthServer;

    public bool IsExternal => Provider != null;

    /// <summary>
    /// Name to show for this login in the UI, saying what kind of login it is if the name alone does not.
    /// </summary>
    public string DisplayName
    {
        get
        {
            var notes = new List<string>();
            if (Provider == ProviderSteam)
                notes.Add("Steam");

            if (AuthServer != null)
                notes.Add(AuthServer.Authority);

            return notes.Count == 0 ? Username! : $"{Username} ({string.Join(", ", notes)})";
        }
    }

    /// <param name="authServer">The alt auth server picked for this login, null for the launcher's own.</param>
    public static LoginInfo ForSteam(ulong steamId, string personaName, Uri? authServer = null)
    {
        // Local identifier only, the user ID game servers see is assigned by the alt auth server.
        var idBytes = new byte[16];
        "steam"u8.CopyTo(idBytes);
        BitConverter.TryWriteBytes(idBytes.AsSpan(8), steamId);

        return new LoginInfo
        {
            UserId = ExternalId(idBytes, $"{ProviderSteam}|{steamId}", authServer),
            Username = personaName,
            Token = new LoginToken("", DateTimeOffset.MaxValue),
            Provider = ProviderSteam,
            AuthServer = authServer
        };
    }

    /// <param name="authServer">The alt auth server picked for this login, null for the launcher's own.</param>
    public static LoginInfo ForDiscord(Uri? authServer = null)
    {
        // Who this is depends on the Discord account in the user's browser, and is only known to alt auth servers.
        // There is nothing to tell multiple of these apart by, so there is only ever one per auth server.
        var idBytes = new byte[16];
        "discord"u8.CopyTo(idBytes);

        return new LoginInfo
        {
            UserId = ExternalId(idBytes, ProviderDiscord, authServer),
            Username = "Discord",
            Token = new LoginToken("", DateTimeOffset.MaxValue),
            Provider = ProviderDiscord,
            AuthServer = authServer
        };
    }

    /// <summary>
    /// Local identifier for an external login. Logins on an auth server the user picked get one of their own,
    /// so that the same Steam or Discord account can be kept for several auth servers.
    /// </summary>
    private static Guid ExternalId(byte[] defaultId, string identity, Uri? authServer)
    {
        if (authServer == null)
            return new Guid(defaultId);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{identity}|{authServer}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public override string ToString()
    {
        return $"{Username}/{UserId}";
    }
}
