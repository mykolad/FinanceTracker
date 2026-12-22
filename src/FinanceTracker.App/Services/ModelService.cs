using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Suggestions;

namespace FinanceTracker.App.Services;

/// <summary>A model the user can choose.</summary>
/// <param name="Alias">Its name in Foundry Local's catalog.</param>
/// <param name="DownloadSize">For a graphics card, as the catalog has it.</param>
internal sealed record ModelChoice(string Alias, string Name, string DownloadSize, string Note)
{
    public string Label => $"{Name} · {DownloadSize}";
}

/// <summary>
/// The AI model, run on this PC by Foundry Local in a process of its own (<see cref="ModelProcess"/>): native code that
/// crashes there takes only that process with it, and another one is started. Nothing of it is started until the user
/// has downloaded a model, so an app used with rules only never touches the network for it.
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

    // Loading, unloading and everything else that touches the fields below goes one at a time.
    private readonly SemaphoreSlim _gate = new(1);
    private ModelClient? _process;
    private ModelChoice? _loaded;
    private readonly ModelRetry _retry = new();
    private (CategoryTree Tree, string Text)? _prompt;

    /// <summary>A model is being downloaded or deleted. Only one of the two can go on at a time.</summary>
    public bool IsChangingFiles { get; private set; }

    // Switches that were asked for and haven't ended.
    private int _switches;

    /// <summary>Something is under way that the choice of model, downloading and deleting have to wait for.</summary>
    public bool IsBusy => IsChangingFiles || _switches > 0;

    /// <summary>When a download, a delete or a switch has ended, whichever page started it.</summary>
    public event EventHandler? ModelsChanged;

    internal static string ModelFolder => Path.Combine(AppServices.DataFolder, "model");

    internal static string CacheFolder => Path.Combine(ModelFolder, "cache");

    private static string DeletedFolder => Path.Combine(ModelFolder, "deleted");

    /// <summary>The model to use, downloaded or not.</summary>
    public ModelChoice Chosen => Choices.FirstOrDefault(c => c.Alias == AppServices.Workspace.GetLocal("model")) ?? Choices[0];

    /// <summary>Downloaded on this PC. Remembered, so finding out doesn't start anything.</summary>
    public IReadOnlyList<ModelChoice> Installed
    {
        get
        {
            // Before there was a choice, the one model being downloaded was remembered as the model.
            var aliases = (AppServices.Workspace.GetLocal("models") ?? AppServices.Workspace.GetLocal("model") ?? "").Split(',');
            var marked = Choices.Where(c => aliases.Contains(c.Alias)).ToList();
            // The app can have been closed half-way through deleting one, or its files deleted by hand.
            return marked.Count == 0 ? marked : marked.Where(c => IsOnDisk(c.Alias)).ToList();
        }
    }

    public bool IsInstalled => Installed.Contains(Chosen);

    // Foundry's folders begin with the model's name, and say which hardware the version is for.
    internal static bool IsOnDisk(string alias, string hardware = "")
    {
        try
        {
            return MakerFolders().SelectMany(Directory.GetDirectories).Select(f => Path.GetFileName(f)!)
                .Any(f => f.StartsWith(alias, StringComparison.OrdinalIgnoreCase) && f.Contains(hardware, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing says that it's gone.
            return true;
        }
    }

    /// <summary>Whether the user wants suggestions from a model at all.</summary>
    public bool IsWanted => AppServices.Workspace.GetLocal("suggestions") != "off";

    /// <summary>Whether new work for a model can start: not while the models are being deleted.</summary>
    public bool IsOn => IsWanted && !_isDeleting && IsInstalled;

    private bool _isDeleting;

    public void SetOn(bool isOn)
    {
        AppServices.Workspace.SetLocal("suggestions", isOn ? null : "off");
        if (!isOn)
            AppServices.Sorting.Stop();
    }

    public async Task ChooseAsync(ModelChoice choice)
    {
        _switches++;
        await _gate.WaitAsync();
        try
        {
            if (choice == Chosen)
                return;
            await UnloadNowAsync();
            // Written down first: until now the choice itself could be the only record of what is downloaded.
            SetInstalled(Installed);
            AppServices.Workspace.SetLocal("model", choice.Alias);
            // With one that's there, the sorting goes on. Not waited for here, as it can be waiting for the gate.
            if (!IsInstalled)
                AppServices.Sorting.Stop();
        }
        finally
        {
            _gate.Release();
            _switches--;
            ModelsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // The download belongs to the app, not to a page: leaving the first start or Settings doesn't stop it.
    private CancellationTokenSource? _downloading;
    private Task? _download;

    public bool IsDownloading => _download is not null;

    /// <summary>How far the download is, 0 to 100.</summary>
    public double DownloadPercent { get; private set; }

    /// <summary>Why the last download didn't finish, or null.</summary>
    public string? DownloadProblem { get; private set; }

    /// <summary>As the download goes on, and when it ends.</summary>
    public event EventHandler? DownloadChanged;

    public void CancelDownload() => _downloading?.Cancel();

    /// <summary>Starts downloading the chosen model, or joins the download that is going on. Never throws.</summary>
    public Task DownloadAsync()
    {
#if DEBUG
        if (ClickTest.IsRunning)
            return Task.CompletedTask;
#endif
        if (_download is { } running)
            return running;
        _downloading = new CancellationTokenSource();
        (DownloadPercent, DownloadProblem) = (0, null);
        var download = RunDownloadAsync(_downloading.Token);
        // It can end at once, such as while models are being deleted, and then there is nothing to join.
        _download = download.IsCompleted ? null : download;
        return download;
    }

    private async Task RunDownloadAsync(CancellationToken cancellation)
    {
        try
        {
            await DownloadFilesAsync(new Progress<double>(p =>
            {
                DownloadPercent = p;
                DownloadChanged?.Invoke(this, EventArgs.Empty);
            }), cancellation);
            // Rows imported while it downloaded were left for it: the model looks at them now.
            AppServices.Sorting.Start(Sorter.Open().Select(r => r.Id));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Problems.Log.Note(ex);
            DownloadProblem = "The download didn't finish. Check your connection and try again.";
        }
        finally
        {
            (_download, _downloading) = (null, null);
            DownloadChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <param name="progress">Percent, 0 to 100.</param>
    private Task DownloadFilesAsync(IProgress<double> progress, CancellationToken cancellation) => ChangeFilesAsync(async () =>
    {
        var choice = Chosen;
        ModelClient process;
        await _gate.WaitAsync(cancellation);
        try
        {
            process = Process();
        }
        finally
        {
            _gate.Release();
        }
        try
        {
            await process.DownloadAsync(choice.Alias, progress.Report, cancellation);
        }
        finally
        {
            await _gate.WaitAsync(CancellationToken.None);
            // Nothing else is using it.
            if (_loaded is null)
                await EndProcessAsync();
            _gate.Release();
        }
        SetInstalled([.. Installed, choice]);
        SetOn(true);
    });

    /// <summary>Deletes every downloaded model, and what is left of a download that was stopped. Starts nothing for it.</summary>
    public Task RemoveAllAsync() => ChangeFilesAsync(async () =>
    {
        _isDeleting = true;
        try
        {
            await AppServices.Sorting.StopAsync();
            await DeleteAllAsync();
        }
        finally
        {
            _isDeleting = false;
        }
    });

    private async Task DeleteAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await UnloadNowAsync();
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
    }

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
        RejectLinks();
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

    // A link can lead out of the app's own folder, to models or anything else that isn't its to delete.
    private static void RejectLinks()
    {
        if (MakerFolders().Concat([ModelFolder, CacheFolder, DeletedFolder]).Any(f => Directory.Exists(f) && File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException("The folder with the models is a link to another one.");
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
    {
        RejectLinks();
        // What a link leads to isn't deleted with it.
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        return MakerFolders().Append(DeletedFolder).Where(Directory.Exists).Sum(f => new DirectoryInfo(f).EnumerateFiles("*", options).Sum(file => file.Length));
    });

    private static void SetInstalled(IEnumerable<ModelChoice> choices) =>
        AppServices.Workspace.SetLocal("models", string.Join(',', choices.Select(c => c.Alias).Distinct()));

    /// <summary>Loads the chosen model into memory. Takes some seconds.</summary>
    public async Task LoadAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            await LoadNowAsync(cancellation);
        }
        finally
        {
            _gate.Release();
        }
    }

    // The one that runs, or another one when it has stopped.
    private ModelClient Process()
    {
        if (_process is { HasStopped: false } running)
            return running;
        _loaded = null;
        return _process = ModelProcess.Start();
    }

    private async Task<ModelClient> LoadNowAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // It can have been switched, deleted or turned off while this waited. Read here, as the database
        // isn't for other threads.
        const string cannotRun = "AI is off, or the model isn't downloaded.";
        if (!IsWanted || _isDeleting)
            throw new InvalidOperationException(cannotRun);
        var choice = Chosen;
        var process = Process();
        if (_loaded == choice)
            return process;
        // Looks at the disk, so not for every question.
        if (!IsInstalled)
            throw new InvalidOperationException(cannotRun);
        Problems.Log.Note($"AI model loading: {choice.Alias}");
        // Until it is known, as loading that stops half-way can leave it in memory.
        _loaded = null;
        if (!await process.LoadAsync(choice.Alias, LoadTime, cancellation))
        {
            // So that Settings offers the download again, which then takes the version that does work.
            SetInstalled(Installed.Where(c => c != choice));
            ModelsChanged?.Invoke(this, EventArgs.Empty);
            throw new InvalidOperationException("The downloaded version can't run on this PC. Download the model again in Settings to get one that can.");
        }
        _loaded = choice;
        Problems.Log.Note("AI model ready");
        return process;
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
        _loaded = null;
        if (_process is not { } process)
            return;
        if (IsDownloading && !process.HasStopped)
        {
            // The download goes on in the same process.
            await process.UnloadAsync(LoadTime);
            return;
        }
        await EndProcessAsync();
        Problems.Log.Note("AI model unloaded");
    }

    // Without a process nothing of it is left in memory, and no file is in use.
    private async Task EndProcessAsync()
    {
        if (_process is { } process)
            await Task.Run(process.Dispose);
        _process = null;
    }

    // Generous: without a graphics card an answer takes some 20 seconds, and the first load can download the support for one.
    private static readonly TimeSpan LoadTime = TimeSpan.FromMinutes(5), AnswerTime = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Asks the chosen model, loading it first if it isn't. A switch in Settings waits until the answer is there. Null
    /// when it has none, also when the model stopped twice on this one.
    /// </summary>
    public async Task<Suggestion?> SuggestAsync(Transaction tx, CategoryTree tree, IReadOnlyList<LedgerRow> examples, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            if (_prompt?.Tree != tree)
                _prompt = (tree, ModelPrompt.System(tree));
            var (system, user) = (_prompt!.Value.Text, ModelPrompt.User(tx, tree, examples));
            var answer = await _retry.AskAsync(async () => await (await LoadNowAsync(cancellation)).AskAsync(system, user, AnswerTime, cancellation),
                stop => Problems.Log.Note($"AI model gave no answer: {(stop.IsHang ? "it hung" : "its process ended")}"));
            return answer is null ? null : ModelPrompt.Parse(answer, tx, tree);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>What the chosen model makes of a question about the user's numbers. It sees the names of categories and events, and no payments.</summary>
    public async Task<string?> ReadQuestionAsync(string question, CategoryTree tree, IReadOnlyList<LedgerEvent> events, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            var (system, user) = (QuestionPrompt.System(tree, events), QuestionPrompt.User(question));
            return await _retry.AskAsync(async () => await (await LoadNowAsync(cancellation)).AskAsync(system, user, AnswerTime, cancellation),
                stop => Problems.Log.Note($"AI model gave no answer: {(stop.IsHang ? "it hung" : "its process ended")}"));
        }
        finally
        {
            _gate.Release();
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
        return AppServices.Workspace.Rows.Where(r => r is { CategoryId: null, IsSplit: false, RuleName: "", IsReviewed: false, IsLeftOpen: false, IsPayingBack: false, Suggestion: null }
            && (only is null || only.Contains(r.Id))).ToList();
    }
}
