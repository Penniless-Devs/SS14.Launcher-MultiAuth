using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Serilog;
using SS14.Launcher.Localization;

namespace SS14.Launcher.Api;

/// <summary>
/// Talks to alternative auth servers advertised by game servers.
/// These implement the same session API as the main auth server, but log users in through other means like Steam.
/// </summary>
public sealed class AltAuthApi
{
    private static readonly TimeSpan BrowserLoginTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BrowserRequestTimeout = TimeSpan.FromSeconds(5);

    // Anything on this machine, including any web page open in the browser, can send requests to the port we
    // listen on during a browser login. So what arrives there is not trusted: it has to look like a login code,
    // and one the auth server rejects is skipped instead of ending the login.
    private const int MaxBrowserLoginAttempts = 8;
    private const int MaxRequestLineLength = 2048;

    private readonly HttpClient _httpClient;

    public AltAuthApi(HttpClient http)
    {
        _httpClient = http;
    }

    /// <summary>
    /// Parse the address of an alt auth server. Only ones we can talk to securely are accepted.
    /// </summary>
    public static bool TryParseServer(string address, out Uri server)
    {
        server = default!;
        if (!Uri.TryCreate(address.EndsWith('/') ? address : address + "/", UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            return false;

        server = uri;
        return true;
    }

    /// <summary>
    /// The identity Steam tickets for an auth server are bound to.
    /// This stops an auth server from re-using the ticket we give it to log in as us somewhere else.
    /// </summary>
    public static string SteamTicketIdentity(Uri server)
    {
        return "ss14-auth:" + server.Authority.ToLowerInvariant();
    }

    /// <summary>
    /// Get the login providers (e.g. "steam", "discord") an auth server supports.
    /// </summary>
    /// <exception cref="AltAuthException">Thrown if the auth server could not be asked.</exception>
    public Task<IReadOnlyCollection<string>> GetProvidersAsync(Uri server, CancellationToken cancel)
    {
        return Guard<IReadOnlyCollection<string>>(server, async () =>
        {
            var info = await _httpClient.GetFromJsonAsync<InfoResponse>(new Uri(server, "api/auth/info"), cancel);
            return info?.Providers?.Keys.ToArray() ?? [];
        });
    }

    /// <exception cref="AltAuthException">Thrown if the auth server could not be asked.</exception>
    public async Task<bool> SupportsProviderAsync(Uri server, string provider, CancellationToken cancel)
    {
        return (await GetProvidersAsync(server, cancel)).Contains(provider);
    }

    /// <summary>
    /// Check whether a session we kept from an earlier login can still be used.
    /// </summary>
    /// <exception cref="AltAuthException">Thrown if the auth server could not be asked.</exception>
    public Task<bool> CheckSessionAsync(Uri server, string token, CancellationToken cancel)
    {
        return Guard(server, async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server, "api/auth/session"));
            request.Headers.Authorization = new AuthenticationHeaderValue("SS14Auth", token);
            using var resp = await _httpClient.SendAsync(request, cancel);

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                return false;

            resp.EnsureSuccessStatusCode();
            return true;
        });
    }

    /// <returns>Null if this auth server does not support Steam logins.</returns>
    /// <exception cref="AltAuthException">Thrown if the login failed.</exception>
    public Task<AltLoginSession?> SteamLoginAsync(Uri server, string ticketHex, CancellationToken cancel)
    {
        return Guard(server, async () =>
        {
            using var resp = await _httpClient.PostAsJsonAsync(
                new Uri(server, "api/auth/steam"),
                new SteamLoginRequest(ticketHex),
                cancel);

            if (resp.StatusCode == HttpStatusCode.NotFound)
                return null;

            return await ReadSession(server, resp, cancel);
        });
    }

    /// <summary>
    /// Log in with Discord by sending the user through their browser.
    /// </summary>
    /// <remarks>
    /// The auth server handles Discord and then sends the browser to a port we listen on locally with a one-time
    /// code. Only we can redeem that code, as it needs the secret behind the challenge we started the login with.
    /// </remarks>
    /// <exception cref="AltAuthException">Thrown if the login failed or the user took too long.</exception>
    public async Task<AltLoginSession> DiscordLoginAsync(Uri server, CancellationToken cancel)
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Helpers.OpenUri(new Uri(server, $"api/auth/discord/start?challenge={challenge}&port={port}"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(BrowserLoginTimeout);

        for (var attempt = 0; attempt < MaxBrowserLoginAttempts; attempt++)
        {
            string code;
            try
            {
                code = await WaitForBrowserLoginCode(listener, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new AltAuthException("Timed out waiting for the login in your browser");
            }

            var session = await Guard(server, async () =>
            {
                using var resp = await _httpClient.PostAsJsonAsync(
                    new Uri(server, "api/auth/discord/finish"),
                    new BrowserLoginFinishRequest(code, verifier),
                    cancel);

                // Not a code from the login we started, somebody else sent us that.
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                    return null;

                return await ReadSession(server, resp, cancel);
            });

            if (session != null)
                return session;

            Log.Warning("Ignoring a login code that {Server} did not accept", server);
        }

        throw new AltAuthException("Too many invalid login attempts were sent to the launcher");
    }

    /// <summary>
    /// End a session we no longer need. Failing to is not an error, it will expire by itself.
    /// </summary>
    public async Task LogoutAsync(Uri server, string token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(server, "api/auth/logout"));
            request.Headers.Authorization = new AuthenticationHeaderValue("SS14Auth", token);
            using var resp = await _httpClient.SendAsync(request);
        }
        catch (HttpRequestException e)
        {
            Log.Warning(e, "Failed to log out of alt auth server {Server}", server);
        }
    }

    /// <summary>
    /// Wait for the browser to be redirected to us with a login code.
    /// </summary>
    private static async Task<string> WaitForBrowserLoginCode(TcpListener listener, CancellationToken cancel)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancel);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

            string[]? requestLine;
            using (var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                // Browsers sometimes open connections they end up not using, do not get stuck on those.
                requestTimeout.CancelAfter(BrowserRequestTimeout);
                try
                {
                    // "GET /?code=... HTTP/1.1", followed by headers we do not care about.
                    requestLine = (await ReadLineLimited(reader, requestTimeout.Token))?.Split(' ');
                    while (!string.IsNullOrEmpty(await ReadLineLimited(reader, requestTimeout.Token)))
                    {
                    }
                }
                catch (Exception e) when (e is IOException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
                {
                    continue;
                }
            }

            string? code = null;
            if (requestLine is ["GET", var target, ..] && target.IndexOf('?') is >= 0 and var queryStart)
                code = HttpUtility.ParseQueryString(target[queryStart..])["code"];

            if (code != null && !IsPlausibleLoginCode(code))
                code = null;

            var message = code != null ? LocalizationManager.Instance.GetString("login-browser-done") : "Not found";
            var body = Encoding.UTF8.GetBytes(
                $"<!DOCTYPE html><meta charset=\"utf-8\"><title>Space Station 14</title><p>{WebUtility.HtmlEncode(message)}</p>");
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {(code != null ? "200 OK" : "404 Not Found")}\r\n" +
                "Content-Type: text/html; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Connection: close\r\n\r\n");

            await stream.WriteAsync(header, cancel);
            await stream.WriteAsync(body, cancel);

            // Browsers also ask for things like favicons, keep waiting if this was not the redirect.
            if (code != null)
                return code;
        }
    }

    private static bool IsPlausibleLoginCode(string code)
    {
        return code.Length is >= 32 and <= 128
               && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    /// <summary>
    /// Read a line, giving up on senders that never end it.
    /// </summary>
    /// <exception cref="IOException">Thrown if the line is too long.</exception>
    private static async Task<string?> ReadLineLimited(StreamReader reader, CancellationToken cancel)
    {
        var line = new StringBuilder();
        var buffer = new char[1];
        while (await reader.ReadAsync(buffer, cancel) > 0)
        {
            if (buffer[0] == '\n')
                return line.ToString().TrimEnd('\r');

            if (line.Length >= MaxRequestLineLength)
                throw new IOException("Request line too long");

            line.Append(buffer[0]);
        }

        return line.Length > 0 ? line.ToString() : null;
    }

    private static async Task<AltLoginSession> ReadSession(Uri server, HttpResponseMessage resp, CancellationToken cancel)
    {
        if (!resp.IsSuccessStatusCode)
        {
            Log.Error("Alt auth server {Server} denied login: {StatusCode} {Content}",
                server, resp.StatusCode, await resp.Content.ReadAsStringAsync(cancel));
            throw new AltAuthException($"{server.Host} denied the login ({(int)resp.StatusCode})");
        }

        return await resp.Content.ReadFromJsonAsync<AltLoginSession>(cancel)
               ?? throw new AltAuthException($"{server.Host} sent an empty response");
    }

    private static async Task<T> Guard<T>(Uri server, Func<Task<T>> request)
    {
        try
        {
            return await request();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            Log.Error(e, "Error talking to alt auth server {Server}", server);
            throw new AltAuthException($"Unable to reach {server.Host}");
        }
    }

    private sealed record InfoResponse(Dictionary<string, JsonElement>? Providers);

    private sealed record SteamLoginRequest(string Ticket);

    private sealed record BrowserLoginFinishRequest(string Code, string Verifier);
}

public sealed record AltLoginSession(string Token, Guid UserId, string Username);

public sealed class AltAuthException(string message) : Exception(message);
