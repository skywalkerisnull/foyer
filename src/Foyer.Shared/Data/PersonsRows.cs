using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Foyer;

/// <summary>A column that names a person by their id.</summary>
public sealed record PersonColumn(IEntityType Type, IProperty Column)
{
    public override string ToString() => $"{Type.GetTableName()}.{Column.GetColumnName()}";
}

/// <summary>One person's rows, in tables that are known only by the model: for what's done to everything that names somebody, so that none is forgotten.</summary>
public static class PersonsRows
{
    /// <summary>Every column with a foreign key to people.</summary>
    /// <typeparam name="TPerson">The row of a person, in this model.</typeparam>
    public static IReadOnlyList<PersonColumn> PersonColumns<TPerson>(this DbContext db) =>
        [.. db.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()).Where(k => k.PrincipalEntityType.ClrType == typeof(TPerson)).Select(k => new PersonColumn(k.DeclaringEntityType, k.Properties[0]))
            .DistinctBy(c => c.ToString()).OrderBy(c => c.ToString(), StringComparer.Ordinal)];

    /// <summary>A column without a foreign key, where the model doesn't know people.</summary>
    public static PersonColumn PersonColumn<T>(this DbContext db, string property) where T : class => db.Model.FindEntityType(typeof(T)) is { } type && type.FindProperty(property) is { } column ? new(type, column) : throw new ArgumentException($"{typeof(T).Name} has no {property}.");

    public static async Task<bool> AnyNamesAsync(this DbContext db, IEnumerable<PersonColumn> columns, Guid person, CancellationToken ct)
    {
        foreach (var column in columns) if (await RunAsync(nameof(CountAsync), db, column, person, person, ct) > 0) return true;
        return false;
    }

    /// <summary>
    /// Makes whatever names the first name the second. What only one row may say of a person, such as being out on a day, stays as the second has it where both do. Doing it twice is the same as once.
    /// A unique index with a filter isn't looked at: its rows have to be settled before.
    /// </summary>
    public static async Task GiveRowsAsync(this DbContext db, IEnumerable<PersonColumn> columns, Guid from, Guid to, CancellationToken ct)
    {
        if (from == to) return;
        foreach (var column in columns) await RunAsync(nameof(GiveAsync), db, column, from, to, ct);
    }

    public static async Task DeleteRowsAsync(this DbContext db, IEnumerable<PersonColumn> columns, Guid of, CancellationToken ct)
    {
        foreach (var column in columns) await RunAsync(nameof(DeleteAsync), db, column, of, of, ct);
    }

    private static Task<int> RunAsync(string how, DbContext db, PersonColumn column, Guid from, Guid to, CancellationToken ct) =>
        (Task<int>)typeof(PersonsRows).GetMethod(how, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(column.Type.ClrType, column.Column.ClrType).Invoke(null, [db, column, from, to, ct])!;

    private static Task<int> CountAsync<T, TId>(DbContext db, PersonColumn column, Guid who, Guid _, CancellationToken ct) where T : class => db.Set<T>().Where(Names<T, TId>(column, who)).Take(1).CountAsync(ct);

    private static Task<int> DeleteAsync<T, TId>(DbContext db, PersonColumn column, Guid from, Guid _, CancellationToken ct) where T : class => db.Set<T>().Where(Names<T, TId>(column, from)).ExecuteDeleteAsync(ct);

    private static async Task<int> GiveAsync<T, TId>(DbContext db, PersonColumn column, Guid from, Guid to, CancellationToken ct) where T : class
    {
        foreach (var with in OnePerPerson(column)) await db.Set<T>().Where(Twice<T, TId>(db, column, with, from, to)).ExecuteDeleteAsync(ct);
        var (person, theirs) = (column.Column.Name, (TId)(object)to);
        return await db.Set<T>().Where(Names<T, TId>(column, from)).ExecuteUpdateAsync(s => s.SetProperty(r => EF.Property<TId>(r, person), theirs), ct);
    }

    /// <summary>What else is in each key or unique index with the person: there's one row of a person for each.</summary>
    private static IEnumerable<IReadOnlyList<IProperty>> OnePerPerson(PersonColumn column) =>
        column.Type.GetKeys().Select(k => k.Properties).Concat(column.Type.GetIndexes().Where(i => i.IsUnique && i.GetFilter() is null).Select(i => (IReadOnlyList<IProperty>)[.. i.Properties.Cast<IProperty>()]))
            .Where(p => p.Contains(column.Column)).Select(p => (IReadOnlyList<IProperty>)[.. p.Where(x => x != column.Column)]);

    private static Expression<Func<T, bool>> Names<T, TId>(PersonColumn column, Guid who)
    {
        var row = Expression.Parameter(typeof(T));
        return Expression.Lambda<Func<T, bool>>(Is<TId>(row, column, who), row);
    }

    /// <summary>The first's rows that the second has already, by what else there's one for each of.</summary>
    private static Expression<Func<T, bool>> Twice<T, TId>(DbContext db, PersonColumn column, IReadOnlyList<IProperty> with, Guid from, Guid to) where T : class
    {
        var (row, other) = (Expression.Parameter(typeof(T)), Expression.Parameter(typeof(T)));
        var same = with.Aggregate((Expression)Is<TId>(other, column, to), (all, p) => Expression.AndAlso(all, Same(p, Value(other, p), Value(row, p))));
        var has = Expression.Call(typeof(Queryable), nameof(Queryable.Any), [typeof(T)], ((IQueryable)db.Set<T>()).Expression, Expression.Quote(Expression.Lambda<Func<T, bool>>(same, other)));
        return Expression.Lambda<Func<T, bool>>(Expression.AndAlso(Is<TId>(row, column, from), has), row);
    }

    /// <summary>In a unique index two that are empty aren't the same.</summary>
    private static BinaryExpression Same(IProperty property, Expression one, Expression other) =>
        property.IsNullable ? Expression.AndAlso(Expression.NotEqual(one, Expression.Constant(null, property.ClrType)), Expression.Equal(one, other)) : Expression.Equal(one, other);

    private static BinaryExpression Is<TId>(Expression row, PersonColumn column, Guid who) => Expression.Equal(Value(row, column.Column), Expression.Constant((TId)(object)who, typeof(TId)));

    private static MethodCallExpression Value(Expression row, IProperty property) => Expression.Call(typeof(EF), nameof(EF.Property), [property.ClrType], row, Expression.Constant(property.Name));
}
