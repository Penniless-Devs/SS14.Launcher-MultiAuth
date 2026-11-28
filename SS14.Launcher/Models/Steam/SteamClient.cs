using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace SS14.Launcher.Models.Steam;

/// <summary>
/// Minimal binding to the Steamworks flat API, just enough to identify the user and get web API tickets.
/// </summary>
/// <remarks>
/// The native Steam API library (<c>libsteam_api.so</c>, <c>steam_api64.dll</c>, <c>libsteam_api.dylib</c>)
/// has to sit next to the launcher. Steamworks SDK 1.57 or newer is needed for web API tickets.
/// </remarks>
public sealed unsafe class SteamClient
{
    // GetTicketForWebApiResponse_t
    private const int CallbackTicketForWebApiResponse = 168;
    private const int TicketResponseDataOffset = 12;
    private const int ResultOk = 1;

    // Interface versions change between SDK releases, the flat API accessors are named after them.
    // 23 is the first ISteamUser with GetAuthTicketForWebApi.
    private const int MinUserVersion = 23;
    private const int MinFriendsVersion = 15;
    private const int MaxInterfaceVersion = 40;

    private static readonly TimeSpan TicketTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    private static readonly object InitLock = new();
    private static SteamClient? _instance;

    private readonly object _callLock = new();

    private readonly int _pipe;
    private readonly IntPtr _user;
    private readonly IntPtr _friends;

    private readonly delegate* unmanaged[Cdecl]<int, void> _runFrame;
    private readonly delegate* unmanaged[Cdecl]<int, CallbackMsg*, byte> _getNextCallback;
    private readonly delegate* unmanaged[Cdecl]<int, void> _freeLastCallback;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, ulong> _getSteamId;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, byte*, uint> _getAuthTicketForWebApi;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, uint, void> _cancelAuthTicket;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _getPersonaName;

    public ulong SteamId { get; }

    public string PersonaName
    {
        get
        {
            if (_friends == IntPtr.Zero)
                return SteamId.ToString();

            lock (_callLock)
            {
                return Marshal.PtrToStringUTF8(_getPersonaName(_friends)) ?? SteamId.ToString();
            }
        }
    }

    /// <summary>
    /// Connect to the running Steam client. Can be called again after a failure, e.g. once the user started Steam.
    /// </summary>
    /// <exception cref="SteamException">Thrown if Steam is not available.</exception>
    public static SteamClient Connect()
    {
        lock (InitLock)
        {
            return _instance ??= new SteamClient();
        }
    }

    private SteamClient()
    {
        var lib = LoadLibrary();

        if (NativeLibrary.TryGetExport(lib, "SteamAPI_InitFlat", out var initFlat))
        {
            var errorBuf = stackalloc byte[1024];
            var result = ((delegate* unmanaged[Cdecl]<byte*, int>)initFlat)(errorBuf);
            if (result != 0)
                throw new SteamException($"Unable to connect to Steam: {Marshal.PtrToStringUTF8((IntPtr)errorBuf)}");
        }
        else
        {
            var init = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(lib, "SteamAPI_Init");
            if (init() == 0)
                throw new SteamException("Unable to connect to Steam. Is Steam running?");
        }

        // We poll for callbacks ourselves rather than having Steam call into registered callback objects.
        ((delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(lib, "SteamAPI_ManualDispatch_Init"))();
        _pipe = ((delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(lib, "SteamAPI_GetHSteamPipe"))();

        _runFrame = (delegate* unmanaged[Cdecl]<int, void>)
            NativeLibrary.GetExport(lib, "SteamAPI_ManualDispatch_RunFrame");
        _getNextCallback = (delegate* unmanaged[Cdecl]<int, CallbackMsg*, byte>)
            NativeLibrary.GetExport(lib, "SteamAPI_ManualDispatch_GetNextCallback");
        _freeLastCallback = (delegate* unmanaged[Cdecl]<int, void>)
            NativeLibrary.GetExport(lib, "SteamAPI_ManualDispatch_FreeLastCallback");

        _user = GetInterface(lib, "SteamAPI_SteamUser_v", MinUserVersion);
        if (_user == IntPtr.Zero
            || !NativeLibrary.TryGetExport(lib, "SteamAPI_ISteamUser_GetAuthTicketForWebApi", out var getTicket))
        {
            throw new SteamException("The Steam API library next to the launcher is too old (need SDK 1.57+).");
        }

        _getAuthTicketForWebApi = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint>)getTicket;
        _getSteamId = (delegate* unmanaged[Cdecl]<IntPtr, ulong>)
            NativeLibrary.GetExport(lib, "SteamAPI_ISteamUser_GetSteamID");
        _cancelAuthTicket = (delegate* unmanaged[Cdecl]<IntPtr, uint, void>)
            NativeLibrary.GetExport(lib, "SteamAPI_ISteamUser_CancelAuthTicket");

        _friends = GetInterface(lib, "SteamAPI_SteamFriends_v", MinFriendsVersion);
        if (_friends != IntPtr.Zero)
        {
            _getPersonaName = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)
                NativeLibrary.GetExport(lib, "SteamAPI_ISteamFriends_GetPersonaName");
        }

        SteamId = _getSteamId(_user);
        Log.Information("Connected to Steam as {SteamId}", SteamId);
    }

    /// <summary>
    /// Request a ticket that a web service can verify with Steam to prove who we are.
    /// </summary>
    /// <param name="identity">Identifies the service the ticket is for. The service has to pass the same value.</param>
    /// <exception cref="SteamException">Thrown if Steam did not give us a ticket.</exception>
    public Task<SteamWebTicket> GetWebApiTicketAsync(string identity, CancellationToken cancel)
    {
        return Task.Run(() => GetWebApiTicket(identity, cancel), cancel);
    }

    private SteamWebTicket GetWebApiTicket(string identity, CancellationToken cancel)
    {
        lock (_callLock)
        {
            uint handle;
            var identityPtr = Marshal.StringToCoTaskMemUTF8(identity);
            try
            {
                handle = _getAuthTicketForWebApi(_user, (byte*)identityPtr);
            }
            finally
            {
                Marshal.FreeCoTaskMem(identityPtr);
            }

            if (handle == 0)
                throw new SteamException("Steam refused to create a login ticket.");

            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TicketTimeout)
            {
                cancel.ThrowIfCancellationRequested();

                if (PollTicketResponse(handle) is { } ticket)
                    return ticket;

                Thread.Sleep(PollInterval);
            }

            _cancelAuthTicket(_user, handle);
            throw new SteamException("Timed out waiting for a login ticket from Steam.");
        }
    }

    private SteamWebTicket? PollTicketResponse(uint handle)
    {
        SteamWebTicket? ticket = null;

        _runFrame(_pipe);

        CallbackMsg msg;
        while (_getNextCallback(_pipe, &msg) != 0)
        {
            try
            {
                if (msg.Callback != CallbackTicketForWebApiResponse || msg.ParamSize < TicketResponseDataOffset)
                    continue;

                var data = new ReadOnlySpan<byte>(msg.Param, msg.ParamSize);
                if (BitConverter.ToUInt32(data) != handle)
                    continue;

                var result = BitConverter.ToInt32(data[4..]);
                var length = BitConverter.ToInt32(data[8..]);
                if (result != ResultOk || length <= 0 || length > data.Length - TicketResponseDataOffset)
                    throw new SteamException($"Steam failed to create a login ticket (result {result}).");

                ticket = new SteamWebTicket(this, handle,
                    Convert.ToHexString(data.Slice(TicketResponseDataOffset, length)));
            }
            finally
            {
                _freeLastCallback(_pipe);
            }
        }

        return ticket;
    }

    internal void CancelTicket(uint handle)
    {
        lock (_callLock)
        {
            _cancelAuthTicket(_user, handle);
        }
    }

    private static IntPtr GetInterface(IntPtr lib, string accessorPrefix, int minVersion)
    {
        for (var version = MaxInterfaceVersion; version >= minVersion; version--)
        {
            if (NativeLibrary.TryGetExport(lib, $"{accessorPrefix}{version:D3}", out var accessor))
                return ((delegate* unmanaged[Cdecl]<IntPtr>)accessor)();
        }

        return IntPtr.Zero;
    }

    private static IntPtr LoadLibrary()
    {
        var name = OperatingSystem.IsWindows()
            ? (Environment.Is64BitProcess ? "steam_api64.dll" : "steam_api.dll")
            : OperatingSystem.IsMacOS()
                ? "libsteam_api.dylib"
                : "libsteam_api.so";

        if (NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, name), out var lib))
            return lib;

        throw new SteamException($"Steam support is not installed ({name} is missing).");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CallbackMsg
    {
        public int SteamUser;
        public int Callback;
        public byte* Param;
        public int ParamSize;
    }
}

/// <summary>
/// A ticket from <see cref="SteamClient.GetWebApiTicketAsync"/>. Dispose once the service has verified it.
/// </summary>
public sealed class SteamWebTicket(SteamClient client, uint handle, string hex) : IDisposable
{
    public string Hex { get; } = hex;

    public void Dispose()
    {
        client.CancelTicket(handle);
    }
}

public sealed class SteamException(string message) : Exception(message);
