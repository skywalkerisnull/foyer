using System.Collections;
using System.Collections.Concurrent;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.Extensions.Caching.Distributed;
using Prospera.Contracts.V1;
using Prospera.Server.Recurring;
using Prospera.Server.Web;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests;

/// <summary>Whatever another container may have from Valkey comes back just as it was. One that doesn't would be worked out each time, and nobody would know.</summary>
public class SharedKindsTests
{
    private static readonly DateOnly Day = new(2027, 1, 2);

    public static TheoryData<object> Kinds => new((object[])
    [
        new AttentionFound([new(AttentionAbout.Budget, true, "warning", "It's \"over\"", null, "/budget?a=1&b=2", "Look"), new(AttentionAbout.Plan, false, "x", "y", "more", "/", "z", "occasion")],
            [new Occurrence { ItemId = "1", Name = "Power", PlannedCents = -12_345, ActualCents = 0, Due = new() { Year = 2027, Month = 1, Day = 2 } }], [], true),
        new List<FoundSuggestion>
        {
            new(new("key", Guid.NewGuid(), "TEXT", Frequency.Monthly, -4_200, true, Day, [new(Guid.NewGuid(), Day, -4_200, "TEXT", Guid.NewGuid())], Guid.NewGuid(), 2), RecurringKind.Bill, null),
        },
        new List<ComingBill>
        {
            new(Guid.NewGuid(), Day, "Water", 9_000, true, Frequency.Quarterly, new(Guid.NewGuid(), Day, -12_000), true, 3, "Australia/Sydney", [Guid.NewGuid(), Guid.NewGuid()], new(Guid.NewGuid(), Day, 1)) { Unless = true },
            new(Guid.NewGuid(), Day, "Rent", 9_000, false, Frequency.Weekly, null, false, null, null, []),
        },
        new SentAnswer("/there?x=é", null),
    ]);

    [Theory, MemberData(nameof(Kinds), DisableDiscoveryEnumeration = true)]
    public Task A_shared_kind_comes_back_as_it_was(object thing) => thing switch
    {
        AttentionFound found => BackAsync(found),
        List<FoundSuggestion> found => BackAsync<IReadOnlyList<FoundSuggestion>>(found),
        List<ComingBill> bills => BackAsync<IReadOnlyList<ComingBill>>(bills),
        SentAnswer answer => BackAsync(answer),
        _ => throw new ArgumentException("Nobody tries this one.", nameof(thing)),
    };

    private static async Task BackAsync<T>(T thing) where T : class
    {
        var (behind, kind) = (new Behind(), new Foyer.Remembered<T>("a.kind", TimeSpan.FromHours(1), _ => 1) { Shared = true });
        using var one = new Foyer.HomeMemory(1 << 20, behind);
        using var two = new Foyer.HomeMemory(1 << 20, behind);
        using var _ = Foyer.CurrentHome.Be(Guid.NewGuid());
        await one.KeepAsync(kind, "", thing);
        var back = await two.LookAsync(kind, "");
        Assert.NotNull(back);
        Assert.NotSame(thing, back);
        Assert.Equal(Words(thing), Words(back));
    }

    /// <summary>All there is in it, as records with lists in them aren't equal by themselves.</summary>
    private static string Words(object? thing) => thing switch
    {
        null => "-",
        string or IFormattable or bool => JsonSerializer.Serialize(thing),
        IMessage message => message.ToString()!,
        IEnumerable many => $"[{string.Join(",", many.Cast<object?>().Select(Words))}]",
        _ => $"{thing.GetType().Name}({string.Join(",", thing.GetType().GetProperties().Select(p => $"{p.Name}:{Words(p.GetValue(thing))}"))})",
    };

    private sealed class Behind : IDistributedCache
    {
        private readonly ConcurrentDictionary<string, byte[]> held = new();
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(held.GetValueOrDefault(key));
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.FromResult(held[key] = value);
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.FromResult(held.TryRemove(key, out _));
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public byte[]? Get(string key) => throw new NotSupportedException();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new NotSupportedException();
        public void Refresh(string key) => throw new NotSupportedException();
        public void Remove(string key) => throw new NotSupportedException();
    }
}
