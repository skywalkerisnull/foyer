using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Foyer;

public static class CommandsOfItsOwn
{
    /// <summary>For the few who write a command themselves: on the context's connection and in its transaction, for the home this is done for, and looking where the part does.</summary>
    /// <param name="within">How long it may take, when that isn't as usual.</param>
    public static DbCommand CommandOfItsOwn(this DbContext db, string sql, TimeSpan? within = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var says = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors?.OfType<SaysTheHome>().SingleOrDefault()
            ?? throw new InvalidOperationException($"{db.GetType().Name} wasn't added by ModuleDatabase, so nothing says which home it's for.");
        var command = db.Database.GetDbConnection().CreateCommand();
        if (within is { } time) command.CommandTimeout = (int)time.TotalSeconds;
        (command.Transaction, command.CommandText) = (db.Database.CurrentTransaction?.GetDbTransaction(), says.InFrontOf(sql, command.CommandTimeout));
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
/// <param name="longest">How long a question may take, in seconds: <see cref="DatabaseSettings.QuestionLongest"/>. Asked each time. Nothing is said of it at nought.</param>
public sealed class SaysTheHome(string schemas, Func<int>? longest = null) : DbCommandInterceptor
{
    /// <summary>What the policies read.</summary>
    public const string Setting = "foyer.household";

    /// <param name="own">How long who asks waits, in seconds: what's longer than usual is so on purpose, and nought is for ever.</param>
    private string Words(int own)
    {
        var most = longest?.Invoke() ?? 0;
        // In thousandths, and only ever a number. Said again each time, as what a connection was told before holds until it's given back.
        var stop = most <= 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" SET statement_timeout TO {(own <= 0 ? 0 : own > ModuleDatabase.UsualTimeout ? Math.Max(own, most) : most) * 1000L};");
        return $"SET {Setting} TO '{CurrentHome.IdOrNone?.ToString("D")}'; SET search_path TO {schemas};{stop}\n";
    }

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
    internal string InFrontOf(string sql, int own) => Words(own) + sql;

    private static bool IsSave(CommandEventData of) => of.CommandSource == CommandSource.SaveChanges;

    private void InFront(DbCommand command, CommandEventData of)
    {
        // The owner's, for every home at once, on a connection that looks in the right schema by itself (ModuleDatabase.MigrateAsync). Some can't have anything beside them in a message.
        if (of.CommandSource != CommandSource.Migrations) command.CommandText = Words(command.CommandTimeout) + command.CommandText;
    }

    /// <summary>EF Core counts the answers to a save, so nothing can go in front of it.</summary>
    private DbCommand Before(DbCommand save)
    {
        var command = save.Connection!.CreateCommand();
        (command.Transaction, command.CommandTimeout, command.CommandText) = (save.Transaction, save.CommandTimeout, Words(save.CommandTimeout));
        return command;
    }
}
