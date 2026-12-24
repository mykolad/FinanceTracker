using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using static FinanceTracker.Tests.HabitTests;

namespace FinanceTracker.Tests;

/// <summary>Tests that measure time. They run after all the others and alone, as those keep a build machine too busy to tell anything.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class SpeedCollection
{
    public const string Name = "Speed";
}

[Collection(SpeedCollection.Name)]
public class SpeedTests
{
    [Fact]
    public void Years_of_mixed_rows_are_worked_out_quickly()
    {
        using var w = TestWorkspace.With(Enumerable.Range(0, 1000).Select(i => On(1 + i % 12, 1 + i % 28, -1m - i * 0.07m)).ToArray());
        w.SetCategoryAndTag(Enumerable.Range(0, 500).Where(i => i % 2 == 0).Select(i => $"r{i}"), Coffee, Tags.Private);
        w.SetCategoryAndTag(Enumerable.Range(0, 500).Where(i => i % 2 == 1).Select(i => $"r{i}"), Fuel, Tags.Shared);
        // It takes about a second, and more on a slow build machine.
        var times = new List<TimeSpan>();
        while (times.Count < 3 && times.All(t => t >= TimeSpan.FromSeconds(3)))
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            LedgerBuilder.Build(w.Input);
            times.Add(time.Elapsed);
        }
        Assert.True(times.Min() < TimeSpan.FromSeconds(3), string.Join(", ", times));
    }
}
