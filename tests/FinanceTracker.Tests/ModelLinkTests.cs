using System.IO.Pipes;
using FinanceTracker.Reporting;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Tests;

/// <summary>The app and the process with the AI model, here two ends of pipes in one process.</summary>
public sealed class ModelLinkTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    private sealed class FakeModel : IModelRunner
    {
        public Func<string, CancellationToken, Task<string?>> Answer { get; set; } = (user, _) => Task.FromResult<string?>("re: " + user);
        public Func<Action<double>, CancellationToken, Task> Download { get; set; } = (_, _) => Task.CompletedTask;

        public Task DownloadAsync(string model, bool onProcessor, Action<double> progress, CancellationToken cancellation) => Download(progress, cancellation);
        public Task<bool> LoadAsync(string model, bool onProcessor, CancellationToken cancellation) => Task.FromResult(model == "small" || onProcessor);
        public Task<string?> AskAsync(string system, string user, CancellationToken cancellation) => Answer(user, cancellation);
        public Task UnloadAsync() => Task.CompletedTask;
    }

    private readonly AnonymousPipeServerStream _requests = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream _replies = new(PipeDirection.In);
    private readonly AnonymousPipeClientStream _serverIn;
    private readonly AnonymousPipeClientStream _serverOut;
    private readonly FakeModel _model = new();
    private readonly ModelClient _client;
    private readonly Task _server;
    private int _kills;

    public ModelLinkTests()
    {
        _serverIn = new AnonymousPipeClientStream(PipeDirection.In, _requests.ClientSafePipeHandle);
        _serverOut = new AnonymousPipeClientStream(PipeDirection.Out, _replies.ClientSafePipeHandle);
        _server = ModelServer.RunAsync(_serverIn, _serverOut, _model);
        _client = new ModelClient(_requests, _replies, Kill, cancelTime: TimeSpan.FromMilliseconds(200));
    }

    // As when a process ends: its ends of the pipes close.
    private void Kill()
    {
        Interlocked.Increment(ref _kills);
        _serverOut.Dispose();
    }

    public void Dispose()
    {
        _client.Dispose();
        _requests.Dispose();
    }

    [Fact]
    public async Task Questions_and_answers_go_across_whatever_is_in_them()
    {
        const string text = "line one\nline \"two\" { } Ünïcödé 💶";
        Assert.Equal("re: " + text, await _client.AskAsync("system", text, Long, default));
        Assert.True(await _client.LoadAsync("small", onProcessor: false, Long, default));
        Assert.False(await _client.LoadAsync("processor only", onProcessor: false, Long, default));
        Assert.True(await _client.LoadAsync("processor only", onProcessor: true, Long, default));
    }

    [Fact]
    public async Task A_question_is_answered_while_a_model_is_downloaded()
    {
        var finish = new TaskCompletionSource();
        _model.Download = async (progress, _) =>
        {
            progress(10);
            await finish.Task;
            progress(100);
        };
        var seen = new List<double>();
        var download = _client.DownloadAsync("small", onProcessor: false, seen.Add, default);
        Assert.Equal("re: a", await _client.AskAsync("", "a", Long, default));
        Assert.False(download.IsCompleted);
        finish.SetResult();
        await download;
        Assert.Equal([10, 100], seen);
    }

    [Fact]
    public async Task An_error_in_the_model_is_told_and_the_process_stays()
    {
        _model.Answer = (_, _) => throw new InvalidOperationException("no memory left");
        var error = await Assert.ThrowsAsync<ModelFailedException>(() => _client.AskAsync("", "a", Long, default));
        Assert.Equal("no memory left", error.Message);
        Assert.False(error.IsUnsupported);
        // A report says where it was in the other process, and as always not what the message is.
        var report = RunLog.Describe(error);
        Assert.Contains("caused by System.InvalidOperationException 0x", report);
        Assert.Contains("ModelLinkTests", report);
        Assert.DoesNotContain("no memory", report);
        Assert.False(_client.HasStopped);
    }

    [Fact]
    public async Task A_graphics_card_that_lacks_what_the_model_needs_is_told_from_other_errors()
    {
        // As a GeForce GTX 1050 Ti says it, also when it is wrapped in another error.
        var error = new InvalidOperationException("shader_helper.cc:401 Program Gather requires f16 but the device does not support it.");
        _model.Answer = (user, _) => throw (user == "a" ? error : new InvalidOperationException("Error during chat completion", error));
        Assert.True((await Assert.ThrowsAsync<ModelFailedException>(() => _client.AskAsync("", "a", Long, default))).IsUnsupported);
        Assert.True((await Assert.ThrowsAsync<ModelFailedException>(() => _client.AskAsync("", "b", Long, default))).IsUnsupported);
    }

    [Fact]
    public async Task A_process_that_ends_fails_what_is_waiting_and_what_comes_after()
    {
        _model.Answer = (_, _) =>
        {
            _serverOut.Dispose();
            return new TaskCompletionSource<string?>().Task;
        };
        await Assert.ThrowsAsync<ModelStoppedException>(() => _client.AskAsync("", "a", Long, default));
        Assert.True(_client.HasStopped);
        await Assert.ThrowsAsync<ModelStoppedException>(() => _client.AskAsync("", "b", Long, default));
    }

    [Fact]
    public async Task One_that_hangs_is_ended()
    {
        _model.Answer = (_, _) => new TaskCompletionSource<string?>().Task;
        var stop = await Assert.ThrowsAsync<ModelStoppedException>(() => _client.AskAsync("", "a", TimeSpan.FromMilliseconds(100), default));
        Assert.True(stop.IsHang);
        Assert.True(_kills > 0);
        Assert.True(_client.HasStopped);
    }

    [Fact]
    public async Task Cancelling_leaves_the_process_when_it_listens()
    {
        _model.Download = (_, cancellation) => Task.Delay(Timeout.Infinite, cancellation);
        using var stop = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _client.DownloadAsync("small", onProcessor: false, _ => { }, stop.Token));
        Assert.False(_client.HasStopped);
        Assert.Equal("re: a", await _client.AskAsync("", "a", Long, default));
    }

    [Fact]
    public async Task Cancelling_ends_the_process_when_it_does_not_listen()
    {
        _model.Answer = (_, _) => new TaskCompletionSource<string?>().Task;
        using var stop = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _client.AskAsync("", "a", Long, stop.Token));
        Assert.True(_client.HasStopped);
    }

    [Fact]
    public async Task One_that_does_not_even_read_the_question_is_ended()
    {
        using var hung = new HungProcess();
        var stop = await Assert.ThrowsAsync<ModelStoppedException>(() => hung.Client.AskAsync("", TooLongForAPipe, TimeSpan.FromMilliseconds(100), default).WaitAsync(Long));
        Assert.True(stop.IsHang);
        Assert.True(hung.Client.HasStopped);
    }

    [Fact]
    public async Task Cancelling_works_when_the_question_is_not_read()
    {
        using var hung = new HungProcess();
        using var stop = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hung.Client.AskAsync("", TooLongForAPipe, Timeout.InfiniteTimeSpan, stop.Token).WaitAsync(Long));
        Assert.True(hung.Client.HasStopped);
    }

    [Fact]
    public async Task A_question_that_cannot_be_sent_stops_the_client_before_anybody_asks_again()
    {
        using var gone = new HungProcess();
        gone.StopReading();
        await Assert.ThrowsAsync<ModelStoppedException>(() => gone.Client.AskAsync("", "a", Long, default));
        Assert.True(gone.Client.HasStopped);
    }

    private static readonly string TooLongForAPipe = new('a', 2_000_000);

    /// <summary>A process that is there but does nothing.</summary>
    private sealed class HungProcess : IDisposable
    {
        private readonly AnonymousPipeServerStream _requests = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _replies = new(PipeDirection.In);
        private readonly AnonymousPipeClientStream _in;
        private readonly AnonymousPipeClientStream _out;

        public HungProcess()
        {
            _in = new AnonymousPipeClientStream(PipeDirection.In, _requests.ClientSafePipeHandle);
            _out = new AnonymousPipeClientStream(PipeDirection.Out, _replies.ClientSafePipeHandle);
            Client = new ModelClient(_requests, _replies, () =>
            {
                _in.Dispose();
                _out.Dispose();
            }, cancelTime: TimeSpan.FromMilliseconds(200));
        }

        public ModelClient Client { get; }

        public void StopReading() => _in.Dispose();

        public void Dispose() => Client.Dispose();
    }

    [Fact]
    public async Task The_process_ends_with_the_app_while_a_cancellation_hangs()
    {
        using var hang = new ManualResetEventSlim();
        _model.Answer = (_, cancellation) =>
        {
            cancellation.Register(hang.Wait);
            return new TaskCompletionSource<string?>().Task;
        };
        using var stop = new CancellationTokenSource(100);
        var asked = _client.AskAsync("", "a", Long, stop.Token);
        await Task.Delay(150);
        _requests.Dispose();
        try
        {
            await _server.WaitAsync(Long);
        }
        finally
        {
            hang.Set();
        }
        await Assert.ThrowsAnyAsync<Exception>(() => asked);
    }

    [Fact]
    public async Task The_process_ends_with_the_app()
    {
        _requests.Dispose();
        await _server.WaitAsync(Long);
    }

    [Fact]
    public async Task What_stops_the_model_once_is_asked_again_and_twice_is_left()
    {
        var retry = new ModelRetry();
        var (asked, told) = (0, 0);
        Assert.Equal("yes", await retry.AskAsync(() => ++asked == 1 ? throw new ModelStoppedException("") : Task.FromResult<string?>("yes"), _ => told++));
        Assert.Equal((2, 1), (asked, told));
        Assert.Null(await retry.AskAsync<string>(() => throw new ModelStoppedException(""), _ => told++));
        Assert.Equal(3, told);
        // The next one is asked, and an answer means that all is well.
        Assert.Equal("yes", await retry.AskAsync(() => Task.FromResult<string?>("yes"), _ => { }));
        Assert.Null(await retry.AskAsync<string>(() => throw new ModelStoppedException(""), _ => { }));
        await Assert.ThrowsAsync<ModelFailedException>(() => retry.AskAsync<string>(() => throw new ModelStoppedException(""), _ => { }));
    }
}
