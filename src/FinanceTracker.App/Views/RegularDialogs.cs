using System.Globalization;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>What the regular payments pages, Review and Summary say about them in the same words.</summary>
internal static class RegularText
{
    public const string Glyph = "\uE895";

    private static Workspace Data => AppServices.Workspace;

    public static string Every(RepeatInterval every) => every switch
    {
        RepeatInterval.Weekly => "Every week", RepeatInterval.Monthly => "Every month", RepeatInterval.Quarterly => "Every 3 months", _ => "Every year",
    };

    /// <summary>"a month".</summary>
    public static string Per(RepeatInterval every) => every switch { RepeatInterval.Weekly => "a week", RepeatInterval.Monthly => "a month", RepeatInterval.Quarterly => "every 3 months", _ => "a year" };

    /// <summary>"Every month, around the 14th".</summary>
    public static string When(RepeatPayment payment) => payment.Every switch
    {
        RepeatInterval.Weekly => $"Every week, on {payment.Next.ToString("dddd", CultureInfo.InvariantCulture)}s",
        RepeatInterval.Yearly => $"Every year, around {Ui.ShortDate(payment.Next)}",
        _ => $"{Every(payment.Every)}, around the {Ordinal(payment.UsualDay)}",
    };

    private static string Ordinal(int day) => day + (day is 11 or 12 or 13 ? "th" : (day % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    public static string Amount(RepeatPayment payment) => (payment.Varies ? "≈ " : "") + Money.Format(payment.Amount, payment.Currency);

    public static string Category(string? id) => Data.Tree.Leaf(id) is { } leaf ? Data.Tree.ShortPath(leaf.Id) : Categorization.Categorizer.UncategorizedCategory;

    public static string Detail(RepeatPayment payment) => EventText.Category(payment.Parts) + (Data.SharesCosts && payment.Tag is { } tag ? $" · {tag}" : "");

    /// <summary>What the price change comes to in a year, such as "€12.00 more a year".</summary>
    public static string PerYear(RepeatPayment payment, PriceChange change)
    {
        var year = (change.To - change.From) * (payment.PerYear / payment.Amount);
        return $"{Money.Format(Math.Abs(year), payment.Currency)} {(year > 0 ? "more" : "less")} a year";
    }

    /// <summary>Opens Review on the payments of a run, whatever month they are in.</summary>
    public static void ShowRows(RepeatPayment payment) =>
        App.MainWindow.Go("review", new ReviewRequest(payment.Rows.Select(r => r.Id).ToList(), payment.Merchant, IsAnyMonth: true));
}

/// <summary>The regular payment that one of these rows belongs to.</summary>
internal sealed record RegularRequest(string RowId);

/// <summary>The questions about regular payments. Each returns what was done, or null.</summary>
internal static class RegularDialogs
{
    private static Workspace Data => AppServices.Workspace;

    public static EventDone TurnDown(RepeatPayment payment) =>
        new($"{payment.Merchant} isn't counted as a regular payment any more. You find it under Hidden at the bottom.", Data.TurnDown(payment));

    public static EventDone End(RepeatPayment payment) => new($"{payment.Merchant} moved to Ended. If it comes again, it comes back by itself.", Data.EndRepeats(payment));

    public static EventDone Keep(RepeatPayment payment) => new($"{payment.Merchant} stays in the list.", Data.KeepRepeats(payment));

    public static EventDone Move(RepeatPayment payment) => new(payment.IsCommitment ? $"{payment.Merchant} is under Subscriptions now." : $"{payment.Merchant} is under Bills and commitments now.",
        Data.SetCommitment(payment, !payment.IsCommitment));

    public static async Task<EventDone?> MarkAsync(LedgerRow row)
    {
        var name = Merchant.Stem(Merchant.Text(row.Tx));
        // A bank's general wording is no name to look for others by.
        var key = Data.Repeats.KeyOf(row);
        var same = Data.Rows.Where(r => Data.Repeats.CanBeMarked(r) && r.Tx.Currency == row.Tx.Currency && Data.Repeats.KeyOf(r) == key).OrderBy(r => r.Tx.Date).ToList();
        var recent = same.Count(r => r.Tx.Date > row.Tx.Date.AddMonths(-6) && r.Tx.Date <= row.Tx.Date.AddMonths(6));
        var gaps = same.Zip(same.Skip(1)).Select(p => p.Second.Tx.Date.DayNumber - p.First.Tx.Date.DayNumber).Where(g => g > 0).Order().ToList();
        var usual = gaps.Count == 0 ? 30 : gaps[gaps.Count / 2];
        var every = usual < 15 ? RepeatInterval.Weekly : usual < 60 ? RepeatInterval.Monthly : usual < 200 ? RepeatInterval.Quarterly : RepeatInterval.Yearly;
        var often = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (interval, text) in new[] { (RepeatInterval.Weekly, "Weekly"), (RepeatInterval.Monthly, "Monthly"), (RepeatInterval.Quarterly, "Every 3 months"), (RepeatInterval.Yearly, "Yearly") })
        {
            var option = new RadioButton { Content = text, GroupName = "often", Style = Ui.Style("SegmentStyle"), FontSize = 14, Padding = new Thickness(12, 4, 12, 4), IsChecked = interval == every };
            option.Checked += (_, _) => every = interval;
            often.Children.Add(option);
        }
        var amount = -row.Tx.Amount;
        var isSame = same.Count(r => Math.Abs(-r.Tx.Amount - amount) <= 0.1m * amount) * 2 >= same.Count;
        var fixedAmount = new RadioButton { GroupName = "amount", IsChecked = isSame, Content = $"About the same each time: {Money.Format(amount, row.Tx.Currency)}" };
        var varies = new RadioButton { GroupName = "amount", IsChecked = !isSame, Content = "It varies (shows the average)" };
        var frame = new Border { Style = Ui.Style("SegmentTrackStyle"), HorizontalAlignment = HorizontalAlignment.Left, Child = often };
        var dialog = Ui.Dialog($"Mark {name} as a regular payment?", new StackPanel
        {
            Spacing = 14,
            Width = 440,
            Children =
            {
                Ui.Text(recent > 1 ? $"Found {recent:N0} payments from {name} within 6 months of this one." : $"This is the only payment from {name} within 6 months.", "MutedCaptionStyle"),
                Ui.Labelled("How often", frame),
                Ui.Labelled("Amount", new StackPanel { Children = { fixedAmount, varies } }),
            },
        }, "Mark as regular");
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Data.Rows.FirstOrDefault(r => r.Id == row.Id) is not { } now)
            return null;
        return Marked(now, every, varies.IsChecked == true);
    }

    public static EventDone Marked(LedgerRow row, RepeatInterval every, bool varies = false) =>
        new($"{Merchant.Stem(Merchant.Text(row.Tx))} is a regular payment now, {RegularText.Every(every).ToLowerInvariant()}.", Data.MarkRepeating(row, every, varies));

    private sealed record Name(string Key, string Text, int Count, DateOnly First, DateOnly Last, bool IsLikely);

    public static async Task<EventDone?> SameServiceAsync(RepeatPayment payment)
    {
        var joined = Data.SameService.Where(s => s.Value == payment.Key).Select(s => s.Key).ToHashSet();
        // By the names as they are in the statements, so one that was joined before can come apart again.
        var names = Data.Rows.Where(r => Data.Repeats.CanBeMarked(r) && Merchant.IsNamed(r.Tx)).GroupBy(r => Merchant.GroupKey(r.Tx)).Select(g =>
        {
            var usual = g.Select(r => -r.Tx.Amount).Order().ElementAt(g.Count() / 2);
            var isLikely = RepeatPayments.IsAlike(g.Key, payment.Key) && Math.Abs(usual - payment.Amount) <= 0.15m * payment.Amount;
            return new Name(g.Key, Merchant.Stem(Merchant.Text(g.First().Tx)), g.Count(), g.Min(r => r.Tx.Date), g.Max(r => r.Tx.Date), isLikely);
        }).ToList();
        var ticked = names.Where(n => joined.Contains(n.Key)).Select(n => n.Key).ToHashSet();
        ticked.UnionWith(names.Where(n => n.IsLikely && n.Key != payment.Key).Select(n => n.Key));
        var dialog = Ui.Dialog($"Which names are {payment.Merchant}?", null!, "Join");
        var list = new StackPanel { Spacing = 4 };
        var search = new AutoSuggestBox { PlaceholderText = "Find another name", QueryIcon = new SymbolIcon(Symbol.Find) };
        AutomationProperties.SetName(search, "Find another merchant name");
        void Count()
        {
            dialog.PrimaryButtonText = ticked.Count > 0 ? $"Join {ticked.Count + 1} names" : "Keep them apart";
            dialog.IsPrimaryButtonEnabled = !ticked.SetEquals(joined);
        }
        void Show()
        {
            list.Children.Clear();
            var words = search.Text.Trim();
            // Every ticked one is there, or it couldn't be unticked. Of the others a search can find hundreds.
            var found = names.Where(n => n.Key != payment.Key && !ticked.Contains(n.Key) && (words == "" ? RepeatPayments.IsAlike(n.Key, payment.Key) : n.Text.Contains(words, StringComparison.CurrentCultureIgnoreCase)))
                .OrderBy(n => n.Text, StringComparer.CurrentCulture).Take(30);
            var shown = names.Where(n => ticked.Contains(n.Key)).OrderBy(n => n.Text, StringComparer.CurrentCulture).Concat(found).ToList();
            foreach (var name in shown)
            {
                var detail = $"{EventText.Payments(name.Count)}, {EventText.Span(name.First, name.Last)}" + (name.IsLikely || joined.Contains(name.Key) ? "" : " · likely something else");
                var box = new CheckBox { IsChecked = ticked.Contains(name.Key), HorizontalAlignment = HorizontalAlignment.Stretch, Content = new StackPanel { Children = { Ui.Text(name.Text), Ui.Text(detail, "MutedCaptionStyle") } } };
                AutomationProperties.SetName(box, $"{name.Text}, {detail}");
                box.Checked += (_, _) => { ticked.Add(name.Key); Count(); };
                box.Unchecked += (_, _) => { ticked.Remove(name.Key); Count(); };
                list.Children.Add(box);
            }
            if (shown.Count == 0)
                list.Children.Add(Ui.Text(words == "" ? "No other name looks like it. Look for one below." : $"No merchant called \"{words}\".", "MutedTextStyle"));
        }
        search.TextChanged += (_, _) => Show();
        Show();
        Count();
        dialog.Content = new StackPanel
        {
            Spacing = 12,
            Width = 460,
            Children = { Ui.Text("Ticked names count as one regular payment. Each payment keeps its own text in Transactions."), new ScrollViewer { MaxHeight = 320, Content = list }, search },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;
        return new EventDone(ticked.Count == 0 ? $"{payment.Merchant} stands for itself again." : $"{ticked.Count + 1} names count as {payment.Merchant} now.", Data.SetSameService(payment.Key, ticked));
    }
}
