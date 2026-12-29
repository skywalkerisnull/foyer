using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services;

/// <summary>
/// Seeds reference data for solids tracking.
/// Bump <see cref="CurrentVersion"/> whenever the seed data changes —
/// the seeder will re-run and fill any gaps without touching user data.
/// </summary>
public static class SolidsDataSeeder
{
    private const string SeedName      = "SolidsData";
    private const int    CurrentVersion = 2;

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope    = services.CreateScope();
        var factory        = scope.ServiceProvider.GetRequiredService<IDbContextFactory<FeedingContext>>();
        await using var db = await factory.CreateDbContextAsync();

        var history = await db.SeedHistory.FirstOrDefaultAsync(h => h.SeedName == SeedName);
        if (history != null && history.Version >= CurrentVersion) return;

        // ── Upsert classifications ────────────────────────────────────────────
        var classificationDefs = new (string Name, string Colour)[]
        {
            ("Fruit & Vegetable", "#C8E6C9"),
            ("Grain",             "#FFF9C4"),
            ("Legume",            "#DCEDC8"),
            ("Seed",              "#F8BBD9"),
            ("Dairy",             "#BBDEFB"),
            ("Meat & Protein",    "#FFCCBC"),
            ("Tree Nut",          "#D7CCC8"),
            ("Seafood",           "#B2EBF2"),
            ("Allergen",          "#FFCDD2"),
        };

        var existing = await db.FoodClassifications
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .ToDictionaryAsync(c => c.Name);

        foreach (var (name, colour) in classificationDefs)
        {
            if (existing.TryGetValue(name, out var c))
            {
                c.Colour = colour; // update colour if changed
            }
            else
            {
                db.FoodClassifications.Add(new FoodClassification
                {
                    Name      = name,
                    Colour    = colour,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }
        await db.SaveChangesAsync();

        // Reload so we have IDs for everything
        var classifications = await db.FoodClassifications
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .ToDictionaryAsync(c => c.Name);

        // Bootstrap Allergen classification to weekly (7 days) if not already configured
        if (classifications.TryGetValue("Allergen", out var allergen) && !allergen.DefaultFrequencyDays.HasValue)
            allergen.DefaultFrequencyDays = 7;

        await db.SaveChangesAsync();

        var fv      = classifications["Fruit & Vegetable"];
        var grain   = classifications["Grain"];
        var legume  = classifications["Legume"];
        var seed    = classifications["Seed"];
        var dairy   = classifications["Dairy"];
        var meat    = classifications["Meat & Protein"];
        var treeNut = classifications["Tree Nut"];
        var seafood = classifications["Seafood"];
        var alg     = classifications["Allergen"];

        // ── Food definitions: (name, classifications[]) ──────────────────────
        // Frequency is null — all foods inherit from their classification.
        var foodDefs = new List<(string Name, FoodClassification[] Classes)>();

        void Add(string name, params FoodClassification[] classes)
            => foodDefs.Add((name, classes));

        // Fruit & Vegetables
        foreach (var n in new[]
        {
            "Apple", "Apricot", "Asparagus", "Avocado", "Banana", "Beetroot",
            "Blueberry", "Broccoli", "Capsicum", "Carrot", "Cauliflower", "Corn",
            "Eggplant", "Fig", "Garlic", "Kiwi", "Leek", "Mango", "Melon",
            "Mushroom", "Nectarine", "Onion", "Orange", "Parsnip", "Peach", "Pear",
            "Peas", "Pineapple", "Potato", "Pumpkin", "Raspberry", "Spinach",
            "Strawberry", "Sweet Potato", "Tomato", "Watermelon", "Zucchini"
        }) Add(n, fv);

        // Grains
        Add("Quinoa", grain);
        Add("Rice",   grain);
        Add("Barley", grain, alg);
        Add("Oats",   grain, alg);
        Add("Wheat",  grain, alg);

        // Legumes
        Add("Chickpeas", legume);
        Add("Lentils",   legume);
        Add("Peanuts",   legume, alg);
        Add("Soy",       legume, alg);

        // Seeds
        Add("Poppy Seeds",   seed);
        Add("Mustard Seeds", seed, alg);
        Add("Sesame",        seed, alg);

        // Dairy
        Add("Cheese",     dairy, alg);
        Add("Cow's Milk", dairy, alg);

        // Meat & Protein
        Add("Beef",      meat);
        Add("Chicken",   meat);
        Add("Pork",      meat);
        Add("Turkey",    meat);
        Add("Tofu",      meat, legume);
        Add("Egg",       meat, alg);
        Add("Fish",      meat, seafood, alg);
        Add("Shellfish", meat, seafood, alg);

        // Tree Nuts
        foreach (var n in new[]
        {
            "Almond", "Brazil Nut", "Cashew", "Hazelnut",
            "Pecan", "Pine Nut", "Pistachio", "Walnut"
        }) Add(n, treeNut, alg);

        // ── Upsert foods & their classification links ─────────────────────────
        var existingFoods = await db.SolidFoods
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .Include(f => f.Classifications)
            .ToDictionaryAsync(f => f.Name);

        int sortOrder = existingFoods.Count > 0
            ? existingFoods.Values.Max(f => f.SortOrder) + 1
            : 1;

        foreach (var (name, classes) in foodDefs)
        {
            SolidFood food;
            if (existingFoods.TryGetValue(name, out var existing2))
            {
                food = existing2;
                // Clear any explicit frequency so the food inherits from its classification
                food.DefaultFrequencyDays = null;
            }
            else
            {
                food = new SolidFood
                {
                    Name                 = name,
                    DefaultFrequencyDays = null, // inherit from classification
                    SortOrder            = sortOrder++,
                    CreatedAt            = DateTime.UtcNow
                };
                db.SolidFoods.Add(food);
                await db.SaveChangesAsync(); // get ID before adding links
            }

            // Add any missing classification links — never removes existing ones
            var existingClassIds = food.Classifications.Select(c => c.Id).ToHashSet();
            foreach (var cls in classes)
            {
                if (!existingClassIds.Contains(cls.Id))
                    food.Classifications.Add(cls);
            }
        }

        await db.SaveChangesAsync();

        // ── Record seed history ───────────────────────────────────────────────
        if (history == null)
            db.SeedHistory.Add(new SeedHistory { SeedName = SeedName, Version = CurrentVersion, AppliedAt = DateTime.UtcNow });
        else
            history.Version = CurrentVersion;

        await db.SaveChangesAsync();
    }
}
