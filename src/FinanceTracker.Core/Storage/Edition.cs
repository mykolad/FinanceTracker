using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceTracker.Storage;

/// <summary>
/// Which data a file in the sync folder belongs to. Everything before the first reset is the <see cref="First"/>. A reset, or going back to a snapshot,
/// begins a new one, and then no device takes in a file of an earlier one any more, whenever it arrives. So a device that was off or locked meanwhile
/// can't bring back what was deleted.
///
/// It is a text such as "000002.reset.1f2e3d4c", and the last one in the alphabet counts. So two devices that each begin one before they hear of each other
/// settle on the same.
/// </summary>
internal static partial class Edition
{
    public const string First = "";

    public static string After(string edition, bool isReset) =>
        string.Create(CultureInfo.InvariantCulture, $"{NumberOf(edition) + 1:D6}.{(isReset ? "reset" : "restore")}.{Guid.NewGuid().ToString("N")[..8]}");

    private static int NumberOf(string edition) => edition == First ? 0 : int.Parse(edition.AsSpan(0, 6), CultureInfo.InvariantCulture);

    public static bool IsReset(string edition) => edition.Contains(".reset.", StringComparison.Ordinal);

    public static bool IsAfter(string edition, string other) => string.CompareOrdinal(edition, other) > 0;

    /// <summary>It becomes part of a file's name, so nothing else may pass.</summary>
    public static bool IsValid(string edition) => edition == First || Whole().IsMatch(edition);

    /// <summary>What a file's name says. OneDrive can have added something at its end. Enough to leave a file alone or remove it, but what counts is what the file itself says.</summary>
    public static string Of(string file) => InName().Match(Path.GetFileName(file)) is { Success: true } match ? match.Groups[1].Value : First;

    [GeneratedRegex(@"^[0-9]{6}\.(reset|restore)\.[0-9a-f]{8}\z")]
    private static partial Regex Whole();

    [GeneratedRegex(@"^[0-9]+-[0-9a-f]+-([0-9]{6}\.(?:reset|restore)\.[0-9a-f]{8})")]
    private static partial Regex InName();
}
