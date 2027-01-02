using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer;

public static class CommandsOfItsOwn
{
    /// <summary>For the few who write a command themselves: on the context's connection and in its transaction, for the home this is done for, and looking where the part does.</summary>
    public static DbCommand CommandOfItsOwn(this DbContext db, string sql)
    {
        ArgumentNullException.ThrowIfNull(db);
        var says = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors?.OfType<SaysTheHome>().SingleOrDefault()
            ?? throw new InvalidOperationException($"{db.GetType().Name} wasn't added by ModuleDatabase, so nothing says which home it's for.");
        var command = db.Database.GetDbConnection().CreateCommand();
        says.Hear(command.Connection);
        (command.Transaction, command.CommandText) = (db.Database.CurrentTransaction?.GetDbTransaction(), says.InFrontOf(sql));
        return command;
    }
}

/// <summary>
/// Tells PostgreSQL which home each question is for (ADR-0028, section 4), and in which schemas to look, as every part shares one pool. Both go in front of the question, in the same message, so it
/// costs no trip. Without a home it says that there's none, and a policy then lets nothing through.
/// </summary>
/// <remarks>
/// It's said with every question, and it isn't remembered what a connection was told. PostgreSQL takes back what was said in anything that's undone, and EF Core doesn't tell of all of that: a transaction
/// let go of without a word, a savepoint of somebody's own SQL. Nor does a connection that's kept open notice that the home is another now.
/// </remarks>
/// <param name="schemas">As <c>search_path</c> has them.</param>
/// <param name="log">Where it's said when something was asked for no home.</param>
public sealed class SaysTheHome(string schemas, ILogger? log = null) : DbCommandInterceptor
{
    /// <summary>What the policies read.</summary>
    public const string Setting = "foyer.household";

    private static readonly ConditionalWeakTable<DbConnection, object> Listening = [];

    /// <summary>With no home said, a policy that's asked says so (<see cref="HomePolicies"/>). What's the installation's has none, and may be asked for nobody.</summary>
    internal void Hear(DbConnection? connection)
    {
        if (log is null || CurrentHome.IdOrNone is not null || connection is not NpgsqlConnection asked || !Listening.TryAdd(asked, this)) return;
        asked.Notice += (_, said) =>
        {
            if (said.Notice.SqlState == HomePolicies.NoHome) HomePolicies.AskedForNoHome(log, said.Notice.MessageText["Foyer asked ".Length..^" for no home".Length]);
        };
    }

    private string Words => $"SET {Setting} TO '{CurrentHome.IdOrNone?.ToString("D")}'; SET search_path TO {schemas};\n";

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        if (!IsSave(eventData)) InFront(command, eventData);
        else using (var before = Before(command)) before.ExecuteNonQuery();
        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (!IsSave(eventData)) InFront(command, eventData);
        else await using (var before = Before(command)) await before.ExecuteNonQueryAsync(cancellationToken);
        return result;
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        InFront(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        InFront(command, eventData);
        return new(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        InFront(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        InFront(command, eventData);
        return new(result);
    }

    /// <summary>The same for a command that EF Core doesn't see.</summary>
    internal string InFrontOf(string sql) => Words + sql;

    private static bool IsSave(CommandEventData of) => of.CommandSource == CommandSource.SaveChanges;

    private void InFront(DbCommand command, CommandEventData of)
    {
        Hear(command.Connection);
        // The owner's, for every home at once, on a connection that looks in the right schema by itself (ModuleDatabase.MigrateAsync). Some can't have anything beside them in a message.
        if (of.CommandSource != CommandSource.Migrations) command.CommandText = Words + command.CommandText;
    }

    /// <summary>EF Core counts the answers to a save, so nothing can go in front of it.</summary>
    private DbCommand Before(DbCommand save)
    {
        Hear(save.Connection);
        var command = save.Connection!.CreateCommand();
        (command.Transaction, command.CommandTimeout, command.CommandText) = (save.Transaction, save.CommandTimeout, Words);
        return command;
    }
}
