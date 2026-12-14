namespace FiftyCal.BlackBox.Events;

/// <summary>Kind of driver, for choosing advice.</summary>
public enum DriverKind { Unknown, Windows, Gpu, Network, Audio, Storage, Chipset, AntiCheat, Antivirus, MonitoringTool, Peripheral, Virtualization }

public sealed record DriverDescription(string Text, DriverKind Kind);

/// <summary>
/// Human names for driver files that often show up in gaming-PC BSODs. Name match is by file name prefix, case-insensitive.
/// GUESS: hand-picked list; an unknown name is not suspicious by itself.
/// </summary>
public static class DriverCatalog
{
    private static readonly (string Prefix, string Text, DriverKind Kind)[] Known =
    {
        // GPU
        ("nvlddmkm", "NVIDIA graphics driver", DriverKind.Gpu),
        ("nvvad", "NVIDIA virtual audio", DriverKind.Audio),
        ("nvhda", "NVIDIA HDMI audio", DriverKind.Audio),
        ("amdkmdag", "AMD Radeon graphics driver", DriverKind.Gpu),
        ("atikmdag", "AMD Radeon graphics driver", DriverKind.Gpu),
        ("atikmpag", "AMD Radeon graphics driver", DriverKind.Gpu),
        ("amdkmpfd", "AMD graphics PCI filter driver", DriverKind.Gpu),
        ("igdkmd", "Intel graphics driver", DriverKind.Gpu),
        ("igdkmdn", "Intel graphics driver", DriverKind.Gpu),
        ("igdkmdnd", "Intel graphics driver", DriverKind.Gpu),
        ("igfxn", "Intel graphics driver", DriverKind.Gpu),
        // Network
        ("netwtw", "Intel Wi-Fi driver", DriverKind.Network),
        ("netwbw", "Intel Wi-Fi driver", DriverKind.Network),
        ("netwaw", "Intel Wi-Fi driver", DriverKind.Network),
        ("rt640x64", "Realtek Ethernet driver", DriverKind.Network),
        ("rt68cx21", "Realtek Ethernet driver", DriverKind.Network),
        ("rtux64w10", "Realtek USB Ethernet driver", DriverKind.Network),
        ("rtwlane", "Realtek Wi-Fi driver", DriverKind.Network),
        ("rtwlanu", "Realtek USB Wi-Fi driver", DriverKind.Network),
        ("mtkwl", "MediaTek Wi-Fi driver", DriverKind.Network),
        ("mtkwecx", "MediaTek Wi-Fi driver", DriverKind.Network),
        ("e1d", "Intel Ethernet driver", DriverKind.Network),
        ("e2f", "Intel Ethernet driver", DriverKind.Network),
        ("iwdbus", "Intel Wireless Bluetooth", DriverKind.Network),
        ("ibtusb", "Intel Bluetooth driver", DriverKind.Network),
        ("btfilter", "Qualcomm/Atheros Bluetooth", DriverKind.Network),
        ("qcamain", "Qualcomm Atheros Wi-Fi driver", DriverKind.Network),
        ("athw", "Qualcomm Atheros Wi-Fi driver", DriverKind.Network),
        ("bwcw", "Killer network driver", DriverKind.Network),
        ("kfecw", "Killer network driver", DriverKind.Network),
        // Audio
        ("rtkvhd64", "Realtek audio driver", DriverKind.Audio),
        ("rtkvhd", "Realtek audio driver", DriverKind.Audio),
        ("intcaudiobus", "Intel Smart Sound audio", DriverKind.Audio),
        ("intcoed", "Intel Smart Sound audio", DriverKind.Audio),
        ("amdacpbus", "AMD audio co-processor driver", DriverKind.Audio),
        ("nahimicvad", "Nahimic audio driver", DriverKind.Audio),
        ("a-volute", "Nahimic/A-Volute audio driver", DriverKind.Audio),
        // Storage / chipset
        ("iastor", "Intel Rapid Storage / VMD driver", DriverKind.Storage),
        ("amdsata", "AMD SATA driver", DriverKind.Storage),
        ("rcraid", "AMD RAID driver", DriverKind.Storage),
        ("amdpsp", "AMD Platform Security Processor driver", DriverKind.Chipset),
        ("amdppm", "AMD processor power management driver", DriverKind.Chipset),
        ("amdi2c", "AMD I2C driver (touchpad)", DriverKind.Chipset),
        ("amdgpio", "AMD GPIO driver", DriverKind.Chipset),
        ("amdpmf", "AMD Platform Management Framework", DriverKind.Chipset),
        ("amd3dvcache", "AMD 3D V-Cache driver", DriverKind.Chipset),
        ("intelppm", "Intel processor power management driver", DriverKind.Chipset),
        ("iacamera", "Intel camera driver", DriverKind.Peripheral),
        // Anti-cheat
        ("vgk", "Riot Vanguard anti-cheat", DriverKind.AntiCheat),
        ("easyanticheat", "Easy Anti-Cheat", DriverKind.AntiCheat),
        ("bedaisy", "BattlEye anti-cheat", DriverKind.AntiCheat),
        ("faceit", "FACEIT anti-cheat", DriverKind.AntiCheat),
        ("mhyprot", "miHoYo anti-cheat", DriverKind.AntiCheat),
        ("ace-base", "ACE anti-cheat (Tencent)", DriverKind.AntiCheat),
        ("ace-cs", "ACE anti-cheat (Tencent)", DriverKind.AntiCheat),
        ("xhunter", "XIGNCODE anti-cheat", DriverKind.AntiCheat),
        ("npptnt", "nProtect GameGuard", DriverKind.AntiCheat),
        ("eaanticheat", "EA anti-cheat", DriverKind.AntiCheat),
        // Antivirus
        ("klif", "Kaspersky antivirus", DriverKind.Antivirus),
        ("klhk", "Kaspersky antivirus", DriverKind.Antivirus),
        ("aswsp", "Avast/AVG antivirus", DriverKind.Antivirus),
        ("aswarpot", "Avast/AVG antivirus", DriverKind.Antivirus),
        ("aswsnx", "Avast/AVG antivirus", DriverKind.Antivirus),
        ("eamonm", "ESET antivirus", DriverKind.Antivirus),
        ("ehdrv", "ESET antivirus", DriverKind.Antivirus),
        ("mbamswissarmy", "Malwarebytes", DriverKind.Antivirus),
        ("bdselfpr", "Bitdefender", DriverKind.Antivirus),
        ("mfehidk", "McAfee", DriverKind.Antivirus),
        // Monitoring / tuning tools
        ("rtcore64", "MSI Afterburner / RivaTuner", DriverKind.MonitoringTool),
        ("winring0", "WinRing0 (hardware monitoring tools)", DriverKind.MonitoringTool),
        ("pawnio", "PawnIO (sensor driver used by 50cal / LibreHardwareMonitor)", DriverKind.MonitoringTool),
        ("asio", "ASUS system driver (Armoury Crate / AI Suite)", DriverKind.MonitoringTool),
        ("asupio", "ASUS system driver", DriverKind.MonitoringTool),
        ("glckio", "ASUS Aura lighting driver", DriverKind.MonitoringTool),
        ("cpuz", "CPU-Z driver", DriverKind.MonitoringTool),
        ("hwinfo", "HWiNFO driver", DriverKind.MonitoringTool),
        ("lghub", "Logitech G HUB", DriverKind.Peripheral),
        ("icue", "Corsair iCUE", DriverKind.Peripheral),
        ("corsairvbusdriver", "Corsair device driver", DriverKind.Peripheral),
        ("razer", "Razer device driver", DriverKind.Peripheral),
        ("mtsensor", "Lenovo Vantage sensor driver", DriverKind.MonitoringTool),
        ("lnvmsrio", "Lenovo system driver", DriverKind.MonitoringTool),
        // Virtualization
        ("vmx86", "VMware", DriverKind.Virtualization),
        ("vboxdrv", "VirtualBox", DriverKind.Virtualization),
        ("vboxsup", "VirtualBox", DriverKind.Virtualization),
    };

    /// <summary>
    /// Core Windows modules: an address inside them means "Windows code was running", not "Windows is broken".
    /// For BSOD blame they are skipped in favor of third-party drivers.
    /// </summary>
    private static readonly HashSet<string> WindowsComponents = new(StringComparer.OrdinalIgnoreCase)
    {
        "ntoskrnl.exe", "ntkrnlmp.exe", "ntkrnlpa.exe", "ntkrpamp.exe", "hal.dll", "kdcom.dll", "ci.dll", "clfs.sys", "tm.sys",
        "pshed.dll", "bootvid.dll", "fltmgr.sys", "ndis.sys", "netio.sys", "tcpip.sys", "wdf01000.sys", "wdfldr.sys", "ks.sys",
        "ksecdd.sys", "cng.sys", "acpi.sys", "pci.sys", "storport.sys", "stornvme.sys", "storahci.sys", "classpnp.sys", "disk.sys",
        "partmgr.sys", "volmgr.sys", "volmgrx.sys", "volsnap.sys", "ntfs.sys", "refs.sys", "fastfat.sys", "dxgkrnl.sys",
        "dxgmms2.sys", "dxgmms1.sys", "watchdog.sys", "win32k.sys", "win32kbase.sys", "win32kfull.sys", "afd.sys", "usbport.sys",
        "usbxhci.sys", "ucx01000.sys", "usbhub3.sys", "hidclass.sys", "hidparse.sys", "portcls.sys", "drmk.sys", "msrpc.sys",
        "werkernel.sys", "fwpkclnt.sys", "wfplwfs.sys", "nwifi.sys", "wdiwifi.sys", "vwififlt.sys", "ndiswan.sys", "http.sys",
        "mup.sys", "rdbss.sys", "srv2.sys", "mrxsmb.sys", "wof.sys", "fileinfo.sys", "wcifs.sys", "bindflt.sys", "cldflt.sys",
        "wdfilter.sys", "wd.sys", "mssecflt.sys", "spaceport.sys", "intelpep.sys", "acpiex.sys", "msisadrv.sys", "vdrvroot.sys",
        "pdc.sys", "cmimcext.sys", "mcupdate_authenticamd.dll", "mcupdate_genuineintel.dll", "ntosext.sys", "skci.dll",
        "basicdisplay.sys", "basicrender.sys", "monitor.sys", "cdd.dll", "hvix64.exe", "hvax64.exe", "vid.sys", "winhvr.sys",
        "storqosflt.sys", "iorate.sys", "ehstorclass.sys", "crashdmp.sys", "dumpfve.sys", "fvevol.sys", "rdyboost.sys", "hwpolicy.sys",
    };

    public static bool IsWindowsComponent(string module) =>
        WindowsComponents.Contains(module) || module.StartsWith("dump_", StringComparison.OrdinalIgnoreCase);

    public static DriverDescription? Lookup(string module)
    {
        if (IsWindowsComponent(module)) return new DriverDescription("Windows component", DriverKind.Windows);
        var name = Path.GetFileNameWithoutExtension(module).ToLowerInvariant();
        foreach (var (prefix, text, kind) in Known)
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return new DriverDescription(text, kind);
        return null;
    }

    public static string? Describe(string module) => Lookup(module)?.Text;

    public static DriverKind KindOf(string module) => Lookup(module)?.Kind ?? DriverKind.Unknown;

    /// <summary>What to do when this kind of driver is named as the faulting module.</summary>
    public static IReadOnlyList<string> Advice(string module)
    {
        var desc = Describe(module) ?? module;
        return KindOf(module) switch
        {
            DriverKind.Gpu => new[]
            {
                $"Clean-install the graphics driver ({desc}) with DDU in Safe Mode, then install the latest version, or the previous one if the crashes started after an update.",
                "Remove GPU overclock/undervolt (Afterburner, vendor tools) and test at stock.",
                "On laptops also install the GPU driver from the laptop maker's site if the generic one keeps crashing.",
            },
            DriverKind.Network => new[]
            {
                $"Update {desc} ({module}): from the laptop/motherboard maker's support page or the chip vendor; if it started after an update, roll it back in Device Manager.",
                "As a quick test, disable that adapter in Device Manager and see if the BSODs stop.",
            },
            DriverKind.Audio => new[] { $"Update or reinstall {desc} ({module}); remove audio 'enhancement' software (Nahimic, Sonic Studio) if present." },
            DriverKind.Storage => new[] { $"Update {desc} ({module}) and the SSD firmware; check the disk health (SMART)." },
            DriverKind.Chipset => new[] { $"Install the latest chipset drivers from AMD/Intel or the laptop maker ({desc}, {module}); update BIOS." },
            DriverKind.AntiCheat => new[] { $"{desc} ({module}) crashed the system: update the game and its anti-cheat, or reinstall the anti-cheat; if it keeps happening, uninstall games that use it to confirm." },
            DriverKind.Antivirus => new[] { $"Update {desc} ({module}), or uninstall it temporarily (Windows Defender stays on) to confirm." },
            DriverKind.MonitoringTool => new[] { $"{desc} ({module}) is a low-level hardware access driver: update or uninstall the tool that installed it, and do not run several monitoring/RGB tools at once." },
            DriverKind.Peripheral => new[] { $"Update or uninstall {desc} ({module})." },
            DriverKind.Virtualization => new[] { $"Update {desc} ({module}) or uninstall it if not needed." },
            DriverKind.Windows => new[] { "The failing code is part of Windows, so the real cause is often another driver that corrupted memory, or unstable RAM/CPU. Run Windows Update, `sfc /scannow`, and test RAM." },
            _ => new[] { $"Find which program or device installed {module} (Properties → Details of the file in C:\\Windows\\System32\\drivers or the driver store), then update or uninstall it." },
        };
    }
}
