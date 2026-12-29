using System.Diagnostics;

namespace Prospera.UnitTests;

/// <summary>
/// Whether something stays quick with many records, however busy the machine is: it is held against a quarter of the same work, done in turn with it. Four times the records take about four times
/// as long, and sixteen times when each is compared with every other.
/// </summary>
internal static class Growth
{
    /// <summary>Halfway between the two, as times go.</summary>
    private const double Most = 8;

    private const int LeastRounds = 3, MostRounds = 12;

    /// <summary>Something that got slower at every size shows in no ratio. Nothing here takes a tenth of this, however busy the machine is.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    public static void StaysEven(Action quarter, Action whole)
    {
        // The first of each is slower: it is compiled then.
        quarter();
        whole();
        var (small, large) = (TimeSpan.MaxValue, TimeSpan.MaxValue);
        for (var round = 1; round <= MostRounds; round++)
        {
            // The quickest of several is the one that waited least for others.
            (small, large) = (Least(small, quarter), Least(large, whole));
            if (round >= LeastRounds && large < small * Most) break;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{large.TotalMilliseconds:0.0} ms, {large / small:0.0} times a quarter of it");
        Assert.True(large < small * Most, $"Four times the records took {large / small:0.0} times as long: {small} and {large}.");
        Assert.True(large < Longest, $"It took {large}.");
    }

    private static TimeSpan Least(TimeSpan before, Action run)
    {
        var timer = Stopwatch.StartNew();
        run();
        return timer.Elapsed < before ? timer.Elapsed : before;
    }
}
