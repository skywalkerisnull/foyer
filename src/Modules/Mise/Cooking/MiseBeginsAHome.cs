using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Cooking;

/// <summary>
/// What a home begins with (ADR-0028, step 9): the guides for roasting, and when its list for the shop began. The first home got them from migrations, which run once for everybody, so a later one gets them here,
/// as they were then. A change to what's given is made here and not in what any home has.
/// </summary>
public sealed class MiseBeginsAHome(MiseDbContext db, TimeProvider clock) : IBeginsAHome
{
    public string Part => MiseModule.Id;

    public async Task BeginAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // By name, as ids are each home's own. A guide and its times are saved together, so one that's there is whole.
        var there = (await db.RoastProfiles.Select(p => p.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var guide in Guides.Where(g => !there.Contains(g.Name)))
        {
            var id = Guid.CreateVersion7();
            db.RoastProfiles.Add(new RoastProfileEntity
            {
                Id = id, Name = guide.Name, OvenC = guide.OvenC, BenchMinutes = guide.Bench, InitialMinutes = guide.Initial, InitialNote = guide.InitialNote, RestMinutes = guide.Rest, Notes = guide.Notes, UpdatedAt = now,
                Timings = [.. guide.Times.Select(t => new RoastTimingEntity { ProfileId = id, Doneness = t.Doneness, MinutesPerKg = t.MinutesPerKg, TargetCoreC = t.CoreC })],
            });
        }

        await db.SaveChangesAsync(ct);
        await db.InsertMissingAsync(new ShoppingBeganEntity { Id = 1, At = now }, ct);
    }

    private sealed record Guide(string Name, int OvenC, int Bench, int Initial, string InitialNote, int Rest, string Notes, (short Doneness, decimal MinutesPerKg, int CoreC)[] Times);

    private static readonly Guide[] Guides =
    [
        new("Beef: rolled rib eye / scotch fillet roast", 200, 20, 0, "", 20,
            "Meat & Livestock Australia chart: 15–20 / 20–25 / 25–30 min per 500 g (rare / medium / well done); times here use the low end, so start probing then. MLA: medium-rare is 60–65°C and medium-well 70°C, with no times given — add them if you like. Take it out 3–6°C short of the target; it keeps cooking while resting. Rest 10–20 min. Bench 20 min: Teys. Rest from MLA's 1.5 kg rib eye recipe. Sources: https://australianbeef.com.au/link/b4eba97f76ab4d3e9b8b20077071b685.aspx https://www.australianbeef.com.au/cooking/cooking-techniques/how-to-tell-when-your-beef-is-done/ https://au.teysgroup.com/food-info/tips-making-delicious-roast-beef/",
            [(1, 30m, 60), (3, 40m, 65), (5, 50m, 75)]),
        new("Beef: standing rib roast (bone-in)", 200, 20, 0, "", 20,
            "Meat & Livestock Australia chart: 15–20 / 20–25 / 25–30 min per 500 g (rare / medium / well done); times here use the low end, so start probing then. MLA: medium-rare is 60–65°C and medium-well 70°C, with no times given — add them if you like. Take it out 3–6°C short of the target; it keeps cooking while resting. Rest 10–20 min. Bench 20 min: Teys. MLA has no separate bone-in guide; same row as the other prime roasts. Sources: https://australianbeef.com.au/link/b4eba97f76ab4d3e9b8b20077071b685.aspx https://au.teysgroup.com/food-info/tips-making-delicious-roast-beef/",
            [(1, 30m, 60), (3, 40m, 65), (5, 50m, 75)]),
        new("Beef: eye fillet roast", 200, 20, 0, "", 10,
            "Meat & Livestock Australia chart: 15–20 / 20–25 / 25–30 min per 500 g (rare / medium / well done); times here use the low end, so start probing then. MLA: medium-rare is 60–65°C and medium-well 70°C, with no times given — add them if you like. Take it out 3–6°C short of the target; it keeps cooking while resting. Rest 10–20 min. Bench 20 min: Teys. Sear it all over in a hot pan before it goes in (MLA fillet recipe). Sources: https://australianbeef.com.au/link/b4eba97f76ab4d3e9b8b20077071b685.aspx https://au.teysgroup.com/food-info/tips-making-delicious-roast-beef/",
            [(1, 30m, 60), (3, 40m, 65), (5, 50m, 75)]),
        new("Beef: rump or sirloin roast", 200, 20, 0, "", 20,
            "Meat & Livestock Australia chart: 15–20 / 20–25 / 25–30 min per 500 g (rare / medium / well done); times here use the low end, so start probing then. MLA: medium-rare is 60–65°C and medium-well 70°C, with no times given — add them if you like. Take it out 3–6°C short of the target; it keeps cooking while resting. Rest 10–20 min. Bench 20 min: Teys. Sources: https://australianbeef.com.au/link/b4eba97f76ab4d3e9b8b20077071b685.aspx https://au.teysgroup.com/food-info/tips-making-delicious-roast-beef/",
            [(1, 30m, 60), (3, 40m, 65), (5, 50m, 75)]),
        new("Beef: topside, silverside, blade or round roast", 160, 20, 0, "", 20,
            "MLA chart for the tougher roasting cuts: 160°C, 20–25 / 25–30 / 30–35 min per 500 g; low end used. MLA: medium-rare is 60–65°C and medium-well 70°C, with no times given — add them if you like. Take it out 3–6°C short of the target; it keeps cooking while resting. Rest 10–20 min. Bench 20 min: Teys. Sources: https://australianbeef.com.au/link/b4eba97f76ab4d3e9b8b20077071b685.aspx https://au.teysgroup.com/food-info/tips-making-delicious-roast-beef/",
            [(1, 40m, 60), (3, 50m, 65), (5, 60m, 75)]),
        new("Lamb: leg, boneless or easy-carve", 180, 0, 0, "", 15,
            "MLA lamb chart (no fan): 19 / 26 / 30 min per 500 g. It keeps cooking while resting, so take it out a little early. No sourced bench time: set your own (under 2 hours). Rest from MLA leg recipes. Source: https://www.australianlamb.com.au/cooking/handy-lamb-hacks/time-your-lamb-to-cooked-perfection/",
            [(1, 38m, 58), (3, 52m, 65), (5, 60m, 70)]),
        new("Lamb: leg, bone-in", 180, 0, 0, "", 15,
            "MLA has no chart row for bone-in leg: these are worked out from its 1.5 kg recipe (60 / 75 / 90 min), with the lamb chart's temperatures. No sourced bench time. Sources: https://www.australianlamb.com.au/recipes/sticky-asian-style-lamb-leg/ https://www.australianlamb.com.au/cooking/handy-lamb-hacks/time-your-lamb-to-cooked-perfection/",
            [(1, 40m, 58), (3, 50m, 65), (5, 60m, 70)]),
        new("Lamb: butterflied leg", 180, 0, 0, "", 15,
            "MLA lamb chart: 12 / 15 / 18 min per 500 g. No sourced bench time. Source: https://www.australianlamb.com.au/cooking/handy-lamb-hacks/time-your-lamb-to-cooked-perfection/",
            [(1, 24m, 58), (3, 30m, 65), (5, 36m, 70)]),
        new("Lamb: shoulder, boned and rolled", 180, 0, 0, "", 20,
            "MLA lamb chart: 19 / 26 / 31 min per 500 g. For a slow roast instead, MLA says 160–180°C for about 2 hours. No sourced bench time. Source: https://www.australianlamb.com.au/cooking/handy-lamb-hacks/time-your-lamb-to-cooked-perfection/",
            [(1, 38m, 58), (3, 52m, 65), (5, 62m, 70)]),
        new("Pork: leg roast with crackling", 180, 0, 50, "240°C until the rind crackles (up to 50 min; 220°C fan)", 10,
            "Australian Pork: 240°C until the rind crackles, up to 50 min, then 180°C (160°C fan) for 35 min per kg; rest 10 min. Dry the rind in the fridge overnight. Australian Pork says 65°C; 70°C here follows the Food Safety Information Council (70–75°C for pork roasts). Sources: https://www.pork.com.au/cut/leg-roast/ https://www.foodsafety.asn.au/safe-cooking-temperatures/",
            [(5, 35m, 70)]),
        new("Pork: rolled loin with crackling", 180, 0, 40, "240°C until the rind crackles (about 40 min; 220°C fan)", 10,
            "Australian Pork: 240°C for about 40 min until the rind crackles, then 180°C (160°C fan) for 30–35 min per kg; rest 10–15 min. Australian Pork says 65°C; 70°C here follows the Food Safety Information Council. Sources: https://www.pork.com.au/roast-hints/ https://www.foodsafety.asn.au/safe-cooking-temperatures/",
            [(5, 35m, 70)]),
        new("Pork: belly", 180, 0, 50, "240°C until the rind crackles (up to 50 min)", 10,
            "Australian Pork cut guide: up to 50 min at 240°C, then 180°C for 35 min per kg; rest 10 min. Core 70°C per the Food Safety Information Council. Sources: https://www.pork.com.au/cut/rolled-pork-belly/ https://www.foodsafety.asn.au/safe-cooking-temperatures/",
            [(5, 35m, 70)]),
        new("Chicken: whole", 190, 0, 0, "", 10,
            "Ingham's: 190°C conventional (180°C fan), 20–25 min per 500 g (low end used), rest 10 min. Must reach 75°C in the thickest part of the thigh (Food Safety Information Council; Ingham's says 82°C). Sources: https://inghams.com.au/products/inghams-whole-chicken/ https://www.foodsafety.asn.au/safe-cooking-temperatures/",
            [(5, 40m, 75)]),
        new("Turkey: whole", 180, 0, 0, "", 10,
            "Ingham's: 180°C (160°C fan), about 40–45 min per kg; take the foil off for the last 30 min; rest 10 min. Must reach 75°C (Food Safety Information Council; Ingham's says 82°C). Sources: https://inghams.com.au/products/inghams-frozen-whole-turkey-6kg https://www.foodsafety.asn.au/safe-cooking-temperatures/",
            [(5, 40m, 75)]),
    ];
}
