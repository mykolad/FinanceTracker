using System.Globalization;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Settings › App and help.</summary>
internal sealed partial class AppSettings : SettingsGroup
{
    private static readonly (string Name, string? Theme)[] Themes = [("Use Windows setting", null), ("Light", "light"), ("Dark", "dark")];

    private readonly ComboBox _theme = new() { MinWidth = 190, ItemsSource = Themes.Select(t => t.Name).ToList() };
    private readonly SettingRow _questions, _bought;

    public AppSettings()
    {
        _theme.SelectionChanged += (_, _) =>
        {
            if (IsFilling || _theme.SelectedIndex < 0)
                return;
            Data.SetLocal("theme", Themes[_theme.SelectedIndex].Theme);
            App.MainWindow.ApplyTheme();
        };
        Add(new SettingRow("Theme", "", _theme));
        _questions = Add(new SettingRow("Questions you turned off", "", SettingRow.Button("Ask again", OnAskAgain, "Turn the questions back on")));

        Heading("Help");
        Add(new SettingRow("Report a problem", "You see the whole report before you send it from your own email", SettingRow.Button("Report a problem…", async () => await ProblemDialogs.ReportAsync())));
        _bought = Add(new SettingRow("Full version"));
        var about = Ui.Text($"Your data never leaves this PC and your sync folder. No account, no tracking. Version {Version}", "MutedCaptionStyle");
        about.Margin = new(16, 4, 16, 0);
        Children.Add(about);
    }

    // The third number is the one that tells two packages apart.
    public static string Version => typeof(AppSettings).Assembly.GetName().Version!.ToString(3);

    private static List<Question> TurnedOff => Question.All.Where(q => !Data.IsAsked(q.Key)).ToList();

    protected override void Fill()
    {
        _theme.SelectedIndex = Math.Max(0, Array.FindIndex(Themes, t => t.Theme == Data.GetLocal("theme")));
        var off = TurnedOff;
        _questions.IsShown = off.Count > 0;
        _questions.Text = $"Offworld Budget no longer asks before: {string.Join(", ", off.Select(q => char.ToLowerInvariant(q.Label[0]) + q.Label[1..]))}";
        _bought.IsShown = StoreLicense.IsLimitedBuild && StoreLicense.IsPurchased;
        // Known only on the PC it was bought on.
        _bought.Text = $"{(Data.GetLocal("purchasedAt") is { } at ? $"Bought on {DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}." : "Bought in the Microsoft Store.")} No subscription.";
    }

    private void OnAskAgain()
    {
        Data.AskAgain(TurnedOff.Select(q => q.Key));
        Show();
    }

#if DEBUG
    public override Task<bool> DebugStepAsync(string step)
    {
        if (step != "stopasking")
            return Task.FromResult(false);
        Data.StopAsking(Question.BulkChange.Key);
        Show();
        return Task.FromResult(true);
    }
#endif
}
