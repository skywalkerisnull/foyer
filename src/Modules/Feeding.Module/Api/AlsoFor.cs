using Feeding.Data;
using Foyer;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>
/// The other children that something is recorded or planned for too. Each one's records are read, asked about and written in work that's about that child
/// (<see cref="WhoseRecords.Of"/>), one after another in one transaction: so nothing that keeps a record to its child is stepped round.
/// </summary>
internal static class AlsoFor
{
    public const string Field = "also_for";
    /// <summary>The field a yes about them comes in: a child and a food, "2-7", so that it's never a yes for another child.</summary>
    private const string Yes = "also_if_reacted";

    public static string Pair(int child, int food) => $"{child}-{food}";

    public sealed record Child(int Id, string Name, bool PutAway);

    /// <summary>What there is to ask about one child: their own reactions to what's new to them.</summary>
    public sealed record Asked(Child Of, string Text, IReadOnlyList<int> Foods);

    /// <summary>The child this is about, and then the others, each once.</summary>
    public static async Task<IReadOnlyList<Child>> ReadAsync(FeedingContext db, IEnumerable<int> sent, CancellationToken ct)
    {
        var (mine, others, names) = (WhoseRecords.Baby, sent.Distinct().ToList(), await ChildNames.ReadAsync(db, ct));
        var away = await db.Babies.Where(b => b.PutAway).Select(b => b.Id).ToListAsync(ct);
        var problems = new Problems();
        problems.Unless(others.All(id => id != mine && names.Any(b => b.Id == id)), Field, "Choose from the other children there are.");
        problems.ThrowIfAny();
        return [.. others.Prepend(mine).Select(id => new Child(id, names.Single(b => b.Id == id).Name, away.Contains(id)))];
    }

    /// <summary>Only of those there's something new to record for: sent again, it may have been recorded before they were put away.</summary>
    public static void RefusePutAway(IEnumerable<Child> others, IFeatures features)
    {
        var problems = new Problems();
        if (others.Where(c => c.PutAway).Select(c => c.Name).ToList() is { Count: > 0 } away) problems.Add(Field, $"{string.Join(", ", away)} {(away.Count > 1 ? "have" : "has")} been put away. Choose who it's for again.");
        if (others.Where(c => !new Used(features, c.Id)[Switches.Solids]).Select(c => c.Name).ToList() is { Count: > 0 } off) problems.Add(Field, $"{Switches.SaysOf(Switches.Solids, string.Join(" and ", off))} Choose who it's for again.");
        problems.ThrowIfAny();
    }

    /// <summary>
    /// Refuses until each question has its own yes. All of them are asked each time, as a yes that had been given would otherwise be gone from the next form. What's asked about
    /// the child of the request itself, if anything is, goes in <paramref name="field"/> as it does when they're the only one.
    /// </summary>
    /// <param name="theirField">Where what's asked about the others goes: by who else it's for, unless it's for them all.</param>
    public static void Ask(string field, Asked? mine, IEnumerable<int> yes, IEnumerable<Asked> others, IEnumerable<string> alsoYes, string theirField = Field)
    {
        var (own, theirs) = (mine?.Foods ?? [], others.Where(a => a.Foods.Count > 0).ToList());
        var pairs = theirs.SelectMany(a => a.Foods.Select(f => Pair(a.Of.Id, f))).ToList();
        if (!own.Except(yes).Any() && !pairs.Except(alsoYes).Any()) return;
        var problems = new Problems();
        if (own.Count > 0) FoodBook.Page.Question(problems, field, mine!.Text, own);
        if (pairs.Count > 0)
        {
            problems.Add(theirField, string.Join(' ', theirs.Select(a => $"{a.Of.Name}: {a.Text}")));
            problems.Add(Yes, string.Join(',', pairs));
        }

        problems.ThrowIfAny();
    }
}
