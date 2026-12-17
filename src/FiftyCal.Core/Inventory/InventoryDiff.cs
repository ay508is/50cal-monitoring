namespace FiftyCal.Core.Inventory;

/// <summary>One thing that differs between two inventories. Kind is stable (see <see cref="InventoryKinds"/>).</summary>
public sealed record InventoryChange(string Kind, string Item, string? Before, string? After)
{
    public string Text => $"{Item}: {Before ?? "none"} → {After ?? "none"}";
}

public static class InventoryKinds
{
    public const string Windows = "windows";
    public const string GpuDriver = "gpu-driver";
    public const string Bios = "bios";
    public const string PowerPlan = "power-plan";
    public const string Display = "display";
    public const string Ram = "ram";
    public const string Cpu = "cpu";
    public const string Gpu = "gpu";
    public const string Game = "game-version";
}

public static class InventoryDiff
{
    /// <summary>Changes from <paramref name="before"/> to <paramref name="after"/>; values unknown on either side are not changes.</summary>
    public static List<InventoryChange> Compare(SystemInventory? before, SystemInventory? after)
    {
        var list = new List<InventoryChange>();
        if (before is null || after is null) return list;
        void Text(string kind, string item, string? a, string? b)
        {
            if (a is null || b is null || string.Equals(a, b, StringComparison.Ordinal)) return;
            list.Add(new InventoryChange(kind, item, a, b));
        }

        Text(InventoryKinds.Windows, "Windows", Win(before), Win(after));
        foreach (var g in after.Gpus)
        {
            var old = before.Gpus.FirstOrDefault(x => x.Name == g.Name);
            if (old is null)
            {
                if (before.Gpus.Count > 0) list.Add(new InventoryChange(InventoryKinds.Gpu, "GPU", null, g.Name));
                continue;
            }
            Text(InventoryKinds.GpuDriver, $"GPU driver ({g.Name})", DriverText(old), DriverText(g));
        }
        foreach (var g in before.Gpus.Where(o => after.Gpus.Count > 0 && after.Gpus.All(x => x.Name != o.Name)))
            list.Add(new InventoryChange(InventoryKinds.Gpu, "GPU", g.Name, null));
        Text(InventoryKinds.Bios, "BIOS", before.Bios, after.Bios);
        Text(InventoryKinds.PowerPlan, "Power plan", before.PowerPlan, after.PowerPlan);
        Text(InventoryKinds.Cpu, "CPU", before.Cpu, after.Cpu);
        if (before.RamGb is { } r0 && after.RamGb is { } r1 && Math.Abs(r0 - r1) >= 1)
            list.Add(new InventoryChange(InventoryKinds.Ram, "RAM", $"{r0:0} GB", $"{r1:0} GB"));
        foreach (var d in after.Displays)
        {
            var old = before.Displays.FirstOrDefault(x => x.Name == d.Name);
            if (old is not null) Text(InventoryKinds.Display, $"Display {d.Name}", old.Text, d.Text);
        }
        return list;
    }

    public static List<InventoryChange> Compare(GameVersion? before, GameVersion? after)
    {
        var list = new List<InventoryChange>();
        if (before is null || after is null) return list;
        var changed = Differs(before.FileVersion, after.FileVersion) || Differs(before.BuildId, after.BuildId)
            || before.ExeModified is { } a && after.ExeModified is { } b && Math.Abs((a - b).TotalMinutes) > 1;
        if (changed) list.Add(new InventoryChange(InventoryKinds.Game, "Game", before.Text, after.Text));
        return list;
    }

    private static bool Differs(string? a, string? b) => a is not null && b is not null && !string.Equals(a, b, StringComparison.Ordinal);

    private static string? Win(SystemInventory i) =>
        i.WindowsBuild is null ? i.Windows : $"{i.Windows} build {i.WindowsBuild}".Trim();

    private static string DriverText(GpuDriver g) => g.Date is null ? g.Display : $"{g.Display} ({g.Date})";
}
