using FinanceTracker.Reporting;

namespace FinanceTracker.Tests;

/// <summary>What goes into a report about a problem, and when a run counts as crashed.</summary>
public sealed class RunLogTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("run-log").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private RunLog Start(DateTimeOffset? pcStarted = null) => new(_folder, ["Offworld Budget 1.0"], pcStarted ?? DateTimeOffset.Now.AddDays(-1));

    [Fact]
    public void A_run_that_was_not_ended_counts_as_crashed()
    {
        Assert.False(Start().HasCrashed);
        Start().Note("Page categories");
        var next = Start();
        Assert.True(next.HasCrashed);
        Assert.Contains("Page categories", next.Report());
    }

    [Fact]
    public void A_run_that_was_closed_did_not_crash_whatever_is_noted_after()
    {
        var log = Start();
        Assert.True(RunLog.IsOpen(_folder));
        log.End();
        log.Note("Page review");
        Assert.False(RunLog.IsOpen(_folder));
        Assert.False(Start().HasCrashed);
    }

    [Fact]
    public void A_run_that_ended_with_the_PC_did_not_crash()
    {
        Start().Note("Page review");
        Assert.False(Start(pcStarted: DateTimeOffset.Now.AddMinutes(1)).HasCrashed);
    }

    [Fact]
    public void A_crash_stays_in_the_report_until_it_is_reported()
    {
        Start().Note("Page categories");
        Start().End();
        var log = Start();
        Assert.False(log.HasCrashed);
        Assert.Contains("Page categories", log.Report());
        log.Forget();
        Assert.DoesNotContain("Page categories", log.Report());
        Assert.Contains("Offworld Budget 1.0", log.Report());
    }

    [Fact]
    public void An_error_is_noted_by_type_and_place_without_its_message_or_any_folder()
    {
        var log = Start();
        try
        {
            try
            {
                throw new FormatException("QUIBBLE 12.34");
            }
            catch (FormatException inner)
            {
                throw new InvalidOperationException(@"C:\Users\somebody\statement.csv", inner);
            }
        }
        catch (InvalidOperationException ex)
        {
            log.Note(ex);
        }
        var report = log.Report();
        Assert.Contains("System.InvalidOperationException 0x", report);
        Assert.Contains("caused by System.FormatException", report);
        Assert.Contains(nameof(An_error_is_noted_by_type_and_place_without_its_message_or_any_folder), report);
        Assert.DoesNotContain("QUIBBLE", report);
        Assert.DoesNotContain("somebody", report);
        Assert.DoesNotContain('\\', report);
        Assert.DoesNotContain('/', report);
    }

    [Fact]
    public void A_long_run_is_cut_to_its_top_and_its_end()
    {
        var log = Start();
        for (var i = 0; i < 1000; i++)
            log.Note($"Step {i}.");
        var report = log.Report();
        Assert.Contains("Offworld Budget 1.0", report);
        Assert.Contains("Step 999.", report);
        Assert.Contains("Step 880.", report);
        Assert.DoesNotContain("Step 879.", report);
    }

    [Fact]
    public void The_same_step_again_is_noted_once()
    {
        var log = Start();
        log.Note("Data saved");
        log.Note("Data saved");
        Assert.Equal(2, log.Report().Split("Data saved").Length);
    }

    [Fact]
    public void A_folder_that_is_gone_stops_nothing()
    {
        var log = new RunLog(Path.Combine(_folder, "gone"), [], DateTimeOffset.Now);
        log.Note("Page review");
        log.End();
        Assert.Equal("", log.Report());
    }
}
