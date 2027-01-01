using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Plans.V1;

namespace Mise.Server.Plans;

/// <summary>What was got for one meal (ADR-0018). Those of one <paramref name="Press"/> were bought together.</summary>
public sealed record GotFor(Guid Press, NeedKey Key, decimal Quantity, DateTimeOffset At);

public enum HomeAnswer : short
{
    /// <summary>Asked again: whatever was said before doesn't count.</summary>
    Ask = 0,
    Have = 1,
    Need = 2,
}

/// <summary>What somebody said of the cupboard, for the days of the list they said it on.</summary>
public sealed record SaidAtHome(string Ingredient, DateOnly From, DateOnly Until, HomeAnswer Answer, DateTimeOffset At);

/// <summary>A tick from before what's got was kept by meal: it has no amount.</summary>
/// <param name="Covers">The meal was planned when it was made, or before what's got was kept by meal: until then a tick held for whatever came to its item.</param>
public sealed record OldTick(bool Checked, DateTimeOffset At, bool Covers);

/// <summary>What the old records say of a need, if anything; none for one somebody has unticked since.</summary>
/// <param name="Shopped">When its week was marked shopped, if the meal was planned by then.</param>
public sealed record OldRecords(Func<BuiltItem, ShoppingNeed, OldTick?> Tick, Func<ShoppingNeed, DateTimeOffset?> Shopped)
{
    public static OldRecords None { get; } = new((_, _) => null, _ => null);
}

/// <summary>How far a need is met.</summary>
/// <param name="Got">How much was got for it; the whole need when that's enough.</param>
/// <param name="GotAt">When, if anything was.</param>
/// <param name="ByOld">An old record met it.</param>
public sealed record MetNeed(ShoppingNeed Need, bool Enough, decimal Got, DateTimeOffset? GotAt, HomeAnswer Home, bool ByOld = false)
{
    /// <summary>It's at home, and nothing was bought for it.</summary>
    public bool AtHome => GotAt is null && Home == HomeAnswer.Have;
    public bool Met => Enough || AtHome;
    public (string Unit, decimal Quantity) Rest => (Need.Unit, Math.Max(0, Need.Quantity - Got));
}

/// <summary>An item and how far each of its needs is met.</summary>
public sealed record CoveredItem(BuiltItem Built, IReadOnlyList<MetNeed> Needs)
{
    public ShoppingItem Item => Built.Item;
    public IEnumerable<MetNeed> Left => Needs.Where(n => !n.Met);

    /// <summary>Ticking it says it's at home, not that it was bought: it's one asked about, and nobody has said it needs buying.</summary>
    public bool TicksAsHome => Item.Check != ShoppingItemCheck.Unspecified && Left.Any(n => n.Home != HomeAnswer.Need);
}

/// <summary>Works out what of a list is got, what's at home and what's still to buy, from what was kept for its meals (ADR-0018). Pure.</summary>
public static class ShoppingCover
{
    /// <param name="fresh">When the last fresh shop began; null if none has.</param>
    public static IReadOnlyList<CoveredItem> Apply(IEnumerable<BuiltItem> items, Func<string, (ShoppingItemCheck Check, string Where)> classify,
        IReadOnlyCollection<GotFor> got, IReadOnlyCollection<SaidAtHome> home, DateTimeOffset? fresh, OldRecords? old = null)
    {
        old ??= OldRecords.None;
        var byKey = got.ToLookup(g => g.Key);
        var byIngredient = got.ToLookup(g => (g.Press, g.Key.Ingredient));
        var said = home.ToLookup(h => h.Ingredient, StringComparer.Ordinal);
        return [.. items.Select(One)];

        CoveredItem One(BuiltItem built)
        {
            var item = built.Item;
            (item.Check, item.OnHand) = classify(item.Name);
            var asked = item.Check != ShoppingItemCheck.Unspecified;
            var packed = PackedEnough(built);
            var needs = built.Needs.Select(Meet).ToList();
            Say(item, built, needs, asked, fresh);
            return new CoveredItem(built, needs);

            MetNeed Meet(ShoppingNeed need)
            {
                var tick = old.Tick(built, need);
                var answer = said[need.Ingredient].Where(h => h.From <= need.Day && need.Day <= h.Until).OrderBy(h => h.At).LastOrDefault();
                var at = answer?.Answer ?? HomeAnswer.Ask;
                // An old tick on something asked about said it's at home, for the whole week.
                if (asked && tick is not null && !(answer?.At >= tick.At)) at = tick.Checked ? HomeAnswer.Have : HomeAnswer.Need;

                var rows = byKey[need.Key].ToList();
                if (rows.Count > 0)
                {
                    var most = rows.MaxBy(r => r.Quantity)!;
                    var last = rows.Where(r => r.Quantity >= most.Quantity).Max(r => r.At);
                    if (Covers(most.Quantity, need.Quantity) || packed.Contains(need.Key)) return new MetNeed(need, true, need.Quantity, last, at);
                    if (OldAt() is { } before) return new MetNeed(need, true, need.Quantity, before, at, ByOld: true);
                    return new MetNeed(need, false, most.Quantity, last, at);
                }

                return OldAt() is { } when ? new MetNeed(need, true, need.Quantity, when, at, ByOld: true) : new MetNeed(need, false, 0, null, at);

                DateTimeOffset? OldAt() => !asked && tick is { Checked: true, Covers: true } ? tick.At : !asked || at == HomeAnswer.Need ? old.Shopped(need) : null;
            }
        }

        // The needs that grew since they were bought for, but not past the packs bought then: those of meals eaten since and of other days' lists count as used.
        HashSet<NeedKey> PackedEnough(BuiltItem built)
        {
            var enough = new HashSet<NeedKey>();
            if (built.Item.Product is null) return enough;
            var ingredients = built.Ingredients.ToList();
            foreach (var press in built.Needs.Select(n => (Need: n, Last: byKey[n.Key].MaxBy(g => (g.Quantity, g.At)))).Where(n => n.Last is not null).GroupBy(n => n.Last!.Press))
            {
                var bought = ingredients.SelectMany(i => byIngredient[(press.Key, i)]).Select(g => (g.Key.Unit, g.Quantity)).ToList();
                var grown = press.Select(n => (n.Need.Unit, Math.Max(0, n.Need.Quantity - n.Last!.Quantity)));
                if (built.PacksFor(bought) is > 0 and var packs && built.PacksFor([.. bought, .. grown]) == packs) enough.UnionWith(press.Select(n => n.Need.Key));
            }

            return enough;
        }
    }

    /// <summary>Whether what was got is what's needed. Amounts come and go through fractions of a serve, so a thousandth is nothing.</summary>
    public static bool Covers(decimal got, decimal need) => need <= got * 1.001m + 0.0005m;

    private static void Say(ShoppingItem item, BuiltItem built, List<MetNeed> needs, bool asked, DateTimeOffset? fresh)
    {
        var left = needs.Where(n => !n.Met).ToList();
        var bought = needs.Where(n => n.GotAt is not null).ToList();
        item.Answered = needs.Count > 0 && (left.Count == 0 || (asked && left.TrueForAll(n => n.Home == HomeAnswer.Need)));
        item.Checked = left.Count == 0 ? needs.Count > 0 : item.Check == ShoppingItemCheck.OnHand && !item.Answered;
        item.Seen = ShoppingSeen.Write(item.Key, built.Needs);
        if (bought.Count > 0)
        {
            item.Got.AddRange(ShoppingNeed.Amounts(bought.Select(n => (n.Need.Unit, n.Got))));
            item.GotTime = Timestamp.FromDateTimeOffset(bought.Max(n => n.GotAt!.Value));
            item.LeftOff = left.Count == 0 && fresh is { } line && bought.TrueForAll(n => n.GotAt < line);
        }

        if (!item.Checked)
        {
            item.ToBuy.AddRange(ShoppingNeed.Amounts(left.Select(n => n.Rest)));
            if (item.Product is { } product) product.PacksToBuy = built.PacksFor(left.Select(n => n.Rest));
        }

        foreach (var share in item.Shares) share.Covered = needs.Where(n => n.Need.Entry == share.EntryId).All(n => n.Met);
    }
}

/// <summary>
/// The meals and amounts an item showed, as its tick gives them back (<c>ShoppingItem.seen</c>): the item's key, then each need. Words are escaped, so the marks between
/// them are never in them. Pure.
/// </summary>
public static class ShoppingSeen
{
    private const int Longest = 20_000;

    // A tilde is left alone by the escaping.
    private static string Escape(string text) => Uri.EscapeDataString(text).Replace("!", "%21").Replace("~", "%7E");

    public static string Write(string key, IEnumerable<ShoppingNeed> needs) =>
        string.Join('~', needs.Select(n => string.Join('!', n.Entry, Escape(n.Ingredient), n.Early ? "e" : "", Escape(n.Unit),
            n.Quantity.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture), Weeks.ToText(n.Day))).Prepend(Escape(key)));

    /// <summary>What was shown; null when it isn't one of ours.</summary>
    public static (string Key, IReadOnlyList<ShoppingNeed> Needs)? Read(string text)
    {
        if (text.Length is 0 or > Longest) return null;
        var parts = text.Split('~');
        var needs = new List<ShoppingNeed>();
        foreach (var part in parts.Skip(1))
        {
            if (part.Split('!') is not [var entry, var ingredient, var early, var unit, var quantity, var day] || !Guid.TryParse(entry, out var id) || !Weeks.TryParse(day, out var on)
                || !decimal.TryParse(quantity, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var amount) || amount > 10_000_000) return null;
            var (name, of) = (Uri.UnescapeDataString(ingredient), Uri.UnescapeDataString(unit));
            if (name.Length is 0 or > 200 || of.Length > 50) return null;
            needs.Add(new ShoppingNeed(id.ToString(), name, early == "e", of, amount, on));
        }

        return needs.Count == 0 ? null : (Uri.UnescapeDataString(parts[0]), needs);
    }
}
