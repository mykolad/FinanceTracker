using System.Security.Cryptography;
using System.Text;
using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>The iPad's Settings, on the months that the design was drawn with.</summary>
[Collection("Bridge")]
public sealed class AppleSettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data;

    public AppleSettingsTests()
    {
        _data = new(new StateStore(":memory:"));
        SampleData.Fill(_data, _folder);
    }

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private SettingsAnswer Now => SettingsPage.Answer(_data);

    [Fact]
    public void ItShowsWhatIsSet()
    {
        var now = Now;
        Assert.Equal(3, now.Accounts.Count);
        Assert.All(now.Accounts, a => Assert.Equal("mine", a.Role));
        Assert.Equal(["LHV", "Revolut", "SEB", "Wise"], now.Banks.Where(b => b != "Spiir"));
        Assert.Null(now.Rates);
        Assert.True(now.SplitsLikeBefore);
        Assert.Equal((true, "Maya", "2026-06-01", "-67.92"), (now.Sharing.IsOn, now.Sharing.Partner, now.Sharing.From, now.Sharing.Owed));
        var kind = Assert.Single(now.Sharing.Kinds);
        Assert.Equal(("3/5", "2/5", true), (kind.Mine, kind.Theirs, kind.IsUsual));
        Assert.Equal(5, now.Facts.Count);
    }

    [Fact]
    public void AnAccountCanBeJoint()
    {
        var account = Now.Accounts[0];
        Assert.Contains("joint", account.Roles);
        SettingsPage.SetRole(_data, account.Id, "joint");
        Assert.Equal("joint", Now.Accounts[0].Role);
        SettingsPage.SetRole(_data, account.Id, "mine");
        Assert.Equal("mine", Now.Accounts[0].Role);
        Assert.Throws<RefusedException>(() => SettingsPage.SetRole(_data, account.Id, "none"));
    }

    [Fact]
    public void ANewShareLeavesWhatWasBefore()
    {
        var kind = Now.Sharing.Kinds[0].Id;
        var before = SummaryPage.Answer(_data, "2026-10");
        ShareWish add = new("add", kind, null, "2026-11-01", "50%");
        var tried = SettingsPage.Try(_data, add);
        Assert.Equal((null, "1/2", "1/2"), (tried.Why, tried.Mine, tried.Theirs));
        Assert.True(tried.Payments > 0);
        SettingsPage.Save(_data, add);
        var steps = Now.Sharing.Kinds[0].Steps;
        Assert.Equal(["2026-11-01", null], steps.Select(s => s.From));
        Assert.Equal(tried.Then, PartnerPage.Answer(_data, "2026-12").Now);
        // What is owed today is the one thing that changes there.
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before), System.Text.Json.JsonSerializer.Serialize(SummaryPage.Answer(_data, "2026-10") with { Owed = before.Owed }));

        SettingsPage.Save(_data, new("move", kind, steps[0].Id, "2026-12-01", null));
        Assert.Equal("2026-12-01", Now.Sharing.Kinds[0].Steps[0].From);
        SettingsPage.Save(_data, new("correct", kind, steps[1].Id, null, "2/3"));
        Assert.Equal("2/3", Now.Sharing.Kinds[0].Steps[1].Mine);
        SettingsPage.Save(_data, new("remove", kind, steps[0].Id, null, null));
        Assert.Equal("2/3", Assert.Single(Now.Sharing.Kinds[0].Steps).Mine);
    }

    [Fact]
    public void AShareForAllPaymentsLeavesNoHistory()
    {
        var kind = Now.Sharing.Kinds[0].Id;
        SettingsPage.Save(_data, new("add", kind, null, "2026-11-01", "1/2"));
        var tried = SettingsPage.Try(_data, new("correct", kind, null, null, "1/3"));
        SettingsPage.Save(_data, new("correct", kind, null, null, "1/3"));
        Assert.Equal("1/3", Assert.Single(Now.Sharing.Kinds[0].Steps).Mine);
        Assert.Equal(tried.Then, PartnerPage.Answer(_data, "2026-12").Now);
    }

    [Theory]
    [InlineData("half")]
    [InlineData("3/3")]
    [InlineData("")]
    public void WhatIsNoShareIsRefused(string typed)
    {
        ShareWish wish = new("add", Now.Sharing.Kinds[0].Id, null, "2026-11-01", typed);
        Assert.NotNull(SettingsPage.Try(_data, wish).Why);
        Assert.Throws<RefusedException>(() => SettingsPage.Save(_data, wish));
    }

    [Fact]
    public void AChangeStaysBetweenItsNeighbours()
    {
        var kind = Now.Sharing.Kinds[0].Id;
        SettingsPage.Save(_data, new("add", kind, null, "2026-09-01", "1/2"));
        SettingsPage.Save(_data, new("add", kind, null, "2026-11-01", "2/3"));
        var step = Now.Sharing.Kinds[0].Steps[1];
        Assert.Equal((null, "2026-10-31"), (step.First, step.Last));
        Assert.NotNull(SettingsPage.Try(_data, new("move", kind, step.Id, "2026-11-01", null)).Why);
        Assert.Null(SettingsPage.Try(_data, new("move", kind, step.Id, "2026-10-31", null)).Why);
        Assert.Throws<RefusedException>(() => SettingsPage.Save(_data, new("remove", kind, Now.Sharing.Kinds[0].Steps[2].Id, null, null)));
    }

    [Fact]
    public void AnotherKindNamesTheFirst()
    {
        SettingsPage.AddKind(_data, "Holidays", "1/2", "Household");
        Assert.Equal([("Household", true), ("Holidays", false)], Now.Sharing.Kinds.Select(k => (k.Name, k.IsUsual)));
        // Both at once are one change.
        _data.TakeBack(_data.LastChange!);
        Assert.Single(Now.Sharing.Kinds);
        Assert.NotEqual("Household", Now.Sharing.Kinds[0].Name);
    }

    [Fact]
    public void KindsNeedNamesOfTheirOwn()
    {
        Assert.Throws<RefusedException>(() => SettingsPage.AddKind(_data, "Holidays", "1/2", "holidays"));
        Assert.Throws<RefusedException>(() => SettingsPage.AddKind(_data, "Private", "1/2", "Household"));
        SettingsPage.AddKind(_data, "Holidays", "1/2", "Household");
        var (first, second) = (Now.Sharing.Kinds[0].Id, Now.Sharing.Kinds[1].Id);
        Assert.NotNull(SettingsPage.NameProblem(_data, "household"));
        Assert.Null(SettingsPage.NameProblem(_data, "household", first));
        Assert.Throws<RefusedException>(() => SettingsPage.DeleteKind(_data, first, second));
        SettingsPage.MakeUsual(_data, second);
        SettingsPage.DeleteKind(_data, first, second);
        Assert.Equal("Holidays", Assert.Single(Now.Sharing.Kinds).Name);
    }

    [Fact]
    public void SharingComesBackAsItWas()
    {
        SettingsPage.SetShares(_data, false);
        Assert.Equal((false, 0, "Maya"), (Now.Sharing.IsOn, Now.Sharing.Kinds.Count, Now.Sharing.Partner));
        Assert.DoesNotContain("joint", Now.Accounts[0].Roles);
        SettingsPage.SetShares(_data, true);
        Assert.Equal("3/5", Now.Sharing.Kinds[0].Mine);
    }

    [Fact]
    public void TheGoalAndWhatIsOutside()
    {
        SettingsPage.SetGoal(_data, 10, null);
        Assert.Equal(new GoalSetting(10, null, null), Now.Goal);
        SettingsPage.SetGoal(_data, null, "350");
        Assert.Equal(new GoalSetting(null, "350.00", "EUR"), Now.Goal);
        Assert.Throws<RefusedException>(() => SettingsPage.SetGoal(_data, null, "0"));
        SettingsPage.SetGoal(_data, null, null);
        Assert.Equal(new GoalSetting(null, null, null), Now.Goal);

        SettingsPage.SetOutside(_data, "120", null);
        SettingsPage.SetOutside(_data, "150", "2026-11");
        Assert.Equal([new(null, "120.00", "EUR"), new("2026-11", "150.00", "EUR")], Now.Outside);
        Assert.Contains("2026-11", Now.Months);
        Assert.Throws<RefusedException>(() => SettingsPage.SetOutside(_data, "-1", null));
    }

    [Fact]
    public void AFactIsTurnedOffAndBackOn()
    {
        SettingsPage.SetFact(_data, "price", false);
        Assert.DoesNotContain("price", Now.Facts);
        SettingsPage.SetFact(_data, "price", true);
        Assert.Equal(5, Now.Facts.Count);
    }

    [Fact]
    public void RatesBringPaymentsIntoTheTotals()
    {
        _data.AddImport(new("more", "more.csv", "Example Bank", "", "2026-12-10", "2026-12-11", 2, 2, 0, []), [Paid("a", new DateOnly(2026, 12, 10), -100, "SEK"), Paid("b", new DateOnly(2026, 12, 11), -5, "XYZ")]);
        Assert.Equal((2, 0), (Now.Rates!.Without, Now.Rates.Converted));
        var file = Path.Combine(_folder, "eurofxref-hist.csv");
        File.WriteAllText(file, "Date,USD,SEK,\n2026-12-11,1.1,10.0,\n2026-12-10,1.1,11.0,\n");
        var used = SettingsPage.UseRates(_data, file);
        Assert.Equal((1, 1, null), (used.Counted, used.Left, used.Last));
        Assert.Equal(["XYZ"], used.Currencies);
        Assert.Equal("2026-12-10", Now.Rates!.Latest);
        File.WriteAllText(file, "nothing");
        Assert.Throws<RefusedException>(() => SettingsPage.UseRates(_data, file));
    }

    private static Transaction Paid(string id, DateOnly date, decimal amount, string currency) =>
        new() { Id = id, Bank = "Example Bank", Account = "Everyday", Date = date, Amount = amount, Currency = currency, Description = id, Counterparty = "SHOP", SourceFile = "x.csv" };

    [Fact]
    public void NamesAreChangedAsTheyWereShown()
    {
        SettingsPage.ChangeNames(_data, Now.Names, ["YOUR NAME", "Y. NAME", " "]);
        Assert.Equal(["Y. NAME", "YOUR NAME"], Now.Names.Order(StringComparer.Ordinal));
        SettingsPage.ChangeNames(_data, Now.Names, ["YOUR NAME", "YOUR"]);
        Assert.Contains("YOUR", Now.UnusedNames);
    }
}
