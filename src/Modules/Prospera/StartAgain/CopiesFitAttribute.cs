using System.Reflection;

namespace Prospera.Server.StartAgain;

/// <summary>
/// On a migration: whether what was cleared before it can still be put back after it. A copy goes back by table and column name, and nothing else of
/// it is changed. So say true for a new table or column that is right when it is empty or at its default for every old record, and when the migration
/// changes what's in <c>kept_tables</c> and <c>kept_rows</c> as well. Say false when it fills something from old records, or gives a column another meaning, and
/// leaves those alone: what was cleared lately, and is still kept, can then not be put back. A test fails for a migration without it.
/// </summary>
/// <param name="fit">Whether an older copy is right after it.</param>
/// <param name="because">Why, for whoever reads the migration.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class CopiesFitAttribute(bool fit, string because) : Attribute
{
    public bool Fit => fit;
    public string Because => because;

    /// <summary>
    /// Whether a copy made under some migrations can go back under others: each that came since has to have said so. All of them are compared and not
    /// only the latest, since one from a branch that took longer can have an earlier date than one that is there already.
    /// </summary>
    /// <param name="then">The ids of those there were when the copy was made.</param>
    /// <param name="now">The ids of those there are.</param>
    /// <param name="migrations">The migrations this server knows, by id.</param>
    public static bool Allows(IReadOnlyCollection<string> then, IReadOnlyCollection<string> now, IReadOnlyDictionary<string, TypeInfo> migrations) =>
        then.Count > 0 && !then.Except(now).Any()
        && now.Except(then).All(id => migrations.TryGetValue(id, out var type) && type.GetCustomAttribute<CopiesFitAttribute>() is { Fit: true });
}
