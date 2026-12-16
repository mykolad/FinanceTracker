namespace FinanceTracker.App.Services;

// Compiled into every build but the Microsoft Store's (FinanceTracker.App.csproj).
internal static partial class StoreLicense
{
    private static partial ILicenseSource CreateSource() => new UnlimitedLicenseSource();
}

/// <summary>Never limited. Simulating the trial, Buy succeeds after half a second.</summary>
internal sealed class UnlimitedLicenseSource : ILicenseSource
{
    private bool _simulatedPurchase;

    public bool IsLimited => StoreLicense.SimulatesTrial;

    public Task<bool> IsPurchasedAsync() => Task.FromResult(!StoreLicense.SimulatesTrial || _simulatedPurchase);

    public Task<string?> PriceAsync() => Task.FromResult<string?>(null);

    public async Task<(PurchaseOutcome Outcome, string? Error)> PurchaseAsync()
    {
        await Task.Delay(500);
        _simulatedPurchase = true;
        return (PurchaseOutcome.Purchased, null);
    }
}
