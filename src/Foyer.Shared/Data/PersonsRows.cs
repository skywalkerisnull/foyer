using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Foyer;

/// <summary>One person's rows, in a table that's known only by the model: for what's done to every table that names somebody.</summary>
public static class PersonsRows
{
    /// <summary>Makes them another's.</summary>
    /// <param name="person">The column that names them, a <see cref="Guid"/>.</param>
    public static Task<int> GiveRowsAsync(this DbContext db, IEntityType type, IProperty person, Guid from, Guid to, CancellationToken ct) => RunAsync(nameof(GiveAsync), db, type, person, from, to, ct);

    public static Task<int> DeleteRowsAsync(this DbContext db, IEntityType type, IProperty person, Guid of, CancellationToken ct) => RunAsync(nameof(DeleteAsync), db, type, person, of, of, ct);

    private static Task<int> RunAsync(string how, DbContext db, IEntityType type, IProperty person, Guid from, Guid to, CancellationToken ct) =>
        (Task<int>)typeof(PersonsRows).GetMethod(how, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type.ClrType, person.ClrType).Invoke(null, [db, person.Name, from, to, ct])!;

    private static Task<int> GiveAsync<T, TId>(DbContext db, string person, Guid from, Guid to, CancellationToken ct) where T : class
    {
        var theirs = (TId)(object)to;
        return db.Set<T>().Where(Of<T, TId>(person, from)).ExecuteUpdateAsync(s => s.SetProperty(r => EF.Property<TId>(r, person), theirs), ct);
    }

    private static Task<int> DeleteAsync<T, TId>(DbContext db, string person, Guid from, Guid to, CancellationToken ct) where T : class => db.Set<T>().Where(Of<T, TId>(person, from)).ExecuteDeleteAsync(ct);

    private static Expression<Func<T, bool>> Of<T, TId>(string person, Guid who)
    {
        var row = Expression.Parameter(typeof(T));
        return Expression.Lambda<Func<T, bool>>(Expression.Equal(Expression.Call(typeof(EF), nameof(EF.Property), [typeof(TId)], row, Expression.Constant(person)), Expression.Constant((TId)(object)who, typeof(TId))), row);
    }
}
