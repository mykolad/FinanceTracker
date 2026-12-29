using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace AiSpeedTest;

/// <summary>What the model is asked: the app's own prompt, about invented payments of a household that doesn't exist.</summary>
internal sealed class Questions
{
    private static readonly (string Text, decimal Amount, string Category)[] Filed =
    [
        ("EXAMPLE EMPLOYER SALARY", 2100m, "Income/Income/Salary"), ("KODULAEN MAKSE", -640m, "Spending/Home loan & rent/Home loan"),
        ("EESTI ENERGIA", -71.20m, "Spending/Utilities/Electricity"), ("LINNA VESI", -23.10m, "Spending/Utilities/Water"),
        ("TELIA INTERNET", -34.90m, "Spending/Utilities/Internet & TV"), ("BAUHAUS", -45.50m, "Spending/Home/Furniture & DIY"),
        ("NESTE SAKU", -62.40m, "Spending/Transport/Fuel"), ("BOLT RIDE", -8.30m, "Spending/Transport/Taxi"),
        ("PARKLA KESKUS", -3.20m, "Spending/Transport/Parking"), ("RIMI HYPERMARKET", -54.75m, "Spending/Groceries/Supermarket"),
        ("R-KIOSK", -4.60m, "Spending/Groceries/Convenience"), ("BISTRO NURK", -38.00m, "Spending/Eating out/Restaurant"),
        ("WOLT", -21.90m, "Spending/Eating out/Takeaway"), ("ILUSALONG LILL", -40.00m, "Spending/Health & Beauty/Beauty"),
        ("LASTEAED PÄIKE", -85.00m, "Spending/Kids/Education"), ("MÄNGUASJAD POOD", -19.99m, "Spending/Kids/Toys & clothes"),
        ("NETFLIX.COM", -12.99m, "Spending/Subscriptions/Streaming"), ("ELISA MOBIIL", -15.00m, "Spending/Subscriptions/Mobile & Internet"),
        ("H&M", -47.80m, "Spending/Shopping/Clothing"), ("EURONICS", -129.00m, "Spending/Shopping/Electronics"),
        ("TALLINK LAEV", -96.00m, "Spending/Travel/Flights & ferries"), ("APOLLO KINO", -17.50m, "Spending/Leisure/Concerts & cinema"),
        ("LILLED JA KINGID", -25.00m, "Spending/Gifts/Gifts"), ("KUUTASU", -2.00m, "Spending/Financial/Bank fees"),
    ];

    private static readonly (string Text, decimal Amount, string Category)[] Open =
    [
        ("KESKLINNA APTEEK", -14.35m, "Spending/Health & Beauty/Pharmacy"), ("CIRCLE K LAAGRI", -58.10m, "Spending/Transport/Fuel"),
        ("RESTORAN VANA TORN", -46.00m, "Spending/Eating out/Restaurant"), ("SPORDIKLUBI KUUKAART", -39.00m, "Spending/Health & Beauty/Sport"),
        ("HAMBARAVI KLIINIK", -75.00m, "Spending/Health & Beauty/Doctor"), ("SELVER ABC", -31.45m, "Spending/Groceries/Supermarket"),
        ("PRÜGIVEDU JÄÄTMED", -11.20m, "Spending/Utilities/Waste"), ("HOTELL MERI", -118.00m, "Spending/Travel/Hotels"),
    ];

    private readonly CategoryTree _tree;

    public string System { get; }

    /// <summary>Asked before anything is measured, as the first answer also has to get the graphics card ready.</summary>
    public string WarmUp { get; }

    /// <summary>With the examples from the user's own filing, as the app asks.</summary>
    public IReadOnlyList<(string Name, string Prompt, Transaction Tx, string Category)> All { get; }

    public Questions()
    {
        using var workspace = new Workspace(new StateStore(":memory:"));
        _tree = workspace.Tree;
        var history = new HistorySuggester(_tree, Filed.Select((f, i) => new LedgerRow
        {
            Tx = Payment($"filed{i}", f.Text, f.Amount),
            CategoryId = Id(f.Category),
            SectionId = _tree.SectionOf(Id(f.Category)),
            Source = RowSource.You,
            IsUserCategory = true,
            IsReviewed = true,
        }).ToList());
        System = ModelPrompt.System(_tree);
        WarmUp = ModelPrompt.User(Payment("first", "MAXIMA X", -22.15m), _tree, []);
        All = Open.Select((o, i) =>
        {
            var tx = Payment($"open{i}", o.Text, o.Amount);
            return (o.Text, ModelPrompt.User(tx, _tree, history.Examples(tx, 24)), tx, Id(o.Category));
        }).ToList();
    }

    public string? Category(string answer, Transaction tx) => ModelPrompt.Parse(answer, tx, _tree)?.CategoryId;

    public string Name(string? id) => id is null ? "no category" : _tree.ShortPath(id);

    private string Id(string path)
    {
        var id = CategoryTree.SeedId(path.Split('/'));
        return _tree.Leaf(id) is null ? throw new InvalidOperationException($"No category {path}") : id;
    }

    private static Transaction Payment(string id, string text, decimal amount) =>
        new() { Id = id, Date = new DateOnly(2026, 11, 10), Bank = "Example", Account = "Example", Description = text, Amount = amount };
}
