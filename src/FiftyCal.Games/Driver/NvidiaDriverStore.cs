using System.Runtime.InteropServices;

namespace FiftyCal.Games.Driver;

/// <summary>
/// NVIDIA driver profiles through NVAPI DRS (nvapi64.dll ships with every GeForce driver). The same API NVIDIA App and
/// Profile Inspector use. Structures are passed as raw buffers with offsets from NVIDIA's nvapi.h (MIT):
/// NVDRS_SETTING_V1 = 12328 bytes (version 0x13028), NVDRS_PROFILE_V1 = 4116 (0x11014), NVDRS_APPLICATION_V4 = 20492 (0x4500C).
/// Reading works for any user; <see cref="Save"/> needs administrator rights (NVAPI_INVALID_USER_PRIVILEGE otherwise),
/// so writes go through the service. Not thread-safe: one instance per request.
/// </summary>
public sealed unsafe class NvidiaDriverStore : IDriverProfileStore
{
    // nvapi_interface.h
    private const uint IdInitialize = 0x0150E828;
    private const uint IdGetErrorMessage = 0x6C2D048C;
    private const uint IdCreateSession = 0x0694D52E;
    private const uint IdDestroySession = 0xDAD9CFF8;
    private const uint IdLoadSettings = 0x375DBD6B;
    private const uint IdSaveSettings = 0xFCBC7E14;
    private const uint IdCreateProfile = 0xCC176068;
    private const uint IdDeleteProfile = 0x17093206;
    private const uint IdGetProfileInfo = 0x61CD6FD6;
    private const uint IdFindProfileByName = 0x7E4A9A0B;
    private const uint IdCreateApplication = 0x4347A9DE;
    private const uint IdFindApplicationByName = 0xEEE566B2;
    private const uint IdSetSetting = 0x577DD202;
    private const uint IdGetSetting = 0x73BF8338;
    private const uint IdDeleteProfileSetting = 0xE4A26362;
    private const uint IdGetBaseProfile = 0xDA8466A0;
    private const uint IdRestoreProfileDefaultSetting = 0x53F0381E;

    // nvapi_lite_common.h
    public const int Ok = 0;
    public const int LibraryNotFound = -2;
    public const int NoNvidiaDevice = -6;
    public const int InvalidUserPrivilege = -137;
    public const int SettingNotFound = -160;
    public const int ProfileNotFound = -163;
    public const int ExecutableNotFound = -166;
    public const int ExecutablePathIsAmbiguous = -182;

    private const int StringChars = 2048;
    private const int SettingSize = 12328, SettingVersion = SettingSize | (1 << 16);
    private const int ProfileSize = 4116, ProfileVersion = ProfileSize | (1 << 16);
    private const int AppSize = 20492, AppVersion = AppSize | (4 << 16);
    // NVDRS_SETTING_V1 offsets
    private const int SetId = 4100, SetType = 4104, SetLocation = 4108, SetIsCurrentPredefined = 4112, SetCurrentValue = 8224;
    // NVDRS_PROFILE_V1 offsets
    private const int ProfName = 4, ProfIsPredefined = 4104;
    // NVDRS_APPLICATION_V4 offsets
    private const int AppName = 8;

    private static readonly object InitLock = new();
    private static nint _library;
    private static delegate* unmanaged[Cdecl]<uint, nint> _query;
    private static int _initStatus = int.MinValue;

    private nint _session;

    private NvidiaDriverStore(nint session) => _session = session;

    /// <summary>Opens a DRS session with the current settings loaded. Throws <see cref="DriverException"/> without an NVIDIA driver.</summary>
    public static NvidiaDriverStore Open()
    {
        EnsureInitialized();
        nint session;
        Check(((delegate* unmanaged[Cdecl]<nint*, int>)Fn(IdCreateSession))(&session), "DRS_CreateSession");
        var store = new NvidiaDriverStore(session);
        try { Check(((delegate* unmanaged[Cdecl]<nint, int>)Fn(IdLoadSettings))(session), "DRS_LoadSettings"); }
        catch { store.Dispose(); throw; }
        return store;
    }

    /// <summary>True if nvapi64.dll is there and initialises (NVIDIA driver installed and a GeForce present).</summary>
    public static bool IsAvailable(out string? reason)
    {
        try { EnsureInitialized(); reason = null; return true; }
        catch (DriverException e) { reason = e.Message; return false; }
    }

    private static void EnsureInitialized()
    {
        if (!OperatingSystem.IsWindows()) throw new DriverException("NVIDIA driver profiles exist only on Windows", LibraryNotFound);
        lock (InitLock)
        {
            if (_initStatus == Ok) return;
            if (_library == 0 && !NativeLibrary.TryLoad("nvapi64.dll", out _library))
                throw new DriverException("nvapi64.dll not found: no NVIDIA driver", LibraryNotFound);
            if (_query == null)
            {
                if (!NativeLibrary.TryGetExport(_library, "nvapi_QueryInterface", out var q))
                    throw new DriverException("nvapi_QueryInterface not exported by nvapi64.dll", LibraryNotFound);
                _query = (delegate* unmanaged[Cdecl]<uint, nint>)q;
            }
            var init = _query(IdInitialize);
            if (init == 0) throw new DriverException("NvAPI_Initialize not available", LibraryNotFound);
            _initStatus = ((delegate* unmanaged[Cdecl]<int>)init)();
            if (_initStatus != Ok) throw new DriverException("NvAPI_Initialize failed: " + Describe(_initStatus), _initStatus);
        }
    }

    private static nint Fn(uint id)
    {
        var p = _query(id);
        if (p == 0) throw new DriverException($"NVAPI function 0x{id:X8} is not available in this driver");
        return p;
    }

    private static void Check(int status, string what)
    {
        if (status != Ok) throw new DriverException($"{what}: {Describe(status)}", status);
    }

    public static string Describe(int status)
    {
        var name = status switch
        {
            InvalidUserPrivilege => "administrator rights required",
            SettingNotFound => "setting not found",
            ProfileNotFound => "profile not found",
            ExecutableNotFound => "exe not in any profile",
            NoNvidiaDevice => "no NVIDIA GPU",
            _ => null,
        };
        if (name is not null) return $"{name} ({status})";
        try
        {
            if (_query != null && _query(IdGetErrorMessage) is var p && p != 0)
            {
                var buf = stackalloc byte[64];
                if (((delegate* unmanaged[Cdecl]<int, byte*, int>)p)(status, buf) == Ok)
                    return $"{Marshal.PtrToStringAnsi((nint)buf)} ({status})";
            }
        }
        catch (Exception e) when (e is AccessViolationException or SEHException) { }
        return $"NVAPI error {status}";
    }

    // ---------------- profiles and applications ----------------

    public DriverProfileRef? FindProfile(string exePath)
    {
        var r = FindApp(exePath);
        if (r is null && Path.GetFileName(exePath) is { } file && file != exePath) r = FindApp(file);
        return r;
    }

    private DriverProfileRef? FindApp(string appName)
    {
        var name = Wide(appName);
        var app = Buffer(AppSize, AppVersion);
        try
        {
            nint profile;
            int status;
            fixed (ushort* n = name) status = ((delegate* unmanaged[Cdecl]<nint, ushort*, nint*, byte*, int>)Fn(IdFindApplicationByName))(_session, n, &profile, (byte*)app);
            if (status is ExecutableNotFound or ProfileNotFound or ExecutablePathIsAmbiguous) return null;
            Check(status, "DRS_FindApplicationByName");
            return Info(profile);
        }
        finally { Marshal.FreeHGlobal((nint)app); }
    }

    public DriverProfileRef? FindProfileByName(string name)
    {
        var w = Wide(name);
        nint profile;
        int status;
        fixed (ushort* n = w) status = ((delegate* unmanaged[Cdecl]<nint, ushort*, nint*, int>)Fn(IdFindProfileByName))(_session, n, &profile);
        if (status == ProfileNotFound) return null;
        Check(status, "DRS_FindProfileByName");
        return Info(profile);
    }

    private DriverProfileRef Info(nint profile)
    {
        var buf = Buffer(ProfileSize, ProfileVersion);
        try
        {
            Check(((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)Fn(IdGetProfileInfo))(_session, profile, (byte*)buf), "DRS_GetProfileInfo");
            return new DriverProfileRef(ReadWide(buf + ProfName), *(uint*)(buf + ProfIsPredefined) != 0, profile);
        }
        finally { Marshal.FreeHGlobal((nint)buf); }
    }

    public DriverProfileRef CreateProfile(string name, string exeFileName)
    {
        var buf = Buffer(ProfileSize, ProfileVersion);
        nint profile;
        try
        {
            WriteWide(buf + ProfName, name);
            Check(((delegate* unmanaged[Cdecl]<nint, byte*, nint*, int>)Fn(IdCreateProfile))(_session, (byte*)buf, &profile), "DRS_CreateProfile");
        }
        finally { Marshal.FreeHGlobal((nint)buf); }
        var p = new DriverProfileRef(name, false, profile);
        AddApplication(p, exeFileName);
        return p;
    }

    public void AddApplication(DriverProfileRef profile, string exeFileName)
    {
        var app = Buffer(AppSize, AppVersion);
        try
        {
            WriteWide(app + AppName, exeFileName.ToLowerInvariant());
            Check(((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)Fn(IdCreateApplication))(_session, profile.Handle, (byte*)app), "DRS_CreateApplication");
        }
        finally { Marshal.FreeHGlobal((nint)app); }
    }

    public void DeleteProfile(DriverProfileRef profile) =>
        Check(((delegate* unmanaged[Cdecl]<nint, nint, int>)Fn(IdDeleteProfile))(_session, profile.Handle), "DRS_DeleteProfile");

    // ---------------- settings ----------------

    public DriverSettingValue? GetSetting(DriverProfileRef profile, uint id) => Get(profile.Handle, id);

    public DriverSettingValue? GetGlobalSetting(uint id)
    {
        nint baseProfile;
        Check(((delegate* unmanaged[Cdecl]<nint, nint*, int>)Fn(IdGetBaseProfile))(_session, &baseProfile), "DRS_GetBaseProfile");
        return Get(baseProfile, id) is { } v ? v with { Source = v.Source == SettingSource.Default ? SettingSource.Default : SettingSource.Global } : null;
    }

    private DriverSettingValue? Get(nint profile, uint id)
    {
        var buf = Buffer(SettingSize, SettingVersion);
        try
        {
            var status = ((delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, int>)Fn(IdGetSetting))(_session, profile, id, (byte*)buf);
            if (status == SettingNotFound) return null;
            Check(status, $"DRS_GetSetting 0x{id:X8}");
            if (*(uint*)(buf + SetType) != 0) return null; // not a DWORD setting
            var location = *(uint*)(buf + SetLocation);
            var source = location switch { 0 => SettingSource.Profile, 1 or 2 => SettingSource.Global, _ => SettingSource.Default };
            return new DriverSettingValue(*(uint*)(buf + SetCurrentValue), source, *(uint*)(buf + SetIsCurrentPredefined) != 0);
        }
        finally { Marshal.FreeHGlobal((nint)buf); }
    }

    public void SetSetting(DriverProfileRef profile, uint id, uint value)
    {
        var buf = Buffer(SettingSize, SettingVersion);
        try
        {
            *(uint*)(buf + SetId) = id;
            *(uint*)(buf + SetType) = 0; // NVDRS_DWORD_TYPE
            *(uint*)(buf + SetCurrentValue) = value;
            Check(((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)Fn(IdSetSetting))(_session, profile.Handle, (byte*)buf), $"DRS_SetSetting 0x{id:X8}");
        }
        finally { Marshal.FreeHGlobal((nint)buf); }
    }

    public void DeleteSetting(DriverProfileRef profile, uint id)
    {
        var status = ((delegate* unmanaged[Cdecl]<nint, nint, uint, int>)Fn(IdDeleteProfileSetting))(_session, profile.Handle, id);
        if (status != SettingNotFound) Check(status, $"DRS_DeleteProfileSetting 0x{id:X8}");
    }

    public void RestoreDefault(DriverProfileRef profile, uint id)
    {
        var status = ((delegate* unmanaged[Cdecl]<nint, nint, uint, int>)Fn(IdRestoreProfileDefaultSetting))(_session, profile.Handle, id);
        if (status != SettingNotFound) Check(status, $"DRS_RestoreProfileDefaultSetting 0x{id:X8}");
    }

    public void Save() => Check(((delegate* unmanaged[Cdecl]<nint, int>)Fn(IdSaveSettings))(_session), "DRS_SaveSettings");

    public void Dispose()
    {
        if (_session == 0) return;
        try { ((delegate* unmanaged[Cdecl]<nint, int>)Fn(IdDestroySession))(_session); }
        catch (DriverException) { }
        _session = 0;
    }

    // ---------------- buffers ----------------

    private static byte* Buffer(int size, int version)
    {
        var p = (byte*)Marshal.AllocHGlobal(size);
        new Span<byte>(p, size).Clear();
        *(uint*)p = (uint)version;
        return p;
    }

    private static void WriteWide(byte* dest, string s)
    {
        var chars = Math.Min(s.Length, StringChars - 1);
        fixed (char* c = s) System.Buffer.MemoryCopy(c, dest, StringChars * 2, chars * 2);
        ((ushort*)dest)[chars] = 0;
    }

    private static string ReadWide(byte* src) => new((char*)src, 0, IndexOfZero((ushort*)src));

    private static int IndexOfZero(ushort* s)
    {
        var i = 0;
        while (i < StringChars && s[i] != 0) i++;
        return i;
    }

    private static ushort[] Wide(string s)
    {
        var a = new ushort[StringChars];
        var n = Math.Min(s.Length, StringChars - 1);
        for (var i = 0; i < n; i++) a[i] = s[i];
        return a;
    }

    internal static int[] LayoutForTests => [SettingSize, SettingVersion, ProfileSize, ProfileVersion, AppSize, AppVersion, SetCurrentValue];
}
