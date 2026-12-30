using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Settings › Summary and investing.</summary>
internal sealed partial class SummarySettings : SettingsGroup
{
    private readonly InvestingSettings _investing = new() { IsSetup = false };
    private readonly List<(SentenceKind Kind, ToggleSwitch Switch)> _facts = [];

    public SummarySettings()
    {
        Heading("Investing").Margin = new(0, 0, 0, 8);
        Children.Add(_investing);
        Heading("Facts on Summary, at most 4");
        foreach (var (kind, setting, _) in SentenceKinds.All)
        {
            var told = Switch(isOn => Data.Describe(Data.SetTold([kind], isOn), $"Facts on Summary: {setting} turned {(isOn ? "on" : "off")}"));
            Add(new SettingRow(setting, "", told));
            _facts.Add((kind, told));
        }
    }

    protected override void Fill() => _facts.ForEach(f => f.Switch.IsOn = Data.IsTold(f.Kind));
}
