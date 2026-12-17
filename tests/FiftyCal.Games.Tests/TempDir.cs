namespace FiftyCal.Games.Tests;

/// <summary>A temp folder deleted after the test; Make() creates files with content.</summary>
public sealed class TempDir : IDisposable
{
    public string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fiftycal-games-" + Guid.NewGuid().ToString("N")[..8]);

    public TempDir() => Directory.CreateDirectory(Root);

    public string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    public string Make(string relative, string content = "", int size = 0)
    {
        var full = System.IO.Path.Combine(Root, relative.Replace('\\', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        if (size > 0) File.WriteAllBytes(full, new byte[size]);
        else File.WriteAllText(full, content);
        return full;
    }

    public string Dir(string relative)
    {
        var full = System.IO.Path.Combine(Root, relative.Replace('\\', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}
