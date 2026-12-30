using System.Globalization;
using FinanceTracker.Models;

namespace FinanceTracker.Ledger;

/// <summary>The user's part of a shared cost, as a fraction: 1/3 is what people say, and 33.3% isn't the same.</summary>
public readonly record struct Ratio(int Mine, int Of)
{
    public static readonly Ratio Half = new(1, 2);

    public Ratio Other => new(Of - Mine, Of);

    public static bool TryParse(string? text, out Ratio ratio)
    {
        ratio = default;
        if (text?.Split('/') is not [var mine, var of] || !int.TryParse(mine, NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            || !int.TryParse(of, NumberStyles.None, CultureInfo.InvariantCulture, out var o) || o is < 1 or > 1000 || m > o)
            return false;
        ratio = new Ratio(m, o);
        return true;
    }

    /// <summary>What a person types: "3/7", "45%" or "45 %". Either of the two has to pay something.</summary>
    public static bool TryRead(string? text, out Ratio ratio)
    {
        text = (text ?? "").Replace(" ", "");
        if (text.EndsWith('%'))
            text = text[..^1] + "/100";
        if (!TryParse(text, out ratio) || ratio.Mine == 0 || ratio.Mine == ratio.Of)
            return false;
        var shared = (int)System.Numerics.BigInteger.GreatestCommonDivisor(ratio.Mine, ratio.Of);
        ratio = new Ratio(ratio.Mine / shared, ratio.Of / shared);
        return true;
    }

    /// <summary>The user's share, to the cent. The partner gets the rest, so the two always add up to the payment.</summary>
    public decimal ShareOf(decimal amount) => Math.Round(amount * Mine / Of, 2, MidpointRounding.AwayFromZero);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Mine}/{Of}");
}

/// <summary>A ratio from a date on.</summary>
/// <param name="From">Null for the first one, which holds for everything before the next.</param>
public sealed record RatioStep(string Id, DateOnly? From, Ratio Mine)
{
    /// <summary>When it was saved, in the store's clock. Of two for one day, each from another PC, the latest holds.</summary>
    public string SavedAt { get; init; } = "";
}

/// <summary>A kind of shared cost with a ratio of its own, such as Holidays.</summary>
/// <param name="Steps">Oldest first, and never empty.</param>
public sealed record SharedKind(string Id, string Name, IReadOnlyList<RatioStep> Steps)
{
    public RatioStep Now => Steps[^1];

    /// <summary>The step that holds on a day.</summary>
    public RatioStep On(DateOnly date) => Steps.LastOrDefault(s => s.From is null || s.From <= date) ?? Steps[0];

    /// <summary>The steps that hold somewhere between two days, oldest first.</summary>
    public IReadOnlyList<RatioStep> Between(DateOnly first, DateOnly last) => Steps.Where((s, i) => (s.From is null || s.From <= last) && (i == Steps.Count - 1 || Steps[i + 1].From > first)).ToList();
}

/// <summary>
/// How shared costs are divided between the user and the person they share with. Nothing it works out is stored: a payment's
/// share follows from its date, its kind and the ratio of that kind on that day.
/// </summary>
public sealed class Sharing
{
    public static readonly Sharing None = new("", [], null, _ => null);

    /// <summary>The kind there is when nobody asked for kinds.</summary>
    public const string FirstKind = "shared";

    /// <summary>What the first kind is called until the user renames it. Seen only once there is a second.</summary>
    public const string FirstName = "Default";

    /// <summary>What the user paid for the partner alone, who owes all of it. Always there and never stored, so its name follows the partner's.</summary>
    public const string ForPartner = "partner";

    /// <summary>What the partner paid for the user alone, who owes all of it. The other way round of <see cref="ForPartner"/>, and only for a <see cref="PartnerPayment"/>: what the user pays for themselves is Private. It is stored as the kind of the payment, so no change of a ratio or a kind touches it.</summary>
    public const string ForUser = "user";

    /// <summary>On a subcategory: the usual kind, whichever that is, although its category has another.</summary>
    public const string AsUsual = "usual";

    private readonly Dictionary<string, SharedKind> _kinds;
    private readonly Func<string, string?> _into;

    /// <param name="into">What payments of a kind that was deleted became: another kind, or <see cref="Tags.Private"/>.</param>
    public Sharing(string partner, IEnumerable<SharedKind> kinds, string? usual, Func<string, string?> into)
    {
        Partner = partner;
        Kinds = kinds.Where(k => k.Steps.Count > 0).OrderBy(k => k.Id != usual).ThenBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(k => k.Id, StringComparer.Ordinal).ToList();
        Choices = Kinds.Count == 0 ? [] : [.. Kinds, new SharedKind(ForPartner, $"For {(string.IsNullOrWhiteSpace(partner) ? "partner" : partner)}", [new RatioStep(ForPartner, null, new Ratio(0, 1))])];
        PartnerChoices = Kinds.Count == 0 ? [] : [.. Kinds, new SharedKind(ForUser, "For you alone", [new RatioStep(ForUser, null, new Ratio(1, 1))])];
        _kinds = Choices.Union(PartnerChoices.TakeLast(1)).ToDictionary(k => k.Id);
        _into = into;
        Usual = Kinds.FirstOrDefault(k => k.Id == usual) ?? Kinds.FirstOrDefault();
    }

    /// <summary>The name of the person costs are shared with, or "".</summary>
    public string Partner { get; }

    /// <summary>The usual one first. One for most people, and then it has no name on screen.</summary>
    public IReadOnlyList<SharedKind> Kinds { get; }

    /// <summary>What can be picked for a payment: the kinds, and last what is for the partner alone.</summary>
    public IReadOnlyList<SharedKind> Choices { get; }

    /// <summary>What can be picked for something the partner paid: the kinds, and last what is for the user alone.</summary>
    public IReadOnlyList<SharedKind> PartnerChoices { get; }

    public SharedKind? Usual { get; }

    /// <summary>Where the count of who owes whom begins. Null while the user doesn't want one.</summary>
    public OweStart? Start { get; init; }

    /// <summary>The partner's name as the bank writes it, or "".</summary>
    public string Payee { get; init; } = "";

    /// <summary>Money from and to that name is paying back without asking.</summary>
    public bool IsPayeeSure { get; init; }

    /// <summary>The accounts that belong to both: nobody owes anything for what is paid from them.</summary>
    public IReadOnlySet<(string Bank, string Account)> JointAccounts { get; init; } = new HashSet<(string, string)>();

    public bool IsJoint(Transaction tx) => JointAccounts.Contains((tx.Bank, tx.Account));

    /// <summary>Whether the bank names the partner on the other side. Not for a joint account, where both put money in.</summary>
    public bool IsWithPayee(Transaction tx) => Words(Payee) != "" && !IsJoint(tx) && (IsPayee(tx.Counterparty) || IsPayee(tx.Description));

    /// <summary>
    /// Whether to ask if it is paying back: the name the user said, or money from somebody called like the partner. Banks write one name
    /// differently, and until the first answer nobody has said how.
    /// </summary>
    public bool IsLikelyPartner(Transaction tx) => IsWithPayee(tx) || (HasRatio && tx.Amount > 0 && !IsJoint(tx) && Matching.OwnName.IsPartOfOtherSide(Partner, tx));

    private bool IsPayee(string name) => Words(name).Equals(Words(Payee), StringComparison.OrdinalIgnoreCase);

    private static string Words(string text) => string.Join(' ', text.Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Whether a ratio is set. Without one a shared cost is shown as a whole, as before there were ratios.</summary>
    public bool HasRatio => Usual is not null;

    public bool HasKinds => Kinds.Count > 1;

    public SharedKind? Find(string? id) => id is not null && _kinds.TryGetValue(id, out var kind) ? kind : null;

    /// <summary>The kind a payment is of, given the one it names: that one, what it was changed into, or the usual one.</summary>
    /// <returns><see cref="Tags.Private"/> when its kind was deleted and its payments became private.</returns>
    public string? Resolve(string? id)
    {
        // Two PCs can each have changed one into the other. That comes to the usual one.
        var passed = new HashSet<string>();
        while (id is not null and not AsUsual && passed.Add(id))
        {
            if (id == Tags.Private || _kinds.ContainsKey(id))
                return id;
            id = _into(id);
        }
        return Usual?.Id;
    }

    /// <summary>The user's share of an amount paid on a day.</summary>
    public decimal Mine(decimal amount, string? kindId, DateOnly date) => (Find(kindId) ?? Usual) is { } kind ? kind.On(date).Mine.ShareOf(amount) : amount;

    /// <summary>What the partner owes for one line of a payment, as it counts in <see cref="Owed"/>: nothing before the count starts, from a joint account or in another currency.</summary>
    public decimal Owes(LedgerPart part) =>
        part.KindId is null || Start is not { } start || part.Row.Tx.Date < start.From || part.Row.Tx.Currency != start.Currency || IsJoint(part.Row.Tx) ? 0
            : Mine(part.Original, part.KindId, part.Row.Tx.Date) - part.Original;

    /// <summary>The same with other steps for one kind, to see what a change comes to before it is made.</summary>
    public Sharing With(string kindId, IEnumerable<RatioStep> steps) =>
        Like(Kinds.Select(k => k.Id == kindId ? k with { Steps = InOrder(steps) } : k), _into);

    /// <summary>The same without a kind, whose payments become another one or private.</summary>
    public Sharing Without(string kindId, string into) => Like(Kinds.Where(k => k.Id != kindId), id => id == kindId ? into : _into(id));

    private Sharing Like(IEnumerable<SharedKind> kinds, Func<string, string?> into) =>
        new(Partner, kinds, Usual?.Id, into) { Start = Start, Payee = Payee, IsPayeeSure = IsPayeeSure, JointAccounts = JointAccounts };

    /// <summary>Oldest first, with one for each day.</summary>
    public static IReadOnlyList<RatioStep> InOrder(IEnumerable<RatioStep> steps) => steps.GroupBy(s => s.From)
        .Select(g => g.OrderBy(s => s.SavedAt, StringComparer.Ordinal).ThenBy(s => s.Id, StringComparer.Ordinal).Last()).OrderBy(s => s.From ?? DateOnly.MinValue).ToList();
}

/// <summary>What other ratios for a kind would do to the payments there are.</summary>
/// <param name="Payments">From the user's own accounts.</param>
/// <param name="Before">The partner's share of the payments that change, as it is now.</param>
/// <param name="JointPayments">From joint accounts. They change what is the user's, and not who owes whom.</param>
public sealed record SharingChange(int Payments, decimal Before, decimal After, int JointPayments = 0)
{
    public static SharingChange Of(Storage.Workspace workspace, SharedKind kind, IEnumerable<RatioStep> steps)
    {
        var after = kind with { Steps = Sharing.InOrder(steps) };
        var all = workspace.CountedRows.Where(r => r.Currency == workspace.BaseCurrency).SelectMany(r => r.Parts)
            .Where(p => p.KindId == kind.Id && kind.On(p.Row.Tx.Date).Mine != after.On(p.Row.Tx.Date).Mine).ToList();
        var changed = all.Where(p => !workspace.Sharing.IsJoint(p.Row.Tx)).ToList();
        decimal Other(SharedKind at) => -changed.Sum(p => p.Amount - at.On(p.Row.Tx.Date).Mine.ShareOf(p.Amount));
        return new SharingChange(changed.Select(p => p.Row).Distinct().Count(), Other(kind), Other(after), all.Select(p => p.Row).Distinct().Count(r => workspace.Sharing.IsJoint(r.Tx)));
    }
}
