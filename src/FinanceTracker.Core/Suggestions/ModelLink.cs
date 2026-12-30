using System.Collections.Concurrent;
using System.Text.Json;
using FinanceTracker.Reporting;

namespace FinanceTracker.Suggestions;

/// <summary>The process with the model ended or stopped answering. Another one can be started and asked again.</summary>
public sealed class ModelStoppedException(string message, bool isHang = false) : Exception(message)
{
    /// <summary>It was still there but didn't answer in time.</summary>
    public bool IsHang => isHang;

    /// <summary>False when Windows didn't start it at all, which says nothing about the model.</summary>
    public bool HasStarted { get; init; } = true;
}

/// <summary>The model said no: a download that failed, or one that won't load.</summary>
public sealed class ModelFailedException(string message, string? cause = null, bool isUnsupported = false) : Exception(message)
{
    /// <summary>What it runs on lacks something the model needs, so asking again makes no sense.</summary>
    public bool IsUnsupported => isUnsupported;

    // As WebGPU says it: "Program Gather requires f16 but the device does not support it". Any other error can pass.
    internal static bool SaysUnsupported(Exception error)
    {
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains("device does not support", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>What <see cref="RunLog"/> writes about the error in the other process, for a report.</summary>
    public string? Cause => cause;
}

/// <summary>What the process with the model can do.</summary>
public interface IModelRunner
{
    /// <param name="onProcessor">The version for the processor, and not the one for a graphics card.</param>
    /// <param name="progress">Percent, 0 to 100.</param>
    Task DownloadAsync(string model, bool onProcessor, Action<double> progress, CancellationToken cancellation);

    /// <returns>False when that version isn't downloaded.</returns>
    Task<bool> LoadAsync(string model, bool onProcessor, CancellationToken cancellation);

    Task<string?> AskAsync(string system, string user, CancellationToken cancellation);

    Task UnloadAsync();
}

/// <summary>One line to the process with the model, as JSON.</summary>
internal sealed record ModelRequest(int Id, string What, string? Model = null, string? System = null, string? User = null, bool OnProcessor = false)
{
    public const string Download = "download", Load = "load", Ask = "ask", Unload = "unload", Cancel = "cancel";
}

/// <summary>One line back. A request gets any number of <see cref="Progress"/> and then one of the others.</summary>
/// <param name="IsUsable">False for a model that isn't there to load, and for an error that says this PC can't run it.</param>
internal sealed record ModelReply(int Id, string What, double Percent = 0, string? Text = null, bool IsUsable = true, string? Cause = null)
{
    public const string Progress = "progress", Done = "done", Failed = "failed", Cancelled = "cancelled";
}

/// <summary>
/// The side of the process that has the model. Requests run at the same time, as a model can answer while another one
/// is downloaded.
/// </summary>
public static class ModelServer
{
    /// <summary>Until the other side is gone, whichever way it ended.</summary>
    public static async Task RunAsync(Stream requests, Stream replies, IModelRunner runner)
    {
        using var reader = new StreamReader(requests);
        // Left open, both: what still runs at the end can have something to say, and disposing fails when nobody reads any more.
        var writer = new StreamWriter(replies) { AutoFlush = true };
        var writing = new SemaphoreSlim(1);
        var running = new ConcurrentDictionary<int, CancellationTokenSource>();

        while (await reader.ReadLineAsync() is { } line)
        {
            var request = JsonSerializer.Deserialize(line, Storage.CoreJson.Default.ModelRequest)!;
            if (request.What == ModelRequest.Cancel)
            {
                if (running.TryGetValue(request.Id, out var stop))
                    _ = StopAsync(stop);
                continue;
            }
            var cancellation = running[request.Id] = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                var reply = await AnswerAsync(request, cancellation.Token);
                running.TryRemove(request.Id, out _);
                await SendAsync(reply);
            });
        }

        // Not waited for: native code that hangs on it would keep this side from seeing that the app is gone.
        static async Task StopAsync(CancellationTokenSource stop)
        {
            try
            {
                await stop.CancelAsync();
            }
            catch (AggregateException)
            {
                // Whether it stopped shows in the answer.
            }
        }

        async Task<ModelReply> AnswerAsync(ModelRequest request, CancellationToken cancellation)
        {
            var done = new ModelReply(request.Id, ModelReply.Done);
            try
            {
                switch (request.What)
                {
                    case ModelRequest.Download:
                        var sent = -1.0;
                        await runner.DownloadAsync(request.Model!, request.OnProcessor, percent =>
                        {
                            // Told many times a second, and nobody sees a tenth of a percent.
                            if (percent - sent < 0.5 && percent < 100)
                                return;
                            sent = percent;
                            SendAsync(new ModelReply(request.Id, ModelReply.Progress, percent)).GetAwaiter().GetResult();
                        }, cancellation);
                        return done;
                    case ModelRequest.Load:
                        return done with { IsUsable = await runner.LoadAsync(request.Model!, request.OnProcessor, cancellation) };
                    case ModelRequest.Ask:
                        return done with { Text = await runner.AskAsync(request.System!, request.User!, cancellation) };
                    case ModelRequest.Unload:
                        await runner.UnloadAsync();
                        return done;
                    default:
                        return new ModelReply(request.Id, ModelReply.Failed, Text: $"Unknown request {request.What}.");
                }
            }
            catch (OperationCanceledException)
            {
                return new ModelReply(request.Id, ModelReply.Cancelled);
            }
            catch (Exception ex)
            {
                return new ModelReply(request.Id, ModelReply.Failed, Text: ex.Message, IsUsable: !ModelFailedException.SaysUnsupported(ex), Cause: RunLog.Describe(ex));
            }
        }

        async Task SendAsync(ModelReply reply)
        {
            await writing.WaitAsync();
            try
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(reply, Storage.CoreJson.Default.ModelReply));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The other side is gone, and so is the reason to answer.
            }
            finally
            {
                writing.Release();
            }
        }
    }
}

/// <summary>The app's side. Once it has stopped it stays so: start another process with another one of these.</summary>
public sealed class ModelClient : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly StreamReader _reader;
    private readonly Action _kill;
    private readonly TimeSpan _cancelTime;
    private readonly SemaphoreSlim _writing = new(1);
    private readonly ConcurrentDictionary<int, (TaskCompletionSource<ModelReply> Reply, Action<double>? Progress)> _waiting = [];
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _lastId;

    /// <param name="kill">Ends the process, also when it hangs. Can be called more than once.</param>
    /// <param name="cancelTime">How long something that was cancelled gets to end by itself.</param>
    public ModelClient(Stream requests, Stream replies, Action kill, TimeSpan? cancelTime = null)
    {
        _writer = new StreamWriter(requests) { AutoFlush = true };
        _reader = new StreamReader(replies);
        _kill = kill;
        _cancelTime = cancelTime ?? TimeSpan.FromSeconds(10);
        _ = Task.Run(ReadAsync);
    }

    public bool HasStopped => _ended.Task.IsCompleted;

    public Task DownloadAsync(string model, bool onProcessor, Action<double> progress, CancellationToken cancellation) =>
        // As long as it takes: that depends on the connection, and the user sees how far it is and can stop it.
        SendAsync(new ModelRequest(NextId(), ModelRequest.Download, model, OnProcessor: onProcessor), Timeout.InfiniteTimeSpan, cancellation, progress);

    /// <returns>False when that version isn't downloaded.</returns>
    public async Task<bool> LoadAsync(string model, bool onProcessor, TimeSpan timeout, CancellationToken cancellation) =>
        (await SendAsync(new ModelRequest(NextId(), ModelRequest.Load, model, OnProcessor: onProcessor), timeout, cancellation)).IsUsable;

    public async Task<string?> AskAsync(string system, string user, TimeSpan timeout, CancellationToken cancellation) =>
        (await SendAsync(new ModelRequest(NextId(), ModelRequest.Ask, System: system, User: user), timeout, cancellation)).Text;

    public Task UnloadAsync(TimeSpan timeout) => SendAsync(new ModelRequest(NextId(), ModelRequest.Unload), timeout, default);

    private int NextId() => Interlocked.Increment(ref _lastId);

    private async Task<ModelReply> SendAsync(ModelRequest request, TimeSpan timeout, CancellationToken cancellation, Action<double>? progress = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var answer = new TaskCompletionSource<ModelReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[request.Id] = (answer, progress);
        try
        {
            ModelReply reply;
            try
            {
                // Asking counts too: a process that hangs doesn't read either, and then there is no room for a question.
                reply = await MayBeLeft(ExchangeAsync(request, MayBeLeft(answer.Task))).WaitAsync(timeout, cancellation);
            }
            catch (TimeoutException)
            {
                Dispose();
                throw new ModelStoppedException("The AI model stopped answering.", isHang: true);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                await CancelAsync(request.Id, answer.Task);
                throw;
            }
            return reply.What switch
            {
                ModelReply.Done => reply,
                ModelReply.Cancelled => throw new OperationCanceledException(cancellation),
                _ => throw new ModelFailedException(reply.Text ?? "The AI model failed.", reply.Cause, isUnsupported: !reply.IsUsable),
            };
        }
        finally
        {
            _waiting.TryRemove(request.Id, out _);
        }
    }

    // Nobody waits for it any more once the time is up. That it fails after that is no error to report.
    private static Task<ModelReply> MayBeLeft(Task<ModelReply> task)
    {
        _ = task.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private async Task<ModelReply> ExchangeAsync(ModelRequest request, Task<ModelReply> answer)
    {
        await WriteAsync(request);
        // The process can have ended before this one was among the waiting.
        if (HasStopped)
            throw Stopped();
        return await answer;
    }

    // Native code doesn't always listen, and what comes next must not find it still busy.
    private async Task CancelAsync(int id, Task<ModelReply> answer)
    {
        try
        {
            await MayBeLeft(ExchangeAsync(new ModelRequest(id, ModelRequest.Cancel), answer)).WaitAsync(_cancelTime);
        }
        catch (Exception ex) when (ex is TimeoutException or ModelStoppedException)
        {
            Dispose();
        }
    }

    private async Task WriteAsync(ModelRequest request)
    {
        await _writing.WaitAsync();
        try
        {
            await _writer.WriteLineAsync(JsonSerializer.Serialize(request, Storage.CoreJson.Default.ModelRequest));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // At once, or whoever asks again would ask this one.
            Dispose();
            throw Stopped();
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await _reader.ReadLineAsync() is { } line)
            {
                var reply = JsonSerializer.Deserialize(line, Storage.CoreJson.Default.ModelReply)!;
                if (!_waiting.TryGetValue(reply.Id, out var waiting))
                    continue;
                if (reply.What == ModelReply.Progress)
                    waiting.Progress?.Invoke(reply.Percent);
                else
                    waiting.Reply.TrySetResult(reply);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or JsonException)
        {
            // Half a line is what is left of a process that ended while it wrote.
        }
        _ended.TrySetResult();
        _kill();
        foreach (var (reply, _) in _waiting.Values)
            reply.TrySetException(Stopped());
        _reader.Dispose();
        // What is being written fails now that nobody reads it.
        await _writing.WaitAsync();
        try
        {
            await _writer.DisposeAsync();
        }
        catch (IOException)
        {
            // Nobody reads the other end any more.
        }
        finally
        {
            _writing.Release();
        }
    }

    private static ModelStoppedException Stopped() => new("The AI model stopped unexpectedly.");

    /// <summary>Ends the process, and with it whatever it was doing.</summary>
    public void Dispose()
    {
        _ended.TrySetResult();
        _kill();
    }
}

/// <summary>
/// Asks again when the process with the model stopped. What it stops on twice is left without an answer, as it may be the
/// question that does it, and after a few in a row it is the model or the PC, and asking on makes no sense.
/// </summary>
public sealed class ModelRetry
{
    internal const int StopsAllowed = 4;

    private int _stops;

    /// <param name="ask">Has to start another process when the last one stopped.</param>
    /// <param name="stopped">Told about every stop.</param>
    public async Task<T?> AskAsync<T>(Func<Task<T?>> ask, Action<ModelStoppedException> stopped) where T : class
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var answer = await ask();
                _stops = 0;
                return answer;
            }
            catch (ModelStoppedException ex)
            {
                stopped(ex);
                if (++_stops < StopsAllowed)
                    continue;
                // The next time the user wants suggestions, it gets another chance.
                _stops = 0;
                throw new ModelFailedException("it stopped several times in a row");
            }
        }
        return null;
    }
}
