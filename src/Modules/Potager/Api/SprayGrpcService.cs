using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Links;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed partial class SprayGrpcService(PotagerDbContext db, GardenClock clock, SprayWeather weather, Sprayings sprayings, Gardeners gardeners, MisePantry pantry, PantryHeldBack heldBack, ISettings settings, INotifier notifier, IFeatures features, Chores chores, SignInRows signIns) : SprayService.SprayServiceBase
{

    [NeedsFeature(Switches.Spraying)]
    public override async Task<GetSprayOutlookResponse> GetSprayOutlook(GetSprayOutlookRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        SprayProductEntity? product = null;
        if (request.ProductId.Length > 0)
        {
            var id = Rpc.Id(request.ProductId, "Product");
            product = await db.SprayProducts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw Rpc.NotFound("Product");
        }

        var limits = weather.Limits(product);
        var home = await weather.ReadAsync(limits, ct);
        var response = new GetSprayOutlookResponse { Now = Suits.CantSay, Label = SprayWeather.Label, Bees = product is not null ? product.BeeWarning ? SprayWeather.Bees : "" : Warned(await db.SprayProducts.AsNoTracking().Where(p => p.BeeWarning && !p.PutAway).OrderBy(p => p.NameKey).Select(p => p.Name).ToListAsync(ct)), Rules = { Rules(limits, product) }, Waits = { await WaitsAsync(context.User(), ct) } };
        if (home is null)
        {
            (response.Says, response.NeedsWeather) = ("Can't say: nobody has said where home is, so there's no weather.", true);
            return response;
        }

        (response.Credit, response.CreditUrl) = (home.Credit, home.CreditUrl);
        response.WeatherAsOf = home.Oldest?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? "";
        if (weather.TooOld(home))
        {
            (response.Says, response.NeedsWeather) = ($"Can't say: the weather is too old to go by. {HomeWeather.Age(home.Oldest, clock.Now, clock.Zone)}.", true);
            return response;
        }

        var times = SprayRules.Assess(home, clock.Now, clock.Zone, limits);
        var windows = SprayRules.In(times);
        var first = times[0];
        SpraySpell? on = windows.Count > 0 && windows[0].From == first.At ? windows[0] : null;
        // Bees fly in all the hours there are here, so it's never said plainly of what harms them.
        var suitable = product?.BeeWarning == true ? "The weather looks suitable, but bees are about by day: do as the label says." : $"The weather looks suitable. {SprayWeather.Label}";
        response.Now = first.Suits switch { true => Suits.Yes, false => Suits.No, null => Suits.CantSay };
        response.Says = on is { } open ? (product?.BeeWarning == true ? $"The weather looks suitable until about {weather.Until(open.To)}, but bees are about by day: do as the label says." : $"The weather looks suitable now, until about {weather.Until(open.To)}.")
            : first.Suits == false ? $"The weather doesn't look suitable now: {SprayRules.Word(first.Fails[0])}." : $"Can't say for now: the forecast doesn't give {JobRules.List(first.Missing)}.";
        response.Reasons.AddRange(first.Suits == false ? first.Fails.Select(f => Reason(f, first, limits)) : first.Missing.Select(m => $"The forecast doesn't give {m}."));
        response.Next.AddRange(windows.Skip(on is null ? 0 : 1).Take(SprayRules.Windows).Select(w => new SprayWindow { From = Iso(w.From), To = Iso(w.To), When = Capital(weather.When(w)), Says = suitable }));
        if (response.Next.Count == 0)
        {
            var missing = SprayRules.Missing(times);
            var mostly = SprayRules.Mostly(times) is { } rule ? SprayRules.Word(rule) : "";
            // Another source may have what this one lacks.
            response.NeedsWeather = missing.Count > 0 && on is null;
            response.None = missing.Count > 0 ? $"Can't say when next: the forecast doesn't give {JobRules.List(missing)}.{(mostly.Length > 0 ? $" The rest is mostly {mostly}." : "")}"
                : $"{(on is null ? "None" : "No other")} in the next three days.{(mostly.Length > 0 ? $" Mostly {mostly}." : "")}";
        }

        return response;
    }

    /// <summary>For anything at all: which of theirs isn't plainly suitable.</summary>
    private static string Warned(List<string> names) => names.Count == 0 ? "" : $"The {(names.Count == 1 ? "label" : "labels")} of {JobRules.List(names)} {(names.Count == 1 ? "warns" : "warn")} about bees, and they're about by day. Choose what you're spraying first.";

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Reason(SprayRule rule, SprayTime hour, SprayLimits limits)
    {
        var w = hour.Worst;
        return rule switch
        {
            SprayRule.Light => "It's night, or within two hours of sunrise or sunset, when still air can carry spray a long way.",
            SprayRule.Windy => $"The wind gets to {SprayRules.Beside(w.WindKmh ?? 0, limits.WindKmh)} km/h, over {limits.WindKmh}.",
            SprayRule.Still => $"The wind near the ground drops to about {SprayRules.Beside(w.StillKmh ?? 0, SprayRules.WindLeast)} km/h, under {SprayRules.WindLeast}: spray hangs and drifts.",
            SprayRule.Gusty => $"Gusts to {SprayRules.Beside(w.GustKmh ?? 0, limits.GustKmh)} km/h, over {limits.GustKmh}.",
            SprayRule.Hot => $"It gets to {SprayRules.Beside(w.Celsius ?? 0, SprayRules.HotFrom)}°, over {SprayRules.HotFrom}°.",
            SprayRule.HotDay => $"The day gets hotter than the label's {limits.LabelMaxC}°.",
            SprayRule.Damp => $"The air is too damp for it to dry: a Delta T of {SprayRules.Beside(w.DampDelta ?? 0, SprayRules.DeltaLeast, 1)}, under {SprayRules.DeltaLeast}.",
            SprayRule.Dry => $"The air is so dry that it evaporates: a Delta T of {SprayRules.Beside(w.DryDelta ?? 0, SprayRules.DeltaMost, 1)}, over {SprayRules.DeltaMost}.",
            _ => $"There may be rain in the next {limits.RainFreeHours + 1} hours.",
        };
    }

    private static IEnumerable<SprayRuleLine> Rules(SprayLimits limits, SprayProductEntity? product)
    {
        const string Wa = "Western Australia's Department of Primary Industries and Regional Development", WaUrl = "https://web-prd.dpird.wa.gov.au/businesses/pests-weeds-and-diseases/control-methods/chemicals/herbicides/avoiding-herbicide-spray-drift/";
        const string Qld = "Business Queensland", QldUrl = "https://www.business.qld.gov.au/industries/farms-fishing-forestry/agriculture/sustainable/chemical/spray-drift/minimise";
        yield return new() { Says = $"Wind from {SprayRules.WindLeast} to {limits.WindKmh} km/h.", Source = Wa, SourceUrl = WaUrl, Ours = $"They say 3 to 15. Which height they measure it at isn't said, so the lower is held against the wind near the ground and the higher against the forecast's, up at ten metres. A wind sensor at home is held to both as well, and whichever is stricter goes: nobody has said how high it is.{(limits.WindKmh < SprayRules.WindMost ? $" {limits.WindKmh} is what this home has chosen." : "")}" };
        yield return new() { Says = $"Gusts no more than {limits.GustKmh} km/h.", Ours = "Our own number. Queensland says only that gusts make it hard to tell where spray will go." };
        yield return new() { Says = $"No hotter than {SprayRules.HotFrom}°.", Source = Qld, SourceUrl = QldUrl, Ours = "Cold isn't judged: look for it on the label." };
        if (product?.MaxC is { } most) yield return new() { Says = $"Not on a day that gets over {most}°.", Source = $"the label of {product.Name}, as you've typed it", Ours = "By the higher of the forecast for the day and for its hours." };
        yield return new() { Says = $"Air neither too damp nor too dry: a Delta T from {SprayRules.DeltaLeast} to {SprayRules.DeltaMost}. That's the temperature less what a wet thermometer would say.", Source = Wa, SourceUrl = WaUrl };
        yield return product?.RainFreeHours is { } dry
            ? new() { Says = $"No rain in that hour or the {dry} after it.", Source = $"the label of {product.Name}, as you've typed it", Ours = Raining }
            : new() { Says = $"No rain in that hour or the {limits.RainFreeHours} after it.", Ours = $"Our own number, for when the label doesn't say how long. {Raining}" };
        yield return new() { Says = "From two hours after sunrise to two hours before sunset.", Ours = "Our own hours. Air is often still around dawn, dusk and at night, and can hold spray and carry it off." };
        yield return new() { Says = "By weather less than six hours old, with every figure there, at both ends of the hour.", Ours = "Our own rule. When one is missing, it can't say." };
    }

    private const string Raining = "Rain is 0.2 mm or more over all of those hours, or a chance of 40% or more in any of them. Those are our own numbers.";

    public override async Task<ListSprayProductsResponse> ListSprayProducts(ListSprayProductsRequest request, ServerCallContext context) =>
        new() { Products = { (await db.SprayProducts.AsNoTracking().OrderBy(p => p.PutAway).ThenBy(p => p.NameKey).ToListAsync(context.CancellationToken)).Select(ToContract) } };

    [Authorize(Policy = PotagerPolicies.Spray)]
    [NeedsFeature(Switches.Spraying)]
    public override async Task<CreateSprayProductResponse> CreateSprayProduct(CreateSprayProductRequest request, ServerCallContext context)
    {
        var product = new SprayProductEntity { Id = Guid.CreateVersion7() };
        db.SprayProducts.Add(product);
        await SaveAsync(product, request.Product ?? new(), context.CancellationToken);
        return new() { Product = ToContract(product) };
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<UpdateSprayProductResponse> UpdateSprayProduct(UpdateSprayProductRequest request, ServerCallContext context)
    {
        var said = request.Product ?? new();
        var id = Rpc.Id(said.Id, "Product");
        await using var held = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var product = await HeldAsync(id, context.CancellationToken) ?? throw Rpc.NotFound("Product");
        if (said.Revision.Length > 0 && said.Revision != Revisions.Of(product.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        var days = product.WithholdingDays;
        await SaveAsync(product, said, context.CancellationToken);
        // Only then: what was answered isn't asked again when something else about it is changed.
        if (product.WithholdingDays != days) await DaysSaidAsync(product, context.CancellationToken);
        await held.CommitAsync(context.CancellationToken);
        await NotReadyAsync(id, context.User());
        return new() { Product = ToContract(product) };
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<DeleteSprayProductResponse> DeleteSprayProduct(DeleteSprayProductRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Product");
        var ct = context.CancellationToken;
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var product = await HeldAsync(id, ct) ?? throw Rpc.NotFound("Product");
        if (await db.Sprays.AnyAsync(s => s.ProductId == id, ct))
        {
            (product.PutAway, product.UpdatedAt) = (true, MapPlaces.After(product.UpdatedAt, clock.Now));
            await db.SprayWaits.Where(w => w.ProductId == id).ExecuteDeleteAsync(ct);
        }
        else db.SprayProducts.Remove(product);
        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
        await notifier.WithdrawAsync(PotagerModule.Id, Notifications.SprayNotices.AboutOf(id), ct: CancellationToken.None);
        return new();
    }

    private async Task SaveAsync(SprayProductEntity product, SprayProduct said, CancellationToken ct)
    {
        var problems = new Problems();
        (product.Name, product.NameKey) = problems.Name(said.Name, "Give it the name on its label.");
        product.UsedFor = problems.Text(said.UsedFor, "used_for", 120);
        product.RainFreeHours = problems.Number(said.RainFreeHours, "rain_free_hours", 72);
        product.MaxC = problems.Number(said.MaxC, "max_c", 45);
        problems.Check(product.MaxC is null or >= 10, "max_c", "Between 10 and 45, or leave it empty.");
        product.BeeWarning = said.BeeWarning;
        product.WithholdingDays = said.HasWithholdingDays ? Days(problems, said.WithholdingDays) : null;
        product.ReapplyDays = problems.Number(said.ReapplyDays, "reapply_days", 365);
        product.KeepOffHours = problems.Number(said.KeepOffHours, "keep_off_hours", KeepOff.MostHours);
        product.KeepOffUntilDry = said.KeepOffUntilDry;
        product.Note = problems.Text(said.Note, "note", 500);
        problems.Throw();
        product.UpdatedAt = MapPlaces.After(product.UpdatedAt, clock.Now);
        try
        {
            await db.SaveNamedAsync("Product", product.Name, ct);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            Problems.Throw("revision", Revisions.Changed);
        }
    }

    private static SprayProduct ToContract(SprayProductEntity p)
    {
        var its = new SprayProduct { Id = p.Id.ToString(), Name = p.Name, UsedFor = p.UsedFor, RainFreeHours = p.RainFreeHours ?? 0, MaxC = p.MaxC ?? 0, BeeWarning = p.BeeWarning, ReapplyDays = p.ReapplyDays ?? 0, KeepOffHours = p.KeepOffHours ?? 0, KeepOffUntilDry = p.KeepOffUntilDry, PutAway = p.PutAway, Note = p.Note, Revision = Revisions.Of(p.UpdatedAt) };
        if (p.WithholdingDays is { } days) its.WithholdingDays = days;
        return its;
    }
}
