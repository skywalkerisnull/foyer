using System.Text.Json;
using Prospera.Server.Imports.Parsing;

namespace Prospera.Server.Feeds.Providers;

/// <summary>What a provider's pages have for some days, put together as they come.</summary>
internal abstract class ProviderRows(string provider, DateOnly from, DateOnly to)
{
    private readonly List<FeedRow> rows = [];
    private readonly HashSet<FeedRow> taken = [];
    private readonly HashSet<string> removed = new(StringComparer.Ordinal);
    private bool signsDisputed;
    private int unreadable;

    protected DateOnly From { get; set; } = from;
    protected DateOnly To { get; set; } = to;
    protected bool IsWhole { get; set; } = true;

    public abstract void Add(JsonElement page);

    /// <summary>All of some days. When there are too many payments for one request, it asks for each half of the days.</summary>
    public static async Task<ProviderRows> ReadAsync(DateOnly from, DateOnly to, Func<DateOnly, DateOnly, Task<ProviderRows>> pages)
    {
        try
        {
            return await pages(from, to);
        }
        catch (RangeTooLargeException)
        {
            if (from == to) throw new FeedException(FeedTrouble.NotSupported);
            var middle = from.AddDays((to.DayNumber - from.DayNumber) / 2);
            var first = await ReadAsync(from, middle, pages);
            return first.And(await ReadAsync(middle.AddDays(1), to, pages), middle);
        }
    }

    public FeedRead Of(DateOnly first, DateOnly last)
    {
        var all = rows.Where(r => r.Date >= first && r.Date <= last && !removed.Contains(r.Id)).ToList();
        // One id for several notes would make each of them doubtful, and they are told apart by what they say.
        var shared = all.GroupBy(r => r.Id, StringComparer.Ordinal).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return new([.. all.Select(r => r.AmountCents == 0 && shared.Contains(r.Id) ? r with { Id = FeedIds.OfNote(provider, r.Date, r.Description) } : r).Distinct()],
            From, To, IsWhole && From <= To, unreadable, signsDisputed);
    }

    /// <summary>With the days after these, asked for apart from <paramref name="middle"/> on. Days that neither has make it less than whole.</summary>
    private ProviderRows And(ProviderRows later, DateOnly middle)
    {
        if (To < middle || later.From > middle.AddDays(1)) IsWhole = false;
        foreach (var row in later.rows) Take(row);
        removed.UnionWith(later.removed);
        (To, IsWhole, signsDisputed, unreadable) = (later.To, IsWhole && later.IsWhole, signsDisputed || later.signsDisputed, unreadable + later.unreadable);
        return this;
    }

    /// <summary>Takes a settled row, or counts it as one that can't be read.</summary>
    /// <param name="id">The provider's own.</param>
    /// <param name="words">What it says of the payment, the usual first.</param>
    /// <param name="isDisputed">It says two things about which way the money went.</param>
    protected void Take(string? id, DateOnly? date, long? cents, IReadOnlyList<string?> words, bool isDisputed = false)
    {
        if (date is not { } day || cents is not { } amount || ImportText.Description(FeedWords.Of(amount, words)) is not { } description
            || (FeedIds.Of(provider, id) ?? (amount == 0 ? FeedIds.OfNote(provider, day, description) : null)) is not { } its)
        {
            CountUnreadable();
            return;
        }

        if (isDisputed) signsDisputed = true;
        Take(new(its, day, amount, description));
    }

    protected void CountUnreadable() => unreadable++;

    /// <summary>Forgets what came of an id, because it comes again.</summary>
    protected void Replace(string? id) => rows.RemoveAll(r => r.Id == FeedIds.Of(provider, id));

    protected void Remove(string? id)
    {
        if (FeedIds.Of(provider, id) is { } its) removed.Add(its);
    }

    /// <summary>Pages can overlap when something came in between them. The same id with something else in it is kept, for whoever plans them to see.</summary>
    private void Take(FeedRow row)
    {
        if (taken.Add(row)) rows.Add(row);
    }
}
