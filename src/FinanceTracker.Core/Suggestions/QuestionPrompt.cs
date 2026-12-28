using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FinanceTracker.Ledger;

namespace FinanceTracker.Suggestions;

/// <summary>What a question asks for.</summary>
public enum Wanted { Spent, Received, Invested, Left, Count, Largest, Average }

/// <summary>A question as the model understood it. The app works out the answer from it.</summary>
/// <param name="Name">A shop, a person or another word to look for in the payments.</param>
public sealed record AskedFor(Wanted Wanted, string? CategoryId = null, string? Name = null, string? EventId = null, string? Tag = null)
{
    /// <summary>Which money a count, an average or the largest is of: <see cref="Wanted.Spent"/>, <see cref="Wanted.Received"/> or <see cref="Wanted.Invested"/>.</summary>
    public Wanted Of { get; init; } = Wanted is Wanted.Received or Wanted.Invested ? Wanted : Wanted.Spent;
}

/// <summary>
/// Has the model turn a question into a search, never into an answer: what it says is only used to choose rows, and the app adds them up.
/// </summary>
public static partial class QuestionPrompt
{
    public static string System(CategoryTree tree, IEnumerable<LedgerEvent> events)
    {
        var text = new StringBuilder("""
            You turn a question about a household's bank payments into a search. You never answer the question yourself.
            Answer with one line of JSON and nothing else:
            {"when": "", "want": "", "category": "", "name": "", "event": ""}

            when: the words of the question about time, such as "last month" or "in June". Otherwise "".
            want is one of:
            spent = how much money was spent or paid
            received = how much money came in
            invested = how much was put into savings, pension or securities
            left = what was left over, income less spending
            count = how many times, how often
            largest = the biggest or most expensive payments
            average = how much in a usual month, or per month
            other = advice, the future, a balance, a comparison, or not about payments
            category: one line copied exactly from the list of categories, when the question names a kind of spending or income. The line without ">" when it means all of that kind. Otherwise "".
            name: the shop, company or person, copied from the question, when it names one. Otherwise "". Never a kind of spending.
            event: one line copied exactly from the list of events, when the question is about that trip or project. Otherwise "". Never a time.

            Examples:
            How much did the dentist cost us in 2025? {"when": "in 2025", "want": "spent", "category": "Health & Beauty > Doctor", "name": "", "event": ""}
            What did I pay to Quibble Shop last week? {"when": "last week", "want": "spent", "category": "", "name": "Quibble Shop", "event": ""}
            How many times did we go to Quibble Shop? {"when": "", "want": "count", "category": "", "name": "Quibble Shop", "event": ""}
            What did we spend in January? {"when": "in January", "want": "spent", "category": "", "name": "", "event": ""}
            Hotels on the way to Grandma's birthday {"when": "", "want": "spent", "category": "Travel > Hotels", "name": "", "event": "Grandma's birthday"}
            How much did we spend on the car this year? {"when": "this year", "want": "spent", "category": "Transport", "name": "", "event": ""}
            Can I afford a new phone? {"when": "", "want": "other", "category": "", "name": "", "event": ""}

            Words for categories: holidays, trips = Travel; hairdresser = Beauty; mortgage = Home loan; food = Groceries; tax money back = Tax refund

            Categories:

            """);
        foreach (var section in tree.Sections.Where(s => s.Id != CategoryTree.Transfers))
            foreach (var category in tree.ChildrenAsStored(section.Id))
            {
                if (!IsOnlyATag(category))
                    text.AppendLine(category.Name);
                foreach (var leaf in tree.ChildrenAsStored(category.Id).Where(l => l.Name != category.Name))
                    text.AppendLine($"{category.Name} > {leaf.Name}");
            }
        text.AppendLine().AppendLine("Events:");
        foreach (var name in events.Select(e => e.Name).DefaultIfEmpty("(none)"))
            text.AppendLine(name);
        return text.ToString();
    }

    public static string User(string question) => $"Question: {question.ReplaceLineEndings(" ").Trim()}";

    /// <summary>The model's answer, or null when it isn't one the app can work with.</summary>
    /// <param name="isKnown">Whether any payment has this name.</param>
    /// <param name="daysOf">From when to when the payments of each event are, for "the summer trip".</param>
    public static AskedFor? Parse(string? answer, string question, CategoryTree tree, IReadOnlyList<LedgerEvent> events, IReadOnlyDictionary<string, SpokenPeriod>? daysOf = null, DateOnly? today = null, Func<string, bool>? isKnown = null)
    {
        if (answer is null || JsonObject().Match(answer) is not { Success: true } match)
            return null;
        try
        {
            using var json = JsonDocument.Parse(match.Value);
            string Text(string name) =>
                json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
            if (IsOther().IsMatch(question))
                return null;
            // What the question says in so many words counts, whatever the model made of it.
            Wanted? said = IsCount().IsMatch(question) ? Wanted.Count : IsAverage().IsMatch(question) ? Wanted.Average : IsLargest().IsMatch(question) ? Wanted.Largest : null;
            var now = today ?? DateOnly.FromDateTime(DateTime.Today);
            var want = Text("want");
            if (want == "other")
                return null;
            Wanted? meant = Enum.TryParse<Wanted>(want, ignoreCase: true, out var known) && Enum.IsDefined(known) ? known : null;
            // What was left can't be averaged or compared yet, and the average of something else would be wrong.
            if (said is not null && (IsLeft().IsMatch(question) || (said == Wanted.Average && meant == Wanted.Left)))
                return null;
            string? categoryId = null, eventId = null;
            // Several kinds of one category are all of it.
            var categories = Text("category").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var kinds = Find(tree, Text("category")) is { } whole ? [whole] : categories.Select(c => Find(tree, c)).ToList();
            if (kinds.Count == 1)
                categoryId = kinds[0];
            else if (kinds.Count > 1 && kinds.All(k => k is not null) && kinds.Select(k => tree.Find(k)!.ParentId).Distinct().ToList() is [var above] && above is not null && !CategoryTree.IsSection(above))
                categoryId = above;
            // "My private spending" is about the tag, and the category of that name would leave out nearly all of it.
            var isTheTag = categoryId is not null && IsOnlyATag(tree.Find(categoryId)!);
            if (isTheTag)
                categoryId = null;
            var isUnclear = !isTheTag && categories.Length > 0 && categoryId is null && !IsEverything().IsMatch(Text("category"));
            var words = RowSearch.Words(Punctuation().Replace(question, " "));
            // Models put a time or anything else there. Nothing in the question has to say which event it is, but something has to say that it is one.
            var found = events.FirstOrDefault(e => Same(e.Name, Text("event")));
            if (found is not null && (IsEvent().IsMatch(question) || Shares(found.Name)))
                eventId = found.Id;
            // Its name in the question is enough, or that it was then.
            else if (events.Where(e => RowSearch.Words(Punctuation().Replace(e.Name, " ")).Any(w => w.Length > 3 && !IsEvent().IsMatch(w) && !NotAName().IsMatch(w) && SpokenPeriod.Find(w, DateOnly.MaxValue.AddYears(-1)).Count == 0 && words.Contains(w))).ToList() is [var called])
                (found, eventId) = (called, called.Id);
            else if (IsEvent().IsMatch(question) && daysOf is not null && SpokenPeriod.Find(question, now) is [var then]
                && events.Where(e => daysOf.TryGetValue(e.Id, out var days) && days.From <= then.To && days.To >= then.From).ToList() is [var atTheTime])
                (found, eventId) = (atTheTime, atTheTime.Id);
            // Made up otherwise.
            var name = Text("name");
            if (name != "" && !RowSearch.Words(Punctuation().Replace(name, " ")).All(w => words.Contains(w)))
                return null;
            // "Bolt rides" is what they do, "Bolt" the name.
            while (isKnown is not null && !isKnown(name) && name.LastIndexOf(' ') is > 0 and var end)
                name = name[..end];
            if (eventId is not null && RowSearch.Words(name).All(w => RowSearch.Fold(found!.Name).Contains(w, StringComparison.Ordinal)))
                name = "";
            // A name in the middle of the question that the model passed over, which would leave everything else in.
            if (name == "" && eventId is null && ProperNames().Matches(question).Select(m => m.Value).Where(n => !NotAName().IsMatch(n) && !events.Any(e => RowSearch.Words(e.Name).Contains(RowSearch.Fold(n)))).ToList() is [var passedOver, ..])
                name = passedOver;
            // Nothing in the question says what it went on, so whatever the model came up with is made up.
            if (name == "" && RowSearch.Words(Punctuation().Replace(SpokenPeriod.Without(question, now), " ")).All(w => PlainWords.Contains(w)))
                (categoryId, isUnclear) = (null, false);
            // It named one kind of a category where the question has all of it, or missed one that is there word for word.
            if (categoryId is not null && !Shares(tree.Find(categoryId)!.Name) && tree.Find(tree.Find(categoryId)!.ParentId) is { } parent && Shares(parent.Name) && !CategoryTree.IsSection(parent.Id) && !IsOnlyATag(parent))
                categoryId = parent.Id;
            // Or all of it where the question names one kind, by more than what they all have in the name: "travel" isn't "Other travel".
            else if (categoryId is not null && RowSearch.Words(Punctuation().Replace(tree.Find(categoryId)!.Name, " ")) is var ofAll
                && tree.ChildrenAsStored(categoryId).Select(l => (l.Id, Words: RowSearch.Words(Punctuation().Replace(l.Name, " ")).Except(ofAll).Count(Has))).Where(l => l.Words > 0).ToList() is { Count: > 0 } named
                && named.Where(l => l.Words == named.Max(n => n.Words)).ToList() is [var kind])
                categoryId = kind.Id;
            if (meant == Wanted.Received && categoryId is not null && tree.SectionOf(categoryId) != CategoryTree.Income)
                categoryId = tree.LeavesUnder(CategoryTree.Income).Where(l => Shares(l.Name)).ToList() is [var income] ? income.Id : categoryId;
            if (categoryId is null && name == "")
                categoryId = tree.Sections.Where(s => s.Id != CategoryTree.Transfers).SelectMany(s => tree.ChildrenAsStored(s.Id)).SelectMany(c => tree.ChildrenAsStored(c.Id).Prepend(c))
                    .Where(c => !IsOnlyATag(c) && RowSearch.Words(Punctuation().Replace(c.Name, " ")).All(Has)).ToList() is [var only] ? only.Id : null;
            if (isUnclear && categoryId is null && name == "" && eventId is null)
                return null;
            // With a shop or an event the category is often a guess at what that is, and would leave some of it out.
            if ((name != "" || eventId is not null) && categoryId is not null && !Shares(tree.Find(categoryId)!.Name))
                categoryId = null;
            // What kind of money it is follows from the category, which the model gets right more often.
            if (said is null && categoryId is not null && meant != Wanted.Left)
            {
                var ofCategory = tree.SectionOf(categoryId) switch { CategoryTree.Income => Wanted.Received, CategoryTree.Investments => Wanted.Invested, _ => Wanted.Spent };
                if (meant is Wanted.Received && ofCategory == Wanted.Spent)
                    return null;
                meant = ofCategory;
            }
            if ((said ?? meant) is not { } measure)
                return null;
            // "How much" is an amount.
            if (said is null && measure is Wanted.Count or Wanted.Average or Wanted.Largest)
                measure = Wanted.Spent;
            return new AskedFor(measure, categoryId, name == "" ? null : name, eventId, IsShared().IsMatch(question) ? Tags.Shared : IsPrivate().IsMatch(question) ? Tags.Private : null)
            {
                Of = categoryId is not null ? tree.SectionOf(categoryId) switch { CategoryTree.Income => Wanted.Received, CategoryTree.Investments => Wanted.Invested, _ => Wanted.Spent }
                    : said is not null && IsIn().IsMatch(question) ? Wanted.Received
                    : said is not null && IsInvesting().IsMatch(question) ? Wanted.Invested
                    : meant is Wanted.Received or Wanted.Invested ? meant.Value : Wanted.Spent,
            };

            // "flight" for flights and "eat" for eating.
            bool Has(string word) => words.Any(q => q.StartsWith(word.TrimEnd('s'), StringComparison.Ordinal) || word == q + "ing");
            bool Shares(string text) => RowSearch.Words(Punctuation().Replace(text, " ")).Any(w => w.Length > 3 && Has(w));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Words that ask for an amount without saying what of.</summary>
    private static readonly HashSet<string> PlainWords = [.. """
        a all altogether an and any are at average be been big biggest bill bills buy by can common cost costs did do does earn earned end everything expense expenses expensive for from eur euro euros get got have how i in income
        is it joint jointly just largest left lot many me money month monthly most much my normally of often on one our out over own paid pay payment payments per private privately purchase purchases remain
        remained shared show so far spend spending spent summary tell the there three time times to together top total typical typically us usual usually was we were what which with year
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>A category called "Private" or "Shared": in a question that word is the tag.</summary>
    private static bool IsOnlyATag(CategoryNode node) => Same(node.Name.Trim(), Tags.Private) || Same(node.Name.Trim(), Tags.Shared);

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static string? Find(CategoryTree tree, string name)
    {
        var all = tree.Sections.Where(s => s.Id != CategoryTree.Transfers).SelectMany(s => tree.ChildrenAsStored(s.Id)).SelectMany(c => tree.ChildrenAsStored(c.Id).Select(l => (l.Id, Path: $"{c.Name} > {l.Name}", l.Name)).Prepend((c.Id, Path: c.Name, c.Name))).ToList();
        return all.FirstOrDefault(n => Same(n.Path, name)).Id ?? (all.Where(n => Same(n.Name, name)).ToList() is [var only] ? only.Id : null);
    }

    [GeneratedRegex(@"\b(?:will|won't|next|should|can i|can we|could i|could we|afford|better|balance|do (?:i|we) have|compared?|versus|vs|than|(?:more|less) .* or)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsOther();
    // "How many euros" is an amount.
    [GeneratedRegex(@"\bhow (?:often|many(?!\s+(?:euros?|eur|dollars?|usd|pounds?|gbp|kron[aeo]r?|crowns?|sek|nok|dkk|zlot\w*|pln|francs?|chf|cents?)\b))\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsCount();
    [GeneratedRegex(@"\b(?:average|usual|usually|typical|typically|normally|per month|a month|each month|every month|monthly)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsAverage();
    [GeneratedRegex(@"\b(?:biggest|largest|highest|most expensive|the most|top)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsLargest();
    [GeneratedRegex(@"\b(?:trip|holidays?|vacation|weekend|journey|visit|party|wedding|birthday|project|renovation|renovating|travels?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsEvent();
    [GeneratedRegex(@"\b(?:left|leftover|remain(?:s|ed|ing)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsLeft();
    [GeneratedRegex(@"\b(?:shared|(?<!all )together|joint|jointly|common)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsShared();
    [GeneratedRegex(@"\b(?:private|privately|my own|just me|only me)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsPrivate();
    [GeneratedRegex(@"(?<=[\p{Ll}\p{N},] )\p{Lu}[\p{L}\p{N}&]+(?: \p{Lu}[\p{L}\p{N}&]*)*")]
    private static partial Regex ProperNames();
    [GeneratedRegex(@"^(?:January|February|March|April|May|June|July|August|September|October|November|December|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|Q[1-4]|Christmas|Easter|TV|ATM|(?:Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sept?|Oct|Nov|Dec|EUR|USD|GBP|SEK|NOK|DKK|PLN|CHF)$)", RegexOptions.IgnoreCase)]
    private static partial Regex NotAName();
    [GeneratedRegex(@"\b(?:all|any|everything|general|total|spending|none)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsEverything();
    [GeneratedRegex(@"\b(?:earn(?:s|ed|ings)?|income|salary|salaries|wages?|receiv\w*|c[ao]me in|coming in|(?:get|got) (?:paid|money)|(?:pay|pays|paid) (?:me|us))\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsIn();
    [GeneratedRegex(@"\b(?:invest\w*|save|saved|saving|(?:put|set) (?:aside|away))\b", RegexOptions.IgnoreCase)]
    private static partial Regex IsInvesting();
    [GeneratedRegex(@"[^\p{L}\p{N}&+]+")]
    private static partial Regex Punctuation();
    [GeneratedRegex(@"\{[^{}]*\}", RegexOptions.Singleline)]
    private static partial Regex JsonObject();
}
