using System.Text.RegularExpressions;

namespace FinanceTracker.Parsing;

/// <summary>Account numbers as banks write them.</summary>
public static partial class AccountNumber
{
    /// <summary>The number without spaces, or "" when it isn't an IBAN. Only those are the same in every bank's statement.</summary>
    public static string Iban(string? text)
    {
        var number = (text ?? "").Replace(" ", "").ToUpperInvariant();
        return IbanShape().IsMatch(number) ? number : "";
    }

    /// <summary>The bank and the end of the number: all of it is noise in a report, and the end is enough to tell accounts apart.</summary>
    public static string Label(string bank, string number) =>
        string.IsNullOrWhiteSpace(number) ? bank : number.Length <= 8 ? number : $"{bank} …{number[^4..]}";

    [GeneratedRegex("^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$")]
    private static partial Regex IbanShape();
}
