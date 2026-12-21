using FinanceTracker.Reporting;

namespace FinanceTracker.Tests;

public class ProblemEmailTests
{
    private const string Top = "Offworld Budget 1.0\nWindows 10.0.26100\nGraphics: Example\nStarted 2026-12-21 10:00:00 +02:00";

    [Fact]
    public void A_short_report_is_in_the_email_as_it_is()
    {
        var body = Body("I pressed Undo & it \"closed\"", $"== This run ==\r\n{Top}\r\n10:00:01 Page Rules");

        Assert.Equal($"I pressed Undo & it \"closed\"\n\n== This run ==\n{Top}\n10:00:01 Page Rules", body);
    }

    [Fact]
    public void A_long_report_keeps_the_versions_the_last_steps_and_the_error()
    {
        var body = Body("It closed", $"== The run that closed unexpectedly ==\n{Top}\n{Steps(100)}\n{Error(20)}\n\n== This run ==\n{Top}\n10:20:00 Page Home\n\n== What Windows noted about the last crash ==\nModule example.dll");

        Assert.StartsWith($"It closed\n\n== The run that closed unexpectedly ==\n{Top}\n…\n", body);
        Assert.Contains("Click Button99\n10:10:00 Error System.InvalidOperationException 0x80131509\n    at Example.Page.Step0", body);
        Assert.Contains("Example.Page.Step4", body);
        Assert.DoesNotContain("Example.Page.Step5", body);
        Assert.DoesNotContain("Click Button0\n", body);
        Assert.DoesNotContain("Page Home", body);
        Assert.EndsWith($"Module example.dll\n\n{ProblemEmail.PasteLine}", body);
    }

    [Fact]
    public void This_run_stays_when_it_is_the_only_one()
    {
        var body = Body("", $"== This run ==\n{Top}\n{Steps(100)}");

        Assert.StartsWith($"== This run ==\n{Top}\n…\n", body);
        Assert.Contains("Click Button99", body);
    }

    [Fact]
    public void An_error_keeps_its_type_and_place_beside_a_long_description()
    {
        var body = Body(new string('a', 1400), $"== The run that closed unexpectedly ==\n{Top}\n{Steps(100)}\n{Error(20)}\n{Steps(3)}");

        Assert.Contains($"\n{Top}\n", body);
        Assert.Contains("Error System.InvalidOperationException 0x80131509\n    at Example.Page.Step0", body);
        Assert.Contains("Click Button2\n", body);
    }

    [Fact]
    public void An_error_with_long_names_loses_its_last_places_first()
    {
        var error = "10:10:00 Error System.InvalidOperationException 0x80131509\n"
            + string.Join('\n', Enumerable.Range(0, 9).Select(i => $"    at {new string('N', 250)}.Step{i} +0x1F"));

        var body = Body("", $"== This run ==\n{Top}\n{Steps(100)}\n{error}\n{Steps(100)}");

        Assert.Contains("0x80131509\n    at N", body);
        Assert.Contains(".Step0", body);
        Assert.DoesNotContain(".Step4", body);
        Assert.Contains("Click Button99\n", body);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("ä")]
    [InlineData("😀")]
    [InlineData("line\r")]
    public void A_very_long_text_is_cut_between_characters_and_leaves_the_versions(string word)
    {
        var what = string.Concat(Enumerable.Repeat(word, 100_000));

        var body = Body(what, $"== This run ==\n{Top}\n{Steps(100)}");

        Assert.StartsWith(word.TrimEnd('\r'), body);
        Assert.Contains($"…\n\n== This run ==\n{Top}\n", body);
        Assert.EndsWith(ProblemEmail.PasteLine, body);
        Assert.DoesNotContain('\uFFFD', body);
    }

    [Fact]
    public void A_note_above_the_only_run_does_not_take_the_run_out()
    {
        var body = Body("", $"My note\n\n== This run ==\n{Top}\n{Steps(100)}");

        Assert.StartsWith($"My note\n\n== This run ==\n{Top}\n…\n", body);
        Assert.Contains("Click Button99", body);
    }

    [Fact]
    public void A_report_the_user_emptied_or_rewrote_still_makes_an_email()
    {
        Assert.Equal("", Body("", ""));
        Assert.StartsWith("my own words\nmy own words", Body("", string.Join('\n', Enumerable.Repeat("my own words", 500))));
        Assert.StartsWith("aaa", Body("", new string('a', 5000)));
        Assert.EndsWith(ProblemEmail.PasteLine, Body("", $"== {new string('a', 5000)}\nStarted\nStarted {new string('b', 5000)}"));
    }

    private static string Steps(int count) => string.Join('\n', Enumerable.Range(0, count).Select(i => $"10:00:{i % 60:00} Click Button{i}"));

    private static string Error(int frames) => "10:10:00 Error System.InvalidOperationException 0x80131509\n"
        + string.Join('\n', Enumerable.Range(0, frames).Select(i => $"    at Example.Page.Step{i} +0x1F Page.cs:{i}"));

    private static string Body(string what, string report)
    {
        const string start = "mailto:someone@example.com?subject=A%20problem&body=";
        var link = ProblemEmail.Link("someone@example.com", "A problem", what, report);
        Assert.True(link.Length <= ProblemEmail.Room);
        Assert.StartsWith(start, link);
        Assert.True(Uri.TryCreate(link, UriKind.Absolute, out _));
        return Uri.UnescapeDataString(link[start.Length..]).Replace("\r\n", "\n");
    }
}
