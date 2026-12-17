using Betalgo.Ranul.OpenAI.ObjectModels.RequestModels;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Suggestions;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinanceTracker.App.Services;

/// <summary>A model the user can choose.</summary>
/// <param name="Alias">Its name in Foundry Local's catalog.</param>
/// <param name="DownloadSize">For a graphics card, as the catalog has it.</param>
internal sealed record ModelChoice(string Alias, string Name, string DownloadSize, string Note)
{
    public string Label => $"{Name} · {DownloadSize}";
}

/// <summary>
/// The AI model, run on this PC by Foundry Local. Nothing of it is started until the user has
/// downloaded a model, so an app used with rules only never touches the network for it.
/// </summary>
internal sealed class ModelService : ITransactionClassifier
{
    /// <summary>The models that did well enough on a real month, the recommended one first (see ModelPrompt).</summary>
    public static readonly IReadOnlyList<ModelChoice> Choices =
    [
        new("phi-3.5-mini", "Phi-3.5-mini", "2.2 GB", "Recommended: as good as the larger ones in our tests, with the smallest download."),
        new("phi-4-mini", "Phi-4-mini", "3.8 GB", "Answers for almost every merchant, so more of its suggestions are wrong."),
        new("qwen2.5-7b", "Qwen2.5-7B", "5.3 GB", "As good as Phi-3.5-mini in our tests, but slower and larger."),
    ];

    /// <summary>
    /// Runs the model on any maker's graphics card, for a 27 MB download. NVIDIA's own is about three
    /// times faster but takes 2.3 GB. Without either a row takes some 20 seconds on the processor.
    /// </summary>
    private const string GraphicsSupport = "WebGpuExecutionProvider";

    private FoundryLocalManager? _manager;
    private IModel? _model;
    private OpenAIChatClient? _chat;
    private (CategoryTree Tree, string Text)? _prompt;

    private static string CacheFolder => Path.Combine(AppServices.DataFolder, "model", "cache");

    /// <summary>The model to use, downloaded or not.</summary>
    public ModelChoice Chosen => Choices.FirstOrDefault(c => c.Alias == AppServices.Workspace.GetLocal("model")) ?? Choices[0];

    /// <summary>Downloaded on this PC. Remembered, so finding out doesn't start anything.</summary>
    public IReadOnlyList<ModelChoice> Installed
    {
        get
        {
            // Before there was a choice, the one model being downloaded was remembered as the model.
            var aliases = (AppServices.Workspace.GetLocal("models") ?? AppServices.Workspace.GetLocal("model") ?? "").Split(',');
            return Choices.Where(c => aliases.Contains(c.Alias)).ToList();
        }
    }

    public bool IsInstalled => Installed.Contains(Chosen);

    /// <summary>Whether the user wants suggestions from a model at all.</summary>
    public bool IsWanted => AppServices.Workspace.GetLocal("suggestions") != "off";

    public bool IsOn => IsWanted && IsInstalled;

    public void SetOn(bool isOn) => AppServices.Workspace.SetLocal("suggestions", isOn ? null : "off");

    public async Task ChooseAsync(ModelChoice choice)
    {
        if (choice == Chosen)
            return;
        // Written down first: until now the choice itself could be the only record of what is downloaded.
        SetInstalled(Installed);
        AppServices.Workspace.SetLocal("model", choice.Alias);
        await UnloadAsync();
        _model = null;
    }

    /// <param name="progress">Percent, 0 to 100.</param>
    public async Task DownloadAsync(IProgress<double> progress, CancellationToken cancellation)
    {
        var choice = Chosen;
        var model = await Task.Run(() => FindModelAsync(choice), cancellation);
        await Task.Run(() => model.DownloadAsync(p => progress.Report(p), cancellation), cancellation);
        SetInstalled([.. Installed, choice]);
        SetOn(true);
    }

    /// <summary>Deletes every downloaded model, and what is left of a download that was stopped.</summary>
    public async Task RemoveAllAsync()
    {
        await UnloadAsync();
        foreach (var choice in Installed)
        {
            var model = await Task.Run(() => FindModelAsync(choice));
            await Task.Run(() => model.RemoveFromCacheAsync());
            SetInstalled(Installed.Where(c => c != choice));
        }
        _model = null;
        await Task.Run(() =>
        {
            if (Directory.Exists(CacheFolder))
            {
                foreach (var folder in Directory.GetDirectories(CacheFolder))
                    Directory.Delete(folder, recursive: true);
            }
        });
    }

    /// <summary>What the downloaded models take on the disk, in bytes.</summary>
    public static Task<long> SpaceUsedAsync() => Task.Run(() => !Directory.Exists(CacheFolder) ? 0
        : new DirectoryInfo(CacheFolder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));

    private static void SetInstalled(IEnumerable<ModelChoice> choices) =>
        AppServices.Workspace.SetLocal("models", string.Join(',', choices.Select(c => c.Alias).Distinct()));

    /// <summary>Loads the model into memory. Takes some seconds.</summary>
    public async Task LoadAsync(CancellationToken cancellation)
    {
        if (_chat is not null)
            return;
        await Task.Run(async () =>
        {
            var model = _model ??= await FindModelAsync(Chosen);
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

    private async Task<IModel> FindModelAsync(ModelChoice choice)
    {
        if (_manager is null)
        {
            // Everything it writes stays in the app's own folder.
            var folder = Path.Combine(AppServices.DataFolder, "model");
            await FoundryLocalManager.CreateAsync(new Configuration
            {
                AppName = "FinanceTracker",
                AppDataDir = folder,
                ModelCacheDir = CacheFolder,
                LogsDir = Path.Combine(folder, "logs"),
                LogLevel = Microsoft.AI.Foundry.Local.LogLevel.Warning,
            }, NullLogger.Instance);
            _manager = FoundryLocalManager.Instance;
        }
        var hasGraphics = await AddGraphicsSupportAsync(_manager);
        var catalog = await _manager.GetCatalogAsync();
        var model = await catalog.GetModelAsync(choice.Alias)
            ?? throw new InvalidOperationException("The model isn't in the catalog any more.");
        if (hasGraphics && model.Variants.FirstOrDefault(v => v.Id.Contains("generic-gpu", StringComparison.OrdinalIgnoreCase)) is { } variant)
            model.SelectVariant(variant);
        return model;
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

/// <summary>How far categorising has come. Null means there was nothing for the model to do.</summary>
internal sealed record SortProgress(int Done, int Total);

/// <summary>The Suggested step: the user's own history first, then the model for what is left.</summary>
internal static class Sorter
{
    /// <summary>Rows no rule covers and nobody has decided, out of the given ones.</summary>
    public static List<LedgerRow> Open(IEnumerable<string>? onlyIds = null)
    {
        var only = onlyIds?.ToHashSet();
        return AppServices.Workspace.Rows.Where(r => r is { CategoryId: null, IsSplit: false, RuleName: "", IsReviewed: false, IsLeftOpen: false, Suggestion: null }
            && (only is null || only.Contains(r.Id))).ToList();
    }

    public static async Task RunAsync(IReadOnlyList<LedgerRow> rows, IProgress<SortProgress> progress, CancellationToken cancellation)
    {
        var workspace = AppServices.Workspace;
        var tree = workspace.Tree;
        var history = new HistorySuggester(tree, workspace.Rows);
        var found = new List<(string, Suggestion)>();
        // The same merchant gets the same answer, so the model is asked about each only once.
        var answers = new Dictionary<(string, bool), Suggestion?>();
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
                    // Bank wording such as "Mobile payment" names no merchant, so those rows aren't alike.
                    var key = (Merchant.GroupKey(row.Tx), row.Tx.Amount < 0);
                    if (!answers.TryGetValue(key, out var answer))
                    {
                        if (!isLoaded)
                        {
                            await AppServices.Model.LoadAsync(cancellation);
                            isLoaded = true;
                        }
                        answers[key] = answer = await AppServices.Model.SuggestAsync(row.Tx, tree, history.Examples(row.Tx, 24), cancellation);
                    }
                    // Where the user's own rows point two ways, the model doesn't get to settle it.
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
