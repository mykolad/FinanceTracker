using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>One of the six pages of Settings. Its lines are made once, and shown as they are now whenever something changed.</summary>
internal abstract partial class SettingsGroup : StackPanel
{
    // While the controls are filled they aren't the user's answer.
    protected bool IsFilling { get; private set; }

    protected static Workspace Data => AppServices.Workspace;

    /// <summary>What was just changed, for a page that says it.</summary>
    protected DoneBar Done { get; } = new() { Margin = new(0, 0, 0, 4) };

    protected SettingRow Add(SettingRow row)
    {
        Children.Add(row.View);
        return row;
    }

    protected TextBlock Heading(string text)
    {
        var heading = SettingRow.Heading(text);
        Children.Add(heading);
        return heading;
    }

    protected abstract void Fill();

    public void Show()
    {
        // Filling a control can change something that asks for this again.
        if (IsFilling)
            return;
        IsFilling = true;
        try
        {
            Fill();
        }
        finally
        {
            IsFilling = false;
        }
    }

    protected ToggleSwitch Switch(Action<bool> turned) => SettingRow.Switch(isOn =>
    {
        if (!IsFilling)
            turned(isOn);
    });

    protected void Say(EventDone? done)
    {
        if (done is not null)
            Done.Say(done.Text, done.Undo);
        Show();
    }

    /// <summary>One line on the first page of Settings about how it is.</summary>
    public static string Status(string page)
    {
        switch (page)
        {
            case SettingsPage.DataPage: return DataSettings.Status();
            case SettingsPage.Accounts: return AccountSettings.Status();
            case SettingsPage.Sorting: return AppServices.Model is { IsWanted: true, CannotRun: false } ? "AI suggestions on" : "Only rules and past choices";
            case SettingsPage.Sharing:
                return !Data.SharesCosts ? "Off, you budget alone" : $"{(Data.StoredPartner is not "" and var partner ? $"With {partner}, " : "On, ")}{(Data.Sharing.Usual is { } usual ? $"your share {usual.Now.Mine}" : "your share isn't set")}";
            case SettingsPage.Summary:
                return $"{(Data.InvestingGoal is { } goal ? $"Goal {InvestingGoals.Text(goal)}" : "No goal")}, {SentenceKinds.All.Count(k => Data.IsTold(k.Kind))} of {SentenceKinds.All.Count} facts";
            default: return $"{(StoreLicense.IsLimitedBuild && !StoreLicense.IsPurchased ? "Trial, version" : "Version")} {AppSettings.Version}, theme, report a problem";
        }
    }

#if DEBUG
    /// <summary>A step only this page has, for pictures of the app.</summary>
    /// <returns>False when it is none of its steps.</returns>
    public virtual Task<bool> DebugStepAsync(string step) => Task.FromResult(false);
#endif
}
