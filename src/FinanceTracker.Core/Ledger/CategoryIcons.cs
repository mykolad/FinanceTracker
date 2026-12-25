using System.Globalization;
using System.Text;

namespace FinanceTracker.Ledger;

/// <summary>
/// The small icon of a category: a character of Windows' own icon font, or an emoji the user typed. The library has only
/// characters that are in the fonts of both Windows 10 and 11, where they are called Segoe MDL2 Assets and Segoe Fluent Icons.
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
    ];

    private static readonly Dictionary<string, string> Named = Library.ToDictionary(i => i.Name, i => i.Glyph);

    /// <summary>For a category the user added, until they choose one.</summary>
    public static readonly string Neutral = Named["Tag"];

    // Emoji where the fonts have no character that is clear at the size of a list.
    // By id, so a category that is renamed or moved keeps its icon. A subcategory that isn't here has its category's.
    private static readonly Dictionary<string, string> Defaults = new (string Path, string Icon)[]
    {
        ("Income/Income", "💰"),
        ("Income/Income/Salary", "Briefcase"), ("Income/Income/Rent income", "Key"), ("Income/Income/Refunds", "Undo"),
        ("Spending/Home loan & rent", "Key"),
        ("Spending/Home loan & rent/Home loan", "Bank"),
        ("Spending/Utilities", "Lightning"),
        ("Spending/Utilities/Heating", "Thermometer"), ("Spending/Utilities/Gas", "Flame"), ("Spending/Utilities/Water", "Drop"),
        ("Spending/Utilities/Waste", "Bin"), ("Spending/Utilities/Internet & TV", "Wi-Fi"),
        ("Spending/Home", "Home"),
        ("Spending/Home/Maintenance", "Tools"), ("Spending/Home/Security", "Lock"), ("Spending/Home/Furniture & DIY", "Ruler"),
        ("Spending/Home/Garden", "Leaf"), ("Spending/Home/Home insurance", "Shield"),
        ("Spending/Transport", "Car"),
        ("Spending/Transport/Fuel", "⛽"), ("Spending/Transport/Parking", "🅿️"), ("Spending/Transport/Car lease", "Car from the side"),
        ("Spending/Transport/Car insurance", "Shield"), ("Spending/Transport/Car maintenance", "Wrench"), ("Spending/Transport/Public transport", "Bus"),
        ("Spending/Groceries", "Shopping cart"),
        ("Spending/Groceries/Convenience", "🏪"),
        ("Spending/Eating out", "Pizza"),
        ("Spending/Eating out/Everyday meal", "🍽️"), ("Spending/Eating out/Takeaway", "🥡"),
        ("Spending/Health & Beauty", "Heartbeat"),
        ("Spending/Health & Beauty/Beauty", "💄"), ("Spending/Health & Beauty/Pharmacy", "💊"), ("Spending/Health & Beauty/Sport", "Walking"),
        ("Spending/Kids", "👶"),
        ("Spending/Kids/Education", "Graduation cap"), ("Spending/Kids/Activities", "⚽"), ("Spending/Kids/Toys & clothes", "🧸"),
        ("Spending/Subscriptions", "Calendar"),
        ("Spending/Subscriptions/Software", "Apps"), ("Spending/Subscriptions/Streaming", "Screen"), ("Spending/Subscriptions/Cloud", "Cloud"),
        ("Spending/Subscriptions/Mobile & Internet", "Phone"),
        ("Spending/Shopping", "🛍️"), ("Spending/Shopping/Clothing", "👕"),
        ("Spending/Shopping/Electronics", "Laptop"), ("Spending/Shopping/Home goods", "🧺"),
        ("Spending/Travel", "Globe"),
        ("Spending/Travel/Flights & ferries", "Plane"), ("Spending/Travel/Hotels", "🛏️"), ("Spending/Travel/Car rental", "Car from the side"),
        ("Spending/Travel/Activities", "Camera"),
        ("Spending/Leisure", "Music"),
        ("Spending/Leisure/Events & tickets", "🎟️"), ("Spending/Leisure/Concerts & cinema", "Film"), ("Spending/Leisure/Books & games", "Book"),
        ("Spending/Hobbies", "Palette"),
        ("Spending/Gifts", "🎁"),
        ("Spending/Gifts/Charity", "Heart"),
        ("Spending/Financial", "Bank"),
        ("Spending/Financial/Loan interest", "Percent"), ("Spending/Financial/Bank fees", "Card"), ("Spending/Financial/Insurance", "Shield"), ("Spending/Financial/Life insurance", "Heartbeat"),
        ("Spending/Taxes", "Calculator"),
        ("Spending/Home/Property tax", "Calculator"), ("Spending/Transport/Road tax", "Calculator"),
        ("Spending/Private", "Person"),
        ("Spending/Private/Private debt", "🤝"),
        ("Spending/Cash", "💶"),
        ("Investments/Investments", "Rising line"),
        ("Investments/Investments/Pension", "Clock"), ("Investments/Investments/Securities", "Pie chart"),
        ("Investments/Investments/Child savings", "👶"), ("Investments/Investments/Savings deposit", "🐷"),
        ("Transfers/Transfer", "Two arrows"),
    }.ToDictionary(d => CategoryTree.SeedId(d.Path), d => EmojiIn(d.Icon) ?? Named[d.Icon]);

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
