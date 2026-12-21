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

    // No rates come out on weekends and holidays. Longer than this without one, and the currency isn't quoted any more or the file is old.
    private const int MostDaysBefore = 7;

    // Some 2 MB today.
    private const long LargestFile = 50_000_000;

    private readonly Dictionary<(string Currency, DateOnly Date), decimal> _rates;

    public DateOnly First { get; }
    public DateOnly Last { get; }

    private EcbRates(Dictionary<(string, DateOnly), decimal> rates)
    {
        _rates = rates;
        (First, Last) = (rates.Keys.Min(k => k.Item2), rates.Keys.Max(k => k.Item2));
    }

    /// <summary>The rate of a day, or the last one published before it.</summary>
    public EuroRate? Find(string currency, DateOnly date)
    {
        for (var day = date; day >= date.AddDays(-MostDaysBefore); day = day.AddDays(-1))
            if (_rates.TryGetValue((currency, day), out var rate))
                return new EuroRate(rate, day);
        return null;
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
