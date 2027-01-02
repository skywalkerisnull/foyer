using System.Collections.Concurrent;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.Caching.Distributed;

namespace Foyer.UnitTests;

/// <summary>What's remembered is each home's own, all of it together stays within one limit, and what's shared is read back as it was.</summary>
public class HomeMemoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private static readonly Remembered<Words> Here = new("a.words", TimeSpan.FromHours(1), _ => 0), Shared = new("a.shared", TimeSpan.FromHours(1), _ => 0) { Shared = true };

    private sealed record Words(string Said, IReadOnlyList<int>? Numbers = null);
    private sealed record Otherwise(int Said);

    /// <summary>What several containers have behind them, in place of Valkey.</summary>
    private sealed class Behind : IDistributedCache
    {
        public ConcurrentDictionary<string, byte[]> Held { get; } = new();
        public int Asked;
        public byte[]? Get(string key) => throw new NotSupportedException();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new NotSupportedException();
        public void Refresh(string key) => throw new NotSupportedException();
        public void Remove(string key) => throw new NotSupportedException();
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            Interlocked.Increment(ref Asked);
            return Task.FromResult(Held.GetValueOrDefault(key));
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Held[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Held.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }

    private static HomeMemory Container(Behind? behind = null, string release = "0.1.1") => new(1 << 20, behind, release);

    private static async Task<T> InAsync<T>(Guid home, Func<Task<T>> what)
    {
        using var _ = CurrentHome.Be(home);
        return await what();
    }

    private static Task<Words> AskAsync(HomeMemory memory, Guid home, string answer, Remembered<Words>? kind = null, string key = "") =>
        InAsync(home, () => memory.OfAsync(kind ?? Here, key, _ => Task.FromResult(new Words(answer)), Ct).AsTask());

    [Fact]
    public async Task Asked_as_one_home_then_another_then_the_first_each_has_its_own()
    {
        using var memory = Container();
        var first = await AskAsync(memory, A, "A's");
        Assert.Equal("B's", (await AskAsync(memory, B, "B's")).Said);
        // The very same one, as nobody changes it.
        Assert.Same(first, await AskAsync(memory, A, "read again"));
        Assert.Equal("other", (await AskAsync(memory, A, "other", key: "2")).Said);
    }

    [Fact]
    public async Task Nothing_is_remembered_for_no_home()
    {
        using var memory = Container();
        using var _ = CurrentHome.None();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await memory.OfAsync(Here, "", _ => Task.FromResult(new Words("nobody's")), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await memory.KeepAsync(Here, "", new("nobody's")));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await memory.ForgetAsync(Here));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await memory.ForgetHomeAsync());
        Assert.Throws<InvalidOperationException>(() => memory.Find(Here));
    }

    [Fact]
    public async Task One_reads_for_many_in_the_home_that_asks_and_one_that_gives_up_ends_only_its_own()
    {
        using var memory = Container();
        var (may, read) = (new TaskCompletionSource(), 0);
        using var given = new CancellationTokenSource();
        Task<Words> Ask(CancellationToken ct) => InAsync(A, () => memory.OfAsync(Here, "", async with =>
        {
            Interlocked.Increment(ref read);
            await may.Task.WaitAsync(with);
            return new Words(CurrentHome.Id.ToString());
        }, ct).AsTask());

        var (first, others) = (Ask(given.Token), Enumerable.Range(0, 5).Select(_ => Ask(Ct)).ToList());
        Assert.Equal(1, read);
        await given.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        may.SetResult();
        foreach (var other in others) Assert.Equal(A.ToString(), (await other).Said);
        Assert.Equal(2, read);
    }

    [Fact]
    public async Task What_fails_is_kept_for_nobody()
    {
        using var memory = Container();
        await Assert.ThrowsAsync<TimeoutException>(() => InAsync(A, () => memory.OfAsync(Here, "", _ => Task.FromException<Words>(new TimeoutException()), Ct).AsTask()));
        Assert.Equal("now", (await AskAsync(memory, A, "now")).Said);
    }

    [Fact]
    public async Task It_can_be_looked_for_without_waiting_put_in_place_and_forgotten()
    {
        using var memory = Container(new());
        using var _ = CurrentHome.Be(A);
        foreach (var kind in new[] { Here, Shared })
        {
            Assert.Null(memory.Find(kind));
            await memory.KeepAsync(kind, "", new("one"));
            await memory.KeepAsync(kind, "", new("two"));
            Assert.Equal("two", memory.Find(kind)?.Said);
            using (CurrentHome.Be(B)) Assert.Null(memory.Find(kind));
            await memory.ForgetAsync(kind);
            Assert.Null(memory.Find(kind));
        }
    }

    [Fact]
    public async Task Five_hundred_homes_stay_within_the_limit()
    {
        using var memory = Container();
        var heavy = new Remembered<Words>("a.heavy", TimeSpan.FromHours(1), _ => 10_000);
        await Parallel.ForAsync(0, 500, Ct, async (i, _) =>
        {
            var home = Guid.NewGuid();
            for (var again = 0; again < 3; again++) Assert.Equal(home.ToString(), (await AskAsync(memory, home, home.ToString(), heavy)).Said);
        });
        Assert.InRange(memory.Count * 10_000L, 1, 1 << 20);
    }

    [Fact]
    public async Task Another_container_has_what_is_shared_and_reads_the_rest_itself()
    {
        var behind = new Behind();
        using var one = Container(behind);
        using var two = Container(behind);
        var (here, there) = (one, two);
        await InAsync(A, async () => { await here.KeepAsync(Shared, "7", new("one's", [1, 2])); return 0; });
        var found = await AskAsync(there, A, "two's", Shared, "7");
        Assert.Equal("one's", found.Said);
        Assert.Equal([1, 2], found.Numbers);
        Assert.Equal("B's", (await AskAsync(there, B, "B's", Shared, "7")).Said);

        var written = behind.Held.Count;
        await AskAsync(here, A, "one's");
        Assert.Equal("two's", (await AskAsync(there, A, "two's")).Said);
        Assert.Equal(written, behind.Held.Count);
    }

    [Fact]
    public async Task A_message_is_shared_as_itself()
    {
        var (behind, kind) = (new Behind(), new Remembered<Struct>("a.message", TimeSpan.FromHours(1), m => m.CalculateSize()) { Shared = true });
        using var one = Container(behind);
        using var two = Container(behind);
        var said = new Struct { Fields = { ["a"] = Value.ForNumber(1.5) } };
        using var _ = CurrentHome.Be(A);
        await one.KeepAsync(kind, "", said);
        Assert.Equal(said, await two.OfAsync(kind, "", _ => throw new InvalidOperationException("It's there."), Ct));
    }

    [Fact]
    public async Task No_release_reads_what_another_wrote()
    {
        var behind = new Behind();
        using var one = Container(behind);
        using var two = Container(behind, "0.1.2");
        await AskAsync(one, A, "old", Shared);
        Assert.Equal("new", (await AskAsync(two, A, "new", Shared)).Said);
    }

    [Fact]
    public async Task What_cant_be_read_is_as_if_it_werent_there()
    {
        // One name for two things.
        var (behind, other) = (new Behind(), new Remembered<Otherwise>(Shared.What, Shared.For, _ => 0) { Shared = true });
        using var one = Container(behind);
        using var two = Container(behind);
        using var _ = CurrentHome.Be(A);
        await one.KeepAsync(other, "", new(3));
        for (var again = 0; again < 2; again++) Assert.Equal("read", (await AskAsync(two, A, "read", Shared)).Said);
        using var three = Container(behind);
        Assert.Equal("read", (await AskAsync(three, A, "again", Shared)).Said);
    }

    /// <summary>This is why every container is told: the cache reads once when a tag was removed.</summary>
    [Fact]
    public async Task All_of_a_home_is_forgotten_in_each_container_that_is_told()
    {
        var behind = new Behind();
        using var one = Container(behind);
        using var two = Container(behind);
        var (here, there) = (one, two);
        foreach (var memory in new[] { here, there })
            foreach (var home in new[] { A, B })
                foreach (var kind in new[] { Here, Shared }) await AskAsync(memory, home, "old", kind);

        using (CurrentHome.Be(A)) await here.ForgetHomeAsync();
        Assert.Equal("new", (await AskAsync(here, A, "new")).Said);
        Assert.Equal("old", (await AskAsync(there, A, "new")).Said);
        using (CurrentHome.Be(A)) await there.ForgetHomeAsync();
        foreach (var kind in new[] { Here, Shared }) Assert.Equal("new", (await AskAsync(there, A, "new", kind)).Said);
        foreach (var kind in new[] { Here, Shared }) Assert.Equal("old", (await AskAsync(there, B, "new", kind)).Said);
    }

    [Fact]
    public async Task A_message_in_a_record_is_read_back_whole()
    {
        var (behind, kind) = (new Behind(), new Remembered<Holding>("a.holding", TimeSpan.FromHours(1), _ => 0) { Shared = true });
        using var one = Container(behind);
        using var two = Container(behind);
        var said = new Struct { Fields = { ["a"] = Value.ForNumber(1.5) } };
        using var _ = CurrentHome.Be(A);
        await one.KeepAsync(kind, "", new([said], new(2027, 1, 2)));
        var found = await two.LookAsync(kind, "");
        Assert.Equal([said], found!.Messages);
        Assert.Equal(new(2027, 1, 2), found.On);
    }

    private sealed record Holding(IReadOnlyList<Struct> Messages, DateOnly On);

    [Fact]
    public async Task Looking_finds_what_any_container_has_and_reads_nothing()
    {
        var behind = new Behind();
        using var one = Container(behind);
        using var two = Container(behind);
        using var _ = CurrentHome.Be(A);
        Assert.Null(await two.LookAsync(Shared, "1"));
        await one.KeepAsync(Shared, "1", new("one's"));
        Assert.Null(two.Find(Shared, "1"));
        Assert.Equal("one's", (await two.LookAsync(Shared, "1"))?.Said);
        // And has it from then on.
        Assert.Equal("one's", two.Find(Shared, "1")?.Said);
    }

    [Fact]
    public void Another_limit_is_in_use_at_once()
    {
        var most = 200_000L;
        using var memory = new HomeMemory(() => most);
        var heavy = new Remembered<Words>("a.heavy", TimeSpan.FromHours(1), _ => 90_000);
        for (var i = 0; i < 5; i++) Keep();
        Assert.InRange(memory.Count, 1, 2);
        most = 1_000_000;
        for (var i = 0; i < 5; i++) Keep();
        Assert.InRange(memory.Count, 5, 7);

        void Keep()
        {
            using var _ = CurrentHome.Be(Guid.NewGuid());
            memory.Keep(heavy, "", new("much"));
        }
    }

    /// <summary>Settings and who may open what are asked for at once, with a Valkey that says nothing too.</summary>
    [Fact]
    public void What_stays_here_waits_for_nothing_behind()
    {
        using var memory = new HomeMemory(1 << 20, new Silent());
        using var _ = CurrentHome.Be(A);
        memory.Keep(Here, "", new("here"));
        Assert.Equal("here", memory.Find(Here)?.Said);
        memory.Forget(Here);
        Assert.Null(memory.Find(Here));
    }

    private sealed class Silent : IDistributedCache
    {
        private static Task<byte[]?> Never => new TaskCompletionSource<byte[]?>().Task;
        public byte[]? Get(string key) => throw new NotSupportedException();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new NotSupportedException();
        public void Refresh(string key) => throw new NotSupportedException();
        public void Remove(string key) => throw new NotSupportedException();
        public Task RefreshAsync(string key, CancellationToken token = default) => Never;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Never;
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Never;
        public Task RemoveAsync(string key, CancellationToken token = default) => Never;
    }

    [Fact]
    public async Task What_only_this_container_has_can_be_forgotten_of_every_home()
    {
        using var memory = Container(new());
        foreach (var home in new[] { A, B })
            foreach (var kind in new[] { Here, Shared }) await AskAsync(memory, home, "old", kind);
        Assert.Equal(new[] { A, B }.Order(), memory.HomesWith(Here).Order());
        memory.ForgetOwn(but: Here.What);
        using (CurrentHome.Be(B)) memory.ForgetOwnOf("a.other");
        foreach (var home in new[] { A, B }) Assert.Equal("old", (await AskAsync(memory, home, "new")).Said);
        using (CurrentHome.Be(A)) memory.ForgetOwnOf(Here.What);
        Assert.Equal(["next", "old"], [(await AskAsync(memory, A, "next")).Said, (await AskAsync(memory, B, "new")).Said]);
        memory.ForgetOwn();
        foreach (var home in new[] { A, B })
        {
            Assert.Equal("new", (await AskAsync(memory, home, "new")).Said);
            Assert.Equal("old", (await AskAsync(memory, home, "new", Shared)).Said);
        }
    }
}
