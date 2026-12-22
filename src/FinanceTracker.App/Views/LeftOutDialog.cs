using System.Collections.ObjectModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FinanceTracker.App.Views;

/// <summary>The payments the user left out, each with a button that brings it back.</summary>
internal static class LeftOutDialog
{
    public const string Glyph = "\uED1A";

    private static Workspace Data => AppServices.Workspace;

    public static async Task ShowAsync()
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, ItemContainerStyle = Ui.Style("PlainRowStyle"), MaxHeight = 420 };
        AutomationProperties.SetName(list, "Left out");
        var lines = new ObservableCollection<Grid>();
        list.ItemsSource = lines;
        // Says what was brought back, to a screen reader too.
        var done = Ui.Text("", "MutedTextStyle");
        AutomationProperties.SetLiveSetting(done, AutomationLiveSetting.Polite);
        var none = Ui.Text("Nothing is left out.", "MutedTextStyle");
        var dialog = Ui.Dialog("Left out", new StackPanel
        {
            Spacing = 12,
            Width = 620,
            Children = { Ui.Text("These payments count in no total and no export. Importing their statement again doesn't bring them back."), list, none, done },
        }, close: "Close");
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;

        // Also when a sync brings a change while it is open.
        void Fill(object? sender, EventArgs e)
        {
            // Only the lines that changed, or the button in use would lose the focus.
            var left = Data.LeftOut;
            var ids = left.Select(t => t.Id).ToHashSet();
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                if (ids.Contains((string)lines[i].Tag))
                    continue;
                var hadFocus = dialog.XamlRoot is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), Button(lines[i]));
                lines.RemoveAt(i);
                if (hadFocus && lines.Count > 0)
                    Button(lines[Math.Min(i, lines.Count - 1)]).Focus(FocusState.Programmatic);
            }
            for (var i = 0; i < left.Count; i++)
            {
                var at = lines.ToList().FindIndex(l => (string)l.Tag == left[i].Id);
                if (at < 0)
                    lines.Insert(i, Line(left[i], text => SharingDialogs.Say(done, text)));
                else if (at != i)
                    lines.Move(at, i);
            }
            list.Visibility = Ui.Show(Data.LeftOut.Count > 0);
            none.Visibility = Ui.Show(Data.LeftOut.Count == 0);
        }
        Fill(null, EventArgs.Empty);
        Data.Changed += Fill;
        try
        {
            await Ui.ShowAsync(dialog);
        }
        finally
        {
            Data.Changed -= Fill;
        }
    }

    private static Button Button(Grid line) => line.Children.OfType<Button>().Single();

    private static Grid Line(Transaction tx, Action<string> say)
    {
        var date = tx.Date.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var amount = Money.Format(tx.Amount, tx.Currency);
        var back = new Button { Content = "Bring back", FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };
        AutomationProperties.SetName(back, $"Bring back {tx.Description} of {date}, {amount}");
        back.Click += (_, _) =>
        {
            var text = $"Brought back '{tx.Description}' of {Ui.ShortDate(tx.Date)}.";
            Data.Describe(Data.SetLeftOut([tx.Id], false), text);
            say(text);
        };
        var name = Ui.Text(tx.Description, "BodyStrongTextBlockStyle");
        var where = Ui.Text($"{date} · {tx.Account}", "MutedCaptionStyle");
        foreach (var text in new[] { name, where })
            (text.TextWrapping, text.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        var sum = Ui.Text(amount);
        var line = new Grid
        {
            Tag = tx.Id,
            ColumnSpacing = 12,
            Padding = new Thickness(0, 8, 12, 8),
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } },
            Children = { new StackPanel { Children = { name, where } }, sum, back },
        };
        Grid.SetColumn(sum, 1);
        Grid.SetColumn(back, 2);
        sum.VerticalAlignment = back.VerticalAlignment = VerticalAlignment.Center;
        return line;
    }
}
