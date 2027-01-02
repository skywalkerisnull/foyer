using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.UnitTests;

/// <summary>Who may open what is kept for a second. An answer from before a change is never used later than that after it.</summary>
public class KeptAnswerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The time, when a test says so.</summary>
    private sealed class Clock : TimeProvider
    {
        private long now = TimeSpan.TicksPerDay;
        public void On(double seconds) => now += (long)(seconds * TimeSpan.TicksPerSecond);
        public override long GetTimestamp() => now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    /// <summary>A database whose answers come when a test lets them, with what was so when it was asked.</summary>
    private sealed class Database
    {
        private readonly List<TaskCompletionSource> held = [];
        public string Now { get; set; } = "in";
        public bool Holds { get; set; }
        public bool Fails { get; set; }
        public int Asked { get; private set; }

        public async Task<string> ReadAsync(CancellationToken ct)
        {
            Asked++;
            if (Fails) throw new NpgsqlException("Not now.");
            var then = Now;
            if (!Holds) return then;
            var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            held.Add(wait);
            await wait.Task.WaitAsync(ct);
            return then;
        }

        public void Answer(int which) => held[which].SetResult();
    }

    private readonly Clock clock = new();
    private readonly Database database = new();
    private readonly Place place = new();
    private readonly KeptAnswer<string> kept;

    private sealed class Place : IPlace<Answer<string>>
    {
        public Answer<string>? Kept { get; set; }
    }

    public KeptAnswerTests() => kept = new(clock, () => TimeSpan.FromSeconds(1), () => TimeSpan.FromSeconds(30), database.ReadAsync, place);

    /// <summary>What makes do without the database knows it's away by this, whoever asked: Npgsql's own way of running queries would call it an InvalidOperationException.</summary>
    [Fact]
    public async Task A_database_thats_away_is_said_to_be()
    {
        await using var db = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Timeout=2").Options);
        await Assert.ThrowsAsync<NpgsqlException>(() => db.Parts.AnyAsync(Ct));
        await Assert.ThrowsAsync<NpgsqlException>(() => db.Parts.ExecuteDeleteAsync(Ct));
    }

    [Fact]
    public async Task An_answer_is_as_old_as_when_it_was_asked_for()
    {
        database.Holds = true;
        var slow = kept.GetAsync(Ct);
        // Put out in another container, while the answer is on its way.
        database.Now = "out";
        clock.On(0.9);
        database.Answer(0);
        Assert.Equal("in", await slow);
        database.Holds = false;
        clock.On(0.05);
        Assert.Equal("in", await kept.GetAsync(Ct));
        clock.On(0.05);
        Assert.Equal("out", await kept.GetAsync(Ct));
    }

    [Fact]
    public async Task What_was_asked_for_before_a_change_here_isnt_kept_after_it()
    {
        database.Holds = true;
        var slow = kept.GetAsync(Ct);
        database.Now = "out";
        kept.Forget();
        database.Holds = false;
        // Asked for after the change, while the other is still on its way.
        var next = kept.GetAsync(Ct);
        database.Answer(0);
        await slow;
        Assert.Equal("out", await next);
        Assert.Equal("out", await kept.GetAsync(Ct));
        Assert.Equal(2, database.Asked);
    }

    /// <summary>However slow it is, those who wait together ask once more between them, not each in turn.</summary>
    [Fact]
    public async Task Those_who_wait_for_a_slow_one_share_the_next()
    {
        database.Holds = true;
        var first = kept.GetAsync(Ct);
        clock.On(0.01);
        var others = Enumerable.Range(0, 20).Select(_ => kept.GetAsync(Ct)).ToList();
        clock.On(1.5);
        database.Holds = false;
        database.Now = "out";
        database.Answer(0);
        Assert.Equal("in", await first);
        Assert.All(await Task.WhenAll(others), said => Assert.Equal("out", said));
        Assert.Equal(2, database.Asked);
    }

    /// <summary>Decided: a database that stumbles doesn't close the house. What was last known holds meanwhile, someone put out since included.</summary>
    [Fact]
    public async Task Without_the_database_the_last_answer_does_for_a_while_unless_something_was_changed_here()
    {
        await kept.GetAsync(Ct);
        (database.Now, database.Fails) = ("out", true);
        clock.On(29);
        Assert.Equal("in", await kept.GetAsync(Ct));
        clock.On(1);
        await Assert.ThrowsAsync<PartsUnknownException>(() => kept.GetAsync(Ct));

        database.Fails = false;
        clock.On(1);
        Assert.Equal("out", await kept.GetAsync(Ct));
        database.Fails = true;
        kept.Forget();
        await Assert.ThrowsAsync<PartsUnknownException>(() => kept.GetAsync(Ct));
    }
}
