using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Foyer;

/// <summary>
/// Foyer's own traces and measures, beside those of requests, outgoing calls and the database. The host exports both, so a part only
/// uses them. What goes in a tag is a part's id, a kind or an outcome: never a name, an amount or anything somebody wrote.
/// </summary>
public static class Telemetry
{
    public const string Name = "Foyer";
    public const string PartTag = "foyer.part";
    /// <summary>The id of the home something was done for, and nothing else of it.</summary>
    public const string HomeTag = "foyer.home";

    /// <summary>For a measure of a part's own: the home it's of, or none.</summary>
    public static KeyValuePair<string, object?> Home => new(HomeTag, CurrentHome.IdOrNone?.ToString());

    public static ActivitySource Source { get; } = new(Name);
    public static Meter Meter { get; } = new(Name);

    private static readonly Histogram<double> Rounds = Meter.CreateHistogram<double>("foyer.work.duration", "s", "How long a round of a part's background work took.");

    /// <summary>One round of a part's background work: a trace of its own, timed, and marked when it failed.</summary>
    public static async Task RoundAsync(string part, string work, Func<Task> round)
    {
        ArgumentNullException.ThrowIfNull(round);
        // Not under whatever happened to start the worker.
        Activity.Current = null;
        using var activity = Source.StartActivity(work, ActivityKind.Internal);
        activity?.SetTag(PartTag, part);
        var began = Stopwatch.GetTimestamp();
        var outcome = "ok";
        try
        {
            await round();
        }
        catch (OperationCanceledException)
        {
            outcome = "stopped";
            throw;
        }
        catch (Exception ex)
        {
            outcome = "failed";
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }
        finally
        {
            Rounds.Record(Stopwatch.GetElapsedTime(began).TotalSeconds, new(PartTag, part), new("work", work), new("outcome", outcome), Home);
        }
    }
}
