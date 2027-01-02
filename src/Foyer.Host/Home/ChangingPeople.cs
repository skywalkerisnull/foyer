using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>
/// One change at a time to who's who: removing, merging, linking, moving a sign-in, saying who one is, confirming it, and what someone may do. A merge or removal holds
/// it from its first question to its last, on a connection of its own, as every part is asked in between. Signing in doesn't wait for it, only for
/// <see cref="PersonDirectory.OneAtATimeAsync"/>, which nothing holds while a part is asked; one that needs both takes this first.
/// </summary>
public sealed class ChangingPeople(IServiceScopeFactory scopes)
{
    private const string Name = "home.who";
    /// <summary>For the turn: longer, and whoever waits is told to try again.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>Until it's disposed of, or this container goes.</summary>
    public async Task<IAsyncDisposable> BeginAsync(CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.WaitAtMostAsync(Wait, ct);
            await db.TakeTurnAsync(Name, ct);
            return new Turn(scope, transaction);
        }
        catch (Exception ex)
        {
            await scope.DisposeAsync();
            if (ex is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable } or { InnerException: PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable } }) throw RpcErrors.FailedPrecondition("Someone is changing who's who just now. Try again in a moment.");
            throw;
        }
    }

    /// <summary>Whether someone has the turn now.</summary>
    public async Task<bool> IsTakenAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HomeDbContext>().IsTurnTakenAsync(Name, ct);
    }

    private sealed class Turn(AsyncServiceScope scope, IDbContextTransaction transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            // Nothing was written. Were the connection lost, the turn went with it, and what was done stands.
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
            {
            }

            await scope.DisposeAsync();
        }
    }
}
