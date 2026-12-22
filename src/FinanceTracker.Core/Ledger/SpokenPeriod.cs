using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceTracker.Ledger;

/// <summary>
/// The days a question is about, such as "last month" or "from March to May 2025". Worked out here and not by a model: dates have one right
/// answer, and small models get them wrong.
/// </summary>
/// <param name="Label">For the user, who sees how the question was understood.</param>
public sealed partial record SpokenPeriod(DateOnly From, DateOnly To, string Label)
{
    private const string Months = "jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?";
    private const string Year = @"(?:19|20)\d\d";
    // "Spent from November" goes on until today. "Expenses from November" are those of that month.
    private const string FromThen = @"(?<!\b(?:purchases?|payments?|expenses?|spending|costs?|bills?|transactions?|receipts?|salary|salaries|wages?|income|earnings|refunds?|money|everything|anything|things|ones?)\s+)from\b";
    private const string Since = $@"(?:\bsince\b|\b{FromThen})";
    // Not with another end, which is a period of its own and may be one that isn't read here.
    private const string UntilNow = @"(?:\s+(?:to|until|till)\s+(?:today|now)\b|\s+onwards?\b|(?!\s*(?:(?:to|until|till|through)\b|[-–]|,?\s*\d)))";
    private const string Month = $@"(?:(?:in|of|last|this|early|late)\s+)*(?<m>{Months})\b(?:\s*,?\s*(?:of\s+)?(?<y>{Year}))?";

    /// <summary>The periods in a question, in the order they are named. None means that it doesn't say.</summary>
    public static IReadOnlyList<SpokenPeriod> Find(string question, DateOnly today) => Read(question, today).Periods;

    /// <summary>The question without its words about time.</summary>
    public static string Without(string question, DateOnly today) => Read(question, today).Others.Replace('#', ' ');

    /// <summary>
    /// Whether what was read is only one end of the time meant, or a piece of a date: "before June", which isn't a period, "5-10 May" or "14.03.2025".
    /// </summary>
    public static bool IsOpen(string question, DateOnly today) => Read(question, today).Others is var others && (OpenRead().IsMatch(others) || PieceRead().IsMatch(others));

    /// <summary>Whether the time in it is a season, as in "the summer trip".</summary>
    public static bool IsSeason(string question, DateOnly today) => Find(question, today) is [{ Label: var label }] && Season().IsMatch(label);

    /// <summary>Whether it says something about time that isn't read here, such as "in the first quarter" or "the first week of May". A month in "per month" is no such thing.</summary>
    public static bool HasUnread(string question, DateOnly today) => TimeWord().IsMatch(OfRead().Replace(Read(question, today).Others, ""));

    private static (IReadOnlyList<SpokenPeriod> Periods, string Others) Read(string question, DateOnly today)
    {
        var (found, text) = (new List<(int At, SpokenPeriod Period)>(), question.ToLowerInvariant());
        // Each pattern takes its words away from those after it, so the longer ones come first.
        void Take(Regex pattern, Func<Match, SpokenPeriod?> read) => text = pattern.Replace(text, m =>
        {
            if (read(m) is not { } period)
                return m.Value;
            found.Add((m.Index, period));
            return new string('#', m.Length);
        });

        var thisMonth = YearMonth.Of(today);
        SpokenPeriod? Over(YearMonth from, YearMonth to) => to.CompareTo(from) < 0 ? null : new(First(from), Last(to), from == to ? from.Label : $"{from.Label} to {to.Label}");
        // A month without a year is the last one there was.
        YearMonth MonthOf(Match m, string month, string year, int? otherYear = null)
        {
            var number = Array.FindIndex(ShortNames, n => m.Groups[month].Value.StartsWith(n, StringComparison.Ordinal)) + 1;
            return m.Groups[year].Success ? new(Number(m.Groups[year]), number)
                : new(otherYear ?? (number > today.Month ? today.Year - 1 : today.Year), number);
        }
        DateOnly? Day(Match m)
        {
            var month = MonthOf(m, "m", "y");
            var day = Number(m.Groups["d"]);
            return day is >= 1 && day <= DateTime.DaysInMonth(month.Year, month.Month) ? new DateOnly(month.Year, month.Month, day) : null;
        }

        Take(MonthToMonth(), m =>
        {
            // "January and March" is two months, and not February too.
            if (m.Groups["and"].Success && !m.Groups["between"].Success)
                return null;
            var to = MonthOf(m, "m2", "y2");
            // From March 2025 to May is all in that year, unless it goes past December.
            if (m.Groups["y"].Success && !m.Groups["y2"].Success)
                to = new YearMonth(Number(m.Groups["y"]), to.Month) is var same && same.Month < MonthOf(m, "m", "y").Month ? same.Add(12) : same;
            var from = MonthOf(m, "m", "y", to.Year);
            return Over(to.CompareTo(from) < 0 && !m.Groups["y"].Success ? from.Add(-12) : from, to);
        });
        Take(YearToYear(), m => Between(new(Number(m.Groups["y"]), 1, 1), new(Number(m.Groups["y2"]), 12, 31)));
        Take(SinceDay(), m => Day(m) is { } day && day <= today ? new(day, today, $"since {day:d MMMM yyyy}") : null);
        Take(SinceMonth(), m => MonthOf(m, "m", "y") is var from && from.CompareTo(thisMonth) <= 0 ? new(First(from), today, $"since {from.Label}") : null);
        Take(SinceYear(), m => Number(m.Groups["y"]) <= today.Year ? new(new(Number(m.Groups["y"]), 1, 1), today, $"since {m.Groups["y"].Value}") : null);
        Take(DayMonth(), m => Day(m) is { } day ? One(day) : null);
        Take(MonthDay(), m => Day(m) is { } day ? One(day) : null);
        // Last December, said in December, is the one before.
        Take(OneMonth(), m => MonthOf(m, "m", "y") is var month && m.Groups["last"].Success && !m.Groups["y"].Success && month == thisMonth ? Over(month.Add(-12), month.Add(-12)) : Over(month, month));
        Take(LastSome(), m =>
        {
            var count = Count(m.Groups["n"].Value);
            return count is < 1 or > 1000 ? null : m.Groups["unit"].Value switch
            {
                "day" => new(today.AddDays(1 - count), today, count == 1 ? "today" : $"the last {count} days"),
                "week" => new(today.AddDays(1 - 7 * count), today, $"the last {count} weeks"),
                // Whole ones, without the one that isn't over.
                "month" => Over(thisMonth.Add(-count), thisMonth.Add(-1)),
                _ => new(today.AddYears(-count).AddDays(1), today, count == 1 ? "the last 12 months" : $"the last {count} years"),
            };
        });
        Take(Quarter(), m =>
        {
            var number = m.Groups["q"].Success ? Number(m.Groups["q"]) : Count(m.Groups["n"].Value);
            var year = m.Groups["y"].Success ? Number(m.Groups["y"]) : new DateOnly(today.Year, number * 3 - 2, 1) > today ? today.Year - 1 : today.Year;
            return Over(new(year, number * 3 - 2), new(year, number * 3));
        });
        Take(Half(), m => (m.Groups["y"].Success ? Number(m.Groups["y"]) : today.Year) is var year && m.Groups["h"].Value == "first" ? Over(new(year, 1), new(year, 6)) : Over(new(year, 7), new(year, 12)));
        Take(Season(), m =>
        {
            var start = m.Groups["s"].Value switch { "spring" => 3, "summer" => 6, "winter" => 12, _ => 9 };
            var year = m.Groups["y"].Success ? Number(m.Groups["y"]) : new DateOnly(today.Year, start, 1) > today ? today.Year - 1 : today.Year;
            // Last winter, said in December, is the one before.
            if (m.Groups["last"].Success && !m.Groups["y"].Success && new DateOnly(year, start, 1).AddMonths(3) > today)
                year--;
            return Over(new(year, start), new YearMonth(year, start).Add(2)) is { } season ? season with { Label = $"{m.Groups["s"].Value} {year}" } : null;
        });
        Take(ThisOrLast(), m => (m.Groups["which"].Value is "last" or "previous", m.Groups["unit"].Value) switch
        {
            (var isLast, "month") => thisMonth.Add(isLast ? -1 : 0) is var month ? Over(month, month) : null,
            (var isLast, "year") => WholeYear(today.Year - (isLast ? 1 : 0)),
            (var isLast, "quarter") => new YearMonth(today.Year, (today.Month - 1) / 3 * 3 + 1).Add(isLast ? -3 : 0) is var start ? Over(start, start.Add(2)) : null,
            (var isLast, "week") => today.AddDays(-((int)today.DayOfWeek + 6) % 7 - (isLast ? 7 : 0)) is var monday ? Between(monday, monday.AddDays(6)) : null,
            (var isLast, _) => today.AddDays(-((int)today.DayOfWeek + 1) % 7 - (IsWeekend(today) ? isLast ? 7 : 0 : isLast ? 0 : -7)) is var saturday ? Between(saturday, saturday.AddDays(1)) : null,
        });
        Take(NearDay(), m => One(m.Value == "today" ? today : today.AddDays(-1)));
        Take(OneYear(), m => WholeYear(Number(m.Groups["y"])));
        // Since last summer, or last month.
        if (SinceRead().Match(text) is { Success: true } since && found is [var start] && start.Period.From <= today)
        {
            found[0] = (start.At, new(start.Period.From, today, $"since {start.Period.Label}"));
            text = text.Remove(since.Index, since.Length).Insert(since.Index, new string('#', since.Length));
        }
        return (found.OrderBy(f => f.At).Select(f => f.Period).Distinct().ToList(), text);
    }

    private static bool IsWeekend(DateOnly day) => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    private static readonly string[] ShortNames = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    private static readonly string[] Numbers = ["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    private static readonly string[] Ordinals = ["", "first", "second", "third", "fourth"];

    private static int Number(Group digits) => int.Parse(digits.Value, CultureInfo.InvariantCulture);

    private static int Count(string word) => word switch
    {
        "" => 1,
        "couple of" => 2,
        "few" => 3,
        "last" => 4,
        _ => int.TryParse(word, CultureInfo.InvariantCulture, out var n) ? n : Math.Max(Array.IndexOf(Numbers, word), Array.IndexOf(Ordinals, word)),
    };

    private static DateOnly First(YearMonth month) => new(month.Year, month.Month, 1);
    private static DateOnly Last(YearMonth month) => First(month).AddMonths(1).AddDays(-1);
    private static SpokenPeriod WholeYear(int year) => new(new(year, 1, 1), new(year, 12, 31), year.ToString(CultureInfo.InvariantCulture));
    private static SpokenPeriod One(DateOnly day) => new(day, day, day.ToString("d MMM yyyy", CultureInfo.InvariantCulture));
    private static SpokenPeriod? Between(DateOnly from, DateOnly to) => to < from ? null : new(from, to, $"{from.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} to {to.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}");

    [GeneratedRegex($@"\b(?:from|(?<between>between))?\s*(?<m>{Months})\b(?:\s+(?<y>{Year}))?\s*(?:to|until|till|through|(?<and>and)|-|–)\s*(?<m2>{Months})\b(?:\s+(?<y2>{Year}))?")]
    private static partial Regex MonthToMonth();
    [GeneratedRegex($@"\b(?:from|between)\s+(?<y>{Year})\s+(?:to|until|till|and)\s+(?<y2>{Year})\b")]
    private static partial Regex YearToYear();
    [GeneratedRegex($@"\b(?:since|from)\s+(?:the\s+)?(?:(?<d>\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+)?(?<m>{Months})\b|(?<m>{Months})\s+(?:the\s+)?(?<d>\d{{1,2}})(?:st|nd|rd|th)?\b)(?:\s*,?\s*(?<y>{Year}))?")]
    private static partial Regex SinceDay();
    [GeneratedRegex(@"(?<!\b(?:per|an?|each|every|one|usual|average|normal|typical)\s+)\b(?:quarters?|half|decade|weeks?|months?|years?|weekends?|days?|(?:mon|tues|wednes|thurs|fri|satur|sun)days?|christmas|easter|ago|recently|lately|earlier)\b")]
    private static partial Regex TimeWord();
    // What was read has become a row of #.
    [GeneratedRegex($@"{Since}\s+(?:the\s+)?(?>#+){UntilNow}")]
    private static partial Regex SinceRead();
    [GeneratedRegex($@"\b(?:before|after|until|till|by|up to|starting(?:\s+from)?|beginning|{FromThen})\s+(?:the\s+)?#")]
    private static partial Regex OpenRead();
    // A number next to it, with what joins two days or the parts of a date.
    [GeneratedRegex(@"\d(?:st|nd|rd|th)?\s*(?:[-–/.&]|\b(?:to|and|or|until|till|through)\b)\s*(?:the\s+)?#|#\s*(?:[-–/.&]|\b(?:to|and|or|until|till|through)\b)\s*(?:the\s+)?\d")]
    private static partial Regex PieceRead();
    // "The month of May" and "the year 2025" are no more than what was read.
    [GeneratedRegex(@"\b(?:month|year)\s+(?=#)")]
    private static partial Regex OfRead();
    [GeneratedRegex($@"{Since}\s+{Month}{UntilNow}")]
    private static partial Regex SinceMonth();
    [GeneratedRegex($@"{Since}\s+(?<y>{Year})\b{UntilNow}")]
    private static partial Regex SinceYear();
    [GeneratedRegex($@"\b(?:on\s+)?(?:the\s+)?(?<d>\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+)?{Month}")]
    private static partial Regex DayMonth();
    [GeneratedRegex($@"\b(?:on\s+)?(?<m>{Months})\s+(?:the\s+)?(?<d>\d{{1,2}})(?:st|nd|rd|th)?\b(?!\d)(?:\s*,?\s*(?<y>{Year}))?")]
    private static partial Regex MonthDay();
    // "may" and "march" are other words too.
    [GeneratedRegex($@"\b(?!may\s+(?:i|we|be|have|you)\b)(?!mar(?:ch)?\s+(?:to|into)\b)(?:(?<last>last)\s+)?{Month}")]
    private static partial Regex OneMonth();
    [GeneratedRegex(@"\b(?:the\s+)?(?:last|past|previous)\s+(?<n>\d{1,3}|couple of|few|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s+(?<unit>day|week|month|year)s?\b|\b(?:the\s+)?past\s+(?<n>)(?<unit>day|week|month|year)\b")]
    private static partial Regex LastSome();
    [GeneratedRegex($@"\b(?:q(?<q>[1-4])|(?:the\s+)?(?<n>first|second|third|fourth|last)\s+quarter\s+(?:of\s+)?(?=(?:this|{Year})))\b\s*(?:of\s+)?(?:(?<y>{Year})|this\s+year)?")]
    private static partial Regex Quarter();
    [GeneratedRegex($@"\b(?:the\s+)?(?<h>first|second)\s+half\s+(?:of\s+)?(?:(?<y>{Year})|(?:this|the)\s+year)\b")]
    private static partial Regex Half();
    [GeneratedRegex($@"\b(?:in\s+|during\s+|over\s+)?(?:the\s+|this\s+|(?<last>last\s+))?(?<s>spring|summer|autumn|fall|winter)\b(?:\s+(?:of\s+)?(?<y>{Year}))?")]
    private static partial Regex Season();
    [GeneratedRegex(@"\b(?<which>this|last|previous|the current|current)\s+(?<unit>month|year|quarter|weekend|week)\b")]
    private static partial Regex ThisOrLast();
    [GeneratedRegex(@"\b(?:today|yesterday)\b")]
    private static partial Regex NearDay();
    [GeneratedRegex($@"\b(?<y>{Year})\b")]
    private static partial Regex OneYear();
}
