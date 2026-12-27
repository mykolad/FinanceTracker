using FinanceTracker.Categorization;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class TaggerTests
{
    private static Tagger ExampleTagger()
    {
        var config = Tagger.ReadConfig(ExampleConfig("tags"));
        return new Tagger(config.Rules, config.DefaultTag);
    }

    [Fact]
    public void Template_parses_despite_its_comments()
    {
        var config = Tagger.ReadConfig(ExampleConfig("tags"));

        Assert.NotEmpty(config.Rules);
        Assert.Equal(Tagger.Untagged, config.DefaultTag);
    }

    [Fact]
    public void Subcategory_rule_beats_its_category_rule()
    {
        var canteen = Tx(-7m, category: "Eating out");
        canteen.Subcategory = "Everyday meal";
        var restaurant = Tx(-30m, category: "Eating out");
        restaurant.Subcategory = "Restaurant";

        new Tagger(
        [
            new TagRule { WhenCategory = "Eating out", WhenSubcategory = "Everyday meal", Tag = "Private" },
            new TagRule { WhenCategory = "Eating out", Tag = "Shared" },
        ], Tagger.Untagged).Apply([canteen, restaurant]);

        Assert.Equal("Private", canteen.Tag);
        Assert.Equal("Shared", restaurant.Tag);
    }

    [Fact]
    public void Tagging_before_categorising_leaves_everything_untagged()
    {
        // whenCategory rules match on the category just assigned, so the order of
        // the two passes is load-bearing.
        var rules = ExampleRules();
        var tx = Tx(-20m, "Lidl");

        ExampleTagger().Apply([tx]);
        Assert.Equal(Tagger.Untagged, tx.Tag);

        new Categorizer(rules).Apply([tx]);
        ExampleTagger().Apply([tx]);
        Assert.Equal("Groceries", tx.Category);
        Assert.Equal("Shared", tx.Tag);
    }

    [Fact]
    public void Transfers_are_private()
    {
        var tx = Tx(-100m, category: Categorizer.TransferCategory);

        ExampleTagger().Apply([tx]);

        Assert.Equal("Private", tx.Tag);
    }
}
