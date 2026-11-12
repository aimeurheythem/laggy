using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Laggy.Dock;

/// <summary>
/// Sharp app icons for the dock. Explorer gives each taskbar button a 24 px bitmap, which blurs when drawn larger.
/// This asks the Windows shell for the app's own icon at the exact pixel size the dock draws, by the app ID that
/// Explorer puts on each button. Pixels come back as premultiplied BGRA, ready for a WriteableBitmap.
/// </summary>
internal static class IconLoader
{
    public sealed record Pixels(int Width, int Height, byte[] Bgra);

    // Keyed by app ID and size. A null value means the shell had no icon; the button keeps Explorer's.
    private static readonly ConcurrentDictionary<string, Task<Pixels?>> Cache = new();

    /// <summary>The app ID from a taskbar button's automation ID ("Appid: ..."), or null.</summary>
    public static string? AppId(string? automationId)
    {
        const string prefix = "Appid: ";
        return automationId != null && automationId.StartsWith(prefix, StringComparison.Ordinal) && automationId.Length > prefix.Length
            ? automationId[prefix.Length..] : null;
    }

    /// <summary>The app's name from a taskbar button's automation name, without "- 2 running windows" and "pinned".</summary>
    public static string? AppName(string? automationName) => string.IsNullOrWhiteSpace(automationName) ? null
        : System.Text.RegularExpressions.Regex.Replace(automationName, @"( - \d+ running windows?)?( pinned)?$", "").Trim();

    /// <summary>
    /// The app's icon, loaded once. A miss is forgotten after a few minutes, with the index of apps, so an app
    /// installed or pinned after Explorer started still gets its sharp icon.
    /// </summary>
    public static Task<Pixels?> Get(string appId, string? name, int size)
    {
        var key = $"{size}|{appId}";
        return Cache.GetOrAdd(key, k => Task.Run(() =>
        {
            var pixels = Load(appId, name, size);
            if (pixels == null)
                Task.Delay(RetryAfter).ContinueWith(t =>
                {
                    Cache.TryRemove(key, out Task<Pixels?>? _);
                    Index = new(BuildIndex);
                });
            return pixels;
        }));
    }

    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    private static Pixels? Load(string appId, string? appName, int size)
    {
        // Loaded large and scaled down here, so every icon can be trimmed to its artwork and drawn at the same size.
        int big = Math.Max(128, size * 4);
        foreach (var name in ParsingNames(appId).Concat(Lookup(appId, appName)))
        {
            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(name, IntPtr.Zero, ref iid, out IShellItemImageFactory? factory) != 0 || factory == null) continue;
                try
                {
                    if (factory.GetImage(new Size { Cx = big, Cy = big }, ResizeToFit | IconOnly, out var hbmp) != 0 || hbmp == IntPtr.Zero) continue;
                    try { return Read(hbmp) is { } raw ? Normalize(raw, size) : null; }
                    finally { DeleteObject(hbmp); }
                }
                finally { Marshal.ReleaseComObject(factory); }
            }
            catch (Exception ex) { Log.Write($"Icon {appId}: {ex.Message}"); }
        }
        Log.Write($"No sharp icon for {appId} ({appName}); tried {string.Join(" | ", ParsingNames(appId).Concat(Lookup(appId, appName)))}");
        return null;
    }

    /// <summary>Apps folder first (packaged and pinned apps); then the plain file path for apps known only by their exe.</summary>
    private static IEnumerable<string> ParsingNames(string appId)
    {
        yield return @"shell:AppsFolder\" + appId;
        // "{known folder GUID}\rest\of\path.exe"
        if (appId.Length > 38 && appId[0] == '{' && appId[37] == '}' && Guid.TryParse(appId[..38], out var folder))
        {
            if (SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out var p) == 0)
            {
                var root = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                if (root != null) yield return Path.Combine(root, appId[38..].TrimStart('\\'));
            }
        }
        else if (Path.IsPathRooted(appId)) yield return appId;
    }

    // ---- Apps the shell does not know by ID: their ID is looked up on Start menu apps and pinned shortcuts ----

    private static Lazy<(Dictionary<string, string> ById, Dictionary<string, List<string>> ByName)> Index = new(BuildIndex);

    /// <summary>By app ID first; by the app's shown name when the ID is set only on the running window (Steam, Chrome profiles).</summary>
    private static IEnumerable<string> Lookup(string appId, string? appName)
    {
        if (Index.Value.ById.TryGetValue(appId, out var name)) foreach (var c in Candidates(name)) yield return c;
        if (appName != null && Index.Value.ByName.TryGetValue(appName, out var byName))
            foreach (var n in byName) foreach (var c in Candidates(n)) yield return c;
    }

    /// <summary>A parsing name from the index as is, and, for Apps folder names, inside the Apps folder.</summary>
    private static IEnumerable<string> Candidates(string name)
    {
        yield return name;
        if (!name.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !Path.IsPathRooted(name))
            foreach (var n in ParsingNames(name)) yield return n;
    }

    /// <summary>App ID and shown name to shell parsing name, for every app in the Apps folder and every pinned taskbar shortcut.</summary>
    private static (Dictionary<string, string>, Dictionary<string, List<string>>) BuildIndex()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var iid = typeof(IShellItem2).GUID;
            if (SHCreateItemFromParsingName(@"shell:AppsFolder", IntPtr.Zero, ref iid, out IShellItem2? folder) == 0 && folder != null)
            {
                var bhid = new Guid("94F60519-2850-4924-AA5A-D15E84868039"); // BHID_EnumItems
                var enumIid = typeof(IEnumShellItems).GUID;
                if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref enumIid, out var e) == 0 && e is IEnumShellItems items)
                {
                    while (items.Next(1, out var item, out uint got) == 0 && got == 1 && item != null)
                    {
                        Add(map, names, item);
                        Marshal.ReleaseComObject(item);
                    }
                    Marshal.ReleaseComObject(items);
                }
                Marshal.ReleaseComObject(folder);
            }
            var pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned");
            if (Directory.Exists(pinned))
                foreach (var lnk in Directory.GetFiles(pinned, "*.lnk", SearchOption.AllDirectories))
                    if (SHCreateItemFromParsingName(lnk, IntPtr.Zero, ref iid, out IShellItem2? item) == 0 && item != null)
                    {
                        Add(map, names, item, lnk);
                        Marshal.ReleaseComObject(item);
                    }
        }
        catch (Exception ex) { Log.Write("Icon index: " + ex.Message); }
        return (map, names);
    }

    private static void Add(Dictionary<string, string> map, Dictionary<string, List<string>> names, IShellItem2 item, string? name = null)
    {
        name ??= Display(item, DesktopAbsoluteParsing);
        if (name == null) return;
        if (Display(item, NormalDisplay) is { Length: > 0 } shown)
        {
            if (!names.TryGetValue(shown, out var list)) names[shown] = list = [];
            list.Add(name);
        }
        var key = new PropertyKey { Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 5 }; // System.AppUserModel.ID
        if (item.GetString(ref key, out var p) != 0 || p == IntPtr.Zero) return;
        var id = Marshal.PtrToStringUni(p);
        Marshal.FreeCoTaskMem(p);
        if (!string.IsNullOrEmpty(id)) map.TryAdd(id, name);
    }

    private static string? Display(IShellItem2 item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out var n) != 0 || n == IntPtr.Zero) return null;
        var text = Marshal.PtrToStringUni(n);
        Marshal.FreeCoTaskMem(n);
        return text;
    }

    // ---- Pixels ----

    /// <summary>
    /// Trims the icon to its artwork (pixels that are not almost transparent) and scales that square down to
    /// <paramref name="size"/> with an area filter, so icons drawn with and without built-in padding end up the same size.
    /// </summary>
    private static Pixels Normalize(Pixels p, int size)
    {
        // A row or column is artwork when several of its pixels are solid: soft shadows, glows and stray pixels
        // in a faint frame (some apps draw one around the whole canvas) are left out.
        int w = p.Width, h = p.Height;
        var rows = new int[h];
        var cols = new int[w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (p.Bgra[(y * w + x) * 4 + 3] > 64) { rows[y]++; cols[x]++; }
        int minRow = Math.Max(3, w / 32), minCol = Math.Max(3, h / 32);
        int y0 = Array.FindIndex(rows, n => n >= minRow), y1 = Array.FindLastIndex(rows, n => n >= minRow);
        int x0 = Array.FindIndex(cols, n => n >= minCol), x1 = Array.FindLastIndex(cols, n => n >= minCol);
        if (x0 < 0 || y0 < 0) return Scale(p, 0, 0, Math.Max(w, h), size);
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1, side = Math.Max(bw, bh);
        if (Plate(p, x0, y0, x1, y1) is { } logo) return Scale(p, logo.X, logo.Y, logo.Side, size);
        return Scale(p, x0 - (side - bw) / 2.0, y0 - (side - bh) / 2.0, side, size);
    }

    /// <summary>
    /// Some apps (Store tiles) give a small logo on a large solid plate. When the artwork is an opaque square whose
    /// edge is one colour and the logo inside is small, returns a square around the logo with a plate margin,
    /// so the logo is drawn as large as other icons. Null when the icon is not like that.
    /// </summary>
    private static (double X, double Y, double Side)? Plate(Pixels p, int x0, int y0, int x1, int y1)
    {
        int w = p.Width;
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
        if (Math.Abs(bw - bh) > 2) return null;
        int c0 = ((y0 + 2) * w + x0 + bw / 2) * 4;
        byte pb = p.Bgra[c0], pg = p.Bgra[c0 + 1], pr = p.Bgra[c0 + 2];
        bool Same(int x, int y, int tolerance)
        {
            int i = (y * w + x) * 4;
            return p.Bgra[i + 3] > 245 && Math.Abs(p.Bgra[i] - pb) <= tolerance && Math.Abs(p.Bgra[i + 1] - pg) <= tolerance && Math.Abs(p.Bgra[i + 2] - pr) <= tolerance;
        }
        // The edge, a little inside any rounded corners, must be the plate colour.
        int inset = bw / 6;
        for (int x = x0 + inset; x <= x1 - inset; x++) if (!Same(x, y0 + 2, 10) || !Same(x, y1 - 2, 10)) return null;
        for (int y = y0 + inset; y <= y1 - inset; y++) if (!Same(x0 + 2, y, 10) || !Same(x1 - 2, y, 10)) return null;
        int lx0 = x1, ly0 = y1, lx1 = -1, ly1 = -1;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int i = (y * w + x) * 4;
                if (p.Bgra[i + 3] > 245 && !Same(x, y, 28))
                {
                    if (x < lx0) lx0 = x;
                    if (x > lx1) lx1 = x;
                    if (y < ly0) ly0 = y;
                    if (y > ly1) ly1 = y;
                }
            }
        if (lx1 < 0) return null;
        double logo = Math.Max(lx1 - lx0 + 1, ly1 - ly0 + 1);
        if (logo > bw * 0.6) return null; // the logo already fills the icon
        double side = Math.Min(bw, logo * 1.45);
        double cx = (lx0 + lx1 + 1) / 2.0, cy = (ly0 + ly1 + 1) / 2.0;
        double left = Math.Clamp(cx - side / 2, x0, x1 + 1 - side), top = Math.Clamp(cy - side / 2, y0, y1 + 1 - side);
        return (left, top, side);
    }

    /// <summary>Area-averages the square (left, top, side) of the source into an n by n premultiplied bitmap.</summary>
    private static Pixels Scale(Pixels p, double left, double top, double side, int n)
    {
        var o = new byte[n * n * 4];
        double step = side / n;
        for (int dy = 0; dy < n; dy++)
        {
            double sy0 = top + dy * step, sy1 = sy0 + step;
            for (int dx = 0; dx < n; dx++)
            {
                double sx0 = left + dx * step, sx1 = sx0 + step;
                double b = 0, g = 0, r = 0, a = 0, area = 0;
                for (int y = (int)Math.Floor(sy0); y < (int)Math.Ceiling(sy1); y++)
                {
                    double wy = Math.Min(sy1, y + 1) - Math.Max(sy0, y);
                    for (int x = (int)Math.Floor(sx0); x < (int)Math.Ceiling(sx1); x++)
                    {
                        double wgt = wy * (Math.Min(sx1, x + 1) - Math.Max(sx0, x));
                        area += wgt;
                        if (x < 0 || y < 0 || x >= p.Width || y >= p.Height) continue; // outside the image: transparent
                        int i = (y * p.Width + x) * 4;
                        b += p.Bgra[i] * wgt; g += p.Bgra[i + 1] * wgt; r += p.Bgra[i + 2] * wgt; a += p.Bgra[i + 3] * wgt;
                    }
                }
                int k = (dy * n + dx) * 4;
                if (area > 0)
                {
                    o[k] = (byte)Math.Round(b / area); o[k + 1] = (byte)Math.Round(g / area);
                    o[k + 2] = (byte)Math.Round(r / area); o[k + 3] = (byte)Math.Round(a / area);
                }
            }
        }
        return new Pixels(n, n, o);
    }

    private static Pixels? Read(IntPtr hbmp)
    {
        if (GetObject(hbmp, Marshal.SizeOf<Bitmap>(), out var bm) == 0 || bm.Width <= 0 || bm.Height <= 0) return null;
        int w = bm.Width, h = bm.Height;
        var info = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = w, Height = -h, Planes = 1, BitCount = 32 };
        var bgra = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, hbmp, 0, (uint)h, bgra, ref info, 0) == 0) return null;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }

        // Shell icons usually arrive premultiplied; if any colour exceeds its alpha they are straight alpha, so premultiply.
        bool straight = false, anyAlpha = false;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (a != 0) anyAlpha = true;
            if (bgra[i] > a || bgra[i + 1] > a || bgra[i + 2] > a) { straight = true; break; }
        }
        if (!anyAlpha) for (int i = 3; i < bgra.Length; i += 4) bgra[i] = 255; // no alpha channel at all: opaque
        else if (straight)
            for (int i = 0; i < bgra.Length; i += 4)
            {
                int a = bgra[i + 3];
                bgra[i] = (byte)(bgra[i] * a / 255);
                bgra[i + 1] = (byte)(bgra[i + 1] * a / 255);
                bgra[i + 2] = (byte)(bgra[i + 2] * a / 255);
            }
        return new Pixels(w, h, bgra);
    }

    // ---- Win32 / shell declarations ----

    private const int ResizeToFit = 0x0, IconOnly = 0x4; // SIIGBF_RESIZETOFIT, SIIGBF_ICONONLY
    private const uint DesktopAbsoluteParsing = 0x80028000, NormalDisplay = 0; // SIGDN_DESKTOPABSOLUTEPARSING, SIGDN_NORMALDISPLAY

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Fmtid; public uint Pid; }

    [ComImport, Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        // IShellItem
        [PreserveSig] int BindToHandler(IntPtr bindCtx, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);
        [PreserveSig] int GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IntPtr other, uint hint, out int order);
        // IShellItem2
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreWithCreateObject(int flags, IntPtr createObject, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreForKeys(IntPtr keys, uint count, int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(ref PropertyKey key, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Update(IntPtr bindCtx);
        [PreserveSig] int GetProperty(ref PropertyKey key, IntPtr propvar);
        [PreserveSig] int GetCLSID(ref PropertyKey key, out Guid clsid);
        [PreserveSig] int GetFileTime(ref PropertyKey key, out long time);
        [PreserveSig] int GetInt32(ref PropertyKey key, out int value);
        [PreserveSig] int GetString(ref PropertyKey key, out IntPtr value);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem2? item, out uint fetched);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Size { public int Cx, Cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public IntPtr Bits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out IntPtr hbitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindCtx, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindCtx, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem2? item);

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, out Bitmap bm);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, [Out] byte[] bits, ref BitmapInfoHeader info, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}
