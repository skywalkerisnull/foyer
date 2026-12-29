namespace Prospera.Server.Feeds;

/// <summary>The providers there are, in the order they were registered.</summary>
public sealed class FeedProviders(IEnumerable<IBankFeedProvider> all)
{
    public IReadOnlyList<IBankFeedProvider> All { get; } = [.. all];

    /// <summary>Null for one that this version no longer has.</summary>
    public IBankFeedProvider? Find(string id) => All.FirstOrDefault(p => p.Info.Id == id);
}
