using System.Globalization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Dispatching;

namespace FinanceTracker.App.Services;

/// <summary>What every page shares: the data, the month being looked at, and this session's imports.</summary>
internal static class AppServices
{
    /// <summary>The data is this PC's, in the folder for the data of apps. FINANCETRACKER_DATA_FOLDER puts the data elsewhere, to try things out without touching the real thing.</summary>
    public static string DataFolder { get; } = Directory.CreateDirectory(Path.GetFullPath(
        Environment.GetEnvironmentVariable("FINANCETRACKER_DATA_FOLDER") is { Length: > 0 } folder ? folder
            : MovedFolders.Local(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)))).FullName;

    // Opened on first use, not with this class: a second launch reads DataFolder to find the running
    // app, and must not touch its database.
    private static readonly Lazy<Workspace> OpenWorkspace = new(() => new Workspace(new StateStore(Path.Combine(DataFolder, "data.db"))));

    public static Workspace Workspace => OpenWorkspace.Value;

    public static SyncService Sync { get; } = new();

    public static ModelService Model { get; } = new();

    public static BackgroundSorter Sorting { get; } = new();

    /// <summary>The files on the Import screen. They stay there until the list is cleared.</summary>
    public static List<ImportedFile> ImportSession { get; } = [];

    private static YearMonth? _month;

    /// <summary>The month Review and Summary show: the newest with data until the user picks another.</summary>
    public static YearMonth Month
    {
        get => _month ?? Workspace.Months.Cast<YearMonth?>().FirstOrDefault() ?? YearMonth.Of(DateOnly.FromDateTime(DateTime.Today));
        set => _month = value;
    }

    /// <summary>Documents\Offworld Budget, where exports go.</summary>
    public static string ExportFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), MovedFolders.Name);
}

/// <summary>Amounts the way Windows is set to write them.</summary>
internal static class Money
{
    private static readonly Dictionary<string, string> Symbols = new()
    {
        ["EUR"] = "€", ["USD"] = "$", ["GBP"] = "£", ["PLN"] = "zł", ["SEK"] = "kr", ["NOK"] = "kr", ["DKK"] = "kr", ["CHF"] = "CHF", ["UAH"] = "₴", ["CZK"] = "Kč",
    };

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
internal sealed class SyncService
{
    private DispatcherQueueTimer? _soon;
    private DispatcherQueueTimer? _regular;
    private FileSystemWatcher? _watcher;
    private bool _isRunning;

    /// <summary>Why changes aren't getting across, or null when all is well.</summary>
    public string? Waiting { get; private set; }

    public DateTimeOffset? LastSynced { get; private set; }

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
        if (AppServices.Workspace.Sync.Path is { } folder && Directory.Exists(folder))
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            _watcher = new FileSystemWatcher(folder, "*.jsonl") { IncludeSubdirectories = true };
            _watcher.Created += (_, _) => queue.TryEnqueue(Soon);
            _watcher.Changed += (_, _) => queue.TryEnqueue(Soon);
            _watcher.Renamed += (_, _) => queue.TryEnqueue(Soon);
            _watcher.EnableRaisingEvents = true;
        }
        _ = SyncAsync();
    }

    public async Task SyncAsync()
    {
        if (_isRunning)
        {
            _soon?.Start();
            return;
        }
        var folder = AppServices.Workspace.Sync.Path;
        if (AppServices.Workspace.Sync.Prepare() is not { } job)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        _isRunning = true;
        try
        {
            await Task.Run(job.Run);
            Waiting = AppServices.Workspace.FinishSync(job).Waiting;
            var late = await ReadOldFolderAsync();
            Waiting ??= late;
            if (Waiting is null)
                LastSynced = DateTimeOffset.Now;
        }
        finally
        {
            _isRunning = false;
        }
        // Another one can have been chosen meanwhile, which nothing was read from yet.
        if (folder != AppServices.Workspace.Sync.Path || !ChangeFolder())
            StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    // Another PC's last changes can still be on their way to the folder from before the rename, when OneDrive was paused there,
    // or that PC has the old version and goes on writing to it. So it is read for as long as it is there.
    /// <returns>Why not everything in it could be read, or null.</returns>
    private static async Task<string?> ReadOldFolderAsync()
    {
        var data = AppServices.Workspace;
        if (data.Sync.Path is not { } folder || data.GetLocal("oldSyncFolder") is not { } old || old == folder)
            return null;
        // Deleted, or out of reach just now. That can't be told apart, so it is looked for again next time.
        if (!Directory.Exists(old))
            return null;
        var job = data.Sync.PrepareReading(old);
        await Task.Run(job.Run);
        // Turned off meanwhile, or another folder was chosen.
        return data.Sync.Path == folder ? data.FinishReading(job).Waiting : null;
    }

    // Once everything in the folder with the app's old name is read, or when it is gone as another PC's user deleted it.
    private bool ChangeFolder()
    {
        var data = AppServices.Workspace;
        if (data.Sync.Path is not { } old || (Waiting is not null && Directory.Exists(old)) || MovedFolders.NewSyncFolder(old, OneDrives()) is not { } folder)
            return false;
        // Before the change itself: were the app to end in between, nothing would say any more that there is an old one to read.
        data.SetLocal("oldSyncFolder", old);
        data.SetLocal("toldOldSyncFolder", null);
        try
        {
            data.Sync.Connect(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Next time, then. The old one goes on working.
            data.SetLocal("oldSyncFolder", null);
            return false;
        }
        FolderChanged();
        return true;
    }

    /// <summary>Sends the last edits before the app closes, so they are on their way to the user's other PC.</summary>
    public void Finish()
    {
        if (_isRunning || AppServices.Workspace.Sync.Prepare() is not { } job)
            return;
        // Not for long: whatever doesn't make it goes out at the next start.
        if (Task.Run(job.Run).Wait(TimeSpan.FromSeconds(3)))
            AppServices.Workspace.FinishSync(job);
    }

    private static IEnumerable<string> OneDrives() => new[] { "OneDriveConsumer", "OneDrive", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable).OfType<string>().Where(f => f != "");

    /// <summary>OneDrive\Apps\Offworld Budget, or null when OneDrive isn't set up on this PC.</summary>
    public static string? SuggestedFolder() =>
        OneDrives().FirstOrDefault(Directory.Exists) is { } oneDrive ? MovedFolders.InOneDrive(oneDrive) : null;
}
