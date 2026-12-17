using System.Runtime.Versioning;
using Microsoft.Win32;

namespace FiftyCal.Games.Library;

/// <summary>
/// Read-only view of the Windows registry. Paths start with a hive: "HKLM\SOFTWARE\...", "HKCU\...", "HKU\S-1-5-21-...\...".
/// HKLM paths are read in the 64-bit view; the 32-bit "WOW6432Node" keys are addressed explicitly.
/// Tests use <see cref="MemoryRegistry"/>.
/// </summary>
public interface IRegistryReader
{
    IReadOnlyList<string> SubKeys(string path);
    /// <summary>Value as text (DWORD as decimal), null if missing.</summary>
    string? Value(string path, string name);
    /// <summary>Value names of the key.</summary>
    IReadOnlyList<string> ValueNames(string path);
    /// <summary>Raw value (int, long, string, byte[]...), null if missing.</summary>
    object? RawValue(string path, string name);
}

public static class Registries
{
    /// <summary>The real registry on Windows, an empty one elsewhere.</summary>
    public static IRegistryReader System => OperatingSystem.IsWindows() ? new WindowsRegistry() : new MemoryRegistry();
}

[SupportedOSPlatform("windows")]
public sealed class WindowsRegistry : IRegistryReader
{
    public IReadOnlyList<string> SubKeys(string path) => With(path, k => (IReadOnlyList<string>)k.GetSubKeyNames()) ?? [];

    public IReadOnlyList<string> ValueNames(string path) => With(path, k => (IReadOnlyList<string>)k.GetValueNames()) ?? [];

    public object? RawValue(string path, string name) => With<object>(path, k => k.GetValue(name));

    public string? Value(string path, string name) => RawValue(path, name) switch
    {
        null => null,
        string s => s,
        string[] a => string.Join(';', a),
        byte[] b => Convert.ToHexString(b),
        var o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static T? With<T>(string path, Func<RegistryKey, T?> read) where T : class
    {
        var slash = path.IndexOf('\\');
        var hive = slash < 0 ? path : path[..slash];
        var rest = slash < 0 ? "" : path[(slash + 1)..];
        var root = hive.ToUpperInvariant() switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            _ => (RegistryHive?)null,
        };
        if (root is null) return null;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(root.Value, RegistryView.Registry64);
            using var key = rest.Length == 0 ? baseKey : baseKey.OpenSubKey(rest);
            return key is null ? null : read(key);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>In-memory registry for tests and non-Windows runs. Keys are case-insensitive like the real one.</summary>
public sealed class MemoryRegistry : IRegistryReader
{
    private readonly Dictionary<string, Dictionary<string, object>> _keys = new(StringComparer.OrdinalIgnoreCase);

    public MemoryRegistry Set(string path, string name, object value)
    {
        Ensure(path)[name] = value;
        return this;
    }

    private Dictionary<string, object> Ensure(string path)
    {
        path = path.TrimEnd('\\');
        if (!_keys.TryGetValue(path, out var values))
            _keys[path] = values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var slash = path.LastIndexOf('\\');
        if (slash > 0) Ensure(path[..slash]);
        return values;
    }

    public IReadOnlyList<string> SubKeys(string path)
    {
        var prefix = path.TrimEnd('\\') + "\\";
        return _keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.IndexOf('\\', prefix.Length) < 0)
            .Select(k => k[prefix.Length..]).ToList();
    }

    public IReadOnlyList<string> ValueNames(string path) => _keys.TryGetValue(path.TrimEnd('\\'), out var v) ? v.Keys.ToList() : [];

    public object? RawValue(string path, string name) =>
        _keys.TryGetValue(path.TrimEnd('\\'), out var v) && v.TryGetValue(name, out var o) ? o : null;

    public string? Value(string path, string name) => RawValue(path, name) switch
    {
        null => null,
        string s => s,
        byte[] b => Convert.ToHexString(b),
        var o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture),
    };
}
