using System.Text;
using System.Text.Json.Nodes;
using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>The iPad's Import page: what became of each file, taking it back, and a bank that the app doesn't know.</summary>
[Collection("Bridge")]
public sealed class AppleImportTests : IDisposable
{
    private const string Unknown = "Booked;Details;Sum;Balance\n03.12.2026;NORTH FERRY;-24,00;312,40\n08.12.2026;LIGHTHOUSE CAFE;-7,50;304,90\n11.12.2026;Interest;0,35;305,25\n";
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));
    private readonly ImportPage _page;

    public AppleImportTests() => _page = new(_data);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private string Written(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    // One payment less than the statement's balances say.
    private string WithoutARow()
    {
        var lines = File.ReadAllLines(Fixture("revolut-account-sample.csv")).ToList();
        lines.RemoveAt(2);
        return Written("short.csv", string.Join('\n', lines));
    }

    private FileLine Line(string name) => _page.Answer().Files.Single(f => f.Name == name);

    [Fact]
    public void GoodFilesComeInAlthoughOthersDoNot()
    {
        _page.Add([Fixture("seb-sample.csv"), WithoutARow(), Written("export(3).csv", Unknown), Written("report.pdf", "%PDF-1.7\n\0\0"), Written("page.xml", "<html><body/></html>"), Path.Combine(_folder, "gone.csv")]);
        Assert.Equal(["imported", "blocked", "unknown", "unreadable", "unreadable", "unreadable"], _page.Answer().Files.Select(f => f.State));
        Assert.Equal(["table", "xml", "open"], _page.Answer().Files.Skip(3).Select(f => f.Reason));
        var seb = Line("seb-sample.csv");
        Assert.True(seb.New > 0 && seb is { Known: 0, Bank: "SEB" });
        Assert.Equal(_data.Rows.Count, _page.Answer().New);
        Assert.Equal("Imported seb-sample.csv", _page.LastChange);

        _page.Add([Fixture("seb-sample.csv")]);
        Assert.Equal((0, seb.New), (_page.Answer().Files[^1].New, _page.Answer().Files[^1].Known));
    }

    [Fact]
    public void ImportAnywayAndRemoveCanBeTakenBack()
    {
        _page.Add([WithoutARow()]);
        var file = Line("short.csv");
        Assert.Equal(("blocked", "difference"), (file.State, file.Reason));
        Assert.Null(_page.LastChange);
        var rows = _page.Rows(file.Id).Accounts.Single(a => a.Difference is { Missing: not "0.00" });
        Assert.Equal(file.Difference, rows.Difference);
        Assert.Contains(rows.Rows, r => r.Missing == rows.Difference!.Missing);

        _page.ImportAnyway(file.Id);
        Assert.Equal(("forced", _data.Rows.Count), (Line("short.csv").State, Line("short.csv").New));
        Assert.Throws<RefusedException>(() => _page.Remove(file.Id));
        _page.TakeBack();
        Assert.Equal(("blocked", 0), (Line("short.csv").State, _data.Rows.Count));

        _page.Remove(file.Id);
        Assert.Empty(_page.Answer().Files);
        _page.TakeBack();
        Assert.Single(_page.Answer().Files);
        Assert.Null(_page.LastChange);
    }

    [Fact]
    public void OneUndoTakesAWholeImportOutButOnlyAfterWhatCameLater()
    {
        _page.Add([Fixture("seb-sample.csv"), Fixture("lhv-sample.csv")]);
        Assert.Equal("Imported 2 files", _page.LastChange);
        _data.SetCategory([_data.Rows[0].Id], _data.Tree.LeavesUnder(CategoryTree.Spending).First().Id);
        Assert.Null(_page.LastChange);
        Assert.Throws<RefusedException>(_page.TakeBack);
        _data.TakeBack(_data.LastChange!);
        _page.Finish();
        Assert.Empty(_page.Answer().Files);
        Assert.Equal("Imported 2 files", _page.LastChange);
        _page.TakeBack();
        Assert.Empty(_data.Rows);
    }

    [Fact]
    public void WhatWaitsIsCountedWithItsMonths()
    {
        _page.Add([Fixture("seb-sample.csv"), Fixture("revolut-account-sample.csv")]);
        var answer = _page.Answer();
        Assert.InRange(answer.ToReview, 1, answer.New - 1);
        Assert.Equal(("2026-01", TransactionsPage.Money), (answer.NewestMonth, answer.ReviewTab));
        Assert.Equal(["2026-01"], answer.ReviewMonths);
    }

    [Fact]
    public void AnUnknownBankIsSetUpOnce()
    {
        _page.Add([Written("export(3).csv", Unknown), Written("export(4).csv", Unknown.Replace(".12.2026", ".11.2026", StringComparison.Ordinal))]);
        var file = Line("export(3).csv");
        var guess = _page.Guess(file.Id);
        // Nothing in the header says date, so it is told by the rows. "Sum" isn't a word the app knows.
        Assert.Equal((0, null, 1, 3), (guess.Wish.Date, guess.Wish.Amount, guess.Wish.Description, guess.Wish.Balance));
        Assert.Equal(["03.12.2026", "NORTH FERRY", "-24,00", "312,40"], guess.Rows[0]);
        var wish = guess.Wish with { Amount = 2 };
        Assert.Equal((new FileRow("2026-12-03", "NORTH FERRY", "-24.00", "EUR", null), 3, 0, false), (_page.Try(file.Id, wish) is var tried ? tried.First : null, tried.Readable, tried.Unread, tried.IsAllIn));

        Assert.Throws<RefusedException>(() => _page.Save(file.Id, wish));
        Assert.Throws<RefusedException>(() => _page.Save(file.Id, guess.Wish with { Bank = "Harbour Bank" }));
        Assert.Throws<RefusedException>(() => _page.Save(file.Id, wish with { Bank = "Harbour Bank", Amount = 0 }));
        _page.Save(file.Id, wish with { Bank = "Harbour Bank" });
        Assert.Equal(("imported", 3, "Harbour Bank"), (Line("export(3).csv").State, Line("export(3).csv").New, Line("export(3).csv").Bank));
        Assert.Contains(_page.Banks().Banks, b => b is { Name: "Harbour Bank", IsAdded: true });

        // The other one doesn't say whose it is.
        var other = Line("export(4).csv");
        Assert.Equal(("account", "Harbour Bank"), (other.State, Assert.Single(other.Accounts)));
        _page.SetAccount(other.Id, "Harbour Bank savings");
        Assert.Equal(2, _data.Rows.Select(r => r.Tx.Account).Distinct().Count());
        _page.TakeBack();
        Assert.Equal("account", Line("export(4).csv").State);
        _page.TakeBack();
        Assert.Equal(["unknown", "unknown"], _page.Answer().Files.Select(f => f.State));
        Assert.Empty(_data.Formats);
        Assert.Empty(_data.Rows);
    }

    [Fact]
    public void ATableBelowOtherLinesWithTheDirectionInAColumn()
    {
        // No minus anywhere, letters that aren't UTF-8, and the account above the table.
        _page.Add([Written("other.csv", "Konto;EE000000000000000001\nPeriood;01.12.2026-31.12.2026\n\nKuupäev;Saaja;Selgitus;Summa;D/K\n03.12.2026;KÕRTS;Õhtusöök;12,50;D\n04.12.2026;TÖÖANDJA;Palk;1 000,00;K\n", Encoding.Latin1)]);
        var file = Line("other.csv");
        var guess = _page.Guess(file.Id);
        Assert.Equal((0, 3, 2, 4), (guess.Wish.Date, guess.Wish.Amount, guess.Wish.Description, guess.Wish.Direction));
        Assert.True(_page.Try(file.Id, guess.Wish with { Direction = null }).IsAllIn);
        _page.Save(file.Id, guess.Wish with { Bank = "Quibble Bank" });
        Assert.Equal([("Õhtusöök", -12.50m), ("Palk", 1000m)], _data.Rows.OrderBy(r => r.Tx.Date).Select(r => (r.Tx.Description, r.Tx.Amount)));
    }

    [Fact]
    public void MoneyOutAndInWithAColumnEach()
    {
        _page.Add([Written("two.csv", "Date,Details,Paid out,Paid in\n2026-12-03,NORTH FERRY,24.00,\n2026-12-04,Refund,0.00,5.10\n2026-12-05,Broken,,\n")]);
        var file = Line("two.csv");
        var wish = _page.Guess(file.Id).Wish with { Bank = "Quibble Bank", Amount = 2, MoneyIn = 3 };
        Assert.Equal((2, 1), (_page.Try(file.Id, wish).Readable, _page.Try(file.Id, wish).Unread));
        _page.Save(file.Id, wish);
        Assert.Equal([-24.00m, 5.10m], _data.Rows.OrderBy(r => r.Tx.Date).Select(r => r.Tx.Amount));
        Assert.Equal(1, Line("two.csv").Unread);
        Assert.Single(_page.Rows(file.Id).Unread);
    }

    [Fact]
    public void AFileWithTwoBytesForALetterCanBeDescribed()
    {
        var path = Written("wide.csv", "");
        File.WriteAllText(path, "Date,Details,Sum\n2026-12-03,NORTH FERRY,-24.00\n", Encoding.Unicode);
        _page.Add([path]);
        var file = Line("wide.csv");
        Assert.Equal("unknown", file.State);
        _page.Save(file.Id, _page.Guess(file.Id).Wish with { Bank = "Quibble Bank", Amount = 2 });
        Assert.Equal(-24.00m, _data.Rows.Single().Tx.Amount);
    }

    [Fact]
    public void AColumnForMoneyInCountsBeforeOneThatSaysDOrC()
    {
        var path = Written("both.csv", "Date,Details,Paid out,Paid in,Kind\n2026-12-03,NORTH FERRY,24.00,,D\n2026-12-04,Refund,,5.10,C\n");
        var format = new CsvFormat { Bank = "Quibble Bank", Account = "Everyday", Header = "Date,Details,Paid out,Paid in,Kind", Delimiter = ',', DateFormat = "yyyy-MM-dd", DecimalSeparator = '.', DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2, MoneyInColumn = 3, DirectionColumn = 4 };
        Assert.Equal([-24.00m, 5.10m], new CsvFormatParser(format).Read(path).Transactions.Select(t => t.Amount));
    }

    [Fact]
    public void TheBridgeTakesTheQuestions()
    {
        JsonObject Ask(JsonObject question) => JsonNode.Parse(Bridge.Handle(question.ToJsonString()))!.AsObject();
        Assert.True((bool)Ask(new() { ["do"] = "open", ["folder"] = Path.Combine(_folder, "bridge") })["ok"]!);
        try
        {
            var added = Ask(new() { ["do"] = "addStatements", ["paths"] = new JsonArray(Written("export(3).csv", Unknown)) });
            var id = (string)added["files"]![0]!["id"]!;
            var wish = Ask(new() { ["do"] = "guessFormat", ["id"] = id })["wish"]!.DeepClone().AsObject();
            (wish["amount"], wish["bank"]) = (2, "Harbour Bank");
            Assert.Equal(3, (int)Ask(new() { ["do"] = "tryFormat", ["id"] = id, ["format"] = wish.DeepClone() })["readable"]!);
            Assert.Equal(3, (int)Ask(new() { ["do"] = "saveFormat", ["id"] = id, ["format"] = wish.DeepClone() })["new"]!);
            Assert.Equal(3, Ask(new() { ["do"] = "statementRows", ["id"] = id })["accounts"]![0]!["rows"]!.AsArray().Count);
            JsonObject State() => Ask(new() { ["do"] = "state", ["month"] = "2026-12" });
            Assert.Equal("Imported export(3).csv", (string?)State()["undo"]);
            Assert.True((bool)Ask(new() { ["do"] = "takeBack" })["ok"]!);
            Assert.Null(State()["undo"]);
            Assert.True((bool)Ask(new() { ["do"] = "removeStatement", ["id"] = id })["ok"]!);
            Assert.Contains(Ask(new() { ["do"] = "banks" })["banks"]!.AsArray(), b => (string)b!["name"]! == "SEB");
        }
        finally
        {
            Bridge.Handle("""{"do":"close"}""");
        }
    }
}
