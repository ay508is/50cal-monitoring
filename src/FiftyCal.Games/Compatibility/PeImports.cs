namespace FiftyCal.Games.Compatibility;

/// <summary>Architecture and imported DLLs of a Windows executable (PE import table only, no loading).</summary>
public sealed record PeInfo(bool Is64Bit, IReadOnlyList<string> Imports);

public static class PeImports
{
    /// <summary>Reads the PE headers and the import directory. Null for anything that is not a readable PE file.</summary>
    public static PeInfo? Read(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var len = Math.Min(f.Length, 64L * 1024 * 1024);
            var buf = new byte[len];
            f.ReadExactly(buf);
            return Parse(buf);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    public static PeInfo? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 0x40 || b[0] != 'M' || b[1] != 'Z') return null;
        var pe = I32(b, 0x3C);
        if (pe <= 0 || pe + 24 > b.Length || b[pe] != 'P' || b[pe + 1] != 'E' || b[pe + 2] != 0 || b[pe + 3] != 0) return null;
        var sections = U16(b, pe + 6);
        var optSize = U16(b, pe + 20);
        var opt = pe + 24;
        if (opt + 2 > b.Length) return null;
        var magic = U16(b, opt);
        var is64 = magic == 0x20B;
        if (!is64 && magic != 0x10B) return null;
        var dirs = opt + (is64 ? 112 : 96);
        if (dirs + 16 > b.Length) return new PeInfo(is64, []);
        var importRva = I32(b, dirs + 8);
        var sectionTable = opt + optSize;
        if (importRva <= 0) return new PeInfo(is64, []);

        static int Offset(ReadOnlySpan<byte> b, int sections, int sectionTable, int rva)
        {
            for (var i = 0; i < sections; i++)
            {
                var s = sectionTable + i * 40;
                if (s + 40 > b.Length) return -1;
                int vsize = I32(b, s + 8), va = I32(b, s + 12), raw = I32(b, s + 16), rawPtr = I32(b, s + 20);
                var size = Math.Max(vsize, raw);
                if (rva >= va && rva < va + size) return rva - va + rawPtr;
            }
            return -1;
        }

        var imports = new List<string>();
        var desc = Offset(b, sections, sectionTable, importRva);
        for (var n = 0; desc >= 0 && desc + 20 <= b.Length && n < 512; n++, desc += 20)
        {
            var nameRva = I32(b, desc + 12);
            if (nameRva == 0 && I32(b, desc) == 0) break;
            var off = Offset(b, sections, sectionTable, nameRva);
            if (off < 0 || off >= b.Length) continue;
            var end = off;
            while (end < b.Length && end - off < 260 && b[end] != 0) end++;
            imports.Add(System.Text.Encoding.ASCII.GetString(b[off..end]));
        }
        return new PeInfo(is64, imports);
    }

    private static int I32(ReadOnlySpan<byte> b, int o) => o + 4 <= b.Length && o >= 0 ? BitConverter.ToInt32(b[o..(o + 4)]) : 0;
    private static int U16(ReadOnlySpan<byte> b, int o) => o + 2 <= b.Length && o >= 0 ? BitConverter.ToUInt16(b[o..(o + 2)]) : 0;
}
