using System.Runtime.InteropServices;
using System.Text.Json;

namespace FiftyCal.Core.Inventory;

/// <summary>
/// Current mode of every display (resolution, refresh rate). Only works in the user's desktop session: the monitoring
/// service (session 0) sees no displays. So the overlay and Bullet Monitor write %LocalAppData%\FiftyCal\displays.json,
/// and the service reads the newest such file from the user profiles. Never throws.
/// </summary>
public static class DisplayProbe
{
    public const string FileName = "displays.json";

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", FileName);

    public sealed record DisplayFile(DateTimeOffset Time, List<DisplayMode> Displays);

    public static List<DisplayMode> Read()
    {
        var list = new List<DisplayMode>();
        if (!OperatingSystem.IsWindows()) return list;
        try
        {
            for (uint i = 0; i < 16; i++)
            {
                var adapter = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevicesW(null, i, ref adapter, 0)) break;
                if ((adapter.StateFlags & AttachedToDesktop) == 0) continue;
                var mode = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
                if (!EnumDisplaySettingsW(adapter.DeviceName, EnumCurrentSettings, ref mode)) continue;
                var monitor = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                var monitorName = EnumDisplayDevicesW(adapter.DeviceName, 0, ref monitor, 0) ? monitor.DeviceString : null;
                var id = adapter.DeviceName.Replace(@"\\.\", "", StringComparison.Ordinal);
                list.Add(new DisplayMode(string.IsNullOrWhiteSpace(monitorName) ? id : $"{monitorName} ({id})",
                    mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency, (adapter.StateFlags & PrimaryDevice) != 0));
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return list;
    }

    /// <summary>Writes the current displays to the user's file if they changed. For the overlay / Bullet Monitor.</summary>
    public static void WriteIfChanged(string? path = null)
    {
        path ??= DefaultFilePath;
        try
        {
            var now = Read();
            if (now.Count == 0) return;
            var old = Load(path);
            if (old is not null && old.Displays.SequenceEqual(now) && DateTimeOffset.UtcNow - old.Time < TimeSpan.FromHours(12)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new DisplayFile(DateTimeOffset.UtcNow, now), SystemInventory.Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static DisplayFile? Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<DisplayFile>(File.ReadAllText(path), SystemInventory.Json) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Newest displays.json in C:\Users\*\AppData\Local\FiftyCal (for the service), or the given files.</summary>
    public static List<DisplayMode> LoadNewest(IEnumerable<string>? files = null)
    {
        files ??= UserFiles();
        return files.Select(Load).Where(f => f is not null).OrderByDescending(f => f!.Time).FirstOrDefault()?.Displays ?? [];
    }

    private static IEnumerable<string> UserFiles()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        var users = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
        string[] profiles;
        try { profiles = Directory.GetDirectories(users); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var p in profiles) yield return Path.Combine(p, "AppData", "Local", "FiftyCal", FileName);
    }

    private const int EnumCurrentSettings = -1;
    private const int AttachedToDesktop = 0x1;
    private const int PrimaryDevice = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice info, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string device, int mode, ref DevMode devMode);
}
