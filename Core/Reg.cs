using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Laggy;

/// <summary>Registry helpers. Always the 64-bit view; reads never throw, writes do (so errors reach the user).</summary>
internal static class Reg
{
    public const RegistryHive User = RegistryHive.CurrentUser;
    public const RegistryHive Machine = RegistryHive.LocalMachine;

    private static RegistryKey Root(RegistryHive hive) => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    public static RegistryKey? Open(RegistryHive hive, string path)
    {
        try
        {
            using var root = Root(hive);
            return root.OpenSubKey(path);
        }
        catch { return null; }
    }

    public static object? Get(RegistryHive hive, string path, string name)
    {
        try
        {
            using var k = Open(hive, path);
            return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch { return null; }
    }

    public static bool KeyExists(RegistryHive hive, string path)
    {
        using var k = Open(hive, path);
        return k != null;
    }

    public static string[] SubKeys(RegistryHive hive, string path)
    {
        try
        {
            using var k = Open(hive, path);
            return k?.GetSubKeyNames() ?? [];
        }
        catch { return []; }
    }

    public static string[] ValueNames(RegistryHive hive, string path)
    {
        try
        {
            using var k = Open(hive, path);
            return k?.GetValueNames() ?? [];
        }
        catch { return []; }
    }

    public static void Set(RegistryHive hive, string path, string name, object value, RegistryValueKind kind = RegistryValueKind.Unknown)
    {
        using var root = Root(hive);
        using var k = root.CreateSubKey(path, true) ?? throw new InvalidOperationException("Can't open " + path);
        k.SetValue(name, value, kind == RegistryValueKind.Unknown ? KindOf(value) : kind);
    }

    public static void Delete(RegistryHive hive, string path, string name)
    {
        using var root = Root(hive);
        using var k = root.OpenSubKey(path, true);
        k?.DeleteValue(name, false);
    }

    public static void DeleteKeyIfEmpty(RegistryHive hive, string path)
    {
        try
        {
            using var root = Root(hive);
            using (var k = root.OpenSubKey(path))
                if (k == null || k.ValueCount > 0 || k.SubKeyCount > 0) return;
            root.DeleteSubKey(path, false);
        }
        catch { }
    }

    public static RegistryValueKind KindOf(object value) => value switch
    {
        int => RegistryValueKind.DWord,
        long => RegistryValueKind.QWord,
        byte[] => RegistryValueKind.Binary,
        string[] => RegistryValueKind.MultiString,
        _ => RegistryValueKind.String,
    };

    /// <summary>True when a value read from the registry equals the wanted one (null = value absent).</summary>
    public static bool Same(object? current, object? wanted)
    {
        if (wanted == null) return current == null;
        if (current == null) return false;
        return (current, wanted) switch
        {
            (byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b),
            (string[] a, string[] b) => a.SequenceEqual(b),
            (int a, int b) => a == b,
            (long a, long b) => a == b,
            (string a, string b) => string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase),
            (int a, string b) => a.ToString() == b,
            (string a, int b) => a.Trim() == b.ToString(),
            _ => Equals(current, wanted),
        };
    }

    /// <summary>Records a value (or its absence) so it can be put back exactly.</summary>
    public static JsonNode Snap(RegistryHive hive, string path, string name)
    {
        using var k = Open(hive, path);
        var v = k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (k == null || v == null) return new JsonObject { ["absent"] = true };
        var kind = k.GetValueKind(name);
        JsonNode node = v switch
        {
            int i => JsonValue.Create(i),
            long l => JsonValue.Create(l),
            string[] a => new JsonArray(a.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
            byte[] b => JsonValue.Create(Convert.ToBase64String(b)),
            _ => JsonValue.Create(v.ToString() ?? ""),
        };
        return new JsonObject { ["kind"] = kind.ToString(), ["value"] = node };
    }

    public static void Unsnap(RegistryHive hive, string path, string name, JsonNode snap)
    {
        if (snap["absent"]?.GetValue<bool>() == true)
        {
            Delete(hive, path, name);
            return;
        }
        var kind = Enum.Parse<RegistryValueKind>(snap["kind"]!.GetValue<string>());
        var node = snap["value"]!;
        object value = kind switch
        {
            RegistryValueKind.DWord => node.GetValue<int>(),
            RegistryValueKind.QWord => node.GetValue<long>(),
            RegistryValueKind.MultiString => node.AsArray().Select(n => n!.GetValue<string>()).ToArray(),
            RegistryValueKind.Binary => Convert.FromBase64String(node.GetValue<string>()),
            _ => node.GetValue<string>(),
        };
        Set(hive, path, name, value, kind);
    }
}
