using System.Diagnostics;
using System.Globalization;
using System.Text;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Reporting;

/// <summary>
/// What the app did since it started, for a report about a problem: which pages and buttons, and errors by type and
/// place in the code. Written down as it happens, since nothing can be written any more once native code has crashed.
///
/// The user may send it to the author, so it must never hold anything of theirs: pass <see cref="Note(string)"/> only
/// words from the code, never a name, an amount or what a button says. An error's message is left out for the same
/// reason, as it can quote a bank row or a path.
/// </summary>
public sealed class RunLog
{
    /// <summary>How many of the last lines go into a report.</summary>
    internal const int LinesKept = 120;

    internal const string CrashedHeading = "== The run that closed unexpectedly ==";
    internal const string CurrentHeading = "== This run ==";
    internal const string Frame = "    at ";
    internal const string Cause = "  caused by ";

    private const int FramesKept = 25;

    private const string FileName = "run.log";

    /// <summary>Whether a run is going on, or ended without <see cref="End"/>.</summary>
    public static bool IsOpen(string folder) => File.Exists(Path.Combine(folder, FileName));

    private readonly Lock _lock = new();
    private readonly string _file;
    private readonly string _crashedFile;
    private readonly Func<DateTimeOffset> _now;
    private string? _last;
    private bool _hasEnded;

    /// <summary>Whether the run before this one ended without <see cref="End"/>.</summary>
    public bool HasCrashed { get; }

    /// <param name="about">Versions and the like, one on a line, for the top of a report.</param>
    /// <param name="pcStarted">When Windows started. A run from before that ended with the PC, which is no crash.</param>
    public RunLog(string folder, IEnumerable<string> about, DateTimeOffset pcStarted, Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.Now);
        _file = Path.Combine(folder, FileName);
        _crashedFile = Path.Combine(folder, "crashed-run.log");
        Try(() =>
        {
            if (File.Exists(_file) && File.GetLastWriteTimeUtc(_file) > pcStarted.UtcDateTime)
            {
                File.Move(_file, _crashedFile, overwrite: true);
                return true;
            }
            return false;
        }, out var hasCrashed);
        HasCrashed = hasCrashed;
        var start = $"Started {_now().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}";
        Try(() =>
        {
            File.WriteAllLines(_file, [.. about, start, ""]);
            return true;
        }, out _);
    }

    /// <param name="what">Words from the code only, see the class.</param>
    public void Note(string what)
    {
        lock (_lock)
        {
            // The same again says nothing new, and some things happen many times a second.
            if (what == _last)
                return;
            _last = what;
            Write(what);
        }
    }

    public void Note(Exception error)
    {
        lock (_lock)
        {
            _last = null;
            Write("Error " + Describe(error));
        }
    }

    /// <summary>The app is being closed the normal way.</summary>
    public void End()
    {
        lock (_lock)
        {
            _hasEnded = true;
            Try(() =>
            {
                File.Delete(_file);
                return true;
            }, out _);
        }
    }

    /// <summary>The run that crashed last, unless it was reported, and this one.</summary>
    public string Report()
    {
        lock (_lock)
        {
            var report = new StringBuilder();
            if (Read(_crashedFile) is { } crashed)
                report.AppendLine(CrashedHeading).AppendLine(Shorten(crashed)).AppendLine();
            if (Read(_file) is { } current)
                report.AppendLine(CurrentHeading).AppendLine(Shorten(current));
            return report.ToString().TrimEnd();
        }
    }

    /// <summary>The crash has been reported, so the next report is about something else.</summary>
    public void Forget() => Try(() =>
    {
        File.Delete(_crashedFile);
        return true;
    }, out _);

    /// <summary>The error's type and where in the code it was, without its message.</summary>
    internal static string Describe(Exception error)
    {
        var text = new StringBuilder();
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            text.Append(e == error ? "" : $"\n{Cause}").Append(CultureInfo.InvariantCulture, $"{e.GetType()} 0x{e.HResult:X8}");
            // Three or four frames of .NET's own for every await say nothing and push out those that do.
            foreach (var frame in new StackTrace(e, fNeedFileInfo: true).GetFrames().Where(f => f.GetMethod()?.DeclaringType?.Namespace is not ("System.Runtime.CompilerServices" or "System.Runtime.ExceptionServices")).Take(FramesKept))
            {
                var method = frame.GetMethod();
                text.Append(CultureInfo.InvariantCulture, $"\n{Frame}{method?.DeclaringType?.FullName}.{method?.Name} +0x{frame.GetILOffset():X}");
                // The name only: the folders are those of whoever built it.
                if (frame.GetFileName() is { } file)
                    text.Append(CultureInfo.InvariantCulture, $" {file[(file.LastIndexOfAny(['/', '\\']) + 1)..]}:{frame.GetFileLineNumber()}");
            }
            // The rest of it is from the process with the model.
            if (e is ModelFailedException { Cause: { } cause })
                text.Append($"\n{Cause}").Append(cause);
        }
        return text.ToString();
    }

    private void Write(string what)
    {
        if (_hasEnded)
            return;
        Try(() =>
        {
            File.AppendAllText(_file, $"{_now().ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {what}\n");
            return true;
        }, out _);
    }

    private static string? Read(string file)
    {
        Try(() => File.Exists(file) ? File.ReadAllText(file) : null, out var text);
        return text;
    }

    // The top of it, up to the empty line, and the end.
    private static string Shorten(string text)
    {
        var lines = text.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        var top = lines.TakeWhile(l => l != "").ToList();
        var rest = lines.Skip(top.Count + 1).ToList();
        return string.Join(Environment.NewLine, rest.Count <= LinesKept ? [.. top, .. rest] : [.. top, "…", .. rest.TakeLast(LinesKept)]);
    }

    // Keeping the log must never be what stops the app.
    private static void Try<T>(Func<T> action, out T? result)
    {
        try
        {
            result = action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result = default;
        }
    }
}
