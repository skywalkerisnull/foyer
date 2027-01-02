using Foyer;
using Microsoft.Extensions.Caching.Memory;

namespace Feeding.Services;

/// <summary>
/// Server-side idempotency for "create row" service methods. Each sheet/form
/// instance generates a unique <see cref="Guid"/> when it opens; that key
/// rides with every Save call. When the create method calls
/// <see cref="RunIdempotentAsync{T}(string, Guid?, Func{Task{T}})"/>, the
/// service:
///   - returns the cached row when the same key has been processed already
///     (covers tap-twice, network retry, cross-tab race)
///   - otherwise runs the supplied delegate and caches its result
///
/// The cache is process-local <see cref="IMemoryCache"/> with a short TTL —
/// long enough that retries land inside the window, short enough that the
/// memory footprint stays trivial.
///
/// Passing <c>null</c> as the submission key disables the guard for that
/// call, preserving the pre-nonce behaviour for callers that haven't been
/// updated (background jobs, tests, imports).
/// </summary>
public class SubmissionDedupService
{
    private readonly IMemoryCache _cache;

    /// <summary>How long a (operation, submissionKey) pair is remembered.</summary>
    public Func<TimeSpan> TimeToLive { get; init; } = () => TimeSpan.FromMinutes(5);

    public SubmissionDedupService(IMemoryCache cache)
    {
        _cache = cache;
    }

    /// <summary>
    /// Runs <paramref name="create"/> at most once per
    /// (<paramref name="operation"/>, <paramref name="submissionKey"/>) pair
    /// within the <see cref="TimeToLive"/> window. On a hit the cached
    /// result is returned without invoking the delegate.
    /// </summary>
    public async Task<T> RunIdempotentAsync<T>(
        string operation,
        Guid? submissionKey,
        Func<Task<T>> create) where T : class
    {
        if (submissionKey is null)
        {
            return await create();
        }

        var cacheKey = MakeKey(operation, submissionKey.Value);
        if (_cache.TryGetValue(cacheKey, out T? cached) && cached is not null)
        {
            return cached;
        }

        var result = await create();
        _cache.Set(cacheKey, result, TimeToLive());
        return result;
    }

    private static string MakeKey(string operation, Guid submissionKey) =>
        // Whose it is as well: the same key sent for another child, or in another home, isn't answered with this one's record.
        $"dup:{operation}:{CurrentHome.Id:N}:{Data.WhoseRecords.BabyOrNull}:{submissionKey:N}";
}
