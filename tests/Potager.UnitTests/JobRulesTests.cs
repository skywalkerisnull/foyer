using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.UnitTests;

public class JobRulesTests
{
    private static readonly DateOnly Today = new(2027, 1, 15);
    private static readonly Guid Id = Guid.NewGuid();

    private static IReadOnlyList<DueJob> Due(BedToTend? bed = null, PlantToSow? sow = null, PlantToPick? pick = null, (JobSort Sort, int DaysAgo)? tick = null) =>
        JobRules.Due(bed is null ? [] : [bed], sow is null ? [] : [sow], pick is null ? [] : [pick], tick is { } t ? new Dictionary<JobKey, DateOnly> { [new(t.Sort, Id)] = Today.AddDays(-t.DaysAgo) } : [], Today);

    private static BedToTend Bed(int? water = 2, int? feed = null, int? since = 30) => new(Id, "Back fence", ["Tomatoes", "Basil"], water, feed, since is { } s ? Today.AddDays(-s) : null);

    [Theory]
    [InlineData(null, true), InlineData(0, false), InlineData(1, false), InlineData(2, true), InlineData(9, true)]
    public void Watering_comes_round_from_when_it_was_last_done(int? daysAgo, bool due) => Assert.Equal(due ? 1 : 0, Due(Bed(), tick: daysAgo is { } d ? (JobSort.Water, d) : null).Count);

    [Fact]
    public void A_bed_that_asks_for_nothing_or_has_nothing_in_it_is_left_alone()
    {
        Assert.Empty(Due(Bed(water: null)));
        Assert.Empty(Due(Bed(since: null)));
    }

    [Fact]
    public void What_was_done_before_this_went_in_doesnt_count()
    {
        Assert.Single(Due(Bed(water: 30, since: 0), tick: (JobSort.Water, 1)));
        Assert.Equal("Water Back fence", Due(Bed(water: 30, since: 0), tick: (JobSort.Water, 1))[0].Title);
    }

    private static Held Held(int? days) => Withholding.On(Today, [new(Guid.NewGuid(), Guid.NewGuid(), "Copper", new(Today.ToDateTime(new(7, 0)), TimeSpan.Zero), Today, days)])!;

    [Fact]
    public void Nothing_is_picked_before_its_labels_days_are_over()
    {
        PlantToPick tomatoes = new(Id, "Tomatoes", "Back fence", Today.AddDays(-3), null);
        Assert.Single(Due(pick: tomatoes));
        Assert.Empty(Due(pick: tomatoes with { Held = Held(3) }));
        // Nobody knows how long: there's something to look at first, and it isn't said to be ready.
        var job = Assert.Single(Due(pick: tomatoes with { Held = Held(null) }));
        Assert.Equal(("Tomatoes: check the label before picking", "Sprayed today with Copper: check the label before picking. Back fence", true), (job.Title, job.Detail, job.CheckLabel));
    }

    [Fact]
    public void Spray_again_comes_up_two_days_ahead_and_goes_when_its_left_alone()
    {
        IReadOnlyList<DueJob> With(int from, int ahead = 2, bool ticked = false) =>
            JobRules.Due([], [], [], ticked ? new Dictionary<JobKey, DateOnly> { [new(JobSort.SprayAgain, Id)] = Today } : [], Today, sprays: [new(Id, "Copper", "Lemon", Today.AddDays(-12), Today.AddDays(from))], sprayAhead: ahead);
        Assert.Empty(With(3));
        var job = Assert.Single(With(2));
        Assert.Equal(("Spray again: Copper on Lemon", false), (job.Title, job.Pressing));
        Assert.Single(With(3, ahead: 3));
        Assert.Single(With(-20));
        Assert.Empty(With(2, ticked: true));
    }

    [Fact]
    public void A_wicking_box_is_filled_and_never_watered()
    {
        static Level Left(double left, int by, DateOnly? hot = null) => new(left, Today.AddDays(by), Today.AddDays(by + 2), null, null, hot, false, false);
        IReadOnlyList<DueJob> With(Level? level) => JobRules.Due([Bed(water: 1)], [], [], new Dictionary<JobKey, DateOnly>(), Today, [new(Id, "Box 1", level)]);
        // With no estimate it's watered as it was.
        Assert.Equal(JobSort.Water, Assert.Single(With(null)).Key.Sort);
        Assert.Empty(With(Left(0.6, 1)));
        var job = Assert.Single(With(Left(0.3, 0)));
        Assert.Equal((new JobKey(JobSort.Fill, Id), "Fill Box 1", "About a third left, by our estimate", false), (job.Key, job.Title, job.Detail, job.Pressing));
        Assert.True(Assert.Single(With(Left(0, 0))).Pressing);
        Assert.EndsWith("Hot days coming", Assert.Single(With(Left(0.4, 0, Today.AddDays(1)))).Detail);
    }

    /// <summary>The estimate may waver by a day. What someone cleared stays cleared, but for one more to fill, or one that's run out.</summary>
    [Fact]
    public void Boxes_to_fill_are_one_thing_that_changes_only_when_one_joins_or_runs_out()
    {
        static Job Box(int n, int low, int? empty = null) => new() { Kind = JobKind.Fill, Title = $"Fill Box {n}", Detail = "Low", AboutId = $"{n}", Pressing = empty is not null, SeenFrom = $"2030-01-0{low}T02:00:00Z", WorseFrom = empty is { } e ? $"2030-01-1{e}T02:00:00Z" : "" };
        static AttentionItem Of(params Job[] jobs) => Potager.Web.GardenAttention.Fill(jobs, new(2030, 1, 9, 0, 0, 0, TimeSpan.Zero));
        var one = Of(Box(1, 1));
        Assert.Equal(("Fill Box 1", "Low", "/potager/beds/1", "boxes"), (one.Title, one.Detail, one.Path, one.About));
        var two = Of(Box(1, 1), Box(2, 2));
        Assert.Equal(("Fill Box 1 and Box 2", "/potager/jobs"), (two.Title, two.Path));
        var run = Of(Box(1, 1, 0), Box(2, 2));
        Assert.Equal("Box 1 is probably empty, by our estimate", run.Detail);
        Assert.Equal(3, new[] { one, two, run }.Select(i => i.Occasion).Distinct().Count());
        // The one that was low first is filled: nothing new to say of the other.
        Assert.Equal(two.Occasion, Of(Box(2, 2)).Occasion);
        Assert.Equal("Fill 9 wicking boxes", Of([.. Enumerable.Range(1, 9).Select(n => Box(n, 1))]).Title);

        // Two on one day are two things.
        Job afternoon = Box(2, 1);
        afternoon.SeenFrom = "2030-01-01T06:00:00Z";
        Assert.NotEqual(Of(Box(1, 1)).Occasion, Of(Box(1, 1), afternoon).Occasion);

        // Its first day is kept, and is today until it has been.
        Level level = new(0, Today, Today, null, null, null, false, false);
        DueJob Due(DateTimeOffset? low, DateTimeOffset? empty) => Assert.Single(JobRules.Due([], [], [], new Dictionary<JobKey, DateOnly>(), Today, [new(Id, "Box 1", level, LowFrom: low, EmptyFrom: empty)]));
        Assert.Equal((Today, null), (Due(null, null).From, Due(null, null).WorseFrom));
        var first = new DateTimeOffset(Today.AddDays(-3), new(6, 0), TimeSpan.FromHours(10));
        var ran = new DateTimeOffset(2030, 1, 9, 2, 0, 0, TimeSpan.Zero);
        Assert.Equal((Today.AddDays(-3), ran), (Due(first, ran).From, Due(first, ran).WorseFrom));
    }

    [Fact]
    public void Boxes_never_filled_are_one_line_together()
    {
        static Guid Later(int n) => Guid.Parse($"ffffffff-0000-0000-0000-00000000000{n}");
        IReadOnlyList<DueJob> With(int boxes) => JobRules.Due([], [], [], new Dictionary<JobKey, DateOnly>(), Today, [.. Enumerable.Range(1, boxes).Select(n => new BoxToFill(n == 1 ? Id : Later(n), $"Box {n}", null, "", true))]);
        var one = Assert.Single(With(1));
        Assert.Equal((new JobKey(JobSort.FirstFill, Id), "Say when you filled Box 1", false), (one.Key, one.Title, one.Pressing));
        // About the newest of them, so one more is something new.
        var nine = Assert.Single(With(9));
        Assert.Equal((new JobKey(JobSort.FirstFill, Later(9)), "Say when you filled your wicking boxes"), (nine.Key, nine.Title));
        Assert.StartsWith("Box 1, Box 2, Box 3,", nine.Detail);
    }

    [Fact]
    public void Rain_is_said_beside_watering_and_left_to_them()
    {
        string Detail(double? yesterday, double? today) => Assert.Single(JobRules.Due([Bed()], [], [], new Dictionary<JobKey, DateOnly>(), Today, rained: (yesterday, today))).Detail;
        Assert.DoesNotContain("rain", Detail(1.9, null));
        Assert.EndsWith(". It rained 8 mm yesterday", Detail(8.2, 0));
        Assert.EndsWith(". About 5 mm of rain today", Detail(8.2, 5));
    }

    [Fact]
    public void Feeding_is_by_the_week_and_says_what_and_when()
    {
        Assert.Empty(Due(Bed(null, 2), tick: (JobSort.Feed, 13)));
        var job = Assert.Single(Due(Bed(null, 2), tick: (JobSort.Feed, 14)));
        Assert.Equal(("Feed Back fence", "Tomatoes, Basil. Every 2 weeks, last done Friday 1 January", false), (job.Title, job.Detail, job.Pressing));
        Assert.Equal("Tomatoes, Basil. Every week", Due(Bed(null, 1))[0].Detail);
    }

    [Theory]
    [InlineData(8, 1, null, null, "Last weeks: until Sunday 31 January", true)]
    [InlineData(8, 2, null, null, "Until Sunday 28 February", false)]
    [InlineData(8, 1, "2026-07-31", null, "Last weeks: until Sunday 31 January", true)] // last season's
    [InlineData(8, 1, "2026-08-01", null, null, false)] // this season's, begun last year
    [InlineData(8, 1, null, "2026-09-01", null, false)] // ticked off
    [InlineData(8, 1, null, "2026-07-01", "Last weeks: until Sunday 31 January", true)]
    [InlineData(3, 5, null, null, null, false)]
    [InlineData(1, 12, null, null, null, false)]
    public void Sowing_is_once_a_season(int from, int to, string? started, string? ticked, string? says, bool pressing)
    {
        static DateOnly? D(string? d) => d is null ? null : DateOnly.Parse(d, System.Globalization.CultureInfo.InvariantCulture);
        var jobs = JobRules.Due([], [new(Id, "Tomatoes", false, new(from, to), D(started))], [], D(ticked) is { } t ? new Dictionary<JobKey, DateOnly> { [new(JobSort.Sow, Id)] = t } : [], Today);
        Assert.Equal(says, jobs.SingleOrDefault()?.Detail);
        Assert.Equal(pressing, jobs.SingleOrDefault()?.Pressing == true);
    }

    /// <summary>What someone cleared in Foyer comes back when the job does, and not before.</summary>
    [Fact]
    public void A_job_waits_from_one_day_and_from_another_when_it_comes_round_again()
    {
        DateOnly From(int day, PlantToPick? pick = null, BedToTend? bed = null, PlantToSow? sow = null, (JobSort Sort, int Day)? tick = null) => Assert.Single(JobRules.Due(bed is null ? [] : [bed], sow is null ? [] : [sow], pick is null ? [] : [pick],
            tick is { } t ? new Dictionary<JobKey, DateOnly> { [new(t.Sort, Id)] = Today.AddDays(t.Day) } : [], Today.AddDays(day))).From;
        var peas = Pick(0);
        Assert.Equal([Today, Today, Today.AddDays(8)], [From(0, peas), From(5, peas), From(9, peas with { LastPicked = Today.AddDays(1) })]);
        Assert.Equal([Today.AddDays(2), Today.AddDays(2), Today.AddDays(5)], [From(2, bed: Bed(), tick: (JobSort.Water, 0)), From(4, bed: Bed(), tick: (JobSort.Water, 0)), From(5, bed: Bed(), tick: (JobSort.Water, 3))]);
        var beans = new PlantToSow(Id, "Beans", false, new(8, 1), null);
        Assert.Equal([new(2026, 8, 1), new(2026, 8, 1), new(2027, 8, 1)], [From(0, sow: beans), From(9, sow: beans), From(300, sow: beans)]);
    }

    [Fact]
    public void A_clove_is_planted_not_sown() => Assert.Equal("Plant garlic", Due(sow: new(Id, "Garlic", true, new(1, 3), null))[0].Title);

    private static PlantToPick Pick(int readyIn, int? pickedAgo = null) => new(Id, "Tomatoes", "Back fence", Today.AddDays(readyIn), pickedAgo is { } p ? Today.AddDays(-p) : null);

    [Theory]
    [InlineData(8, null, null, null)]
    [InlineData(7, null, null, "Tomatoes: nearly ready|Back fence. From Friday 22 January")]
    [InlineData(1, null, null, "Tomatoes: nearly ready|Back fence. From tomorrow")]
    [InlineData(3, null, 1, null)] // looked at
    [InlineData(3, 0, null, null)] // picked early
    [InlineData(0, null, null, "Pick tomatoes|Back fence. Ready from today")]
    [InlineData(-1, null, 3, "Pick tomatoes|Back fence. Ready since yesterday")] // looked at before it was ready
    [InlineData(-20, 6, null, null)]
    [InlineData(-20, 7, null, "Pick tomatoes|Back fence. Last picked Friday 8 January")]
    [InlineData(-20, 9, 2, null)] // ticked since
    [InlineData(-20, 2, 9, null)]
    public void Picking_comes_up_a_week_ahead_then_each_week(int readyIn, int? pickedAgo, int? tickedAgo, string? says)
    {
        var job = Due(pick: Pick(readyIn, pickedAgo), tick: tickedAgo is { } t ? (JobSort.Harvest, t) : null).SingleOrDefault();
        Assert.Equal(says, job is null ? null : $"{job.Title}|{job.Detail}");
        if (job is not null) Assert.Equal(readyIn <= 0, job.Pressing);
    }

    [Fact]
    public void What_cant_wait_comes_first()
    {
        var jobs = JobRules.Due([Bed()], [new(Guid.NewGuid(), "Carrots", false, new(1, 1), null), new(Guid.NewGuid(), "Beans", false, new(1, 6), null)], [new(Guid.NewGuid(), "Snow peas", null, Today, null)], new Dictionary<JobKey, DateOnly>(), Today);
        Assert.Equal(["Pick snow peas", "Sow carrots", "Sow beans", "Water Back fence"], jobs.Select(j => j.Title));
    }

    [Fact]
    public void A_key_reads_back_and_nothing_else_does()
    {
        var key = new JobKey(JobSort.Water, Id);
        Assert.Equal(key, JobKey.Parse(key.ToString()));
        foreach (var bad in (string[])["", "water", "water-", "dig-" + Id, "1-" + Id, Id.ToString()]) Assert.Null(JobKey.Parse(bad));
    }

    [Fact]
    public void An_area_is_named_when_there_is_more_than_one()
    {
        var today = new DateOnly(2030, 1, 10);
        var due = JobRules.Due([new(Guid.NewGuid(), "Box 2", ["Basil"], 1, null, today.AddDays(-9), "Patio")], [], [new(Guid.NewGuid(), "Basil", "Box 2", today, null, "Patio"), new(Guid.NewGuid(), "Beans", "Box 3", today, null)], new Dictionary<JobKey, DateOnly>(), today);
        Assert.Equal(["Box 2, Patio. Ready from today", "Box 3. Ready from today", "Patio. Basil. Every day"], due.Select(j => j.Detail));
    }

    /// <summary>"Ready tomorrow", cleared, leaves it on the list when it's ready.</summary>
    [Fact]
    public void Told_ahead_isnt_the_day_itself()
    {
        var day = new DateOnly(2026, 12, 28);
        Assert.Equal(("2026-12-28", "2026-12-28 overdue", "2026-12-28 ahead"), (AttentionItem.When(day, day), AttentionItem.When(day, day.AddDays(1)), AttentionItem.When(day, day.AddDays(-1))));
    }

    /// <summary>Something ready is back once in "Needs a look" the day after, whatever was cleared, and not each day.</summary>
    [Fact]
    public void Whats_ready_is_another_thing_once_its_late()
    {
        var day = new DateOnly(2026, 12, 28);
        string Of(JobKind kind, int days) => Potager.Web.GardenAttention.Occasion(new() { Kind = kind, DueFrom = "2026-12-28" }, day.AddDays(days));
        Assert.NotEqual(Of(JobKind.Harvest, 0), Of(JobKind.Harvest, 1));
        Assert.Equal(Of(JobKind.Harvest, 1), Of(JobKind.Harvest, 40));
        // Only there once it's the last weeks.
        Assert.Equal(Of(JobKind.Sow, 60), Of(JobKind.Sow, 61));
    }

    [Fact]
    public void What_frost_holds_back_isnt_a_job_until_its_safe()
    {
        PlantToSow beans = new(Id, "Beans", false, new(8, 1), null);
        Assert.Empty(Due(sow: beans with { Advised = new(Advice.Wait, "Frost usually ends here about 10 September.") }));
        Assert.Equal("Start it in a tray.", Assert.Single(Due(sow: beans with { Advised = new(Advice.NowUnderCover, "Start it in a tray.") })).Detail);
        Assert.Single(Due(sow: beans with { Advised = new(Advice.Now, "Until 31 January") }));
    }

    [Fact]
    public void What_is_sown_a_little_at_a_time_comes_round_again()
    {
        PlantToSow lettuce = new(Id, "Lettuce", false, new(1, 12), Today.AddDays(-11), 10);
        var job = Assert.Single(Due(sow: lettuce));
        Assert.Equal(("Sow more lettuce", "The last lot went in 11 days ago", Today.AddDays(-1), false), (job.Title, job.Detail, job.From, job.Pressing));
        Assert.Empty(Due(sow: lettuce, tick: (JobSort.Sow, 5)));
        Assert.Empty(Due(sow: lettuce with { LastStarted = Today.AddDays(-9) }));
    }
}
