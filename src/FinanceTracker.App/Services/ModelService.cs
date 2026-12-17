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

    // Loading, unloading and everything else that touches the fields below goes one at a time.
    private readonly SemaphoreSlim _gate = new(1);
    private FoundryLocalManager? _manager;
    private (ModelChoice Choice, IModel Model)? _found;
    private bool _isInMemory;
    private OpenAIChatClient? _chat;
    private (CategoryTree Tree, string Text)? _prompt;

    /// <summary>A model is being downloaded or deleted. Only one of the two can go on at a time.</summary>
    public bool IsChangingFiles { get; private set; }

    /// <summary>When a download, a delete or a switch has ended, whichever page started it.</summary>
    public event EventHandler? ModelsChanged;

    private static string CacheFolder => Path.Combine(AppServices.DataFolder, "model", "cache");

    private static string DeletedFolder => Path.Combine(AppServices.DataFolder, "model", "deleted");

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
        await _gate.WaitAsync();
        try
        {
            if (choice == Chosen)
                return;
            await UnloadNowAsync();
            // Written down first: until now the choice itself could be the only record of what is downloaded.
            SetInstalled(Installed);
            AppServices.Workspace.SetLocal("model", choice.Alias);
        }
        finally
        {
            _gate.Release();
        }
        ModelsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <param name="progress">Percent, 0 to 100.</param>
    public Task DownloadAsync(IProgress<double> progress, CancellationToken cancellation) => ChangeFilesAsync(async () =>
    {
        var choice = Chosen;
        IModel model;
        await _gate.WaitAsync(cancellation);
        try
        {
            model = await Task.Run(() => FindModelAsync(choice), cancellation);
        }
        finally
        {
            _gate.Release();
        }
        await Task.Run(() => model.DownloadAsync(p => progress.Report(p), cancellation), cancellation);
        SetInstalled([.. Installed, choice]);
        SetOn(true);
    });

    /// <summary>Deletes every downloaded model, and what is left of a download that was stopped. Starts nothing for it.</summary>
    public Task RemoveAllAsync() => ChangeFilesAsync(async () =>
    {
        await _gate.WaitAsync();
        try
        {
            await UnloadNowAsync();
            _found = null;
            var (kept, problem) = await Task.Run(SetAside);
            SetInstalled(Installed.Where(c => kept.Any(k => k.StartsWith(c.Alias, StringComparison.OrdinalIgnoreCase))));
            await Task.Run(() =>
            {
                if (Directory.Exists(DeletedFolder))
                    Directory.Delete(DeletedFolder, recursive: true);
            });
            if (problem is not null)
                throw problem;
        }
        finally
        {
            _gate.Release();
        }
    });

    private async Task ChangeFilesAsync(Func<Task> change)
    {
        if (IsChangingFiles)
            throw new InvalidOperationException("A model is being downloaded or deleted already.");
        IsChangingFiles = true;
        try
        {
            await change();
        }
        finally
        {
            IsChangingFiles = false;
            ModelsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // A model is moved out of the way whole before it is deleted. One that is in use can't be moved, and so stays
    // whole and usable.
    private static (List<string> Kept, Exception? Problem) SetAside()
    {
        var kept = new List<string>();
        Exception? problem = null;
        Directory.CreateDirectory(DeletedFolder);
        // Listed before anything moves, so what can't be read stops it while every model is still whole.
        var makers = MakerFolders();
        foreach (var model in makers.SelectMany(Directory.GetDirectories).ToList())
        {
            try
            {
                Directory.Move(model, Path.Combine(DeletedFolder, Guid.NewGuid().ToString("N")));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                kept.Add(Path.GetFileName(model));
                problem = ex;
            }
        }
        foreach (var maker in makers)
        {
            try
            {
                if (Directory.GetDirectories(maker).Length == 0)
                    Directory.Delete(maker, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem ??= ex;
            }
        }
        return (kept, problem);
    }

    // The models are in a folder for each maker. Next to those is a small list of the models there are, which stays.
    // Only a missing folder is an empty one: one that can't be read is an error, or its models would be forgotten.
    private static string[] MakerFolders()
    {
        try
        {
            return Directory.GetDirectories(CacheFolder);
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>What deleting the models would free, in bytes.</summary>
    public static Task<long> SpaceUsedAsync() => Task.Run(() =>
        MakerFolders().Append(DeletedFolder).Where(Directory.Exists).Sum(f => new DirectoryInfo(f).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length)));

    private static void SetInstalled(IEnumerable<ModelChoice> choices) =>
        AppServices.Workspace.SetLocal("models", string.Join(',', choices.Select(c => c.Alias).Distinct()));

    /// <summary>Loads the chosen model into memory. Takes some seconds.</summary>
    public async Task LoadAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            // It can have been switched, deleted or turned off while this waited. Read here, as the database
            // isn't for other threads.
            if (!IsOn)
                throw new InvalidOperationException("AI is off, or the model isn't downloaded.");
            var choice = Chosen;
            if (_chat is not null && _found?.Choice == choice)
                return;
            await UnloadNowAsync();
            await Task.Run(async () =>
            {
                if (_found?.Choice != choice)
                    _found = (choice, await FindModelAsync(choice, isToLoad: true));
                var model = _found!.Value.Model;
                _isInMemory = true;
                await model.LoadAsync(cancellation);
                var chat = await model.GetChatClientAsync(cancellation);
                chat.Settings.Temperature = 0;
                chat.Settings.MaxTokens = 80;
                _chat = chat;
            }, cancellation);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Gives the memory back once a run is over, also when loading stopped half-way.</summary>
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
        if (!_isInMemory || _found is not { Model: var model })
            return;
        await Task.Run(() => model.UnloadAsync());
        _isInMemory = false;
    }

    public async Task<Suggestion?> SuggestAsync(Transaction tx, CategoryTree tree, IReadOnlyList<LedgerRow> examples, CancellationToken cancellation)
    {
        // Unloading waits for the answer, or it would take the model away from under it.
        await _gate.WaitAsync(cancellation);
        try
        {
            return _chat is { } chat ? await AskAsync(chat, tx, tree, examples, cancellation) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Suggestion?> AskAsync(OpenAIChatClient chat, Transaction tx, CategoryTree tree, IReadOnlyList<LedgerRow> examples, CancellationToken cancellation)
    {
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

    /// <param name="isToLoad">It has to be downloaded already, so the version for the processor when that is the one there is.</param>
    private async Task<IModel> FindModelAsync(ModelChoice choice, bool isToLoad = false)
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
        if (isToLoad && !await model.IsCachedAsync())
        {
            foreach (var other in model.Variants)
            {
                if (!await other.IsCachedAsync())
                    continue;
                model.SelectVariant(other);
                break;
            }
        }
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
