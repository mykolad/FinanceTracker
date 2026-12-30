using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>What the screens say about ratios in the same words.</summary>
internal static class SharingText
{
    private static Workspace Data => AppServices.Workspace;

    public static string Partner => Data.Sharing.Partner is { Length: > 0 } name ? name : "Partner";

    /// <summary>"You 1/3 · Anna 2/3".</summary>
    public static string Pair(Ratio mine) => mine.Mine == 0 ? $"{Partner} pays all of it" : mine.Mine == mine.Of ? "All yours" : $"You {mine} · {Partner} {mine.Other}";

    /// <summary>"Holidays" where there are several kinds. With one it has no name.</summary>
    public static string Name(SharedKind kind) => Data.Sharing.HasKinds ? kind.Name : "The ratio";

    /// <summary>What it is called where one is picked. With one kind that is only Shared.</summary>
    public static string Label(SharedKind kind) => kind == Data.Sharing.Usual && !Data.Sharing.HasKinds ? Tags.Shared : kind.Name;

    /// <summary>"Since 15 Nov 2026 · 1 change".</summary>
    public static string Since(SharedKind kind) => kind.Now.From is not { } from ? "For all payments"
        : $"{(from > DateOnly.FromDateTime(DateTime.Today) ? "From" : "Since")} {EventText.LongDate(from)} · {(kind.Steps.Count == 2 ? "1 change" : $"{kind.Steps.Count - 1} changes")}";

    /// <summary>What the figures on a page count, in one line.</summary>
    /// <param name="kinds">The kinds of shared there are in the figures.</param>
    public static string Showing(string? tag, bool mine, IReadOnlyCollection<string> kinds, DateOnly first, DateOnly last, int added = 0)
    {
        if (tag == Tags.Private)
            return "Private only. Every amount here is all yours.";
        if (!mine)
            return $"{(tag is null ? "Whole costs" : "Shared, whole cost")}: what is shared counts in full, also {Partner}'s part of it{(added > 0 ? $" and {(added == 1 ? "1 payment" : $"{added:N0} payments")} {Partner} made" : "")}.";
        // More changes than anyone reads in a line are in Settings.
        var used = Data.Sharing.Kinds.Where(k => kinds.Contains(k.Id)).ToList();
        var ratios = used.Count == 0 ? "" : used.Any(k => k.Between(first, last).Count > 2) ? ", each payment at the ratio of its own date"
            : ": " + string.Join(", ", used.Select(k => $"{(Data.Sharing.HasKinds ? k.Name + " " : "")}{In(k, first, last)}"));
        var forPartner = kinds.Contains(Sharing.ForPartner) ? $" What you bought for {Partner} alone isn't in it." : "";
        var forUser = kinds.Contains(Sharing.ForUser) ? $" What {Partner} bought for you alone counts in full." : "";
        return tag is null ? $"What is yours: Private in full, plus your share of shared costs{ratios}.{forPartner}{forUser}" : $"Your share of shared costs{ratios}. {Partner}'s part is left out.{forUser}";
    }

    /// <summary>"1/3 until 14 Nov and 1/2 from 15 Nov", for the days between two.</summary>
    public static string In(SharedKind kind, DateOnly first, DateOnly last)
    {
        var steps = kind.Between(first, last);
        return string.Join(" and ", steps.Select((s, i) => steps.Count == 1 ? $"{s.Mine}"
            : i == 0 ? $"{s.Mine} until {Day(steps[1].From!.Value.AddDays(-1))}" : $"{s.Mine} from {Day(s.From!.Value)}"));

        string Day(DateOnly date) => first.Year == last.Year ? Ui.ShortDate(date) : EventText.LongDate(date);
    }
}

/// <summary>Chooses the user's share: the common fractions, or any other typed in.</summary>
internal sealed partial class RatioPicker : UserControl
{
    private static readonly Ratio[] Common = [Ratio.Half, new(1, 3), new(2, 3), new(1, 4), new(3, 4), new(2, 5), new(3, 5)];
    private readonly ComboBox _choice = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _typed = new() { PlaceholderText = "3/7 or 45%", Margin = new Thickness(0, 6, 0, 0) };

    public RatioPicker(Ratio start, Func<string> partner)
    {
        IsTabStop = false;
        Show(partner());
        AutomationProperties.SetName(_choice, "Your share");
        AutomationProperties.SetName(_typed, "Your share, as a fraction or a percentage");
        var index = Array.IndexOf(Common, start);
        _choice.SelectedIndex = index >= 0 ? index : Common.Length;
        _typed.Text = index >= 0 ? "" : start.ToString();
        _typed.Visibility = Ui.Show(index < 0);
        Content = new StackPanel { Children = { _choice, _typed } };
        _choice.SelectionChanged += (_, _) =>
        {
            if (_choice.SelectedIndex < 0)
                return;
            _typed.Visibility = Ui.Show(_choice.SelectedIndex == Common.Length);
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _typed.TextChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? Changed;

    /// <summary>Null while what is typed isn't a share.</summary>
    public Ratio? Chosen => _choice.SelectedIndex < Common.Length ? Common[_choice.SelectedIndex] : Ratio.TryRead(_typed.Text, out var typed) ? typed : null;

    /// <summary>Shows the other part under the partner's name.</summary>
    public void Show(string partner)
    {
        var index = _choice.SelectedIndex;
        _choice.ItemsSource = Common.Select(r => r == Ratio.Half ? "1/2 – half each" : $"{r} – {partner} {r.Other}").Append("Other…").ToList();
        _choice.SelectedIndex = index;
    }
}

/// <summary>The questions about ratios and kinds of shared. Each returns what was done, or null.</summary>
internal static class SharingDialogs
{
    private static Workspace Data => AppServices.Workspace;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    // At noon, so no time zone turns it into the day before.
    internal static DateTimeOffset Moment(DateOnly day) => new(day.ToDateTime(new TimeOnly(12, 0)));

    internal static CalendarDatePicker Dates(DateOnly start, DateOnly? first = null, DateOnly? last = null) => new()
    {
        Date = Moment(start), MinDate = Moment(first ?? new DateOnly(2000, 1, 1)), MaxDate = Moment(last ?? new DateOnly(2099, 12, 31)),
        DateFormat = "{day.integer} {month.abbreviated} {year.full}", FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday, HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    internal static DateOnly? Day(CalendarDatePicker picker) => picker.Date is { } date ? DateOnly.FromDateTime(date.Date) : null;

    /// <summary>What a choice comes to, read out when it changes.</summary>
    internal static TextBlock Preview()
    {
        var text = Ui.Text("");
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        return text;
    }

    internal static void Say(TextBlock preview, params string[] lines)
    {
        var text = string.Join("\n", lines.Where(l => l != ""));
        if (preview.Text == text)
            return;
        preview.Text = text;
        FrameworkElementAutomationPeer.FromElement(preview)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    internal static Grid Side(FrameworkElement left, FrameworkElement right)
    {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() }, Children = { left, right } };
    }

    internal static Border Framed(TextBlock preview) => new() { Style = Ui.Style("MonoBoxStyle"), Child = preview };

    private static string Payments(int count) => count == 1 ? "1 shared payment" : $"{count:N0} shared payments";

    /// <summary>"3 shared payments change. Anna's share of them goes from €108.90 to €130.68." And what that does to who owes whom.</summary>
    private static string Changes(SharedKind kind, IEnumerable<RatioStep> steps)
    {
        var after = steps.ToList();
        var change = SharingChange.Of(Data, kind, after);
        var joint = change.JointPayments == 0 ? "" : $"Your share of {(change.JointPayments == 1 ? "1 payment" : $"{change.JointPayments:N0} payments")} from a joint account changes{(change.Payments == 0 ? "" : " too")}.";
        return (change.Payments == 0 ? change.JointPayments > 0 ? joint : "None of your payments so far change."
            : $"{Payments(change.Payments)} {(change.Payments == 1 ? "changes" : "change")}. {SharingText.Partner}'s share of {(change.Payments == 1 ? "it" : "them")} goes from {Money.Base(change.Before)} to {Money.Base(change.After)}. {joint}".TrimEnd())
            + (Data.Sharing.Start is null ? "" : "\n" + OwesText.Then(Owed.For(Data, Data.Sharing.With(kind.Id, after))));
    }

    /// <summary>Asks who costs are shared with, and the first ratio.</summary>
    /// <param name="canCount">Whether to ask about counting who owes whom as well.</param>
    public static async Task<EventDone?> StartAsync(bool canCount = true)
    {
        var name = new TextBox { Text = Data.StoredPartner, PlaceholderText = "First name", MaxLength = 40 };
        var ratio = new RatioPicker(Ratio.Half, () => name.Text.Trim() is { Length: > 0 } n ? n : "the other");
        var dialog = Ui.Dialog("Who do you share costs with?", null!, "Done", "Not now");
        var latest = Data.Months is [var last, ..] ? last : YearMonth.Of(Today);
        var count = new CheckBox { Content = "Count who owes whom, from", IsChecked = canCount };
        var from = Dates(new DateOnly(latest.Year, latest.Month, 1));
        AutomationProperties.SetName(from, "Count who owes whom from");
        var who = new ComboBox { ItemsSource = new[] { "They owe you", "You owe them" }, SelectedIndex = 0 };
        AutomationProperties.SetName(who, "Who owes whom on that day");
        var amount = new TextBox { PlaceholderText = Money.ForBox(0), Width = 120, TextAlignment = TextAlignment.Right };
        AutomationProperties.SetName(amount, $"Amount already owed on that day, in {Data.BaseCurrency}");
        // Nothing typed is nothing owed.
        decimal? Owed() => amount.Text.Trim() == "" ? 0 : Money.TryParse(amount.Text, out var sum) && sum >= 0 && sum == Math.Round(sum, 2) ? who.SelectedIndex == 0 ? sum : -sum : null;
        // In the setup the name can stay empty, as it can where half each is suggested.
        void Check() => dialog.IsPrimaryButtonEnabled = (name.Text.Trim() != "" || !canCount) && ratio.Chosen is not null && (count.IsChecked != true || (Day(from) is not null && Owed() is not null));
        count.Click += (_, _) => { from.IsEnabled = who.IsEnabled = amount.IsEnabled = count.IsChecked == true; Check(); };
        amount.TextChanged += (_, _) => Check();
        from.DateChanged += (_, _) => Check();
        name.TextChanged += (_, _) => { ratio.Show(name.Text.Trim() is { Length: > 0 } n ? n : "the other"); Check(); };
        ratio.Changed += (_, _) => Check();
        Check();
        var owed = Ui.Labelled("Already owed on that day, such as for the month before (empty if nothing)", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { who, amount } });
        owed.Visibility = Ui.Show(canCount);
        dialog.Content = new StackPanel
        {
            Spacing = 14,
            Width = 420,
            Children =
            {
                Ui.Text("Offworld Budget only reads your own statements. Their name is only used on these screens."),
                Ui.Labelled("Their name", name),
                Ui.Labelled("Your share of shared costs", ratio),
                new StackPanel { Spacing = 4, Children = { count, from }, Visibility = Ui.Show(canCount) },
                owed,
                Ui.Text("You can change all of this in Settings › Sharing costs. A new share can apply from a date, and what was before it stays as it is.", "MutedCaptionStyle"),
            },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || ratio.Chosen is not { } mine)
            return null;
        var undo = Data.StartSharing(name.Text, mine, count.IsChecked == true && Day(from) is { } day ? new OweStart(day, Owed() ?? 0, Data.BaseCurrency) : null);
        return new EventDone($"Shared costs are {SharingText.Pair(mine)}. Summary counts your share now.", undo);
    }

    /// <summary>
    /// Opens the ratio as it is set, with the date it started, so that what was just saved is there to see and to correct. A ratio that
    /// is another one from some day on is a choice of its own, as it leaves everything before that day alone.
    /// </summary>
    /// <param name="isSetup">In the first setup there is nothing yet that a date could protect, so none is asked for.</param>
    public static async Task<EventDone?> ChangeAsync(SharedKind kind, bool isSetup = false)
    {
        var now = kind.Now;
        var earlier = kind.Steps.Count > 1 ? kind.Steps[^2] : null;
        var start = new DateOnly(Today.Year, Today.Month, 1);
        if (now.From >= start)
            start = now.From < Today ? Today : now.From.Value.AddDays(1);
        var ratio = new RatioPicker(now.Mine, () => SharingText.Partner);
        var since = Dates(now.From ?? start, earlier?.From?.AddDays(1));
        var always = new CheckBox { Content = "For all payments, also the earlier ones" };
        var from = Dates(start);
        var correct = new RadioButton { Content = "Correct what is set", GroupName = "change ratio", IsChecked = true };
        var later = new RadioButton { Content = "Set a new share from a date on", GroupName = "change ratio" };
        var preview = Preview();
        var dialog = Ui.Dialog(Data.Sharing.HasKinds ? $"Your share of {kind.Name}" : "Your share of shared costs", null!, "Save");
        var sinceBox = Ui.Labelled("Since", since);
        var fromBox = Ui.Labelled("From which date?", from);
        var all = Ui.Labelled("Applies to", Ui.Text("All payments"));
        // The date of the ratio as corrected. Null is for all payments.
        DateOnly? Since() => earlier is null || always.IsChecked == true ? null : Day(since);
        // Kept here, as the button that is left may still be checked while the other one says that it is.
        var isNew = false;
        void Check()
        {
            fromBox.Visibility = Ui.Show(isNew);
            sinceBox.Visibility = Ui.Show(!isNew && earlier is not null);
            all.Visibility = Ui.Show(!isNew && earlier is null);
            always.Visibility = Ui.Show(!isNew && earlier is not null);
            since.IsEnabled = always.IsChecked != true;
            dialog.IsPrimaryButtonEnabled = false;
            if (ratio.Chosen is not { } mine)
                Say(preview, "Type your share as a fraction, such as 3/7, or as a percentage.");
            else if (isNew)
                CheckNew(mine);
            else if (earlier is not null && always.IsChecked != true && Day(since) is null)
                Say(preview, "Pick a date.");
            else if (mine == now.Mine && Since() == now.From)
                Say(preview, earlier is null ? "This is what is set now. Choose another share to correct it." : "This is what is set now. Change the share or the date to correct it.");
            else
            {
                dialog.IsPrimaryButtonEnabled = true;
                var at = Since();
                Say(preview, at is { } day ? $"Payments before {EventText.LongDate(day)} {(kind.Steps.Count > 2 ? "go by the ratios set before it" : $"are at {SharingText.Pair(earlier!.Mine)}")}." : $"All payments are at {SharingText.Pair(mine)}.",
                    isSetup && Data.Rows.Count == 0 ? "" : Changes(kind, at is null ? [kind.Steps[0] with { Mine = mine }] : [.. kind.Steps.SkipLast(1), now with { From = at, Mine = mine }]));
            }
        }
        void CheckNew(Ratio mine)
        {
            if (Day(from) is not { } day)
            {
                Say(preview, "Pick a date.");
                return;
            }
            if (kind.On(day).Mine == mine)
            {
                Say(preview, $"It is {SharingText.Pair(mine)} on {EventText.LongDate(day)} already. Choose another share.");
                return;
            }
            dialog.IsPrimaryButtonEnabled = true;
            var steps = Sharing.InOrder([.. kind.Steps.Where(s => s.From != day), new RatioStep("", day, mine)]);
            var next = steps.FirstOrDefault(s => s.From > day);
            var month = new YearMonth(day.Year, day.Month);
            var kept = kind.On(day.AddDays(-1));
            var hasTwo = day.Day > 1 && kept.Mine != mine;
            Say(preview, $"Stays as it is: payments before {EventText.LongDate(day)} keep {SharingText.Pair(kept.Mine)}. No earlier total moves.",
                $"Changes: {Changes(kind, steps)}",
                hasTwo ? $"{month.Label} will have two ratios. Each payment uses the one of its own date." : "",
                next is null ? "" : $"From {EventText.LongDate(next.From!.Value)} it is {SharingText.Pair(next.Mine)}, as you set before.");
        }
        ratio.Changed += (_, _) => Check();
        since.DateChanged += (_, _) => Check();
        from.DateChanged += (_, _) => Check();
        always.Click += (_, _) => Check();
        correct.Checked += (_, _) => { isNew = false; Check(); };
        later.Checked += (_, _) => { isNew = true; Check(); };
        Check();
        dialog.Content = new StackPanel
        {
            Spacing = 14,
            Width = 460,
            Children =
            {
                new StackPanel { Children = { correct, later }, Visibility = Ui.Show(!isSetup) },
                Side(Ui.Labelled("Your share", ratio), new StackPanel { Children = { sinceBox, all, fromBox } }),
                always,
                Framed(preview),
                Ui.Text(isSetup ? "If your share changes one day, you can add that then in Settings › Sharing costs." : "You can undo this, and see every ratio in the history.", "MutedCaptionStyle"),
            },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || ratio.Chosen is not { } chosen)
            return null;
        if (isNew)
            return Day(from) is { } day && Data.Sharing.Find(kind.Id) is not null ? Changed(kind, day, chosen) : null;
        // Not when another PC changed any of it meanwhile, as "for all payments" would leave a ratio that was never shown here.
        if (Data.Sharing.Find(kind.Id)?.Steps.SequenceEqual(kind.Steps) != true)
            return null;
        var date = Since();
        return new EventDone($"{SharingText.Name(kind)} is {SharingText.Pair(chosen)} {(date is { } d ? $"from {EventText.LongDate(d)}" : "for all payments")} now.", Data.CorrectRatio(kind, date, chosen));
    }

    internal static EventDone Changed(SharedKind kind, DateOnly from, Ratio mine) =>
        new($"{SharingText.Name(kind)} is {SharingText.Pair(mine)} from {EventText.LongDate(from)}. Nothing before that date changed.", Data.SetRatio(kind.Id, from, mine));

    /// <summary>Corrects the ratio there was from the start, which has no date to take it back to.</summary>
    public static async Task<EventDone?> CorrectAsync(SharedKind kind)
    {
        var first = kind.Steps[0];
        var ratio = new RatioPicker(first.Mine, () => SharingText.Partner);
        var preview = Preview();
        var dialog = Ui.Dialog("Correct the first ratio?", null!, "Correct it");
        void Check()
        {
            dialog.IsPrimaryButtonEnabled = ratio.Chosen is { } mine && mine != first.Mine;
            Say(preview, ratio.Chosen is not { } chosen ? "Type your share as a fraction, such as 3/7, or as a percentage."
                : chosen == first.Mine ? "Nothing changes yet." : Changes(kind, [first with { Mine = chosen }, .. kind.Steps.Skip(1)]));
        }
        ratio.Changed += (_, _) => Check();
        Check();
        dialog.Content = new StackPanel
        {
            Spacing = 14,
            Width = 420,
            Children =
            {
                Ui.Text(kind.Steps.Count > 1 ? $"This changes every shared payment until {EventText.LongDate(kind.Steps[1].From!.Value.AddDays(-1))}, and the totals of those months."
                    : "This changes every shared payment so far, and the totals of those months. If your share changed at some point, use Change… and set a new share from a date on instead."),
                Ui.Labelled("Your share", ratio), Framed(preview),
            },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || ratio.Chosen is not { } now || !Has(kind, first))
            return null;
        return new EventDone($"The first ratio is {SharingText.Pair(now)} now.", Data.CorrectRatio(first, now));
    }

    // A sync can take it away while the question is open.
    private static bool Has(SharedKind kind, RatioStep step) => Data.Sharing.Find(kind.Id)?.Steps.Contains(step) == true;

    public static async Task<EventDone?> MoveAsync(SharedKind kind, RatioStep step)
    {
        var at = kind.Steps.ToList().IndexOf(step);
        var (before, after) = (kind.Steps[at - 1], at + 1 < kind.Steps.Count ? kind.Steps[at + 1] : null);
        var from = step.From!.Value;
        var date = Dates(from, before.From?.AddDays(1), after?.From?.AddDays(-1));
        var preview = Preview();
        var dialog = Ui.Dialog($"When did {SharingText.Pair(step.Mine)} start?", null!, "Move change");
        void Check()
        {
            dialog.IsPrimaryButtonEnabled = Day(date) is { } d && d != from;
            if (Day(date) is not { } to || to == from)
            {
                Say(preview, "Pick another date.");
                return;
            }
            var (first, last, mine) = to < from ? (to, from.AddDays(-1), step.Mine) : (from, to.AddDays(-1), before.Mine);
            Say(preview, $"Payments {(first == last ? $"on {EventText.LongDate(first)}" : $"from {EventText.Span(first, last)}")} move to {SharingText.Pair(mine)}.",
                Changes(kind, kind.Steps.Select(s => s == step ? s with { From = to } : s)));
        }
        date.DateChanged += (_, _) => Check();
        Check();
        dialog.Content = new StackPanel
        {
            Spacing = 14,
            Width = 420,
            Children =
            {
                Ui.Labelled("From", date), Framed(preview),
                Ui.Text("The date can only move to between the changes before and after it.", "MutedCaptionStyle"),
            },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Day(date) is not { } day || day == from || !Has(kind, step))
            return null;
        return new EventDone($"{SharingText.Name(kind)} is {SharingText.Pair(step.Mine)} from {EventText.LongDate(day)} now.", Data.MoveRatio(step, day));
    }

    public static async Task<EventDone?> RemoveAsync(SharedKind kind, RatioStep step)
    {
        var at = kind.Steps.ToList().IndexOf(step);
        var (before, from) = (kind.Steps[at - 1], step.From!.Value);
        var until = at + 1 < kind.Steps.Count ? $" to {EventText.LongDate(kind.Steps[at + 1].From!.Value.AddDays(-1))}" : "";
        var what = Data.Sharing.HasKinds ? kind.Name : "your share";
        var dialog = Ui.Dialog($"Remove the change on {EventText.LongDate(from)}?", new StackPanel
        {
            Spacing = 14,
            Width = 420,
            Children =
            {
                Ui.Text($"From {EventText.LongDate(from)}{until}, {what} goes back to {SharingText.Pair(before.Mine)}."),
                Framed(Ui.Text($"{Changes(kind, kind.Steps.Where(s => s != step))}\nNothing before {EventText.LongDate(from)} changes.")),
            },
        }, "Remove change");
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || !Has(kind, step))
            return null;
        return Removed(kind, step, before);
    }

    internal static EventDone Removed(SharedKind kind, RatioStep step, RatioStep before) =>
        new($"Removed. {SharingText.Name(kind)} is {SharingText.Pair(before.Mine)} again from {EventText.LongDate(step.From!.Value)}.", Data.RemoveRatio(step));

    // ------------------------------------------------------------------ kinds

    private static string? NameProblem(string name, string? exceptId = null) => string.IsNullOrWhiteSpace(name) ? "Enter a name."
        : name.Trim().Equals(Tags.Private, StringComparison.OrdinalIgnoreCase) || name.Trim().Equals(Tags.Shared, StringComparison.OrdinalIgnoreCase) ? "That name is taken by Shared and Private."
        : Data.Sharing.Choices.Concat(Data.Sharing.PartnerChoices).Any(k => k.Id != exceptId && k.Name.Equals(name.Trim(), StringComparison.CurrentCultureIgnoreCase)) ? "There's already a kind with this name." : null;

    public static async Task<EventDone?> AddKindAsync()
    {
        var isSecond = !Data.Sharing.HasKinds;
        var name = new TextBox { PlaceholderText = "Such as Holidays", MaxLength = 30 };
        // As it is now: another PC can turn sharing off while this is open.
        if (Data.Sharing.Usual is not { } usual)
            return null;
        var ratio = new RatioPicker(Ratio.Half, () => SharingText.Partner);
        var problem = Ui.Text("", "MutedCaptionStyle");
        var dialog = Ui.Dialog("Add a kind of shared", null!, "Add kind");
        void Check()
        {
            var wrong = NameProblem(name.Text);
            problem.Text = name.Text == "" ? "" : wrong ?? "";
            problem.Visibility = Ui.Show(problem.Text != "");
            dialog.IsPrimaryButtonEnabled = wrong is null && ratio.Chosen is not null && Data.Sharing.HasRatio;
        }
        name.TextChanged += (_, _) => Check();
        ratio.Changed += (_, _) => Check();
        Check();
        var content = new StackPanel { Spacing = 14, Width = 420 };
        if (isSecond)
            content.Children.Add(Ui.Text($"So far everything you share is of one kind, at {SharingText.Pair(usual.Now.Mine)}. Add another for costs you divide differently, such as holidays."));
        content.Children.Add(Ui.Labelled("Name", name));
        content.Children.Add(Ui.Labelled("Your share", ratio));
        content.Children.Add(problem);
        content.Children.Add(Ui.Text("This share counts for all payments of this kind, also the earlier ones. You can set another one from a date on later. The dates of your other kinds don't matter here.", "MutedCaptionStyle"));
        content.Children.Add(Ui.Text(isSecond ? $"Your shared payments stay as they are. Their kind is called {usual.Name}, which you can rename in Settings. Choose the new kind in Transactions, or make it the usual one of a category or an event."
            : "Choose it in Transactions, or make it the usual one of a category or an event.", "MutedCaptionStyle"));
        dialog.Content = content;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || ratio.Chosen is not { } mine || !Data.Sharing.HasRatio)
            return null;
        return new EventDone($"Added {name.Text.Trim()}, {SharingText.Pair(mine)}.", Data.AddKind(name.Text, mine).Undo);
    }

    public static async Task<EventDone?> RenameAsync(SharedKind kind)
    {
        var name = new TextBox { Text = kind.Name, MaxLength = 30 };
        name.SelectAll();
        var problem = Ui.Text("", "MutedCaptionStyle");
        var dialog = Ui.Dialog($"Rename {kind.Name}", new StackPanel { Spacing = 8, Width = 360, Children = { Ui.Labelled("Name", name), problem } }, "Rename");
        void Check()
        {
            problem.Text = NameProblem(name.Text, kind.Id) ?? "";
            dialog.IsPrimaryButtonEnabled = problem.Text == "" && name.Text.Trim() != kind.Name;
        }
        name.TextChanged += (_, _) => Check();
        Check();
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary ? new EventDone($"{kind.Name} is called {name.Text.Trim()} now.", Data.RenameKind(kind.Id, name.Text)) : null;
    }

    public static EventDone MakeUsual(SharedKind kind) => new($"New shared payments are {kind.Name} now, unless their category or event says otherwise.", Data.SetUsualKind(kind.Id));

    public static async Task<EventDone?> DeleteAsync(SharedKind kind)
    {
        var count = Data.Rows.Count(r => r.Parts.Any(p => p.KindId == kind.Id)) + Data.PartnerPayments.Count(p => Data.Sharing.Resolve(p.KindId) == kind.Id);
        var others = Data.Sharing.Kinds.Where(k => k.Id != kind.Id).ToList();
        var into = new ComboBox { ItemsSource = others.Select(k => k == Data.Sharing.Usual ? $"{k.Name} (usual)" : k.Name).Append(Tags.Private).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var preview = Preview();
        void Check() => Say(preview, into.SelectedIndex < others.Count ? $"They're then shared at the {others[into.SelectedIndex].Name} ratio of their date." : "They're then all yours, and no part of shared costs.",
            OwesText.Then(Owed.For(Data, Data.Sharing.Without(kind.Id, into.SelectedIndex < others.Count ? others[into.SelectedIndex].Id : Tags.Private))));
        into.SelectionChanged += (_, _) => Check();
        Check();
        var dialog = Ui.Dialog($"Delete {kind.Name}?", count == 0 ? Ui.Text("No payment is of this kind.")
            : new StackPanel { Spacing = 14, Width = 400, Children = { Ui.Labelled($"Its {EventText.Payments(count)} become{(count == 1 ? "s" : "")}", into), Framed(preview) } }, $"Delete {kind.Name}");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Data.Sharing.Find(kind.Id) is null || Data.Sharing.Usual?.Id == kind.Id)
            return null;
        var target = into.SelectedIndex < others.Count ? others[into.SelectedIndex] : null;
        return new EventDone($"Deleted {kind.Name}." + (count == 0 ? "" : $" Its payments are {target?.Name ?? Tags.Private} now."), Data.DeleteKind(kind.Id, target?.Id ?? Tags.Private));
    }
}
