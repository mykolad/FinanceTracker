using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Everything about one payment in one place: what the bank says, how it is filed and why, the note, the files and the bank's own line.</summary>
internal static class DetailsDialog
{
    public const string Glyph = "\uE946";

    /// <returns>What was done to the note and the files, or null.</returns>
    /// <param name="showsLine">With the bank's own line open, for pictures of it.</param>
    public static async Task<EventDone?> ShowAsync(ReviewRow row, bool showsLine = false)
    {
        var tx = row.Row.Tx;
        var facts = new Grid { ColumnSpacing = 16, RowSpacing = 6, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(120) }, new ColumnDefinition() } };

        void Fact(string name, FrameworkElement value)
        {
            var label = Ui.Text(name, "MutedCaptionStyle");
            // On the first line of what stands next to it, which is a little larger.
            label.Margin = new Thickness(0, 2, 0, 0);
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(label, facts.RowDefinitions.Count - 1);
            Grid.SetRow(value, facts.RowDefinitions.Count - 1);
            Grid.SetColumn(value, 1);
            facts.Children.Add(label);
            facts.Children.Add(value);
        }

        void Say(string name, string value)
        {
            if (value == "")
                return;
            var text = Ui.Text(value);
            text.IsTextSelectionEnabled = true;
            AutomationProperties.SetName(text, $"{name}: {value}");
            Fact(name, text);
        }

        if (row.Other is { Tx: var arrived })
        {
            Say("Left", EventText.LongDate(tx.Date));
            Fact("From", Account(row.Row));
            Say("Arrived", EventText.LongDate(arrived.Date));
            Fact("To", Account(row.Other));
            // Changed into another currency on the way, or with a fee taken off.
            if (arrived.Amount != -tx.Amount || arrived.Currency != tx.Currency)
                Say("Amount there", Money.Format(arrived.Amount, arrived.Currency));
            Say("Description", string.Join(Environment.NewLine, new[] { tx.Description, arrived.Description }.Where(t => t != "").Distinct()));
        }
        else
        {
            Say("Date", EventText.LongDate(tx.Date));
            Say(tx.Amount < 0 ? "Paid to" : "Received from", string.Join(Environment.NewLine, new[] { tx.Counterparty == tx.Description ? "" : tx.Counterparty, tx.CounterpartyIban }.Where(t => t != "")));
            Fact("Account", Account(row.Row));
        }
        Say("Bank's category", tx.BankCategory);
        Fact("Category", Category(row));
        Say("Tag", Tag(row));
        Say("Event", row.EventName);
        // Both sides can have a note or files. Only one of them is changed here.
        var noted = row.WithNote;
        if (row.Both.FirstOrDefault(r => r != noted) is { } second)
        {
            var also = new[] { AppServices.Workspace.NoteOf(second.Id) ?? "", string.Join(", ", AppServices.Workspace.FilesOf(second.Id).Select(f => f.Name)) }.Where(t => t != "").ToList();
            if (also.Count > 0)
                Say("Also noted", $"{string.Join(Environment.NewLine, also)}{Environment.NewLine}For {second.Tx.Account}. Choose \"Show both sides\" in the menu to change it.");
        }
        // Without a reason there is only how, such as "You".
        Say("Why", row.HasSource == Visibility.Collapsed ? "" : row.Reason == "" ? row.SourceLabel : row.Reason);

        var amount = new TextBlock { Text = row.Amount, Style = row.AmountStyle, FontSize = 20, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(amount, 1);
        var name = Ui.Text(tx.Description, "SubtitleTextBlockStyle");
        name.IsTextSelectionEnabled = true;
        var editor = new NoteEditor(noted) { NoteHeight = 60 };
        var content = new StackPanel
        {
            Spacing = 16, Width = 600, Padding = new Thickness(0, 0, 12, 0),
            Children = { new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { name, amount } }, facts },
        };
        foreach (var side in row.Both.Where(r => r.Tx.RawLine != ""))
            content.Children.Add(Line(side, row.IsPair, showsLine));
        content.Children.Add(editor);

        var dialog = Ui.Dialog("Details", new ScrollViewer { Content = content }, "Save", close: "Close");
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        // There is something to save only once the note or the files change, and until then Enter closes it.
        void Follow()
        {
            dialog.IsPrimaryButtonEnabled = editor.HasChanges && !editor.IsReading;
            dialog.DefaultButton = editor.HasChanges ? ContentDialogButton.Primary : ContentDialogButton.Close;
            dialog.CloseButtonText = editor.HasChanges ? "Cancel" : "Close";
        }
        Follow();
        editor.Changed += Follow;
        dialog.PrimaryButtonClick += (_, e) => e.Cancel = editor.IsReading;
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary ? editor.Save() : null;
    }

    private static AccountName Account(LedgerRow side) => new() { Text = side.Tx.Account, IsForInvesting = side.IsAccountForInvesting, TextStyle = Ui.Style("BodyTextBlockStyle"), Lines = 2 };

    private static StackPanel Category(ReviewRow row)
    {
        var lines = new StackPanel { Spacing = 2 };
        foreach (var part in row.Row.IsSplit ? row.Row.Split.Select(l => ((string?)l.CategoryId, (decimal?)l.Amount)) : [(row.Row.CategoryId, null)])
        {
            var (id, amount) = part;
            var tree = AppServices.Workspace.Tree;
            var path = !row.Row.IsSplit ? row.CategoryPath : tree.Leaf(id) is { } leaf ? tree.Path(leaf.Id) : Categorizer.UncategorizedCategory;
            var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
            if (!row.Row.IsPayingBack && tree.Leaf(id) is not null)
                line.Children.Add(Ui.CategoryIcon(id));
            var text = Ui.Text(amount is { } much ? $"{path} · {Money.Format(much, row.Row.Tx.Currency)}" : path);
            Grid.SetColumn(text, line.Children.Count);
            Grid.SetColumnSpan(text, 2 - line.Children.Count);
            line.Children.Add(text);
            lines.Children.Add(line);
        }
        return lines;
    }

    /// <summary>"Shared · You 60% · Anna 40% · Anna 33.05 €", for each line of a split payment.</summary>
    private static string Tag(ReviewRow row)
    {
        var data = AppServices.Workspace;
        if (!data.SharesCosts || row.Row.IsPayingBack)
            return "";
        return string.Join(Environment.NewLine, row.Row.Parts.Where(p => p.Tag is not null && CategoryTree.HasTags(p.SectionId)).Select(part =>
        {
            var kind = data.Sharing.Find(part.KindId);
            var theirs = kind is null ? 0 : part.Original - data.Sharing.Mine(part.Original, part.KindId, row.Row.Tx.Date);
            var says = new[]
            {
                kind is null ? part.Tag! : SharingText.Label(kind),
                kind is null ? "" : SharingText.Pair(kind.On(row.Row.Tx.Date).Mine),
                theirs == 0 ? "" : $"{SharingText.Partner}'s part {Money.Format(Math.Abs(theirs), row.Row.Tx.Currency)}",
            }.Where(t => t != "");
            return (row.Row.IsSplit ? $"{Money.Format(Math.Abs(part.Original), row.Row.Tx.Currency)}: " : "") + string.Join(" · ", says);
        }));
    }

    // Made when it is opened, as most of the time nobody does.
    private static Expander Line(LedgerRow side, bool isPair, bool isOpen)
    {
        var line = new Expander
        {
            Header = isPair ? $"The bank's own line, {side.Tx.Account}" : "The bank's own line",
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        line.Expanding += (_, _) => line.Content ??= new BankLineView(side.Tx);
        line.IsExpanded = isOpen;
        return line;
    }
}
