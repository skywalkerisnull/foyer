using Feeding.Contracts.V1;
using Foyer;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

namespace Feeding.Module.Web;

/// <summary>Someone else's change and this one, to compare: a line for each thing either changed, as it is now and as it would be with this one saved.</summary>
public sealed record Clash(IReadOnlyList<(string Name, string Now, string After)> Lines);

/// <summary>One record, open to be changed.</summary>
/// <param name="What">What it is, and <paramref name="When"/>, as it's recorded.</param>
public sealed record Open(Posted Fields, DateOnly Day, string? GoesToo, string What = "", string When = "");

/// <summary>One that's been deleted, to be read.</summary>
public sealed record Read(string What, string When, IReadOnlyList<(string Name, string Said)> Lines);

public sealed record Corrected(bool Saved, Posted Fields, IReadOnlyDictionary<string, string> Errors, Clash? Clash = null);

/// <summary>Changing what's already recorded, without undoing a change someone else made meanwhile.</summary>
public sealed class Corrections(FeedingClient api, Forms forms, Household home)
{
    /// <summary>What on the timeline can be changed: a meal is logged with its foods, and is one of its own afterwards.</summary>
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(Logbook.Kinds) { "meal" };

    /// <summary>What the end of a page's address says was just done there, and what can be put back. All of what was eaten together is "gone", or has "less" in it.</summary>
    public static (string? Said, (string Kind, int Id)? Undo) Done(string? done) => done?.Split('-') is [var how, var kind, var id] && int.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var gone)
        ? (how, kind) switch
        {
            ("deleted", _) when Kinds.Contains(kind) => ($"{Marks.NameOf(kind)} deleted", (kind, gone)),
            ("gone", "food" or "meal") => ("Solids deleted", ($"{Sittings.Kind}-{kind}", gone)),
            ("less", "food" or "meal") => ("Saved, with less in it", ($"{Sittings.Kind}-{kind}", gone)),
            _ => (null, null),
        }
        : (done switch { "saved" => "Saved", "restored" => "Restored", { } logged when logged.StartsWith("logged-", StringComparison.Ordinal) && Kinds.Contains(logged[7..]) => $"{Marks.NameOf(logged[7..])} recorded", _ => null }, null);

    public Task<Open> OpenAsync(string kind, int id, CancellationToken ct) => kind switch
    {
        "feed" => ReadAsync<Feed>(kind, id, f => new(forms.Of(f), Day(f.Time), f.WithNappy ? "The nappy recorded with it goes too." : null, Words.Of(f), home.When(f.Time)), ct),
        "nappy" => ReadAsync<Nappy>(kind, id, n => new(forms.Of(n), Day(n.Time), n.WithFeed ? "The feed recorded with it goes too." : null, Words.Of(n), home.When(n.Time)), ct),
        "sleep" => ReadAsync<Sleep>(kind, id, s => new(forms.Of(s), Day(s.EndTime ?? s.StartTime), null, Slept(s), home.When(s.StartTime)), ct),
        "dose" => ReadAsync<Dose>(kind, id, d => new(forms.Of(d), Day(d.Time), null, d.MedicineName, home.When(d.Time)), ct),
        "measurement" => ReadAsync<Measurement>(kind, id, m => new(forms.Of(m), Day(m.Time), null, Words.Of(m), home.When(m.Time)), ct),
        "medicine" => ReadAsync<Medicine>(kind, id, m => new(forms.Of(m), home.Today, "The doses given stay.", m.Name, ""), ct),
        "event" => ReadAsync<Event>(kind, id, e => new(forms.Of(e), Day(e.Time), null, e.Title, home.When(e.Time)), ct),
        "solids" => ReadAsync<Serving>(kind, id, s => new(forms.Of(s), Day(s.Time), null, s.Name, home.When(s.Time)), ct),
        "meal" => ReadAsync<Serving>(kind, id, s => new(forms.Of(s), Day(s.Time), "The foods in it go too.", s.Name, home.When(s.Time)), ct),
        "reaction" => ReadAsync<Reaction>(kind, id, r => new(forms.Of(r), Day(r.Time), r.FoodIds.Count > 0 ? "Its foods may then be said to be due again." : null, r.Description, home.When(r.Time)), ct),
        "food" => ReadAsync<Food>(kind, id, f => new(forms.Of(f), home.Today, "When it was given, and any reaction to it, stay."), ct),
        "recipe" => ReadAsync<Meal>(kind, id, m => new(forms.Of(m), home.Today, "When it was given stays."), ct),
        _ => throw new ApiNotFoundException(),
    };

    /// <summary>What was deleted, for whoever may read that kind of record: the API says who. What hasn't been is read on its own page.</summary>
    public async Task<Read> DeletedAsync(string kind, int id, CancellationToken ct)
    {
        if (kind == "reaction") names = await NamesAsync(ct);
        return kind switch
        {
            "feed" => await GoneAsync<Feed>(f => f.Deleted ? new(Words.Of(f), home.When(f.Time), [.. Lines(f)]) : null),
            "nappy" => await GoneAsync<Nappy>(n => n.Deleted ? new(Words.Of(n), home.When(n.Time), [.. Lines(n)]) : null),
            "sleep" => await GoneAsync<Sleep>(s => s.Deleted ? new(Slept(s), home.When(s.StartTime), [.. Lines(s)]) : null),
            "dose" => await GoneAsync<Dose>(d => d.Deleted ? new(d.MedicineName, home.When(d.Time), [.. Lines(d)]) : null),
            "measurement" => await GoneAsync<Measurement>(m => m.Deleted ? new(Words.Of(m), home.When(m.Time), [.. Lines(m)]) : null),
            "event" => await GoneAsync<Event>(e => e.Deleted ? new(e.Title, home.When(e.Time), [.. Lines(e)]) : null),
            "solids" or "meal" => await GoneAsync<Serving>(s => s.Deleted ? new(s.Name, home.When(s.Time), [.. Lines(s), .. s.HasMealId ? [("Foods", string.Join(", ", s.Foods.Select(f => $"{f.Name} {f.Amount}".TrimEnd())))] : Array.Empty<(string, string)>()]) : null),
            "reaction" => await GoneAsync<Reaction>(r => r.Deleted ? new(r.Description, home.When(r.Time), [.. Lines(r)]) : null),
            _ => throw new ApiNotFoundException(),
        };

        async Task<Read> GoneAsync<T>(Func<T, Read?> read) where T : IMessage, new() => read(await api.GetAsync<T>(kind, id, ct, deleted: true)) ?? throw new ApiNotFoundException();
    }

    private static string Slept(Sleep s) => s.EndTime is null ? "Still asleep" : $"Slept {Household.Span((int)(s.EndTime.ToDateTime() - s.StartTime.ToDateTime()).TotalMinutes)}";

    public Task<Corrected> SaveAsync(string kind, int id, Posted p, CancellationToken ct) => kind switch
    {
        "feed" => SaveAsync<Feed>(kind, id, p, forms.Of, forms.Fill, (f, v) => f.UpdateTime = v, Lines, ct),
        "nappy" => SaveAsync<Nappy>(kind, id, p, forms.Of, forms.Fill, (n, v) => n.UpdateTime = v, Lines, ct),
        "sleep" => SaveAsync<Sleep>(kind, id, p, forms.Of, forms.Fill, (s, v) => s.UpdateTime = v, Lines, ct),
        "dose" => SaveAsync<Dose>(kind, id, p, forms.Of, forms.Fill, (d, v) => d.UpdateTime = v, Lines, ct),
        "measurement" => SaveAsync<Measurement>(kind, id, p, forms.Of, forms.Fill, (m, v) => m.UpdateTime = v, Lines, ct),
        "medicine" => SaveAsync<Medicine>(kind, id, p, forms.Of, Forms.Fill, (m, v) => m.UpdateTime = v, Lines, ct),
        "event" => SaveAsync<Event>(kind, id, p, forms.Of, forms.Fill, (e, v) => e.UpdateTime = v, Lines, ct),
        "solids" or "meal" => SaveAsync<Serving>(kind, id, p, forms.Of, forms.Fill, (s, v) => s.UpdateTime = v, Lines, ct),
        "reaction" => SaveAsync<Reaction>(kind, id, p, forms.Of, forms.Fill, (r, v) => r.UpdateTime = v, Lines, ct),
        "baby" => SaveAsync<Baby>(kind, id, p, Forms.Of, Forms.Fill, (b, v) => b.UpdateTime = v, Lines, ct),
        "food" => SaveAsync<Food>(kind, id, p, forms.Of, Forms.Fill, (f, v) => f.UpdateTime = v, Lines, ct),
        "recipe" => SaveAsync<Meal>(kind, id, p, forms.Of, Forms.Fill, (m, v) => m.UpdateTime = v, Lines, ct),
        _ => throw new ApiNotFoundException(),
    };

    /// <summary>A new medicine, food or meal.</summary>
    public async Task<Corrected> AddAsync(string kind, Posted p, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        try
        {
            switch (kind)
            {
                case "medicine":
                    var medicine = new Medicine { ClientId = p["client_id"] };
                    Forms.Fill(medicine, p, errors);
                    if (errors.Count == 0) await api.AddAsync(medicine, ct, p.Ids("also_baby_ids"));
                    break;
                case "food":
                    var food = new Food { ClientId = p["client_id"] };
                    Forms.Fill(food, p, errors);
                    if (errors.Count == 0) await api.AddAsync(food, ct);
                    break;
                case "recipe":
                    var meal = new Meal { ClientId = p["client_id"] };
                    Forms.Fill(meal, p, errors);
                    if (errors.Count == 0) await api.AddAsync(meal, ct);
                    break;
                default: throw new ApiNotFoundException();
            }

            return new(errors.Count == 0, p, errors);
        }
        catch (ApiValidationException e)
        {
            return new(false, p, Named(e));
        }
    }

    private async Task<Open> ReadAsync<T>(string kind, int id, Func<T, Open> open, CancellationToken ct) where T : IMessage, new() => open(await api.GetAsync<T>(kind, id, ct));

    private async Task<Corrected> SaveAsync<T>(string kind, int id, Posted p, Func<T, Posted> of, Action<T, Posted, Dictionary<string, string>> fill, Action<T, Timestamp?> seen,
        Func<T, IEnumerable<(string, string)>> lines, CancellationToken ct) where T : IMessage<T>, new()
    {
        try
        {
            var now = await api.GetAsync<T>(kind, id, ct);
            var mine = now.Clone();
            var errors = new Dictionary<string, string>();
            fill(mine, p, errors);
            if (errors.Count > 0) return new(false, p, errors);
            if (mine is Dose dose && now is Dose { MedicineId: var was } && dose.MedicineId != was) dose.MedicineName = await NameAsync(dose.MedicineId, ct);
            seen(mine, Forms.Seen(p["seen"]));
            try
            {
                if (mine is Dose or Feed or Nappy)
                {
                    if (await MoveAsync(kind, id, mine, p, ct) is { } asked) return new(false, p, asked);
                }
                else await api.ChangeAsync(kind, id, mine, home.Zone.Id, ct);
                return new(true, p, Logbook.NoErrors);
            }
            catch (ApiChangedException)
            {
                // Saving again after seeing this means it, so the form is now of the record as it is.
                now = await api.GetAsync<T>(kind, id, ct);
                // What wasn't touched here is left as they made it.
                var opened = now.Clone();
                fill(opened, p.Before(), []);
                p = p.Onto(of(now)).With(Forms.Sure, "").With(Partials.AlsoFor.Sure, ""); // A yes was to it as it was.
                mine = now.Clone();
                fill(mine, p, errors);
                if (mine is Dose given && now is Dose { MedicineId: var before } && given.MedicineId != before) given.MedicineName = await NameAsync(given.MedicineId, ct);
                // Already as typed: Save was pressed twice, and the first did it.
                if (errors.Count == 0 && mine.Equals(now)) return new(true, p, Logbook.NoErrors);
                if (now is Reaction or Food or Meal) names = await NamesAsync(ct);
                return new(false, p, errors, new([.. lines(now).Zip(lines(mine), lines(opened)).Where(l => l.First != l.Second || l.First != l.Third).Select(l => (l.First.Item1, l.First.Item2, l.Second.Item2))]));
            }
        }
        catch (ApiNotFoundException)
        {
            return new(false, p, new Dictionary<string, string> { [""] = $"This was deleted while you had it open. It can be restored from the {(kind switch { "medicine" => "list of medicines", "food" or "recipe" => "list of foods", _ => "timeline" })}." });
        }
        catch (ApiValidationException e)
        {
            return new(false, p, Named(e));
        }
    }

    /// <summary>A dose moved, or of another medicine, is asked about as a new one is (<see cref="Logbook"/>), and so is vitamin D on a feed: null once it's changed.</summary>
    private async Task<Dictionary<string, string>?> MoveAsync<T>(string kind, int id, T record, Posted p, CancellationToken ct) where T : IMessage, new()
    {
        try
        {
            await api.ChangeIfDueAsync(kind, id, record, ct);
            return null;
        }
        catch (ApiValidationException e) when (e.Fields.ContainsKey("only_if_due"))
        {
            var (what, against) = record switch
            {
                Dose d => ($"{d.MedicineId}", await api.DoseCheckAsync(d.MedicineId, d.Time?.ToDateTime(), ct, but: id)),
                Feed f => ("vitamin-d", await api.VitaminDCheckAsync(f.Time?.ToDateTime(), ct, but: id)),
                Nappy n => ("vitamin-d", await api.VitaminDCheckAsync(n.Time?.ToDateTime(), ct, but: id)),
                _ => throw new InvalidOperationException($"A {kind} isn't given."),
            };
            var sure = $"{what} {p["date"]} {p["time"]} {against.NearTime?.Seconds} {against.Given}";
            // No longer so, unless another has been given since: that isn't what anybody said yes to.
            if (against.Fine) await api.ChangeIfDueAsync(kind, id, record, ct);
            else if (p["sure"] != sure) return new() { ["sure"] = home.Against(against), ["sure_of"] = sure };
            else await api.ChangeAsync(kind, id, record, home.Zone.Id, ct);
            return null;
        }
    }

    private IEnumerable<(string, string)> Lines(Feed f) => [("What", Words.Of(f)), ("Attachment", Or(f.Attachment, "Not said")), ("Vitamin D", f.VitaminD ? "Given" : "Not given"), ("When", home.When(f.Time)), ("Notes", Or(f.Notes))];
    private IEnumerable<(string, string)> Lines(Nappy n) => [("What", Words.Of(n)), ("Bowels", Or(n.Bowels)), ("Colour", Or(n.Colour)), ("When", home.When(n.Time)), ("Notes", Or(n.Notes))];
    private IEnumerable<(string, string)> Lines(Sleep s) => [("Fell asleep", home.When(s.StartTime)), ("Woke", s.EndTime is null ? "Still asleep" : home.When(s.EndTime))];
    private IEnumerable<(string, string)> Lines(Dose d) => [("Medicine", d.MedicineName), ("When", home.When(d.Time)), ("Notes", Or(d.Notes))];

    private IEnumerable<(string, string)> Lines(Measurement m) =>
    [
        ("Measured", Or(Words.Of(m), "Nothing")),
        .. m.HasWeightKg ? [("Scales", Or(Words.Of(m.Scale), "Not said"))] : Array.Empty<(string, string)>(),
        .. m.HasLengthCm ? [("Measured with", Or(Words.Of(m.LengthMethod), "Not said")), ("The baby was", Or(Words.Of(m.LengthPosture), "Not said"))] : Array.Empty<(string, string)>(),
        .. m.HasTemperatureC ? [("Taken", Or(Words.Of(m.TemperatureSite), "Not said")), ("Room", m.HasRoomTemperatureC ? $"{Words.Figure(m.RoomTemperatureC)} °C" : "Not said")] : Array.Empty<(string, string)>(),
        ("When", home.When(m.Time)), ("Notes", Or(m.Notes)),
    ];

    private static IEnumerable<(string, string)> Lines(Medicine m) => [("Name", m.Name), ("How often", Words.Rules(m)), ("Given now", m.Active ? "Yes" : "No"), ("Notes", Or(m.Notes)),
        ("This child's own limits", Or(Words.Own(m.ForBaby))), ("This child's own notes", Or(m.ForBaby.Notes))];
    private IEnumerable<(string, string)> Lines(Event e) => [("What", e.Title), ("Kind", Or(e.Category)), ("When", home.When(e.Time)), ("Notes", Or(e.Notes))];

    private IEnumerable<(string, string)> Lines(Serving s) => [("What", s.Name), ("Meal", s.MealOfDay == MealOfDay.Unspecified ? "Not said" : s.MealOfDay.ToString()), ("When", home.When(s.Time)), ("Notes", Or(s.Notes))];
    private IEnumerable<(string, string)> Lines(Reaction r) => [("What you saw", r.Description), ("How bad", Or(r.Severity)), ("Foods", Or(Foods(r.FoodIds))), ("When", home.When(r.Time)), ("Notes", Or(r.Notes))];
    private IEnumerable<(string, string)> Lines(Food f) =>
        [("Name", f.Name), ("What it is", Or(f.Tier)), ("Allergen", f.Allergen ? "Yes" : "No"), ("Kinds", Or(Listed(f.KindIds, names.Kinds))), ("Made from", Or(Foods(f.MadeFrom))), ("How often", f.HasEveryDays ? Words.Count(f.EveryDays, "day", "days") : "As its kinds say")];
    private IEnumerable<(string, string)> Lines(Meal m) => [("Name", m.Name), ("Foods", Or(string.Join(", ", m.Foods.Select(f => $"{Foods([f.FoodId])} {f.Amount}".TrimEnd())))), ("Notes", Or(m.Notes))];

    public static IEnumerable<(string, string)> Lines(Baby b) =>
        [("Name", Or(b.Name, "Not said")), ("Date of birth", DateOnly.TryParseExact(b.BirthDate, "yyyy-MM-dd", out var born) ? born.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) : Or(b.BirthDate, "Not said")), ("Sex", Or(b.Sex)),
            ("Weight at birth", b.HasBirthWeightKg ? $"{Words.Figure(b.BirthWeightKg * 1000)} g" : "Not said"), ("Length at birth", b.HasBirthLengthCm ? $"{Words.Figure(b.BirthLengthCm)} cm" : "Not said"), ("Notes", Or(b.Notes)), ("Colour", ChildColours.All.FirstOrDefault(c => c.Id == b.Colour).Name ?? "Not said")];

    private sealed record Known(IReadOnlyDictionary<int, string> Foods, IReadOnlyDictionary<int, string> Kinds, IReadOnlyDictionary<int, string> Meals);
    private Known names = new(new Dictionary<int, string>(), new Dictionary<int, string>(), new Dictionary<int, string>());
    private async Task<Known> NamesAsync(CancellationToken ct) => new((await api.FoodsAsync(home.Zone.Id, ct, deleted: true)).ToDictionary(f => f.Id, f => f.Name),
        (await api.FoodKindsAsync(ct)).ToDictionary(k => k.Id, k => k.Name), (await api.MealsAsync(ct, deleted: true)).ToDictionary(m => m.Id, m => m.Name));
    private string Foods(IEnumerable<int> ids) => Listed(ids, names.Foods);
    private static string Listed(IEnumerable<int> ids, IReadOnlyDictionary<int, string> names) => string.Join(", ", ids.Select(id => names.GetValueOrDefault(id, "One that's gone")).Order(StringComparer.CurrentCultureIgnoreCase));

    /// <summary>What's wrong, under the names the boxes have.</summary>
    private static IReadOnlyDictionary<string, string> Named(ApiValidationException e) =>
        e.Fields.Count > 0 ? e.Fields.ToDictionary(f => f.Key is "foods" or "made_from" or "items" ? "food_ids" : f.Key.Replace("for_baby.", "own_", StringComparison.Ordinal), f => f.Value) : new Dictionary<string, string> { [""] = e.Message };

    /// <summary>What's planned for one meal of one day. Someone else's change to the same one is put together with this one, to be looked at before it's saved.</summary>
    public async Task<Corrected> PlanAsync(DateOnly day, MealOfDay meal, Posted p, CancellationToken ct)
    {
        var wanted = Planned(p);
        try
        {
            await api.SetPlanAsync(wanted, ct, p.Ids(Partials.AlsoFor.Field), Partials.AlsoFor.Yes(p));
            return new(true, p, Logbook.NoErrors);
        }
        catch (ApiValidationException e)
        {
            return new(false, p, Named(e));
        }
        catch (ApiChangedException)
        {
            var now = await PlannedAsync(day, meal, ct);
            p = p.Onto(Forms.Of(now)).With(Forms.Sure, "").With(Partials.AlsoFor.Sure, "");
            names = await NamesAsync(ct);
            return new(false, p, Logbook.NoErrors, new([("Planned", Line(now), Line(Planned(p)))]));
        }

        PlannedMeal Planned(Posted from) => new()
        {
            Date = $"{day:yyyy-MM-dd}", MealOfDay = meal, Version = from["seen"], EvenIfReacted = { from.Ids(Forms.Sure) }, Items = { from.Ids("food_ids").Select(id => new PlannedItem { FoodId = id }), from.Ids("meal_ids").Select(id => new PlannedItem { MealId = id }) },
        };
        string Line(PlannedMeal of) => Or(Words.List(Listed(of.Items.Where(i => i.HasMealId).Select(i => i.MealId), names.Meals), Foods(of.Items.Where(i => i.HasFoodId).Select(i => i.FoodId))), "Nothing");
    }

    public async Task<PlannedMeal> PlannedAsync(DateOnly day, MealOfDay meal, CancellationToken ct) => (await api.PlanAsync(day, day, ct)).SingleOrDefault(m => m.MealOfDay == meal) ?? new() { Date = $"{day:yyyy-MM-dd}", MealOfDay = meal };

    private async Task<string> NameAsync(int medicine, CancellationToken ct) => (await api.TodayAsync(home.Zone.Id, ct)).Medicines.FirstOrDefault(m => m.Id == medicine)?.Name ?? "Another medicine";

    private DateOnly Day(Timestamp at) => DateOnly.FromDateTime(home.Local(at));
    private static string Or(string words, string none = "None") => words.Length > 0 ? words : none;
    private static string Or<T>(T choice) where T : struct, System.Enum => Convert.ToInt32(choice, null) == 0 ? "Not said" : Words.Spaced(choice.ToString());
}
