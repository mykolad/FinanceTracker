using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Who owes whom, in the same words everywhere.</summary>
internal static class OwesText
{
    public const string Glyph = "\uE8D4";

    private static Workspace Data => AppServices.Workspace;

    private static string Partner => SharingText.Partner;

    /// <summary>What is counted, which stays the same when most statements are in another currency one day.</summary>
    public static string Currency => Data.Sharing.Start?.Currency ?? Data.BaseCurrency;

    public static string Sum(decimal amount) => Money.Format(amount, Currency);

    public static string Page => $"You and {Partner}";

    /// <summary>"Anna owes you €124.50".</summary>
    public static string Says(decimal total, string? currency = null) => total > 0 ? $"{Partner} owes you {Money.Format(total, currency ?? Currency)}" : total < 0 ? $"You owe {Partner} {Money.Format(-total, currency ?? Currency)}" : $"You and {Partner} are even";

    /// <summary>"Anna owed you €124.50", of a month that is over.</summary>
    public static string Were(decimal total) => total > 0 ? $"{Partner} owed you {Sum(total)}" : total < 0 ? $"You owed {Partner} {Sum(-total)}" : $"You and {Partner} were even";

    /// <summary>The same for the whole count, which can be at zero because the two settled up.</summary>
    public static string Says(Owed owed) => owed.Total == 0 && owed.Moves[0].Kind == OwedMoveKind.Settled ? $"You and {Partner} are settled" : Says(owed.Total);

    /// <summary>"Anna owes you €102.00 now.", or nothing where nothing is counted.</summary>
    public static string Now() => Owed.For(Data) is { } owed ? $" {Says(owed)} now." : "";

    /// <summary>"Then Anna owes you €102.00 (now Anna owes you €124.50)."</summary>
    public static string Then(Owed? then) => then is null || Owed.For(Data) is not { } now ? "" : now.Total == then.Total && (now.Total == 0 || now.Start.Currency == then.Start.Currency) ? $"Who owes whom stays the same: {Says(now.Total, now.Start.Currency)}." : $"Then {Inside(Says(then.Total, then.Start.Currency))} (now {Inside(Says(now.Total, now.Start.Currency))}).";

    // In the middle of a sentence, where only a name keeps its capital.
    internal static string Inside(string text) => text.StartsWith("You ", StringComparison.Ordinal) ? "you" + text[3..] : text;

    /// <summary>"Anna paid €100.00 in cash, €50.00 let go".</summary>
    public static string HowSettled(SettleMark mark) => string.Join(", ", new[]
    {
        mark.InCash == 0 ? "" : $"{(mark.InCash > 0 ? $"{Partner} paid" : "you paid")} {Sum(Math.Abs(mark.InCash))} in cash",
        mark.LetGo == 0 ? "" : $"{Sum(Math.Abs(mark.LetGo))} let go",
    }.Where(t => t != ""));

    /// <summary>"Anna paid you back" or "You paid Anna".</summary>
    public static string Direction(decimal amount) => amount > 0 ? $"{Partner} paid you back" : $"You paid {Partner}";

    /// <summary>Whether a row can be the two paying each other back: not in another currency or on a joint account, as those aren't in the balance.</summary>
    public static bool CanPayBack(LedgerRow row) => Data.CanPayBack(row);

    /// <summary>A payment from or to the partner that nobody has said anything about. Filed as a transfer it is asked about too: the partner's account isn't the user's own.</summary>
    public static bool IsAsked(LedgerRow row) => Data.AsksPayingBack(row);

    /// <summary>Whether a row waits for the user: for its category, or for the answer whether it is paying back.</summary>
    public static bool IsOpen(LedgerRow row) => row.NeedsReview || IsAsked(row);

    /// <summary>Who is on the other side of a row, as its statement has it.</summary>
    public static string NameOn(LedgerRow row) => row.Tx.Counterparty != "" ? row.Tx.Counterparty : row.Tx.Description;

    public static EventDone PayBack(IReadOnlyList<LedgerRow> rows, bool isSure = false)
    {
        var row = rows[0];
        // The first one says what the partner is called at the bank. A bank's general wording doesn't.
        var name = Data.Sharing.Payee != "" || !Merchant.IsNamed(row.Tx) ? null : NameOn(row);
        var undo = Data.SetPayingBack(rows.Select(r => r.Id), true, name, isSure);
        if (rows.Count > 1)
            return new EventDone($"{rows.Count:N0} payments counted as paying back, so they are neither income nor spending.{Now()}", undo);
        return new EventDone($"Counted as {(row.Tx.Amount > 0 ? $"{Partner} paying you back" : $"you paying {Partner}")}, so it isn't {(row.Tx.Amount > 0 ? "income" : "spending")}.{Now()}", undo);
    }

    /// <summary>
    /// What the partner paid back in the month the count starts in, while it starts at nothing owed. That is often for the month before,
    /// and then it was owed at the start. 0 when there is nothing to ask.
    /// </summary>
    public static decimal PaidForBefore(LedgerRow row) => row.Tx.Amount > 0 && Data.Sharing.Start is { Owed: 0 } start && YearMonth.Of(row.Tx.Date) == YearMonth.Of(start.From) && Owed.For(Data) is { } owed && owed.Moves.Any(m => m.Row?.Id == row.Id)
        ? owed.Moves.Where(m => m.Kind == OwedMoveKind.PaidBack && YearMonth.Of(m.Date) == YearMonth.Of(start.From)).Sum(m => -m.Effect) : 0;

    public static EventDone NotPayBack(IReadOnlyList<LedgerRow> rows)
    {
        if (rows.Count > 1)
            return new EventDone($"{rows.Count:N0} payments aren't paying back. They count in your income and spending once they have a category.{Now()}", Data.SetPayingBack(rows.Select(r => r.Id), false));
        var row = rows[0];
        var undo = Data.SetPayingBack([row.Id], false);
        return new EventDone($"{Money.Signed(row.Tx.Amount, row.Tx.Currency)} on {Ui.ShortDate(row.Tx.Date)} isn't paying back. It counts in your {(row.Tx.Amount > 0 ? "income" : "spending")} once it has a category.{Now()}", undo);
    }
}

/// <summary>The questions on the page about the two. Each returns what was done, or null.</summary>
internal static class OwesDialogs
{
    private static Workspace Data => AppServices.Workspace;

    private static string Partner => SharingText.Partner;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>Something the partner paid that is shared, or for the user alone.</summary>
    /// <param name="payment">The one to change, or null for a new one.</param>
    /// <param name="month">The one being looked at. A new payment starts with its last day, or with today while it isn't over.</param>
    public static async Task<EventDone?> PaidAsync(PartnerPayment? payment = null, YearMonth? month = null)
    {
        var start = month is { } m && new DateOnly(m.Year, m.Month, DateTime.DaysInMonth(m.Year, m.Month)) is var last && last < Today ? last : Today;
        var sharing = Data.Sharing;
        var kinds = sharing.Kinds.ToList();
        var wasAlone = sharing.Resolve(payment?.KindId) == Sharing.ForUser;
        var what = new TextBox { Text = payment?.What ?? "", PlaceholderText = "Winter shoes", MaxLength = 100 };
        var date = SharingDialogs.Dates(payment?.Date ?? start);
        var amount = new TextBox { Text = payment is null ? "" : Money.ForBox(payment.Amount), PlaceholderText = Money.ForBox(0), TextAlignment = TextAlignment.Right };
        var kind = new ComboBox { ItemsSource = kinds.Select(k => k.Name).ToList(), SelectedIndex = wasAlone ? 0 : kinds.FindIndex(k => k.Id == sharing.Resolve(payment?.KindId)), PlaceholderText = "Private, since its kind was deleted", HorizontalAlignment = HorizontalAlignment.Stretch };
        var kindWas = kind.SelectedIndex;
        // A group of its own, as another dialog can still be there.
        var group = Guid.NewGuid().ToString("N");
        RadioButton Segment(string text, bool isOn) => new() { Content = text, GroupName = group, Style = Ui.Style("SegmentStyle"), IsChecked = isOn };
        var (shared, alone) = (Segment(Tags.Shared, !wasAlone), Segment("You alone", wasAlone));
        var paidFor = new Border { Style = Ui.Style("SegmentTrackStyle"), HorizontalAlignment = HorizontalAlignment.Left, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { shared, alone } } };
        AutomationProperties.SetName(paidFor.Child, "Paid for");
        var ofKind = Ui.Labelled("Kind", kind);
        var category = new CategoryButton { SelectedId = Data.Tree.Leaf(payment?.CategoryId)?.Id, Options = new PickerOptions(AllowUncategorized: true), HorizontalAlignment = HorizontalAlignment.Stretch };
        // One that was typed in another currency stays in it.
        var currency = payment?.Currency ?? OwesText.Currency;
        var preview = SharingDialogs.Preview();
        var dialog = Ui.Dialog(payment is null ? $"Add a payment {Partner} made" : $"Change a payment {Partner} made", null!, payment is null ? "Add payment" : "Save");
        var id = payment?.Id ?? AppRule.NewId();
        PartnerPayment? Typed()
        {
            if (what.Text.Trim() == "" || SharingDialogs.Day(date) is not { } day || !Money.TryParse(amount.Text, out var sum) || sum <= 0 || sum != Math.Round(sum, 2))
                return null;
            // Left as it was, it stays as stored: a kind that was deleted can come back with an undo.
            var kindId = alone.IsChecked == true ? Sharing.ForUser : payment is not null && !wasAlone && kind.SelectedIndex == kindWas ? payment.KindId : kinds[kind.SelectedIndex].Id;
            return new PartnerPayment(id, day, what.Text.Trim(), sum, kindId, category.SelectedId, currency);
        }
        void Check()
        {
            ofKind.Visibility = Ui.Show(alone.IsChecked != true && (sharing.HasKinds || kindWas < 0));
            var isSpending = category.SelectedId is not { } c || Data.Tree.SectionOf(c) == CategoryTree.Spending;
            var typed = Typed();
            dialog.IsPrimaryButtonEnabled = typed is not null && isSpending;
            if (!isSpending)
            {
                SharingDialogs.Say(preview, "Choose a category of spending.");
                return;
            }
            if (typed is null)
            {
                SharingDialogs.Say(preview, "Fill in what it was for, the date and the amount.");
                return;
            }
            if (sharing.Find(sharing.Resolve(typed.KindId)) is not { } counts)
            {
                SharingDialogs.Say(preview, "Its kind became Private, so it is in no total. Choose a kind to count it again.");
                return;
            }
            var countedIn = YearMonth.Of(typed.Date);
            var others = Data.PartnerPayments.Where(p => p.Id != id).Append(typed).ToList();
            SharingDialogs.Say(preview,
                (counts.Id == Sharing.ForUser ? $"All of it is yours: {Money.Format(typed.Amount, currency)}. " : $"Your share: {Money.Format(sharing.Mine(typed.Amount, counts.Id, typed.Date), currency)} ({SharingText.Pair(counts.On(typed.Date).Mine)}). ")
                    + (typed.CategoryId is null ? "Without a category it isn't in Summary, only here."
                        // Summary is in the currency most statements are in, and the balance in the one it began with.
                        : currency != Data.BaseCurrency ? $"Summary counts {Data.BaseCurrency} only, so it isn't there."
                        : Data.Months.Contains(countedIn) ? $"Counts in your spending for {countedIn.Label}." : $"It is in Summary once {countedIn.Label} has statements."),
                sharing.Start is not { } counted ? "" : currency != counted.Currency ? $"Who owes whom is counted in {counted.Currency}, so it isn't in the balance."
                    : typed.Date < counted.From ? $"It is before {EventText.LongDate(counted.From)}, where the count starts, so nobody owes anything for it." : OwesText.Then(Owed.For(Data, added: others)));
        }
        what.TextChanged += (_, _) => Check();
        amount.TextChanged += (_, _) => Check();
        date.DateChanged += (_, _) => Check();
        foreach (var choice in new[] { shared, alone })
            choice.Checked += (_, _) => Check();
        var (isKindPicked, isFollowing) = (false, false);
        kind.SelectionChanged += (_, _) =>
        {
            isKindPicked |= !isFollowing;
            Check();
        };
        category.Picked += (_, _) =>
        {
            // The category's usual kind, until the user picks one.
            if (payment is null && !isKindPicked && category.SelectedId is { } picked)
            {
                isFollowing = true;
                kind.SelectedIndex = Math.Max(0, kinds.FindIndex(k => k.Id == sharing.Resolve(Data.Tree.DefaultKind(picked))));
                isFollowing = false;
            }
            Check();
        };
        Check();
        var content = new StackPanel
        {
            Spacing = 14,
            Width = 440,
            Children =
            {
                Ui.Text($"For what {Partner} paid from their own money, for both of you or only for you. It isn't in your statements, so it's marked as added by you."),
                Ui.Labelled("What for", what),
                SharingDialogs.Side(Ui.Labelled("Date", date), Ui.Labelled($"Amount ({currency})", amount)),
            },
        };
        content.Children.Add(SharingDialogs.Side(Ui.Labelled("Paid for", paidFor), ofKind));
        content.Children.Add(Ui.Labelled("Category (optional)", category));
        content.Children.Add(SharingDialogs.Framed(preview));
        dialog.Content = content;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Typed() is not { } done || !Data.Sharing.HasRatio)
            return null;
        return Save(done, payment is null);
    }

    internal static EventDone Save(PartnerPayment payment, bool isNew)
    {
        var undo = Data.SavePartnerPayment(payment);
        return new EventDone($"{(isNew ? "Added" : "Saved")} {payment.What}, {Money.Format(payment.Amount, payment.Currency)} that {Partner} paid.{OwesText.Now()}", undo);
    }

    public static EventDone Delete(PartnerPayment payment)
    {
        var undo = Data.DeletePartnerPayment(payment.Id);
        return new EventDone($"Deleted {payment.What}, {Money.Format(payment.Amount, payment.Currency)} that {Partner} paid.{OwesText.Now()}", undo);
    }

    public static EventDone Stop() => new("Who owes whom isn't counted any more. What you added and marked is kept. You can start again in Settings › Sharing costs.", Data.SetOweStart(null));

    /// <summary>Where the count starts, or that there is none.</summary>
    /// <param name="owed">What to fill in as already owed on that day, for the user to check.</param>
    public static async Task<EventDone?> StartAsync(decimal owed = 0)
    {
        var now = Data.Sharing.Start;
        var latest = Data.Months is [var last, ..] ? last : YearMonth.Of(Today);
        var even = new RadioButton { GroupName = "start", IsChecked = owed == 0 && (now is null or { Owed: 0 }), Content = new StackPanel { Children = { Ui.Text($"Start at {OwesText.Sum(0)}"), Ui.Text("You were even on that day.", "MutedCaptionStyle") } } };
        var owing = new RadioButton { GroupName = "start", IsChecked = owed != 0 || now is { Owed: not 0 }, Content = new StackPanel { Children = { Ui.Text("Start with an amount already owed"), Ui.Text("Such as for costs before that day that were paid back after it.", "MutedCaptionStyle") } } };
        var none = new RadioButton { GroupName = "start", Content = new StackPanel { Children = { Ui.Text("Don't count who owes whom"), Ui.Text("Shared and Private stay on. This page goes away.", "MutedCaptionStyle") } }, Visibility = Ui.Show(now is not null) };
        var who = new ComboBox { ItemsSource = new[] { $"{Partner} owes you", $"You owe {Partner}" }, SelectedIndex = now is { Owed: < 0 } ? 1 : 0 };
        AutomationProperties.SetName(who, "Who owes whom");
        var amount = new TextBox { Text = owed != 0 ? Money.ForBox(owed) : now is { Owed: not 0 } ? Money.ForBox(Math.Abs(now.Owed)) : "", PlaceholderText = Money.ForBox(0), Width = 120, TextAlignment = TextAlignment.Right };
        // Before the first statement nothing says which currency the totals will be in, and one chosen then can have been the wrong one.
        var currencies = !Data.HasBaseCurrency ? Money.Currencies.Union([Data.BaseCurrency, now?.Currency ?? Data.BaseCurrency]).ToList() : now is not null && now.Currency != Data.BaseCurrency ? [Data.BaseCurrency, now.Currency] : new List<string>();
        var pick = new ComboBox { ItemsSource = currencies, SelectedItem = now is { Owed: not 0 } || Data.HasBaseCurrency ? OwesText.Currency : Money.Expected, Visibility = Ui.Show(currencies.Count > 0) };
        AutomationProperties.SetName(pick, "Currency");
        string Currency() => currencies.Count > 0 ? (string)pick.SelectedItem : OwesText.Currency;
        // What a start without a currency goes by for now.
        static OweStart InFull(OweStart start) => start.Currency == "" ? start with { Currency = Data.BaseCurrency } : start;
        void NameAmount() => AutomationProperties.SetName(amount, $"Amount in {Currency()}");
        NameAmount();
        var amounts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(28, 0, 0, 0), Children = { who, amount, pick } };
        var date = SharingDialogs.Dates(now?.From ?? new DateOnly(latest.Year, latest.Month, 1));
        var on = Ui.Labelled("From", date);
        var preview = SharingDialogs.Preview();
        var dialog = Ui.Dialog("Where should the count start?", null!, "Save starting point");
        OweStart? Typed() => SharingDialogs.Day(date) is not { } day ? null : even.IsChecked == true ? new OweStart(day, 0, Data.HasBaseCurrency ? OwesText.Currency : "")
            : Money.TryParse(amount.Text, out var sum) && sum > 0 && sum == Math.Round(sum, 2) ? new OweStart(day, who.SelectedIndex == 0 ? sum : -sum, Currency()) : null;
        void Check()
        {
            var isNone = none.IsChecked == true;
            amounts.Visibility = Ui.Show(owing.IsChecked == true);
            on.Visibility = Ui.Show(!isNone);
            // Another PC can turn sharing off while this is open.
            if (!Data.Sharing.HasRatio)
            {
                dialog.IsPrimaryButtonEnabled = false;
                SharingDialogs.Say(preview, "Shared and Private was turned off on another PC, so nothing can be counted now.");
                return;
            }
            dialog.IsPrimaryButtonEnabled = isNone || (Typed() is { } start && InFull(start) != now);
            SharingDialogs.Say(preview, isNone ? "What you added and marked is kept for when you count again."
                : Typed() is not { } typed ? "Fill in the date and the amount."
                : $"Payments before {EventText.LongDate(typed.From)} don't count. {(now is null ? Owed.For(Data, start: InFull(typed)) is { } then ? $"Then {OwesText.Inside(OwesText.Says(then.Total, then.Start.Currency))}." : "" : OwesText.Then(Owed.For(Data, start: InFull(typed))))}");
        }
        pick.SelectionChanged += (_, _) => { NameAmount(); Check(); };
        foreach (var choice in new[] { even, owing, none })
            choice.Checked += (_, _) => Check();
        who.SelectionChanged += (_, _) => Check();
        amount.TextChanged += (_, _) => Check();
        date.DateChanged += (_, _) => Check();
        Check();
        dialog.Content = new StackPanel
        {
            Spacing = 10,
            Width = 420,
            Children = { Ui.Text("Earlier months then don't count, so years of history don't turn into a large debt."), even, owing, amounts, none, on, SharingDialogs.Framed(preview) },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || !Data.Sharing.HasRatio)
            return null;
        if (none.IsChecked == true)
            return Stop();
        if (Typed() is not { } chosen)
            return null;
        var undo = Data.SetOweStart(chosen);
        return new EventDone($"The count starts on {EventText.LongDate(chosen.From)}.{OwesText.Now()}", undo);
    }

    public static async Task<EventDone?> SettleAsync()
    {
        if (Owed.For(Data) is not { } now)
            return null;
        var cash = new RadioButton { GroupName = "settled", IsChecked = true };
        var letGo = new RadioButton { GroupName = "settled", Content = new StackPanel { Children = { Ui.Text("Let it go"), Ui.Text("You agreed it's even. Nobody pays anything.", "MutedCaptionStyle") } } };
        // Not before the count, where it would do nothing.
        var date = SharingDialogs.Dates(Today < now.Start.From ? now.Start.From : Today, now.Start.From);
        var lead = SharingDialogs.Preview();
        var note = Ui.Text("", "MutedCaptionStyle");
        var dialog = Ui.Dialog($"Settled up with {Partner}?", null!, "Mark as settled");
        decimal Then() => SharingDialogs.Day(date) is { } day ? Owed.For(Data, until: day)?.Total ?? 0 : 0;
        // What the question says, which is what is written down.
        var shown = 0m;
        void Check()
        {
            var total = shown = Then();
            dialog.IsPrimaryButtonEnabled = total != 0;
            cash.Content = new StackPanel { Children = { Ui.Text(total >= 0 ? $"{Partner} paid you {OwesText.Sum(total)} in cash" : $"You paid {Partner} {OwesText.Sum(-total)} in cash"), Ui.Text("Use this when the money didn't go through your accounts.", "MutedCaptionStyle") } };
            var day = SharingDialogs.Day(date) is { } d ? EventText.LongDate(d) : "that day";
            SharingDialogs.Say(lead, total == 0 ? $"You were even on {day}, so there is nothing to settle." : $"{OwesText.Says(total)}{(SharingDialogs.Day(date) == Today ? "" : $" on {day}")}. How was it settled?");
            if (!Data.Sharing.HasRatio)
                SharingDialogs.Say(lead, "Shared and Private was turned off on another PC, so there is nothing to settle now.");
            note.Text = $"The balance starts again at {OwesText.Sum(0)} after {day}. Nothing is deleted, and you can undo it from Payments between you. If the money comes by bank, count that transfer as paying back instead.";
        }
        date.DateChanged += (_, _) => Check();
        // A change from another PC can alter the sum, or who owes whom, while this is open. Then ask again.
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (Then() == shown)
                return;
            e.Cancel = true;
            Check();
            note.Text = $"The sum has just changed, as something came in from another PC. Check it and mark it again. {note.Text}";
        };
        Check();
        dialog.Content = new StackPanel { Spacing = 12, Width = 420, Children = { lead, cash, letGo, Ui.Labelled("On", date), note } };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || SharingDialogs.Day(date) is not { } chosen || shown == 0)
            return null;
        return Settle(chosen, shown, letGo.IsChecked == true);
    }

    internal static EventDone Settle(DateOnly date, decimal owed, bool isLetGo)
    {
        var undo = Data.SettleUp(date, owed, isLetGo);
        return new EventDone($"Marked as settled on {EventText.LongDate(date)}.{OwesText.Now()}", undo);
    }
}
