using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using FinanceTracker.Suggestions;

namespace FinanceTracker.App.Services;

/// <summary>
/// The process with the AI model: this same program without a window. It and the app talk over two pipes nothing else
/// can open, and it ends when the app does, however that happens, as its pipe closes then.
/// </summary>
internal static class ModelProcess
{
    public const string Argument = "--model";

    /// <summary>In the app: starts one. The model isn't loaded yet.</summary>
    public static ModelClient Start()
    {
        var requests = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var replies = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [Argument, requests.GetClientHandleAsString(), replies.GetClientHandleAsString()]) { UseShellExecute = false })!;
        }
        catch (Win32Exception ex)
        {
            requests.Dispose();
            replies.Dispose();
            throw new ModelStoppedException(ex.Message) { HasStarted = false };
        }
        // This side's copies of the other ends: with them open, nothing would tell that the process is gone.
        requests.DisposeLocalCopyOfClientHandle();
        replies.DisposeLocalCopyOfClientHandle();
        var wasEnded = false;
        process.Exited += (_, _) =>
        {
            if (!wasEnded)
                Problems.Log.Note($"AI process ended by itself, code 0x{process.ExitCode:X8}");
        };
        // After the handler, as it can be over already.
        process.EnableRaisingEvents = true;
        return new ModelClient(requests, replies, () =>
        {
            // Its pipe closes a moment before a process that crashed is gone, and how it ended is worth knowing.
            if (process.WaitForExit(TimeSpan.FromMilliseconds(200)))
                return;
            wasEnded = true;
            End(process);
        });
    }

    private static void End(Process process)
    {
        try
        {
            process.Kill();
            // Its files are free once it is gone.
            process.WaitForExit(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It has ended, or is about to.
        }
    }

    /// <summary>In that process.</summary>
    public static int Run(string requests, string replies)
    {
        // Out of the way of the app and everything else on the PC.
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        Task.Run(async () =>
        {
            using var input = new AnonymousPipeClientStream(PipeDirection.In, requests);
            using var output = new AnonymousPipeClientStream(PipeDirection.Out, replies);
            await ModelServer.RunAsync(input, output, new ModelRunner());
        }).GetAwaiter().GetResult();
        // Not by returning, which would wait for what native code still does.
        Process.GetCurrentProcess().Kill();
        return 0;
    }
}
