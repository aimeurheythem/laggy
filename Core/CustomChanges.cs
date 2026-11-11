using System.Text.Json.Nodes;

namespace Laggy;

/// <summary>
/// Creates and activates "Laggy Ultimate", a copy of Windows' hidden Ultimate Performance plan (or High
/// Performance where Ultimate is missing) with core parking, USB, PCIe and disk power saving turned off.
/// Undo switches back to the plan that was active before and deletes ours.
/// </summary>
public sealed class PowerPlanChange : IChange
{
    public static readonly Guid Ours = new("6f1c8a4e-3b2d-4e7a-9c55-2a0b7d1e9f30");
    private static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid High = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    public bool IsApplied() => Power.ActiveScheme() == Ours;

    public JsonNode? Capture() => new JsonObject { ["scheme"] = Power.ActiveScheme().ToString() };

    public void Apply()
    {
        if (!Power.SchemeExists(Ours))
        {
            if (Shell.Run(Power.Cfg, $"-duplicatescheme {Ultimate} {Ours}").Code != 0)
                Shell.Check(Shell.Run(Power.Cfg, $"-duplicatescheme {High} {Ours}"));
            Shell.Run(Power.Cfg, $"-changename {Ours} \"Laggy Ultimate\" \"Full speed, lowest latency. Made by Laggy.\"");
        }
        (Guid Sub, Guid Setting, uint Value)[] settings =
        [
            (Power.Processor, Power.CoreParkingMin, 100),
            (Power.Processor, Power.ProcessorMin, 100),
            (Power.Usb, Power.UsbSuspend, 0),
            (Power.Pci, Power.Aspm, 0),
            (Power.Disk, Power.DiskIdle, 0),
        ];
        foreach (var (sub, setting, value) in settings)
        {
            try { Power.Write(sub, setting, value, value, Ours); } catch { /* setting not on this PC */ }
        }
        Shell.Check(Shell.Run(Power.Cfg, $"-setactive {Ours}"));
    }

    public void Restore(JsonNode? saved)
    {
        var previous = saved?["scheme"]?.GetValue<string>() is string s && Guid.TryParse(s, out var g) && g != Ours && g != Guid.Empty ? g : Balanced;
        if (Shell.Run(Power.Cfg, $"-setactive {previous}").Code != 0)
            Shell.Run(Power.Cfg, $"-setactive {Balanced}");
        Shell.Run(Power.Cfg, $"-delete {Ours}");
    }
}

/// <summary>Reads and edits the "Key=Value;" strings Windows keeps under DirectX\UserGpuPreferences.</summary>
internal static class DxPrefs
{
    public const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";

    public static Dictionary<string, string> Parse(string? text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int i = part.IndexOf('=');
            if (i > 0) d[part[..i].Trim()] = part[(i + 1)..].Trim();
        }
        return d;
    }

    public static string? Get(string name, string field) =>
        Parse(Reg.Get(Reg.User, Key, name) as string).TryGetValue(field, out var v) ? v : null;

    public static void Set(string name, string field, string? value)
    {
        var d = Parse(Reg.Get(Reg.User, Key, name) as string);
        if (value == null) d.Remove(field);
        else d[field] = value;
        if (d.Count == 0) Reg.Delete(Reg.User, Key, name);
        else Reg.Set(Reg.User, Key, name, string.Concat(d.Select(kv => kv.Key + "=" + kv.Value + ";")));
    }
}

/// <summary>One field of Windows 11's global DirectX settings (Settings &gt; Display &gt; Graphics).</summary>
public sealed class DxGlobalChange(string field, string value) : IChange
{
    private const string Name = "DirectXUserGlobalSettings";

    public bool IsApplied() => DxPrefs.Get(Name, field) == value;
    public JsonNode? Capture() => Reg.Snap(Reg.User, DxPrefs.Key, Name);
    public void Apply() => DxPrefs.Set(Name, field, value);

    public void Restore(JsonNode? saved)
    {
        if (saved != null) Reg.Unsnap(Reg.User, DxPrefs.Key, Name, saved);
        else DxPrefs.Set(Name, field, null);
    }
}

/// <summary>Turns off Nagle's algorithm and delayed ACKs on every network interface that has an address.</summary>
public sealed class NagleChange : IChange
{
    private const string Root = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    private static readonly string[] Names = ["TcpAckFrequency", "TCPNoDelay"];

    private static IEnumerable<string> All() => Reg.SubKeys(Reg.Machine, Root).Select(s => Root + "\\" + s);

    private static IEnumerable<string> Active() => All().Where(key =>
    {
        bool Real(string? ip) => !string.IsNullOrWhiteSpace(ip) && ip != "0.0.0.0";
        return Real(Reg.Get(Reg.Machine, key, "DhcpIPAddress") as string)
            || (Reg.Get(Reg.Machine, key, "IPAddress") as string[] ?? []).Any(Real);
    });

    public bool IsApplied()
    {
        var list = Active().ToList();
        return list.Count > 0 && list.All(k => Names.All(n => Reg.Get(Reg.Machine, k, n) is int v && v == 1));
    }

    public JsonNode? Capture()
    {
        var o = new JsonObject();
        foreach (var k in All())
            foreach (var n in Names)
                o[k + "|" + n] = Reg.Snap(Reg.Machine, k, n);
        return o;
    }

    public void Apply()
    {
        foreach (var k in Active())
            foreach (var n in Names)
                Reg.Set(Reg.Machine, k, n, 1);
    }

    public void Restore(JsonNode? saved)
    {
        if (saved is JsonObject o)
        {
            foreach (var (id, snap) in o)
            {
                int i = id.LastIndexOf('|');
                if (i > 0 && snap != null) Reg.Unsnap(Reg.Machine, id[..i], id[(i + 1)..], snap);
            }
            return;
        }
        foreach (var k in All())
            foreach (var n in Names)
                Reg.Delete(Reg.Machine, k, n);
    }
}

/// <summary>
/// Advanced properties of the physical network adapters (the ones in Device Manager &gt; Advanced). Only
/// properties the driver actually offers are touched. Adapters restart afterwards (a few seconds offline).
/// </summary>
public sealed class NicChange(IReadOnlyDictionary<string, string> keywords, bool neverPowerOff) : IChange
{
    private const string Class = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    private sealed record Target(string Key, string Guid, string Name, object Value);

    private static IEnumerable<(string Key, string Guid)> Adapters()
    {
        foreach (var sub in Reg.SubKeys(Reg.Machine, Class))
        {
            if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
            var key = Class + "\\" + sub;
            if (Reg.Get(Reg.Machine, key, "NetCfgInstanceId") is not string guid) continue;
            if (Reg.Get(Reg.Machine, key, "Characteristics") is not int ch || (ch & 0x4) == 0) continue; // NCF_PHYSICAL
            yield return (key, guid);
        }
    }

    private static bool Supports(string key, string keyword, string value)
    {
        var param = key + @"\Ndi\Params\" + keyword;
        if (!Reg.KeyExists(Reg.Machine, param)) return false;
        var options = param + @"\Enum";
        return !Reg.KeyExists(Reg.Machine, options) || Reg.Get(Reg.Machine, options, value) != null;
    }

    private IEnumerable<Target> Targets()
    {
        foreach (var (key, guid) in Adapters())
        {
            foreach (var (kw, value) in keywords)
                if (Supports(key, kw, value)) yield return new(key, guid, kw, value);
            if (neverPowerOff) yield return new(key, guid, "PnPCapabilities", 24);
        }
    }

    public bool HasTargets => Targets().Any();

    public bool IsApplied()
    {
        bool any = false;
        foreach (var t in Targets())
        {
            any = true;
            if (!Reg.Same(Reg.Get(Reg.Machine, t.Key, t.Name), t.Value)) return false;
        }
        return any;
    }

    public JsonNode? Capture()
    {
        var o = new JsonObject();
        foreach (var t in Targets()) o[t.Key + "|" + t.Name] = Reg.Snap(Reg.Machine, t.Key, t.Name);
        return o;
    }

    public void Apply()
    {
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Targets())
        {
            if (Reg.Same(Reg.Get(Reg.Machine, t.Key, t.Name), t.Value)) continue;
            Reg.Set(Reg.Machine, t.Key, t.Name, t.Value);
            changed.Add(t.Guid);
        }
        Restart(changed);
    }

    public void Restore(JsonNode? saved)
    {
        var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (saved is JsonObject o)
        {
            foreach (var (id, snap) in o)
            {
                int i = id.LastIndexOf('|');
                if (i <= 0 || snap == null) continue;
                var key = id[..i];
                Reg.Unsnap(Reg.Machine, key, id[(i + 1)..], snap);
                if (Reg.Get(Reg.Machine, key, "NetCfgInstanceId") is string g) guids.Add(g);
            }
        }
        else
        {
            foreach (var t in Targets())
            {
                if (t.Name == "PnPCapabilities") Reg.Delete(Reg.Machine, t.Key, t.Name);
                else if (Reg.Get(Reg.Machine, t.Key + @"\Ndi\Params\" + t.Name, "default") is string d) Reg.Set(Reg.Machine, t.Key, t.Name, d);
                guids.Add(t.Guid);
            }
        }
        Restart(guids);
    }

    private static void Restart(IEnumerable<string> guids)
    {
        var list = string.Join(",", guids.Select(Shell.Quote));
        if (list.Length == 0) return;
        Shell.PowerShell($"$g=@({list}); Get-NetAdapter -Physical | Where-Object {{ $g -contains $_.InterfaceGuid }} | Restart-NetAdapter -Confirm:$false");
    }
}

/// <summary>
/// Message-signaled interrupts for every PCI device of a class (the graphics card). Without a capture
/// nothing is changed on undo, because the driver's own default can't be known.
/// </summary>
public sealed class MsiChange(string classGuid) : IChange
{
    private const string Pci = @"SYSTEM\CurrentControlSet\Enum\PCI";
    private const string Sub = @"\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";

    private IEnumerable<string> Devices()
    {
        foreach (var dev in Reg.SubKeys(Reg.Machine, Pci))
            foreach (var inst in Reg.SubKeys(Reg.Machine, Pci + "\\" + dev))
            {
                var key = $@"{Pci}\{dev}\{inst}";
                if (Reg.Get(Reg.Machine, key, "ClassGUID") is string g && g.Equals(classGuid, StringComparison.OrdinalIgnoreCase))
                    yield return key + Sub;
            }
    }

    public bool HasTargets => Devices().Any();

    public bool IsApplied()
    {
        var list = Devices().ToList();
        return list.Count > 0 && list.All(k => Reg.Get(Reg.Machine, k, "MSISupported") is int v && v == 1);
    }

    public JsonNode? Capture()
    {
        var o = new JsonObject();
        foreach (var k in Devices()) o[k] = Reg.Snap(Reg.Machine, k, "MSISupported");
        return o;
    }

    public void Apply()
    {
        foreach (var k in Devices()) Reg.Set(Reg.Machine, k, "MSISupported", 1);
    }

    public void Restore(JsonNode? saved)
    {
        if (saved is not JsonObject o) return;
        foreach (var (key, snap) in o)
            if (snap != null) Reg.Unsnap(Reg.Machine, key, "MSISupported", snap);
    }
}
