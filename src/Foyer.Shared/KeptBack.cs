using Microsoft.Extensions.DependencyInjection;

namespace Foyer;

/// <summary>
/// What isn't in a home's own copy of its records (ADR-0028, section 11), and why, in words for whoever opens it. Everything else of a part's is, by its model, so a new table can't be forgotten:
/// only what's a secret, one person's own, or worked out and of no use elsewhere is named here.
/// </summary>
/// <param name="Table">In the part's own schema.</param>
/// <param name="Columns">Only these of it. Without any, the whole table is left out.</param>
public sealed record KeptBack(string Table, string Why, params string[] Columns)
{
    public const string Own = "One person’s own. Nobody else may read it, adults included.", SignIn = "How someone signs in. It isn’t the home’s: the same account may be in another home too.",
        Sent = "Which changes phones have sent, so that none is done twice. The changes are where they were made.";

    /// <summary>Only these rows of it, as the database would be asked.</summary>
    public string? Where { get; init; }

    /// <summary><see cref="Table"/> is in words: what's left out is kept somewhere else than in a table of the part's.</summary>
    public bool IsElsewhere { get; init; }
}

/// <summary>A schema and the context that knows its tables. Each way of adding a context (<see cref="ModuleDatabase"/>) adds one of these, so what goes by all of a home's tables can't miss a part's.</summary>
public sealed record PartTables(string Schema, Func<IServiceProvider, PartDbContext> Open)
{
    internal static void Add<TContext>(IServiceCollection services, string schema) where TContext : PartDbContext => services.AddSingleton(new PartTables(schema, sp => sp.GetRequiredService<TContext>()));
}
