using System.Text.Json.Nodes;
using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>What the iPad does with one payment or with several selected ones, on the design's December.</summary>
// The bridge has one set of data open at a time, so these two may not run side by side.
[Collection("Bridge")]
public sealed class ApplePaymentTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));

    public ApplePaymentTests() => SampleData.Fill(_data, _folder);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private TransactionsAnswer Page(bool onlyReview = false, string? by = null, string? category = null, string? tag = null) => TransactionsPage.Answer(_data, new(2026, 12, TransactionsPage.Money, onlyReview, by, category, tag));
    private List<PaymentRow> Rows() => [.. Page().Days.SelectMany(d => d.Rows)];
    private PaymentRow Row(string title) => Rows().First(r => r.Title == title);
    private string Leaf(string path) => _data.Tree.Leaves.First(l => _data.Tree.PathInSection(l.Id) == path).Id;
    private void Undo() => _data.TakeBack(_data.LastChange!);
    private decimal Spent() => MonthSummary.For(_data, new(2026, 12)).Spending;

    [Fact]
    public void ASplitGivesTheFirstLineTheRest()
    {
        var (id, before) = (Row("SUNDAY OVEN").Id, Spent());
        PaymentPage.Split(_data, id, [new(Leaf("Groceries › Supermarket"), Tags.Shared, "999"), new(Leaf("Shopping › Clothing"), Sharing.ForPartner, "3.30"), new(Leaf("Gifts › Gifts"), Tags.Private, "1.50")]);
        var details = PaymentPage.Details(_data, id);
        Assert.Equal([("Supermarket", Tags.Shared, "5.00"), ("Clothing", Sharing.ForPartner, "3.30"), ("Gifts", Tags.Private, "1.50")], details.Lines.Select(l => (l.Name, l.Tag, l.Amount)));
        // Two fifths of the first line and all of the second.
        Assert.Equal((3, "5.30", "Split into 3"), (Row("SUNDAY OVEN").Lines, Row("SUNDAY OVEN").PartnerPart, Row("SUNDAY OVEN").Category));
        Assert.Equal(before, Spent());
        PaymentPage.Join(_data, id);
        Assert.Equal("Supermarket", Row("SUNDAY OVEN").Category);
        Undo();
        Undo();
        Assert.Equal(("Convenience", "suggested"), (Row("SUNDAY OVEN").Category, Row("SUNDAY OVEN").How));
    }

    [Fact]
    public void ASplitThatIsChangedKeepsWhatTheSheetDoesNotShow()
    {
        var id = Row("SUNDAY OVEN").Id;
        LedgerRow Now() => _data.Rows.Single(r => r.Id == id);
        var (food, clothes, gifts) = (Leaf("Groceries › Supermarket"), Leaf("Shopping › Clothing"), Leaf("Gifts › Gifts"));
        PaymentPage.Split(_data, id, [new(food, Tags.Shared, null), new(clothes, Sharing.ForPartner, "3.30"), new(gifts, Tags.Private, "1.50")]);
        var (one, two) = (_data.AddEvent("One").Id, _data.AddEvent("Two").Id);
        _data.Split(Now(), [.. Now().Split], [one, two, null]);
        var share = Row("SUNDAY OVEN").PartnerPart;

        // Nothing is shared for now, so the sheet only says Shared. Another category and amount change nothing else.
        _data.SharesCosts = false;
        var shown = PaymentPage.Details(_data, id).Lines;
        Assert.Equal(Tags.Shared, shown[1].Tag);
        PaymentPage.Split(_data, id, [new(food, shown[0].Tag, null, 0), new(Leaf("Eating out › Café"), shown[1].Tag, "3.30", 1), new(gifts, shown[2].Tag, "1.50", 2)]);
        _data.SharesCosts = true;
        Assert.Equal((Sharing.ForPartner, share), (Now().Split[1].Kind, Row("SUNDAY OVEN").PartnerPart));
        Assert.Equal([one, two, null], Now().Parts.Select(p => p.EventId));

        // A line less, and one more: the others stay in their events.
        PaymentPage.Split(_data, id, [new(food, Tags.Shared, null, 0), new(gifts, Tags.Private, "1.50", 2), new(clothes, Tags.Private, "2.00")]);
        Assert.Equal([one, null, one], Now().Parts.Select(p => p.EventId));
        PaymentPage.Split(_data, id, [new(clothes, Sharing.ForPartner, null, 2), new(gifts, Tags.Private, "1.50", 1)]);
        Assert.Equal([(one, Sharing.ForPartner), (null, null)], Now().Parts.Select((p, i) => (p.EventId, Now().Split[i].Kind)));
    }

    [Theory]
    [InlineData("9.80")]
    [InlineData("12.00")]
    [InlineData("0")]
    [InlineData("")]
    public void ASplitNeedsSomethingInEveryLine(string second)
    {
        var id = Row("SUNDAY OVEN").Id;
        Assert.Throws<RefusedException>(() => PaymentPage.Split(_data, id, [new(Leaf("Groceries › Supermarket"), null, null), new(Leaf("Shopping › Clothing"), null, second)]));
        Assert.Equal(0, Row("SUNDAY OVEN").Lines);
    }

    [Fact]
    public void SeveralAreFiledTaggedAndPutInAnEventAsOneChangeEach()
    {
        string[] ids = [Row("SUNDAY OVEN").Id, Row("PUZZLE ATTIC").Id, Row("PARCEL SHOP").Id];
        var before = Rows().Select(r => (r.Id, r.Category, r.TagName, r.Event)).ToList();
        PaymentPage.SetCategory(_data, ids, Leaf("Gifts › Gifts"));
        Assert.Equal("3 payments filed as Spending › Gifts › Gifts", _data.LastChange!.Text);
        PaymentPage.SetTag(_data, ids, Sharing.ForPartner);
        Assert.Equal("3 payments tagged For Maya", _data.LastChange!.Text);
        PaymentPage.SetEvent(_data, ids, null, "Birthday");
        Assert.Equal("3 payments added to Birthday", _data.LastChange!.Text);
        Assert.All(ids, id => Assert.Equal(("Gifts", "For Maya", "Birthday"), Rows().First(r => r.Id == id) is var r ? (r.Category, r.TagName, r.Event) : default));
        Assert.Contains(TransactionsPage.State(_data, "2026-12").Events, e => e.Name == "Birthday");
        Assert.Throws<RefusedException>(() => PaymentPage.SetEvent(_data, ids, null, "birthday"));
        PaymentPage.SetEvent(_data, ids, null, null);
        Assert.All(ids, id => Assert.Null(Rows().First(r => r.Id == id).Event));
        for (var i = 0; i < 4; i++)
            Undo();
        Assert.Equal(before, Rows().Select(r => (r.Id, r.Category, r.TagName, r.Event)));
        Assert.DoesNotContain(TransactionsPage.State(_data, "2026-12").Events, e => e.Name == "Birthday");
    }

    [Fact]
    public void GroupsAndFilters()
    {
        PaymentPage.SetTag(_data, [Rows().First(r => r is { TagName: "Private", How: null }).Id], Sharing.ForPartner);
        var all = Rows().Select(r => r.Id).Order().ToList();
        foreach (var by in new[] { "merchant", "category", "tag", "account" })
        {
            var groups = Page(by: by).Days;
            Assert.Equal(all, groups.SelectMany(g => g.Rows).Select(r => r.Id).Order());
            Assert.All(groups, g => Assert.False(string.IsNullOrEmpty(g.Title)));
        }
        Assert.Equal("No category yet", Page(by: "category").Days[0].Title);
        Assert.All(Page(category: _data.Tree.Find(Leaf("Groceries › Supermarket"))!.ParentId).Days.SelectMany(d => d.Rows), r => Assert.Equal("Groceries", r.Group));
        Assert.Equal(["For Maya"], Page(tag: Sharing.ForPartner).Days.SelectMany(d => d.Rows).Select(r => r.TagName).Distinct());
        Assert.Equal(["Shared"], Page(tag: Tags.Shared).Days.SelectMany(d => d.Rows).Select(r => r.TagName).Distinct());
        // The main button is about the list that is open.
        Assert.Equal((2, 0), Page(onlyReview: true, tag: Tags.Shared) is var page ? (page.Suggested, page.ToDecide) : default);
        Assert.Equal(2, Page(onlyReview: true, tag: Tags.Shared).ToConfirm.Count);
    }

    [Fact]
    public void CashIsAddedChangedAndDeleted()
    {
        var market = Leaf("Groceries › Market");
        Assert.Equal(Tags.Shared, PaymentPage.UsualTag(_data, new(null, "2026-12-17", "Eggs", "-6.00", market)));
        var id = PaymentPage.Save(_data, new(null, "2026-12-17", "Eggs from the farm", "-6.00", market, Tags.Shared));
        Assert.Equal(("Cash", "-6.00", "Market", "Shared", "2.40"), Row("Eggs from the farm") is var r ? (r.Account, r.Amount, r.Category, r.TagName, r.PartnerPart) : default);
        Assert.False(_data.Rows.First(x => x.Id == id).IsUserTag);
        Assert.Contains(Page(onlyReview: true).Days.SelectMany(d => d.Rows), x => x.Id == id);
        Assert.True(PaymentPage.Details(_data, id).IsByHand);
        PaymentPage.Save(_data, new(id, "2026-12-16", "Eggs", "-7.50"));
        Assert.Equal(("2026-12-16", "-7.50", "Market"), Row("Eggs") is var c ? (c.Date, c.Amount, c.Category) : default);
        PaymentPage.Delete(_data, id);
        Assert.DoesNotContain(Rows(), x => x.Id == id);
        var other = PaymentPage.Save(_data, new(null, "2026-12-17", "Flowers", "-9", market, Tags.Private));
        Assert.True(_data.Rows.First(x => x.Id == other).IsUserTag);
        Assert.Throws<RefusedException>(() => PaymentPage.Save(_data, new(null, "2026-12-17", "Nothing", "0")));
        Assert.Throws<RefusedException>(() => PaymentPage.Delete(_data, Row("SUNDAY OVEN").Id));
    }

    [Fact]
    public void ANoteAndAReceipt()
    {
        var id = Row("SUNDAY OVEN").Id;
        PaymentPage.SetNote(_data, id, " Bread for Sunday ");
        var (receipt, script) = (Path.Combine(_folder, "receipt.jpg"), Path.Combine(_folder, "run.sh"));
        File.WriteAllBytes(receipt, [1, 2, 3]);
        File.WriteAllText(script, "no");
        PaymentPage.AddFile(_data, id, receipt, new(2026, 12, 18));
        Assert.Throws<RefusedException>(() => PaymentPage.AddFile(_data, id, script, new(2026, 12, 18)));
        var details = PaymentPage.Details(_data, id);
        Assert.Equal(("Bread for Sunday", "receipt.jpg", 3L, true), (details.Note, details.Files.Single().Name, details.Files[0].Size, details.Files[0].IsHere));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(PaymentPage.OpenFile(_data, id, details.Files[0].Id, Path.Combine(_folder, "open"))!));
        PaymentPage.RemoveFile(_data, id, details.Files[0].Id);
        Assert.Empty(PaymentPage.Details(_data, id).Files);
        var last = _data.LastChange;
        PaymentPage.SetNote(_data, id, "Bread for Sunday");
        Assert.Same(last, _data.LastChange);
        Assert.Contains(details.BankLine, f => f.Value.Contains("SUNDAY OVEN"));
    }

    [Fact]
    public void TheBridgeTakesTheNewQuestions()
    {
        JsonObject Ask(string question) => JsonNode.Parse(Bridge.Handle(question))!.AsObject();
        var folder = Path.Combine(_folder, "bridge").Replace("\\", "/");
        Assert.True((bool)Ask($$"""{"do":"open","folder":"{{folder}}"}""")["ok"]!);
        try
        {
            Assert.True((bool)Ask($$"""{"do":"sample","folder":"{{folder}}"}""")["ok"]!);
            var id = (string)Ask($$$"""{"do":"saveByHand","payment":{"date":"2026-12-17","what":"Eggs","amount":"-6.00","category":"{{{Leaf("Groceries › Market")}}}"}}""")["id"]!;
            Assert.True((bool)Ask($$"""{"do":"split","id":"{{id}}","lines":[{"categoryId":"{{Leaf("Groceries › Market")}}","tag":"Shared"},{"categoryId":"{{Leaf("Gifts › Gifts")}}","tag":"Private","amount":"2"}]}""")["ok"]!);
            Assert.Equal(["4.00", "2.00"], Ask($$"""{"do":"details","id":"{{id}}"}""")["lines"]!.AsArray().Select(l => (string)l!["amount"]!));
            Assert.Equal("Nothing is left for the first line.", (string?)Ask($$"""{"do":"split","id":"{{id}}","lines":[]}""")["error"]);
            Assert.True((bool)Ask($$"""{"do":"setEvent","ids":["{{id}}"],"name":"Farm"}""")["ok"]!);
            Assert.Contains("Farm", Ask("""{"do":"transactions","query":{"year":2026,"month":12,"tab":"money","onlyReview":false,"groupBy":"tag"}}""").ToJsonString());
        }
        finally
        {
            Ask("""{"do":"close"}""");
        }
    }
}
