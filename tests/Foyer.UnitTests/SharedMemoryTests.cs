using System.Collections.Concurrent;
using System.Text;
using Foyer.Host.Remembering;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Foyer.UnitTests;

/// <summary>What's behind the memory of several containers: locked, and never a reason for anything to fail. With the real one: ValkeyTests.</summary>
public sealed class SharedMemoryTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private static readonly Remembered<string> Kind = new("a.shared", TimeSpan.FromHours(1), s => s.Length) { Shared = true };

    private readonly Store store = new();
    private readonly Lines log = new();
    private readonly IDataProtectionProvider keys = new EphemeralDataProtectionProvider();
    private readonly LoggerFactory logs;

    public SharedMemoryTests() => logs = new([log]);
    public void Dispose() => logs.Dispose();

    private SharedMemory Container(IDataProtectionProvider? with = null) => new(store, () => store.IsThere, () => with ?? keys, () => logs);

    private async Task<HomeMemory> StartAsync(IDataProtectionProvider? with = null)
    {
        var shared = Container(with);
        await shared.LookAsync(Ct);
        return new(() => 1 << 20, shared, "1", () => logs);
    }

    private static async Task<string> AskAsync(HomeMemory memory, Guid home, string answer, string key = "7")
    {
        using var _ = CurrentHome.Be(home);
        return await memory.OfAsync(Kind, key, _ => Task.FromResult(answer), Ct);
    }

    [Fact]
    public async Task Another_container_reads_it_and_whoever_looks_in_the_store_cant()
    {
        using var one = await StartAsync();
        using var two = await StartAsync();
        Assert.Equal("Oats and Alex", await AskAsync(one, A, "Oats and Alex"));
        Assert.Equal("Oats and Alex", await AskAsync(two, A, "worked out again"));
        Assert.Equal("B's", await AskAsync(two, B, "B's"));
        Assert.DoesNotContain(store.Held, h => Encoding.UTF8.GetString(h.Value).Contains("Oats", StringComparison.Ordinal) || Encoding.Unicode.GetString(h.Value).Contains("Oats", StringComparison.Ordinal));
        // Names say which home and which kind, and nothing anybody typed.
        Assert.All(store.Held.Keys, k => Assert.Matches("^(foyer/keys|__MSFT_HCT__.*|[0-9a-f]{32}/a\\.shared/r1/7)$", k));
    }

    /// <summary>Whoever can write in the store could otherwise give one home what another has, or what nobody has.</summary>
    [Fact]
    public async Task What_is_put_under_another_name_or_changed_counts_as_not_there()
    {
        using (var one = await StartAsync())
        {
            await AskAsync(one, A, "A's");
            await AskAsync(one, B, "B's");
        }

        var (a, b) = ($"{A:N}/a.shared/r1/7", $"{B:N}/a.shared/r1/7");
        store.Held[b] = store.Held[a];
        store.Held[a] = [.. store.Held[a][..^1], (byte)(store.Held[a][^1] ^ 1)];
        using var two = await StartAsync();
        Assert.Equal("read", await AskAsync(two, A, "read"));
        Assert.Equal("read too", await AskAsync(two, B, "read too"));
    }

    [Fact]
    public async Task While_it_is_away_everything_is_read_and_thats_said_once()
    {
        var shared = Container();
        await shared.LookAsync(Ct);
        using var memory = new HomeMemory(() => 1 << 20, shared, "1", () => logs);
        await AskAsync(memory, A, "one");
        store.Fails = true;
        for (var i = 0; i < 20; i++) Assert.Equal($"{i}", await AskAsync(memory, Guid.NewGuid(), $"{i}"));
        Assert.Equal("one", await AskAsync(memory, A, "two"));
        Assert.False(shared.IsInUse);
        Assert.StartsWith("Warning: Valkey doesn't answer", Assert.Single(log.Said), StringComparison.Ordinal);
        // After the first failure nobody asks it again until it has been looked for.
        var asked = store.Asked;
        await AskAsync(memory, B, "B's");
        Assert.Equal(asked, store.Asked);
        await shared.LookAsync(Ct);
        Assert.Single(log.Said);

        store.Fails = false;
        await shared.LookAsync(Ct);
        Assert.True(shared.IsInUse);
        Assert.Equal(2, log.Said.Count);
        Assert.StartsWith("Information: ", log.Said.Last(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Not_knowing_whether_a_home_was_forgotten_isnt_taken_for_no()
    {
        var shared = Container();
        await shared.LookAsync(Ct);
        store.Fails = true;
        await Assert.ThrowsAsync<AwayException>(() => shared.GetAsync("__MSFT_HCT__" + A, Ct));
        await Assert.ThrowsAsync<AwayException>(() => shared.GetAsync("__MSFT_HCT__" + A, Ct));
        Assert.Null(await shared.GetAsync("anything", Ct));
    }

    /// <summary>It would look well, and every single thing would be read from the database after all.</summary>
    [Fact]
    public async Task Containers_with_keys_of_their_own_are_told_so_loudly_and_the_second_does_without()
    {
        var (one, two) = (Container(), Container(new EphemeralDataProtectionProvider()));
        await one.LookAsync(Ct);
        await two.LookAsync(Ct);
        await one.LookAsync(Ct);
        await two.LookAsync(Ct);
        Assert.Equal((true, false), (one.IsInUse, two.IsInUse));
        var said = Assert.Single(log.Said);
        Assert.StartsWith("Error: ", said, StringComparison.Ordinal);
        Assert.Contains("DataProtection__KeysPath", said, StringComparison.Ordinal);
        await two.SetAsync("anything", [1], new(), Ct);
        Assert.DoesNotContain("anything", store.Held.Keys);

        // The one with the other keys has gone, and its mark with it.
        store.Held.Clear();
        await two.LookAsync(Ct);
        Assert.True(two.IsInUse);
    }

    private static IConfiguration Said(params (string Key, string? Value)[] said) => new ConfigurationBuilder().AddInMemoryCollection(said.Select(s => KeyValuePair.Create(s.Key, s.Value))).Build();

    [Fact]
    public void Nothing_said_is_this_containers_memory_alone()
    {
        foreach (var said in new[] { null, "", "memory", "Memory" })
        {
            var chosen = new ChosenMemory(Said(("Memory:Store", said), ("Memory:Address", "valkey:6379")));
            Assert.Equal((null, null), (chosen.Valkey, chosen.Doubt));
        }
    }

    [Theory]
    [InlineData("valky", "valkey:6379", "/keys", "Memory__Store")]
    [InlineData("valkey", "", "/keys", "Memory__Address")]
    [InlineData("valkey", "valkey:6379", "", "DataProtection__KeysPath")]
    [InlineData("valkey", "valkey:6379,nonsense=secret-words", "/keys", "Memory__Address")]
    public void What_cant_be_used_is_said_by_the_name_of_whats_wrong_and_not_what_it_says(string store, string address, string folder, string names)
    {
        var chosen = new ChosenMemory(Said(("Memory:Store", store), ("Memory:Address", address), ("DataProtection:KeysPath", folder)));
        Assert.Null(chosen.Valkey);
        Assert.Contains(names, chosen.Doubt, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-words", chosen.Doubt, StringComparison.Ordinal);
    }

    [Fact]
    public void An_address_and_a_password_are_enough()
    {
        var chosen = new ChosenMemory(Said(("Memory:Store", "valkey"), ("Memory:Address", "valkey:6379"), ("Memory:Password", "a,b=c"), ("DataProtection:KeysPath", "/keys")));
        Assert.Equal("a,b=c", chosen.Valkey!.Password);
        Assert.Single(chosen.Valkey.EndPoints);
        // A page doesn't wait for a server that's away.
        Assert.Equal((false, BacklogPolicy.FailFast), (chosen.Valkey.AbortOnConnectFail, chosen.Valkey.BacklogPolicy));
    }

    /// <summary>In place of Valkey.</summary>
    private sealed class Store : IDistributedCache
    {
        public ConcurrentDictionary<string, byte[]> Held { get; } = new();
        public bool IsThere => true;
        public bool Fails { get; set; }
        public int Asked;

        private Task<T> Do<T>(Func<T> what)
        {
            Interlocked.Increment(ref Asked);
            return Fails ? Task.FromException<T>(new TimeoutException("secret-words")) : Task.FromResult(what());
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Do(() => Held.GetValueOrDefault(key));
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Do(() => Held[key] = value);
        public Task RemoveAsync(string key, CancellationToken token = default) => Do(() => Held.TryRemove(key, out _));
        public Task RefreshAsync(string key, CancellationToken token = default) => Do(() => true);
        public byte[]? Get(string key) => throw new NotSupportedException();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new NotSupportedException();
        public void Refresh(string key) => throw new NotSupportedException();
        public void Remove(string key) => throw new NotSupportedException();
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Said { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Said.Enqueue($"{logLevel}: {formatter(state, exception)}");
        public void Dispose()
        {
        }
    }
}
