using System.Diagnostics;

namespace FiftyCal.Dashboard.Services;

/// <summary>Открыть файл/папку/программу средствами Windows (Проводник, программа по умолчанию для .md).</summary>
public static class Shell
{
    public static bool Open(string path, string? arguments = null)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            var psi = new ProcessStartInfo(path) { UseShellExecute = true };
            if (arguments is not null) psi.Arguments = arguments;
            Process.Start(psi);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Открыть Проводник с выделенным файлом.</summary>
    public static bool Reveal(string path)
    {
        if (OperatingSystem.IsWindows() && File.Exists(path))
            return Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"");
        return Open(Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);
    }

    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal");

    /// <summary>Оверлей ставится рядом: {app}\Overlay\FiftyCal.Overlay.exe, окно в {app}\Dashboard.</summary>
    public static string OverlayExe =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Overlay", "FiftyCal.Overlay.exe"));
}
