using System.Globalization;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>A change to say something about, with the way back. Shown once, by the page it leads to.</summary>
internal sealed class EventDone(string text, UndoStep undo)
{
    public string Text { get; } = text;
    public UndoStep Undo { get; } = undo;

    /// <summary>Going back to the page later must not say it again.</summary>
    public bool IsTold { get; set; }
}

/// <summary>What the event pages and Review say about events in the same words.</summary>
internal static class EventText
{
    public const string Glyph = "\uE709";

    public const string NoTransfers = "Transfers between your own accounts can't belong to an event.";

    public static string Payments(int count) => count == 1 ? "1 payment" : $"{count:N0} payments";

    public static string LongDate(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>"6–18 Jul 2026", "28 Oct – 16 Nov 2026" or "14 Nov 2025 – 12 Sep 2026".</summary>
    public static string Span(DateOnly first, DateOnly last) => first == last ? LongDate(last)
        : first.Year != last.Year ? $"{LongDate(first)} – {LongDate(last)}"
        : first.Month != last.Month ? $"{Ui.ShortDate(first)} – {LongDate(last)}" : $"{first.Day}–{LongDate(last)}";

    public static string Span(EventSummary summary) => summary is { First: { } first, Last: { } last } ? Span(first, last) : "No payments yet";

    /// <summary>The total, and what can't be added to it.</summary>
    public static string Total(EventSummary summary) => Money.Spent(summary.Total)
        + (summary.OtherCurrency.Count == 0 ? "" : " + " + string.Join(" + ", summary.OtherCurrency.GroupBy(p => p.Currency).Select(g => Money.Format(-g.Sum(p => p.Amount), g.Key))));

    /// <summary>An amount of a payment: without a sign when it was paid, with a plus when it came in.</summary>
    public static string Amount(decimal amount, string currency) => amount > 0 ? "+" + Money.Format(amount, currency) : Money.Format(-amount, currency);

    /// <summary>What the bank has, after an amount that was converted. Empty for the others.</summary>
    public static string Converted(LedgerPart part) => part.Converted is null ? "" : $" · {Amount(part.Original, part.Row.Tx.Currency)}, converted";

    public static string Category(IReadOnlyList<LedgerPart> parts)
    {
        var tree = AppServices.Workspace.Tree;
        return string.Join(", ", parts.Select(p => tree.Leaf(p.CategoryId) is { } leaf ? tree.ShortPath(leaf.Id) : Categorization.Categorizer.UncategorizedCategory).Distinct());
    }

    /// <summary>What the bank says next to the description.</summary>
    public static string Detail(LedgerRow row) => string.Join(" · ",
        new[] { row.Tx.Counterparty == row.Tx.Description ? row.Tx.BankCategory : row.Tx.Counterparty, row.Tx.Account }.Where(t => t != ""));
}

/// <summary>The questions about events. Each returns what was done, or null.</summary>
internal static class EventDialogs
{
    private static Workspace Data => AppServices.Workspace;

    public static async Task<EventDone?> RenameAsync(EventSummary summary)
    {
        var name = new TextBox { Text = summary.Event.Name };
        name.SelectAll();
        var problem = Ui.Text("", "BadTextStyle");
        var dialog = Ui.Dialog($"Rename {summary.Event.Name}", new StackPanel
        {
            Spacing = 12,
            Width = 440,
            Children =
            {
                Ui.Labelled("Name", name), problem,
                Ui.Text(summary.First is null ? "It has no payments yet." : $"Its dates come from its payments: {EventText.Span(summary)}.", "MutedCaptionStyle"),
            },
        }, "Save");
        void Check()
        {
            var issue = Data.Events.NameProblem(name.Text, summary.Event.Id);
            dialog.IsPrimaryButtonEnabled = issue is null;
            problem.Text = name.Text.Trim() == "" ? "" : issue ?? "";
            problem.Visibility = Ui.Show(problem.Text != "");
        }
        name.TextChanged += (_, _) => Check();
        Check();
        var now = name.Text;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || (now = name.Text.Trim()) == summary.Event.Name)
            return null;
        if (!await IsStillThereAsync(summary))
            return null;
        if (Data.Events.NameProblem(now, summary.Event.Id) is { } problemNow)
        {
            await Ui.MessageAsync("Nothing was changed", problemNow);
            return null;
        }
        return new EventDone($"Renamed {summary.Event.Name} to {now}.", Data.RenameEvent(summary.Event.Id, now));
    }

    /// <returns>Also the event it went into.</returns>
    public static async Task<(EventDone Done, string TargetId)?> MergeAsync(EventSummary summary)
    {
        var (name, count) = (summary.Event.Name, summary.Payments.Count);
        var others = EventSummary.All(Data).Where(e => e.Event.Id != summary.Event.Id).ToList();
        var dialog = Ui.Dialog($"Merge {name} into…", null!, "Merge");
        dialog.IsPrimaryButtonEnabled = false;
        EventSummary? target = null;
        var options = new StackPanel { Spacing = 8 };
        foreach (var other in others)
        {
            var now = $"{EventText.Payments(other.Payments.Count)} · {EventText.Total(other)}";
            var detail = Ui.Text(now, "MutedCaptionStyle");
            var option = new RadioButton
            {
                GroupName = "merge",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel { Children = { Ui.Text(other.Event.Name), detail } },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(option, $"{other.Event.Name}, {now}");
            option.Checked += (_, _) =>
            {
                target = other;
                detail.Text = $"{now} → {EventText.Payments(other.Payments.Count + count)} · {Money.Spent(other.Total + summary.Total)}";
                dialog.PrimaryButtonText = $"Merge into {other.Event.Name}";
                dialog.IsPrimaryButtonEnabled = true;
            };
            option.Unchecked += (_, _) => detail.Text = now;
            options.Children.Add(new Border { Style = Ui.Style("CardStyle"), Padding = new Thickness(12, 4, 12, 4), Child = option });
        }
        dialog.Content = new StackPanel
        {
            Spacing = 12,
            Width = 440,
            Children =
            {
                Ui.Text($"{(count == 0 ? "It has no payments." : $"Its {EventText.Payments(count)}, {EventText.Total(summary)}, {(count == 1 ? "moves" : "move")} to the event you pick.")} Then {name} is removed."),
                new ScrollViewer { Content = options, MaxHeight = 360 },
            },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || target is null)
            return null;
        // Merged into one that is gone, its payments would be in none.
        if (!await IsStillThereAsync(summary) || !await IsStillThereAsync(target))
            return null;
        return (new EventDone($"Merged {name} into {target.Event.Name}. The payments keep their categories and months.", Data.MergeEvent(summary.Event.Id, target.Event.Id)), target.Event.Id);
    }

    public static async Task<EventDone?> DeleteAsync(EventSummary shown)
    {
        // As it is now: the menu can have been open while a sync put payments in an empty event, and those are asked about.
        var summary = EventSummary.For(Data, shown.Event.Id) is { } now && now.Event.Id == shown.Event.Id ? now : shown;
        var (name, count) = (summary.Event.Name, summary.Payments.Count);
        if (count > 0 && await Ui.ShowAsync(Ui.Dialog($"Delete {name}?",
                Ui.Text($"Its {EventText.Payments(count)} {(count == 1 ? "stays in its category and month. Only the event goes, so it isn't in one any more." : "stay in their categories and months. Only the event goes, so they stop being grouped.")}"), "Delete event")) != ContentDialogResult.Primary)
            return null;
        return await IsStillThereAsync(summary) ? Deleted(summary) : null;
    }

    /// <summary>For the button that offers to delete an event after its last payment was taken out.</summary>
    public static async Task<EventDone?> DeleteEmptyAsync(string eventId, string name)
    {
        // That button can have been there for a while, and a sync can have filled the event or merged it.
        if (Data.Events.Resolve(eventId) == eventId && EventSummary.For(Data, eventId) is { Payments.Count: 0 } summary)
            return Deleted(summary);
        await Ui.MessageAsync("Nothing was deleted", $"{name} has payments again, or is gone already.");
        return null;
    }

    // A sync can have deleted or merged it while a question was open.
    private static async Task<bool> IsStillThereAsync(EventSummary summary)
    {
        if (Data.Events.Resolve(summary.Event.Id) == summary.Event.Id)
            return true;
        await Ui.MessageAsync("Nothing was changed", $"{summary.Event.Name} was deleted or merged on another PC in the meantime.");
        return false;
    }

    public static EventDone Deleted(EventSummary summary) => new($"Deleted {summary.Event.Name}." + summary.Payments.Count switch
    {
        0 => "",
        1 => " Its payment keeps its category and month.",
        var n => $" Its {n:N0} payments keep their categories and months.",
    }, Data.DeleteEvent(summary.Event.Id));

    /// <summary>Asks before payments leave the event they are in. True when none is in another, too.</summary>
    /// <param name="toId">Null for an event that is yet to be made.</param>
    public static async Task<bool> MayMoveAsync(IReadOnlyList<LedgerRow> rows, string? toId, string toName)
    {
        var moving = InOther(rows, toId);
        if (moving.Count == 0)
            return true;
        var only = moving[0];
        var isAll = moving.Count == rows.Count;
        var where = moving.Count == 1
            ? $"{only.Tx.Description}, {EventText.LongDate(only.Tx.Date)}, {EventText.Amount(only.Tx.Amount, only.Tx.Currency)} is in {Names(only)} now."
            : isAll && moving.Select(Names).Distinct().Count() == 1 ? $"They are in {Names(only)} now."
            : string.Join(", ", moving.GroupBy(Names).Select(g => $"{g.Count():N0} {(g.Count() == 1 ? "is" : "are")} in {g.Key}")) + " now.";
        return await Ui.ShowAsync(Ui.Dialog($"{(isAll ? "Move" : "Add")} {EventText.Payments(rows.Count)} to {toName}?", new StackPanel
        {
            Spacing = 12,
            Width = 440,
            Children =
            {
                Ui.Text($"{where} A payment belongs to one event at a time{(isAll ? "" : moving.Count == 1 ? ", so it moves" : ", so they move")}."),
                Ui.Text($"If {(moving.Count == 1 ? "it" : "one")} covers both, split it first: ⋯ › Split transaction… in Transactions, then choose an event for each line.", "MutedCaptionStyle"),
            },
        }, isAll ? $"Move to {toName}" : $"Add {EventText.Payments(rows.Count)}")) == ContentDialogResult.Primary;
    }

    /// <summary>Asks before several rows are added, unless the user turned that question off.</summary>
    /// <param name="transfers">How many more were chosen that can't be added.</param>
    public static Task<bool> MayAddAsync(IReadOnlyList<LedgerRow> rows, int transfers, string? toId, string toName)
    {
        var added = EventSummary.Of(rows.Select(Data.Counted), Data.Tree, Data.BaseCurrency, toId);
        var names = rows.Select(r => Suggestions.Merchant.Stem(Suggestions.Merchant.Text(r.Tx))).Distinct().ToList();
        var dates = rows.Select(r => r.Tx.Date).Distinct().Order().ToList();
        // "on 7, 13 and 18 Jul" while that is short.
        var when = dates.Count is > 1 and <= 5 && dates[0].Year == dates[^1].Year && dates[0].Month == dates[^1].Month
            ? $"on {string.Join(", ", dates.SkipLast(1).Select(d => d.Day))} and {Ui.ShortDate(dates[^1])}" : $"{(dates.Count == 1 ? "on " : "")}{EventText.Span(added)}";
        var text = $"{(names is [var name] ? name : EventText.Payments(rows.Count))} {when}, {EventText.Total(added)} in all. Their categories and months stay the same.";
        if (transfers > 0)
            text += $"\n\nThe other {(transfers == 1 ? "one is a transfer" : $"{transfers:N0} are transfers")} between your own accounts, which can't belong to an event.";
        if (EventSummary.For(Data, toId) is { } now)
            text += $"\n\n{toName} goes from {Money.Spent(now.Total)} to {Money.Spent(now.Total + added.Total)}.";
        return Question.BulkChange.AskAsync($"Add {(transfers > 0 ? $"{rows.Count:N0} of {rows.Count + transfers:N0} payments" : EventText.Payments(rows.Count))} to {toName}?", text, $"Add {EventText.Payments(rows.Count)}");
    }

    public static List<LedgerRow> InOther(IEnumerable<LedgerRow> rows, string? toId) => rows.Where(r => r.EventIds.Any(e => e != toId)).ToList();

    public static string Names(LedgerRow row) => string.Join(" and ", row.EventIds.Select(e => Data.Events.Find(e)?.Name).OfType<string>());
}
