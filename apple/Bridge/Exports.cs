using System.Runtime.InteropServices;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <summary>What Swift sees: one question as JSON, one answer as JSON.</summary>
public static unsafe class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "ob_call")]
    public static byte* Call(byte* request) => (byte*)Marshal.StringToCoTaskMemUTF8(Bridge.Handle(Marshal.PtrToStringUTF8((nint)request) ?? ""));

    /// <summary>How files in the sync folder are changed: the file, whether it goes, and the work with what it needs. It says whether the work was done.</summary>
    [UnmanagedCallersOnly(EntryPoint = "ob_coordinate")]
    public static void Coordinate(delegate* unmanaged<byte*, byte, delegate* unmanaged<nint, void>, nint, byte> change) => SharedFiles.Coordinate = (path, isDelete, work) =>
    {
        var name = Marshal.StringToCoTaskMemUTF8(path);
        var kept = GCHandle.Alloc(work);
        try
        {
            return change((byte*)name, isDelete ? (byte)1 : (byte)0, &Work, GCHandle.ToIntPtr(kept)) != 0;
        }
        finally
        {
            kept.Free();
            Marshal.FreeCoTaskMem(name);
        }
    };

    [UnmanagedCallersOnly]
    private static void Work(nint work) => ((Action)GCHandle.FromIntPtr(work).Target!)();

    [UnmanagedCallersOnly(EntryPoint = "ob_free")]
    public static void Free(byte* answer) => Marshal.FreeCoTaskMem((nint)answer);
}
