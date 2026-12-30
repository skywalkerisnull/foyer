namespace Foyer.MadeUp;

/// <summary>A back garden drawn to scale, with what grows in it, what grew there before, and a box of seed.</summary>
internal static class Garden
{
    private sealed record Row(string Bed, string Plant, string Variety, int Sown, string Start, int X, int Y, int Wide, int Long, string Layout = "ROWS", string? Climbs = null);

    public static async Task FillAsync(Household home, When when)
    {
        const string Api = "potager/v1/";
        await home.PostAsync("Alex", Api + "areas", new { name = "Back garden", widthCm = 1200, lengthCm = 800, northDeg = 20 });
        var beds = new Dictionary<string, string>();
        foreach (var (name, kind, x, y, wide, length, sun, water, feed, litres) in new (string, string, int, int, int, int, string, int, int, int)[]
        {
            ("Long bed", "RAISED", 250, 130, 400, 120, "FULL", 2, 4, 0), ("Kitchen bed", "RAISED", 250, 320, 300, 120, "FULL", 2, 4, 0), ("Fence bed", "BED", 640, 90, 280, 80, "FULL", 3, 0, 0), ("Wicking box", "RAISED", 560, 330, 160, 100, "FULL", 0, 4, 150),
            ("Shade bed", "BED", 230, 620, 320, 110, "PART", 3, 0, 0), ("Lemon tree", "TREE", 1010, 230, 260, 260, "FULL", 5, 8, 0), ("Mint pot", "POT", 780, 300, 50, 50, "PART", 1, 0, 0), ("Herb pot", "POT", 780, 390, 60, 60, "FULL", 1, 0, 0), ("Strawberry pot", "POT", 850, 480, 60, 60, "FULL", 1, 0, 0),
            ("Pumpkin patch", "BED", 720, 640, 360, 200, "FULL", 3, 0, 0),
        })
        {
            var made = await home.PostAsync("Alex", Api + "beds", new
            {
                name, kind = "BED_KIND_" + kind, sun = "SUN_" + sun, waterEveryDays = water, feedEveryWeeks = feed, widthCm = wide, lengthCm = length, reservoirLitres = litres, hasFloat = litres > 0, placement = new { xCm = x, yCm = y },
            });
            beds[name] = (string)made["id"]!;
        }

        var trellis = (string)(await home.PostAsync("Alex", Api + "supports", new { name = "Trellis", kind = "SUPPORT_KIND_TRELLIS", bedId = beds["Fence bed"], along = "EDGE_NORTH", heightCm = 180 }))["id"]!;
        var stakes = (string)(await home.PostAsync("Alex", Api + "supports", new { name = "Tomato stakes", kind = "SUPPORT_KIND_STAKES", bedId = beds["Long bed"], along = "EDGE_MIDDLE", heightCm = 180 }))["id"]!;

        var plants = (await home.GetAsync("Alex", Api + "plants"))["plants"]!.AsArray();
        string Plant(string name) => (string)plants.First(p => (string)p!["name"]! == name)!["id"]!;
        foreach (var name in (string[])["Tomatoes", "Basil", "Lettuce", "Carrots", "Cucumbers", "Snow peas", "Zucchini", "Silverbeet", "Strawberries", "Mint", "Parsley", "Sweet corn", "Pumpkins", "Beans", "Capsicums", "Radishes", "Beetroot"])
        {
            var its = plants.First(p => (string)p!["name"]! == name)!.DeepClone().AsObject();
            its["chosen"] = true;
            await home.PutAsync("Alex", Api + "plants/" + its["id"], its);
        }

        await home.PostAsync("Alex", Api + "seed-packets:add", new
        {
            packets = new object[]
            {
                Packet("Tomatoes", "Red cherry", 130, "SOME", 18), Packet("Carrots", "Orange stump", 60, "PLENTY", 0), Packet("Basil", "Sweet", 90, "SOME", 0), Packet("Beans", "Climbing blue", 420, "SOME", 24), Packet("Zucchini", "Green bush", 80, "NEARLY_OUT", 4), Packet("Sweet corn", "Early gold", 35, "PLENTY", 60),
                Packet("Silverbeet", "Rainbow", 700, "SOME", 0), Packet("Radishes", "Breakfast", 45, "PLENTY", 0), Packet("Lettuce", "Mixed leaves", 390, "NEARLY_OUT", 0), Packet("Pumpkins", "Grey", 150, "SOME", 9),
            },
        });
        object Packet(string plant, string variety, int daysAgo, string left, int seeds) => new
        {
            plantId = Plant(plant), variety, origin = "SEED_ORIGIN_BOUGHT", supplier = "The seed swap", packedOn = when.Day(-daysAgo), left = "SEED_LEFT_" + left, seedsLeft = seeds, keptIn = "The tin in the shed",
        };

        // What was there last season, for what follows what.
        foreach (var (bed, plant, sown, finished, how) in new (string, string, int, int, string)[]
        {
            ("Long bed", "Broccoli", -240, -115, "WELL"), ("Kitchen bed", "Tomatoes", -330, -210, "WELL"), ("Kitchen bed", "Garlic", -200, -40, "SO_SO"), ("Fence bed", "Cucumbers", -320, -230, "FAILED"), ("Pumpkin patch", "Potatoes", -230, -120, "WELL"),
        })
        {
            var id = (string)(await home.PostAsync("Alex", Api + "plantings", new { plantId = Plant(plant), bedId = beds[bed], startedOn = when.Day(sown) }))["id"]!;
            await home.PostAsync("Alex", $"{Api}plantings/{id}:finish", new { finishedOn = when.Day(finished), outcome = "OUTCOME_" + how });
        }

        var growing = new Dictionary<string, string>();
        foreach (var r in new Row[]
        {
            new("Long bed", "Tomatoes", "Red cherry", -62, "SEEDLING", 0, 0, 180, 120, Climbs: "stakes"), new("Long bed", "Basil", "Sweet", -34, "SEEDLING", 185, 0, 60, 60, "BLOCK"), new("Long bed", "Capsicums", "Long red", -30, "SEEDLING", 250, 0, 150, 120), new("Long bed", "Radishes", "Breakfast", -26, "DIRECT", 185, 65, 60, 55),
            new("Kitchen bed", "Lettuce", "Mixed leaves", -48, "SEEDLING", 0, 0, 100, 60), new("Kitchen bed", "Carrots", "Orange stump", -70, "DIRECT", 0, 62, 100, 58), new("Kitchen bed", "Silverbeet", "Rainbow", -80, "SEEDLING", 105, 0, 80, 120), new("Kitchen bed", "Beetroot", "", -40, "DIRECT", 190, 0, 60, 120),
            new("Fence bed", "Snow peas", "", -75, "DIRECT", 0, 0, 130, 80, Climbs: "trellis"), new("Fence bed", "Cucumbers", "Lebanese", -20, "SEEDLING", 140, 0, 130, 80, Climbs: "trellis"),
            new("Wicking box", "Zucchini", "Green bush", -44, "SEEDLING", 0, 0, 100, 100, "BLOCK"), new("Wicking box", "Parsley", "", -110, "SEEDLING", 105, 0, 50, 100), new("Shade bed", "Mint", "", -200, "CUTTING", 0, 0, 90, 110, "BLOCK"),
            new("Mint pot", "Mint", "", -300, "CUTTING", 0, 0, 0, 0), new("Herb pot", "Basil", "", -28, "SEEDLING", 0, 0, 0, 0), new("Strawberry pot", "Strawberries", "", -150, "SEEDLING", 0, 0, 0, 0), new("Pumpkin patch", "Sweet corn", "Early gold", -12, "DIRECT", 0, 0, 160, 200, "BLOCK"),
        })
        {
            var made = await home.PostAsync("Alex", Api + "plantings", new
            {
                plantId = Plant(r.Plant), bedId = beds[r.Bed], variety = r.Variety, startedOn = when.Day(r.Sown), start = "START_" + r.Start, patch = r.Wide > 0 ? new { xCm = r.X, yCm = r.Y, widthCm = r.Wide, lengthCm = r.Long } : null,
                layout = r.Wide > 0 ? "LAYOUT_" + r.Layout : "LAYOUT_UNSPECIFIED", supportId = r.Climbs is null ? "" : r.Climbs == "stakes" ? stakes : trellis,
            });
            growing[r.Bed + r.Plant] = (string)made["id"]!;
        }

        foreach (var (days, bed, plant, amount, unit) in new (int, string, string, double, string)[]
        {
            (-1, "Wicking box", "Zucchini", 3, "EACH"), (-2, "Kitchen bed", "Lettuce", 1, "EACH"), (-3, "Fence bed", "Snow peas", 240, "GRAM"), (-5, "Kitchen bed", "Silverbeet", 1, "BUNCH"), (-6, "Strawberry pot", "Strawberries", 310, "GRAM"), (-6, "Wicking box", "Zucchini", 2, "EACH"),
            (-9, "Fence bed", "Snow peas", 380, "GRAM"), (-10, "Kitchen bed", "Lettuce", 2, "EACH"), (-13, "Strawberry pot", "Strawberries", 260, "GRAM"), (-17, "Kitchen bed", "Silverbeet", 1, "BUNCH"), (-20, "Fence bed", "Snow peas", 150, "GRAM"), (-4, "Wicking box", "Parsley", 1, "BUNCH"),
        })
        {
            await home.PostAsync(days % 2 == 0 ? "Ella" : "Alex", Api + "harvests", new { harvest = new { plantId = Plant(plant), plantingId = growing[bed + plant], pickedOn = when.Day(days), amount, unit = "HARVEST_UNIT_" + unit } });
        }

        foreach (var (days, found) in new[] { (-16, "QUARTER"), (-5, "ABOUT_HALF") }) await home.PostAsync("Sam", $"{Api}beds/{beds["Wicking box"]}:fill", new { found = "FOUND_" + found, filledAt = when.Said(days, "07:30") });

        // Most of what was due has been done, so that the list is a day's and not a month's.
        foreach (var job in (await home.GetAsync("Alex", Api + "jobs"))["jobs"]!.AsArray())
        {
            var (kind, title) = ((string)job!["kind"]!, (string)job["title"]!);
            if (kind is "JOB_KIND_WATER" or "JOB_KIND_FEED" && title is not ("Water Long bed" or "Water Strawberry pot" or "Feed Lemon tree")) await home.PostAsync("Sam", $"{Api}jobs/{job["id"]}:done", new { doneOn = when.Day(title == "Water Fence bed" ? 0 : -1) });
        }
    }
}
