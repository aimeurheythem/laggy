using System.Runtime.InteropServices;

namespace Laggy.Dock;

// Declarations from xamlom.h (Windows SDK). Strings are BSTRs owned by the receiver.

[StructLayout(LayoutKind.Sequential)]
public struct ParentChildRelation
{
    public ulong Parent;
    public ulong Child;
    public uint ChildIndex;
}

[StructLayout(LayoutKind.Sequential)]
public struct SourceInfo
{
    public IntPtr FileName;
    public uint LineNumber;
    public uint ColumnNumber;
    public uint CharPosition;
    public IntPtr Hash;
}

[StructLayout(LayoutKind.Sequential)]
public struct VisualElement
{
    public ulong Handle;
    public SourceInfo SrcInfo;
    public IntPtr Type;
    public IntPtr Name;
    public uint NumChildren;
}

public enum VisualMutationType { Add = 0, Remove = 1 }

[ComImport, Guid("AA7A8931-80E4-4FEC-8F3B-553F87B4966E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVisualTreeServiceCallback
{
    [PreserveSig] int OnVisualTreeChange(ParentChildRelation relation, VisualElement element, VisualMutationType mutationType);
}

[ComImport, Guid("BAD9EB88-AE77-4397-B948-5FA2DB0A19EA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVisualTreeServiceCallback2 : IVisualTreeServiceCallback
{
    [PreserveSig] new int OnVisualTreeChange(ParentChildRelation relation, VisualElement element, VisualMutationType mutationType);
    [PreserveSig] int OnElementStateChanged(ulong element, int elementState, [MarshalAs(UnmanagedType.LPWStr)] string context);
}

[ComImport, Guid("A593B11A-D17F-48BB-8F66-83910731C8A5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVisualTreeService
{
    [PreserveSig] int AdviseVisualTreeChange(IVisualTreeServiceCallback callback);
    [PreserveSig] int UnadviseVisualTreeChange(IVisualTreeServiceCallback callback);
}

[ComImport, Guid("18C9E2B6-3F43-4116-9F2B-FF935D7770D2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IXamlDiagnostics
{
    [PreserveSig] int GetDispatcher(out IntPtr dispatcher);
    [PreserveSig] int GetUiLayer(out IntPtr layer);
    [PreserveSig] int GetApplication(out IntPtr application);
    [PreserveSig] int GetIInspectableFromHandle(ulong handle, out IntPtr inspectable);
    [PreserveSig] int GetHandleFromIInspectable(IntPtr inspectable, out ulong handle);
}

[ComImport, Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IObjectWithSite
{
    [PreserveSig] int SetSite([MarshalAs(UnmanagedType.IUnknown)] object? site);
    [PreserveSig] int GetSite(ref Guid riid, out IntPtr site);
}
