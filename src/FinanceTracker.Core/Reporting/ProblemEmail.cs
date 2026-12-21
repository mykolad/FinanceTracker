using System.Text;

namespace FinanceTracker.Reporting;

/// <summary>
/// The link that opens an email with a report in it. A link has little room, and what is over it can get lost on the
/// way without an error, so a long report is shortened to what says most about the problem: the versions, the last
/// error and the last steps. The whole of it is on the clipboard then, and the email says so.
/// </summary>
public static class ProblemEmail
{
    /// <summary>How long the link may be. Windows and email apps commonly stop a little above 2,000 characters.</summary>
    internal const int Room = 2000;

    internal const string PasteLine = "(Shortened to fit. Press Ctrl+V to add the whole report.)";

    // What the user's own words get at least, counted as they are in the link.
    private const int RoomForWords = 700;
    private const int FramesKept = 5;
    private const string Gap = "…";

    /// <param name="what">What the user wrote.</param>
    /// <param name="report">The report from <see cref="RunLog.Report"/>, which the user may have changed.</param>
    public static string Link(string address, string subject, string what, string report)
    {
        var start = $"mailto:{address}?subject={Uri.EscapeDataString(subject)}&body=";
        what = Clean(what);
        report = Clean(report);
        var body = Join(what, report);
        if (start.Length + Length(body) > Room)
            body = Join(Shorten(what, report, Room - start.Length - Length("\n\n" + PasteLine)), PasteLine);
        return start + Escape(body);
    }

    private static string Shorten(string what, string report, int room)
    {
        // What the user wrote above the report is their words too.
        var lines = report.Split('\n').ToList();
        var heading = lines.FindIndex(IsHeading);
        what = Join(what, string.Join('\n', heading < 0 ? lines : lines[..heading]).Trim());
        lines = heading < 0 ? [] : WithoutCurrentRun(lines[heading..]);

        var topLines = lines.FindIndex(l => l.StartsWith("Started ", StringComparison.Ordinal)) + 1;
        var top = string.Join('\n', lines[..topLines]);
        var steps = Steps(lines[topLines..]);

        // A long text gets more than its own part where the report leaves room.
        var all = Join(top, string.Join('\n', steps.Select(s => WithFrames(s, FramesKept))));
        what = Cut(what, Math.Max(RoomForWords, room - Length("\n\n" + all)));
        top = Cut(top, room - Length(what + "\n\n"));
        return Join(what, string.Join('\n', new[] { top }.Where(t => t != "").Concat(Fitting(steps, room - Length(Join(what, top) + "\n\n")))));
    }

    /// <summary>The last error and the last steps, as many as there is room for.</summary>
    private static List<string> Fitting(List<string> steps, int room)
    {
        // There can be one gap before the error and one after it.
        room -= 2 * Length(Gap + "\n");
        if (room <= 0)
            return [];
        var kept = new SortedDictionary<int, string>();

        var error = steps.FindLastIndex(IsError);
        if (error >= 0)
        {
            // The place of the error is the first frame, so the others go before it, and what kind of error it was says
            // something even without a place. Some room is for the steps.
            var most = room * 2 / 3;
            Keep(error, Enumerable.Range(0, FramesKept + 1).Reverse().Select(n => WithFrames(steps[error], n)).FirstOrDefault(t => Length(t + "\n") <= most)
                ?? Cut(steps[error].Split('\n')[0], most));
        }
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            if (i != error && !Keep(i, WithFrames(steps[i], FramesKept)))
                break;
        }

        var result = new List<string>();
        var next = 0;
        foreach (var (i, text) in kept)
        {
            if (i > next)
                result.Add(Gap);
            result.Add(text);
            next = i + 1;
        }
        if (next < steps.Count)
            result.Add(Gap);
        return result;

        bool Keep(int i, string text)
        {
            var length = Length(text + "\n");
            if (length > room)
                return false;
            room -= length;
            kept[i] = text;
            return true;
        }
    }

    /// <summary>One for each step, with the places in the code that belong to an error.</summary>
    private static List<string> Steps(List<string> lines)
    {
        var steps = new List<StringBuilder>();
        foreach (var line in lines)
        {
            if (steps.Count > 0 && (line.StartsWith(RunLog.Frame, StringComparison.Ordinal) || line.StartsWith(RunLog.Cause, StringComparison.Ordinal)))
                steps[^1].Append('\n').Append(line);
            else
                steps.Add(new StringBuilder(line));
        }
        return steps.ConvertAll(s => s.ToString());
    }

    // As RunLog writes it, after the time. Not every error has places in the code.
    private static bool IsError(string step) => (step.Length > 8 && step.AsSpan(8).StartsWith(" Error ", StringComparison.Ordinal)) || step.Contains("\n" + RunLog.Frame, StringComparison.Ordinal);

    /// <summary>An error with only the first places in the code, for each error that led to it too.</summary>
    private static string WithFrames(string step, int count)
    {
        var frames = 0;
        return string.Join('\n', step.Split('\n').Where(l =>
        {
            frames = l.StartsWith(RunLog.Frame, StringComparison.Ordinal) ? frames + 1 : 0;
            return frames <= count;
        }));
    }

    // After a crash, the run the user reports it from says little about it.
    private static List<string> WithoutCurrentRun(List<string> lines)
    {
        var start = lines.IndexOf(RunLog.CurrentHeading);
        var crashed = lines.IndexOf(RunLog.CrashedHeading);
        if (crashed < 0 || start < crashed)
            return lines;
        var end = lines.FindIndex(start + 1, IsHeading);
        return [.. lines[..start], .. end < 0 ? [] : lines[end..]];
    }

    private static bool IsHeading(string line) => line.StartsWith("== ", StringComparison.Ordinal);

    /// <summary>The start of a text, never ending in the middle of a character.</summary>
    private static string Cut(string text, int room)
    {
        if (Length(text) <= room)
            return text;
        room -= Length(Gap);
        var end = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            room -= Length(rune.ToString());
            if (room < 0)
                break;
            end += rune.Utf16SequenceLength;
        }
        return end == 0 ? "" : text[..end] + Gap;
    }

    private static string Clean(string text) => text.ReplaceLineEndings("\n").Trim();

    private static string Join(params string[] parts) => string.Join("\n\n", parts.Where(p => p != ""));

    private static int Length(string text) => Escape(text).Length;

    private static string Escape(string text) => Uri.EscapeDataString(text.Replace("\n", "\r\n", StringComparison.Ordinal));
}
