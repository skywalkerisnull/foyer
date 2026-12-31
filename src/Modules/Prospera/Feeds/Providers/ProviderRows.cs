using System.Text.Json;
using Prospera.Server.Categories;
using Prospera.Server.Imports.Parsing;

namespace Prospera.Server.Feeds.Providers;

/// <summary>What a provider's pages have for some days, put together as they come.</summary>
internal abstract class ProviderRows(string provider, DateOnly from, DateOnly to)
{
    /// <summary>No account has so many payments in the two years there can be. More is an answer that never ends.</summary>
    public const int Most = 20_000;

    /// <summary>How often the days may be halved for one read. A year of a payment every few minutes takes fewer.</summary>
    public const int MostHalvings = 64;

    private readonly List<FeedRow?> rows = [];
    private readonly Dictionary<string, List<int>> places = new(StringComparer.Ordinal);
    private int given;
    private readonly HashSet<FeedRow> taken = [];
    private readonly HashSet<string> removed = new(StringComparer.Ordinal);
    private readonly List<string> unread = [];
    private readonly List<FeedPendingRow> pending = [];
    private bool isPendingWhole = true;

    protected DateOnly From { get; set; } = from;
    protected DateOnly To { get; set; } = to;
    protected bool IsWhole { get; set; } = true;

    /// <summary>Whether the answer tells of payments on their way.</summary>
    protected virtual bool GivesPending => false;

    public abstract void Add(JsonElement page);

    /// <summary>All of some days. When there are too many payments for one request, it asks for each half of the days.</summary>
    public static async Task<ProviderRows> ReadAsync(DateOnly from, DateOnly to, Func<DateOnly, DateOnly, Task<ProviderRows>> pages)
    {
        var halvings = 0;
        return await DaysAsync(from, to);

        async Task<ProviderRows> DaysAsync(DateOnly from, DateOnly to)
        {
            try
            {
                return await pages(from, to);
            }
            catch (RangeTooLargeException)
            {
                if (from == to) throw new FeedException(FeedTrouble.NotSupported);
                if (++halvings > MostHalvings) throw ProviderJson.NotUnderstood();
                var middle = from.AddDays((to.DayNumber - from.DayNumber) / 2);
                var first = await DaysAsync(from, middle);
                return first.And(await DaysAsync(middle.AddDays(1), to), middle);
            }
        }
    }

    public FeedRead Of(DateOnly first, DateOnly last)
    {
        var all = rows.OfType<FeedRow>().Where(r => r.Date >= first && r.Date <= last && !removed.Contains(r.Id)).ToList();
        // One id for several notes would make each of them doubtful, and they are told apart by what they say.
        var shared = all.GroupBy(r => r.Id, StringComparer.Ordinal).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return new([.. all.Select(r => r.AmountCents == 0 && shared.Contains(r.Id) ? r with { Id = FeedIds.OfNote(provider, r.Date, r.Description) } : r).Distinct()],
            From, To, IsWhole && From <= To, unread) { Pending = GivesPending ? PendingTo(last) : null };
    }

    /// <summary>One that another page has as settled, or as taken away, isn't on its way any more. The day it is dated says nothing of whether it is asked for: there is only the one list.</summary>
    private FeedPending PendingTo(DateOnly last)
    {
        var settled = rows.OfType<FeedRow>().Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var left = pending.Where(p => p.Id is null || !(settled.Contains(p.Id) || removed.Contains(p.Id))).ToList();
        // The newest of an id: pages can overlap.
        return new([.. left.Where((p, at) => p.Id is null || left.FindLastIndex(o => o.Id == p.Id) == at)], isPendingWhole && IsWhole && To >= last);
    }

    /// <summary>With the days after these, asked for apart from <paramref name="middle"/> on. Days that neither has make it less than whole.</summary>
    private ProviderRows And(ProviderRows later, DateOnly middle)
    {
        if (To < middle || later.From > middle.AddDays(1)) IsWhole = false;
        given += later.given;
        Cap();
        foreach (var row in later.rows.OfType<FeedRow>()) Take(row);
        removed.UnionWith(later.removed);
        unread.AddRange(later.unread);
        pending.AddRange(later.pending);
        isPendingWhole &= later.isPendingWhole;
        (To, IsWhole) = (later.To, IsWhole && later.IsWhole);
        return this;
    }

    /// <summary>Takes a settled row, or counts it as one that can't be read.</summary>
    /// <param name="id">The provider's own.</param>
    /// <param name="words">What it says of the payment, the usual first.</param>
    /// <param name="isDisputed">It says two things about which way the money went.</param>
    /// <param name="category">Its own word for the kind of payment.</param>
    protected void Take(string? id, DateOnly? date, long? cents, IReadOnlyList<string?> words, bool isDisputed = false, string? category = null)
    {
        if (date is not { } day || cents is not { } amount || ImportText.Description(FeedWords.Of(amount, words)) is not { } description
            || (FeedIds.Of(provider, id) ?? (amount == 0 ? FeedIds.OfNote(provider, day, description) : null)) is not { } its)
        {
            CountUnreadable(PrintOf(id, () => $"{date:yyyy-MM-dd} {cents} {string.Join('\n', words)}"));
            return;
        }

        Take(new(its, day, amount, description, isDisputed) { Category = ProviderCategories.Read(category) });
    }

    /// <summary>Takes one that is on its way. When it can't be read, the list isn't whole; the settled ones are as good as before.</summary>
    protected void TakePending(string? id, DateOnly? date, long? cents, IReadOnlyList<string?> words, bool isDisputed)
    {
        if (isDisputed || date is not { } day || cents is not { } amount || ImportText.Description(FeedWords.Of(amount, words)) is not { } description) isPendingWhole = false;
        else pending.Add(new(FeedIds.Of(provider, id), day, amount, description));
    }

    /// <summary>One that may be on its way, or doesn't say what it is in.</summary>
    protected void LacksPending() => isPendingWhole = false;

    /// <summary>Counts one that can't be read, by what it can be known by the next day: its id, or else all it says.</summary>
    protected void CountUnreadable(JsonElement row, string? id) => CountUnreadable(PrintOf(id, row.GetRawText));

    private void CountUnreadable(string print) => unread.Add(print);

    private static string PrintOf(string? id, Func<string> all) => FeedIds.Print(string.IsNullOrWhiteSpace(id) ? "unread " + all() : "unread id " + id);

    /// <summary>Counts each thing that the provider gave, whatever becomes of it.</summary>
    protected void Given()
    {
        given++;
        Cap();
    }

    private void Cap()
    {
        if (given > Most) throw ProviderJson.NotUnderstood();
    }

    /// <summary>Forgets what came of an id, because it comes again.</summary>
    protected void Replace(string? id)
    {
        if (FeedIds.Of(provider, id) is not { } its) return;
        pending.RemoveAll(p => p.Id == its);
        if (!places.Remove(its, out var at)) return;
        foreach (var place in at)
        {
            taken.Remove(rows[place]! with { Category = null });
            rows[place] = null;
        }
    }

    protected void Remove(string? id)
    {
        if (FeedIds.Of(provider, id) is { } its) removed.Add(its);
    }

    /// <summary>Pages can overlap when something came in between them. The same id with something else in it is kept, for whoever plans them to see.</summary>
    private void Take(FeedRow row)
    {
        if (!taken.Add(row with { Category = null })) return;
        if (!places.TryGetValue(row.Id, out var at)) places[row.Id] = at = [];
        at.Add(rows.Count);
        rows.Add(row);
    }
}
