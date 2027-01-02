using System.Collections.Frozen;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// The accounts marked as running Foyer: the one that used the server's first code, and those the server's <c>foyer runners</c> added. Beside <c>Foyer:RunBy</c>, either is enough. No page gives the mark.
/// It's looked at when an adult asks for something and never by the clock, and what was found is used again for two seconds.
/// </summary>
internal sealed class Runners(IServiceScopeFactory scopes, TimeProvider clock, ILogger<Runners> log)
{
    private static readonly TimeSpan Kept = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim one = new(1, 1);
    private Found found = new(FrozenSet<string>.Empty, DateTimeOffset.MinValue);

    private sealed record Found(FrozenSet<string> Subjects, DateTimeOffset At);

    public async Task<bool> AreAsync(string subject, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (IsFresh(found, now)) return found.Subjects.Contains(subject);
        await one.WaitAsync(ct);
        try
        {
            if (!IsFresh(found, now))
            {
                await using var scope = scopes.CreateAsyncScope();
                var marked = await scope.ServiceProvider.GetRequiredService<AccountsDbContext>().Accounts.Where(a => a.RunsFoyer).Select(a => a.Subject).ToListAsync(ct);
                found = new(marked.ToFrozenSet(StringComparer.Ordinal), now);
            }
        }
        catch (Exception e) when (e is System.Data.Common.DbException or TimeoutException or InvalidOperationException)
        {
            // Nobody by this, until it answers. Everything else of Foyer goes on.
            log.LogWarning("Who runs Foyer couldn't be looked up: {Kind}.", e.GetType().Name);
            found = new(FrozenSet<string>.Empty, now);
        }
        finally
        {
            one.Release();
        }

        return found.Subjects.Contains(subject);
    }

    private static bool IsFresh(Found found, DateTimeOffset now) => now - found.At < Kept;
}
