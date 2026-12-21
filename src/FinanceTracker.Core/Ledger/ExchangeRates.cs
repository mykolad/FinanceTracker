using System.Globalization;
using System.IO.Compression;

namespace FinanceTracker.Ledger;

/// <summary>What an amount in another currency counts as in the totals.</summary>
/// <param name="Amount">All of the transaction, signed as it is.</param>
/// <param name="Published">Whose day's rate of the European Central Bank it was, or null when the statement itself said the amount.</param>
public sealed record Conversion(string Currency, decimal Amount, DateOnly? Published);

/// <summary>One currency's rate: how much of it a euro was.</summary>
/// <param name="Published">The day it is of. On a weekend that is the Friday before.</param>
public sealed record EuroRate(decimal PerEuro, DateOnly Published)
{
    public static EuroRate? Parse(string? stored) => stored?.Split(' ') is [var number, var day]
        && decimal.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) && rate > 0
        && DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? new(rate, date) : null;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{PerEuro} {Published:yyyy-MM-dd}");
}

/// <summary>
/// The European Central Bank's file of all its reference rates since 1999, zipped as it is published or the CSV in it.
/// Only the rates that are needed are kept (<see cref="Storage.Workspace.UseRates"/>).
/// </summary>
public sealed class EcbRates
{
    public const string Euro = "EUR";

    /// <summary>The published file. It is fetched only when the user asks for it.</summary>
    public const string Address = "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-hist.zip";

    // No rates come out on weekends and holidays, which are never this long.
    private const int MostDaysBefore = 7;

    // Some 2 MB today.
    private const long LargestFile = 50_000_000;

    private readonly Dictionary<(string Currency, DateOnly Date), decimal> _rates;
    private readonly HashSet<DateOnly> _days;

    public DateOnly First { get; }
    public DateOnly Last { get; }

    private EcbRates(Dictionary<(string, DateOnly), decimal> rates)
    {
        _rates = rates;
        _days = rates.Keys.Select(k => k.Item2).ToHashSet();
        (First, Last) = (rates.Keys.Min(k => k.Item2), rates.Keys.Max(k => k.Item2));
    }

    /// <summary>
    /// The rate of a day, or on a weekend or holiday the last one before it. Null when that day's own isn't in the file: the file is older,
    /// or the currency isn't quoted any more. So whichever file a rate is from, a day's is always the same.
    /// </summary>
    public EuroRate? Find(string currency, DateOnly date)
    {
        for (var day = date; day >= date.AddDays(-MostDaysBefore); day = day.AddDays(-1))
            if (_rates.TryGetValue((currency, day), out var rate))
                return new EuroRate(rate, day);
            else if (_days.Contains(day) || (day > Last && IsPublishingDay(day)))
                return null;
        return null;
    }

    // Monday to Friday, except on the six holidays of the euro's payment system. Needed only for days the file doesn't reach.
    private static bool IsPublishingDay(DateOnly day)
    {
        var easter = EasterSunday(day.Year);
        return day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && (day.Month, day.Day) is not ((1, 1) or (5, 1) or (12, 25) or (12, 26))
            && day != easter.AddDays(-2) && day != easter.AddDays(1);
    }

    // The usual way to work it out for the Gregorian calendar.
    internal static DateOnly EasterSunday(int year)
    {
        var (a, b, c) = (year % 19, year / 100, year % 100);
        var h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30;
        var l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7;
        var n = h + l - 7 * ((a + 11 * h + 22 * l) / 451) + 114;
        return new DateOnly(year, n / 31, n % 31 + 1);
    }

    /// <exception cref="InvalidDataException">It isn't that file.</exception>
    public static EcbRates Read(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    /// <param name="file">Has to be one that can go back to its start.</param>
    /// <exception cref="InvalidDataException">It isn't that file.</exception>
    public static EcbRates Read(Stream file)
    {
        var isZip = file.ReadByte() == 'P' && file.ReadByte() == 'K';
        file.Position = 0;
        if (!isZip)
            return Read(new StreamReader(file), file.Length);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("No CSV file in it.");
        using var content = entry.Open();
        return Read(new StreamReader(content), entry.Length);
    }

    private static EcbRates Read(TextReader reader, long length)
    {
        if (length > LargestFile)
            throw new InvalidDataException("Too large.");
        var currencies = (reader.ReadLine() ?? "").TrimStart('\uFEFF').Split(',').Select(c => c.Trim()).ToArray();
        if (currencies[0] != "Date" || !currencies.Contains("USD"))
            throw new InvalidDataException("No list of currencies in it.");
        var rates = new Dictionary<(string, DateOnly), decimal>();
        while (reader.ReadLine() is { } line)
        {
            var cells = line.Split(',');
            if (!DateOnly.TryParseExact(cells[0].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            for (var i = 1; i < Math.Min(cells.Length, currencies.Length); i++)
                // "N/A" where the currency wasn't quoted.
                if (currencies[i] != "" && decimal.TryParse(cells[i], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var rate) && rate > 0)
                    rates[(currencies[i], date)] = rate;
        }
        return rates.Count == 0 ? throw new InvalidDataException("No rates in it.") : new EcbRates(rates);
    }
}
