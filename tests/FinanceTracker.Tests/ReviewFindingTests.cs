using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Cases that once went wrong without any sign of it.</summary>
public sealed class ReviewFindingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-findings").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private JsonImport ImportJson(Workspace w, string text) => RuleJson.Import(w, [Write("config.json", text)]);

    [Fact]
    public void Nothing_is_exported_while_two_categories_share_a_name()
    {
        using var w = TestWorkspace.With();
        var (_, first) = w.AddNode(CategoryTree.Spending, "Pets");
        var (_, second) = w.AddNode(CategoryTree.Spending, "Animals");
        Assert.Null(w.Tree.NameCollision);

        // As when two PCs each add one before they sync.
        w.RenameNode(second, "pets");
        w.MoveNode(second, CategoryTree.Investments, 0);
        Assert.Equal("Spending › Pets and Investments › pets", w.Tree.NameCollision);
        Assert.Throws<InvalidOperationException>(() => w.Tree.ToConfig());

        w.MergeInto(second, first);
        Assert.Null(w.Tree.NameCollision);
    }

    [Fact]
    public void Rows_moved_to_Uncategorized_stay_there_although_a_rule_matches()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"), Tx(-10m, "PIZZA"));
        w.SetCategory(["r0"], TestWorkspace.Takeaway);
        w.DeleteNode(TestWorkspace.Takeaway, targetLeafId: null, keepRules: false);

        Assert.All(w.Rows, r => Assert.Null(r.CategoryId));
        Assert.All(w.Rows, r => Assert.True(r.NeedsReview));
        Assert.All(w.Rows, r => Assert.False(r.LostCategory));
    }

    [Fact]
    public void A_choice_whose_category_is_gone_is_flagged_not_replaced_by_a_rule()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"));
        w.SetCategory(["r0"], "deleted-elsewhere");
        Assert.Null(w.Row(0).CategoryId);
        Assert.True(w.Row(0) is { LostCategory: true, NeedsReview: true });
    }

    private static CsvFormatParser Format() => new(new CsvFormat
    {
        Bank = "B", Account = "A", Header = "d;t;a;c;b", DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2, CurrencyColumn = 3, BalanceColumn = 4,
    });

    [Fact]
    public void Each_currency_has_its_own_running_balance()
    {
        var path = Write("two.csv", "d;t;a;c;b\n01.11.2026;X;-10;EUR;90\n01.11.2026;Y;-5;USD;45\n02.11.2026;X;-10;EUR;80\n02.11.2026;Y;-5;USD;40\n");
        Assert.Empty(Format().Read(path).BalanceChecks);
    }

    [Fact]
    public void Several_gaps_are_added_up()
    {
        var path = Write("gaps.csv", "d;t;a;c;b\n01.11.2026;X;-10;EUR;90\n02.11.2026;X;-20;EUR;65\n03.11.2026;X;-30;EUR;25\n");
        Assert.Equal(-15m, Assert.Single(Format().Read(path).BalanceChecks).Difference);
    }

    [Fact]
    public void A_statement_cut_off_before_an_account_fails_that_accounts_check()
    {
        var whole = File.ReadAllText(RevolutSample);
        var path = Write("cut.csv", whole[..whole.LastIndexOf("Holiday (EUR)", StringComparison.Ordinal)]);
        Assert.Contains(new RevolutCsvParser().Read(path).FailedChecks, c => c.Account == "Revolut Holiday (EUR)");
    }

    [Fact]
    public void Equal_payments_to_different_people_are_different_rows()
    {
        var a = Tx(-20m, "Mobile payment", "FRIEND EXAMPLE");
        var b = Tx(-20m, "Mobile payment", "OTHER EXAMPLE");
        Assert.NotEqual(TransactionId.ForFile([a])[0], TransactionId.ForFile([b])[0]);
        Assert.Equal(TransactionId.ForFile([a])[0], TransactionId.ForFile([b, a])[1]);
    }

    [Fact]
    public void An_empty_rule_list_clears_the_rules_and_an_unusable_one_does_not()
    {
        using var w = TestWorkspace.With();
        ImportJson(w, """{ "rules": [ { "name": "X", "any": ["X"], "category": "Nope", "subcategory": "Nope" } ] }""");
        Assert.NotEmpty(w.Rules);
        ImportJson(w, """{ "rules": [] }""");
        Assert.Empty(w.Rules);
    }

    [Fact]
    public void The_files_default_tag_replaces_what_categories_usually_are()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"), Tx(-10m, "SOMEONE"));
        Assert.Equal(Tags.Shared, w.Row(0).Tag);

        var undo = ImportJson(w, """{ "defaultTag": "Private", "rules": [] }""").Undo!;
        Assert.All(w.Rows, r => Assert.Equal(Tags.Private, r.Tag));
        w.Undo(undo);
        Assert.Equal(Tags.Shared, w.Row(0).Tag);

        ImportJson(w, """{ "defaultTag": "Untagged", "rules": [] }""");
        Assert.All(w.Rows, r => Assert.Null(r.Tag));
    }

    [Fact]
    public void It_depends_survives_the_JSON_files()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"), Tx(-10m, "PIZZA"));
        w.SetDefaultTag(TestWorkspace.Supermarket, Tags.Depends);
        RuleJson.Export(w, _folder);

        var rows = new[] { Tx(-10m, "LIDL"), Tx(-10m, "PIZZA") };
        Categorizer.FromFile(Path.Combine(_folder, "rules.json")).Apply(rows);
        var tags = Tagger.ReadConfig(Path.Combine(_folder, "tags.json"));
        new Tagger(tags.Rules, tags.DefaultTag).Apply(rows);
        Assert.Equal([Tagger.Untagged, Tags.Shared], rows.Select(r => r.Tag));

        RuleJson.Import(w, [Path.Combine(_folder, "tags.json")]);
        Assert.Equal((null, Tags.Shared), (w.Row(0).Tag, w.Row(1).Tag));
    }
}
