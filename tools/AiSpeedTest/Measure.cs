using System.Diagnostics;
using System.Globalization;

namespace AiSpeedTest;

/// <summary>An answer, and how long it was until its first word.</summary>
internal sealed record Answer(string Text, TimeSpan First, string Tokens = "");

internal static class Measure
{
    /// <summary>A line for the table at the end begins with this.</summary>
    public const string Result = "RESULT|";

    /// <summary>The models and everything else of this test. Not the app's folder.</summary>
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Offworld Budget speed test");

    // An answer that never comes, as native code can hang.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    /// <summary>Asks everything one after another. The first question comes once more at the end: it has to get the same answer.</summary>
    public static async Task RunAsync(string way, Questions questions, Func<Task> warmUp, Func<string, Task<Answer>> ask)
    {
        try
        {
            await InTimeAsync(way, async () => { await warmUp(); return 0; });
            var times = new List<(double Whole, double First)>();
            var right = 0;
            Answer? first = null;
            foreach (var (name, prompt, tx, category) in questions.All)
            {
                var clock = Stopwatch.StartNew();
                var answer = await InTimeAsync(way, () => ask(prompt));
                var seconds = clock.Elapsed.TotalSeconds;
                first ??= answer;
                times.Add((seconds, answer.First.TotalSeconds));
                var found = questions.Category(answer.Text, tx);
                right += found == category ? 1 : 0;
                Console.WriteLine($"  {Text(seconds),5} s (first word {Text(answer.First.TotalSeconds),4} s)  {name} -> {questions.Name(found)}{(found == category ? "" : "  (expected " + questions.Name(category) + ")")}{answer.Tokens}");
                if (found is null)
                    Console.WriteLine($"          The model said: {(answer.Text.Length > 200 ? answer.Text[..200] : answer.Text).ReplaceLineEndings(" ")}");
            }
            var again = await InTimeAsync(way, () => ask(questions.All[0].Prompt));
            Console.WriteLine($"{Result}{way}|{Text(Median(times.Select(t => t.Whole)))} s|{Text(Median(times.Select(t => t.First)))} s|{right} of {times.Count}|{(again.Text == first!.Text ? "yes" : "NO")}");
        }
        catch (Exception ex)
        {
            Failed(way, ex.Message);
        }
    }

    /// <summary>Added to a way's name when the graphics card can't run the model.</summary>
    public const string OnProcessor = " (on the processor)";

    public static void Failed(string way, string why) => Console.WriteLine($"{Result}{way}|failed: {Short(why).Replace('|', '/')}");

    /// <summary>Without the pages of code that native errors come with.</summary>
    public static string Short(string message)
    {
        var line = message.ReplaceLineEndings(" ");
        return line.Length > 400 ? line[..400] + "…" : line;
    }

    /// <summary>Shows how far a download is, on one line.</summary>
    public static Action<double> Progress(string what)
    {
        var shown = -1;
        return percent =>
        {
            if ((int)percent == shown)
                return;
            shown = (int)percent;
            Console.Write($"\r  {what}: {shown}%   {(shown >= 100 ? "\n" : "")}");
        };
    }

    private static async Task<T> InTimeAsync<T>(string way, Func<Task<T>> work)
    {
        // Not a cancellation: what hangs in native code doesn't listen to one.
        using var timer = new Timer(_ =>
        {
            Failed(way, $"no answer in {Limit.TotalMinutes:0} minutes");
            Environment.Exit(1);
        }, null, Limit, Timeout.InfiniteTimeSpan);
        return await Task.Run(work);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
    }

    private static string Text(double seconds) => seconds.ToString("0.0", CultureInfo.InvariantCulture);
}
