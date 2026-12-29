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
        // Not "market" or "ABC" alone. Coop is a bank and an insurer as well, so only what its shops are called. "S-Market" needs its hyphen, or "Joe's Market" would be one.
        Of("Groceries", "Supermarket", @"toidukau\p{L}*|toidupoo?[de]\p{L}*|ruokakauppa|supermarket|hypermarket|selver|rimi|prisma|maxima|lidl|barbora|coop eesti|konsum|maksimarket|[ks]-market|k-?citymarket|k-ruoka|alepa|hiper ?dino|dialprix|mercadona"),
        Of("Groceries", "Convenience", @"r-?kiosk\p{L}*|convenience store|lähikauppa"),
        Of("Transport", "Car maintenance", @"car ?wash|autopesu\p{L}*|autoremon\p{L}*|autoteenindus\p{L}*|autohuolto|rehvi\p{L}*|car repairs?|tehnoülevaatus\p{L}*|autokatsastus|katsastusasema"),
        Of("Transport", "Parking", "parking|parkimi[ns]e|parklad?|pysäköinti|parkner"),
        // Not Bolt or Uber: they bring food and rent out cars as well.
        Of("Transport", "Taxi", "taxis?|taxit|takso|taksod|taksopark|taksi|taksit"),
        // Circle K sells snacks too, but most of what is paid there is fuel. Not Alexela, which sells electricity for the home as well, nor "Shell" or "gas". Repsol
        // and Olerex sell energy for the home under names of their own.
        Of("Transport", "Fuel", @"petrol|tanklad?|huoltoasema|bensiinijaam\p{L}*|(?:gas|fuel|filling) ?station|circle ?k|neste|olerex(?! energia)|teboil|repsol(?!.*\b(?:luz|gas|electricidad|butano)\b)"),
        Of("Transport", "Public transport", @"ühistransport\p{L}*|ühistranspordi\p{L}*|public transport|joukkoliikenne|bussipilet\p{L}*|rongipilet\p{L}*"),
        Of("Transport", "Car lease", @"leasing|liising\p{L}*"),
        Of("Home loan & rent", "Home loan", @"mortgage|kodulaen\p{L}*|eluasemelaen\p{L}*|asuntolaina"),
        Of("Home loan & rent", "Rent", @"üürileping\p{L}*|korteriüür|vuokranantaja"),
        // Not "elekter", "vesi", "water" or "gaas" alone: an electrician, a spa and a shop for gas bottles are called so too.
        Of("Utilities", "Electricity", @"elektrienergia|elektriarve\p{L}*|elektrilevi|sähkölasku|sähköyhtiö|sähkönsiirto|electricity"),
        Of("Utilities", "Heating", @"kaugküt\p{L}*|kaukolämpö|district heating"),
        Of("Utilities", "Gas", "maagaasi?|maakaasu|natural gas"),
        Of("Utilities", "Water", @"veevär[kg]\p{L}*|vesihuolto|vesilaitos|water (?:utility|supply)"),
        // Not "waste" alone: a zero waste shop has it.
        Of("Utilities", "Waste", @"prügi|prügive\p{L}*|\p{L}*jäätme\p{L}*|keskkonnateenus\p{L}*|jätehuolto|(?:waste|refuse|garbage) (?:management|collection|disposal)"),
        // Not "ühistu" or "haldus" alone: shops and other companies are called so too. Every association of an apartment house in Estonia has KÜ in its name.
        Of("Utilities", "Housing association", @"korteriühistu|aiandusühistu|kü|housing association|homeowners?['’]?s? association|taloyhtiö|asunto-osakeyhtiö"),
        // Not "remont" or "repair" alone, which can be of a phone or shoes.
        Of("Home", "Maintenance", @"torulukksepp\p{L}*|putkimies|plumb(?:ers?|ing)|korstnapühki\p{L}*|nuoho\p{L}*|chimney sweep"),
        Of("Home", "Security", @"valveteenus\p{L}*|turvateenus\p{L}*|vartiointi\p{L}*"),
        Of("Home", "Garden", @"aiandus(?:keskus|kesku|kauplus|pood|poe)\p{L}*|puutarhamyymälä|garden cent(?:re|er)"),
        Of("Home", "Furniture & DIY", @"mööb(?:el|li)\p{L}*|ehituspood|ehituskauplus|ehitusmaterjal\p{L}*|huonekalu\p{L}*|rautakauppa|hardware store"),
        Of("Kids", "Education", @"lasteaed|lasteaia|päiväkoti|eelkool\p{L}*|lastehoi\p{L}*|kindergarten"),
        Of("Kids", "Toys & clothes", @"mänguasja\p{L}*|lelut"),
        Of("Health & Beauty", "Pharmacy", @"pharmacy|\p{L}*apteek\p{L}*"),
        // Not "kliinik" or "clinic" alone, which can be for animals or beauty.
        Of("Health & Beauty", "Doctor", @"dentist|dental|hambara\p{L}*|hambaarst\p{L}*|perearst\p{L}*|hammaslääkäri|silmaarst\p{L}*|lastearst\p{L}*|naistearst\p{L}*|polikliinik\p{L}*|lääkäriasema|lääkärikeskus|terveyskeskus|optika|opticians?|optikko"),
        Of("Health & Beauty", "Beauty", @"hairdresser|barber|barbershop|juuksur\p{L}*|ilusalong\p{L}*|kampaamo|parturi|maniküür\p{L}*|pediküür\p{L}*|manikyyri|pedikyyri|manicure|pedicure|(?:beauty|hair|nail) salon|kauneushoitola"),
        Of("Health & Beauty", "Sport", @"decathlon|sportland|intersport|spordiklub\p{L}*|jõusaal\p{L}*|kuntosali\p{L}*|kuntokeskus|(?:my)?fitness|gym|sports club"),
        Of("Shopping", "Electronics", "euronics|gigantti|media ?markt"),
        Of("Shopping", "Clothing", @"h&m|uniqlo|primark|riided|riidepood|rõiva\p{L}*|jalats\p{L}*|vaatekauppa|kenkäkauppa"),
        // An ice cream parlour is like a café. Not "ice cream" or "jäätis" alone, which shops sell too.
        // Not "grill", "pizza" or a chain for burgers: a barbecue is sold in a shop, and the others can be eaten there or taken away.
        Of("Eating out", "Restaurant", @"restaurant|restora\p{L}*|ravintola|\p{L}*kohvik\p{L}*|kahvila|caf[eé]s?|coffee (?:shop|house|bar)|bistroo?|pizzeria|trahter|gelato|gelateria|helader[ií]a"),
        Of("Eating out", "Everyday meal", @"canteen|cafeteria|söökla\p{L}*|lounasravintola|henkilöstöravintola"),
        // An insurer's name doesn't say what is insured. No rule, so it never beats what the user chose for one that has their home or car.
        Of("Financial", "Other insurance", @"insurance|kindlustus|kindlustuse|kindlustusselts\p{L}*|vakuutus|vakuutusyhtiö|versicherung(?:en)?|försäkring(?:ar)?|ergo|pzu|gjensidige"),
        // A tax office takes every tax, and seldom says which one it was.
        Of("Taxes", "Other taxes", "maksu- ja tolliamet|emta|verohallinto|tax office|tax (?:and customs )?board"),
        Of("Leisure", "Events & tickets", "tiketti|eventim"),
        // Not every "raamatu...": bookkeeping starts the same.
        Of("Leisure", "Books & games", "raamatupood|raamatukauplus|rahva raamat|kirjakauppa|bookshop|bookstore"),
        Of("Leisure", "Concerts & cinema", "cinemas?|kino|elokuvateatteri|finnkino"),
        // A charity shop sells clothes and books. "Giving" and "foundation" alone say too little.
        Of("Gifts", "Charity", @"charity(?![\s-]*shop)|charities|charitable|donations?|(?:online|charitable) giving|giving foundation|annetus\p{L}*|heategev\p{L}*|lahjoitu\p{L}*|hyväntekeväisyy\p{L}*"),
        Of("Travel", "Hotels", "hotel|hotell|hotelli|hostel|majutus|külalistemaja|guest ?house|motel"),
        Of("Travel", "Car rental", @"autoren[td]\p{L}*|autovuokraamo|car rental|rent[- ]a[- ]car"),
        Of("Travel", "Flights & ferries", "ferry|ferries|airlines?|airways"),
        Of("Travel", "Activities", "getyourguide|loro parque"),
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
