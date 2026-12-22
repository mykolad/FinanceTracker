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
    /// Runs the model on any maker's graphics card, for a 27 MB download. NVIDIA's own is about three
    /// times faster but takes 2.3 GB. Without either a row takes some 20 seconds on the processor.
    /// </summary>
    private const string GraphicsSupport = "WebGpuExecutionProvider";

    // Finding and loading go one at a time; a download and an answer don't wait for each other.
    private readonly SemaphoreSlim _gate = new(1);
    private FoundryLocalManager? _manager;
    private IModel? _loaded;
    private OpenAIChatClient? _chat;

    public async Task DownloadAsync(string model, Action<double> progress, CancellationToken cancellation)
    {
        IModel found;
        await _gate.WaitAsync(cancellation);
        try
        {
            found = (await FindModelAsync(model, cancellation))!;
        }
        finally
        {
            _gate.Release();
        }
        await found.DownloadAsync(p => progress(p), cancellation);
    }

    public async Task<bool> LoadAsync(string model, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            await UnloadNowAsync();
            if (await FindModelAsync(model, cancellation, isToLoad: true) is not { } found)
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

    /// <param name="isToLoad">It has to be downloaded already, so the version for the processor when that is the one there is.</param>
    /// <returns>Null when it is to be loaded and no version of it that is downloaded can run here.</returns>
    private async Task<IModel?> FindModelAsync(string alias, CancellationToken cancellation, bool isToLoad = false)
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
        // That can be a download, so a model that is there for the processor only is used as it is.
        var hasGraphics = (!isToLoad || ModelService.IsOnDisk(alias, "gpu")) && await AddGraphicsSupportAsync(_manager, cancellation);
        // However that ended: stopped isn't the same as not being able to.
        cancellation.ThrowIfCancellationRequested();
        var catalog = await _manager.GetCatalogAsync(cancellation);
        var model = await catalog.GetModelAsync(alias, cancellation)
            ?? throw new InvalidOperationException("The model isn't in the catalog any more.");
        if (hasGraphics && model.Variants.FirstOrDefault(v => v.Id.Contains("generic-gpu", StringComparison.OrdinalIgnoreCase)) is { } variant)
            model.SelectVariant(variant);
        if (isToLoad && !await model.IsCachedAsync(cancellation))
        {
            foreach (var other in model.Variants)
            {
                if (!await other.IsCachedAsync(cancellation))
                    continue;
                model.SelectVariant(other);
                return model;
            }
            return null;
        }
        return model;
    }

    // Needed at every start; after the first time it is already on the PC.
    private static async Task<bool> AddGraphicsSupportAsync(FoundryLocalManager manager, CancellationToken cancellation)
    {
        try
        {
            return (await manager.DownloadAndRegisterEpsAsync([GraphicsSupport], cancellation)).Success;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No suitable graphics card or driver: the processor still works, only slowly.
            return false;
        }
    }
}
