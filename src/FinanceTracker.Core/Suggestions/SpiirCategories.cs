using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Suggestions;

/// <summary>
/// Which category of the app one of Spiir's is. The user or Spiir filed the payment there, so it says more than the shop's name,
/// but the two don't divide things alike: it is only suggested. Spiir's that could be several here, such as "Boliglån/husleje"
/// (home loan or rent), aren't in the list.
/// </summary>
public static class SpiirCategories
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [Of("Vis ikke", "Kontooverførsel")] = CategoryTree.OwnAccounts,

        [Of("Indkomst", "Løn")] = Income("Salary"),
        [Of("Indkomst", "Overskydende skat")] = Income("Tax refund"),
        [Of("Indkomst", "Pensionsudbetaling")] = Income("Other income"),
        [Of("Indkomst", "Dagpenge/overførselsindkomst")] = Income("Other income"),
        [Of("Indkomst", "Børnepenge")] = Income("Other income"),
        [Of("Indkomst", "Underholds- & børnebidrag")] = Income("Other income"),
        [Of("Indkomst", "Feriepenge")] = Income("Other income"),
        [Of("Indkomst", "Renteindtægter")] = Income("Other income"),
        [Of("Indkomst", "Udbytte & afkast")] = Income("Other income"),
        [Of("Indkomst", "Anden indkomst")] = Income("Other income"),

        [Of("Bolig", "Ejendomsskat")] = Spending("Home", "Property tax"),
        [Of("Bolig", "Husforsikring")] = Spending("Home", "Home insurance"),
        [Of("Bolig", "Indbo- & familieforsikring")] = Spending("Home", "Home insurance"),
        [Of("Bolig", "Alarmsystem")] = Spending("Home", "Security"),
        [Of("Bolig", "Ombygning & vedligehold")] = Spending("Home", "Maintenance"),

        [Of("Transport", "Brændstof")] = Spending("Transport", "Fuel"),
        [Of("Transport", "Bilforsikring & autohjælp")] = Spending("Transport", "Car insurance"),
        [Of("Transport", "Ejerafgift/grøn afgift")] = Spending("Transport", "Road tax"),
        [Of("Transport", "Bus, tog, færge o.l.")] = Spending("Transport", "Public transport"),
        [Of("Transport", "Parkering")] = Spending("Transport", "Parking"),
        [Of("Transport", "Værksted & reservedele")] = Spending("Transport", "Car maintenance"),

        [Of("Husholdning", "Dagligvarer")] = Spending("Groceries", "Supermarket"),
        [Of("Husholdning", "Kiosk, bager & specialbutikker")] = Spending("Groceries", "Convenience"),

        [Of("Ferie", "Billeje")] = Spending("Travel", "Car rental"),
        [Of("Ferie", "Sommerhus & camping")] = Spending("Travel", "Hotels"),
        [Of("Ferie", "Ferieaktiviteter")] = Spending("Travel", "Activities"),
        [Of("Ferie", "Rejseforsikring")] = Spending("Travel", "Travel insurance"),

        [Of("Andre leveomkostninger", "Apotek & medicin")] = Spending("Health & Beauty", "Pharmacy"),
        [Of("Andre leveomkostninger", "Behandling & læger")] = Spending("Health & Beauty", "Doctor"),
        [Of("Andre leveomkostninger", "Institution")] = Spending("Kids", "Education"),
        [Of("Andre leveomkostninger", "Livs- & ulykkesforsikring")] = Spending("Financial", "Life insurance"),
        [Of("Andre leveomkostninger", "Sundheds- & sygeforsikring")] = Spending("Financial", "Other insurance"),
        [Of("Andre leveomkostninger", "TV & streaming")] = Spending("Subscriptions", "Streaming"),
        [Of("Andre leveomkostninger", "Telefoni & internet")] = Spending("Subscriptions", "Mobile & Internet"),

        [Of("Privatforbrug", "Sport & fritid")] = Spending("Health & Beauty", "Sport"),
        [Of("Privatforbrug", "Fastfood & takeaway")] = Spending("Eating out", "Takeaway"),
        [Of("Privatforbrug", "Bar, cafe & restaurant")] = Spending("Eating out", "Restaurant"),
        [Of("Privatforbrug", "Tøj, sko & accessories")] = Spending("Shopping", "Clothing"),
        [Of("Privatforbrug", "Møbler & boligudstyr")] = Spending("Home", "Furniture & DIY"),
        [Of("Privatforbrug", "Elektronik & computerudstyr")] = Spending("Shopping", "Electronics"),
        [Of("Privatforbrug", "Hobby & sportsudstyr")] = Spending("Hobbies", "Other hobbies"),
        [Of("Privatforbrug", "Frisør & personlig pleje")] = Spending("Health & Beauty", "Beauty"),
        [Of("Privatforbrug", "Film, musik & læsestof")] = Spending("Leisure", "Books & games"),
        [Of("Privatforbrug", "Biograf, koncerter & forlystelser")] = Spending("Leisure", "Concerts & cinema"),
        [Of("Privatforbrug", "Babyudstyr")] = Spending("Kids", "Toys & clothes"),
        [Of("Privatforbrug", "Gaver & velgørenhed")] = Spending("Gifts", "Gifts"),
        [Of("Privatforbrug", "Andet privatforbrug")] = Spending("Shopping", "Other shopping"),
        [Of("Privatforbrug", "Kontanthævning & check")] = Spending("Cash", "ATM"),

        [Of("Diverse", "Bankgebyrer")] = Spending("Financial", "Bank fees"),
        [Of("Diverse", "Restskat")] = Spending("Taxes", "Income tax"),

        [Of("Pension & Opsparing", "Pensionsopsparing")] = Investment("Pension"),
        [Of("Pension & Opsparing", "Børneopsparing")] = Investment("Child savings"),
        [Of("Pension & Opsparing", "Anden opsparing")] = Investment("Savings deposit"),
    };

    internal static IReadOnlyCollection<string> CategoryIds => Known.Values;

    /// <summary>What the category the payment had in Spiir says. Null for any other payment.</summary>
    public static Suggestion? Suggest(Transaction tx, CategoryTree tree) =>
        tx.Bank == SpiirCsvParser.Name && Known.TryGetValue(tx.BankCategory, out var id) && PlainWords.Find(id, tree) is { } leaf
            ? new Suggestion(leaf.Id, Confidence.Medium, $"It was \"{tx.BankCategory.Split(SpiirCsvParser.CategorySeparator)[^1]}\" in Spiir.", []) : null;

    private static string Of(string main, string category) => main + SpiirCsvParser.CategorySeparator + category;

    private static string Income(string subcategory) => CategoryTree.SeedId("Income", "Income", subcategory);
    private static string Spending(string category, string subcategory) => CategoryTree.SeedId("Spending", category, subcategory);
    private static string Investment(string subcategory) => CategoryTree.SeedId("Investments", "Investments", subcategory);
}
