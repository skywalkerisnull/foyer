using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace Foyer;

/// <summary>What <see cref="PartDbContext"/> adds to every home's table.</summary>
public static class HomesApart
{
    /// <summary>The filter's name. <c>IgnoreQueryFilters</c> names which it leaves out, so this one stays; one that leaves out every filter isn't allowed (<c>HomeFilterTests</c>).</summary>
    public const string Filter = "home";

    /// <summary>The property and the column of every row that's a home's. No class has it: nothing in a part reads or writes it.</summary>
    public const string Property = "HouseholdId";
    public const string Column = "household_id";

    private static readonly MethodInfo Of = typeof(EF).GetMethod(nameof(EF.Property))!.MakeGenericMethod(typeof(Guid));

    internal static void Keep(ModelBuilder model, PartDbContext context)
    {
        // What only a property that's ignored has is still among them, with no key. EF Core takes it out once it's done here, unless it's named.
        foreach (var type in model.Model.GetEntityTypes().Where(t => (t.FindPrimaryKey() is not null || t.IsKeyless) && !t.IsOwned() && t.BaseType is null && t.GetTableName() is not null && !context.Installations.ContainsKey(t.ClrType) && !context.HasNoHomeYet(t.ClrType)).ToList())
        {
            if (type.GetDeclaredQueryFilters().Any(f => f.Key is null)) throw new InvalidOperationException($"{type.ClrType.Name}'s own filter has no name, and would be lost beside the home's: give it one.");
            // The table between two that have many of each other may have no class, only a name.
            var entity = type.HasSharedClrType ? model.SharedTypeEntity(type.Name, type.ClrType) : model.Entity(type.ClrType);
            if (type.FindProperty(Property) is null) entity.Property<Guid>(Property).HasColumnName(Column).ValueGeneratedOnAdd().HasValueGenerator<TheHome>()
                // In the WHERE of each change, so a row that was never read, only named by its id, can't be another home's either.
                .IsConcurrencyToken();
            var row = Expression.Parameter(type.ClrType, "row");
            entity.HasQueryFilter(Filter, Expression.Lambda(Expression.Equal(Expression.Convert(Expression.Call(Of, row, Expression.Constant(Property)), typeof(Guid?)),
                Expression.Property(Expression.Constant(context, context.GetType()), typeof(PartDbContext), nameof(PartDbContext.HomeAsking))), row));
        }
    }

    /// <summary>Whether it's a home's, with the home in it.</summary>
    public static bool IsKeptApart(this IReadOnlyEntityType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.GetDeclaredQueryFilters().Any(f => f.Key == Filter);
    }

    /// <summary>A new row is the home's that it's made in. It's the row's own from then on, and looked at again as it's saved.</summary>
    private sealed class TheHome : ValueGenerator<Guid>
    {
        public override bool GeneratesTemporaryValues => false;
        public override Guid Next(EntityEntry entry) => CurrentHome.Id;
    }
}
