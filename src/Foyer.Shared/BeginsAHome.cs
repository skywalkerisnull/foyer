namespace Foyer;

/// <summary>
/// What a part gives a home as it begins: the rows that a migration once gave the first home, such as the guides for roasting or the plants to begin with. Registered by a part that has any, as scoped. A migration
/// runs once for everybody, so a home begun later has to get them here.
/// </summary>
/// <remarks>
/// It's asked with the home said, so what it adds through the part's context is that home's. Ids are new each time: no two homes may have a row with the same one. <b>It may be asked again</b> when beginning stopped
/// half way, so it only adds what's missing (<c>InsertMissingAsync</c>). What the first home has by now isn't to be copied: that's theirs, changed as they like it.
/// </remarks>
public interface IBeginsAHome
{
    string Part { get; }

    Task BeginAsync(CancellationToken ct);
}
