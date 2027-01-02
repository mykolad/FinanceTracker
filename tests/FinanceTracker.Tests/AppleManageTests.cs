using System.Globalization;
using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>The iPad's search, rules and categories, with the invented payments of the design.</summary>
[Collection("Bridge")]
public sealed class AppleManageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));

    public AppleManageTests() => SampleData.Fill(_data, _folder);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string Leaf(string path) => _data.Tree.Leaves.First(l => _data.Tree.PathInSection(l.Id) == path).Id;
    private string Group(string name) => _data.Tree.Sections.SelectMany(s => _data.Tree.Children(s.Id)).First(c => c.Name == name).Id;
    private void Undo() => _data.TakeBack(_data.LastChange!);
    private RuleLine Rule(string name) => RulesPage.Answer(_data).Rules.Single(r => r.Name == name);
    private TreeNode Node(string name) => CategoriesPage.Answer(_data).Sections.SelectMany(s => s.Categories).SelectMany(c => c.Children.Prepend(c)).First(c => c.Name == name);
    private string[] Filed() => [.. _data.Rows.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => $"{r.Id} {r.CategoryId} {r.Tag}")];

    // ---------------------------------------------------------------- search

    [Fact]
    public void AWordIsLookedForEverywhere()
    {
        var found = SearchPage.Answer(_data, "market");
        Assert.Equal(["Market", "Supermarket"], found.GoTo.Where(g => g.Kind == "category").Select(g => g.Name));
        Assert.Equal(found.Count, found.Payments.Count);
        Assert.All(found.Payments, p => Assert.Contains("market", (p.Title + p.Category).ToLowerInvariant()));
        Assert.Equal(found.Sum, TransactionsPage.Amount(found.Payments.Sum(p => decimal.Parse(p.Amount, CultureInfo.InvariantCulture))));
        Assert.Equal(found.Payments.OrderByDescending(p => p.Date, StringComparer.Ordinal).Select(p => p.Date), found.Payments.Select(p => p.Date));
    }

    [Fact]
    public void AnAmountATagAndWhoPaidAreFoundToo()
    {
        Assert.Contains(SearchPage.Answer(_data, "64").Payments, p => p.Amount == "-64.35");
        Assert.All(SearchPage.Answer(_data, "private").Payments, p => Assert.Equal("Private", p.Tag));
        var hers = SearchPage.Answer(_data, "maya paid");
        Assert.NotEmpty(hers.Payments);
        Assert.All(hers.Payments, p => Assert.True(p.IsByPartner));
        Assert.Contains(SearchPage.Answer(_data, "weekend riga").GoTo, g => g is { Kind: "event", Name: "Weekend in Riga" });
        Assert.Equal(0, SearchPage.Answer(_data, "  ").Count);
    }

    [Fact]
    public void OnlyTheFirstAreSentUntilAllAreAskedFor()
    {
        var first = SearchPage.Answer(_data, "shared");
        Assert.Equal(SearchPage.First, first.Payments.Count);
        Assert.True(first.Count > SearchPage.First);
        Assert.Equal(first.Count, SearchPage.Answer(_data, "shared", isAll: true).Payments.Count);
    }

    [Fact]
    public void TheLatestSearchesAreKeptOnce()
    {
        foreach (var text in new[] { "a", "b", "A", " ", "c", "d", "e", "f", "g" })
            SearchPage.Keep(_data, text);
        Assert.Equal(["g", "f", "e", "d", "c", "A"], SearchPage.Recent(_data));
        SearchPage.Forget(_data);
        Assert.Empty(SearchPage.Recent(_data));
    }

    // ----------------------------------------------------------------- rules

    [Fact]
    public void EachRuleSaysWhatItFiles()
    {
        var rules = RulesPage.Answer(_data).Rules;
        Assert.Equal(Enumerable.Range(1, rules.Count), rules.Select(r => r.Number));
        var harbour = Rule("HARBOUR HOMES");
        Assert.Equal(("Home loan & rent › Rent", "Spending", 7, "used"), (harbour.Category, harbour.Section, harbour.Payments, harbour.State));
        Assert.Equal(harbour.Payments, SearchPage.Behind(_data, $"rule {harbour.Id}").Count);
        Assert.Contains(rules, r => r.State == "unused");
    }

    [Fact]
    public void ANewRuleIsAboveAndSaysFirstWhatItDoes()
    {
        var wish = new RuleWish(null, "contains", "harbour", "out", null, null, Leaf("Eating out › Restaurant"), null);
        var tried = RulesPage.Try(_data, wish);
        Assert.Equal((7, 0, 7, null), (tried.Fits, tried.Taken, tried.ToMove, tried.Problem));
        Assert.Equal([new PlaceCount("Home loan & rent › Rent", 7)], tried.Moving);
        Assert.True(tried.CanLeave);
        var before = Filed();
        var id = RulesPage.Save(_data, wish);
        Assert.Equal((id, 1, "Contains harbour", 7), (Rule("Contains harbour").Id, Rule("Contains harbour").Number, Rule("Contains harbour").Name, Rule("Contains harbour").Payments));
        var old = Rule("HARBOUR HOMES");
        Assert.Equal(("never", 0, 1), (old.State, old.Payments, old.BlockedBy));
        Undo();
        Assert.Equal(before, Filed());
    }

    [Fact]
    public void PaymentsThatAreFiledAlreadyCanStay()
    {
        var before = Filed();
        RulesPage.Save(_data, new RuleWish(null, "contains", "harbour", null, null, null, Leaf("Eating out › Restaurant"), "Private", Moves: false));
        Assert.Equal(before, Filed());
        // One undo for the rule, its tag and what was kept.
        Undo();
        Assert.Equal(before, Filed());
        Assert.DoesNotContain(RulesPage.Answer(_data).Rules, r => r.Name == "Contains harbour");
    }

    [Fact]
    public void ATagRuleForLaterLeavesWhatTheUserFiledToo()
    {
        var row = _data.Rows.First(r => r.Tx.Description == "HARBOUR HOMES");
        TransactionsPage.SetCategory(_data, row.Id, Leaf("Eating out › Café"));
        Assert.Equal("Shared", _data.Rows.First(r => r.Id == row.Id).Tag);
        RulesPage.Save(_data, new RuleWish(null, "is", "HARBOUR HOMES", null, null, null, Leaf("Eating out › Restaurant"), "Private", Moves: false));
        Assert.Equal((Leaf("Eating out › Café"), "Shared"), _data.Rows.First(r => r.Id == row.Id) is var now ? (now.CategoryId, now.Tag) : default);
    }

    [Fact]
    public void TakingTheTagFromARuleForLaterLeavesItOnWhatIsThere()
    {
        var id = RulesPage.Save(_data, new RuleWish(null, "is", "HARBOUR HOMES", null, null, null, Leaf("Home loan & rent › Rent"), "Private"));
        var before = Filed();
        RulesPage.Save(_data, new RuleWish(id, "is", "HARBOUR HOMES", null, null, null, Leaf("Eating out › Restaurant"), null, Moves: false));
        Assert.Equal(before, Filed());
        Assert.All(_data.Rows.Where(r => r.Tx.Description == "HARBOUR HOMES"), r => Assert.Equal("Private", r.Tag));
        Assert.Null(RulesPage.Open(_data, id).Tag);
    }

    [Fact]
    public void TakingTheTagFromARuleForLaterLeavesItWhereTheCategoryHasNoUsualOne()
    {
        var rent = Leaf("Home loan & rent › Rent");
        _data.SetDefaultTag(rent, Tags.Depends);
        var id = RulesPage.Save(_data, new RuleWish(null, "is", "HARBOUR HOMES", null, null, null, rent, "Private"));
        var before = Filed();
        Assert.Contains(before, r => r.EndsWith($"{rent} Private", StringComparison.Ordinal));
        var wish = new RuleWish(id, "is", "HARBOUR HOMES", null, null, null, rent, null);
        Assert.Equal((7, true), (RulesPage.Try(_data, wish).ToRetag, RulesPage.Try(_data, wish).CanLeave));
        RulesPage.Save(_data, wish with { Moves = false });
        Assert.Equal(before, Filed());
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ARuleForLaterLeavesWhatHasATagOfItsOwnOrWasReviewed(bool isReviewed)
    {
        var id = RulesPage.Save(_data, new RuleWish(null, "is", "HARBOUR HOMES", null, null, null, Leaf("Home loan & rent › Rent"), null));
        string[] rows = [.. _data.Rows.Where(r => r.Tx.Description == "HARBOUR HOMES").Select(r => r.Id)];
        if (isReviewed)
            _data.MarkReviewed(rows);
        else
            _data.SetTag(rows, "Private");
        var before = Filed();
        RulesPage.Save(_data, new RuleWish(id, "is", "HARBOUR HOMES", null, null, null, Leaf("Eating out › Restaurant"), null, Moves: false));
        Assert.Equal(before, Filed());
    }

    [Fact]
    public void OfASplitPaymentOnlyTheLinesThatFitAreListed()
    {
        var row = _data.Rows.First(r => r.Tx is { Description: "HARBOUR HOMES", Date.Month: 11 });
        var (food, home, all) = (Leaf("Eating out › Café"), Leaf("Home loan & rent › Rent"), row.Tx.Amount);
        var before = (Food: SearchPage.Behind(_data, $"category {food}"), Home: SearchPage.Behind(_data, $"category {home}"));
        _data.Split(row, [new(food, "Private", -20m), new(home, "Shared", all + 20)]);
        decimal Sum(SearchAnswer answer) => decimal.Parse(answer.Sum, System.Globalization.CultureInfo.InvariantCulture);
        var after = (Food: SearchPage.Behind(_data, $"category {food}", true), Home: SearchPage.Behind(_data, $"category {home}", true));
        // The other months are split alike.
        var months = after.Food.Payments.Count(p => p.Title == "HARBOUR HOMES");
        Assert.Equal((-20m * months, 20m * months), (Sum(after.Food) - Sum(before.Food), Sum(after.Home) - Sum(before.Home)));
        Assert.Equal("-20.00", after.Food.Payments.Single(p => p.Id == row.Id).Amount);

        // By the tag of any of its lines.
        Assert.All(["private harbour", "shared harbour"], text => Assert.Contains(SearchPage.Answer(_data, text, true).Payments, p => p.Id == row.Id));

        PaymentRow Listed(string? category = null, string? tag = null) =>
            TransactionsPage.Answer(_data, new(2026, 11, TransactionsPage.Money, false, null, category, tag)).Days.SelectMany(d => d.Rows).Single(r => r.Id == row.Id);
        var whole = TransactionsPage.Amount(all);
        Assert.Equal((whole, null), (Listed().Amount, Listed().Whole));
        // Nobody owes anything for the private line.
        Assert.Equal(("-20.00", whole, null), (Listed(food).Amount, Listed(food).Whole, Listed(food).PartnerPart));
        Assert.Equal((TransactionsPage.Amount(all + 20), whole), (Listed(tag: "Shared").Amount, Listed(tag: "Shared").Whole));
        Assert.Equal(Listed().PartnerPart, Listed(food).WholePartnerPart);
    }

    [Fact]
    public void WhatTheUserFiledIsNeverMoved()
    {
        var row = _data.Rows.First(r => r.Tx.Description == "HARBOUR HOMES");
        TransactionsPage.SetCategory(_data, row.Id, Leaf("Eating out › Café"));
        var wish = new RuleWish(null, "is", "HARBOUR HOMES", null, null, null, Leaf("Eating out › Restaurant"), null);
        Assert.Equal((7, 1, 6), (RulesPage.Try(_data, wish).Fits, RulesPage.Try(_data, wish).Yours, RulesPage.Try(_data, wish).ToMove));
        RulesPage.Save(_data, wish);
        Assert.Equal(Leaf("Eating out › Café"), _data.Rows.First(r => r.Id == row.Id).CategoryId);
    }

    [Fact]
    public void ATagBesideTheCategoryIsPartOfTheRule()
    {
        var id = RulesPage.Save(_data, new RuleWish(null, "is", "HARBOUR HOMES", null, null, null, Leaf("Home loan & rent › Rent"), "Private"));
        Assert.All(_data.Rows.Where(r => r.Tx.Description == "HARBOUR HOMES"), r => Assert.Equal("Private", r.Tag));
        Assert.Empty(RulesPage.Answer(_data).TagRules);
        Assert.Equal("Private", RulesPage.Open(_data, id).Tag);
        RulesPage.Save(_data, new RuleWish(id, "is", "HARBOUR HOMES", null, null, null, Leaf("Home loan & rent › Rent"), null));
        Assert.All(_data.Rows.Where(r => r.Tx.Description == "HARBOUR HOMES"), r => Assert.Equal("Shared", r.Tag));
        RulesPage.Delete(_data, id);
        Assert.DoesNotContain(_data.Rules, r => r.Id.StartsWith(id, StringComparison.Ordinal));
    }

    [Fact]
    public void AnotherTagAloneIsToldFirstAndCanLeaveWhatIsThere()
    {
        var rent = Leaf("Home loan & rent › Rent");
        var id = RulesPage.Save(_data, new RuleWish(null, "is", "HARBOUR HOMES", null, null, null, rent, null));
        var wish = new RuleWish(id, "is", "HARBOUR HOMES", null, null, null, rent, "Private");
        var tried = RulesPage.Try(_data, wish);
        Assert.Equal((0, 7, true), (tried.ToMove, tried.ToRetag, tried.CanLeave));
        var before = Filed();
        RulesPage.Save(_data, wish with { Moves = false });
        Assert.Equal(before, Filed());

        RulesPage.Save(_data, new RuleWish(null, "is", "FRESHMART", null, null, null, Leaf("Groceries › Supermarket"), "Private"));
        var fresh = RulesPage.Answer(_data).Rules.Single(r => r.Name == "FRESHMART" && r.Number == 1).Id;
        // Saved as it is, it changes nothing. Without the tag, they go back to the category's.
        Assert.Equal(0, RulesPage.Try(_data, new RuleWish(fresh, "is", "FRESHMART", null, null, null, Leaf("Groceries › Supermarket"), "Private")).ToRetag);
        Assert.Equal(_data.Rows.Count(r => r.Tx.Description == "FRESHMART"), RulesPage.Try(_data, new RuleWish(fresh, "is", "FRESHMART", null, null, null, Leaf("Groceries › Supermarket"), null)).ToRetag);
    }

    [Fact]
    public void WhatTheSheetHasNoFieldForStaysUntilItIsTakenAway()
    {
        var rent = Leaf("Home loan & rent › Rent");
        _data.SaveRules([new AppRule { Id = "x", Name = "Mine", Order = -50, CategoryId = rent, Regex = "HOME", Conditions = [new RuleCondition { Field = RuleFields.Account, Op = RuleOps.Contains, Values = ["Everyday"] }, new RuleCondition { Field = RuleFields.Description, Op = RuleOps.Is, Values = ["HARBOUR HOMES"] }] }]);
        var sheet = RulesPage.Open(_data, "x");
        Assert.Equal(("is", "HARBOUR HOMES"), (sheet.Match, sheet.Name));
        Assert.Equal(["Account contains Everyday", "Text matches HOME"], sheet.Others.Select(o => o.Text));
        RulesPage.Save(_data, new RuleWish("x", "is", "HARBOUR HOMES", null, "5", null, rent, null));
        var saved = _data.Rules.Single(r => r.Id == "x");
        Assert.Equal((2, "HOME", 5m, "Mine"), (saved.Conditions.Count, saved.Regex, saved.AmountMin, saved.Name));
        RulesPage.Save(_data, new RuleWish("x", "is", "HARBOUR HOMES", null, null, null, rent, null, [.. sheet.Others.Select(o => o.Id)]));
        saved = _data.Rules.Single(r => r.Id == "x");
        Assert.Equal((RuleFields.Description, null), (Assert.Single(saved.Conditions).Field, saved.Regex));
    }

    [Fact]
    public void ARuleFromAPaymentIsAboutItsMerchant()
    {
        var row = _data.Rows.First(r => r.Tx.Description == "FRESHMART");
        var sheet = RulesPage.FromRow(_data, row.Id);
        Assert.Equal((null, "is", "FRESHMART", "out", "Supermarket"), (sheet.Id, sheet.Match, sheet.Name, sheet.Direction, sheet.Category!.Name));
    }

    [Fact]
    public void ARuleNeedsSomethingToGoBy()
    {
        var rent = Leaf("Home loan & rent › Rent");
        Assert.NotNull(RulesPage.Try(_data, new RuleWish(null, "is", " ", "out", null, null, rent, null)).Problem);
        Assert.NotNull(RulesPage.Try(_data, new RuleWish(null, "is", "X", "out", null, null, null, null)).Problem);
        Assert.NotNull(RulesPage.Try(_data, new RuleWish(null, "is", "X", "out", "10", "5", rent, null)).Problem);
        Assert.Throws<RefusedException>(() => RulesPage.Save(_data, new RuleWish(null, "is", "", null, null, null, rent, null)));
        Assert.True(RulesPage.Try(_data, new RuleWish(null, "contains", "MOBILE PAYMENT", null, null, null, CategoryTree.OwnAccounts, null)).IsAnyPayment);
    }

    [Fact]
    public void TheOrderCanBeChanged()
    {
        var ids = RulesPage.Answer(_data).Rules.Select(r => r.Id).ToList();
        ids.Reverse();
        RulesPage.Reorder(_data, ids);
        Assert.Equal(ids, RulesPage.Answer(_data).Rules.Select(r => r.Id));
        // One that this list didn't know yet keeps its place.
        RulesPage.Reorder(_data, [.. ids.Skip(1).Reverse()]);
        Assert.Equal(ids.Count, RulesPage.Answer(_data).Rules.Count);
        Assert.Equal(ids[0], RulesPage.Answer(_data).Rules[0].Id);
    }

    [Fact]
    public void RulesGoOutAndComeBackAsFiles()
    {
        var before = RulesPage.Answer(_data).Rules.Select(r => (r.Name, r.Category)).ToList();
        var files = RulesPage.Export(_data, Path.Combine(_folder, "rules"));
        Assert.Equal(3, files.Count);
        RulesPage.Delete(_data, Rule("HARBOUR HOMES").Id);
        RulesPage.Import(_data, files);
        Assert.Equal(before.Count, RulesPage.Answer(_data).Rules.Count);
        Undo();
        Assert.Equal(before.Count - 1, RulesPage.Answer(_data).Rules.Count);
        var other = Path.Combine(_folder, "notes.txt");
        File.WriteAllText(other, "hello");
        Assert.Throws<RefusedException>(() => RulesPage.Import(_data, [other]));
    }

    // ------------------------------------------------------------ categories

    [Fact]
    public void TheTreeSaysHowManyPaymentsAndWhichTag()
    {
        var spending = CategoriesPage.Answer(_data).Sections.Single(s => s.Id == CategoryTree.Spending);
        Assert.Equal(["Income", "Spending", "Investments", "Transfers"], CategoriesPage.Answer(_data).Sections.Select(s => s.Name));
        Assert.True(spending.Usually);
        foreach (var group in spending.Categories.Where(c => c.IsGroup))
            Assert.True(group.Payments <= group.Children.Sum(c => c.Payments));
        Assert.Equal(("Shared", true), (Node("Groceries").Usual, Node("Groceries").IsGroup));
        Assert.All(CategoriesPage.Answer(_data).Sections[3].Categories, c => Assert.False(c.CanChange));
        Assert.Equal(Node("Supermarket").Payments, SearchPage.Behind(_data, $"category {Leaf("Groceries › Supermarket")}").Count);
    }

    [Fact]
    public void ANewCategoryCanBeUsedAtOnce()
    {
        var leaf = CategoriesPage.Add(_data, new("Pets", CategoryTree.Spending, "Private", "Heart"));
        Assert.Equal("Pets › Other", _data.Tree.PathInSection(leaf));
        Assert.Equal(("Private", "Heart"), (Node("Pets").Usual, Node("Pets").Icon));
        var sub = CategoriesPage.Add(_data, new("Vet", Group("Pets"), null, null));
        Assert.Equal(("Pets › Vet", "Private"), (_data.Tree.PathInSection(sub), _data.Tree.DefaultTag(sub)));
        Undo();
        Undo();
        Assert.DoesNotContain(_data.Tree.Leaves, l => _data.Tree.PathInSection(l.Id).StartsWith("Pets", StringComparison.Ordinal));
        Assert.Throws<RefusedException>(() => CategoriesPage.Add(_data, new("Groceries", CategoryTree.Spending, null, null)));
        Assert.NotNull(CategoriesPage.NameProblem(_data, "Groceries", CategoryTree.Spending, null));
        Assert.Null(CategoriesPage.NameProblem(_data, "Groceries", CategoryTree.Spending, Group("Groceries")));
    }

    [Fact]
    public void TheUsualTagChangesEarlierPaymentsButNotThoseOfTheUser()
    {
        var rows = _data.Rows.Where(r => r.CategoryId == Leaf("Groceries › Supermarket")).ToList();
        TransactionsPage.SetTag(_data, rows[0].Id, "Shared");
        CategoriesPage.SetUsual(_data, Group("Groceries"), "Private");
        Assert.Equal("Shared", _data.Rows.First(r => r.Id == rows[0].Id).Tag);
        Assert.Equal("Private", _data.Rows.First(r => r.Id == rows[1].Id).Tag);
        Assert.Equal("Private", Node("Market").Usual);
        CategoriesPage.SetUsual(_data, Leaf("Groceries › Market"), "Shared");
        Assert.Equal("Mixed", Node("Groceries").Usual);
    }

    [Fact]
    public void ADeletedCategoryGivesItsPaymentsToAnother()
    {
        var (gone, home) = (Leaf("Groceries › Supermarket"), Leaf("Groceries › Market"));
        var choices = CategoriesPage.Choices(_data, gone);
        Assert.StartsWith("Groceries", choices.Homes[0].Group);
        Assert.DoesNotContain(choices.Homes, h => h.Id == gone);
        var before = Node("Market").Payments;
        CategoriesPage.Delete(_data, gone, home, keepsRules: true);
        Assert.Equal(before + choices.Payments - _data.PartnerPaymentsUnder(home), Node("Market").Payments);
        Undo();
        CategoriesPage.Delete(_data, gone, null, keepsRules: true);
        Assert.DoesNotContain(RulesPage.Answer(_data).Rules, r => r.Name == "FRESHMART");
        Assert.All(_data.Rows.Where(r => r.Tx.Description == "FRESHMART" && !r.IsSplit), r => Assert.Null(r.CategoryId));
    }

    [Fact]
    public void CategoriesAreMergedAndRenamed()
    {
        var into = Group("Home");
        CategoriesPage.Merge(_data, Group("Leisure"), into);
        Assert.DoesNotContain(CategoriesPage.Answer(_data).Sections[1].Categories, c => c.Name == "Leisure");
        CategoriesPage.Rename(_data, into, "House");
        Assert.Equal("House", _data.Tree.Find(into)!.Name);
        Assert.Throws<RefusedException>(() => CategoriesPage.Rename(_data, into, "Groceries"));
    }
}
