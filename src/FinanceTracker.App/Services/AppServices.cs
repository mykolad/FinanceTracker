using System.Globalization;
using System.Security.Cryptography;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Dispatching;

namespace FinanceTracker.App.Services;

/// <summary>What every page shares: the data, the month being looked at, and this session's imports.</summary>
internal static class AppServices
{
    /// <summary>What people know the app as, and what its folders are called.</summary>
    public const string Name = "Offworld Budget";

    /// <summary>The data is this PC's, in the folder for the data of apps. FINANCETRACKER_DATA_FOLDER puts the data elsewhere, to try things out without touching the real thing.</summary>
    public static string DataFolder { get; } = Directory.CreateDirectory(Path.GetFullPath(
        Environment.GetEnvironmentVariable("FINANCETRACKER_DATA_FOLDER") is { Length: > 0 } folder ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name))).FullName;

    /// <summary>What is of one data folder only, such as the running app, goes by this.</summary>
    public static string FolderKey { get; } = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(DataFolder.ToUpperInvariant())))[..16];

    // Opened on first use, not with this class: a second launch reads DataFolder to find the running
    // app, and must not touch its database.
    private static readonly Lazy<DataFile> OpenDataFile = new(() => new DataFile(DataFolder)
    {
        Protect = key => ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser),
        Unprotect = key => ProtectedData.Unprotect(key, null, DataProtectionScope.CurrentUser),
    });

    /// <summary>The database, which can be encrypted. The workspace opens only once <see cref="DataFile.IsOpen"/>.</summary>
    public static DataFile DataFile => OpenDataFile.Value;

    private static readonly Lazy<Workspace> OpenWorkspace = new(() =>
    {
        var workspace = new Workspace(DataFile.Open());
        // Windows encrypts the key to the sync folder for this account on this PC. A copy of the database elsewhere can't open the folder.
        workspace.Sync.Protect = key => ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser);
        workspace.Sync.Unprotect = key => ProtectedData.Unprotect(key, null, DataProtectionScope.CurrentUser);
        workspace.EmptyRemovedFiles();
        workspace.DeleteOldSnapshots();
        return workspace;
    });

    public static Workspace Workspace => OpenWorkspace.Value;

    public static SyncService Sync { get; } = new();

    public static ModelService Model { get; } = new();

    public static BackgroundSorter Sorting { get; } = new();

    /// <summary>The files on the Import screen. They stay there until the list is cleared.</summary>
    public static List<ImportedFile> ImportSession { get; } = [];

    /// <summary>The files that came in were opened for review. They are only still listed to show how the AI gets on, and go before the next ones come in.</summary>
    public static bool IsImportReviewed { get; set; }

    private static YearMonth? _month;

    /// <summary>The month Review and Summary show: the newest with data until the user picks another.</summary>
    public static YearMonth Month
    {
        get => _month ?? Workspace.Months.Cast<YearMonth?>().FirstOrDefault() ?? YearMonth.Of(DateOnly.FromDateTime(DateTime.Today));
        set => _month = value;
    }

    /// <summary>Transactions, Summary and the page about the two show the whole year that <see cref="Month"/> is in. The same on all three, until the app is closed.</summary>
    public static bool IsYear { get; set; }

    /// <summary>The data was replaced, so nothing of before is shown any more.</summary>
    public static void ForgetShown()
    {
        Sorting.Stop();
        ImportSession.Clear();
        (IsImportReviewed, IsYear, _month) = (false, false, null);
    }

    /// <summary>Documents\Offworld Budget, where exports go.</summary>
    public static string ExportFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Name);
}

/// <summary>Amounts the way Windows is set to write them.</summary>
internal static class Money
{
    private static readonly Dictionary<string, string> Symbols = new()
    {
        ["EUR"] = "€", ["USD"] = "$", ["GBP"] = "£", ["PLN"] = "zł", ["SEK"] = "kr", ["NOK"] = "kr", ["DKK"] = "kr", ["CHF"] = "CHF", ["UAH"] = "₴", ["CZK"] = "Kč",
    };

    /// <summary>To choose from where no statement says it yet: those with a sign of their own here first, then every other one Windows knows.</summary>
    public static IReadOnlyList<string> Currencies => [.. Symbols.Keys.Union(CultureInfo.GetCultures(CultureTypes.SpecificCultures).Select(c => new RegionInfo(c.Name).ISOCurrencySymbol)
        .Where(c => c.Length == 3 && c.All(char.IsAsciiLetterUpper)).Order(StringComparer.Ordinal))];

    /// <summary>The currency of the totals, or before the first statement the one Windows is set to.</summary>
    public static string Expected => AppServices.Workspace.HasBaseCurrency || RegionInfo.CurrentRegion.ISOCurrencySymbol is not { Length: 3 } own || !Currencies.Contains(own) ? AppServices.Workspace.BaseCurrency : own;

    public static string Format(decimal amount, string currency, int decimals = 2)
    {
        var format = (NumberFormatInfo)CultureInfo.CurrentCulture.NumberFormat.Clone();
        format.CurrencySymbol = Symbols.GetValueOrDefault(currency, currency);
        format.CurrencyDecimalDigits = decimals;
        // A code such as CHF needs a space where a symbol doesn't: "n $" for "$n", "$ n" for "$n".
        if (format.CurrencySymbol.Length > 2)
        {
            format.CurrencyPositivePattern = format.CurrencyPositivePattern switch { 0 => 2, 1 => 3, var p => p };
            format.CurrencyNegativePattern = format.CurrencyPositivePattern == 2 ? 9 : 8;
        }
        // A minus sign rather than the brackets some regions default to for currency.
        if (format.CurrencyNegativePattern is 0 or 4 or 14 or 15)
            format.CurrencyNegativePattern = format.CurrencyPositivePattern switch { 0 => 1, 1 => 5, 2 => 9, _ => 8 };
        return amount.ToString("C", format);
    }

    /// <summary>With a plus sign on money that comes in.</summary>
    public static string Signed(decimal amount, string currency) => (amount > 0 ? "+" : "") + Format(amount, currency);

    /// <summary>In the currency the totals are in.</summary>
    public static string Base(decimal amount) => Format(amount, AppServices.Workspace.BaseCurrency);

    /// <summary>Spending, which is shown without a sign. What came back has a plus.</summary>
    public static string Spent(decimal amount) => amount < 0 ? "+" + Base(-amount) : Base(amount);

    /// <summary>Without cents, for the scale of a chart.</summary>
    public static string Whole(decimal amount) => Format(amount, AppServices.Workspace.BaseCurrency, decimals: 0);

    public static string ForBox(decimal amount) => amount.ToString("0.00", CultureInfo.CurrentCulture);

    public static bool TryParse(string text, out decimal amount) =>
        decimal.TryParse(text.Replace('−', '-'), NumberStyles.Number, CultureInfo.CurrentCulture, out amount);
}

/// <summary>Keeps the sync folder and this PC in step: after edits, when OneDrive brings files, and every few minutes.</summary>
/// <remarks>Windows doesn't tell of every file that OneDrive brings, so the folder is looked at too, and one that can't be read yet is tried again soon.</remarks>
internal sealed class SyncService
{
    private DispatcherQueueTimer? _soon;
    private DispatcherQueueTimer? _regular;
    private DispatcherQueueTimer? _look;
    private DispatcherQueueTimer? _again;
    private FileSystemWatcher? _watcher;
    private bool _isRunning;
    private bool _hasFinished;
    private bool _isLooking;
    private int _tries;
    // The files that the last sync saw. Null until there was one with this folder.
    private IReadOnlySet<string>? _seen;
    private Task _running = Task.CompletedTask;

    /// <summary>Why changes aren't getting across, or null when all is well.</summary>
    public string? Waiting { get; private set; }

    public DateTimeOffset? LastSynced { get; private set; }

    public bool IsRunning => _isRunning;

    public event EventHandler? StatusChanged;

    public void Start()
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        // Waits for a pause in the edits, so a burst of them makes one file rather than twenty.
        _soon = queue.CreateTimer();
        _soon.Interval = TimeSpan.FromSeconds(5);
        _soon.IsRepeating = false;
        _soon.Tick += async (_, _) => await SyncAsync();
        _regular = queue.CreateTimer();
        _regular.Interval = TimeSpan.FromMinutes(5);
        _regular.Tick += async (_, _) => await SyncAsync();
        _regular.Start();
        _look = queue.CreateTimer();
        _look.Interval = TimeSpan.FromSeconds(15);
        _look.Tick += async (_, _) => await LookAsync();
        _look.Start();
        _again = queue.CreateTimer();
        _again.IsRepeating = false;
        _again.Tick += async (_, _) => await SyncAsync();
        AppServices.Workspace.Changed += (_, _) => Soon();
        FolderChanged();
    }

    public void Soon()
    {
        if (AppServices.Workspace.Sync.Path is not null)
            _soon?.Start();
    }

    public void FolderChanged()
    {
        _watcher?.Dispose();
        _watcher = null;
        Waiting = null;
        _seen = null;
        _tries = 0;
        if (AppServices.Workspace.Sync.Path is { } folder && Directory.Exists(folder))
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            _watcher = new FileSystemWatcher(folder) { Filters = { "*.jsonl", "*.json" }, IncludeSubdirectories = true };
            _watcher.Created += (_, _) => queue.Later(Soon);
            _watcher.Changed += (_, _) => queue.Later(Soon);
            _watcher.Renamed += (_, _) => queue.Later(Soon);
            _watcher.EnableRaisingEvents = true;
        }
        _ = SyncAsync();
    }

    // For files that the watcher said nothing about.
    private async Task LookAsync()
    {
        if (_hasFinished || IsHeld || _isRunning || _isLooking || _seen is not { } seen || AppServices.Workspace.Sync.Path is not { } folder)
            return;
        _isLooking = true;
        try
        {
            // Another folder can have been chosen, or a sync have begun, while it looked.
            if (!await Task.Run(() => SyncFolder.HasNews(folder, seen)) || _hasFinished || _isRunning || _seen != seen)
                return;
        }
        finally
        {
            _isLooking = false;
        }
        Problems.Log.Note("Sync: new files found by looking");
        await SyncAsync();
    }

    // A file can be in the folder before OneDrive can hand it over, and nothing says when it can. Less and less often, as one can stay
    // unreadable, and then the regular round is enough.
    private void TryAgainSoon()
    {
        if (Waiting is null)
        {
            _tries = 0;
            _again?.Stop();
        }
        else if (_again is not null && _tries < 5)
        {
            _again.Interval = TimeSpan.FromSeconds(10 << _tries++);
            _again.Start();
        }
    }

    /// <summary>While the folder is about to be encrypted, nothing goes there the old way.</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>While something is changed that Cancel can still take back. Nothing goes to the user's other PCs until then, nor does anything come in.</summary>
    public bool IsHeld
    {
        get => _released is not null;
        set
        {
            if (value)
            {
                _released ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else if (_released is { } released)
            {
                _released = null;
                released.SetResult();
                Soon();
            }
        }
    }

    // Done once it is no longer held.
    private TaskCompletionSource? _released;

    /// <summary>One that begins now, and not the end of one that began before something changed.</summary>
    public async Task SyncNowAsync()
    {
        while (_isRunning)
            await _running;
        await SyncAsync();
    }

    /// <summary>Until nothing is being done to the folder. Wait for it before choosing another one, or a note about the encryption ends up in a folder that is no longer used.</summary>
    public async Task IdleAsync()
    {
        while (_isRunning)
            await _running;
    }

    /// <summary>Puts a note about the encryption in the folder, in the background and never at the same time as a sync.</summary>
    /// <param name="prepare">On this thread once it is its turn. Null when there is nothing to do any more.</param>
    public async Task<bool> AloneAsync(Func<SealJob?> prepare)
    {
        await IdleAsync();
        if (prepare() is not { } job)
            return false;
        _isRunning = true;
        var done = new TaskCompletionSource();
        _running = done.Task;
        try
        {
            await Task.Run(job.Run);
            return AppServices.Workspace.Sync.Finish(job);
        }
        catch
        {
            AppServices.Workspace.Sync.Finish(job);
            throw;
        }
        finally
        {
            _isRunning = false;
            done.SetResult();
        }
    }

    public Task SyncAsync()
    {
        if (_hasFinished || IsHeld)
            return Task.CompletedTask;
        if (!_isRunning)
            return _running = RunAsync();
        _soon?.Start();
        return Task.CompletedTask;
    }

    private async Task RunAsync()
    {
        if (AppServices.Workspace.Sync.Prepare() is not { } job)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        _isRunning = true;
        var before = Waiting;
        try
        {
            job.IsReadOnly = IsReadOnly;
            // Receipts can be too much for one file.
            for (var isMore = true; isMore;)
            {
                await Task.Run(job.Run);
                // One that was running already waits with what it found.
                while (_released is { } released)
                    await released.Task;
                // It takes everything away that a dialog is about, so that is finished first.
                if (job.Replaces && (Controls.Ui.IsDialogOpen || Pickers.IsOpen) && !_hasFinished)
                {
                    _again!.Interval = TimeSpan.FromSeconds(10);
                    _again.Start();
                    return;
                }
                // The app was closed meanwhile, and what shows the result is gone. It is taken in at the next start.
                if (_hasFinished)
                    return;
                // One that is new gets all its tries, also when an older one has used them up.
                if (_seen is not { } seen || !job.Names.IsSubsetOf(seen))
                    _tries = 0;
                _seen = job.Names;
                (Waiting, isMore) = AppServices.Workspace.FinishSync(job) is var result ? (result.Waiting, result.IsMore) : default;
                if (isMore && AppServices.Workspace.Sync.Prepare() is { } next)
                    (job = next).IsReadOnly = IsReadOnly;
                else
                    isMore = false;
            }
            if (Waiting is null)
                LastSynced = DateTimeOffset.Now;
        }
        finally
        {
            _isRunning = false;
        }
        // The app's own words, with nothing of the user's.
        if (Waiting != before)
            Problems.Log.Note($"Sync: {Waiting ?? "no longer waiting"}");
        TryAgainSoon();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sends the last edits before the app closes, so they are on their way to the user's other PC.</summary>
    public void Finish()
    {
        _hasFinished = true;
        if (_isRunning)
            return;
        // Not for long: whatever doesn't make it goes out at the next start. A receipt can take more than one file.
        var time = System.Diagnostics.Stopwatch.StartNew();
        while (TimeSpan.FromSeconds(3) - time.Elapsed is var left && left > TimeSpan.Zero && AppServices.Workspace.Sync.Prepare() is { } job)
        {
            job.IsReadOnly = IsReadOnly;
            // Another device replaced all the data. The next start shows that, as there is no window any more.
            if (!Task.Run(job.Run).Wait(left) || job.Replaces || !AppServices.Workspace.FinishSync(job).IsMore)
                return;
        }
    }

    /// <summary>OneDrive\Apps\Offworld Budget, or null when OneDrive isn't set up on this PC.</summary>
    public static string? SuggestedFolder() =>
        OneDrives.FirstOrDefault(Directory.Exists) is { } oneDrive
            ? Path.Combine(oneDrive, "Apps", AppServices.Name) : null;

    // The personal one first.
    private static IEnumerable<string> OneDrives => new[] { "OneDriveConsumer", "OneDrive", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable).OfType<string>().Where(f => f != "");

    public static bool IsInOneDrive(string folder) =>
        OneDrives.Any(d => (Path.TrimEndingDirectorySeparator(folder) + "\\").StartsWith(Path.TrimEndingDirectorySeparator(d) + "\\", StringComparison.OrdinalIgnoreCase));
}
