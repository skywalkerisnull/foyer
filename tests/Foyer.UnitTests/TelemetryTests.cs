using System.Diagnostics;

namespace Foyer.UnitTests;

public class TelemetryTests
{
    [Fact]
    public async Task A_round_of_work_that_fails_is_marked_by_the_failures_type_and_never_its_words()
    {
        var seen = new List<Activity>();
        using var listener = new ActivityListener { ShouldListenTo = s => s.Name == Telemetry.Name, Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData, ActivityStopped = seen.Add };
        ActivitySource.AddActivityListener(listener);

        await Telemetry.RoundAsync("alpha", "good round", () => Task.CompletedTask);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Telemetry.RoundAsync("alpha", "bad round", () => throw new InvalidOperationException("Sam owes $40")));

        Assert.Equal(ActivityStatusCode.Unset, seen.Single(a => a.OperationName == "good round").Status);
        var bad = seen.Single(a => a.OperationName == "bad round");
        Assert.Equal((ActivityStatusCode.Error, "InvalidOperationException", "alpha"), (bad.Status, bad.StatusDescription, bad.GetTagItem(Telemetry.PartTag)));
    }
}
