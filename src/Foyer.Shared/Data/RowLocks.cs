using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Foyer;

/// <summary>
/// Holding rows until the transaction ends, said in LINQ: <c>db.Beds.Where(b => b.Id == id).ForUpdate()</c>. For what reads, decides and then
/// writes, where two at once would both decide on what the first is about to change. EF Core has no words for it, so the query is tagged and
/// <see cref="RowLockInterceptor"/> ends its SQL with the lock. Read more than one row in a set order, or two callers can wait on each other.
/// </summary>
public static class RowLocks
{
    internal const string Tag = "foyer:rows ";

    /// <summary>Nobody else may change, delete or lock them.</summary>
    public static IQueryable<T> ForUpdate<T>(this IQueryable<T> rows) where T : class => rows.TagWith(Tag + "UPDATE");

    /// <summary>The same, passing over rows somebody else is holding.</summary>
    public static IQueryable<T> ForUpdateSkippingHeld<T>(this IQueryable<T> rows) where T : class => rows.TagWith(Tag + "UPDATE SKIP LOCKED");

    /// <summary>As <see cref="ForUpdate"/>, though rows that point at them can still be added.</summary>
    public static IQueryable<T> ForNoKeyUpdate<T>(this IQueryable<T> rows) where T : class => rows.TagWith(Tag + "NO KEY UPDATE");

    /// <summary>Nobody may change them, and others may read them this way too.</summary>
    public static IQueryable<T> ForShare<T>(this IQueryable<T> rows) where T : class => rows.TagWith(Tag + "SHARE");

    /// <summary>Nobody may delete them: for adding a row that points at them.</summary>
    public static IQueryable<T> ForKeyShare<T>(this IQueryable<T> rows) where T : class => rows.TagWith(Tag + "KEY SHARE");
}

/// <summary>Ends a query tagged by <see cref="RowLocks"/> with its lock.</summary>
public sealed partial class RowLockInterceptor : DbCommandInterceptor
{
    public static RowLockInterceptor Instance { get; } = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Lock(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Lock(command);
        return new(result);
    }

    private static void Lock(DbCommand command)
    {
        // Tags come first, each on a line of its own.
        if (!command.CommandText.StartsWith("-- ", StringComparison.Ordinal) || Tagged().Match(command.CommandText) is not { Success: true } tag) return;
        // Outside a transaction it would be let go before the caller has read it.
        if (command.Transaction is null) throw new InvalidOperationException("Rows are held until a transaction ends, and there isn't one.");
        command.CommandText = With(command.CommandText, tag.Groups[1].Value);
    }

    /// <summary>The SQL with its lock, on the query's own table only: PostgreSQL refuses one on the far side of a left join.</summary>
    internal static string With(string sql, string strength)
    {
        var from = From().Match(sql);
        if (!from.Success) throw new InvalidOperationException("Only a plain query of one table's rows can hold them.");
        var end = strength.IndexOf(" SKIP", StringComparison.Ordinal) is var skip and >= 0 ? strength[skip..] : "";
        return $"{sql.TrimEnd().TrimEnd(';')}\nFOR {(end.Length > 0 ? strength[..^end.Length] : strength)} OF {from.Groups[1].Value}{end}";
    }

    [GeneratedRegex(@"^-- foyer:rows ([A-Z ]+?)\r?$", RegexOptions.Multiline)]
    private static partial Regex Tagged();

    // The outermost FROM starts a line, and what it names isn't a query of its own.
    [GeneratedRegex(@"^FROM (?!\()(?:""(?:[^""]|"""")+""|[^\s""])+ AS (\S+)", RegexOptions.Multiline)]
    private static partial Regex From();
}
