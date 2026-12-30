using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Suggestions;

namespace FinanceTracker.App.Services;

/// <summary>A model the user can choose.</summary>
/// <param name="Alias">Its name in Foundry Local's catalog.</param>
/// <param name="GraphicsSize">The download for a graphics card, as the catalog has it.</param>
/// <param name="ProcessorSize">The download for the processor.</param>
internal sealed record ModelChoice(string Alias, string Name, string GraphicsSize, string ProcessorSize, string Note);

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
        new("phi-3.5-mini", "Phi-3.5-mini", "2.2 GB", "2.6 GB", "As good as the larger ones in our tests, with the smallest download."),
        new("phi-4-mini", "Phi-4-mini", "3.8 GB", "4.9 GB", "Answers for almost every merchant, so more of its suggestions are wrong."),
        new("qwen2.5-7b", "Qwen2.5-7B", "5.3 GB", "6.3 GB", "As good as Phi-3.5-mini in our tests, but slower and larger."),
    ];

    // Loading, unloading and everything else that touches the fields below goes one at a time.
    private readonly SemaphoreSlim _gate = new(1);
    private ModelClient? _process;
    private ModelVersion? _loaded;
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

    // What Windows says of the graphics cards, and which ones they are. Asked once, as that takes a moment.
    private readonly Lazy<Task<(GraphicsSupport Support, string Cards)>> _graphics = new(() => Task.Run(() =>
        (GraphicsCheck.Look(Problems.Log.Note), $"{typeof(ModelService).Assembly.GetName().Version}; {string.Join("; ", Problems.GraphicsCards())}")));

    /// <summary>Asks Windows about the graphics cards in the background, so that no page has to wait for it.</summary>
    public void LookAtGraphics() => _ = _graphics.Value;

    // A card can also fail at the first question, whatever Windows said. That holds until the card, its driver or the app is another one.
    private bool HasFailedOnGraphics => AppServices.Workspace.GetLocal("graphicsFailed") == _graphics.Value.Result.Cards;

    /// <summary>The graphics card can't run a model, or there is none, so it is the slow version for the processor here.</summary>
    public bool UsesProcessor => _graphics.Value.Result.Support is GraphicsSupport.TooOld or GraphicsSupport.None || HasFailedOnGraphics;

    /// <summary>Not even the processor can run it. Only until the app is closed: why it stopped can have passed by then.</summary>
    public bool CannotRun { get; private set; }

    public const string CannotRunText = "The AI model can't run on this PC. Your rules and past choices still sort payments.";

    /// <summary>What the user has to know before a download and in Settings, or null.</summary>
    public string? Warning => CannotRun ? CannotRunText
        : !UsesProcessor ? null
        : (_graphics.Value.Result.Support == GraphicsSupport.None ? "This PC has no GPU that can run the AI model" : "This PC's GPU can't run the AI model")
            + ", so it runs on the CPU. That's slow, often up to a minute per merchant, but it works in the background.";

    /// <summary>The one for the graphics card was downloaded, and turned out not to run here.</summary>
    public bool HasOnlyGraphicsVersion => UsesProcessor && !CannotRun && !IsInstalled && Installed.Contains(Chosen);

    /// <summary>What downloading it takes on this PC.</summary>
    public string SizeOf(ModelChoice choice) => UsesProcessor ? choice.ProcessorSize : choice.GraphicsSize;

    /// <summary>The models as the setup lists them, in the order of <see cref="Choices"/>.</summary>
    public IReadOnlyList<string> Names => Choices.Select(c => $"{c.Name}{(c == Choices[0] ? " (recommended)" : "")} · {SizeOf(c)}").ToList();

    /// <summary>A model as it is downloaded: for a graphics card, or for the processor.</summary>
    private sealed record ModelVersion(ModelChoice Model, bool OnProcessor)
    {
        public string Key => Model.Alias + (OnProcessor ? "@cpu" : "");

        // Foundry's folders begin with the model's name, and say which hardware the version is for.
        public bool IsIn(string folder) => folder.StartsWith(Model.Alias, StringComparison.OrdinalIgnoreCase)
            && folder.Contains(OnProcessor ? "cpu" : "gpu", StringComparison.OrdinalIgnoreCase);
    }

    // The one that runs on this PC.
    private ModelVersion Version => new(Chosen, UsesProcessor);

    /// <summary>Downloaded on this PC, whether or not that version runs here.</summary>
    public IReadOnlyList<ModelChoice> Installed => InstalledVersions.Select(v => v.Model).Distinct().ToList();

    // Remembered, so finding out doesn't start anything.
    private List<ModelVersion> InstalledVersions
    {
        get
        {
            // Before there was a choice, the one model being downloaded was remembered as the model.
            var keys = (AppServices.Workspace.GetLocal("models") ?? AppServices.Workspace.GetLocal("model") ?? "").Split(',');
            var marked = Choices.SelectMany(c => new ModelVersion[] { new(c, false), new(c, true) }).Where(v => keys.Contains(v.Key)).ToList();
            // The app can have been closed half-way through deleting one, or its files deleted by hand.
            return marked.Count == 0 ? marked : marked.Where(IsOnDisk).ToList();
        }
    }

    public bool IsInstalled => InstalledVersions.Contains(Version);

    /// <summary>Downloaded in the version that runs on this PC.</summary>
    public bool CanUse(ModelChoice choice) => InstalledVersions.Contains(new ModelVersion(choice, UsesProcessor));

    private static bool IsOnDisk(ModelVersion version)
    {
        try
        {
            return MakerFolders().SelectMany(Directory.GetDirectories).Any(f => version.IsIn(Path.GetFileName(f)));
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
    public bool IsOn => IsWanted && !_isDeleting && !CannotRun && IsInstalled;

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
            SetInstalled(InstalledVersions);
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

    /// <summary>Everything has come in, and the model gets its first question.</summary>
    public bool IsTryingOut { get; private set; }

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
        if (CannotRun)
            return Task.CompletedTask;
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
        var version = Version;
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
            await process.DownloadAsync(version.Model.Alias, version.OnProcessor, progress.Report, cancellation);
        }
        finally
        {
            await _gate.WaitAsync(CancellationToken.None);
            // Nothing else is using it.
            if (_loaded is null)
                await EndProcessAsync();
            _gate.Release();
        }
        SetInstalled([.. InstalledVersions, version]);
        SetOn(true);
        await TryOutAsync(cancellation);
    });

    // One short question right after the download, so that the user hears at once when this PC can't run it.
    private async Task TryOutAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            IsTryingOut = true;
            DownloadChanged?.Invoke(this, EventArgs.Empty);
            try
            {
                await AskNowAsync("Answer in one word.", "Say yes.", cancellation);
            }
            catch (ModelStoppedException ex) when (!ex.IsHang)
            {
                // Once can be anything.
                await AskNowAsync("Answer in one word.", "Say yes.", cancellation);
            }
        }
        catch (ModelStoppedException ex) when (ex is { IsHang: false, HasStarted: true } && UsesProcessor)
        {
            // Such as a processor without the instructions it needs, which takes the process down.
            Problems.Log.Note(ex);
            CannotRun = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // What can pass is no reason to turn anything off: it is told when there is something to suggest.
            Problems.Log.Note(ex);
        }
        finally
        {
            _loaded = null;
            await EndProcessAsync();
            IsTryingOut = false;
            _gate.Release();
        }
    }

    /// <summary>Deletes every downloaded model, and what is left of a download that was stopped. Starts nothing for it.</summary>
    public Task RemoveAllAsync() => RemoveAsync(_ => true);

    /// <summary>Deletes one model, for whichever hardware it is, or without one what is left of downloads that were stopped.</summary>
    public Task RemoveAsync(ModelChoice? choice)
    {
        var installed = InstalledVersions;
        return RemoveAsync(folder => choice is not null ? IsOf(choice, folder) : !installed.Any(v => v.IsIn(folder)));
    }

    private async Task RemoveAsync(Func<string, bool> isGone)
    {
        await ChangeFilesAsync(async () =>
        {
            _isDeleting = true;
            try
            {
                await AppServices.Sorting.StopAsync();
                await DeleteAsync(isGone);
            }
            finally
            {
                _isDeleting = false;
            }
        });
        // It was only stopped while another one was deleted.
        if (IsOn)
            AppServices.Sorting.Start(Sorter.Open().Select(r => r.Id));
    }

    private static bool IsOf(ModelChoice choice, string folder) => folder.StartsWith(choice.Alias, StringComparison.OrdinalIgnoreCase);

    private async Task DeleteAsync(Func<string, bool> isGone)
    {
        await _gate.WaitAsync();
        try
        {
            await UnloadNowAsync();
            var (kept, problem) = await Task.Run(() => SetAside(isGone));
            SetInstalled(InstalledVersions.Where(v => kept.Any(v.IsIn)));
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
    private static (List<string> Kept, Exception? Problem) SetAside(Func<string, bool> isGone)
    {
        var kept = new List<string>();
        Exception? problem = null;
        RejectLinks();
        Directory.CreateDirectory(DeletedFolder);
        // Listed before anything moves, so what can't be read stops it while every model is still whole.
        var makers = MakerFolders();
        foreach (var model in makers.SelectMany(Directory.GetDirectories).ToList())
        {
            if (!isGone(Path.GetFileName(model)))
            {
                kept.Add(Path.GetFileName(model));
                continue;
            }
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

    /// <summary>What deleting each downloaded model would free, in bytes, and what is left of downloads that were stopped.</summary>
    public Task<(IReadOnlyDictionary<ModelChoice, long> Models, long Left)> SpaceUsedAsync()
    {
        // Read here, as the database isn't for other threads.
        var installed = Installed;
        return Task.Run(() =>
        {
            RejectLinks();
            // What a link leads to isn't deleted with it.
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
            long Size(IEnumerable<string> folders) => folders.Where(Directory.Exists).Sum(f => new DirectoryInfo(f).EnumerateFiles("*", options).Sum(file => file.Length));
            var folders = MakerFolders().SelectMany(Directory.GetDirectories).ToList();
            IReadOnlyDictionary<ModelChoice, long> models = installed.ToDictionary(c => c, c => Size(folders.Where(f => IsOf(c, Path.GetFileName(f)))));
            return (models, Size(MakerFolders().Append(DeletedFolder)) - models.Values.Sum());
        });
    }

    private static void SetInstalled(IEnumerable<ModelVersion> versions) =>
        AppServices.Workspace.SetLocal("models", string.Join(',', versions.Select(v => v.Key).Distinct()));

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
        if (!IsWanted || _isDeleting || CannotRun)
            throw new InvalidOperationException(cannotRun);
        var version = Version;
        var process = Process();
        if (_loaded == version)
            return process;
        // Looks at the disk, so not for every question.
        if (!IsInstalled)
            throw new InvalidOperationException(cannotRun);
        Problems.Log.Note($"AI model loading: {version.Key}, graphics card: {_graphics.Value.Result.Support}");
        // Until it is known, as loading that stops half-way can leave it in memory.
        _loaded = null;
        if (!await process.LoadAsync(version.Model.Alias, version.OnProcessor, LoadTime, cancellation))
        {
            // So that Settings offers the download again.
            SetInstalled(InstalledVersions.Where(v => v != version));
            ModelsChanged?.Invoke(this, EventArgs.Empty);
            throw new InvalidOperationException("The model isn't complete on this PC. Download it again in Settings.");
        }
        _loaded = version;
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

    // Generous: the first load can download the support for a graphics card. On the processor an answer takes some 20 seconds, and on an old one minutes.
    private static readonly TimeSpan LoadTime = TimeSpan.FromMinutes(5), AnswerTime = TimeSpan.FromMinutes(3), ProcessorAnswerTime = TimeSpan.FromMinutes(10);

    // Only while this has the gate.
    private async Task<string?> AskNowAsync(string system, string user, CancellationToken cancellation)
    {
        try
        {
            return await (await LoadNowAsync(cancellation)).AskAsync(system, user, UsesProcessor ? ProcessorAnswerTime : AnswerTime, cancellation);
        }
        catch (ModelFailedException ex) when (ex.IsUnsupported)
        {
            var wasOnProcessor = UsesProcessor;
            if (wasOnProcessor)
                CannotRun = true;
            else
                AppServices.Workspace.SetLocal("graphicsFailed", _graphics.Value.Result.Cards);
            Problems.Log.Note(wasOnProcessor ? "AI model can't run on the processor" : "AI model can't run on the graphics card");
            await UnloadNowAsync();
            ModelsChanged?.Invoke(this, EventArgs.Empty);
            throw new ModelFailedException(wasOnProcessor ? "this PC can't run it" : "the GPU can't run it, but Settings has a slower version for the CPU", ex.Cause);
        }
    }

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
            var answer = await _retry.AskAsync(() => AskNowAsync(system, user, cancellation),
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
            return await _retry.AskAsync(() => AskNowAsync(system, user, cancellation),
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
