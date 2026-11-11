using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Laggy;

/// <summary>
/// One atomic setting a tweak changes. Before applying, Laggy captures the current state so it can be
/// put back exactly; when there is no capture, <see cref="Restore"/> falls back to Windows' default.
/// </summary>
public interface IChange
{
    bool IsApplied();
    JsonNode? Capture();
    void Apply();
    /// <summary>Puts back <paramref name="saved"/>, or Windows' default when it is null.</summary>
    void Restore(JsonNode? saved);
}

/// <summary>A registry value. <c>null</c> for <paramref name="on"/> or <paramref name="def"/> means "value absent".</summary>
public sealed class RegChange(RegistryHive hive, string path, string name, object? on, object? def) : IChange
{
    public bool IsApplied() => Reg.Same(Reg.Get(hive, path, name), on);
    public JsonNode? Capture() => Reg.Snap(hive, path, name);
    public void Apply() => Write(on);

    public void Restore(JsonNode? saved)
    {
        if (saved != null) Reg.Unsnap(hive, path, name, saved);
        else Write(def);
    }

    private void Write(object? value)
    {
        if (value == null) Reg.Delete(hive, path, name);
        else Reg.Set(hive, path, name, value);
    }
}

/// <summary>
/// One bit of a number Windows stores as text, such as the accessibility "Flags" values. Windows
/// rewrites the other bits itself (it drops the "available" bit when it saves them), so only this bit
/// is checked and changed.
/// </summary>
public sealed class FlagBitChange(RegistryHive hive, string path, string name, int bit, bool set, int fallback) : IChange
{
    private int Current => Reg.Get(hive, path, name) switch
    {
        int i => i,
        string s when int.TryParse(s.Trim(), out var v) => v,
        _ => fallback,
    };

    public bool IsApplied() => ((Current & bit) != 0) == set;
    public JsonNode? Capture() => Reg.Snap(hive, path, name);
    public void Apply() => Write(set);

    public void Restore(JsonNode? saved)
    {
        if (saved != null) Reg.Unsnap(hive, path, name, saved);
        else Write(!set);
    }

    private void Write(bool on) =>
        Reg.Set(hive, path, name, (on ? Current | bit : Current & ~bit).ToString(), RegistryValueKind.String);
}

/// <summary>A Windows service's start type (2 automatic, 3 manual, 4 disabled). Missing services are skipped.</summary>
public sealed class ServiceChange(string name, int on, int def, bool defDelayed = false) : IChange
{
    private string Key => @"SYSTEM\CurrentControlSet\Services\" + name;
    private bool Exists => Reg.Get(Reg.Machine, Key, "Start") is int;
    private int Start => Reg.Get(Reg.Machine, Key, "Start") as int? ?? -1;
    private bool Delayed => Reg.Get(Reg.Machine, Key, "DelayedAutostart") is int d && d == 1;
    private static string Sc => Shell.Sys("sc.exe");

    public bool IsApplied() => !Exists || Start == on;

    public JsonNode? Capture() => Exists ? new JsonObject { ["start"] = Start, ["delayed"] = Delayed } : null;

    public void Apply()
    {
        if (!Exists) return;
        Configure(on, false);
        if (on == 4) Shell.Run(Sc, $"stop \"{name}\"", 20_000);
    }

    public void Restore(JsonNode? saved)
    {
        if (!Exists) return;
        int start = saved?["start"]?.GetValue<int>() ?? def;
        bool delayed = saved?["delayed"]?.GetValue<bool>() ?? defDelayed;
        Configure(start, delayed);
        if (start == 2) Shell.Run(Sc, $"start \"{name}\"", 20_000);
    }

    private void Configure(int start, bool delayed)
    {
        string mode = start switch
        {
            2 => delayed ? "delayed-auto" : "auto",
            4 => "disabled",
            0 => "boot",
            1 => "system",
            _ => "demand",
        };
        if (Shell.Run(Sc, $"config \"{name}\" start= {mode}").Code == 0) return;
        // Some services refuse sc.exe; the registry value still applies from the next restart.
        Reg.Set(Reg.Machine, Key, "Start", start);
        if (start == 2) Reg.Set(Reg.Machine, Key, "DelayedAutostart", delayed ? 1 : 0);
    }
}

/// <summary>A setting of the active power plan, on mains and on battery.</summary>
public sealed class PowerChange(Guid sub, Guid setting, uint on, uint def) : IChange
{
    public bool IsApplied() => Power.Read(sub, setting, ac: true) == on;

    public JsonNode? Capture() => new JsonObject
    {
        ["ac"] = Power.Read(sub, setting, ac: true),
        ["dc"] = Power.Read(sub, setting, ac: false),
    };

    public void Apply() => Power.Write(sub, setting, on, on);

    public void Restore(JsonNode? saved) =>
        Power.Write(sub, setting, saved?["ac"]?.GetValue<uint>() ?? def, saved?["dc"]?.GetValue<uint>() ?? def);
}

/// <summary>A boot setting of the running Windows (bcdedit). <c>null</c> means "not set" (Windows' default).</summary>
public sealed class BcdChange(string element, string? on) : IChange
{
    public bool IsApplied() => Bcd.Read(element) == on;
    public JsonNode? Capture() => new JsonObject { ["value"] = Bcd.Read(element) };
    public void Apply() => Set(on);
    public void Restore(JsonNode? saved) => Set(saved?["value"]?.GetValue<string>());

    private void Set(string? value)
    {
        var result = value == null
            ? Bcd.Run($"/deletevalue {{current}} {element}")
            : Bcd.Run($"/set {{current}} {element} {value}");
        Bcd.Invalidate();
        if (value != null) Shell.Check(result); // deleting a value that isn't there is fine
    }
}

/// <summary>Anything else: custom check, apply and revert actions (no capture; revert returns to default).</summary>
public sealed class CmdChange(Func<bool> isApplied, Action apply, Action revert) : IChange
{
    public bool IsApplied() => isApplied();
    public JsonNode? Capture() => null;
    public void Apply() => apply();
    public void Restore(JsonNode? saved) => revert();
}

/// <summary>Power plan access through powrprof (reads) and powercfg with GUIDs (writes), so nothing depends on the display language.</summary>
internal static class Power
{
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[]? buffer, ref uint size);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    public static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid CoreParkingMin = new("0cc5b647-c1df-4637-891a-dec35c318583");
    public static readonly Guid ProcessorMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    public static readonly Guid Usb = new("2a737441-1930-4402-8d77-b2bebba308a3");
    public static readonly Guid UsbSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    public static readonly Guid Pci = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    public static readonly Guid Aspm = new("ee12f906-d277-404b-b6da-e5fa1a576df5");
    public static readonly Guid Disk = new("0012ee47-9041-4b5d-9b77-535fba8b1442");
    public static readonly Guid DiskIdle = new("6738e2c4-e8a5-4a42-b16a-e040e769756e");

    public static string Cfg => Shell.Sys("powercfg.exe");

    public static Guid ActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(p); }
        finally { LocalFree(p); }
    }

    public static string? SchemeName(Guid scheme)
    {
        uint size = 0;
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) != 0 || size == 0) return null;
        var buffer = new byte[size];
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != 0) return null;
        return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    public static bool SchemeExists(Guid scheme) => SchemeName(scheme) != null;

    public static uint? Read(Guid sub, Guid setting, bool ac)
    {
        var scheme = ActiveScheme();
        uint value;
        uint result = ac
            ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value)
            : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value);
        return result == 0 ? value : null;
    }

    /// <summary>Writes a setting to <paramref name="scheme"/> (the active plan when null) and re-applies the active plan.</summary>
    public static void Write(Guid sub, Guid setting, uint ac, uint dc, Guid? scheme = null)
    {
        var target = scheme?.ToString() ?? "SCHEME_CURRENT";
        Shell.Check(Shell.Run(Cfg, $"/setacvalueindex {target} {sub} {setting} {ac}"));
        Shell.Run(Cfg, $"/setdcvalueindex {target} {sub} {setting} {dc}");
        if (scheme == null) Shell.Run(Cfg, "/setactive SCHEME_CURRENT");
    }
}

/// <summary>Reads boot settings of the running Windows from <c>bcdedit /enum {current}</c> (cached until a change).</summary>
internal static class Bcd
{
    private static readonly object Gate = new();
    private static Dictionary<string, string>? _cache;

    private static readonly string[] Yes = ["yes", "oui", "ja", "sí", "si", "sim", "да", "evet", "tak", "igen", "ano", "kyllä", "sì"];
    private static readonly string[] No = ["no", "non", "nein", "não", "nee", "nie", "нет", "hayır", "nem", "ne", "ei", "nej"];

    public static (int Code, string Output) Run(string args) => Shell.Run(Shell.Sys("bcdedit.exe"), args);

    public static void Invalidate()
    {
        lock (Gate) _cache = null;
    }

    public static string? Read(string element)
    {
        lock (Gate)
        {
            if (_cache == null)
            {
                var (code, output) = Run("/enum {current}");
                if (code != 0) throw new InvalidOperationException("Can't read boot settings: " + Shell.FirstLine(output));
                _cache = new(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in output.Split('\n'))
                {
                    var m = Regex.Match(raw.TrimEnd('\r'), @"^(\w+)\s+(.+)$");
                    if (m.Success) _cache[m.Groups[1].Value] = Normalize(m.Groups[2].Value.Trim());
                }
            }
            return _cache.TryGetValue(element, out var v) ? v : null;
        }
    }

    private static string Normalize(string v) =>
        Yes.Contains(v, StringComparer.OrdinalIgnoreCase) ? "yes" :
        No.Contains(v, StringComparer.OrdinalIgnoreCase) ? "no" : v;
}
