using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Moving;

namespace Foyer.Tests;

public class MovingJobsTests
{
    private static readonly IReadOnlyList<Starter> All = MovingJobs.Usual(new string('a', 80), new string('b', 80));

    [Fact]
    public void Those_to_start_with_fit_where_theyre_kept_and_have_a_key_each()
    {
        Assert.Equal(All.Count, All.Select(s => s.Key).Distinct().Count());
        // A part's own start with its id, so one of Foyer's never does.
        Assert.All(All, s => Assert.True(s.Key.Length is > 0 and <= 100 && !s.Key.Contains(':') && s.Name.Length is > 0 and <= 120 && s.Note.Length <= 300, s.Key));
        Assert.All(All, s => Assert.Contains(s.Kind, new[] { MovingJobKind.Do, MovingJobKind.Tell }));
        Assert.All(All.Where(s => s.Kind == MovingJobKind.Do), s => Assert.NotNull(s.DaysFrom));
    }

    [Fact]
    public void What_only_some_have_to_do_isnt_ticked_for_them() =>
        Assert.Equal(["server-off", "server-on", "car", "school", "vet"], All.Where(s => !s.Usual).Select(s => s.Key));

    [Fact]
    public void A_job_follows_the_move_until_its_given_its_own_day()
    {
        var moving = new DateOnly(2031, 5, 1);
        var job = new MovingJobEntity { DaysFrom = -14 };
        Assert.Equal(new DateOnly(2031, 4, 17), MovingJobs.DayOf(job, moving));
        Assert.Equal(new DateOnly(2031, 4, 24), MovingJobs.DayOf(job, moving.AddDays(7)));
        job.Day = new(2031, 4, 2);
        Assert.Equal(new DateOnly(2031, 4, 2), MovingJobs.DayOf(job, moving));
        Assert.Null(MovingJobs.DayOf(new(), moving));
    }
}
