using FinanceTracker.Ledger;
using FinanceTracker.Licensing;

namespace FinanceTracker.App.Services;

internal enum PurchaseOutcome { Purchased, Cancelled, Failed }

/// <summary>
/// Where a build's license comes from. The project compiles in one of two: StoreLicenseSource, which
/// asks the Microsoft Store, or UnlimitedLicenseSource for every other build.
/// </summary>
internal interface ILicenseSource
{
    /// <summary>Whether this build can be a trial at all, so Settings shows its license.</summary>
    bool IsLimited { get; }

    Task<bool> IsPurchasedAsync();

    /// <summary>The app's price, formatted for this PC's market, or null.</summary>
    Task<string?> PriceAsync();

    Task<(PurchaseOutcome Outcome, string? Error)> PurchaseAsync();
}

/// <summary>Whether this copy is bought, and what a trial may export.</summary>
internal static partial class StoreLicense
{
    private static readonly ILicenseSource Source = CreateSource();

    private static partial ILicenseSource CreateSource();

    /// <summary>FINANCETRACKER_SIMULATE_TRIAL=1 makes any build act as unbought, to try the trial.</summary>
    public static bool SimulatesTrial { get; } = Environment.GetEnvironmentVariable("FINANCETRACKER_SIMULATE_TRIAL") == "1";

    public static bool IsLimitedBuild => Source.IsLimited;

    // Until the license is read a copy counts as bought: a slow Store never holds back someone who
    // paid, and exporting reads it again before deciding.
    public static bool IsPurchased { get; private set; } = true;

    public static string Price { get; private set; } = "€9.99";

    public static event EventHandler? Changed;

    public static YearMonth? FreeMonth => TrialAllowance.FreeMonth(AppServices.Workspace.FirstExports);

    public static async Task RefreshAsync()
    {
        var wasPurchased = IsPurchased;
        IsPurchased = await Source.IsPurchasedAsync();
        if (!IsPurchased)
            Price = await Source.PriceAsync() ?? Price;
        if (IsPurchased != wasPurchased)
            Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Opens the Store's own purchase window.</summary>
    public static async Task<(PurchaseOutcome Outcome, string? Error)> PurchaseAsync()
    {
        using var held = AppLock.Hold();
        var result = await Source.PurchaseAsync();
        if (result.Outcome == PurchaseOutcome.Purchased)
        {
            AppServices.Workspace.SetLocal("purchasedAt", DateTimeOffset.Now.ToString("O"));
            await RefreshAsync();
        }
        return result;
    }
}
