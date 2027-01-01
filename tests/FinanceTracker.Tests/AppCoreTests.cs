using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Licensing;
using FinanceTracker.Models;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>A workspace in memory, with rows put straight in.</summary>
internal static class TestWorkspace
{
    public static readonly string Supermarket = CategoryTree.SeedId("Spending", "Groceries", "Supermarket");
    public static readonly string Takeaway = CategoryTree.SeedId("Spending", "Eating out", "Takeaway");
    public static readonly string Restaurant = CategoryTree.SeedId("Spending", "Eating out", "Restaurant");
    public static readonly string EatingOut = CategoryTree.SeedId("Spending", "Eating out");

    public static Workspace With(params Transaction[] rows)
    {
        var workspace = new Workspace(new StateStore(":memory:"));
        Add(workspace, rows);
        return workspace;
    }

    public static void Add(Workspace workspace, params Transaction[] rows) =>
        workspace.AddImport(new ImportRecord("i", "test.csv", "SEB", "", "2026-01-01", "2026-01-31", rows.Length, rows.Length, 0, []),
            rows.Select((r, i) => r.WithId($"r{i}")));

    public static LedgerRow Row(this Workspace workspace, int index) => workspace.Rows.Single(r => r.Id == $"r{index}");

    public static AppRule Rule(string words, string? category, double order = 0, string field = RuleFields.Text) => new()
    {
        Id = AppRule.NewId(),
        Name = words,
        Order = order,
        Conditions = [new RuleCondition { Field = field, Values = RuleText.ParseWords(words) }],
        CategoryId = category,
    };
}

public class ImportTests : IDisposable
{
    private readonly Workspace _workspace = new(new StateStore(":memory:"));
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-import").FullName;

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Delete(_folder, true);
    }

    private string File(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    private ImportedFile Import(string path) => new StatementImporter(_workspace).Import(path);

    [Fact]
    public void Importing_the_same_file_twice_adds_nothing_the_second_time()
    {
        var first = Import(SebSample);
        var second = Import(SebSample);

        Assert.Equal(ImportStatus.Imported, first.Status);
        Assert.Equal(8, first.NewRowIds.Count);
        Assert.Empty(second.NewRowIds);
        Assert.Equal(8, second.DuplicateRows);
        Assert.Equal(8, _workspace.Rows.Count);
    }

    [Fact]
    public void A_Revolut_statement_of_one_account_adds_nothing_to_one_of_all_accounts()
    {
        var text = System.IO.File.ReadAllText(RevolutSample).ReplaceLineEndings("\n");
        // Only the dollar account: the balance line, then its table.
        var lines = text.Split('\n');
        var usd = string.Join('\n', lines.Where(l => !l.StartsWith("Personal Account (EUR),") && !l.StartsWith("Holiday (EUR),")));
        var from = usd.IndexOf("\nPersonal Account (EUR)\n", StringComparison.Ordinal);
        usd = usd.Remove(from, usd.IndexOf("\nPersonal Account (USD)\n", StringComparison.Ordinal) - from);
        var one = File("one-account.csv", usd);

        var all = Import(RevolutSample);
        var again = Import(one);
        Assert.Equal((2, 2, 0), (again.Rows.Count, again.DuplicateRows, again.NewRowIds.Count));
        Assert.Equal(all.Rows.Count, _workspace.Rows.Count);
    }

    [Fact]
    public void Two_identical_purchases_on_one_day_both_survive()
    {
        var coffee = Tx(-3.50m, "COFFEE");
        var ids = Parsing.TransactionId.ForFile([coffee, coffee]);
        Assert.NotEqual(ids[0], ids[1]);
        Assert.Equal(ids, Parsing.TransactionId.ForFile([coffee, coffee]));
    }

    [Fact]
    public void A_bad_date_is_reported_with_its_line_and_the_other_rows_come_in()
    {
        var text = System.IO.File.ReadAllText(SebSample).Replace("\"07.01.2026\"", "\"31.13.2026\"");
        var file = Import(File("bad.csv", text));

        var problem = Assert.Single(file.Result.Problems);
        Assert.Equal("Line 5: date '31.13.2026' could not be read, row skipped.", problem.Message);
        Assert.Equal("Expected day.month.year – there is no month 13.", problem.Hint);
        Assert.Contains("31.13.2026", problem.RawLine);
        Assert.Equal(ImportStatus.ImportedWithWarnings, file.Status);
        Assert.Equal(7, file.NewRowIds.Count);
    }

    [Fact]
    public void Balances_that_add_up_pass_in_the_table_layout()
    {
        var file = Import(RevolutSample);
        Assert.Equal(3, file.Result.BalanceChecks.Count);
        Assert.Empty(file.Result.FailedChecks);
    }

    // The layout of current exports: a block per account instead of one table.
    private const string BlockLayout = """
        "Current Accounts Summaries",,,,,,,
        "Personal Account (EUR)",,,,,,,
        "Financial institution name","Revolut Bank UAB",,,,,,
        "Deposit value",,,,,,,
        ,,"Opening balance","€1,700.00",,,,
        ,,"Closing balance",€485.90,,,,
        "Current Accounts Transaction Statements",,,,,,,
        "Personal Account (EUR)",,,,,,,
        "Transaction statement",,,,,,,
        Date,Description,Category,"Money in/out",Balance,"Tax withheld","Other taxes",Fees
        "Nov 12, 2026","Rent",Home,"-€1,000.00",€700.00,€0.00,€0.00,€0.00
        "Nov 14, 2026","Olive Bistro",Restaurants,-€46.80,€653.20,€0.00,€0.00,€0.00
        "Nov 16, 2026","StreamPlus",Entertainment,-€157.30,€485.90,€0.00,€0.00,€0.00
        Total,,,"-€1,204.10",,€0.00,€0.00,€0.00
        """;

    [Fact]
    public void A_gap_in_the_balances_blocks_the_file_until_the_user_accepts_it()
    {
        var file = Import(File("revolut.csv", BlockLayout));

        var check = Assert.Single(file.Result.FailedChecks);
        Assert.Equal(ImportStatus.Blocked, file.Status);
        Assert.Equal((-1204.10m, -1214.10m, -10m), (check.RowSum, check.StatedChange, check.Difference));
        Assert.Empty(_workspace.Rows);

        var around = file.RowsAroundGap(check);
        Assert.Equal(-10m, around.Single(r => r.Row is null).Missing);
        Assert.Equal("StreamPlus", around[^1].Row!.Description);

        var importer = new StatementImporter(_workspace);
        importer.ImportAnyway(file);
        Assert.Equal(3, _workspace.Rows.Count);
        Assert.Equal(10m, Assert.Single(MonthSummary.For(_workspace, new(2026, 11)).AcceptedDifferences).Amount);

        importer.UndoImportAnyway(file);
        Assert.Empty(_workspace.Rows);
        Assert.Empty(_workspace.Imports);
    }

    [Fact]
    public void An_unknown_bank_is_imported_once_its_format_is_described()
    {
        var path = File("other.csv", "Kuupäev;Selgitus;Summa;Valuuta;Saldo;Viitenumber\n01.11.2026;BOOKSHOP;-12,50;EUR;87,50;A1\n02.11.2026;SALARY;1 000,00;EUR;1 087,50;A2\n");
        var unknown = Import(path);
        Assert.Equal(ImportStatus.Unrecognised, unknown.Status);
        Assert.Equal("Kuupäev;Selgitus;Summa;Valuuta;Saldo;Viitenumber", unknown.FirstLine);

        var guess = Parsing.CsvGuess.FromFile(path);
        Assert.Equal((0, 1, 2, 3, 4), (guess.Date, guess.Description, guess.Amount, guess.Currency, guess.Balance));
        Assert.Equal(("dd.MM.yyyy", ',', ';'), (guess.DateFormat, guess.DecimalSeparator, guess.Delimiter));
        _workspace.SaveFormat("f", new Parsing.CsvFormat
        {
            Bank = "Other", Account = "Other Everyday", Header = guess.Header, Delimiter = guess.Delimiter, DateFormat = guess.DateFormat,
            DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2, CurrencyColumn = 3, BalanceColumn = 4, ReferenceColumn = 5,
        });

        // The layout doesn't say whose statement it is, so nothing is imported until the user does.
        var asks = Import(path);
        Assert.Equal((ImportStatus.NeedsAccount, "Other Everyday"), (asks.Status, Assert.Single(asks.AccountChoices)));
        Assert.Empty(_workspace.Rows);
        var importer = new StatementImporter(_workspace);
        Assert.Equal(ImportStatus.Imported, importer.Import(path, "Other Everyday").Status);
        Assert.Equal(987.50m, _workspace.Rows.Sum(r => r.Tx.Amount));

        // The same rows in another account are that account's own, not duplicates.
        Assert.Equal(2, importer.Import(path, "Other Savings").NewRowIds.Count);
        Assert.Equal(["Other Everyday", "Other Savings"], Import(path).AccountChoices.Order());
        _workspace.SetLeftOut(_workspace.Rows.Select(r => r.Id).ToList(), true);
        Assert.Equal(["Other Everyday", "Other Savings"], Import(path).AccountChoices.Order());
    }

    [Fact]
    public void An_account_column_says_whose_each_row_is()
    {
        var path = File("accounts.csv", "Konto;Date;Text;Amount\nEE000000000000001111;01.11.2026;A;-1\nEE000000000000002222;01.11.2026;A;-1\n");
        var guess = Parsing.CsvGuess.FromFile(path);
        Assert.Equal(0, guess.Account);
        _workspace.SaveFormat("f", new Parsing.CsvFormat
        {
            Bank = "Other", Account = "Other", AccountColumn = guess.Account, Header = guess.Header, DateColumn = 1, DescriptionColumn = 2, AmountColumn = 3,
        });
        Assert.Equal(["Other …1111", "Other …2222"], Import(path).Accounts);
    }
}

public class LedgerTests
{
    [Fact]
    public void The_users_category_survives_any_rule()
    {
        using var w = TestWorkspace.With(Tx(-10m, "FRESHMART"));
        w.SetCategoryAndTag(["r0"], TestWorkspace.Takeaway, Tags.Private);
        w.SaveRules([TestWorkspace.Rule("FRESHMART", TestWorkspace.Supermarket, w.TopOrder(RuleKind.Category))]);

        Assert.Equal((TestWorkspace.Takeaway, Tags.Private, RowSource.You), (w.Row(0).CategoryId, w.Row(0).Tag, w.Row(0).Source));
    }

    [Fact]
    public void The_first_rule_that_matches_wins_and_one_below_never_applies()
    {
        using var w = TestWorkspace.With(Tx(-10m, "CENTRAL MARKET HALL"), Tx(-5m, "VALUEMART"));
        var wide = TestWorkspace.Rule("MARKET, MART", TestWorkspace.Supermarket, -20);
        var narrow = TestWorkspace.Rule("CENTRAL MARKET", TestWorkspace.Restaurant, -10);
        w.SaveRules([wide, narrow]);

        Assert.Equal(TestWorkspace.Supermarket, w.Row(0).CategoryId);
        var stats = RuleAnalysis.Analyse(w.Rows, w.Tree, w.Rules, RuleKind.Category);
        Assert.True(stats[narrow.Id].NeverApplies);
        Assert.Equal(wide.Id, stats[narrow.Id].BlockedBy);

        w.Reorder([narrow.Id, wide.Id]);
        Assert.Equal(TestWorkspace.Restaurant, w.Row(0).CategoryId);
    }

    [Fact]
    public void A_preview_counts_the_rows_that_would_change_and_saves_nothing()
    {
        using var w = TestWorkspace.With(Tx(-10m, "GREENBASKET 1"), Tx(-5m, "GREENBASKET 2"), Tx(-5m, "GREENBASKET PIZZA"));
        var rule = TestWorkspace.Rule("GREENBASKET", TestWorkspace.Supermarket, -20);
        var preview = RuleAnalysis.Preview(w.Input, w.Rows, [.. w.Rules, rule], rule.Id);

        Assert.Equal(3, preview.ChangedRows);
        Assert.Equal([("Uncategorized", 2), ("Eating out", 1)], preview.Changes);
        Assert.Null(w.Row(0).CategoryId);
    }

    [Fact]
    public void A_suggestion_never_files_a_transfer_or_an_investment()
    {
        using var w = TestWorkspace.With(Tx(-10m, "SOMEONE"), Tx(-20m, "SOMETHING"), Tx(-30m, "SHOP"));
        var pension = CategoryTree.SeedId("Investments", "Investments", "Pension");
        w.SetSuggestions([
            ("r0", new Suggestion(CategoryTree.OwnAccounts, Confidence.High, "Looks like your own name", [])),
            ("r1", new Suggestion(pension, Confidence.High, "x", [])),
            ("r2", new Suggestion(TestWorkspace.Supermarket, Confidence.Medium, "x", []))]);

        Assert.Null(w.Row(0).CategoryId);
        Assert.Equal("Looks like your own name", w.Row(0).LikelyTransfer);
        Assert.Null(w.Row(1).CategoryId);
        Assert.Equal(RowSource.Suggested, w.Row(2).Source);
        Assert.All(w.Rows, r => Assert.True(r.NeedsReview));
    }

    [Fact]
    public void Transfers_pair_and_a_lone_leg_asks_for_review()
    {
        using var w = TestWorkspace.With(
            Tx(-500m, "Transfer to own account", account: "A"), Tx(500m, "Transfer to own account", account: "B"),
            Tx(-70m, "Transfer to own account", account: "A"));

        Assert.Equal("T001", w.Row(0).PairId);
        Assert.Equal(w.Row(0), w.Row(1).OtherSide);
        Assert.False(w.Row(0).NeedsReview);
        Assert.True(w.Row(2) is { IsOneSided: true, NeedsReview: true });
        Assert.Null(w.Row(0).Tag);
    }

    [Fact]
    public void Only_a_transfer_whose_other_side_can_be_imported_asks_for_it()
    {
        using var w = TestWorkspace.With(
            Tx(-70m, "Transfer to own account", account: "A"), Tx(-80m, "Transfer to own account", account: "A"),
            Tx(-800m, "To EUR Flexible Cash Funds", bank: "Revolut", account: "R"), Tx(20m, "From pocket", bank: "Revolut", account: "R"), Tx(-30m, "To pocket", bank: "Other", account: "O"));
        w.SetCategory(["r1"], CategoryTree.OwnAccounts);
        Assert.All(w.Rows, r => Assert.True(r.IsOneSided));
        Assert.Equal(["r0", "r4"], w.Rows.Where(r => r.IsSideMissing).Select(r => r.Id).Order());
        Assert.Equal(["r0", "r4"], w.Rows.Where(r => r.NeedsReview).Select(r => r.Id).Order());
        Assert.Equal(2, MonthSummary.For(w, w.Rows[0].Month).OneSidedTransfers.Count);
        w.MarkReviewed(["r0"]);
        Assert.False(w.Row(0).IsSideMissing);
        // A fund never takes the other side of another transfer.
        using var fund = TestWorkspace.With(Tx(-800m, "To EUR Flexible Cash Funds", bank: "Revolut", account: "R"), Tx(800m, "Transfer to own account", account: "A"));
        Assert.Equal((null, true), (fund.Row(0).OtherSide, fund.Row(1).IsSideMissing));
    }

    [Fact]
    public void An_unfiled_row_matching_a_lone_transfer_is_offered_not_filed()
    {
        using var w = TestWorkspace.With(Tx(-500m, "Transfer to own account", account: "A"), Tx(500m, "SOMEBODY", account: "B"));
        Assert.Null(w.Row(1).CategoryId);
        Assert.NotNull(w.Row(1).LikelyTransfer);

        w.SetNotTransfer("r1");
        Assert.Null(w.Row(1).LikelyTransfer);
    }

    [Fact]
    public void A_split_must_add_up_and_its_lines_count_separately()
    {
        using var w = TestWorkspace.With(Tx(-120m, "FRESHMART"));
        var lines = new List<SplitLine> { new(TestWorkspace.Supermarket, Tags.Shared, -100m), new(TestWorkspace.Takeaway, Tags.Private, -19.99m) };
        Assert.Throws<ArgumentException>(() => w.Split(w.Row(0), lines));

        lines[1] = lines[1] with { Amount = -20m };
        w.Split(w.Row(0), lines);
        var summary = MonthSummary.For(w, new(2026, 1));
        Assert.Equal((-120m, 100m, 20m), (summary.Spending, summary.SpendingByCategory.Shared, summary.SpendingByCategory.Private));
        Assert.Equal(2, Excel.MonthExport.ToTransactions(w.Rows, w.Tree).Count);
    }

    [Fact]
    public void Deleting_a_category_moves_its_rows_and_rules_and_can_be_undone()
    {
        using var w = TestWorkspace.With(Tx(-10m, "PIZZA CORNER"), Tx(-10m, "CORNER SHOP"));
        w.SetCategory(["r1"], TestWorkspace.Takeaway);
        var rules = w.RulesUnder(TestWorkspace.Takeaway).Count();

        var undo = w.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: true);
        Assert.All(w.Rows, r => Assert.Equal(TestWorkspace.Restaurant, r.CategoryId));
        w.Undo(undo);
        Assert.All(w.Rows, r => Assert.Equal(TestWorkspace.Takeaway, r.CategoryId));
        Assert.Equal(rules, w.RulesUnder(TestWorkspace.Takeaway).Count());

        w.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: false);
        Assert.All(w.Rows, r => Assert.Equal(TestWorkspace.Restaurant, r.CategoryId));
        Assert.DoesNotContain(w.Rules, r => r.CategoryId == TestWorkspace.Takeaway);
    }

    [Fact]
    public void Totals_equal_the_rows_and_leave_out_what_cannot_be_added()
    {
        using var w = TestWorkspace.With(Tx(2500m, "Salary"), Tx(-40m, "LIDL"), Tx(5m, "LIDL refund"), Tx(-35m, "SOMEONE"),
            Tx(-20m, "LIDL", currency: "USD"), Tx(-100m, "for pension savings"));
        var s = MonthSummary.For(w, new(2026, 1));

        Assert.Equal((2500m, -35m, -100m, 2365m), (s.Income, s.Spending, s.Investments, s.Net));
        Assert.Equal(35m, s.UncategorizedAmount);
        Assert.Single(s.OtherCurrency);
        Assert.Equal(-s.Spending, s.SpendingByCategory.Children.Sum(c => c.Total));
    }

    [Fact]
    public void What_is_behind_a_figure_adds_up_to_it()
    {
        using var w = TestWorkspace.With(Tx(2500m, "Salary"), Tx(-40m, "LIDL"), Tx(-90m, "LIDL"), Tx(-35m, "SOMEONE"), Tx(-100m, "for pension savings"), Tx(-60m, "QUIBBLE"));
        w.SharesCosts = true;
        w.SetCategoryAndTag(["r1"], TestWorkspace.Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r2"], TestWorkspace.Supermarket, Tags.Private);
        w.Split(w.Row(5), [new SplitLine(TestWorkspace.Supermarket, Tags.Shared, -20m), new SplitLine(CategoryTree.OwnAccounts, null, -40m)]);
        var (made, trip) = w.AddEvent("Trip");
        w.After(made, () => w.SetEvent(["r2"], trip));
        w.StartSharing("Anna", Ratio.Half);
        foreach (var mine in new[] { false, true })
        {
            foreach (var isWithout in new[] { false, true })
            {
                foreach (var tag in new[] { null, Tags.Shared, Tags.Private })
                {
                    var s = MonthSummary.For(w, new(2026, 1), tag, isWithout, mine);
                    decimal Sum(string section) => s.Behind(section).Sum(p => p.Amount);
                    Assert.Equal((s.Income, s.Investments, -s.SpendingByCategory.Total), (Sum(CategoryTree.Income), Sum(CategoryTree.Investments), Sum(CategoryTree.Spending)));
                    Assert.True(tag is not null || Sum(CategoryTree.Spending) == s.Spending);
                }
            }
        }
        Assert.Equal(["r1", "r2", "r5"], MonthSummary.For(w, new(2026, 1)).Behind(CategoryTree.Spending).Select(p => p.Row.Id).Order());
    }

    [Fact]
    public void Wording_banks_use_for_any_payment_asks_for_the_users_name()
    {
        using var w = TestWorkspace.With();
        var rule = TestWorkspace.Rule("MOBILE PAYMENT", CategoryTree.OwnAccounts);
        Assert.True(RuleAnalysis.NeedsOwnName(rule, w.Tree));
        rule.Conditions.Add(RuleAnalysis.OwnNameCondition(["Your Name"]));
        Assert.False(RuleAnalysis.NeedsOwnName(rule, w.Tree));
        Assert.Equal(["Your Name", "Name Your"], rule.Conditions[1].Values);
        Assert.Null(RuleAnalysis.FromRow(TestWorkspace.With(Tx(-5m, "Mobile payment")).Row(0), 0, true));
    }

    [Theory]
    [InlineData("a, b c ,d", new[] { "a", "b c", "d" })]
    [InlineData("\"a, b\", c", new[] { "a, b", "c" })]
    [InlineData("\"ATM \"", new[] { "ATM " })]
    [InlineData("say \"hi\"", new[] { "say \"hi\"" })]
    public void Words_survive_the_text_box(string text, string[] words)
    {
        Assert.Equal(words, RuleText.ParseWords(text));
        Assert.Equal(words, RuleText.ParseWords(RuleText.FormatWords(words)));
    }
}

public class SuggestionTests
{
    [Fact]
    public void The_same_merchant_filed_twice_is_certain_and_filed_two_ways_is_not()
    {
        using var w = TestWorkspace.With(Tx(-1m, "BOOKNOOK 1"), Tx(-2m, "BOOKNOOK 2"), Tx(-3m, "BOOKNOOK 3"));
        w.SetCategory(["r0", "r1"], TestWorkspace.Supermarket);
        var sure = new HistorySuggester(w.Tree, w.Rows).Suggest(w.Row(2).Tx)!;
        Assert.Equal((TestWorkspace.Supermarket, Confidence.High), (sure.CategoryId, sure.Confidence));
        Assert.Equal("Similar to 2 rows filed as Groceries, last in January.", sure.Reason);

        w.SetCategory(["r1"], TestWorkspace.Takeaway);
        Assert.Equal(Confidence.Low, new HistorySuggester(w.Tree, w.Rows).Suggest(w.Row(2).Tx)!.Confidence);
    }

    [Fact]
    public void A_word_in_common_with_another_merchant_is_offered_and_is_no_suggestion()
    {
        using var w = TestWorkspace.With(Tx(-90m, "QUIBBLE HOTEL"), Tx(-5m, "QUIBBLE CORNER"), Tx(-6m, "QUIBBLE PLACE"));
        w.SetCategory(["r0"], TestWorkspace.Supermarket);
        w.SetCategory(["r1"], TestWorkspace.Takeaway);
        var history = new HistorySuggester(w.Tree, w.Rows);
        var row = w.Row(2);

        Assert.Null(ModelTurn.Choose(history.SuggestSame(row.Tx), null));
        Assert.Equal(2, OfferedCategories.For(row, history, w.Tree, w.Sharing).Count);
        // Two such merchants filed differently don't stand in the model's way either.
        var answer = ModelPrompt.Parse("{\"category\": \"Takeaway\"}", row.Tx, w.Tree);
        Assert.Same(answer, ModelTurn.Choose(history.SuggestSame(row.Tx), answer));
    }

    [Theory]
    [InlineData("QUIBBLE PHARMACY CENTRAL", "QUIBBLE", true)]
    [InlineData("QUIBBLE", "QUIBBLE NORTH", true)]
    [InlineData("QUIBBLE OÜ", "AS Quibble", true)]
    [InlineData("QUIBBLE.COM*NORTH", "quibble.com", true)]
    [InlineData("\"QUIBBLE NOOK\" AB NORTH", "AB QUIBBLE NOOK NORTH", true)]
    [InlineData("QUIBBLE NORTH", "QUIBBLE SOUTH", false)]
    [InlineData("QUIBBLERS", "QUIBBLE", false)]
    // Another business of that name.
    [InlineData("QUIBBLE", "QUIBBLE PANK", false)]
    [InlineData("QUIBBLE INSURANCE", "QUIBBLE", false)]
    // Too short to say who it is, or nothing but a company's form.
    [InlineData("ABC", "ABC NORTH", false)]
    [InlineData("OÜ", "QUIBBLE OÜ", false)]
    public void A_name_that_is_whole_in_another_one_is_the_same_company(string filed, string text, bool isSame)
    {
        using var w = TestWorkspace.With(Tx(-90m, filed), Tx(-5m, text));
        w.SetCategory(["r0"], TestWorkspace.Takeaway);
        var own = new HistorySuggester(w.Tree, w.Rows).SuggestSame(w.Row(1).Tx);
        Assert.Equal(isSame ? TestWorkspace.Takeaway : null, own?.CategoryId);
        // The model comes first where it has an answer.
        var answer = new Suggestion(TestWorkspace.Supermarket, Confidence.Medium, "", []);
        Assert.Same(answer, ModelTurn.Choose(own, answer));
    }

    [Fact]
    public void One_name_in_another_says_nothing_of_people_or_of_a_brand_that_is_filed_two_ways()
    {
        Transaction To(string name) => new()
        {
            Date = new(2026, 1, 10), Bank = "SEB", Account = "Account A", Description = "Lunch", Counterparty = name, CounterpartyIban = "EE000000000000000001", Amount = -10m, Currency = "EUR",
        };
        using var w = TestWorkspace.With(Tx(-90m, "QUIBBLE"), Tx(-5m, "QUIBBLE FOOD"), Tx(-6m, "QUIBBLE NORTH"), Tx(-7m, "FRIEND EXAMPLE"));
        w.SetCategory(["r0"], TestWorkspace.Supermarket);
        w.SetCategory(["r1"], TestWorkspace.Takeaway);
        w.SetCategory(["r3"], TestWorkspace.Takeaway);
        var history = new HistorySuggester(w.Tree, w.Rows);
        // "QUIBBLE FOOD" isn't in "QUIBBLE NORTH", so only one of the two speaks for it.
        Assert.Equal(TestWorkspace.Supermarket, history.SuggestSame(w.Row(2).Tx)!.CategoryId);
        Assert.Null(history.SuggestSame(Tx(-8m, "QUIBBLE FOOD NORTH")));
        Assert.Null(history.SuggestSame(To("FRIEND EXAMPLE JUNIOR")));
    }

    [Fact]
    public void The_users_own_payments_of_a_merchant_come_before_the_model_where_they_are_certain_or_go_two_ways()
    {
        var answer = new Suggestion(TestWorkspace.Takeaway, Confidence.Medium, "", []);
        Suggestion Own(Confidence confidence, params string[] others) => new(TestWorkspace.Supermarket, confidence, "", others);

        Assert.Equal(TestWorkspace.Supermarket, ModelTurn.Choose(Own(Confidence.High), answer)!.CategoryId);
        Assert.Equal(TestWorkspace.Supermarket, ModelTurn.Choose(Own(Confidence.Low, TestWorkspace.Takeaway), answer)!.CategoryId);
        Assert.Equal(TestWorkspace.Takeaway, ModelTurn.Choose(Own(Confidence.Medium), answer)!.CategoryId);
        Assert.Equal(TestWorkspace.Supermarket, ModelTurn.Choose(Own(Confidence.Medium), null)!.CategoryId);
    }

    [Fact]
    public void A_payment_to_a_person_is_asked_about_by_what_it_was_for()
    {
        Transaction To(string description, string name = "FRIEND EXAMPLE") => new()
        {
            Date = new(2026, 1, 10), Bank = "SEB", Account = "Account A", Description = description, Counterparty = name, CounterpartyIban = "EE000000000000000001", Amount = -10m, Currency = "EUR",
        };

        Assert.False(ModelTurn.MayAsk(To("To FRIEND EXAMPLE")));
        Assert.False(ModelTurn.MayAsk(To("Mobile payment")));
        Assert.True(ModelTurn.MayAsk(To("Piano lesson")));
        Assert.True(ModelTurn.MayAsk(To("Mobile payment", "QUIBBLE OÜ")));
        Assert.True(ModelTurn.MayAsk(Tx(-10m, "QUIBBLE CORNER")));

        Assert.NotEqual(ModelSubject.Of(To("Piano lesson")), ModelSubject.Of(To("Firewood")));
        Assert.Equal(ModelSubject.Of(To("Piano lesson 1")), ModelSubject.Of(To("piano lesson 2")));
        Assert.Equal(ModelSubject.Of(To("Invoice A", "QUIBBLE OÜ")), ModelSubject.Of(To("Order B", "QUIBBLE OÜ")));
        // The same text, and only one of them is to a person.
        var (bare, card) = (ModelSubject.Of(To("Mobile payment", "QUIBBLE CORNER")), ModelSubject.Of(Tx(-10m, "QUIBBLE CORNER")));
        Assert.Equal((false, true), (bare.MayAsk, card.MayAsk));
        Assert.NotEqual(bare, card);
    }

    [Fact]
    public void The_model_is_shown_how_this_user_files_other_merchants()
    {
        using var w = TestWorkspace.With(Tx(-1m, "BOOKNOOK"), Tx(-2m, "QUIBBLE CORNER"), Tx(-3m, "QUIBBLE PLACE"), Tx(-4m, "QUIBBLE PLACE"), Tx(-5m, "NEVER SEEN"), Tx(-6m, "BOOKNOOK SECOND"));
        Assert.Empty(new HistorySuggester(w.Tree, w.Rows).Examples(w.Row(4).Tx, 24));

        w.SetCategory(["r0"], TestWorkspace.Supermarket);
        w.SetCategory(["r1", "r2", "r3"], TestWorkspace.Takeaway);
        var history = new HistorySuggester(w.Tree, w.Rows);
        // One per category, from the merchant filed there most.
        Assert.Equal(["QUIBBLE PLACE", "BOOKNOOK"], history.Examples(w.Row(4).Tx, 24).Select(r => r.Tx.Description));
        // The one that looks alike comes first.
        Assert.Equal("BOOKNOOK", history.Examples(w.Row(5).Tx, 24)[0].Tx.Description);

        // A rule the app comes with files LIDL, and that says nothing about this user. Their own rule does.
        using var fresh = TestWorkspace.With(Tx(-1m, "LIDL"), Tx(-2m, "QUIBBLE"), Tx(-3m, "NEVER SEEN"));
        Assert.Equal(TestWorkspace.Supermarket, fresh.Row(0).CategoryId);
        Assert.Empty(new HistorySuggester(fresh.Tree, fresh.Rows).Examples(fresh.Row(2).Tx, 24));
        // Nor does tagging it: that leaves the category to the rule.
        fresh.SetTag(["r0"], Tags.Private);
        Assert.Empty(new HistorySuggester(fresh.Tree, fresh.Rows).Examples(fresh.Row(2).Tx, 24));
        fresh.SaveRules([TestWorkspace.Rule("QUIBBLE", TestWorkspace.Takeaway, -10)]);
        Assert.Equal("QUIBBLE", Assert.Single(new HistorySuggester(fresh.Tree, fresh.Rows).Examples(fresh.Row(2).Tx, 24)).Tx.Description);

        var question = ModelPrompt.User(w.Row(4).Tx, w.Tree, history.Examples(w.Row(4).Tx, 24));
        Assert.Contains("\"BOOKNOOK\", money out, 1.00 EUR => Groceries > Supermarket", question);
    }

    [Fact]
    public void An_answer_outside_the_tree_is_no_answer()
    {
        using var w = TestWorkspace.With(Tx(-1m, "X"));
        var tx = w.Row(0).Tx;

        var good = ModelPrompt.Parse("Sure! {\"about\": \"A food shop\", \"category\": \"groceries > supermarket\"}", tx, w.Tree)!;
        // Never certain, whatever the model says: it always goes past the user.
        Assert.Equal((TestWorkspace.Supermarket, Confidence.Medium, "Looks like: A food shop"), (good.CategoryId, good.Confidence, good.Reason));
        Assert.Equal(TestWorkspace.Takeaway, ModelPrompt.Parse("{\"category\": \"Takeaway\"}", tx, w.Tree)!.CategoryId);
        // Two categories have an "Activities", so the name alone doesn't say which.
        Assert.Null(ModelPrompt.Parse("{\"category\": \"Activities\"}", tx, w.Tree));
        Assert.Null(ModelPrompt.Parse("{\"category\": \"Unknown\"}", tx, w.Tree));
        Assert.Null(ModelPrompt.Parse("{\"category\": \"Leisure > Camping\"}", tx, w.Tree));
        Assert.Null(ModelPrompt.Parse("no idea", tx, w.Tree));
        Assert.Equal(Confidence.Low, ModelPrompt.Parse("{\"category\": \"Income > Salary\"}", tx, w.Tree)!.Confidence);
    }

    [Fact]
    public void An_answer_without_JSON_counts_only_when_it_is_one_whole_category()
    {
        using var w = TestWorkspace.With(Tx(-1m, "X"), Tx(1m, "Y"));
        var (tx, moneyIn) = (w.Row(0).Tx, w.Row(1).Tx);

        var plain = ModelPrompt.Parse(" Groceries > Supermarket\n", tx, w.Tree)!;
        Assert.Equal((TestWorkspace.Supermarket, Confidence.Medium, "Looks like Groceries › Supermarket."), (plain.CategoryId, plain.Confidence, plain.Reason));
        Assert.True(ModelPrompt.IsGuess(plain));
        // Money going the wrong way is as doubtful as in an answer with JSON.
        Assert.Equal(Confidence.Low, ModelPrompt.Parse("Income > Salary", tx, w.Tree)!.Confidence);
        Assert.Equal(Confidence.Low, ModelPrompt.Parse("Groceries > Supermarket", moneyIn, w.Tree)!.Confidence);

        foreach (var answer in new[]
        {
            "", "Unknown", "Supermarket", "Takeaway", "Groceries", "groceries > supermarket", "Groceries > Supermarkets", "Leisure > Camping",
            "Groceries > Supermarket.", "\"Groceries > Supermarket\"", "It is Groceries > Supermarket", "Groceries > Supermarket\nIncome > Salary",
        })
            Assert.Null(ModelPrompt.Parse(answer, tx, w.Tree));
    }
}

public class SyncTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-sync").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static string? Sync(Workspace w)
    {
        var job = w.Sync.Prepare()!;
        job.Run();
        return w.FinishSync(job).Waiting;
    }

    [Fact]
    public void Two_PCs_can_each_add_a_name()
    {
        var clock = DateTimeOffset.Parse("2026-11-01T10:00:00Z");
        using var a = new Workspace(new StateStore(":memory:", () => clock));
        using var b = new Workspace(new StateStore(":memory:", () => clock));
        a.OwnNames = ["Ann Example"];
        a.Sync.Connect(_folder);
        b.Sync.Connect(_folder);
        Sync(a);
        Sync(b);
        clock = clock.AddMinutes(1);
        a.OwnNames = ["Ann Example", "Ann Sample"];
        b.OwnNames = ["Ann Example", "Anna Example"];
        foreach (var w in new[] { a, b, a })
            Sync(w);
        Assert.Equal(["Ann Example", "Ann Sample", "Anna Example"], a.OwnNames);
        Assert.Equal(a.OwnNames, b.OwnNames);

        clock = clock.AddMinutes(1);
        b.OwnNames = ["Ann Example", "Ann Sample"];
        Sync(b);
        Sync(a);
        Assert.Equal(["Ann Example", "Ann Sample"], a.OwnNames);

        // Each takes another one away, also the one that was kept without a key.
        a.SetSetting("ownName", "Old Example");
        Sync(a);
        Sync(b);
        clock = clock.AddMinutes(1);
        a.OwnNames = ["Ann Example", "Ann Sample"];
        b.OwnNames = ["Old Example", "Ann Example"];
        foreach (var w in new[] { a, b, a })
            Sync(w);
        Assert.Equal(["Ann Example"], a.OwnNames);
        Assert.Equal(["Ann Example"], b.OwnNames);

        // What another PC did while the names were on screen stays.
        a.ChangeOwnNames(["Ann Example", "Gone Example"], ["Ann Example", "Gone Example", "New Example"]);
        Assert.Equal(["Ann Example", "New Example"], a.OwnNames);
        a.ChangeOwnNames(["Ann Example"], ["Ann B Example"]);
        Assert.Equal(["Ann B Example", "New Example"], a.OwnNames.Order());
    }

    [Fact]
    public void Two_PCs_end_up_with_the_same_data_and_the_later_edit_wins()
    {
        var clock = DateTimeOffset.Parse("2026-11-01T10:00:00Z");
        using var a = new Workspace(new StateStore(":memory:", () => clock));
        using var b = new Workspace(new StateStore(":memory:", () => clock));
        TestWorkspace.Add(a, Tx(-10m, "SHOP"), Tx(-20m, "OTHER"));
        a.Sync.Connect(_folder);
        b.Sync.Connect(_folder);
        Sync(a); Sync(b);
        Assert.Equal(2, b.Rows.Count);

        clock = clock.AddMinutes(1);
        a.SetCategory(["r0"], TestWorkspace.Supermarket);
        a.SetTag(["r1"], Tags.Private);
        clock = clock.AddMinutes(1);
        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(a); Sync(b); Sync(a);

        foreach (var w in new[] { a, b })
        {
            Assert.Equal(TestWorkspace.Takeaway, w.Row(0).CategoryId);
            Assert.Equal(Tags.Private, w.Row(1).Tag);
        }
        // Each PC writes only into its own folder.
        Assert.Equal(2, Directory.GetDirectories(_folder).Length);
    }

    [Fact]
    public void The_same_statements_imported_on_two_PCs_while_one_was_offline_come_together_without_duplicates()
    {
        var clock = DateTimeOffset.Parse("2026-11-01T10:00:00Z");
        using var offline = new Workspace(new StateStore(":memory:", () => clock));
        using var other = new Workspace(new StateStore(":memory:", () => clock));
        offline.Sync.Connect(Directory.CreateDirectory(Path.Combine(_folder, "offline")).FullName);
        other.Sync.Connect(Directory.CreateDirectory(Path.Combine(_folder, "cloud")).FullName);

        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.csv");
        foreach (var file in files)
            new StatementImporter(offline).Import(file);
        var ids = offline.Rows.Where(r => !r.IsTransfer).Select(r => r.Id).Take(2).ToList();
        offline.SetCategory([ids[0]], TestWorkspace.Supermarket);
        offline.SetTag([ids[1]], Tags.Private);
        Sync(offline);

        clock = clock.AddHours(1);
        foreach (var file in files.Reverse())
            new StatementImporter(other).Import(file);
        other.SetCategory([ids[0]], TestWorkspace.Takeaway);
        Sync(other);

        // The network is back: each PC's files reach the other.
        foreach (var (from, to) in new[] { ("offline", "cloud"), ("cloud", "offline") })
            foreach (var file in Directory.GetFiles(Path.Combine(_folder, from), "*.jsonl", SearchOption.AllDirectories))
            {
                var target = Path.Combine(_folder, to, Path.GetRelativePath(Path.Combine(_folder, from), file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        var count = offline.Rows.Count;
        Assert.True(count > 5);
        Assert.Null(Sync(offline));
        Assert.Null(Sync(other));

        foreach (var w in new[] { offline, other })
        {
            Assert.Equal(count, w.Rows.Count);
            Assert.Equal(files.Length, w.Imports.Count);
            Assert.Equal(TestWorkspace.Takeaway, w.Rows.Single(r => r.Id == ids[0]).CategoryId);
            Assert.Equal(Tags.Private, w.Rows.Single(r => r.Id == ids[1]).Tag);
        }
    }

    [Fact]
    public void What_a_newer_version_wrote_is_kept_until_this_one_can_read_it()
    {
        static string At(int second) => $"{second * 1000L:D15}-00000-newer";
        var path = Path.Combine(_folder, "old.db");
        var rule = TestWorkspace.Rule("SHOP", TestWorkspace.Supermarket);
        var newer = new Change("rule", rule.Id, "doc", """{"id":"ID","name":"New","kind":"somethingNew","conditions":[],"accounts":["A"]}""".Replace("ID", rule.Id), At(2));
        Change[] written = [new("budget", "b1", "doc", """{"amount":100}""", At(1)), newer];
        using (var old = new Workspace(new StateStore(path)))
        {
            // A bank only the newer version can read: its rows are stored like any other bank's.
            using var pc = TestWorkspace.With(Tx(-10m, "SHOP"));
            pc.Sync.Connect(Path.Combine(_folder, "sync"));
            Sync(pc);
            old.Sync.Connect(Path.Combine(_folder, "sync"));
            Sync(old);
            Assert.Single(old.Rows);
        }
        using (var store = new StateStore(path))
            store.Apply(written);
        using (var old = new Workspace(new StateStore(path)))
        {
            Assert.DoesNotContain(old.Rules, r => r.Id == rule.Id);
            old.SetCategory([old.Rows.Single().Id], TestWorkspace.Takeaway);
        }
        using var after = new StateStore(path);
        foreach (var change in written)
            Assert.Equal((change.Value, change.Stamp), (after.Get(change.Entry), after.StampOf(change.Entry)));
    }

    [Fact]
    public void A_file_that_arrived_in_part_is_left_for_later()
    {
        using var a = TestWorkspace.With(Tx(-10m, "SHOP"));
        using var b = new Workspace(new StateStore(":memory:"));
        a.Sync.Connect(_folder);
        Sync(a);
        var file = Directory.GetFiles(_folder, "*.jsonl", SearchOption.AllDirectories).Single();
        var whole = File.ReadAllBytes(file);
        File.WriteAllBytes(file, whole[..(whole.Length / 2)]);

        b.Sync.Connect(_folder);
        Assert.NotNull(Sync(b));
        Assert.Empty(b.Rows);

        File.WriteAllBytes(file, whole);
        Assert.Null(Sync(b));
        Assert.Single(b.Rows);
    }

    [Fact]
    public void Two_PCs_with_a_copy_of_the_same_database_still_get_each_others_changes()
    {
        var (first, second) = (Path.Combine(_folder, "first.db"), Path.Combine(_folder, "second.db"));
        var shared = Path.Combine(_folder, "shared");
        using (var w = new Workspace(new StateStore(first)))
        {
            TestWorkspace.Add(w, Tx(-10m, "SHOP"), Tx(-20m, "OTHER"));
            w.Sync.Connect(shared);
            Sync(w);
        }
        File.Copy(first, second);
        using var a = new Workspace(new StateStore(first));
        using var b = new Workspace(new StateStore(second));
        a.SetCategory(["r0"], TestWorkspace.Supermarket);
        b.SetCategory(["r1"], TestWorkspace.Takeaway);
        Sync(a); Sync(b); Sync(a);
        foreach (var w in new[] { a, b })
            Assert.Equal((TestWorkspace.Supermarket, TestWorkspace.Takeaway), (w.Row(0).CategoryId, w.Row(1).CategoryId));
    }

    [Fact]
    public void Edits_made_at_the_same_moment_on_two_copies_end_up_the_same()
    {
        var (first, second) = (Path.Combine(_folder, "first.db"), Path.Combine(_folder, "second.db"));
        var clock = DateTimeOffset.Parse("2026-11-01T10:00:00Z");
        using (var w = new Workspace(new StateStore(first, () => clock)))
        {
            TestWorkspace.Add(w, Tx(-10m, "SHOP"));
            w.Sync.Connect(Path.Combine(_folder, "shared"));
            Sync(w);
        }
        File.Copy(first, second);
        clock = clock.AddMinutes(1);
        using var a = new Workspace(new StateStore(first, () => clock));
        using var b = new Workspace(new StateStore(second, () => clock));
        a.SetCategory(["r0"], TestWorkspace.Supermarket);
        b.SetCategory(["r0"], TestWorkspace.Takeaway);
        Sync(a); Sync(b); Sync(a);
        Assert.Equal(a.Row(0).CategoryId, b.Row(0).CategoryId);
    }

    [Fact]
    public void A_condition_added_by_a_newer_version_makes_it_another_rule()
    {
        static AppRule Read(string json) => System.Text.Json.JsonSerializer.Deserialize<AppRule>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var known = Read("""{"id":"a","conditions":[{"field":"text","op":"is","values":["X"]}]}""");
        var inCondition = Read("""{"id":"a","conditions":[{"field":"text","op":"is","values":["X"],"new":{"a":[1]}}]}""");
        var inRule = Read("""{"id":"a","conditions":[{"field":"text","op":"is","values":["X"]}],"new":1}""");
        Assert.True(inCondition.SameAs(Read("""{"id":"a","conditions":[{"field":"text","op":"is","values":["X"],"new":{"a":[1]}}]}""")));
        Assert.False(inCondition.SameAs(Read("""{"id":"a","conditions":[{"field":"text","op":"is","values":["X"],"new":{"a":[2]}}]}""")));
        Assert.False(known.SameAs(inCondition));
        Assert.False(inCondition.SameAs(known));
        Assert.False(inRule.SameAs(known));

        // Saving the rule as it was before the condition arrived doesn't take the condition away.
        var store = new StateStore(":memory:");
        store.Apply([new Change("rule", "a", "doc", """{"id":"a","conditions":[{"field":"text","op":"is","values":["X"]}],"new":1}""", $"{1000:D15}-00000-newer")]);
        using var w = new Workspace(store);
        w.SaveRules([known with { Name = "Renamed" }]);
        Assert.True(w.Rules.Single(r => r.Id == "a").NeedsNewerApp);
    }

    [Theory]
    [InlineData("", "\"new\":1")]
    [InlineData("\"new\":1", "\"new\":2")]
    [InlineData("", "\"amountMin\":{\"a\":1}")]
    public void Undo_does_not_take_away_what_a_newer_version_added_to_a_rule(string before, string after)
    {
        static string With(string doc, string added) => added == "" ? doc : $"{doc[..^1]},{added}}}";
        var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        w.SaveRules([TestWorkspace.Rule("SHOP", TestWorkspace.Takeaway, 0) with { Id = "a" }]);
        var entry = new Entry("rule", "a", "doc");
        void Arrives(string doc, int seconds) =>
            store.Apply([new Change("rule", "a", "doc", doc, $"{DateTimeOffset.UtcNow.AddSeconds(seconds).ToUnixTimeMilliseconds():D15}-00000-newer")]);
        Arrives(With(store.Get(entry)!, before), 5);
        using var merged = new Workspace(store);
        var undo = merged.MergeInto(TestWorkspace.Takeaway, TestWorkspace.Restaurant);
        var known = store.Get(entry)!;
        var newer = With(before == "" ? known : known.Replace(before, after), before == "" ? after : "");
        Arrives(newer, 10);
        using var again = new Workspace(store);
        again.Undo(undo);
        Assert.Equal(newer, store.Get(entry));
        Assert.NotNull(again.Tree.Leaf(TestWorkspace.Takeaway));
    }

    [Fact]
    public void A_backup_put_back_catches_up_with_what_this_PC_had_sent()
    {
        var (path, backup) = (Path.Combine(_folder, "data.db"), Path.Combine(_folder, "backup.db"));
        using (var w = new Workspace(new StateStore(path)))
        {
            TestWorkspace.Add(w, Tx(-10m, "SHOP"));
            w.Sync.Connect(Path.Combine(_folder, "shared"));
            Sync(w);
        }
        File.Copy(path, backup);
        var store = new StateStore(path);
        using (var w = new Workspace(store))
        {
            w.SetCategory(["r0"], TestWorkspace.Takeaway);
            Sync(w);
            // Nothing of its own is read back while it remembers sending it.
            Assert.Equal(2, store.AppliedFiles().Count);
        }
        using var restored = new Workspace(new StateStore(backup));
        Assert.Null(restored.Row(0).CategoryId);
        Sync(restored);
        Assert.Equal(TestWorkspace.Takeaway, restored.Row(0).CategoryId);
    }

    [Theory]
    [InlineData("""{"id":"ID","name":"New","categoryId":"CAT","conditions":[{"field":"text","op":"containsAny","values":["SHOP"]}],"accounts":["A"]}""")]
    [InlineData("""{"id":"ID","name":"New","categoryId":"CAT","conditions":[{"field":"text","op":"containsAny","values":["SHOP"],"caseSensitive":true}]}""")]
    [InlineData("""{"id":"ID","name":"New","categoryId":"CAT","conditions":[{"field":"text","op":"endsWith","values":["SHOP"]}]}""")]
    [InlineData("""{"id":"ID","name":"New","categoryId":"CAT","conditions":[{"field":"weekday","op":"is","values":["SHOP"]}]}""")]
    [InlineData("""{"id":"ID","name":"New","categoryId":"CAT","conditions":[{"field":"text","op":"containsAny","values":["SHOP"]}],"direction":"between"}""")]
    public void A_rule_this_version_does_not_fully_know_sorts_nothing_and_stays_whole(string json)
    {
        var doc = json.Replace("ID", "rule1").Replace("CAT", TestWorkspace.Takeaway);
        var store = new StateStore(":memory:");
        store.Apply([new Change("rule", "rule1", "doc", doc, $"{1000:D15}-00000-newer")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(-10m, "SHOP"));

        var rule = w.Rules.Single(r => r.Id == "rule1");
        Assert.True(rule.NeedsNewerApp);
        Assert.NotEqual(TestWorkspace.Takeaway, w.Row(0).CategoryId);
        // The list still shows it.
        Assert.NotEmpty(RuleText.Sentence(rule, w.Tree, m => $"{m}"));

        // Deleting the category it files under writes the rule again, with everything in it.
        w.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: true);
        var kept = System.Text.Json.Nodes.JsonNode.Parse(store.Get(new Entry("rule", "rule1", "doc"))!)!.AsObject();
        var before = System.Text.Json.Nodes.JsonNode.Parse(doc.Replace(TestWorkspace.Takeaway, TestWorkspace.Restaurant))!.AsObject();
        foreach (var (name, value) in before)
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(value, kept[name]), $"{name}: {kept[name]}");

        var folder = Directory.CreateDirectory(Path.Combine(_folder, "export")).FullName;
        RuleJson.Export(w, folder);
        Assert.DoesNotContain("\"New\"", File.ReadAllText(Path.Combine(folder, "rules.json")));
    }

    [Fact]
    public void Data_is_still_there_after_a_restart()
    {
        var path = Path.Combine(_folder, "data.db");
        using (var w = new Workspace(new StateStore(path)))
        {
            TestWorkspace.Add(w, Tx(-10.05m, "SHOP"));
            w.SetCategory(["r0"], TestWorkspace.Supermarket);
        }
        using var again = new Workspace(new StateStore(path));
        Assert.Equal((TestWorkspace.Supermarket, -10.05m), (again.Row(0).CategoryId, again.Row(0).Tx.Amount));
    }
}

public class TrialAndJsonTests
{
    [Fact]
    public void The_first_month_exported_is_the_free_one_for_good()
    {
        var october = new YearMonth(2026, 10);
        var november = new YearMonth(2026, 11);
        Assert.Null(TrialAllowance.FreeMonth([]));
        var free = TrialAllowance.FreeMonth([(november, "2"), (october, "1")]);
        Assert.Equal(october, free);
        Assert.True(TrialAllowance.MayExport(november, null, false));
        Assert.True(TrialAllowance.MayExport(october, free, false));
        Assert.False(TrialAllowance.MayExport(november, free, false));
        Assert.True(TrialAllowance.MayExport(november, free, true));

        // Days of the free month are fine, and nothing that goes beyond it, also before there is a free month.
        var days = new Period(new(2026, 10, 5), new(2026, 10, 20));
        Assert.True(TrialAllowance.MayExport(Period.Of(october), free, false));
        Assert.True(TrialAllowance.MayExport(days, free, false));
        Assert.True(TrialAllowance.MayExport(days, null, false));
        Assert.False(TrialAllowance.MayExport(Period.Of(november), free, false));
        Assert.False(TrialAllowance.MayExport(new Period(new(2026, 10, 5), new(2026, 11, 1)), free, false));
        Assert.False(TrialAllowance.MayExport(Period.OfYear(2026), null, false));
        Assert.True(TrialAllowance.MayExport(Period.OfYear(2026), free, true));

        using var w = TestWorkspace.With();
        w.RecordFirstExport(october);
        w.RecordFirstExport(november);
        Assert.Equal(october, TrialAllowance.FreeMonth(w.FirstExports));
    }

    [Fact]
    public void The_console_apps_files_come_in_and_go_out_again_meaning_the_same()
    {
        var folder = Directory.CreateTempSubdirectory("ft-json").FullName;
        try
        {
            Transaction[] rows = [Tx(-10m, "LIDL"), Tx(-1m, "Canteen"), Tx(-5m, "Krediitkaardi leping 1/põhiosa/"), Tx(-9m, "Telia")];
            using var w = TestWorkspace.With(rows);
            var result = RuleJson.Import(w, [ExampleConfig("rules"), ExampleConfig("tags"), ExampleConfig("categories")]);
            Assert.Empty(result.Problems);
            Assert.Equal(ExampleRules().Count, result.CategoryRules);
            RuleJson.Export(w, folder);

            var categorizer = Categorizer.FromFile(Path.Combine(folder, "rules.json"));
            var tags = Tagger.ReadConfig(Path.Combine(folder, "tags.json"));
            categorizer.Apply(rows);
            new Tagger(tags.Rules, tags.DefaultTag).Apply(rows);
            for (var i = 0; i < rows.Length; i++)
            {
                var leaf = w.Tree.Leaf(w.Row(i).CategoryId);
                Assert.Equal(rows[i].Subcategory, leaf?.Name ?? "Uncategorized");
                Assert.Equal(rows[i].Tag, w.Row(i).Tag ?? "Untagged");
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_month_exports_to_a_workbook()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"), Tx(-500m, "Transfer to own account"));
        Excel.MonthExport.Write(path, w.Rows, w.Tree, Period.Of(new(2026, 1)));
        using var book = new ClosedXML.Excel.XLWorkbook(path);
        Assert.Equal("Spending > Groceries > Supermarket", book.Worksheet("Transactions").Cell(2, 9).GetString());
        Assert.Equal("unmatched", book.Worksheet("Transfers").Cell(2, 14).GetString());
        File.Delete(path);
    }

    [Fact]
    public void Any_period_exports_to_one_workbook_with_a_column_for_each_month()
    {
        static Transaction On(int month, int day, decimal amount) => new() { Date = new(2026, month, day), Amount = amount, Bank = "SEB", Account = "Everyday", Description = "LIDL", Currency = "EUR" };
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        using var w = TestWorkspace.With(On(1, 31, -1m), On(2, 10, -2m), On(2, 11, -4m), On(4, 5, -8m), On(4, 6, -16m));
        (List<double> Amounts, List<string> Months) Export(Period period)
        {
            Excel.MonthExport.Write(path, w.Rows, w.Tree, period);
            using var book = new ClosedXML.Excel.XLWorkbook(path);
            var header = book.Worksheet("Summary").Row(10);
            return (book.Worksheet("Transactions").RowsUsed().Skip(1).Select(r => r.Cell(7).GetDouble()).ToList(), header.CellsUsed().Select(c => c.GetString()).Skip(2).TakeWhile(t => t != "Total").ToList());
        }
        var (amounts, months) = Export(Period.OfYear(2026));
        Assert.Equal([-1, -2, -4, -8, -16], amounts);
        Assert.Equal(["2026-01", "2026-02", "2026-04"], months);
        // Both days count.
        (amounts, months) = Export(new Period(new(2026, 2, 11), new(2026, 4, 5)));
        Assert.Equal([-4, -8], amounts);
        Assert.Equal(["2026-02", "2026-04"], months);
        File.Delete(path);
    }

    [Fact]
    public void A_period_is_named_as_short_as_it_can_be()
    {
        static string Label(string first, string last) => new Period(DateOnly.Parse(first, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(last, System.Globalization.CultureInfo.InvariantCulture)).Label;
        Assert.Equal("February 2026", Label("2026-02-01", "2026-02-28"));
        Assert.Equal("2026", Label("2026-01-01", "2026-12-31"));
        Assert.Equal("December 2025 to February 2026", Label("2025-12-01", "2026-02-28"));
        Assert.Equal("1 Feb 2026 to 27 Feb 2026", Label("2026-02-01", "2026-02-27"));
        Assert.Equal("5 Feb 2026", Label("2026-02-05", "2026-02-05"));
        Assert.Equal("Offworld Budget 2026.xlsx", Excel.MonthExport.FileName(Period.OfYear(2026)));
    }
}

public class OfferedCategoryTests
{
    private static readonly string Gifts = CategoryTree.SeedId("Spending", "Gifts", "Gifts");

    private static Transaction To(string name, decimal amount = -20m) => new()
    {
        Date = new DateOnly(2026, 1, 15), Bank = "SEB", Account = "SEB ...1", Description = "Mobile payment", Counterparty = name, CounterpartyIban = "EE000000000000000009", Amount = amount,
    };

    private static string[] Offered(Workspace w, int row) =>
        [.. OfferedCategories.For(w.Row(row), new HistorySuggester(w.Tree, w.Rows), w.Tree, w.Sharing).Select(o => o.Id)];

    [Fact]
    public void Nothing_is_offered_where_nothing_speaks_for_it()
    {
        using var w = TestWorkspace.With(Tx(-1m, "BOOKNOOK"), Tx(-2m, "NEVER SEEN"), To("SAM WILLOW"), To("KIM ASPEN"));
        w.SetCategory(["r0"], TestWorkspace.Supermarket);
        w.SetCategory(["r2"], Gifts);
        Assert.Empty(Offered(w, 1));
        // What was paid to one other person says nothing about this one.
        Assert.Empty(Offered(w, 3));
    }

    [Fact]
    public void Rows_with_a_word_in_common_are_offered_the_most_frequent_first()
    {
        using var w = TestWorkspace.With(Tx(-1m, "QUIBBLE CORNER"), Tx(-2m, "QUIBBLE PLACE"), Tx(-3m, "QUIBBLE YARD"), Tx(-4m, "QUIBBLE HOUSE"));
        w.SetCategory(["r0", "r1"], TestWorkspace.Takeaway);
        w.SetCategory(["r2"], Gifts);
        Assert.Equal([TestWorkspace.Takeaway, Gifts], Offered(w, 3));
        // It is only offered.
        Assert.Null(w.Row(3).CategoryId);
    }

    [Fact]
    public void A_suggestion_for_a_person_counts_for_others_once_it_is_confirmed()
    {
        using var w = TestWorkspace.With(To("SAM WILLOW"), To("KIM ASPEN"), To("ROBIN MOSS"));
        w.SetSuggestions([("r0", new Suggestion(Gifts, Confidence.Medium, "x", [])), ("r1", new Suggestion(Gifts, Confidence.Medium, "x", []))]);
        Assert.Empty(Offered(w, 2));
        w.MarkReviewed(["r0", "r1"]);
        Assert.Equal([Gifts], Offered(w, 2));
    }

    [Fact]
    public void A_person_is_offered_what_payments_to_several_others_were_for()
    {
        using var w = TestWorkspace.With(To("SAM WILLOW"), To("KIM ASPEN"), To("ROBIN MOSS"), To("ALEX BIRCH"), To("JO LINDEN"), To("NOA HAZEL"), To("SAM WILLOW", 20m), To("IDA ROWAN", 5m), To("To Sam Willow"));
        w.SetCategory(["r0", "r1", "r2"], Gifts);
        w.SetCategory(["r3", "r4"], TestWorkspace.Restaurant);
        Assert.Equal([Gifts, TestWorkspace.Restaurant], Offered(w, 5));
        // The same person as a bank writes it the other way is no second one.
        w.SetCategory(["r1", "r2"], TestWorkspace.Restaurant);
        w.SetCategory(["r8"], Gifts);
        Assert.Equal([TestWorkspace.Restaurant], Offered(w, 5));
        // Money that comes in is something else.
        Assert.Empty(Offered(w, 7));
        // A shop isn't a person.
        Assert.Empty(new HistorySuggester(w.Tree, w.Rows).ForPeople(Tx(-5m, "CORNER SHOP")));
    }
}
