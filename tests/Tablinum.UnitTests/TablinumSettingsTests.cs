using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tablinum.Infrastructure;
using Tablinum.Things;
using Tablinum.Upkeep;

namespace Tablinum.UnitTests;

/// <summary>What each of Tablinum's settings does, and that until somebody sets one Tablinum does what it always has (ADR-0019).</summary>
public class TablinumSettingsTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTimeOffset At(string here) => new(DateTime.ParseExact(here, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), TimeSpan.FromHours(10));

    /// <summary>These are what Tablinum had fixed before any of them could be set: one that changes here changes it for a home that never chose.</summary>
    [Theory]
    [InlineData("tablinum.early_counts", "60")]
    [InlineData("tablinum.new_job_every", "3")]
    [InlineData("tablinum.warranty_notice", "30")]
    [InlineData("tablinum.buy_notice", "14")]
    [InlineData("tablinum.late_from", "08:00")]
    [InlineData("tablinum.late_until", "20:00")]
    [InlineData("tablinum.visit_notice", "1")]
    [InlineData("tablinum.visit_notice_at", "17:00")]
    [InlineData("tablinum.spare_battery", "true")]
    [InlineData("tablinum.done_shows", "5")]
    [InlineData("tablinum.search_shows", "12")]
    [InlineData("tablinum.card_shows", "3")]
    [InlineData("tablinum.paper_size", "10485760")]
    [InlineData("tablinum.papers_each", "50")]
    [InlineData("tablinum.uploads_at_once", "2")]
    [InlineData("tablinum.work_page", "50")]
    [InlineData("tablinum.still_worth", "43200")]
    [InlineData("tablinum.reminders_look", "60")]
    [InlineData("tablinum.bins_day", "Monday")]
    [InlineData("tablinum.bins_holidays", "usual")]
    [InlineData("tablinum.bins_never", "")]
    [InlineData("tablinum.bins_remind", "true")]
    [InlineData("tablinum.bins_remind_at", "18:00")]
    [InlineData("tablinum.bins_bring_in", "false")]
    [InlineData("tablinum.bins_bring_in_at", "17:00")]
    [InlineData("tablinum.bins_calendar", "day")]
    [InlineData("tablinum.calendar_bins", "true")]
    public void Until_its_set_Tablinum_does_as_it_always_has(string id, string usual) =>
        Assert.Equal(usual, TablinumSettings.All.Single(s => s.Id == id).Usual);

    [Fact]
    public void Every_setting_is_pinned() =>
        Assert.Equal(TablinumSettings.All.Count, typeof(TablinumSettingsTests).GetMethod(nameof(Until_its_set_Tablinum_does_as_it_always_has))!.GetCustomAttributes(typeof(InlineDataAttribute), false).Length);

    [Fact]
    public void Only_whoever_sets_up_upkeep_changes_the_homes()
    {
        Assert.All(TablinumSettings.All.Where(s => s.Highest != SettingLevel.Platform || s.Lowest != SettingLevel.Platform).Where(s => s.Highest != SettingLevel.Person), s => Assert.Equal(TablinumPermissions.Upkeep, s.Needs));
        Assert.Equal([TablinumSettings.LateFrom, TablinumSettings.LateUntil], TablinumSettings.All.Where(s => s.Lowest == SettingLevel.Person && s.Highest != SettingLevel.Person));
    }

    [Theory]
    [Setting("tablinum.early_counts")]
    [InlineData(60, "2028-10-01")]
    [InlineData(30, "2027-10-01")] // too early to be this year's
    [InlineData(0, "2027-10-01")]
    public void Done_early_counts_when_its_as_early_as_the_home_says(int early, string next)
    {
        var october = new Rhythm.Yearly(10, 1);
        // Last year's, done ten months late; and one just set up, last done then.
        Assert.Equal(D(next), UpkeepDates.Finish(october, new(D("2026-10-01"), D("2025-10-01")), D("2027-08-15"), early).Due);
        Assert.Equal(D(next), UpkeepDates.First(october, D("2027-08-15"), D("2027-08-15"), early));
        // The one that was due is done, however early.
        Assert.Equal(D("2028-10-01"), UpkeepDates.Finish(october, new(D("2027-10-01"), D("2026-10-01")), D("2027-08-15"), early).Due);
    }

    [Theory]
    [Setting("tablinum.late_from")]
    [Setting("tablinum.late_until")]
    [InlineData("08:00", "20:00", "2026-12-23 22:00", false)]
    [InlineData("08:00", "20:00", "2026-12-23 19:59", true)]
    [InlineData("08:00", "20:00", "2026-12-23 20:00", false)]
    [InlineData("10:30", "22:30", "2026-12-23 22:00", true)]
    [InlineData("10:30", "22:30", "2026-12-23 10:29", false)]
    [InlineData("18:00", "02:00", "2026-12-23 01:00", true)] // past midnight
    [InlineData("18:00", "02:00", "2026-12-23 12:00", false)]
    [InlineData("08:00", "08:00", "2026-12-23 03:00", true)] // any time
    [InlineData("18:00", "20:00", "2026-12-20 09:00", true)] // its own moment, which is theirs to choose
    [InlineData("08:00", "08:00", "2026-12-28 09:00", false)] // the day has gone
    public void Late_news_keeps_to_the_hours_somebody_chose(string from, string until, string now, bool time) =>
        Assert.Equal(time, Reminders.IsTimeToBuy(D("2026-12-27"), Reminders.BuyFirst.Lead!, Brisbane, At(now), TimeOnly.Parse(from, CultureInfo.InvariantCulture), TimeOnly.Parse(until, CultureInfo.InvariantCulture)));

    [Fact]
    [Setting("tablinum.still_worth")]
    public void A_reminder_is_sent_as_late_as_was_chosen()
    {
        bool Late(int hours) => Reminders.IsTime(D("2026-12-27"), Reminders.JobDue.Lead!, Brisbane, At("2026-12-26 20:00"), TimeSpan.FromHours(hours));
        Assert.False(Late(2));
        Assert.False(Late(3));
        Assert.True(Late(4));
        // Kept on people's lists as before, however late it may be sent.
        Assert.Equal(TimeSpan.FromHours(12), Reminders.JobDue.Listed);
    }

    [Fact]
    [Setting("tablinum.paper_size")]
    public void A_file_too_big_is_told_how_big_one_may_be()
    {
        Assert.Equal("That file is bigger than 10 MB.", PaperFiles.TooBig(TablinumSettings.PaperSize.Usually()));
        Assert.Equal("That file is bigger than 20 MB.", PaperFiles.TooBig((int)TablinumSettings.PaperSize.Most!));
        // As JSON it's a third bigger, and a request over 30 MB isn't let in at all.
        Assert.Equal(4, TablinumSettings.UploadsAtOnce.Most);
        Assert.True(TablinumSettings.PaperSize.Most * 4 / 3 + 4096 < 30_000_000);
    }

    [Fact]
    [Setting("tablinum.uploads_at_once")]
    public async Task As_many_are_let_in_as_is_said_at_the_time()
    {
        var most = 2;
        var room = new Room(() => most);
        Task[] all = [.. Enumerable.Range(0, 6).Select(_ => room.EnterAsync(Ct))];
        int In() => all.Count(t => t.IsCompletedSuccessfully);
        async Task IsAsync(int count)
        {
            for (var i = 0; i < 100 && In() < count; i++) await Task.Delay(10, Ct);
            await Task.Delay(20, Ct);
            Assert.Equal(count, In());
        }

        await IsAsync(2);
        room.Leave();
        await IsAsync(3);
        // More: the next to leave lets in as many as there's room for.
        most = 3;
        room.Leave();
        await IsAsync(5);
        // Fewer: nobody until there's room again.
        most = 1;
        room.Leave();
        room.Leave();
        await IsAsync(5);
        room.Leave();
        await IsAsync(6);
    }

    [Fact]
    public async Task One_who_gives_up_waiting_takes_no_place()
    {
        var room = new Room(() => 1);
        await room.EnterAsync(Ct);
        using var gone = new CancellationTokenSource();
        var (second, third) = (room.EnterAsync(gone.Token), room.EnterAsync(Ct));
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.False(third.IsCompleted);
        room.Leave();
        await third.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        // Let in already, giving up is nothing.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => room.EnterAsync(gone.Token));
        room.Leave();
        await room.EnterAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    [Setting("tablinum.reminders_look")]
    public async Task Reminders_are_looked_for_as_often_as_was_chosen()
    {
        async Task<IReadOnlyList<TimeSpan>> PeriodsAsync(Chosen settings)
        {
            var clock = new Timers();
            using var worker = new ReminderWorker(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), clock, settings, NullLogger<ReminderWorker>.Instance);
            await worker.StartAsync(Ct);
            await worker.StopAsync(Ct);
            return clock.Periods;
        }

        Assert.Equal([TimeSpan.FromMinutes(1)], await PeriodsAsync(new()));
        Assert.Equal([TimeSpan.FromMinutes(5)], await PeriodsAsync(new Chosen().With(TablinumSettings.RemindersLook, TimeSpan.FromMinutes(5))));
    }

    private sealed class Timers : TimeProvider
    {
        public List<TimeSpan> Periods { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Periods.Add(period);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }
}
