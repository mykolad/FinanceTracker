using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;
using static FinanceTracker.Tests.TestWorkspace;

namespace FinanceTracker.Tests;

/// <summary>
/// A tag chosen by hand on one PC, and a category chosen a little later on another that hasn't heard of it. The tag that comes with a category is worked
/// out and never stored, so it must not count as a newer choice.
/// </summary>
public sealed class TagAndCategoryOnTwoPcsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-tag").FullName;
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-30T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    public void Dispose() => Directory.Delete(_folder, true);

    // r0 is an earlier payment to the shop, r1 the one it is about.
    private Workspace Pc()
    {
        var w = new Workspace(new StateStore(":memory:", () => _now));
        Add(w, Tx(-10, "QUIBBLE", date: new DateOnly(2026, 1, 3)), Tx(-12, "QUIBBLE"));
        w.Sync.Connect(_folder);
        return w;
    }

    private void Sync(params Workspace[] pcs)
    {
        // Twice, so that the first one has what the second one sent.
        foreach (var w in pcs.Concat(pcs))
        {
            _now = _now.AddSeconds(1);
            var job = w.Sync.Prepare()!;
            job.Run();
            w.FinishSync(job);
        }
    }

    private static readonly Dictionary<string, Action<Workspace>> Setups = new()
    {
        ["nothing"] = _ => { },
        ["suggested"] = w => w.SetSuggestions([("r1", new Suggestion(Restaurant, Confidence.High, "", []))]),
        ["learned"] = w => w.SetCategory(["r0"], Restaurant),
        ["rule"] = w => w.SaveRules([Rule("QUIBBLE", Restaurant)]),
        ["filed"] = w => w.SetCategory(["r1"], Takeaway),
    };

    private static readonly Dictionary<string, Func<Workspace, UndoStep>> Ways = new()
    {
        ["category button"] = w => w.SetCategory(["r1"], Restaurant),
        ["group"] = w => w.FileAlike(w.Rows, Restaurant, null, false).Undo,
        ["merchant"] = w => w.FileAlike(w.Rows, Restaurant, null, true).Undo,
        ["see summary"] = w => w.AcceptReview(["r0", "r1"]),
        ["mark as reviewed"] = w => w.MarkReviewed(["r0", "r1"]),
        ["rule"] = w => w.SaveRules([Rule("QUIBBLE", Restaurant)]),
    };

    public static TheoryData<string, string, string?, string> Cases()
    {
        var cases = new TheoryData<string, string, string?, string>();
        foreach (var setup in Setups.Keys)
            foreach (var way in Ways.Keys)
                foreach (var earlier in new[] { null, Tags.Shared })
                    foreach (var undo in new[] { "no undo", "undo before sync", "undo after sync" })
                        cases.Add(setup, way, earlier, undo);
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_category_chosen_later_leaves_a_tag_from_the_other_pc(string setup, string way, string? earlier, string undo)
    {
        using var a = Pc();
        using var b = Pc();
        Setups[setup](a);
        if (earlier is not null)
            a.SetTag(["r1"], earlier);
        Sync(a, b);

        _now = _now.AddMinutes(5);
        a.SetTag(["r1"], Tags.Private);
        _now = _now.AddMinutes(5);
        var step = Ways[way](b);
        if (undo == "undo before sync")
            b.Undo(step);
        Sync(a, b);
        if (undo == "undo after sync")
        {
            b.Undo(step);
            Sync(b, a);
        }

        Assert.Equal((Tags.Private, true), (a.Row(1).Tag, a.Row(1).IsUserTag));
        Assert.Equal((Tags.Private, true), (b.Row(1).Tag, b.Row(1).IsUserTag));
        Assert.Equal(a.Row(1).CategoryId, b.Row(1).CategoryId);
    }

    // An investment shows no tag. One that is still stored goes when the row becomes a cost, which nobody chose.
    [Fact]
    public void An_investment_that_both_make_a_cost_keeps_the_tag_from_the_other_pc()
    {
        using var a = Pc();
        using var b = Pc();
        a.SetTag(["r1"], Tags.Shared);
        a.SetCategory(["r1"], CategoryTree.SeedId("Investments", "Investments", "Securities"));
        Sync(a, b);
        Assert.Equal(CategoryTree.Investments, b.Row(1).SectionId);
        _now = _now.AddMinutes(5);
        a.SetCategory(["r1"], Supermarket);
        a.SetTag(["r1"], Tags.Private);
        _now = _now.AddMinutes(5);
        b.SetCategory(["r1"], Restaurant);
        // The old tag doesn't come back with it.
        Assert.False(b.Row(1).IsUserTag);
        Sync(a, b);
        Assert.Equal((Restaurant, Tags.Private), (a.Row(1).CategoryId, a.Row(1).Tag));
        Assert.Equal((Restaurant, Tags.Private), (b.Row(1).CategoryId, b.Row(1).Tag));
    }

    public static TheoryData<string, bool, string> TagCases()
    {
        var cases = new TheoryData<string, bool, string>();
        foreach (var setup in Setups.Keys)
            foreach (var isGroup in new[] { false, true })
                foreach (var undo in new[] { "no undo", "undo before sync", "undo after sync", "undo and again" })
                    cases.Add(setup, isGroup, undo);
        return cases;
    }

    // The other way round. A tag writes down the category that a payment has from earlier choices, which nobody chose just then.
    [Theory]
    [MemberData(nameof(TagCases))]
    public void A_tag_chosen_later_leaves_a_category_from_the_other_pc(string setup, bool isGroup, string undo)
    {
        using var a = Pc();
        using var b = Pc();
        Setups[setup](a);
        Sync(a, b);
        _now = _now.AddMinutes(5);
        b.SetCategory(["r1"], Supermarket);
        _now = _now.AddMinutes(5);
        UndoStep Tag() => isGroup ? a.FileAlike([a.Row(1)], null, Tags.Private, false).Undo : a.SetTag(["r1"], Tags.Private);
        var shown = a.Row(1).CategoryId;
        var step = Tag();
        Assert.Equal((shown, Tags.Private), (a.Row(1).CategoryId, a.Row(1).Tag));
        if (undo is "undo before sync" or "undo and again")
        {
            a.Undo(step);
            Assert.Equal((shown, false), (a.Row(1).CategoryId, a.Row(1).IsUserTag));
        }
        if (undo == "undo and again")
            Tag();
        Sync(a, b);
        if (undo == "undo after sync")
        {
            a.Undo(step);
            Sync(a, b);
        }
        if (undo.StartsWith("undo ", StringComparison.Ordinal) && undo != "undo and again")
        {
            Assert.Equal((Supermarket, false), (a.Row(1).CategoryId, a.Row(1).IsUserTag));
            Assert.Equal((Supermarket, false), (b.Row(1).CategoryId, b.Row(1).IsUserTag));
            return;
        }
        Assert.Equal((Supermarket, Tags.Private), (a.Row(1).CategoryId, a.Row(1).Tag));
        Assert.Equal((Supermarket, Tags.Private), (b.Row(1).CategoryId, b.Row(1).Tag));
    }

    // The tag only wrote down the category that was learned. Choosing or confirming that same one is a choice all the same, and a later one than the other PC's.
    [Theory]
    [InlineData("category button")]
    [InlineData("group")]
    [InlineData("see summary")]
    [InlineData("mark as reviewed")]
    public void The_same_category_chosen_after_a_tag_beats_an_earlier_one_from_the_other_pc(string way)
    {
        using var a = Pc();
        using var b = Pc();
        Setups["learned"](a);
        Assert.Equal(RowSource.Learned, a.Row(1).Source);
        Sync(a, b);
        _now = _now.AddMinutes(5);
        b.SetCategory(["r1"], Supermarket);
        _now = _now.AddMinutes(5);
        a.SetTag(["r1"], Tags.Private);
        _now = _now.AddMinutes(5);
        Ways[way](a);
        Sync(a, b);
        Assert.Equal((Restaurant, Tags.Private), (a.Row(1).CategoryId, a.Row(1).Tag));
        Assert.Equal((Restaurant, Tags.Private), (b.Row(1).CategoryId, b.Row(1).Tag));
    }

    // The other PC has Revolut's other export of the payment, so its choice is stored with the version that isn't shown.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Confirming_keeps_the_category_shown_that_came_with_the_rows_other_version(bool isSeeSummary)
    {
        static Transaction Payment(string id, int day, decimal amount, bool isBrief) => new()
        {
            Id = id, Date = new DateOnly(2026, 1, day), Bank = "Revolut", Account = "Revolut Personal Account (EUR)", Description = "SHOP", Counterparty = "SHOP",
            Amount = amount, Currency = "EUR", IsBrief = isBrief,
        };
        Workspace With(params Transaction[] rows)
        {
            var w = new Workspace(new StateStore(":memory:", () => _now));
            w.AddImport(new ImportRecord("i" + rows[0].Id, "test.csv", "Revolut", "", "2026-01-01", "2026-01-31", rows.Length, rows.Length, 0, []), rows);
            w.Sync.Connect(_folder);
            return w;
        }
        using var a = With(Payment("f0", 2, -7, false), Payment("f1", 5, -5, false));
        using var b = With(Payment("b1", 5, -5, true));
        b.SetCategory(["b1"], Supermarket);
        _now = _now.AddMinutes(5);
        a.SetCategory(["f0"], Restaurant);
        a.KeepInReview(["f1"]);
        a.SetTag(["f1"], Tags.Private);
        LedgerRow Row(Workspace w) => w.Rows.Single(r => r.Tx.Amount == -5);
        Assert.Equal(Restaurant, Row(a).CategoryId);
        Sync(a, b);
        Assert.Equal((false, Supermarket), (Row(a).Tx.IsBrief, Row(a).CategoryId));
        _now = _now.AddMinutes(5);
        _ = isSeeSummary ? a.AcceptReview(["f1"]) : a.MarkReviewed(["f1"]);
        Sync(a, b);
        Assert.Equal((Supermarket, Tags.Private), (Row(a).CategoryId, Row(a).Tag));
        Assert.Equal((Supermarket, Tags.Private), (Row(b).CategoryId, Row(b).Tag));
    }
}
