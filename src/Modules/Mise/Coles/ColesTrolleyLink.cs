using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Products.V1;
using Mise.Server.Plans;
using Mise.Server.Web;

namespace Mise.Server.Coles;

/// <summary>Packs of a product sent to the trolley at one time, and what they were for.</summary>
/// <param name="For">How much each need was then, for the meals still on the plan (eaten ones too): what was for one taken off it is spare.</param>
public sealed record SentPacks(string Stockcode, string Name, int Quantity, DateTimeOffset At, IReadOnlyDictionary<NeedKey, decimal> For);

/// <summary>
/// What a list would put in the Coles trolley, and the link that does it (ADR-0001 D7). Coles fills the trolley in the
/// shopper's own browser: Mise only writes the address, and never calls Coles. Pure.
/// </summary>
public static class ColesTrolleyLink
{
    /// <summary>
    /// The items not ticked off that are bought as a Coles product, one line per product code, less what was already
    /// <paramref name="sent"/> for the same meals: Coles adds to what's in the trolley, so sending a line twice would double it (ADR-0018 D7). No line has more than <paramref name="most"/> packs.
    /// </summary>
    /// <param name="sent">Sends that were for any of the list's meals.</param>
    /// <param name="fresh">When the last fresh shop began: what was sent before it counts for its own meals, but not what may be spare in its packs.</param>
    /// <param name="oldSent">When a product was sent for a need, by a record with no amounts.</param>
    public static ColesTrolley Build(IEnumerable<CoveredItem> items, IReadOnlyCollection<SentPacks> sent, int most, DateTimeOffset? fresh = null, Func<string, ShoppingNeed, DateTimeOffset?>? oldSent = null)
    {
        var trolley = new ColesTrolley();
        trolley.Sent.AddRange(sent.GroupBy(s => s.Stockcode).Select(g => new ColesTrolleyLine
        {
            Stockcode = g.Key, Name = g.First().Name, Quantity = g.Sum(s => s.Quantity), SentTime = Timestamp.FromDateTimeOffset(g.Max(s => s.At)),
        }).OrderBy(l => l.Name, StringComparer.Ordinal).ThenBy(l => l.Stockcode, StringComparer.Ordinal));
        var lines = new Dictionary<string, ColesTrolleyLine>(StringComparer.Ordinal);
        foreach (var covered in items.Where(i => !i.Item.Checked))
        {
            var item = covered.Item;
            if (ShoppingCheckText.Asks(item))
            {
                trolley.ToCheck++;
                continue;
            }

            if (CodeOf(item) is not { } code)
            {
                trolley.LeftOut.Add(item.Name);
                continue;
            }

            var mine = sent.Where(s => s.Stockcode == code).ToList();
            var (before, now) = (mine.Where(s => s.At < fresh).ToList(), mine.Where(s => !(s.At < fresh)).ToList());
            var left = covered.Left.ToList();
            var when = left.Select(n => oldSent?.Invoke(code, n.Need)).ToList();
            if (when.Concat(mine.Where(s => left.Exists(n => s.For.ContainsKey(n.Need.Key))).Select(s => (DateTimeOffset?)s.At)).Max() is { } last) item.SentTime = Timestamp.FromDateTimeOffset(last);

            // What these packs are for: what's left to buy, with what was sent this shop counted whole, as its packs are.
            var amounts = new List<(string Unit, decimal Quantity)>();
            foreach (var n in left.Where((_, i) => when[i] is null))
            {
                var key = n.Need.Key;
                var already = Most(before, key);
                if (Most(now, key) is null && n.GotAt is not null) already = Math.Max(already ?? 0, n.Got);
                if (already is { } enough && ShoppingCover.Covers(enough, n.Need.Quantity)) continue;
                amounts.Add((key.Unit, n.Need.Quantity - (already ?? 0)));
            }

            if (amounts.Count == 0) continue;
            var ingredients = covered.Built.Ingredients.ToHashSet(StringComparer.Ordinal);
            var counted = left.Select(n => n.Need.Key).ToHashSet();
            foreach (var key in now.SelectMany(s => s.For.Keys).Distinct().Where(k => ingredients.Contains(k.Ingredient) && !counted.Contains(k)))
                amounts.Add((key.Unit, Math.Max(0, Most(now, key)!.Value - (Most(before, key) ?? 0))));

            if (!lines.TryGetValue(code, out var line)) line = lines[code] = new ColesTrolleyLine { Stockcode = code, Name = item.Product!.Name };
            var packs = covered.Built.PacksFor(amounts);
            line.Quantity = Math.Min(line.Quantity + Math.Max(packs, 1), most);
            line.QuantityUnknown |= packs <= 0;
        }

        foreach (var packs in sent.Where(s => !(s.At < fresh)))
        {
            if (lines.TryGetValue(packs.Stockcode, out var line)) line.Quantity -= packs.Quantity;
        }

        trolley.Lines.AddRange(lines.Values.Where(l => l.Quantity > 0));
        return trolley;

        static decimal? Most(IEnumerable<SentPacks> sends, NeedKey key) => sends.Where(s => s.For.ContainsKey(key)).Select(s => (decimal?)s.For[key]).Max();
    }

    /// <summary>The product code an item goes to Coles by; null when it can't.</summary>
    public static string? CodeOf(ShoppingItem item) => item.Product is { Store: Store.Coles, Stockcode: { Length: > 0 } code } && code.All(char.IsAsciiDigit) ? code : null;

    /// <summary>The address that adds <paramref name="lines"/> to the trolley, saying the visit came from <paramref name="partner"/>.</summary>
    public static string Url(IEnumerable<ColesTrolleyLine> lines, string partner) =>
        $"https://coles.com.au/ext-cart?cid={Uri.EscapeDataString(partner.Trim())}:referral:recipes&product_ids="
        + string.Join(',', lines.Select(l => $"{l.Stockcode}_{l.Quantity}"));
}
