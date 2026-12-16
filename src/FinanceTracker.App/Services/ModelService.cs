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
    public const string DownloadSize = "2.6 GB";

    private FoundryLocalManager? _manager;
    private IModel? _model;
    private OpenAIChatClient? _chat;
    private (CategoryTree Tree, string Text)? _prompt;

    /// <summary>Downloaded on this PC. Remembered, so finding out doesn't start anything.</summary>
    public bool IsInstalled => AppServices.Workspace.GetLocal("model") == Alias;

    public bool IsOn => IsInstalled && AppServices.Workspace.GetLocal("suggestions") != "off";

    public void SetOn(bool isOn) => AppServices.Workspace.SetLocal("suggestions", isOn ? null : "off");

    /// <param name="progress">Percent, 0 to 100.</param>
    public async Task DownloadAsync(IProgress<double> progress, CancellationToken cancellation)
    {
        var model = await Task.Run(FindModelAsync, cancellation);
        await Task.Run(() => model.DownloadAsync(p => progress.Report(p), cancellation), cancellation);
        AppServices.Workspace.SetLocal("model", Alias);
        SetOn(true);
    }

    public async Task RemoveAsync()
    {
        await UnloadAsync();
        var model = await Task.Run(FindModelAsync);
        await Task.Run(() => model.RemoveFromCacheAsync());
        AppServices.Workspace.SetLocal("model", null);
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
            chat.Settings.MaxTokens = 120;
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
        var catalog = await _manager.GetCatalogAsync();
        return _model = await catalog.GetModelAsync(Alias)
            ?? throw new InvalidOperationException("The model isn't in the catalog any more.");
    }
}

/// <summary>How far categorising has come. Null means there was nothing for the model to do.</summary>
internal sealed record SortProgress(int Done, int Total);

/// <summary>The Suggested step: the user's own history first, then the model for what is left.</summary>
internal static class Sorter
{
    /// <summary>Rows no rule covers and nobody has decided, out of the given ones.</summary>
    public static List<LedgerRow> Open(IEnumerable<string>? onlyIds = null)
    {
        var only = onlyIds?.ToHashSet();
        return AppServices.Workspace.Rows.Where(r => r is { CategoryId: null, IsSplit: false, RuleName: "", IsReviewed: false, Suggestion: null }
            && (only is null || only.Contains(r.Id))).ToList();
    }

    public static async Task RunAsync(IReadOnlyList<LedgerRow> rows, IProgress<SortProgress> progress, CancellationToken cancellation)
    {
        var workspace = AppServices.Workspace;
        var tree = workspace.Tree;
        var history = new HistorySuggester(tree, workspace.Rows);
        var found = new List<(string, Suggestion)>();
        var done = 0;
        try
        {
            var isLoaded = false;
            foreach (var row in rows)
            {
                cancellation.ThrowIfCancellationRequested();
                var suggestion = history.Suggest(row.Tx);
                if (suggestion is not { Confidence: Confidence.High })
                {
                    if (!isLoaded)
                    {
                        await AppServices.Model.LoadAsync(cancellation);
                        isLoaded = true;
                    }
                    // Where the user's own rows point two ways, the model doesn't get to settle it.
                    var answer = await AppServices.Model.SuggestAsync(row.Tx, tree, history.Similar(row.Tx, 12), cancellation);
                    suggestion = suggestion is { Alternatives.Count: > 0 } ? suggestion : answer ?? suggestion;
                }
                if (suggestion is not null)
                    found.Add((row.Id, suggestion));
                progress.Report(new SortProgress(++done, rows.Count));
            }
        }
        finally
        {
            // Stopped half-way keeps what was done.
            workspace.SetSuggestions(found);
            await AppServices.Model.UnloadAsync();
        }
    }
}
