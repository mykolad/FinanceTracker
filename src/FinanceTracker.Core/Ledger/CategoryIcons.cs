using System.Globalization;
using System.Text;

namespace FinanceTracker.Ledger;

/// <summary>
/// The small icon of a category: a character of Windows' own icon font, one drawn for this app, or an emoji the user typed. Of
/// Windows' the library has only characters that are in Segoe Fluent Icons, the font of Windows 11. The drawn ones are made from tools/category-icons.
/// </summary>
public static class CategoryIcons
{
    /// <summary>What the user can choose from, with the names a screen reader says.</summary>
    public static readonly IReadOnlyList<(string Name, string Glyph)> Library =
    [
        ("Tag", "\uE8EC"), ("Home", "\uE80F"), ("Key", "\uE8D7"), ("House and garden", "\uE913"), ("Lightning", "\uE945"), ("Thermometer", "\uE9CA"),
        ("Flame", "\uECAD"), ("Drop", "\uEB42"), ("Bin", "\uE74D"), ("Wi-Fi", "\uE701"), ("Light bulb", "\uEA80"), ("Tools", "\uEC7A"),
        ("Wrench", "\uE90F"), ("Broom", "\uEA99"), ("Ruler", "\uEB3C"), ("Leaf", "\uEC0A"), ("Bell", "\uEA8F"), ("Shield", "\uEA18"),
        ("Car", "\uE804"), ("Car from the side", "\uED57"), ("Gauge", "\uEC4A"), ("Map pin", "\uE707"), ("Bus", "\uE806"), ("Train", "\uE7C0"),
        ("Plane", "\uE709"), ("Globe", "\uE909"), ("Moon", "\uE708"), ("Sun", "\uE706"), ("Camera", "\uE722"), ("Walking", "\uE805"),
        ("Shopping cart", "\uE7BF"), ("Shopping bag", "\uE719"), ("Box", "\uF158"), ("Pizza", "\uED56"), ("Cup", "\uEC32"), ("Checklist", "\uEADF"),
        ("Heartbeat", "\uE95E"), ("Heart", "\uEB51"), ("Star", "\uE734"), ("Smile", "\uE76E"), ("Face", "\uED53"), ("Cat", "\uF1AD"),
        ("Balloon", "\uED55"), ("Puzzle piece", "\uEA86"), ("Graduation cap", "\uE7BE"), ("Book", "\uE82D"), ("Books", "\uE8F1"), ("Pencil", "\uED63"),
        ("Music", "\uE8D6"), ("Headphones", "\uE7F6"), ("Film", "\uE8B2"), ("Video camera", "\uE714"), ("Game controller", "\uE7FC"), ("Palette", "\uE790"),
        ("Present", "\uF133"), ("Person", "\uE77B"), ("People", "\uE902"), ("Lock", "\uE72E"), ("Calendar", "\uE787"), ("Clock", "\uE823"), ("Cloud", "\uE753"), ("Apps", "\uE74C"),
        ("Phone", "\uE8EA"), ("Laptop", "\uE7F8"), ("Screen", "\uE7F4"), ("Briefcase", "\uE821"), ("Bank", "\uE825"), ("Card", "\uE8C7"),
        ("Coin", "\uEE94"), ("Percent", "\uE94C"), ("Calculator", "\uE8EF"), ("Document", "\uE8A5"), ("Rising line", "\uEAFC"), ("Pie chart", "\uEB05"),
        ("Money in", "\uE8B5"), ("Undo", "\uE7A7"), ("Two arrows", "\uE8AB"), ("Flag", "\uE7C1"),

        // Drawn for this app.
        ("Money bag", "\uE100"), ("Euro coin", "\uE101"), ("Wallet", "\uE102"), ("Coin with a plus", "\uE103"), ("Fuel pump", "\uE104"),
        ("Pump without a hose", "\uE105"), ("Jerrycan", "\uE106"), ("Parking sign", "\uE107"), ("Parking sign, round", "\uE108"), ("Parking sign on a post", "\uE109"),
        ("Parking meter", "\uE10A"), ("Shop", "\uE10B"), ("Shop, plain awning", "\uE10C"), ("Open 24 hours", "\uE10D"), ("Bottle and drink", "\uE10E"),
        ("Knife and fork", "\uE10F"), ("Plate with cutlery", "\uE110"), ("Bowl of soup", "\uE111"), ("Tray under a cover", "\uE112"), ("Takeaway box", "\uE113"),
        ("Closed box with handle", "\uE114"), ("Paper bag", "\uE115"), ("Burger", "\uE116"), ("Lipstick", "\uE117"), ("Mirror", "\uE118"),
        ("Nail polish", "\uE119"), ("Scissors", "\uE11A"), ("Comb", "\uE11B"), ("Scissors and comb", "\uE11C"), ("Hair dryer", "\uE11D"),
        ("Barber's pole", "\uE11E"), ("Head with hair", "\uE11F"), ("Hairbrush", "\uE120"), ("Pill", "\uE121"), ("Medicine bottle", "\uE122"),
        ("Pharmacy cross", "\uE123"), ("Capsule and tablet", "\uE124"), ("Baby", "\uE125"), ("Pram", "\uE126"), ("Parent and child", "\uE127"),
        ("Child, arms up", "\uE128"), ("Football", "\uE129"), ("Basketball", "\uE12A"), ("Kite", "\uE12B"), ("Swing", "\uE12C"),
        ("Teddy bear", "\uE12D"), ("Teddy bear, simple", "\uE12E"), ("Whole teddy bear", "\uE12F"), ("Building blocks", "\uE130"), ("Bag with handles", "\uE131"),
        ("Wide bag", "\uE132"), ("Two bags", "\uE133"), ("T-shirt", "\uE134"), ("Hanger", "\uE135"), ("Dress", "\uE136"),
        ("Trousers", "\uE137"), ("Lamp", "\uE138"), ("Pot plant", "\uE139"), ("Basket", "\uE13A"), ("Pot with a lid", "\uE13B"),
        ("Bed", "\uE13C"), ("Bed from the front", "\uE13D"), ("Hotel building", "\uE13E"), ("Suitcase", "\uE13F"), ("Ticket", "\uE140"),
        ("Ticket, tilted", "\uE141"), ("Ticket with a star", "\uE142"), ("Theatre mask", "\uE143"), ("Gift box", "\uE144"), ("Gift box, small bow", "\uE145"),
        ("Gift bag", "\uE146"), ("Bow", "\uE147"), ("Hand with coin", "\uE148"), ("From one person to another", "\uE149"), ("Euro note", "\uE14A"),
        ("Coin with arrows", "\uE14B"), ("Banknote", "\uE14C"), ("Euro banknote", "\uE14D"), ("Two banknotes", "\uE14E"), ("Stack of coins", "\uE14F"),
        ("Piggy bank", "\uE150"), ("Safe", "\uE151"), ("Coin into a box", "\uE152"), ("Jar with coins", "\uE153"),
        ("Bicycle", "\uE154"), ("Motorcycle helmet", "\uE155"), ("Rising line in a chart", "\uE156"), ("Umbrella", "\uE157"),
        ("Tennis racket", "\uE158"), ("Tennis racket and ball", "\uE159"), ("Crossed rackets", "\uE15A"), ("Taxi", "\uE15B"), ("Row of houses", "\uE15C"),
    ];

    private static readonly Dictionary<string, string> Named = Library.ToDictionary(i => i.Name, i => i.Glyph);

    /// <summary>For a category the user added, until they choose one.</summary>
    public static readonly string Neutral = Named["Tag"];

    /// <summary>One drawn for this app, which is in a font of its own.</summary>
    public static bool IsDrawn(string icon) => icon is [>= '\uE100' and < '\uE200'];

    // By id, so a category that is renamed or moved keeps its icon. A subcategory that isn't here has its category's.
    private static readonly Dictionary<string, string> Defaults = new (string Path, string Icon)[]
    {
        ("Income/Income", "Money bag"),
        ("Income/Income/Salary", "Briefcase"), ("Income/Income/Rent income", "Key"), ("Income/Income/Tax refund", "Undo"),
        ("Spending/Home loan & rent", "Key"),
        ("Spending/Home loan & rent/Home loan", "Bank"),
        ("Spending/Utilities", "Lightning"),
        ("Spending/Utilities/Heating", "Thermometer"), ("Spending/Utilities/Gas", "Flame"), ("Spending/Utilities/Water", "Drop"),
        ("Spending/Utilities/Waste", "Bin"), ("Spending/Utilities/Internet & TV", "Wi-Fi"), ("Spending/Utilities/Housing association", "Row of houses"),
        ("Spending/Home", "Home"),
        ("Spending/Home/Maintenance", "Tools"), ("Spending/Home/Security", "Lock"), ("Spending/Home/Furniture & DIY", "Ruler"),
        ("Spending/Home/Garden", "Leaf"), ("Spending/Home/Home insurance", "Shield"),
        ("Spending/Transport", "Car"),
        ("Spending/Transport/Fuel", "Fuel pump"), ("Spending/Transport/Parking", "Parking sign"), ("Spending/Transport/Car lease", "Car from the side"),
        ("Spending/Transport/Car insurance", "Shield"), ("Spending/Transport/Car maintenance", "Wrench"), ("Spending/Transport/Public transport", "Bus"), ("Spending/Transport/Taxi", "Taxi"),
        ("Spending/Groceries", "Shopping cart"),
        ("Spending/Groceries/Convenience", "Shop"),
        ("Spending/Eating out", "Pizza"),
        ("Spending/Eating out/Everyday meal", "Knife and fork"), ("Spending/Eating out/Takeaway", "Takeaway box"),
        ("Spending/Health & Beauty", "Heartbeat"),
        ("Spending/Health & Beauty/Beauty", "Scissors and comb"), ("Spending/Health & Beauty/Pharmacy", "Medicine bottle"), ("Spending/Health & Beauty/Sport", "Walking"),
        ("Spending/Kids", "Parent and child"),
        ("Spending/Kids/Education", "Graduation cap"), ("Spending/Kids/Activities", "Football"), ("Spending/Kids/Toys & clothes", "Teddy bear"),
        ("Spending/Subscriptions", "Calendar"),
        ("Spending/Subscriptions/Software", "Apps"), ("Spending/Subscriptions/Streaming", "Screen"), ("Spending/Subscriptions/Cloud", "Cloud"),
        ("Spending/Subscriptions/Mobile & Internet", "Phone"),
        ("Spending/Shopping", "Bag with handles"), ("Spending/Shopping/Clothing", "T-shirt"),
        ("Spending/Shopping/Electronics", "Laptop"), ("Spending/Shopping/Home goods", "Lamp"),
        ("Spending/Travel", "Globe"),
        ("Spending/Travel/Flights & ferries", "Plane"), ("Spending/Travel/Hotels", "Bed"), ("Spending/Travel/Car rental", "Car from the side"),
        ("Spending/Travel/Activities", "Camera"), ("Spending/Travel/Travel insurance", "Umbrella"),
        ("Spending/Leisure", "Music"),
        ("Spending/Leisure/Events & tickets", "Ticket"), ("Spending/Leisure/Concerts & cinema", "Film"), ("Spending/Leisure/Books & games", "Book"),
        ("Spending/Hobbies", "Bicycle"), ("Spending/Hobbies/Other hobbies", "Tennis racket and ball"),
        ("Spending/Gifts", "Gift box"),
        ("Spending/Gifts/Charity", "Heart"),
        ("Spending/Financial", "Bank"),
        ("Spending/Financial/Loan interest", "Percent"), ("Spending/Financial/Bank fees", "Card"), ("Spending/Financial/Other insurance", "Shield"), ("Spending/Financial/Life insurance", "Heartbeat"),
        ("Spending/Taxes", "Calculator"),
        ("Spending/Home/Property tax", "Calculator"), ("Spending/Transport/Road tax", "Calculator"),
        ("Spending/Private", "Person"),
        ("Spending/Private/Private debt", "From one person to another"),
        ("Spending/Cash", "Two banknotes"),
        ("Investments/Investments", "Rising line"),
        ("Investments/Investments/Pension", "Clock"), ("Investments/Investments/Securities", "Rising line in a chart"),
        ("Investments/Investments/Child savings", "Piggy bank"), ("Investments/Investments/Savings deposit", "Jar with coins"),
        ("Transfers/Transfer", "Two arrows"),
    }.ToDictionary(d => CategoryTree.SeedId(d.Path), d => Named[d.Icon]);

    /// <summary>What the user chose, else its own default, else that of its category. Empty for a section, and for one that isn't in the tree.</summary>
    public static string Of(CategoryTree tree, string? id) => Of(tree, id, chosen: true);

    /// <summary>What it has without the user's choice for it.</summary>
    public static string UsualOf(CategoryTree tree, string id) => Of(tree, id, chosen: false);

    private static string Of(CategoryTree tree, string? id, bool chosen)
    {
        if (id is null || CategoryTree.IsSection(id) || tree.Find(id) is null)
            return "";
        return tree.SelfAndAncestors(id).Select(n => (chosen || n.Id != id) && !string.IsNullOrEmpty(n.Icon) ? n.Icon : Defaults.GetValueOrDefault(n.Id))
            .FirstOrDefault(i => i is not null) ?? Neutral;
    }

    /// <summary>What a new one under this parent starts with.</summary>
    public static string ForNew(CategoryTree tree, string? parentId) => Of(tree, parentId) is { Length: > 0 } above ? above : Neutral;

    /// <summary>
    /// The last emoji in what was typed, as a new one lands behind the one before. Null when there is none. One can be made
    /// of several characters, such as a flag or a family.
    /// </summary>
    public static string? EmojiIn(string text)
    {
        string? found = null;
        for (var parts = StringInfo.GetTextElementEnumerator(text); parts.MoveNext();)
        {
            var part = parts.GetTextElement();
            // A few emoji are ordinary characters with a sign behind them that asks for the picture.
            if (part.Length <= 40 && (part.Contains('\uFE0F') || part.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) == UnicodeCategory.OtherSymbol)))
                found = part;
        }
        return found;
    }
}
