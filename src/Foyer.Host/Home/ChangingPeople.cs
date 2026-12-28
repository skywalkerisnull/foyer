using Foyer.Host.Infrastructure;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>
/// One change at a time to who's who: removing, merging, linking, moving a sign-in, saying who one is, confirming it, and what someone may do. A merge or removal holds
/// it from its first question to its last, on a connection of its own, as every part is asked in between. Signing in doesn't wait for it, only for
/// <see cref="PersonDirectory.OneAtATimeAsync"/>, which nothing holds while a part is asked; one that needs both takes this first.
/// </summary>
public sealed class ChangingPeople(NpgsqlDataSource data)
{
    private const long Lock = 0x466f7965_57686f73; // "FoyeWhos"
    /// <summary>For the turn: longer, and whoever waits is told to try again.</summary>
    private const string Wait = "5s";

    /// <summary>Until it's disposed of, or this container goes.</summary>
    public async Task<IAsyncDisposable> BeginAsync(CancellationToken ct)
    {
        var connection = await data.OpenConnectionAsync(ct);
        try
        {
            var transaction = await connection.BeginTransactionAsync(ct);
            await using var command = new NpgsqlCommand($"SET LOCAL lock_timeout = '{Wait}'; SELECT pg_advisory_xact_lock({Lock})", connection, transaction);
            await command.ExecuteNonQueryAsync(ct);
            return new Turn(connection, transaction);
        }
        catch (Exception ex)
        {
            await connection.DisposeAsync();
            if (ex is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable }) throw RpcErrors.FailedPrecondition("Someone is changing who's who just now. Try again in a moment.");
            throw;
        }
    }

    /// <summary>Whether someone has the turn now.</summary>
    public async Task<bool> IsTakenAsync(CancellationToken ct)
    {
        // A lock's number is kept in two halves.
        await using var command = data.CreateCommand($"SELECT EXISTS (SELECT FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 1 AND database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND classid = {Lock >> 32} AND objid = {Lock & 0xffffffff})");
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private sealed class Turn(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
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

            await connection.DisposeAsync();
        }
    }
}
