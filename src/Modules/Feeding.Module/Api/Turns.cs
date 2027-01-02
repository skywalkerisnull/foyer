using System.Data.Common;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Feeding.Module.Api;

/// <summary>
/// One at a time, across servers, for what's looked at and then written: two at the same moment would each find nothing in the way. All of it is one transaction on one connection (<see cref="TurnContexts"/>): with few
/// to go round, work that held one and asked for another could wait for itself (ADR-0028). So it's all kept or none of it, and whoever has a page open is told once it's kept.
/// </summary>
internal sealed class Turns(IDbContextFactory<FeedingContext> contexts, IRealTimeService changes)
{
    private readonly OneAtATime here = new();

    public async Task<T> TakeAsync<T>(string what, Func<Task<T>> act, CancellationToken ct)
    {
        // Here first, so that those waiting don't each hold a connection.
        using var mine = await here.WaitAsync(what, ct);
        T done;
        Turn held;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.TakeTurnAsync("feeding." + what, ct);
            held = new(db.Database.GetDbConnection(), transaction.GetDbTransaction());
            using (held.Begin()) done = await act();
            await transaction.CommitAsync(ct);
        }

        if (held.Changed) await changes.NotifyDataChanged();
        return done;
    }
}

/// <summary>What the work in hand has its turn by. Every context made for it meanwhile is on this connection.</summary>
internal sealed class Turn(DbConnection connection, DbTransaction transaction)
{
    private static readonly AsyncLocal<Turn?> Held = new();
    private volatile bool over;

    /// <summary>The one being had, if this is part of one.</summary>
    public static Turn? Now => Held.Value is { over: false } turn ? turn : null;

    public DbConnection Connection => connection;
    public DbTransaction Transaction => transaction;

    /// <summary>Something was saved, and nobody can see it until the turn is over.</summary>
    public bool Changed { get; set; }

    /// <summary>Until it's disposed of. Whatever was begun meanwhile and goes on by itself is then on its own.</summary>
    public IDisposable Begin()
    {
        Held.Value = this;
        return new End(this);
    }

    private sealed class End(Turn turn) : IDisposable
    {
        public void Dispose()
        {
            turn.over = true;
            Held.Value = null;
        }
    }
}

/// <summary>Contexts of their own, and during a turn all on the turn's connection and in its transaction.</summary>
internal sealed class TurnContexts(DbContextOptions<FeedingContext> options) : IDbContextFactory<FeedingContext>
{
    public FeedingContext CreateDbContext()
    {
        var db = new FeedingContext(options);
        if (Turn.Now is not { } turn) return db;
        db.Database.SetDbConnection(turn.Connection);
        db.Database.UseTransaction(turn.Transaction);
        return db;
    }
}
