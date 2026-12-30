using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

// Makes a data folder with fourteen months of an invented household, for the pictures in the Microsoft Store and on the website.
// Every name in it is made up. The same command always makes the same data.
//   dotnet run --project tools/demo-data -- <empty folder>
//   $env:FINANCETRACKER_DATA_FOLDER = '<that folder>'; dotnet run --project src/FinanceTracker.App
if (args is not [var folder])
{
    Console.Error.WriteLine("Say which folder to make the data in.");
    return 1;
}
var path = Path.Combine(folder, "data.db");
if (File.Exists(path))
{
    Console.Error.WriteLine($"{path} is there already.");
    return 1;
}

const string Card = "Card payment";
const string Everyday = "EE000000000000000001", Savings = "EE000000000000000002";
var random = new Random(7);
var rows = new List<Transaction>();
var whose = new List<string>();
var categories = new Dictionary<string, string>();
var first = new YearMonth(2025, 11);
var lastDay = new DateOnly(2026, 12, 18);

static DateOnly FirstDay(YearMonth month) => new(month.Year, month.Month, 1);

static string Leaf(string spending) => CategoryTree.SeedId(["Spending", .. spending.Split('/')]);

void Add(DateOnly date, string who, decimal amount, string? category = null, string text = Card, string account = Everyday, string otherSide = "")
{
    if (date > lastDay)
        return;
    if (category is not null)
        categories[who] = category;
    whose.Add(who);
    rows.Add(new Transaction
    {
        Id = $"demo-{rows.Count:0000}",
        Date = date,
        Bank = "Example Bank",
        Account = account == Everyday ? "Everyday" : "Savings",
        AccountIban = account,
        CounterpartyIban = otherSide,
        // A shop is named in the description, and anybody else as the other side.
        Counterparty = text == Card ? "" : who,
        Description = text == Card ? who : text,
        Amount = amount,
    });
}

decimal Between(int from, int to) => -random.Next(from * 100, to * 100) / 100m;

for (var month = first; FirstDay(month) <= lastDay; month = month.Add(1))
{
    DateOnly Day(int day) => FirstDay(month).AddDays(day - 1);
    DateOnly Any() => Day(random.Next(1, 29));

    Add(Day(1), "ELM STREET HOMES", -780m, Leaf("Home loan & rent/Rent"), "Rent");
    Add(Day(5), "BLUE HARBOUR DESIGN", 3180m, CategoryTree.SeedId("Income", "Income", "Salary"), "Salary");
    Add(Day(6), "YOUR NAME", -200m, text: "Monthly saving", otherSide: Savings);
    Add(Day(6), "YOUR NAME", 200m, text: "Monthly saving", account: Savings, otherSide: Everyday);
    Add(Day(7), "WORLD INDEX FUND", -300m, CategoryTree.SeedId("Investments", "Investments", "Securities"), "Monthly order");
    Add(Day(7), "MAPLE PENSION", -80m, CategoryTree.SeedId("Investments", "Investments", "Pension"), "Monthly order");
    Add(Day(8), "NORTH WIND ENERGY", FirstDay(month).Month is >= 4 and <= 9 ? Between(38, 52) : Between(68, 96), Leaf("Utilities/Electricity"), "Invoice");
    Add(Day(9), "CLEARSPRING WATERWORKS", Between(18, 26), Leaf("Utilities/Water"), "Invoice");
    Add(Day(10), "HOMELINE BROADBAND", -29.90m, Leaf("Utilities/Internet & TV"), "Invoice");
    Add(Day(11), "PEBBLE MOBILE", -14.90m, Leaf("Subscriptions/Mobile & Internet"), "Invoice");
    Add(Day(12), "STREAMBOX", month.CompareTo(new YearMonth(2026, 9)) >= 0 ? -14.99m : -12.99m, Leaf("Subscriptions/Streaming"));
    Add(Day(14), "ATTIC CLOUD STORAGE", -2.99m, Leaf("Subscriptions/Cloud"));
    Add(Day(3), "RIVERSIDE GYM", -39m, Leaf("Health & Beauty/Sport"), "Membership");
    Add(Day(4), "LITTLE STARS KINDERGARTEN", -120m, Leaf("Kids/Education"), "Invoice");
    for (var i = 0; i < 6; i++)
        Add(Any(), "GREEN BASKET MARKET", Between(22, 78), Leaf("Groceries/Supermarket"));
    for (var i = 0; i < 3; i++)
        Add(Any(), "CORNER BAKERY", Between(4, 14), Leaf("Groceries/Convenience"));
    for (var i = 0; i < 2; i++)
        Add(Any(), "OLIVE & THYME BISTRO", Between(24, 62), Leaf("Eating out/Restaurant"));
    for (var i = 0; i < 4; i++)
        Add(Any(), "LUNCH ROOM 12", Between(7, 12), Leaf("Eating out/Everyday meal"));
    for (var i = 0; i < 2; i++)
        Add(Any(), "ROADSIDE FUEL", Between(38, 64), Leaf("Transport/Fuel"));
    Add(Any(), "CITY TRAMS", -25m, Leaf("Transport/Public transport"));
    Add(Any(), "OLD TOWN PHARMACY", Between(6, 24), Leaf("Health & Beauty/Pharmacy"));
    // Maya pays most of their share back at the end of the month.
    if (month.CompareTo(new YearMonth(2026, 6)) >= 0)
        Add(Day(28), "MAYA EXAMPLE", 520 + 10 * random.Next(0, 8), text: "Our costs", otherSide: "EE000000000000000003");
    if (random.Next(3) > 0)
        Add(Any(), "THREAD & BUTTON", Between(25, 90), Leaf("Shopping/Clothing"));
    if (random.Next(3) > 0)
        Add(Any(), "OAK & NAIL HARDWARE", Between(18, 110), Leaf("Home/Furniture & DIY"));
    if (random.Next(2) > 0)
        Add(Any(), "MOONLIGHT PICTURES", Between(14, 32), Leaf("Leisure/Concerts & cinema"));
    if (random.Next(2) > 0)
        Add(Any(), "PAPER LANTERN BOOKS", Between(9, 35), Leaf("Leisure/Books & games"));
}

// Payments to people and by post, which is what the app goes by for the two rows at the end that nothing else says anything about.
Add(new(2026, 3, 6), "SAM WILLOW", -30.00m, Leaf("Gifts/Gifts"), "Birthday", otherSide: "EE000000000000000004");
Add(new(2026, 4, 11), "KIM ASPEN", -25.00m, Leaf("Gifts/Gifts"), "Birthday", otherSide: "EE000000000000000005");
Add(new(2026, 3, 21), "ROBIN MOSS", -18.50m, Leaf("Eating out/Restaurant"), "Dinner", otherSide: "EE000000000000000006");
Add(new(2026, 5, 2), "ALEX BIRCH", -22.00m, Leaf("Eating out/Restaurant"), "Dinner", otherSide: "EE000000000000000007");
Add(new(2026, 4, 17), "PARCEL LOCKER", -4.90m, Leaf("Shopping/Other shopping"));
Add(new(2026, 5, 9), "PARCEL HOUSE", -6.20m, Leaf("Gifts/Gifts"));

var lisbon = rows.Count;
Add(new(2026, 5, 14), "SKYLARK AIR", -386.40m, Leaf("Travel/Flights & ferries"));
Add(new(2026, 7, 11), "HOTEL MIRADOURO", -612.00m, Leaf("Travel/Hotels"));
Add(new(2026, 7, 12), "TASCA DO PORTO", -48.60m, Leaf("Eating out/Restaurant"));
Add(new(2026, 7, 13), "TRAM 28 TICKETS", -14.40m, Leaf("Travel/Activities"));
Add(new(2026, 7, 14), "OCEAN AQUARIUM", -52.00m, Leaf("Travel/Activities"));
Add(new(2026, 7, 15), "PASTEL & CO", -11.80m, Leaf("Eating out/Restaurant"));
Add(new(2026, 7, 16), "ATLANTIC GRILL", -74.20m, Leaf("Eating out/Restaurant"));
var riga = rows.Count;
Add(new(2026, 11, 20), "BALTIC COACHES", -44.00m, Leaf("Travel/Other travel"));
Add(new(2026, 11, 21), "AMBER GUESTHOUSE", -138.00m, Leaf("Travel/Hotels"));
Add(new(2026, 11, 21), "BLACK CAT TAVERN", -46.40m, Leaf("Eating out/Restaurant"));
Add(new(2026, 11, 22), "ART NOUVEAU MUSEUM", -30.00m, Leaf("Travel/Activities"));
var fresh = rows.Count;
// What waits for the user in the newest month.
Add(new(2026, 12, 18), "FRIEND EXAMPLE", -35.00m, text: "Mobile payment", otherSide: "EE000000000000000008");
Add(new(2026, 12, 17), "FERN & FEATHER", -38.90m);
Add(new(2026, 12, 17), "SUNDAY OVEN", -9.80m);
Add(new(2026, 12, 16), "PUZZLE ATTIC", -27.50m);
Add(new(2026, 12, 15), "NIGHT OF LANTERNS", -36.00m);
Add(new(2026, 12, 14), "PARCEL SHOP", -12.40m);

using var workspace = new Workspace(new StateStore(path));
workspace.SetLocal("setupDone", "1");
workspace.SetLocal("theme", "light");
workspace.ChangeOwnNames([], ["Your Name"]);
workspace.AddImport(new ImportRecord("demo", "statement.csv", "Example Bank", "2026-12-18T18:00:00Z", $"{rows.Min(r => r.Date):yyyy-MM-dd}", $"{rows.Max(r => r.Date):yyyy-MM-dd}",
    rows.Count, rows.Count, 0, [])
{
    Until = new() { ["Everyday"] = lastDay, ["Savings"] = lastDay },
}, rows);
workspace.StartSharing("Maya", new Ratio(3, 5), new OweStart(new DateOnly(2026, 6, 1), 0));
workspace.InvestingGoal = InvestingGoal.OfIncome(10);

string Id(string who) => rows[whose.IndexOf(who)].Id;
List<LedgerRow> Of(string who) => workspace.Rows.Where(r => whose[rows.FindIndex(t => t.Id == r.Id)] == who).ToList();
workspace.SetUsualTag(CategoryTree.SeedId("Spending", "Shopping"), "Private", alsoExisting: true);
foreach (var (who, category) in categories)
    workspace.FileAlike(Of(who), category, null, forLater: true);
workspace.SetPayingBack(Of("MAYA EXAMPLE").Select(r => r.Id), true, "MAYA EXAMPLE", isSure: true);

void Event(string name, int from, int to)
{
    var (_, id) = workspace.AddEvent(name);
    workspace.SetEvent(rows[from..to].Select(r => r.Id), id);
}
Event("Summer in Lisbon", lisbon, riga);
Event("Weekend in Riga", riga, fresh);

for (var month = new YearMonth(2026, 6); FirstDay(month) <= lastDay; month = month.Add(1))
{
    workspace.SavePartnerPayment(new($"demo-{month}-1", FirstDay(month).AddDays(12), "Groceries", 180 + random.Next(0, 9000) / 100m, null, Leaf("Groceries/Supermarket")));
    workspace.SavePartnerPayment(new($"demo-{month}-2", FirstDay(month).AddDays(15), "Kids' swimming class", 45, null, Leaf("Kids/Activities")));
}

Suggestion Guess(string category, Confidence confidence) => new(Leaf(category), confidence, "Suggested by the AI model on this PC", []);
workspace.SetSuggestions(
[
    (Id("FERN & FEATHER"), Guess("Gifts/Gifts", Confidence.Low)),
    (Id("SUNDAY OVEN"), Guess("Groceries/Convenience", Confidence.Medium)),
    (Id("PUZZLE ATTIC"), Guess("Kids/Toys & clothes", Confidence.Medium)),
    (Id("NIGHT OF LANTERNS"), Guess("Leisure/Events & tickets", Confidence.High)),
]);

foreach (var month in workspace.Months.Take(3))
{
    var all = workspace.Rows.Where(r => YearMonth.Of(r.Tx.Date) == month).ToList();
    Console.WriteLine($"{month}: {all.Count} rows, {all.Count(r => r.NeedsReview)} to review, {all.Count(r => r.IsTransfer)} transfers");
}
return 0;
