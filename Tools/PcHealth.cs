using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Laggy;

public sealed record BoostResult(long MemoryFreed, long TempFreed);

public sealed record ProtectionStatus(string? Antivirus, bool AntivirusOn, bool FirewallOn, DateTime? LastUpdate, DateTime? LastRestorePoint);

/// <summary>The PC Manager style helpers: Boost (memory and temporary files) and the protection status.</summary>
internal static class PcHealth
{
    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    /// <summary>Windows' own processes, never touched.</summary>
    private static readonly HashSet<string> Untouchable = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso",
        "MemCompression", "Memory Compression", "dwm", "fontdrvhost", "audiodg",
    };

    /// <summary>
    /// Frees memory that programs in the background aren't using right now (Windows takes back their
    /// idle pages; they come back from the cache if needed). The program in front and your games are left alone.
    /// Returns how much less memory is in use.
    /// </summary>
    public static long FreeMemory()
    {
        var (_, total, availBefore) = SystemInfo.Memory();
        GetWindowThreadProcessId(GetForegroundWindow(), out var front);
        var games = AppSettings.Current.Games.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id <= 4 || p.Id == front || p.Id == Environment.ProcessId || Untouchable.Contains(p.ProcessName) || games.Contains(p.ProcessName)) continue;
                var h = OpenProcess(0x1000 | 0x0100 /* QUERY_LIMITED_INFORMATION | SET_QUOTA */, false, p.Id);
                if (h == IntPtr.Zero) continue;
                EmptyWorkingSet(h);
                CloseHandle(h);
            }
        }
        Thread.Sleep(500);
        var (_, _, availAfter) = SystemInfo.Memory();
        return Math.Max(0, availAfter - availBefore);
    }

    /// <summary>One click: free memory and delete old temporary files.</summary>
    public static Task<BoostResult> BoostAsync() => Task.Run(() =>
    {
        long memory = FreeMemory();
        long temp = Cleanup.CleanTemp();
        Log.Write($"Boost: freed {Ui.Size(memory)} of memory and {Ui.Size(temp)} of temporary files");
        return new BoostResult(memory, temp);
    });

    // ---------------------------------------------------------------- protection

    private static (DateTime At, ProtectionStatus Status)? _cache;

    public static async Task<ProtectionStatus> ProtectionAsync(bool fresh = false)
    {
        if (!fresh && _cache is { } c && DateTime.Now - c.At < TimeSpan.FromMinutes(2)) return c.Status;
        const string script = """
            $ErrorActionPreference = 'SilentlyContinue'
            $avs = @(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct)
            $on = $avs | Where-Object { (($_.productState -shr 12) -band 0xF) -eq 1 } | Select-Object -First 1
            $av = if ($on) { $on } else { $avs | Select-Object -First 1 }
            $fw = @(Get-NetFirewallProfile | Where-Object { $_.Enabled -eq 'False' }).Count -eq 0
            $hf = Get-HotFix | Where-Object InstalledOn | Sort-Object InstalledOn -Descending | Select-Object -First 1
            $rp = Get-ComputerRestorePoint | Sort-Object SequenceNumber -Descending | Select-Object -First 1
            [pscustomobject]@{
              Av = $av.displayName; AvOn = [bool]$on; Fw = $fw
              Upd = if ($hf) { $hf.InstalledOn.ToString('o') } else { $null }
              Rp = if ($rp) { ([Management.ManagementDateTimeConverter]::ToDateTime($rp.CreationTime)).ToString('o') } else { $null }
            } | ConvertTo-Json -Compress
            """;
        var (_, output) = await Task.Run(() => Shell.PowerShell(script));
        ProtectionStatus status = new(null, false, true, null, null);
        int start = output.IndexOf('{');
        if (start >= 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(output[start..]);
                var r = doc.RootElement;
                string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                bool B(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
                DateTime? D(string n) => DateTime.TryParse(S(n), out var d) ? d : null;
                status = new(S("Av"), B("AvOn"), B("Fw"), D("Upd"), D("Rp"));
            }
            catch { }
        }
        _cache = (DateTime.Now, status);
        return status;
    }

    public static void Open(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("Couldn't open " + uri + ": " + ex.Message); }
    }
}
