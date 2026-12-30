using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Settings › Sharing costs.</summary>
internal sealed partial class CostSettings : SettingsGroup
{
    private readonly ToggleSwitch _shares;
    private readonly SettingRow _sharesRow;
    private readonly SharingSettings _sharing = new();

    public CostSettings()
    {
        _shares = Switch(OnShares);
        _sharesRow = Add(new SettingRow("Share costs with somebody", "", _shares));
        Children.Add(_sharing);
    }

    protected override void Fill()
    {
        _shares.IsOn = Data.SharesCosts;
        _sharesRow.Text = Data.SharesCosts ? "Splits spending into what you share and what is yours"
            : $"Off. Shared, Private and {(Data.StoredPartner is not "" and var partner ? $"You and {partner}" : "who owes whom")} are hidden. Your choices are kept for when you turn it on again.";
    }

    private void OnShares(bool isOn)
    {
        Data.SharesCosts = isOn;
        Show();
        _ = _sharing.AskAsync();
    }

#if DEBUG
    public override async Task<bool> DebugStepAsync(string step)
    {
        if (step == "alone")
            _shares.IsOn = false;
        else if (step.StartsWith("share ", StringComparison.Ordinal))
            await _sharing.DebugStepAsync(step[6..]);
        else
            return false;
        return true;
    }
#endif
}
