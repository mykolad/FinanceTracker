using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Apple;

/// <summary>
/// The invented months that the design was drawn with, from June to December 2026: for the pictures, and to compare the app's figures with the
/// design's. They are imported and filed as a user would do it, so the figures are worked out and not copied.
/// </summary>
public static class SampleData
{
    private const string Bank = "Example Bank", Header = "Date;Account;Name;Details;Amount", Parcels = "PARCEL SHOP";
    private static readonly string[] Accounts = ["Everyday", "Travel", "Savings"];

    // The design's categories without the words that the app's own tree has for them.
    private static readonly Dictionary<string, string> Same = new()
    {
        ["Health & Beauty › Hairdresser"] = "Health & Beauty › Beauty", ["Gifts › Donations"] = "Gifts › Charity", ["Shopping › Clothes"] = "Shopping › Clothing",
        ["Home loan & rent › Insurance"] = "Home › Home insurance", ["Home › Repairs"] = "Home › Maintenance", ["Utilities › Internet"] = "Utilities › Internet & TV",
        ["Travel › Insurance"] = "Travel › Travel insurance", ["Travel › Tickets"] = "Travel › Flights & ferries", ["Subscriptions › Phone"] = "Subscriptions › Mobile & Internet",
        ["Subscriptions › Apps"] = "Subscriptions › Software", ["Leisure › Books"] = "Leisure › Books & games", ["Leisure › Going out"] = "Leisure › Events & tickets",
    };

    private sealed record Payment(string Id, DateOnly Date, string Merchant, decimal Amount, string Category, string Tag, bool IsByPartner, string Event, string Second, string Source, int Strength, string Account);

    /// <summary>Into empty data.</summary>
    /// <param name="folder">For the statements while they are imported.</param>
    public static void Fill(Workspace data, string folder)
    {
        using var file = typeof(SampleData).Assembly.GetManifestResourceStream("sample.json")!;
        var json = JsonNode.Parse(file)!;
        string Text(JsonNode node, string name) => (string?)node[name] ?? "";
        var payments = json["payments"]!.AsArray().Select(n => n!).Select(n => new Payment(Text(n, "id"), DateOnly.ParseExact(Text(n, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            Text(n, "merchant"), decimal.Parse(Text(n, "amount"), CultureInfo.InvariantCulture), Same.GetValueOrDefault(Text(n, "category"), Text(n, "category")), Text(n, "tag"),
            Text(n, "by") != "", Text(n, "event"), Text(n, "second"), Text(n, "source"), (int?)n["strength"] ?? 0, Text(n, "account").Replace(" card", ""))).ToList();
        var ruled = json["ruled"]!.AsArray().Select(r => (string)r!).ToHashSet();

        AddCategories(data, payments);
        data.SaveFormat("example-bank", new CsvFormat { Bank = Bank, Account = Bank, Header = Header, DateColumn = 0, AccountColumn = 1, CounterpartyColumn = 2, DescriptionColumn = 3, AmountColumn = 4, DateFormat = "yyyy-MM-dd", DecimalSeparator = '.' });
        data.StartSharing("Maya", new Ratio(3, 5), new OweStart(new DateOnly(2026, 6, 1), -67.92m));
        data.SetPayee("MAYA EXAMPLE");
        data.SetPayeeSure(true);
        AddRules(data, payments.Where(p => ruled.Contains(p.Merchant)));

        var december = new DateOnly(2026, 12, 1);
        var own = payments.Where(p => !p.IsByPartner).ToList();
        Import(data, folder, own.Where(p => p.Date < december), [.. Enumerable.Range(6, 6)]);
        // A rule for that one amount, as the app would learn from a choice, and the design has the next parcel without a category.
        data.SaveRules(own.Where(p => p.Date < december && p.Merchant == Parcels).Select(p => new AppRule { Id = AppRule.NewId(), Name = $"{Parcels} {-p.Amount}", Order = data.TopOrder(RuleKind.Category), CategoryId = Leaf(data, p.Category),
            AmountMin = -p.Amount, AmountMax = -p.Amount, Conditions = [new RuleCondition { Field = RuleFields.Description, Op = RuleOps.Is, Values = [Parcels] }] }).ToList());
        foreach (var month in own.Where(p => p.Date < december && p.Category != "" && p.Merchant != Parcels && !ruled.Contains(p.Merchant)).GroupBy(p => p.Category))
            data.SetCategory(month.Select(p => RowOf(data, p).Id), Leaf(data, month.Key));
        foreach (var name in own.Where(p => p.Event != "").GroupBy(p => p.Event))
            data.SetEvent(name.Select(p => RowOf(data, p).Id), data.AddEvent(name.Key).Id);
        // One to come has no payments yet. What the partner paid can't be in an event, so the design's sums of two are higher.
        data.AddEvent("Christmas 2026");
        foreach (var paid in payments.Where(p => p.IsByPartner))
            data.SavePartnerPayment(new PartnerPayment(paid.Id, paid.Date, paid.Merchant, -paid.Amount, Sharing.FirstKind, Leaf(data, paid.Category)));
        data.AcceptReview(data.Rows.Select(r => r.Id));

        Import(data, folder, own.Where(p => p.Date >= december), [12]);
        var guesses = json["guesses"]!;
        data.SetSuggestions(own.Where(p => p.Source == "Suggested").Select(p => (RowOf(data, p).Id, new Suggestion(Leaf(data, p.Category), (Confidence)p.Strength, "Similar payments are filed here.",
            [.. guesses[p.Id]!.AsArray().Select(g => (string)g![0]!).Select(c => Same.GetValueOrDefault(c, c)).Where(c => c != p.Category && Find(data, c) is not null).Select(c => Leaf(data, c))]))).ToList());
        foreach (var chosen in own.Where(p => p.Source == "You" || (p is { Source: "Learned", Category: not "" } && p.Date >= december && (RowOf(data, p).CategoryId is null || p.Second == "Refund"))))
            data.SetCategory([RowOf(data, chosen).Id], Leaf(data, chosen.Category));
        foreach (var payment in own.Where(p => p.Tag is "S" or "P" && p.Category != ""))
            if (RowOf(data, payment) is var row && row.Tag != (payment.Tag == "S" ? Tags.Shared : Tags.Private))
                data.SetTag([row.Id], payment.Tag == "S" ? Tags.Shared : Tags.Private);
        foreach (var name in new[] { "LAKESIDE GYM", "TUNEBOX" })
            data.MarkRepeating(data.Rows.First(r => r.Tx.Description == name), RepeatInterval.Monthly);
        data.InvestingGoal = InvestingGoal.OfIncome(10);
        data.ForgetChanges();
    }

    private static LedgerRow RowOf(Workspace data, Payment p) => data.Rows.First(r => r.Tx.Date == p.Date && r.Tx.Amount == p.Amount && r.Tx.Description == p.Merchant);

    private static CategoryNode? Find(Workspace data, string path) => data.Tree.Leaves.FirstOrDefault(l => data.Tree.PathInSection(l.Id) == path);
    private static string Leaf(Workspace data, string path) => (Find(data, path is "Income › Salary" ? "Salary" : path is "Investments › Funds" ? "Funds" : path) ?? throw new InvalidOperationException($"No category {path}")).Id;

    private static void AddCategories(Workspace data, List<Payment> payments)
    {
        data.AddNode(data.Tree.Find(CategoryTree.Securities)!.ParentId!, "Funds");
        foreach (var path in payments.Select(p => p.Category).Where(c => c != "" && c is not ("Income › Salary" or "Investments › Funds")).Distinct())
        {
            var (group, leaf) = (path.Split(" › ")[0], path.Split(" › ")[1]);
            var parent = data.Tree.Children(CategoryTree.Spending).First(c => c.Name == group);
            if (!data.Tree.Children(parent.Id).Any(c => c.Name == leaf))
                data.AddNode(parent.Id, leaf);
        }
        foreach (var (category, tag) in payments.Where(p => p.Tag is "S" or "P" && p.Category != "").GroupBy(p => p.Category.Split(" › ")[0]).Select(g => (g.Key, g.CountBy(p => p.Tag).MaxBy(t => t.Value).Key)))
            data.SetUsualTag(data.Tree.Children(CategoryTree.Spending).First(c => c.Name == category).Id, tag == "S" ? Tags.Shared : Tags.Private, alsoExisting: true);
    }

    private static void AddRules(Workspace data, IEnumerable<Payment> payments)
    {
        var top = data.TopOrder(RuleKind.Category);
        AppRule Rule(string name, string category, params string[] words) =>
            new() { Id = AppRule.NewId(), Name = name, Order = top--, CategoryId = category, Conditions = [new RuleCondition { Field = RuleFields.Description, Op = RuleOps.Is, Values = [.. words] }] };
        data.SaveRules([Rule("Own accounts", CategoryTree.OwnAccounts, [.. Accounts.SelectMany(a => new[] { $"To {a}", $"From {a}" })]),
            .. payments.GroupBy(p => p.Merchant).Select(g => Rule(g.Key, Leaf(data, g.Last().Category), g.Key))]);
    }

    private static void Import(Workspace data, string folder, IEnumerable<Payment> payments, IReadOnlyList<int> months)
    {
        List<(DateOnly Date, string Account, string Name, string Details, decimal Amount)> rows = [.. payments.Select(p => (p.Date, p.Account, p.Second, p.Merchant, p.Amount))];
        foreach (var month in months)
            foreach (var (day, to, amount) in new[] { (10, Accounts[1], 100m), (2, Accounts[2], 200m) })
                rows.AddRange([(new DateOnly(2026, month, day), Accounts[0], "", $"To {to}", -amount), (new DateOnly(2026, month, day), to, "", $"From {Accounts[0]}", amount)]);
        var text = new StringBuilder(Header).Append('\n');
        foreach (var row in rows.OrderBy(r => r.Date))
            text.Append(CultureInfo.InvariantCulture, $"{row.Date:yyyy-MM-dd};{row.Account};{row.Name};{row.Details};{row.Amount:0.00}\n");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"example-bank-{months[0]:00}.csv");
        File.WriteAllText(path, text.ToString());
        var file = new StatementImporter(data).Import(path);
        if (file.NewRowIds.Count != rows.Count)
            throw new InvalidOperationException($"{file.Status}: {file.NewRowIds.Count} of {rows.Count} sample payments were imported.");
    }
}
