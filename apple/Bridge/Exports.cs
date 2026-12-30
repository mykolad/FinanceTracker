using System.Runtime.InteropServices;

namespace FinanceTracker.Apple;

/// <summary>What Swift sees: one question as JSON, one answer as JSON.</summary>
public static unsafe class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "ob_call")]
    public static byte* Call(byte* request) => (byte*)Marshal.StringToCoTaskMemUTF8(Bridge.Handle(Marshal.PtrToStringUTF8((nint)request) ?? ""));

    [UnmanagedCallersOnly(EntryPoint = "ob_free")]
    public static void Free(byte* answer) => Marshal.FreeCoTaskMem((nint)answer);
}
