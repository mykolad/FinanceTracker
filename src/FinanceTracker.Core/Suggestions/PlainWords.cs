using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Models;

namespace FinanceTracker.Suggestions;

/// <summary>
/// Words and big chains that say by themselves what a merchant is, such as "carwash" or Decathlon. A small model can read past the
/// one and not know the other, so they beat its guess.
/// They are only suggested, and never beat a rule or anything the user chose.
/// </summary>
public static class PlainWords
{
    // Only words that mean one thing in a merchant's name, in English, Estonian or Finnish. "Line" or "park" don't. Estonian joins words together, so
    // some may go on: "toidukau..." is "toidukaup" and "toidukaubad". The models know little of it. Of chains only
    // those that sell one kind of thing. What a particular user buys comes from their own choices.
    private static readonly (string CategoryId, Regex Words)[] Known =
    [
        Of("Groceries", "Supermarket", @"toidukau\p{L}*|toidupoo?[de]\p{L}*|ruokakauppa|supermarket|hypermarket"),
        Of("Transport", "Car maintenance", @"car ?wash|autopesu\p{L}*|autoremon\p{L}*|autoteenindus\p{L}*|autohuolto|rehvi\p{L}*|car repairs?"),
        Of("Transport", "Parking", "parking|parkimi[ns]e|parklad?|pysäköinti"),
        // Not Bolt or Uber: they bring food and rent out cars as well.
        Of("Transport", "Taxi", "taxis?|taxit|takso|taksod|taksopark|taksi|taksit"),
        Of("Transport", "Fuel", "petrol|tanklad?|huoltoasema"),
        Of("Transport", "Car lease", @"leasing|liising\p{L}*"),
        Of("Home loan & rent", "Home loan", @"mortgage|kodulaen\p{L}*|eluasemelaen\p{L}*|asuntolaina"),
        Of("Home loan & rent", "Rent", @"üürileping\p{L}*|korteriüür|vuokranantaja"),
        // Not "ühistu" or "haldus" alone: shops and other companies are called so too. Every association of an apartment house in Estonia has KÜ in its name.
        Of("Utilities", "Housing association", @"korteriühistu|aiandusühistu|kü|housing association|homeowners?['’]?s? association|taloyhtiö|asunto-osakeyhtiö"),
        Of("Home", "Furniture & DIY", @"mööb(?:el|li)\p{L}*|ehituspood|ehituskauplus|ehitusmaterjal\p{L}*"),
        Of("Kids", "Education", "lasteaed|lasteaia|päiväkoti"),
        Of("Kids", "Toys & clothes", @"mänguasja\p{L}*|lelut"),
        Of("Health & Beauty", "Pharmacy", @"pharmacy|\p{L}*apteek\p{L}*"),
        Of("Health & Beauty", "Doctor", @"dentist|dental|hambara\p{L}*|hambaarst\p{L}*|perearst\p{L}*|hammaslääkäri"),
        Of("Health & Beauty", "Beauty", @"hairdresser|barber|barbershop|juuksur\p{L}*|ilusalong\p{L}*|kampaamo|parturi"),
        Of("Health & Beauty", "Sport", "decathlon|sportland|intersport"),
        Of("Shopping", "Electronics", "euronics|gigantti|media ?markt"),
        Of("Shopping", "Clothing", @"h&m|uniqlo|primark|riided|riidepood|rõiva\p{L}*|jalats\p{L}*"),
        Of("Eating out", "Restaurant", @"restaurant|restora\p{L}*|ravintola|\p{L}*kohvik\p{L}*|kahvila"),
        Of("Eating out", "Everyday meal", @"canteen|cafeteria|söökla\p{L}*|lounasravintola|henkilöstöravintola"),
        // An insurer's name doesn't say what is insured. No rule, so it never beats what the user chose for one that has their home or car.
        Of("Financial", "Other insurance", @"insurance|kindlustus|kindlustuse|kindlustusselts\p{L}*|vakuutus|vakuutusyhtiö|versicherung(?:en)?|försäkring(?:ar)?|ergo|pzu|gjensidige"),
        // A tax office takes every tax, and seldom says which one it was.
        Of("Taxes", "Other taxes", "maksu- ja tolliamet|emta|verohallinto|tax office|tax (?:and customs )?board"),
        // Not every "raamatu...": bookkeeping starts the same.
        Of("Leisure", "Books & games", "raamatupood|raamatukauplus|rahva raamat"),
        Of("Leisure", "Concerts & cinema", "cinema|kino"),
        // A charity shop sells clothes and books. "Giving" and "foundation" alone say too little.
        Of("Gifts", "Charity", @"charity(?![\s-]*shop)|charities|charitable|donations?|(?:online|charitable) giving|giving foundation|annetus\p{L}*|heategev\p{L}*|lahjoitu\p{L}*|hyväntekeväisyy\p{L}*"),
        Of("Travel", "Hotels", "hotel|hotell|hotelli|hostel|majutus|külalistemaja"),
        Of("Travel", "Flights & ferries", "ferry|ferries|airlines?|airways"),
    ];

    /// <summary>What the name says it is. Null when it says nothing, or two things, as "Kino Parking" does.</summary>
    public static Suggestion? Suggest(Transaction tx, CategoryTree tree)
    {
        if (tx.Amount >= 0 || !Merchant.IsNamed(tx))
            return null;
        var name = Merchant.Text(tx);
        var said = Known.Select(k => (k.CategoryId, Match: k.Words.Match(name))).Where(k => k.Match.Success).ToList();
        return said is [var only] && Find(only.CategoryId, tree) is { } leaf
            ? new Suggestion(leaf.Id, Confidence.Medium, $"The name says \"{only.Match.Value}\".", []) : null;
    }

    // By name as well, for one the user added themself or that came under another name.
    internal static CategoryNode? Find(string id, CategoryTree tree) => tree.Leaf(id)
        // The category above keeps its id when the user renames it.
        ?? tree.Leaves.FirstOrDefault(l => $"{l.ParentId}/{l.Name}".Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? tree.Leaves.FirstOrDefault(l => CategoryTree.SeedId([.. tree.SelfAndAncestors(l.Id).Reverse().Select(n => n.Name)]) == id);

    private static (string, Regex) Of(string category, string subcategory, string words) =>
        (CategoryTree.SeedId("Spending", category, subcategory), new Regex($@"(?<!\p{{L}})(?:{words})(?!\p{{L}})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
}
