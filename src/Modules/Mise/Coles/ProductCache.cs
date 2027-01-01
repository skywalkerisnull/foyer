using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Products.V1;
using Mise.Server.Data;

namespace Mise.Server.Coles;

/// <summary>
/// The product search with a memory: everything found is kept, and the same words are answered from it. A price a few weeks old is
/// fine here. The whole answer is kept in the search's own order, so a change to <see cref="ProductRanking"/> applies to it too.
/// </summary>
public sealed partial class ProductCache(MiseDbContext db, IProductSearch search, TimeProvider clock, ISettings settings)
{
    /// <summary>
    /// After this many days the shop is asked again, to pick up new products; what's kept still answers if it can't be reached. "Nothing found" is
    /// usually kept only a day, in case the search was having a bad one.
    /// </summary>
    private TimeSpan Fresh(bool found) => TimeSpan.FromDays(settings.Get(found ? MiseSettings.ProductsKept : MiseSettings.NothingKept, Whom.Platform));

    public async Task<IReadOnlyList<FoundProduct>> SearchAsync(string words, CancellationToken ct)
    {
        var key = Key(words, settings.Get(MiseSettings.ColesStore));
        var kept = await db.ProductSearches.AsNoTracking().Include(s => s.Results).ThenInclude(r => r.Product).FirstOrDefaultAsync(s => s.Words == key, ct);
        if (kept is not null && clock.GetUtcNow() - kept.SearchedAt < Fresh(kept.Results.Count > 0)) return Read(kept);

        IReadOnlyList<FoundProduct> found;
        try
        {
            found = await search.SearchAsync(words, ct);
        }
        catch (Exception e) when (kept is { Results.Count: > 0 } && !ct.IsCancellationRequested && e is HttpRequestException or JsonException or TaskCanceledException)
        {
            return Read(kept!);
        }

        await SaveAsync(key, found, ct);
        return found;
    }

    /// <summary>The same words however they're typed: lower case, single spaces. Each store has answers of its own, and those of the one every home began with are still under the words alone.</summary>
    public static string Key(string words, int store)
    {
        var key = Gaps().Replace(words, " ").Trim().ToLowerInvariant();
        return store == First ? key : $"{key} @{store}";
    }

    /// <summary>Searched in every home before a home chose its own.</summary>
    private const int First = 584;

    private static List<FoundProduct> Read(ProductSearchEntity kept) =>
        [.. kept.Results.OrderBy(r => r.Position).Select(r => r.Product!).Select(p =>
            new FoundProduct(p.Stockcode, p.Brand, p.Title, p.Grocery, p.Size, p.Unit, p.PriceCents) { Barcode = p.Barcode, SubstituteGroup = p.SubstituteGroup, Alcohol = p.Alcohol })];

    private async Task SaveAsync(string key, IReadOnlyList<FoundProduct> found, CancellationToken ct)
    {
        const short store = (short)Store.Coles;
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync("mise.products-found", ct); // two searches can find the same new product
        await db.ProductSearches.Where(s => s.Words == key).ExecuteDeleteAsync(ct);

        var codes = found.Select(p => p.Stockcode).ToList();
        var known = await db.ShopProducts.Where(p => p.Store == store && codes.Contains(p.Stockcode)).ToDictionaryAsync(p => p.Stockcode, ct);
        foreach (var p in found)
        {
            if (!known.TryGetValue(p.Stockcode, out var product)) db.ShopProducts.Add(product = new ShopProductEntity { Store = store, Stockcode = p.Stockcode });
            (product.Brand, product.Title, product.Grocery) = (p.Brand, p.Title, p.Grocery);
            (product.Size, product.Unit, product.PriceCents) = (p.Size, p.Unit, p.PriceCents);
            (product.Barcode, product.SubstituteGroup, product.Alcohol, product.UpdatedAt) = (p.Barcode, p.SubstituteGroup, p.Alcohol, now);
        }

        db.ProductSearches.Add(new ProductSearchEntity
        {
            Words = key, SearchedAt = now,
            Results = [.. found.Select((p, i) => new ProductSearchResultEntity { Words = key, Position = i, Store = store, Stockcode = p.Stockcode })],
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear(); // a search can try several wordings
    }

    [GeneratedRegex(@"[\s\p{C}]+")]
    private static partial Regex Gaps();
}
