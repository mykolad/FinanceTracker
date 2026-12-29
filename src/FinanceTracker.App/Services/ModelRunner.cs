using Betalgo.Ranul.OpenAI.ObjectModels.RequestModels;
using FinanceTracker.Suggestions;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinanceTracker.App.Services;

/// <summary>
/// Foundry Local, in the process that is there for it (<see cref="ModelProcess"/>). Neither the database nor the run's log may be used here:
/// both are the app's, and have one writer.
/// </summary>
internal sealed class ModelRunner : IModelRunner
{
    /// <summary>
    /// Runs the model on any maker's graphics card that can calculate with 16-bit numbers (<see cref="GraphicsCheck"/>), for a
    /// 27 MB download. NVIDIA's own is about three times faster but takes 2.3 GB. On the processor a row takes some 20 seconds.
    /// </summary>
    private const string GraphicsSupport = "WebGpuExecutionProvider";

    // Finding and loading go one at a time; a download and an answer don't wait for each other.
    private readonly SemaphoreSlim _gate = new(1);
    private FoundryLocalManager? _manager;
    private IModel? _loaded;
    private OpenAIChatClient? _chat;

    public async Task DownloadAsync(string model, bool onProcessor, Action<double> progress, CancellationToken cancellation)
    {
        IModel found;
        await _gate.WaitAsync(cancellation);
        try
        {
            found = await FindModelAsync(model, onProcessor, cancellation);
        }
        finally
        {
            _gate.Release();
        }
        await found.DownloadAsync(p => progress(p), cancellation);
    }

    public async Task<bool> LoadAsync(string model, bool onProcessor, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            await UnloadNowAsync();
            var found = await FindModelAsync(model, onProcessor, cancellation);
            if (!await found.IsCachedAsync(cancellation))
                return false;
            // Before it is: loading that stops half-way can have it in memory already.
            _loaded = found;
            await found.LoadAsync(cancellation);
            var chat = await found.GetChatClientAsync(cancellation);
            chat.Settings.Temperature = 0;
            chat.Settings.MaxTokens = 80;
            _chat = chat;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> AskAsync(string system, string user, CancellationToken cancellation)
    {
        var chat = _chat ?? throw new InvalidOperationException("No model is loaded.");
        var answer = await chat.CompleteChatAsync([new ChatMessage { Role = "system", Content = system }, new ChatMessage { Role = "user", Content = user }], cancellation);
        return answer.Choices?.FirstOrDefault()?.Message.Content;
    }

    public async Task UnloadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await UnloadNowAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UnloadNowAsync()
    {
        _chat = null;
        if (_loaded is not { } model)
            return;
        await model.UnloadAsync();
        _loaded = null;
    }

    private async Task<IModel> FindModelAsync(string alias, bool onProcessor, CancellationToken cancellation)
    {
        if (_manager is null)
        {
            // Everything it writes stays in the app's own folder.
            var folder = ModelService.ModelFolder;
            await FoundryLocalManager.CreateAsync(new Configuration
            {
                AppName = "OffworldBudget",
                AppDataDir = folder,
                ModelCacheDir = ModelService.CacheFolder,
                LogsDir = Path.Combine(folder, "logs"),
                LogLevel = Microsoft.AI.Foundry.Local.LogLevel.Warning,
            }, NullLogger.Instance);
            _manager = FoundryLocalManager.Instance;
        }
        // Needed at every start; after the first time it is already on the PC. Without it the catalog has only the versions for the processor.
        // Never one of those instead: that is another download of gigabytes, and slow, so the user is told of it first.
        if (!onProcessor && !(await _manager.DownloadAndRegisterEpsAsync([GraphicsSupport], cancellation)).Success)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The support for the graphics card couldn't be started.");
        }
        var catalog = await _manager.GetCatalogAsync(cancellation);
        var model = await catalog.GetModelAsync(alias, cancellation)
            ?? throw new InvalidOperationException("The model isn't in the catalog any more.");
        model.SelectVariant(model.Variants.FirstOrDefault(v => v.Id.Contains(onProcessor ? "generic-cpu" : "generic-gpu", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The model has no version for this PC any more."));
        return model;
    }
}
