using System.Linq.Expressions;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Foyer;

/// <summary>
/// Adding rows that may be there already, and many at once: what EF Core has no words for. Tables, columns and conversions come from the model.
/// They go straight to the database in the caller's transaction, if it has one, and the context doesn't track them.
/// </summary>
/// <remarks>For a running total, add the row at nought with <see cref="InsertMissingAsync{T}"/>, then add to it with <c>ExecuteUpdateAsync</c>.</remarks>
public static class Upserts
{
    /// <summary>PostgreSQL takes 65,535 values in one statement.</summary>
    internal const int MostValues = 60_000;

    /// <summary>Adds them, or changes the one that's there.</summary>
    /// <param name="db">The part's context.</param>
    /// <param name="rows">No two may have the same <paramref name="on"/>.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="on">What makes two the same: <c>x => new { x.Night, x.Subject }</c>. The primary key when left out.</param>
    /// <param name="change">What to change on the one that's there. Everything but <paramref name="on"/> and the primary key when left out.</param>
    /// <returns>How many were added or changed.</returns>
    public static Task<int> UpsertAllAsync<T>(this DbContext db, IEnumerable<T> rows, CancellationToken ct, Expression<Func<T, object?>>? on = null, Expression<Func<T, object?>>? change = null) where T : class =>
        WriteAsync(db, rows, on, change, Else.Change, ct);

    /// <inheritdoc cref="UpsertAllAsync{T}"/>
    public static Task<int> UpsertAsync<T>(this DbContext db, T row, CancellationToken ct, Expression<Func<T, object?>>? on = null, Expression<Func<T, object?>>? change = null) where T : class =>
        db.UpsertAllAsync([row], ct, on, change);

    /// <summary>Adds those that aren't there, by any of the table's unique keys, and leaves the rest as they are.</summary>
    /// <returns>How many were added.</returns>
    public static Task<int> InsertAllMissingAsync<T>(this DbContext db, IEnumerable<T> rows, CancellationToken ct) where T : class => WriteAsync(db, rows, null, null, Else.Leave, ct);

    /// <inheritdoc cref="InsertAllMissingAsync{T}"/>
    public static Task<int> InsertMissingAsync<T>(this DbContext db, T row, CancellationToken ct) where T : class => db.InsertAllMissingAsync([row], ct);

    /// <summary>Adds many without tracking each: one that's there already is refused, as saving it would be.</summary>
    public static Task<int> BulkInsertAsync<T>(this DbContext db, IEnumerable<T> rows, CancellationToken ct) where T : class => WriteAsync(db, rows, null, null, Else.Refuse, ct);

    private enum Else { Refuse, Leave, Change }

    private static async Task<int> WriteAsync<T>(DbContext db, IEnumerable<T> rows, Expression<Func<T, object?>>? on, Expression<Func<T, object?>>? change, Else otherwise, CancellationToken ct) where T : class
    {
        ArgumentNullException.ThrowIfNull(db);
        var all = rows.ToList();
        if (all.Count == 0) return 0;
        var type = db.Model.FindEntityType(typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} isn't in {db.GetType().Name}.");
        if (type.GetTableMappings().ToList() is not [{ Table: { } table }] || type.GetDirectlyDerivedTypes().Any() || type.BaseType is not null)
            throw new NotSupportedException($"{typeof(T).Name} isn't a table of its own.");
        var at = StoreObjectIdentifier.Table(table.Name, table.Schema);
        var sql = db.GetService<ISqlGenerationHelper>();
        string Column(IProperty p) => sql.DelimitIdentifier(p.GetColumnName(at) ?? throw new NotSupportedException($"{p.Name} has no column."));

        // The database's own (a counted number, xmin, a sum) aren't given to it, unless a key was made here.
        var key = type.FindPrimaryKey()?.Properties ?? throw new NotSupportedException($"{typeof(T).Name} has no key.");
        var given = type.GetProperties().Where(p => p.GetComputedColumnSql(at) is null && !p.ValueGenerated.HasFlag(ValueGenerated.OnUpdate) && !Counted(p, all)).ToList();
        if (given.FirstOrDefault(p => p.IsShadowProperty()) is { } shadow) throw new NotSupportedException($"{typeof(T).Name}'s {shadow.Name} isn't on the class, so it can't be read from one.");

        var ending = "";
        if (otherwise == Else.Leave) ending = " ON CONFLICT DO NOTHING";
        else if (otherwise == Else.Change)
        {
            var same = on is null ? key : Named(type, on);
            var changed = change is null ? given.Except(same).Except(key).ToList() : Named(type, change);
            if (changed.Count == 0) throw new InvalidOperationException("There's nothing to change: InsertMissingAsync leaves what's there.");
            ending = $" ON CONFLICT ({string.Join(", ", same.Select(Column))}) DO UPDATE SET {string.Join(", ", changed.Select(p => $"{Column(p)} = excluded.{Column(p)}"))}";
        }

        var start = $"INSERT INTO {sql.DelimitIdentifier(table.Name, table.Schema)} ({string.Join(", ", given.Select(Column))}) VALUES ";
        var written = 0;
        var chunks = all.Chunk(Math.Max(1, MostValues / given.Count)).ToList();
        // All of them or none.
        await using var own = chunks.Count > 1 && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        foreach (var chunk in chunks)
        {
            var (text, values) = (new StringBuilder(start), new List<object>(chunk.Length * given.Count));
            await using var made = db.Database.GetDbConnection().CreateCommand();
            for (var r = 0; r < chunk.Length; r++)
            {
                text.Append(r == 0 ? "(" : ", (");
                for (var c = 0; c < given.Count; c++)
                {
                    var name = $"p{values.Count}";
                    // The column's own type and conversion, as when EF Core saves it.
                    values.Add(given[c].GetRelationalTypeMapping().CreateParameter(made, name, given[c].GetGetter().GetClrValue(chunk[r]), given[c].IsNullable));
                    text.Append(c == 0 ? "@" : ", @").Append(name);
                }

                text.Append(')');
            }

            // Braces in a name would be read as a place for a value.
            written += await db.Database.ExecuteSqlRawAsync(text.Append(ending).Replace("{", "{{").Replace("}", "}}").ToString(), values, ct);
        }

        if (own is not null) await own.CommitAsync(ct);
        return written;
    }

    // A number the database counts, left at nought.
    private static bool Counted<T>(IProperty p, List<T> rows) where T : class =>
        p.ValueGenerated.HasFlag(ValueGenerated.OnAdd) && (p.IsShadowProperty() || rows.TrueForAll(r => Equals(p.GetGetter().GetClrValue(r), p.Sentinel)));

    private static List<IProperty> Named<T>(IEntityType type, Expression<Func<T, object?>> which)
    {
        var body = which.Body is UnaryExpression { NodeType: ExpressionType.Convert } boxed ? boxed.Operand : which.Body;
        var members = body is NewExpression many ? many.Arguments : [body];
        return [.. members.Select(m => m is MemberExpression { Member: var x } && type.FindProperty(x.Name) is { } p ? p : throw new ArgumentException($"{m} isn't a column of {typeof(T).Name}."))];
    }
}
