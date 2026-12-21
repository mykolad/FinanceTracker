namespace FinanceTracker.Reporting;

/// <summary>
/// The link that opens an email with a report in it. A link has little room, and what is over it can get lost on the
/// way without an error, so a long report is shortened to what says most about the problem. The whole of it is on the
/// clipboard then, and the email says so.
/// </summary>
public static class ProblemEmail
{
    /// <summary>How long the link may be. Windows and email apps commonly stop a little above 2,000 characters.</summary>
    internal const int Room = 2000;

    internal const string PasteLine = "(Shortened to fit. Press Ctrl+V to add the whole report.)";

    private const string ThisRun = "== This run ==";
    private const string Frame = "    at ";
    private const int FramesKept = 5;

    /// <param name="what">What the user wrote.</param>
    /// <param name="report">The report from <see cref="RunLog.Report"/>, which the user may have changed.</param>
    public static string Link(string address, string subject, string what, string report)
    {
        var start = $"mailto:{address}?subject={Uri.EscapeDataString(subject)}&body=";
        what = Clean(what);
        report = Clean(report);
        if (Fit(what, report) is { } whole)
            return whole;

        var lines = WithFewerFrames(WithoutThisRun([.. report.Split('\n')]));
        // The versions at the top stay, and of the steps the last ones say most.
        var firstStep = lines.FindIndex(l => l.StartsWith("Started ", StringComparison.Ordinal)) + 1;
        var isCut = false;
        while (true)
        {
            if (Fit(what, string.Join('\n', lines), PasteLine) is { } link)
                return link;
            if (!isCut && firstStep < lines.Count)
            {
                lines[firstStep] = "…";
                isCut = true;
            }
            else if (firstStep + 1 < lines.Count)
            {
                lines.RemoveAt(firstStep + 1);
            }
            else
            {
                break;
            }
        }

        // Only what the user wrote is left to shorten, or a top that they made longer.
        var text = Join(what, string.Join('\n', lines));
        while (true)
        {
            text = text[..^(char.IsLowSurrogate(text[^1]) && text.Length > 1 ? 2 : 1)];
            if (Fit(text + "…", PasteLine) is { } link)
                return link;
        }

        string? Fit(params string[] parts)
        {
            var link = start + Uri.EscapeDataString(Join(parts).Replace("\n", "\r\n", StringComparison.Ordinal));
            return link.Length <= Room ? link : null;
        }
    }

    private static string Clean(string text) => text.ReplaceLineEndings("\n").Trim();

    private static string Join(params string[] parts) => string.Join("\n\n", parts.Where(p => p != ""));

    // After a crash, the run the user reports it from says little about it.
    private static List<string> WithoutThisRun(List<string> lines)
    {
        var start = lines.IndexOf(ThisRun);
        if (start <= 0)
            return lines;
        var end = lines.FindIndex(start + 1, IsHeading);
        return [.. lines[..start], .. end < 0 ? [] : lines[end..]];
    }

    private static bool IsHeading(string line) => line.StartsWith("== ", StringComparison.Ordinal);

    private static List<string> WithFewerFrames(List<string> lines)
    {
        var frames = 0;
        return lines.FindAll(l =>
        {
            frames = l.StartsWith(Frame, StringComparison.Ordinal) ? frames + 1 : 0;
            return frames <= FramesKept;
        });
    }
}
