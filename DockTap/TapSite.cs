using System.Runtime.InteropServices;

namespace Laggy.Dock;

/// <summary>
/// The object XAML diagnostics creates inside explorer.exe. It receives the diagnostics site,
/// listens to the taskbar's visual tree and hands each taskbar to <see cref="DockEngine"/>.
/// </summary>
[ComVisible(true), Guid(TapSite.Clsid), ClassInterface(ClassInterfaceType.None)]
public sealed class TapSite : IObjectWithSite, IVisualTreeServiceCallback2
{
    public const string Clsid = "920408B8-CED1-443C-BB70-8A48C102A6FC";

    private static TapSite? _instance;
    private IXamlDiagnostics? _diag;

    public int SetSite(object? site)
    {
        try
        {
            if (site == null) return 0;
            if (_instance != null) return unchecked((int)0x8000000E); // E_ILLEGAL_METHOD_CALL: one watcher per process
            _instance = this;
            _diag = (IXamlDiagnostics)site;
            var service = (IVisualTreeService)site;
            // AdviseVisualTreeChange hangs on the UI thread; called from another thread it brings the callbacks to the UI thread.
            new Thread(() =>
            {
                int hr = service.AdviseVisualTreeChange(this);
                if (hr < 0) Log.Write($"AdviseVisualTreeChange failed: 0x{hr:X8}");
            }) { IsBackground = true }.Start();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Write("SetSite: " + ex);
            return Marshal.GetHRForException(ex);
        }
    }

    public int GetSite(ref Guid riid, out IntPtr site)
    {
        site = IntPtr.Zero;
        if (_diag == null) return unchecked((int)0x80004005);
        var unk = Marshal.GetIUnknownForObject(_diag);
        try { return Marshal.QueryInterface(unk, in riid, out site); }
        finally { Marshal.Release(unk); }
    }

    public int OnVisualTreeChange(ParentChildRelation relation, VisualElement element, VisualMutationType mutationType)
    {
        // The strings belong to the receiver. Only the type of added elements is read; explorer adds thousands.
        string type = mutationType == VisualMutationType.Add && element.Type != IntPtr.Zero ? Marshal.PtrToStringBSTR(element.Type) : "";
        Marshal.FreeBSTR(element.Type);
        Marshal.FreeBSTR(element.Name);
        Marshal.FreeBSTR(element.SrcInfo.FileName);
        Marshal.FreeBSTR(element.SrcInfo.Hash);
        try
        {
            if (type == "Taskbar.TaskbarFrame") DockEngine.OnTaskbarFrame(this, element.Handle);
        }
        catch (Exception ex) { Log.Write("OnVisualTreeChange: " + ex); }
        return 0;
    }

    public int OnElementStateChanged(ulong element, int elementState, string context) => 0;

    /// <summary>The live XAML object behind a diagnostics handle, or null.</summary>
    /// <remarks>Explorer's own classes (Taskbar.TaskbarFrame) have no projection, so the object is wrapped as a FrameworkElement.</remarks>
    public Windows.UI.Xaml.FrameworkElement? FromHandle(ulong handle)
    {
        if (_diag == null || _diag.GetIInspectableFromHandle(handle, out var ptr) < 0 || ptr == IntPtr.Zero) return null;
        try { return Windows.UI.Xaml.FrameworkElement.FromAbi(ptr); }
        catch (Exception ex) { Log.Write("FromHandle: " + ex.Message); return null; }
        finally { Marshal.Release(ptr); }
    }

}

internal static class Log
{
    private static readonly string File = Path.Combine(Path.GetTempPath(), "laggy-dock.log");
    private static readonly object Gate = new();

    public static void Write(string text)
    {
        try
        {
            lock (Gate) System.IO.File.AppendAllText(File, $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}");
        }
        catch { }
    }
}
