using Betalgo.Ranul.OpenAI.ObjectModels.RequestModels;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Suggestions;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinanceTracker.App.Services;

/// <summary>
/// The AI model, run on this PC by Foundry Local. Nothing of it is started until the user has
/// downloaded the model, so an app used with rules only never touches the network for it.
/// </summary>
internal sealed class ModelService : ITransactionClassifier
{
    /// <summary>The model's name in Foundry Local's catalog, and its size there.</summary>
    private const string Alias = "phi-3.5-mini";
    public const string DownloadSize = "2.2 GB";

    /// <summary>
    /// Runs the model on any maker's graphics card, for a 27 MB download. NVIDIA's own is about three
    /// times faster but takes 2.3 GB. Without either a row takes some 20 seconds on the processor.
    /// </summary>
    private const string GraphicsSupport = "WebGpuExecutionProvider";

    // A download started while the model is being removed waits for that, and the other way round.
    private readonly SemaphoreSlim _files = new(1);
    private FoundryLocalManager? _manager;
    private IModel? _model;
    private OpenAIChatClient? _chat;
    private (CategoryTree Tree, string Text)? _prompt;

    /// <summary>Downloaded on this PC. Remembered, so finding out doesn't start anything.</summary>
    public bool IsInstalled => AppServices.Workspace.GetLocal("model") == Alias;

    public bool IsOn => IsInstalled && AppServices.Workspace.GetLocal("suggestions") != "off";

    public void SetOn(bool isOn)
    {
        AppServices.Workspace.SetLocal("suggestions", isOn ? null : "off");
        if (!isOn)
            AppServices.Sorting.Stop();
    }

    /// <param name="progress">Percent, 0 to 100.</param>
    public async Task DownloadAsync(IProgress<double> progress, CancellationToken cancellation)
    {
        await _files.WaitAsync(cancellation);
        try
        {
            var model = await Task.Run(FindModelAsync, cancellation);
            await Task.Run(() => model.DownloadAsync(p => progress.Report(p), cancellation), cancellation);
            AppServices.Workspace.SetLocal("model", Alias);
            SetOn(true);
        }
        finally
        {
            _files.Release();
        }
    }

    public async Task RemoveAsync()
    {
        await _files.WaitAsync();
        try
        {
            // First, so nothing new starts with it while it goes.
            AppServices.Workspace.SetLocal("model", null);
            await AppServices.Sorting.StopAsync();
            await UnloadAsync();
            var model = await Task.Run(FindModelAsync);
            await Task.Run(() => model.RemoveFromCacheAsync());
        }
        catch (Exception)
        {
            AppServices.Workspace.SetLocal("model", Alias);
            throw;
        }
        finally
        {
            _files.Release();
        }
    }

    /// <summary>Loads the model into memory. Takes some seconds.</summary>
    public async Task LoadAsync(CancellationToken cancellation)
    {
        if (_chat is not null)
            return;
        await Task.Run(async () =>
        {
            var model = await FindModelAsync();
            await model.LoadAsync(cancellation);
            var chat = await model.GetChatClientAsync(cancellation);
            chat.Settings.Temperature = 0;
            chat.Settings.MaxTokens = 80;
            _chat = chat;
        }, cancellation);
    }

    /// <summary>Gives the memory back once a run is over.</summary>
    public async Task UnloadAsync()
    {
        _chat = null;
        if (_model is { } model)
            await Task.Run(() => model.UnloadAsync());
    }

    public async Task<Suggestion?> SuggestAsync(Transaction tx, CategoryTree tree, IReadOnlyList<LedgerRow> examples, CancellationToken cancellation)
    {
        if (_chat is not { } chat)
            return null;
        if (_prompt?.Tree != tree)
            _prompt = (tree, ModelPrompt.System(tree));
        var messages = new[]
        {
            new ChatMessage { Role = "system", Content = _prompt!.Value.Text },
            new ChatMessage { Role = "user", Content = ModelPrompt.User(tx, tree, examples) },
        };
        var answer = await Task.Run(() => chat.CompleteChatAsync(messages, cancellation), cancellation);
        return ModelPrompt.Parse(answer.Choices?.FirstOrDefault()?.Message.Content, tx, tree);
    }

    private async Task<IModel> FindModelAsync()
    {
        if (_model is not null)
            return _model;
        if (_manager is null)
        {
            // Everything it writes stays in the app's own folder.
            var folder = Path.Combine(AppServices.DataFolder, "model");
            await FoundryLocalManager.CreateAsync(new Configuration
            {
                AppName = "FinanceTracker",
                AppDataDir = folder,
                ModelCacheDir = Path.Combine(folder, "cache"),
                LogsDir = Path.Combine(folder, "logs"),
                LogLevel = Microsoft.AI.Foundry.Local.LogLevel.Warning,
            }, NullLogger.Instance);
            _manager = FoundryLocalManager.Instance;
        }
        var hasGraphics = await AddGraphicsSupportAsync(_manager);
        var catalog = await _manager.GetCatalogAsync();
        var model = await catalog.GetModelAsync(Alias)
            ?? throw new InvalidOperationException("The model isn't in the catalog any more.");
        if (hasGraphics && model.Variants.FirstOrDefault(v => v.Id.Contains("generic-gpu", StringComparison.OrdinalIgnoreCase)) is { } variant)
            model.SelectVariant(variant);
        return _model = model;
    }

    // Needed at every start; after the first time it is already on the PC.
    private static async Task<bool> AddGraphicsSupportAsync(FoundryLocalManager manager)
    {
        try
        {
            return (await manager.DownloadAndRegisterEpsAsync([GraphicsSupport])).Success;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No suitable graphics card or driver: the processor still works, only slowly.
            return false;
        }
    }
}

/// <summary>Which rows are left for a suggestion.</summary>
internal static class Sorter
{
    /// <summary>Rows no rule covers and nobody has decided, out of the given ones.</summary>
    public static List<LedgerRow> Open(IEnumerable<string>? onlyIds = null)
    {
        var only = onlyIds?.ToHashSet();
        return AppServices.Workspace.Rows.Where(r => r is { CategoryId: null, IsSplit: false, RuleName: "", IsReviewed: false, IsLeftOpen: false, Suggestion: null }
            && (only is null || only.Contains(r.Id))).ToList();
    }
}
