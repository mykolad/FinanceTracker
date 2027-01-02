using FinanceTracker.Apple;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Tests;

/// <summary>What Apple's model is asked on the iPad, and what becomes of its answers.</summary>
[Collection("Bridge")]
public sealed class AppleSuggestTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));

    public AppleSuggestTests() => SampleData.Fill(_data, _folder);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private LedgerRow RowOf(string id) => _data.Rows.Single(r => r.Id == id);

    private static string Said(string category) => $$"""{"about":"a shop","category":"{{category}}"}""";

    [Fact]
    public void EachMerchantIsAskedOnceAndTheAnswerWaitsForTheUser()
    {
        var left = new List<int>();
        var answered = new List<string>();
        while (SuggestPage.Step(_data).Next is { } next)
        {
            Assert.All(next.Ids, id => Assert.True(RowOf(id).LacksSuggestion));
            Assert.Contains("Transaction: ", next.Prompt);
            Assert.All(next.Choices, c => Assert.Contains(c, next.Instructions));
            left.Add(next.Left);
            SuggestPage.Answered(_data, next.Ids, next.About, Said("Shopping > Online"));
            answered.AddRange(next.Ids);
            Assert.True(left.Count < 100);
        }
        Assert.NotEmpty(answered);
        Assert.Equal(left.OrderDescending().Distinct(), left);
        Assert.Contains(answered, id => RowOf(id) is { Source: RowSource.Suggested, IsReviewed: false } row && _data.Tree.ShortPath(row.CategoryId!) == "Shopping › Online");
    }

    [Fact]
    public void WithoutAnAnswerItIsNotAskedAgainAndNothingIsFiled()
    {
        // A merchant that resembles nothing, or the user's history would say something where the model doesn't.
        _data.AddByHand(new("byhand-test", new DateOnly(2026, 12, 20), "ZYXWV QQ", -12m, "EUR"));
        var next = SuggestPage.Step(_data).Next!;
        while (!next.Prompt.EndsWith("\"ZYXWV QQ\", money out, 12.00 EUR", StringComparison.Ordinal))
        {
            SuggestPage.Answered(_data, next.Ids, next.About, null);
            next = SuggestPage.Step(_data).Next!;
        }
        SuggestPage.Answered(_data, next.Ids, next.About, "I can't help with that.");
        Assert.DoesNotContain(next.Ids, id => SuggestPage.Step(_data).Next?.Ids.Contains(id) == true);
        Assert.All(next.Ids, id => Assert.False(RowOf(id).Suggestion is { } s && ModelPrompt.IsGuess(s)));
        // "Look again" in Settings.
        _data.SetLocal("askedAppleModel", null);
        var open = next.Ids.Where(id => RowOf(id).LacksSuggestion).ToList();
        Assert.Equal(open.Count > 0, SuggestPage.Step(_data).Next?.Ids.Intersect(open).Any() == true);
    }

    [Fact]
    public void AWordInCommonIsOfferedAndNeverFiled()
    {
        // "EXAMPLE" is in the name of a hotel too.
        var friend = _data.Rows.Single(r => r.Tx.Counterparty == "FRIEND EXAMPLE" && r.LacksSuggestion);
        Assert.Equal("Travel › Hotels", _data.Tree.ShortPath(new HistorySuggester(_data.Tree, _data.Rows).Suggest(friend.Tx)!.CategoryId));
        SuggestPage.Answered(_data, [friend.Id], [""], null);
        Assert.Null(RowOf(friend.Id).CategoryId);
        Assert.Contains(TransactionsPage.Categories(_data, friend.Id).Guesses, g => g.Name == "Hotels");
    }

    [Fact]
    public void APersonIsAskedAboutOnlyWhenThePaymentSaysWhatItWasFor()
    {
        string Line(int number, string iban, string what) =>
            $"\"EE000000000000000001\";\"{number}\";\"1{number}.12.2026\";\"{iban}\";\"OTHER PERSON\";\"\";\"MK\";\"D\";\"3{number},00\";\"\";\"202612100000000{number}\";\"{what}\";\"0,00\";\"EUR\";\"\"";
        var header = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "seb-sample.csv")).First();
        var file = Path.Combine(_folder, "people.csv");
        File.WriteAllLines(file, [header, Line(1, "EE000000000000000097", "Mobile payment"), Line(2, "EE000000000000000097", "Concert tickets"), Line(3, "EE000000000000000097", "Lunch")]);
        using var data = new Workspace(new StateStore(":memory:"));
        new ImportPage(data).Add([file]);
        Assert.Equal(3, data.Rows.Count(r => r.LacksSuggestion && Merchant.IsPerson(r.Tx)));

        // Each on its own, as the same person can be paid for very different things.
        var asked = new List<string>();
        while (SuggestPage.Step(data).Next is { } next)
        {
            asked.Add(data.Rows.Single(r => r.Id == next.Ids.Single()).Tx.Description);
            SuggestPage.Answered(data, next.Ids, next.About, Said("Shopping > Online"));
        }
        Assert.Equal(["Concert tickets", "Lunch"], asked.Order());
        Assert.Null(data.Rows.Single(r => r.Tx.Description == "Mobile payment").CategoryId);
    }

    [Fact]
    public void ASuggestionFromTheUsersOwnHistoryIsNewsAlsoWithNothingLeftToAsk()
    {
        string Line(int number, string what) =>
            $"\"EE000000000000000001\";\"{number}\";\"1{number}.12.2026\";\"EE000000000000000097\";\"OTHER PERSON\";\"\";\"MK\";\"D\";\"3{number},00\";\"\";\"202612100000000{number}\";\"{what}\";\"0,00\";\"EUR\";\"\"";
        var header = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "seb-sample.csv")).First();
        var file = Path.Combine(_folder, "people.csv");
        File.WriteAllLines(file, [header, Line(1, "Lunch"), Line(2, "Lunch"), Line(3, "Mobile payment")]);
        using var data = new Workspace(new StateStore(":memory:"));
        new ImportPage(data).Add([file]);
        var eatingOut = TestWorkspace.Restaurant;
        RulesPage.Save(data, new RuleWish(null, "contains", "Lunch", null, null, null, eatingOut, null));
        Assert.Single(data.Rows, r => r.LacksSuggestion);

        // The model isn't asked about a payment that says nothing but the name.
        Assert.Equal(new SuggestStep(null, true), SuggestPage.Step(data));
        Assert.Equal(eatingOut, data.Rows.Single(r => r.Tx.Description == "Mobile payment").Suggestion?.CategoryId);
        Assert.Equal(new SuggestStep(null, false), SuggestPage.Step(data));
    }

    [Fact]
    public void WhatTheUserFiledMeanwhileStays()
    {
        var next = SuggestPage.Step(_data).Next!;
        var mine = _data.Tree.Leaves.Single(l => _data.Tree.ShortPath(l.Id) == "Shopping › Clothing").Id;
        _data.SetCategory([.. next.Ids], mine);
        SuggestPage.Answered(_data, next.Ids, next.About, Said("Shopping > Online"));
        Assert.All(next.Ids, id => Assert.Equal((mine, RowSource.You), (RowOf(id).CategoryId, RowOf(id).Source)));
    }

    [Fact]
    public void AnAnswerIsNotForACashPaymentThatWasChangedMeanwhile()
    {
        _data.AddByHand(new("byhand-test", new DateOnly(2026, 12, 20), "ZYXWV QQ", -12m, "EUR"));
        var next = SuggestPage.Step(_data).Next!;
        while (!next.Ids.Contains("byhand-test"))
        {
            SuggestPage.Answered(_data, next.Ids, next.About, null);
            next = SuggestPage.Step(_data).Next!;
        }
        _data.ChangeByHand(new("byhand-test", new DateOnly(2026, 12, 20), "VWXYZ PP", -12m, "EUR"));
        SuggestPage.Answered(_data, next.Ids, next.About, Said("Shopping > Online"));
        Assert.True(RowOf("byhand-test").LacksSuggestion);
        // It is asked about as it is now.
        var asked = new List<string>();
        while (SuggestPage.Step(_data).Next is { } again)
        {
            asked.Add(again.Prompt);
            SuggestPage.Answered(_data, again.Ids, again.About, null);
        }
        Assert.Contains(asked, p => p.Contains("VWXYZ PP", StringComparison.Ordinal));
    }

    [Fact]
    public void TheTestHidesTheMerchantAndChangesNothing()
    {
        var measure = SuggestPage.ToMeasure(_data);
        Assert.NotEmpty(measure.Questions);
        foreach (var one in measure.Questions)
        {
            var examples = one.Prompt[..one.Prompt.LastIndexOf("Transaction: ", StringComparison.Ordinal)];
            Assert.DoesNotContain($"\"{one.Title}\"", examples);
            Assert.Contains(one.Title, one.Prompt);
            Assert.True(SuggestPage.Measured(_data, one.Id, Said(one.Filed[0].Replace('›', '>'))).IsRight);
            Assert.Equal(new(null, false, false), SuggestPage.Measured(_data, one.Id, Said("Unknown")));
        }
        Assert.Null(_data.LastChange);
    }
}
