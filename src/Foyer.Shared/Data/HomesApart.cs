using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace Foyer;

/// <summary>
/// Keeps homes apart in what a part asks through its context (ADR-0028, section 3): one line at the end of <c>OnModelCreating</c>, and no part writes a filter or a home. It's the first of two layers. The
/// database's policies are the second, and the one that nothing gets round.
/// </summary>
public static class HomesApart
{
    /// <summary>The filter's name. <c>IgnoreQueryFilters</c> names which it leaves out, so this one stays; one that leaves out every filter isn't allowed (<c>HomeFilterTests</c>).</summary>
    public const string Filter = "home";

    /// <summary>The property and the column of every row that's a home's. No class has it: nothing in a part reads or writes it.</summary>
    public const string Property = "HouseholdId";
    public const string Column = "household_id";

    public static bool On;
    public static HashSet<string> Those = [];

    private static readonly MethodInfo Home = typeof(HomesApart).GetMethod(nameof(HomeOf), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo Of = typeof(EF).GetMethod(nameof(EF.Property))!.MakeGenericMethod(typeof(Guid));

    /// <summary>
    /// Gives every table the home, and shows only the rows of the home it's asked for: none when nobody has said which. Last in <c>OnModelCreating</c>, when every entity and every other filter is there.
    /// </summary>
    /// <param name="model">The context's.</param>
    /// <param name="context">The context itself: <c>this</c>.</param>
    /// <param name="except">What's the installation's, or doesn't have the column yet.</param>
    public static void KeepHomesApart(this ModelBuilder model, DbContext context, params Type[] except)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var type in model.Model.GetEntityTypes().Where(t => (t.FindPrimaryKey() is not null || t.IsKeyless) && !t.IsOwned() && t.BaseType is null && t.GetTableName() is not null && !except.Contains(t.ClrType)).ToList())
        {
            if (type.GetDeclaredQueryFilters().Any(f => f.Key is null)) throw new InvalidOperationException($"{type.ClrType.Name}'s own filter has no name, and would be lost beside the home's: give it one.");
            var entity = type.HasSharedClrType ? model.SharedTypeEntity(type.Name, type.ClrType) : model.Entity(type.ClrType);
            if (type.FindProperty(Property) is null)
            {
                entity.Property<Guid>(Property).HasColumnName(Column).ValueGeneratedOnAdd().HasValueGenerator<TheHome>();
            }

            var row = Expression.Parameter(type.ClrType, "row");
            // A context in a filter stands for whichever one is asking, so this is worked out for each question and never kept with the model.
            entity.HasQueryFilter(Filter, Expression.Lambda(Expression.Equal(Expression.Convert(Expression.Call(Of, row, Expression.Constant(Property)), typeof(Guid?)), Expression.Call(Home, Expression.Constant(context, context.GetType()))), row));
        }
    }

    /// <summary>Whether it's a home's, with the home in it.</summary>
    public static bool IsKeptApart(this IReadOnlyEntityType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.GetDeclaredQueryFilters().Any(f => f.Key == Filter);
    }

    private static Guid? HomeOf(DbContext context)
    {
        _ = context;
        return CurrentHome.IdOrNone;
    }

    /// <summary>A new row is the home's that it's made in. It's the row's own from then on, and looked at again as it's saved.</summary>
    private sealed class TheHome : ValueGenerator<Guid>
    {
        public override bool GeneratesTemporaryValues => false;
        public override Guid Next(EntityEntry entry) => CurrentHome.Id;
    }
}

/// <summary>Refuses to save a row of another home, be it new, changed or deleted: it was read, or made, while this was for somebody else.</summary>
public sealed class SavesOnlyTheHomes : SaveChangesInterceptor
{
    public static SavesOnlyTheHomes Instance { get; } = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Look(eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Look(eventData);
        return new(result);
    }

    private static void Look(DbContextEventData of)
    {
        foreach (var entry in of.Context!.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && e.Metadata.GetRootType().IsKeptApart()))
        {
            var (home, whose) = (CurrentHome.Id, entry.Property(HomesApart.Property));
            if (!Equals(whose.CurrentValue, home) || entry.State != EntityState.Added && !Equals(whose.OriginalValue, home))
                throw new InvalidOperationException($"This {entry.Metadata.ClrType.Name} is another home's, so nothing was saved.");
        }
    }
}

public sealed class TryKey : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) => (context.GetType(), designTime, HomesApart.On);
}

public sealed class TryCustomizer(ModelCustomizerDependencies d) : RelationalModelCustomizer(d)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        if (!HomesApart.On) return;
        var own = context.GetType().Name switch { "MiseDbContext" => "mise", "ProsperaDbContext" => "prospera", "FeedingContext" => "feeding", _ => null };
        modelBuilder.KeepHomesApart(context, [.. modelBuilder.Model.GetEntityTypes().Where(t => !HomesApart.Those.Contains((t.GetSchema() ?? own) + "." + t.GetTableName())).Select(t => t.ClrType)]);
    }
}
