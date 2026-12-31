using System.Globalization;
using Feeding.Contracts.V1;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>What became of a form: the words to say, or its mistakes by field. One that belongs to no field is under "".</summary>
/// <param name="Next">Where to go on to, if it isn't back.</param>
/// <param name="Left">What the form is to hold now, if that isn't what was sent.</param>
/// <param name="PutBack">Where what this took the place of can be put back, when somebody may have meant it. A phone that sent it later says so too.</param>
public sealed record Outcome(string? Said, IReadOnlyDictionary<string, string> Errors, Reacting? Next = null, Posted? Left = null, string? PutBack = null);

/// <summary>To the reaction form, with what was eaten and when.</summary>
public sealed record Reacting(IReadOnlyList<int> Foods, string Date, string Time)
{
    public string Url => $"/feeding/log/reaction{Logbook.Had(Foods, Date, Time)}&after=meal";
}

/// <summary>Turns the logging forms into calls to the API, for the page and for the panel alike.</summary>
public sealed class Logbook(FeedingClient api, Household home, Forms forms, Ways ways)
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string> { "feed", "nappy", "sleep", "dose", "measurement", "event", "solids", "reaction" };
    public static readonly IReadOnlyDictionary<string, string> NoErrors = new Dictionary<string, string>();
    /// <summary>The end of the address of a form about what was eaten, and when.</summary>
    public static string Had(IEnumerable<int> foods, string date, string time) => $"?{string.Concat(foods.Distinct().Select(f => $"food={f}&"))}date={date}&time={time}";

    // Set by the one form being saved, besides what's said of it.
    private Reacting? next;
    private Posted? left;
    private string? putBack;

    /// <summary>
    /// For a food or a meal, on a day from the grid, or for what was eaten at a time, when it's a reaction to it. A day that's no day, still to come or
    /// long past is as if it weren't said, but one with a time is always of something recorded.
    /// </summary>
    public async Task<Posted> FreshAsync(IEnumerable<int>? foods, string? date, string? time = null, int? meal = null)
    {
        var fresh = Fresh(await api.WhoseAsync());
        if (foods?.Where(id => id > 0).ToList() is { Count: > 0 } ids) fresh = fresh.With("food_ids", Posted.Text(ids));
        if (meal is > 0 and var whole) fresh = fresh.With("meal_ids", Posted.Text([whole]));
        // Empty is that nobody wrote the time down.
        var timed = time is "" || TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day > home.Today || (!timed && day <= home.Today.AddDays(-31))) return fresh;
        fresh = fresh.With("date", date!);
        // A square of the tracker is one food on one day, and that's all there is to say but the meal.
        return timed ? fresh.With("time", time!) : fresh.Ids("food_ids") is [var one] && meal is null ? fresh.With("short", Posted.Text([one])) : fresh;
    }

    /// <summary>What a form starts with.</summary>
    private Posted Fresh(int? baby)
    {
        var now = home.Now;
        var (date, time) = (now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), now.ToString("HH:mm", CultureInfo.InvariantCulture));
        return new(new Dictionary<string, string>
        {
            ["date"] = date, ["time"] = time, ["start_date"] = date, ["end_date"] = date, ["end_time"] = time,
            ["category"] = "1", ["meal_of_day"] = "0", ["breast"] = "true",
            // An amount is only filled in for someone who's asked for one: the short forms never make one up.
            ["ebm_ml"] = Starts(FeedingSettings.ExpressedStarts), ["formula_ml"] = Starts(FeedingSettings.FormulaStarts),
            ["clothing_grams"] = "0", ["temperature_site"] = "1", ["scale"] = "0", ["length_method"] = "0", ["length_posture"] = "0", ["wet"] = "0", ["dirty"] = "0", ["bowels"] = "1", ["colour"] = ((int)NappyColour.Brown).ToString(CultureInfo.InvariantCulture),
        });

        string Starts(Foyer.Setting<int> from) => ways.Of(FeedingSettings.FeedsLogged, baby) == Ways.Full ? $"{ways.Of(from, baby)}" : "";
    }

    public async Task<Outcome> SaveAsync(Posted p, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        try
        {
            // Asked before anything is recorded: failing to find out must never look like failing to save.
            var name = await api.NameAsync();
            var said = p.Form switch
            {
                "log-feed" => await FeedAsync(p, errors, ct),
                "log-nappy" => await NappyAsync(p, errors, ct),
                "log-start" => await StartAsync(p, errors, ct),
                "log-end" => await EndAsync(p, errors, ct),
                "log-past" => await PastAsync(p, errors, ct),
                "log-dose" => await DoseAsync(p, errors, ct),
                "log-measurement" => await MeasureAsync(p, errors, ct),
                "log-event" => await EventAsync(p, errors, ct),
                "log-solids" => await SolidsAsync(p, errors, ct),
                "log-reaction" => await ReactionAsync(p, errors, ct),
                _ => throw new ApiNotFoundException(),
            };
            // Those it was also for are named in it, and this child with them.
            return new(said is null || name.Length == 0 || p.Form == "log-solids" && p.Ids(Partials.AlsoFor.Field).Any() ? said : $"{name}: {said}", errors, next, left, putBack);
        }
        catch (ApiNotFoundException) when (p.Form == "log-end")
        {
            return new(null, new Dictionary<string, string> { [""] = p["start_client"].Length > 0 ? "No sleep was under way then. If there was one, add it with both times." : "This sleep was deleted while you had it open." });
        }
        catch (ApiValidationException e)
        {
            return new(null, e.Fields.Count > 0 ? e.Fields : new Dictionary<string, string> { [""] = e.Message });
        }
    }

    private async Task<string?> FeedAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var feed = new Feed { ClientId = p["client_id"] };
        forms.Fill(feed, p, errors);
        if (errors.Count > 0) return null;
        var made = await AskedAsync(p, errors, "vitamin-d", due => api.AddAsync(feed, ct, due, Pressed(p)), () => api.VitaminDCheckAsync(feed.Time?.ToDateTime(), ct));
        return made is null ? null : $"Feed recorded, {home.When(made.Time)}";
    }

    /// <summary>When Save was pressed on one a phone kept: by then it's no longer now.</summary>
    private static DateTime? Pressed(Posted p) => p["later"] == "true" ? Forms.Seen(p["pressed"])?.ToDateTime() : null;

    private async Task<string?> NappyAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var nappy = new Nappy { ClientId = p["client_id"] };
        forms.Fill(nappy, p, errors);
        return errors.Count > 0 ? null : $"Nappy recorded, {home.When((await api.AddAsync(nappy, ct, Pressed(p))).Time)}";
    }

    private async Task<string?> StartAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var start = new StartSleepRequest { ClientId = p["client_id"], StartTime = home.Instant(p, "date", "time", errors), SaidTime = Forms.Seen(p["ended"]) };
        // A phone's clock may be a little fast.
        if (start.SaidTime is { } said && said.ToDateTime() > DateTime.UtcNow) start.SaidTime = null;
        if (errors.Count > 0) return null;
        try
        {
            var made = await api.StartSleepAsync(start, ct);
            // Sent late, and there was one already: the same one if it's near enough, and otherwise not quietly dropped.
            if (start.SaidTime is not null && made.ClientId != start.ClientId && (made.StartTime.ToDateTime() - start.StartTime!.ToDateTime()).Duration() > TimeSpan.FromMinutes(30))
            {
                errors[""] = $"There was already a sleep under way, since {home.When(made.StartTime)}. If this was another, add it with both times.";
                return null;
            }

            return $"Asleep since {home.When(made.StartTime)}";
        }
        catch (ApiValidationException e) when (e.Fields.TryGetValue("start_time", out var wrong))
        {
            // "start_time" is the other form's box here.
            errors["time"] = wrong;
            return null;
        }
    }

    private async Task<string?> EndAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var pressed = Forms.Seen(p["ended"]);
        var sleep = await api.EndSleepAsync(p.Choice("sleep_id"), pressed, ct, p["start_client"]);
        var ended = sleep.EndTime;
        // Sent late, for a sleep someone else ended meanwhile: there may be another under way since, so this isn't quietly dropped.
        if (pressed is not null && (pressed.ToDateTime() - ended.ToDateTime()).Duration() > TimeSpan.FromMinutes(5))
        {
            errors[""] = $"That sleep had already ended at {home.When(ended)}.";
            return null;
        }

        // The same minute, and nothing anybody sees has changed.
        if (sleep.ReplacedEndTime is not { } before || home.When(before) == home.When(ended)) return $"Awake at {home.Time(ended)}";
        // That was most likely a guess from a late feed, but only times say so, and somebody may have meant it.
        putBack = $"/feeding/timeline/sleep/{sleep.Id}";
        return $"Awake at {home.When(ended)}. It said {home.When(before)} before.";
    }

    private async Task<string?> PastAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var sleep = new Sleep { ClientId = p["client_id"] };
        forms.Fill(sleep, p, errors);
        return errors.Count > 0 ? null : $"Sleep recorded, {Household.Span((await api.AddAsync(sleep, ct)).Minutes)}";
    }

    private async Task<string?> MeasureAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var measured = new Measurement { ClientId = p["client_id"] };
        forms.Fill(measured, p, errors);
        // The other of the two is recorded, and its id is taken.
        if (p["half"] is { Length: > 0 } half)
        {
            foreach (var name in new[] { "weight_kg", "length_cm", "temperature_c" }.Where(n => p[n].Trim().Length > 0)) errors[name] = name == half ? "That's recorded already. To change it, open it on the timeline." : "Save the head first, then this by itself.";
        }

        if (errors.Count > 0) return null;
        // A record holds a head by itself, or with both the others. With only one of them it's two records.
        if (measured.HasHeadCm && measured.HasWeightKg != measured.HasLengthCm && !measured.HasTemperatureC) return await BothAsync(p, measured, errors, ct);
        var made = await api.AddAsync(measured, ct);
        return $"{Words.Of(made)} recorded, {home.When(made.Time)}";
    }

    /// <summary>
    /// The one and then the head. Each has its own id by the form's, so that however often it's sent there are only these two. If the head
    /// can't be saved after the other was, that's said, and the form keeps only the head.
    /// </summary>
    private async Task<string?> BothAsync(Posted p, Measurement measured, Dictionary<string, string> errors, CancellationToken ct)
    {
        foreach (var (name, figure) in new[] { ("weight_kg", measured.HasWeightKg ? measured.WeightKg : (double?)null), ("length_cm", measured.HasLengthCm ? measured.LengthCm : null), ("head_cm", measured.HeadCm) })
        {
            var box = Partials.MeasureForm.Boxes.First(b => b.Name == name);
            if (figure < double.Parse(box.Least, CultureInfo.InvariantCulture) || figure > double.Parse(box.Most, CultureInfo.InvariantCulture)) errors[name] = $"Use {box.Least} to {box.Most} {box.Unit}.";
        }

        if (errors.Count > 0) return null;
        var head = new Measurement { ClientId = Guid.TryParse(p["client_id"], out var id) ? Beside(id).ToString() : "", Time = measured.Time, HeadCm = measured.HeadCm };
        measured.ClearHeadCm();
        var one = await api.AddAsync(measured, ct);
        try
        {
            await api.AddAsync(head, ct);
        }
        // One sent late is sent again by itself, until both are there.
        catch (Exception e) when (e is ApiValidationException || (p["later"] != "true" && !ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException))
        {
            errors[""] = $"{Words.Of(one)} is recorded. {(e is ApiValidationException wrong ? $"The head isn't: {string.Join(" ", wrong.Fields.Values.DefaultIfEmpty(wrong.Message))}" : "The head isn't yet: press Save again for that.")}";
            left = p.With("weight_kg", "").With("length_cm", "").With("clothing_grams", "0").With("scale", "0").With("length_method", "0").With("length_posture", "0").With("notes", "").With("client_id", head.ClientId).With("half", measured.HasWeightKg ? "weight_kg" : "length_cm");
            return null;
        }

        return $"{Words.Of(one)} and {Words.Of(head)} recorded, {home.When(one.Time)}";
    }

    private static Guid Beside(Guid id)
    {
        var bytes = id.ToByteArray();
        bytes[15] ^= 1;
        return new(bytes);
    }

    private async Task<string?> SolidsAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var sitting = new CreateServingsRequest
        {
            ClientId = p["client_id"], Time = home.Instant(p, "date", "time", errors), TimeZone = home.Zone.Id, MealOfDay = (MealOfDay)p.Choice("meal_of_day"), Notes = p["notes"].Trim(),
            FoodIds = { p.Ids("food_ids") }, MealIds = { p.Ids("meal_ids") }, NewFoods = { p.NewFoods() },
            AlsoFor = { p.Ids(Partials.AlsoFor.Field) }, AlsoIfReacted = { Partials.AlsoFor.Yes(p) },
        };
        // The milk line under the foods: a feed at the same time, saved with them or not at all. Milk by itself is a feed like any other.
        Feed? milk = null;
        if (Milks.All.Any(m => p.Ticked(m.Milk)))
        {
            milk = new Feed { ClientId = p["client_id"] };
            forms.Fill(milk, p.With("basic", "1").With("notes", sitting.FoodIds.Count + sitting.MealIds.Count + sitting.NewFoods.Count == 0 ? p["notes"] : ""), errors);
        }

        if (errors.Count > 0) return null;
        if (milk is not null && sitting.FoodIds.Count + sitting.MealIds.Count + sitting.NewFoods.Count == 0)
        {
            var fed = await api.AddAsync(milk, ct);
            return $"{Words.Of(fed)} recorded, {home.When(fed.Time)}";
        }

        sitting.Milk = milk;
        try
        {
            var made = await api.AddAsync(sitting, ct);
            if (p["then"] == "reaction") next = new([.. made.SelectMany(s => s.Foods).Select(f => f.FoodId).Distinct()], made[0].Date, home.Time(made[0].Time));
            return $"{Words.And([.. made.Select(s => s.Name)])} recorded{(await Partials.AlsoFor.NamesAsync(api, sitting.AlsoFor) is { Length: > 0 } names ? $" for {names}" : "")}, {home.When(made[0].Time)}";
        }
        catch (ApiValidationException e) when (e.Fields.TryGetValue("new_foods", out var wrong))
        {
            errors["new_food"] = wrong;
            return null;
        }
        // Said in an address later, where there's no form to tick a yes in.
        catch (ApiValidationException e) when (p["later"] == "true" && e.Fields.TryGetValue("also_for", out var why))
        {
            errors["also_for"] = $"{why} Nothing was recorded for anyone. Enter it again.";
            return null;
        }
    }

    private async Task<string?> ReactionAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var reaction = new Reaction { ClientId = p["client_id"] };
        forms.Fill(reaction, p, errors);
        if (errors.Count > 0) return null;
        var made = await api.AddAsync(reaction, home.Zone.Id, ct);
        return $"Reaction recorded, {home.When(made.Time)}{(made.FoodIds.Count == 0 ? ". No food chosen, so reminders carry on" : "")}";
    }

    private async Task<string?> EventAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var happened = new Event { ClientId = p["client_id"] };
        forms.Fill(happened, p, errors);
        return errors.Count > 0 ? null : $"Event recorded, {home.When((await api.AddAsync(happened, ct)).Time)}";
    }

    private async Task<string?> DoseAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var dose = new Dose { ClientId = p["client_id"] };
        forms.Fill(dose, p, errors);
        if (errors.Count > 0) return null;
        var made = await AskedAsync(p, errors, $"{dose.MedicineId}", due => api.AddAsync(dose, ct, due), () => api.DoseCheckAsync(dose.MedicineId, dose.Time?.ToDateTime(), ct));
        return made is null ? null : $"{made.MedicineName} recorded, {home.When(made.Time)}";
    }

    /// <summary>
    /// Records something given unless it's early or over the most, and then only on a yes to that: the same medicine, time and reason. So one
    /// given by somebody else meanwhile is asked about again. What's sent late has happened, and is told of afterwards (waits.js).
    /// </summary>
    private async Task<T?> AskedAsync<T>(Posted p, Dictionary<string, string> errors, string what, Func<bool, Task<T>> add, Func<Task<GetDoseCheckResponse>> check) where T : class
    {
        if (p["later"] == "true") return await add(false);
        try
        {
            return await add(true);
        }
        catch (ApiValidationException e) when (e.Fields.ContainsKey("only_if_due"))
        {
            var against = await check();
            // No longer so.
            if (against.Fine) return await add(true);
            var sure = $"{what} {p["date"]} {p["time"]} {against.NearTime?.Seconds} {against.Given}";
            if (p["sure"] == sure) return await add(false);
            (errors["sure"], errors["sure_of"]) = (home.Against(against), sure);
            return null;
        }
    }
}
