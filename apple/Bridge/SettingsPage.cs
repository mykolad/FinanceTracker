using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <summary>What Settings shows, apart from where the data is (<see cref="DataState"/>).</summary>
/// <param name="Others">Accounts that only payments name, and that could be for investing.</param>
/// <param name="Leaves">The categories money put into an account for investing can count in.</param>
/// <param name="UnusedNames">Those that say too little to go by, such as a first name alone.</param>
/// <param name="Rates">Null while every payment is in one currency.</param>
/// <param name="Months">The months an amount invested outside the accounts can count from, newest first.</param>
/// <param name="Facts">The kinds of facts on Summary that are on.</param>
public sealed record SettingsAnswer(string Currency, IReadOnlyList<AccountSetting> Accounts, IReadOnlyList<OtherAccount> Others, IReadOnlyList<Leaf> Leaves, IReadOnlyList<string> Names, IReadOnlyList<string> UnusedNames,
    IReadOnlyList<string> Banks, IReadOnlyList<AddedFormat> Formats, RatesState? Rates, bool SplitsLikeBefore, SharingSetting Sharing, GoalSetting Goal, IReadOnlyList<OutsideSetting> Outside, IReadOnlyList<string> Months, IReadOnlyList<string> Facts);

/// <param name="Roles">What it can be: "mine", "joint", "investing", and "none" for one without a statement, which is taken off the list by it.</param>
/// <param name="CategoryId">Where money put into it counts, when it is for investing, also besides being joint.</param>
public sealed record AccountSetting(string Id, string Label, string Role, IReadOnlyList<string> Roles, string? CategoryId, string? Example);

public sealed record OtherAccount(string Id, string Label, string Example, int Payments);
public sealed record Leaf(string Id, string Name);
public sealed record AddedFormat(string Id, string Name);

/// <param name="Without">Payments that no rate is known for, which no total has.</param>
/// <param name="Latest">The day of the newest rate in use.</param>
public sealed record RatesState(IReadOnlyList<string> Currencies, int Converted, int Without, string? Latest, string Address);

/// <param name="Kinds">Empty until a share is set.</param>
/// <param name="From">Null while nobody counts who owes whom.</param>
/// <param name="StartsOn">The day to suggest for it.</param>
public sealed record SharingSetting(bool IsOn, string Partner, IReadOnlyList<KindSetting> Kinds, string? From, string Owed, string StartsOn, string Payee, bool IsPayeeSure);

/// <param name="Steps">Newest first.</param>
/// <param name="Payments">How many are of this kind.</param>
public sealed record KindSetting(string Id, string Name, bool IsUsual, string Mine, string Theirs, int Payments, IReadOnlyList<ShareStep> Steps);

/// <param name="From">Null for the first one, which has no day.</param>
/// <param name="First">With <paramref name="Last"/>, the days it can be moved to. Null where there is no bound.</param>
public sealed record ShareStep(string Id, string? From, string Mine, string Theirs, string? First, string? Last);

public sealed record GoalSetting(int? Percent, string? Amount, string? Currency);

/// <param name="Month">Null for every month.</param>
public sealed record OutsideSetting(string? Month, string Amount, string Currency);

/// <param name="Do">"add" from a day on, "correct" without a day (all payments when there is no step), "move" or "remove".</param>
public sealed record ShareWish(string Do, string Kind, string? Step, string? From, string? Mine);

/// <summary>What a share would do.</summary>
/// <param name="Why">What is wrong with it, or null.</param>
/// <param name="Then">What would be owed, or null when nobody counts.</param>
public sealed record ShareTry(string? Why, string? Mine, string? Theirs, int Payments, int Joint, string Before, string After, string? Then);

/// <param name="Counted">Payments that count since.</param>
/// <param name="Last">The last day the file has, when that is why some are still without a rate.</param>
public sealed record RatesUsed(int Counted, int Left, IReadOnlyList<string> Currencies, string? Last);

/// <summary>Settings. The rules are those of Windows, and the words are the screen's.</summary>
public static class SettingsPage
{
    private const decimal Most = 10_000_000;

    public static SettingsAnswer Answer(Workspace data)
    {
        var accounts = Accounts(data);
        var known = accounts.Select(a => a.Number).ToHashSet();
        var marked = data.InvestingAccounts;
        return new(data.BaseCurrency, [.. accounts.Select(a => Setting(data, a))],
            data.InvestingLeaf is null ? [] : [.. data.AccountsSeen.Where(s => !marked.ContainsKey(s.Number) && !known.Contains(s.Number)).Select(s => new OtherAccount(s.Number, s.Name == "" ? s.Number : s.Name, s.Example, s.Payments))],
            [.. data.Tree.LeavesUnder(CategoryTree.Investments).Select(l => new Leaf(l.Id, l.Name))],
            data.OwnNames, [.. data.OwnNames.Where(n => !new OwnName(n).IsUsable)], [.. SupportedBank.All([]).Select(b => b.Name)], [.. data.Formats.Select(f => new AddedFormat(f.Key, f.Value.Bank))],
            Rates(data), data.SplitsLikeBefore, Sharing(data), new(data.InvestingGoal?.Percent, data.InvestingGoal?.Amount is { } amount ? Text(amount) : null, data.InvestingGoal?.Currency),
            [.. data.InvestedOutside.Select(o => new OutsideSetting(o.From?.ToString(), Text(o.Amount), o.Currency))], [.. Months(data).Select(m => m.ToString())],
            [.. Enum.GetValues<SentenceKind>().Where(data.IsTold).Select(Name)]);
    }

    // ------------------------------------------------------------------ accounts

    private sealed record Account(string Bank, string Name, string? Number, AccountSeen? Seen)
    {
        public string Id => Name == "" ? Number! : $"{Bank}\n{Name}";
    }

    // Those with a statement or typed in, and after them the marked ones that only other statements name.
    private static List<Account> Accounts(Workspace data)
    {
        var (marked, seen, shared) = (data.InvestingAccounts, data.AccountsSeen, data.SharedNumbers);
        var known = data.Rows.GroupBy(r => (r.Tx.Bank, r.Tx.Account)).OrderBy(g => g.Key).Select(g =>
        {
            var numbers = g.Where(r => !r.Tx.IsCard).Select(r => r.Tx.AccountIban).Where(n => n != "").Distinct().ToList();
            var its = numbers.Count == 1 && !shared.Contains(numbers[0]) ? seen.FirstOrDefault(s => s.Number == numbers[0] && s.Name == g.Key.Account) : null;
            return new Account(g.Key.Bank, g.Key.Account, its?.Number, its);
        }).ToList();
        return [.. known, .. seen.Where(s => marked.ContainsKey(s.Number) && known.All(k => k.Number != s.Number)).Select(s => new Account("", "", s.Number, s))];
    }

    private static AccountSetting Setting(Workspace data, Account account)
    {
        var marked = account.Number is null ? null : data.InvestingAccounts.GetValueOrDefault(account.Number);
        var hasStatement = account.Name != "";
        List<string> roles = hasStatement ? ["mine"] : [];
        if (hasStatement && data.Sharing.HasRatio)
            roles.Add("joint");
        // With nothing left under Investments there is no category for it to count in.
        if (account.Number is not null && (data.InvestingLeaf is not null || marked is not null))
            roles.Add("investing");
        if (!hasStatement)
            roles.Add("none");
        var label = !hasStatement ? account.Seen!.Name is { Length: > 0 } name ? name : account.Number! : account.Name.Contains(account.Bank, StringComparison.OrdinalIgnoreCase) ? account.Name : $"{account.Bank} {account.Name}".Trim();
        return new(account.Id, label, hasStatement ? Name(data.RoleOf(account.Bank, account.Name, account.Number)) : "investing", roles, marked is null ? null : data.Tree.Leaf(marked.CategoryId)?.Id ?? "", hasStatement ? null : account.Seen!.Example);
    }

    public static void SetRole(Workspace data, string id, string role)
    {
        var account = Accounts(data).FirstOrDefault(a => a.Id == id) ?? throw new RefusedException("This account isn’t in your data any more.");
        var setting = Setting(data, account);
        if (setting.Role == role)
            return;
        if (!setting.Roles.Contains(role))
            throw new RefusedException("The account can’t be that.");
        var step = account.Name == "" ? data.SetInvestingAccounts(new Dictionary<string, string?> { [account.Number!] = null })
            : data.SetRole(account.Bank, account.Name, account.Number, role switch { "joint" => AccountRole.Joint, "investing" => AccountRole.Investing, _ => AccountRole.Mine });
        data.Describe(step, $"{setting.Label} {role switch { "joint" => "belongs to both of you", "investing" => "is for investing", "mine" => "is yours", _ => "isn’t for investing" }}");
    }

    /// <summary>Marks an account that has no statement, or says where money put into one counts.</summary>
    /// <param name="category">Null for the usual one.</param>
    public static void SetInvesting(Workspace data, string id, string? category)
    {
        var number = Accounts(data).FirstOrDefault(a => a.Id == id)?.Number ?? id;
        var seen = data.AccountsSeen.FirstOrDefault(s => s.Number == number) ?? throw new RefusedException("This account isn’t in your data any more.");
        var leaf = data.Tree.LeavesUnder(CategoryTree.Investments).FirstOrDefault(l => l.Id == (category ?? data.InvestingLeaf)) ?? throw new RefusedException("There is no such category under Investments any more.");
        data.Describe(data.SetInvestingAccounts(new Dictionary<string, string?> { [number] = leaf.Id }), $"Money put into {(seen.Name == "" ? number : seen.Name)} counts under {leaf.Name}");
    }

    /// <param name="shown">Those the user saw, as another device can have added some meanwhile.</param>
    public static void ChangeNames(Workspace data, IReadOnlyList<string> shown, IReadOnlyList<string> typed) => data.ChangeOwnNames(shown, OwnName.Distinct(typed.Select(n => n.Trim()).Where(n => n != "")));

    public static void DeleteFormat(Workspace data, string id)
    {
        if (data.Formats.GetValueOrDefault(id) is { } format)
            data.Describe(data.DeleteFormat(id), $"Removed the format of {format.Bank}");
    }

    // ------------------------------------------------------------------ other currencies

    private static RatesState? Rates(Workspace data)
    {
        var currencies = data.Rows.Select(r => r.Tx.Currency).Distinct().Where(c => c != data.BaseCurrency).Order(StringComparer.Ordinal).ToList();
        if (currencies.Count == 0)
            return null;
        var converted = data.CountedRows.Select(r => r.Converted).OfType<Conversion>().ToList();
        return new(currencies, converted.Count, data.WithoutRate.Count, converted.Max(c => c.Published) is { } latest ? Day(latest) : null, EcbRates.Address);
    }

    /// <param name="path">The file of the European Central Bank, which the device has downloaded or the user chose.</param>
    public static RatesUsed UseRates(Workspace data, string path)
    {
        EcbRates rates;
        try
        {
            rates = EcbRates.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new RefusedException("That isn’t the file with the rates, or it can’t be read. It is called eurofxref-hist, as a ZIP or a CSV file.");
        }
        var before = data.WithoutRate.Count;
        data.UseRates(rates);
        var left = data.WithoutRate;
        // Either the bank doesn't quote the currency, or the payment is from after or before what the file has.
        return new(before - left.Count, left.Count, [.. left.Select(r => r.Tx.Currency).Distinct().Order(StringComparer.Ordinal)], left.Count > 0 && left.All(r => r.Tx.Date > rates.Last || r.Tx.Date < rates.First) ? Day(rates.Last) : null);
    }

    // ------------------------------------------------------------------ sharing

    private static SharingSetting Sharing(Workspace data)
    {
        var sharing = data.Sharing;
        var latest = data.Months.Count > 0 ? data.Months[0] : YearMonth.Of(Today);
        return new(data.SharesCosts, data.StoredPartner, [.. sharing.Kinds.Select(k => new KindSetting(k.Id, k.Name, k == sharing.Usual, $"{k.On(Today).Mine}", $"{k.On(Today).Mine.Other}", Payments(data, k.Id), Steps(k)))],
            sharing.Start is { } start ? Day(start.From) : null, Text(sharing.Start?.Owed ?? 0), Day(new DateOnly(latest.Year, latest.Month, 1)), sharing.Payee, sharing.IsPayeeSure);
    }

    private static int Payments(Workspace data, string kind) =>
        data.Rows.Count(r => r.Parts.Any(p => p.KindId == kind)) + data.PartnerPayments.Count(p => data.Sharing.Resolve(p.KindId) == kind);

    private static List<ShareStep> Steps(SharedKind kind) => [.. kind.Steps.Select((s, i) => new ShareStep(s.Id, s.From is { } from ? Day(from) : null, $"{s.Mine}", $"{s.Mine.Other}",
        i > 0 && kind.Steps[i - 1].From is { } before ? Day(before.AddDays(1)) : null, i + 1 < kind.Steps.Count ? Day(kind.Steps[i + 1].From!.Value.AddDays(-1)) : null)).Reverse()];

    public static void SetShares(Workspace data, bool isOn) => data.SharesCosts = isOn;

    /// <summary>The first share, where sharing was turned on without one.</summary>
    public static void StartSharing(Workspace data, string partner, string mine)
    {
        if (partner.Trim() == "")
            throw new RefusedException("Enter their name.");
        data.Describe(data.StartSharing(partner, Share(mine)), $"Costs shared with {partner.Trim()}");
    }

    public static void SetPartner(Workspace data, string name)
    {
        // An empty name would leave every page without a word for them.
        if (name.Trim() is { Length: > 0 } typed && typed != data.StoredPartner)
            data.Describe(data.SetPartner(typed), $"Changed the name to {typed}");
    }

    public static void SetPayee(Workspace data, string name)
    {
        if (name.Trim() != data.Sharing.Payee)
            data.Describe(data.SetPayee(name), "Changed the name at the bank");
    }

    public static void SetPayeeSure(Workspace data, bool isSure) => data.Describe(data.SetPayeeSure(isSure), $"Counting their payments as paying back turned {(isSure ? "on" : "off")}");

    public static ShareTry Try(Workspace data, ShareWish wish)
    {
        var (kind, step) = Found(data, wish);
        var none = new ShareTry(null, null, null, 0, 0, "0.00", "0.00", null);
        Ratio? mine = wish.Mine is null ? null : Ratio.TryRead(wish.Mine, out var typed) ? typed : null;
        if (wish.Do is "add" or "correct" && mine is null)
            return none with { Why = "Type your share as a fraction, such as 3/7, or as a percentage." };
        if (After(kind, step, wish, mine) is not { } after)
            return none with { Why = "The date can only be between the changes before and after it." };
        var change = SharingChange.Of(data, kind, after);
        return new(null, mine is { } m ? $"{m}" : null, mine is { } n ? $"{n.Other}" : null, change.Payments, change.JointPayments, Text(change.Before), Text(change.After),
            data.Sharing.Start is null ? null : Owed.For(data, data.Sharing.With(kind.Id, after)) is { } then ? Text(then.Total) : null);
    }

    public static void Save(Workspace data, ShareWish wish)
    {
        if (Try(data, wish) is { Why: { } why })
            throw new RefusedException(why);
        var (kind, step) = Found(data, wish);
        var name = data.Sharing.HasKinds ? $"Your share of {kind.Name}" : "Your share";
        var (undo, text) = wish.Do switch
        {
            "add" => (data.SetRatio(kind.Id, Day(wish.From!), Share(wish.Mine!)), $"{name} is {Share(wish.Mine!)} from {Long(Day(wish.From!))}"),
            "correct" when step is null => (data.CorrectRatio(kind, null, Share(wish.Mine!)), $"{name} is {Share(wish.Mine!)} for all payments"),
            "correct" => (data.CorrectRatio(step, Share(wish.Mine!)), $"{name} corrected to {Share(wish.Mine!)}"),
            "move" => (data.MoveRatio(step!, Day(wish.From!)), $"{name} is {step!.Mine} from {Long(Day(wish.From!))}"),
            _ => (data.RemoveRatio(step!), $"Removed the change of your share on {Long(step!.From!.Value)}"),
        };
        data.Describe(undo, text);
    }

    private static (SharedKind Kind, RatioStep? Step) Found(Workspace data, ShareWish wish)
    {
        var kind = data.Sharing.Find(wish.Kind) ?? throw new RefusedException("This kind of shared isn’t there any more.");
        var step = wish.Step is null ? null : kind.Steps.FirstOrDefault(s => s.Id == wish.Step) ?? throw new RefusedException("This share isn’t there any more.");
        return wish.Do is "move" or "remove" && step?.From is null ? throw new RefusedException("The first share has no date to change.") : (kind, step);
    }

    // The shares there would be. Null when the date can't be.
    private static List<RatioStep>? After(SharedKind kind, RatioStep? step, ShareWish wish, Ratio? mine)
    {
        switch (wish.Do)
        {
            case "add":
                var from = Day(wish.From!);
                return [.. kind.Steps.Where(s => s.From != from), new RatioStep("new", from, mine!.Value)];
            case "correct":
                return step is null ? [kind.Steps[0] with { Mine = mine!.Value }] : [.. kind.Steps.Select(s => s == step ? s with { Mine = mine!.Value } : s)];
            case "move":
                var (to, at) = (Day(wish.From!), kind.Steps.ToList().IndexOf(step!));
                return to <= (kind.Steps[at - 1].From ?? DateOnly.MinValue) || (at + 1 < kind.Steps.Count && to >= kind.Steps[at + 1].From) ? null : [.. kind.Steps.Select(s => s == step ? s with { From = to } : s)];
            case "remove":
                return [.. kind.Steps.Where(s => s != step)];
            default:
                throw new ArgumentException(wish.Do);
        }
    }

    /// <summary>What is wrong with the name of a kind, or null.</summary>
    /// <param name="id">The kind that is renamed.</param>
    public static string? NameProblem(Workspace data, string name, string? id = null) => name.Trim() is var typed && typed == "" ? "Enter a name."
        : typed.Equals(Tags.Private, StringComparison.OrdinalIgnoreCase) || typed.Equals(Tags.Shared, StringComparison.OrdinalIgnoreCase) ? "That name is taken by Shared and Private."
        : data.Sharing.Choices.Concat(data.Sharing.PartnerChoices).Any(k => k.Id != id && k.Name.Equals(typed, StringComparison.CurrentCultureIgnoreCase)) ? "There is already a kind with this name." : null;

    /// <param name="first">What the kind there was so far is called from now on, as nothing said its name before.</param>
    public static void AddKind(Workspace data, string name, string mine, string? first)
    {
        if (data.Sharing.Usual is not { } usual)
            throw new RefusedException("Set your share first.");
        var renames = !data.Sharing.HasKinds && first?.Trim() is { Length: > 0 } && first.Trim() != usual.Name;
        // The old name of the first kind is free once that has another.
        var problem = (renames ? NameProblem(data, first!, usual.Id) : null)
            ?? (renames && name.Trim().Equals(first!.Trim(), StringComparison.CurrentCultureIgnoreCase) ? "The two need different names." : NameProblem(data, name, renames ? usual.Id : null));
        if (problem is not null)
            throw new RefusedException(problem);
        var share = Share(mine);
        var step = renames ? data.After(data.RenameKind(usual.Id, first!), () => data.AddKind(name, share).Undo) : data.AddKind(name, share).Undo;
        data.Describe(step, $"Added {name.Trim()}, a kind of shared");
    }

    public static void RenameKind(Workspace data, string id, string name)
    {
        if (NameProblem(data, name, id) is { } problem)
            throw new RefusedException(problem);
        data.Describe(data.RenameKind(id, name), $"Renamed a kind of shared to {name.Trim()}");
    }

    public static void MakeUsual(Workspace data, string id) => data.Describe(data.SetUsualKind(id), $"{data.Sharing.Find(id)?.Name} is the usual kind of shared");

    /// <param name="into">The kind its payments become, or "Private".</param>
    public static void DeleteKind(Workspace data, string id, string into)
    {
        if (data.Sharing.Find(id) is not { } kind || data.Sharing.Usual?.Id == id || (into != Tags.Private && (into == id || data.Sharing.Find(into) is null)))
            throw new RefusedException("This kind can’t be deleted. Make another one the usual kind first.");
        data.Describe(data.DeleteKind(id, into), $"Deleted {kind.Name}");
    }

    // ------------------------------------------------------------------ investing and facts

    public static void SetGoal(Workspace data, int? percent, string? amount) => data.InvestingGoal = percent is { } of ? InvestingGoal.OfIncome(of is > 0 and <= 100 ? of : throw new RefusedException("Choose from 1 to 100 percent."))
        : amount is null ? null : InvestingGoal.Of(Typed(amount) is > 0 and var typed ? typed : throw new RefusedException("Type an amount, such as 600."), data.BaseCurrency);

    /// <param name="month">Null for every month.</param>
    public static void SetOutside(Workspace data, string amount, string? month) =>
        data.Describe(data.SetInvestedOutside(Typed(amount), month is null ? null : YearMonth.Parse(month)), "Changed what you invest outside your accounts");

    private static decimal Typed(string amount) => decimal.Round(Number(amount), 2) is >= 0 and <= Most and var typed ? typed : throw new RefusedException("Type an amount, such as 200.");

    // As far back as there are statements or an amount, and a year in any case.
    private static IEnumerable<YearMonth> Months(Workspace data)
    {
        var last = YearMonth.Of(Today);
        var first = data.Months.Append(last.Add(-11)).Concat(data.InvestedOutside.Select(o => o.From).OfType<YearMonth>()).Min();
        for (var month = last; month.CompareTo(first) >= 0; month = month.Add(-1))
            yield return month;
    }

    public static void SetFact(Workspace data, string kind, bool isTold) => data.Describe(data.SetTold([Enum.Parse<SentenceKind>(kind, ignoreCase: true)], isTold), $"Facts on Summary turned {(isTold ? "on" : "off")}");

    // ------------------------------------------------------------------ help

    private static Ratio Share(string typed) => Ratio.TryRead(typed, out var mine) ? mine : throw new RefusedException("Type your share as a fraction, such as 3/7, or as a percentage.");
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private static string Name<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
    private static string Day(DateOnly date) => TransactionsPage.Day(date);
    private static string Long(DateOnly date) => date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);
    private static string Text(decimal amount) => TransactionsPage.Amount(amount);
}
