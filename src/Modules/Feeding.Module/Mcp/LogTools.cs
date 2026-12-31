using System.ComponentModel;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Feeding.Module.Mcp;

/// <summary>A food that may not be in the list yet.</summary>
public sealed record NewFoodToLog(string Name, bool Allergen = false);

/// <summary>Logging what happened, and putting right what was logged.</summary>
[McpServerToolType]
internal sealed class LogTools(FeedingClient api, Telling tell)
{
    private const string When = "When it happened, as \"2026-12-27 14:30\" there. Leave out for now.";
    private const string NewWhen = "As \"2026-12-27 14:30\" there. Leave out to keep it.";
    private const string Id = "From get_timeline or list_entries.";
    private const string Notes = "Leave out to keep them; empty takes them away.";
    private const string Attached = "How the baby attached: A good attachment, B none, C no suck, D uncoordinated, E good rhythm.";

    [NeedsFeature(Switches.Feeds)]
    [Rpc("CreateFeed", "GetDoseCheck", "ListBabies")]
    [McpServerTool(Name = "log_feed", Title = "Log a feed", Destructive = false, OpenWorld = false)]
    [AsksFirst(Says = nameof(SaysFeed))]
    [Description("Logs a feed: breast, expressed milk (ebm), formula, another milk (a food from list_milks), or more than one. Which of these a home offers, and whether it asks for minutes, is its choice: a refusal says so. Never guess an amount or minutes. An amount or minutes is enough to say which. Vitamin D is ticked on the feed it was given with, and asks first when it was too soon for the medicine of that name. One in the last five minutes also ends a sleep that's under way.")]
    public async Task<string> Feed(int? breastMinutes = null, int? ebmMl = null, int? formulaMl = null, [Description("For a breastfeed without minutes.")] bool breast = false, [Description("For expressed milk without an amount.")] bool ebm = false,
        [Description("For formula without an amount.")] bool formula = false, bool vitaminD = false, [Description(Attached)] string? attachment = null, string? notes = null, [Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null,
        [Description(OtherMilk)] int? otherMilkFoodId = null, int? otherMilkMl = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var feed = new Feed { ClientId = Telling.IdOr(clientId), Time = tell.At(time), Breast = breast, Ebm = ebm, Formula = formula, VitaminD = vitaminD };
        Fill(feed, breastMinutes, ebmMl, formulaMl, attachment, notes);
        Pour(feed, otherMilkFoodId, otherMilkMl);
        return tell.Of(await api.AddAsync(feed, ct, onlyIfDue: vitaminD && (await api.VitaminDCheckAsync(feed.Time?.ToDateTime(), ct)).Fine));
    }

    [Rpc("GetDoseCheck", "ListBabies")]
    private async Task<string?> SaysFeed(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        if (!Telling.HeldOr<bool>(call, "vitaminD") || await IsRecordedAsync(call, true, ct)) return null;
        var check = await api.VitaminDCheckAsync(tell.At(Telling.HeldOr<string>(call, "time"))?.ToDateTime(), ct);
        return check.Fine ? null : tell.Say($"Record a feed with vitamin D, given at {tell.Said(check.Time)}. {tell.Against(check)}");
    }

    [NeedsFeature(Switches.Feeds)]
    [Rpc("GetFeed", "UpdateFeed", "ListBabies")]
    [McpServerTool(Name = "change_feed", Title = "Change a feed", Destructive = true, Idempotent = true, OpenWorld = false)]
    [AsksFirst(Says = nameof(SaysChangeFeed))]
    [Description("Changes a feed. Vitamin D ticked now, or moved with it, asks first when that's too soon for the medicine of that name. Only what's given changes.")]
    public async Task<string> ChangeFeed([Description(Id)] int id, int? breastMinutes = null, int? ebmMl = null, int? formulaMl = null, bool? breast = null, bool? ebm = null, bool? formula = null, bool? vitaminD = null,
        [Description(Attached)] string? attachment = null, [Description(Notes)] string? notes = null, [Description(NewWhen)] string? time = null, [Description(Telling.Child)] string? child = null,
        [Description(OtherMilk)] int? otherMilkFoodId = null, int? otherMilkMl = null, [Description("False takes the other milk off it.")] bool? otherMilk = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Feed>("feed", id, f =>
        {
            f.Time = tell.At(time) ?? f.Time;
            (f.Breast, f.Ebm, f.Formula, f.VitaminD) = (breast ?? f.Breast, ebm ?? f.Ebm, formula ?? f.Formula, vitaminD ?? f.VitaminD);
            // What it no longer was takes its amount with it.
            if (breast == false)
            {
                f.Attachment = "";
                f.ClearBreastMinutes();
            }

            if (ebm == false) f.ClearEbmMl();
            if (formula == false) f.ClearFormulaMl();
            if (otherMilk == false)
            {
                f.ClearOtherMilkFoodId();
                f.ClearOtherMilkMl();
            }

            Fill(f, breastMinutes, ebmMl, formulaMl, attachment, notes);
            Pour(f, otherMilkFoodId, otherMilkMl);
        }, ct));
    }

    [Rpc("GetFeed", "GetDoseCheck", "ListBabies")]
    private async Task<string?> SaysChangeFeed(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        var feed = await api.GetAsync<Feed>("feed", Telling.Held<int>(call, "id"), ct);
        var time = tell.At(Telling.HeldOr<string>(call, "time")) ?? feed.Time;
        if (!(Telling.HeldOr<bool?>(call, "vitaminD") ?? feed.VitaminD) || (feed.VitaminD && time.Equals(feed.Time))) return null;
        return await SaysVitaminDAsync("feed", feed.Id, time, ct);
    }

    private async Task<string?> SaysVitaminDAsync(string what, int id, Google.Protobuf.WellKnownTypes.Timestamp time, CancellationToken ct)
    {
        var check = await api.VitaminDCheckAsync(time.ToDateTime(), ct, but: id);
        return check.Fine ? null : tell.Say($"Change a {what} to one with vitamin D, given at {tell.Said(time)}. {tell.Against(check)}");
    }

    private const string OtherMilk = "The food of a milk that isn't breast milk or formula, from list_milks. It counts as having that food.";

    private static void Pour(Feed f, int? food, int? ml)
    {
        if (food is { } milk) f.OtherMilkFoodId = milk;
        if (ml is { } poured) f.OtherMilkMl = poured;
    }

    private static void Fill(Feed f, int? breastMinutes, int? ebmMl, int? formulaMl, string? attachment, string? notes)
    {
        if (breastMinutes is { } minutes) (f.Breast, f.BreastMinutes) = (true, minutes);
        if (ebmMl is { } expressed) (f.Ebm, f.EbmMl) = (true, expressed);
        if (formulaMl is { } made) (f.Formula, f.FormulaMl) = (true, made);
        f.Attachment = attachment ?? f.Attachment;
        f.Notes = notes ?? f.Notes;
    }

    [NeedsFeature(Switches.Nappies)]
    [Rpc("CreateNappy", "ListBabies")]
    [McpServerTool(Name = "log_nappy", Title = "Log a nappy", Destructive = false, OpenWorld = false)]
    [Description("Logs a nappy that was wet, dirty or both. Give small, medium or large only if they said how much, and otherwise NotSaid: never guess a size. Stool and colour are for a dirty one. A home may log them as Basic (only wet or dirty, NotSaid, with no stool or colour) or not any more, which is refused. One in the last five minutes also ends a sleep that's under way.")]
    public async Task<string> Nappy(Size wet = Size.No, Size dirty = Size.No, Stool? stool = null, Colour? colour = null, string? notes = null, [Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.AddAsync(new Nappy
        {
            ClientId = Telling.IdOr(clientId), Time = tell.At(time), Wet = (NappySize)(int)wet, Dirty = (NappySize)(int)dirty, Bowels = (Bowels)(int)(stool ?? 0), Colour = (NappyColour)(int)(colour ?? 0), Notes = notes ?? "",
        }, ct));
    }

    [NeedsFeature(Switches.Nappies)]
    [Rpc("GetNappy", "UpdateNappy", "ListBabies")]
    [McpServerTool(Name = "change_nappy", Title = "Change a nappy", Destructive = true, Idempotent = true, OpenWorld = false)]
    [AsksFirst(Says = nameof(SaysChangeNappy))]
    [Description("Changes a nappy. One changed at a feed moves the feed too, and asks first when vitamin D given with it would then be too soon. Only what's given changes.")]
    public async Task<string> ChangeNappy([Description(Id)] int id, Size? wet = null, Size? dirty = null, Stool? stool = null, Colour? colour = null, [Description(Notes)] string? notes = null, [Description(NewWhen)] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Nappy>("nappy", id, n =>
        {
            n.Time = tell.At(time) ?? n.Time;
            if (wet is { } w) n.Wet = (NappySize)(int)w;
            if (dirty is { } d) n.Dirty = (NappySize)(int)d;
            if (dirty == Size.No) (n.Bowels, n.Colour) = (0, 0);
            if (stool is { } s) n.Bowels = (Bowels)(int)s;
            if (colour is { } c) n.Colour = (NappyColour)(int)c;
            n.Notes = notes ?? n.Notes;
        }, ct));
    }

    [Rpc("GetNappy", "GetDoseCheck", "ListBabies")]
    private async Task<string?> SaysChangeNappy(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        if (tell.At(Telling.HeldOr<string>(call, "time")) is not { } time) return null;
        var nappy = await api.GetAsync<Nappy>("nappy", Telling.Held<int>(call, "id"), ct);
        return !nappy.VitaminD || time.Equals(nappy.Time) ? null : await SaysVitaminDAsync("nappy", nappy.Id, time, ct);
    }

    [NeedsFeature(Switches.Sleep)]
    [Rpc("StartSleep", "ListBabies")]
    [McpServerTool(Name = "start_sleep", Title = "The baby is asleep", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Starts a sleep now, or up to six hours ago. If one is already under way, that one is the answer and nothing changes.")]
    public async Task<string> StartSleep([Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.StartSleepAsync(new() { StartTime = tell.At(time), ClientId = Telling.IdOr(clientId) }, ct));
    }

    [NeedsFeature(Switches.Sleep)]
    [Rpc("GetToday", "EndSleep", "ListBabies")]
    [McpServerTool(Name = "end_sleep", Title = "The baby is awake", Destructive = false, OpenWorld = false)]
    [Description("Ends the sleep that's under way, now or at a time since it began.")]
    public async Task<string> EndSleep([Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Sleep));
        return (await api.TodayAsync(tell.Zone, ct)).CurrentSleep is { } asleep ? tell.Of(await api.EndSleepAsync(asleep.Id, tell.At(time), ct)) : throw new McpException(tell.Say("No sleep is under way."));
    }

    [NeedsFeature(Switches.Sleep)]
    [Rpc("CreateSleep", "ListBabies")]
    [McpServerTool(Name = "log_sleep", Title = "Log a past sleep", Destructive = false, OpenWorld = false)]
    [Description("Logs a sleep that's over.")]
    public async Task<string> Sleep([Description("When it began, as \"2026-12-27 14:30\" there.")] string start, [Description("When it ended.")] string end, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.AddAsync(new Sleep { ClientId = Telling.IdOr(clientId), StartTime = tell.At(start), EndTime = tell.At(end) }, ct));
    }

    [NeedsFeature(Switches.Sleep)]
    [Rpc("GetSleep", "UpdateSleep", "ListBabies")]
    [McpServerTool(Name = "change_sleep", Title = "Change a sleep", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes when a sleep began or ended. Only what's given changes.")]
    public async Task<string> ChangeSleep([Description(Id)] int id, [Description(NewWhen)] string? start = null, [Description(NewWhen)] string? end = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Sleep>("sleep", id, s => (s.StartTime, s.EndTime) = (tell.At(start) ?? s.StartTime, tell.At(end) ?? s.EndTime), ct));
    }

    [NeedsFeature(Switches.Medicines)]
    [Rpc("CreateDose", "GetDoseCheck", "GetMedicine", "ListBabies")]
    [McpServerTool(Name = "log_dose", Title = "Log a dose", Destructive = false, OpenWorld = false)]
    [AsksFirst(Says = nameof(SaysDose))]
    [Description("Logs a dose of a medicine that has been given. One that was too soon, or more than the most, asks first with why. The answer has the medicine's status now, with when the next may be given.")]
    public async Task<string> Dose([Description("From list_medicines.")] int medicineId, string? notes = null, [Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var at = tell.At(time);
        // Not due, so they've been asked. Due, and it's refused if someone gives one in the meantime.
        var due = (await api.DoseCheckAsync(medicineId, at?.ToDateTime(), ct)).Fine;
        var dose = await api.AddAsync(new Dose { ClientId = Telling.IdOr(clientId), MedicineId = medicineId, Notes = notes ?? "", Time = at }, ct, onlyIfDue: due);
        return tell.Of(("dose", dose), ("medicine", await api.GetAsync<Medicine>("medicine", medicineId, ct)));
    }

    [Rpc("GetDoseCheck", "ListBabies")]
    private async Task<string?> SaysDose(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        if (await IsRecordedAsync(call, false, ct)) return null;
        var check = await api.DoseCheckAsync(Telling.Held<int>(call, "medicineId"), tell.At(Telling.HeldOr<string>(call, "time"))?.ToDateTime(), ct);
        return check.Fine ? null : tell.Say($"Record that {AsksFirstAttribute.Named(check.Medicine.Name)} was given at {tell.Said(check.Time)}. {tell.Against(check)}");
    }

    /// <summary>Sent again because no answer came: it's recorded already, and isn't in its own way.</summary>
    private async Task<bool> IsRecordedAsync(IReadOnlyDictionary<string, JsonElement> call, bool onFeed, CancellationToken ct)
    {
        if (!Guid.TryParse(Telling.HeldOr<string>(call, "clientId"), out var sent)) return false;
        try
        {
            return (await api.DoseCheckAsync(sent, ct)).OnFeed == onFeed;
        }
        catch (ApiNotFoundException)
        {
            return false;
        }
    }

    [NeedsFeature(Switches.Medicines)]
    [Rpc("GetDose", "UpdateDose", "ListBabies")]
    [McpServerTool(Name = "change_dose", Title = "Change a dose", Destructive = true, Idempotent = true, OpenWorld = false)]
    [AsksFirst(Says = nameof(SaysChangeDose))]
    [Description("Changes a dose that was logged. Another time or medicine changes when the next may be given, so that asks first. Only what's given changes.")]
    public async Task<string> ChangeDose([Description(Id)] int id, [Description("From list_medicines.")] int? medicineId = null, [Description(Notes)] string? notes = null, [Description(NewWhen)] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Dose>("dose", id, d => (d.MedicineId, d.Notes, d.Time) = (medicineId ?? d.MedicineId, notes ?? d.Notes, tell.At(time) ?? d.Time), ct));
    }

    [Rpc("GetDose", "GetDoseCheck", "ListBabies")]
    private async Task<string?> SaysChangeDose(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        var dose = await api.GetAsync<Dose>("dose", Telling.Held<int>(call, "id"), ct);
        var time = tell.At(Telling.HeldOr<string>(call, "time")) ?? dose.Time;
        var medicine = Telling.HeldOr<int?>(call, "medicineId") ?? dose.MedicineId;
        if (time.Equals(dose.Time) && medicine == dose.MedicineId) return null;
        var check = await api.DoseCheckAsync(medicine, time.ToDateTime(), ct, but: dose.Id);
        // It's known already that they were given this one.
        if (medicine == dose.MedicineId) check.Unsaid = false;
        return tell.Say($"Change the dose of {AsksFirstAttribute.Named(dose.MedicineName)} given {tell.Said(dose.Time)} to {AsksFirstAttribute.Named(check.Medicine?.Name ?? dose.MedicineName)}, given {tell.Said(time)}. {tell.Against(check)}".TrimEnd());
    }

    [NeedsFeature(Switches.Measurements)]
    [Rpc("CreateMeasurement", "ListBabies")]
    [McpServerTool(Name = "log_measurement", Title = "Log a measurement", Destructive = false, OpenWorld = false)]
    [Description("Logs a weight without clothes, a length, a head measurement, or those together; or a temperature on its own. A temperature of 38 or more in a baby under 3 months needs a doctor straight away: say so.")]
    public async Task<string> Measurement(double? weightKg = null, double? lengthCm = null, double? headCm = null, double? temperatureC = null, [Description(ScaleSaid)] Scales? scale = null, [Description(MethodSaid)] MeasuredWith? lengthMethod = null, [Description(PostureSaid)] Posture? lengthPosture = null, [Description(RoomSaid)] double? roomTemperatureC = null, string? notes = null, [Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var measured = new Measurement { ClientId = Telling.IdOr(clientId), Time = tell.At(time), Notes = notes ?? "" };
        Fill(measured, weightKg, lengthCm, headCm, temperatureC, scale, lengthMethod, lengthPosture, roomTemperatureC);
        return tell.Of(await api.AddAsync(measured, ct));
    }

    [NeedsFeature(Switches.Measurements)]
    [Rpc("GetMeasurement", "UpdateMeasurement", "ListBabies")]
    [McpServerTool(Name = "change_measurement", Title = "Change a measurement", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a measurement. The same things have to be measured: log another for anything else. Only what's given changes.")]
    public async Task<string> ChangeMeasurement([Description(Id)] int id, double? weightKg = null, double? lengthCm = null, double? headCm = null, double? temperatureC = null, [Description(ScaleSaid)] Scales? scale = null, [Description(MethodSaid)] MeasuredWith? lengthMethod = null, [Description(PostureSaid)] Posture? lengthPosture = null, [Description(RoomSaid)] double? roomTemperatureC = null, [Description(Notes)] string? notes = null, [Description(NewWhen)] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Measurement>("measurement", id, m =>
        {
            Fill(m, weightKg, lengthCm, headCm, temperatureC, scale, lengthMethod, lengthPosture, roomTemperatureC);
            (m.Notes, m.Time) = (notes ?? m.Notes, tell.At(time) ?? m.Time);
        }, ct));
    }

    private const string ScaleSaid = "Which scales, with a weight. Only if they said.", MethodSaid = "What the length was measured with. Only if they said.", PostureSaid = "Whether the baby was lying or standing for the length. Only if they said.",
        RoomSaid = "How warm the room was, 0 to 50, with a temperature. Only if they said: never the nursery's own figure unasked.";

    private static void Fill(Measurement m, double? weightKg, double? lengthCm, double? headCm, double? temperatureC, Scales? scale, MeasuredWith? method, Posture? posture, double? roomC)
    {
        if (scale is { } scales) m.Scale = (ScaleKind)(int)scales;
        if (method is { } with) m.LengthMethod = (LengthMethod)(int)with;
        if (posture is { } was) m.LengthPosture = (LengthPosture)(int)was;
        if (roomC is { } room) m.RoomTemperatureC = room;
        if (weightKg is { } weight) m.WeightKg = weight;
        if (lengthCm is { } length) m.LengthCm = length;
        if (headCm is { } head) m.HeadCm = head;
        if (temperatureC is { } temperature) m.TemperatureC = temperature;
    }

    [NeedsFeature(Switches.Events)]
    [Rpc("CreateEvent", "ListBabies")]
    [McpServerTool(Name = "log_event", Title = "Log an event", Destructive = false, OpenWorld = false)]
    [Description("Logs a milestone, something about the baby's health, a medical visit, or anything else worth keeping. A reaction to food has its own tool.")]
    public async Task<string> Event([Description("At most 160 characters.")] string title, Category category, string? notes = null, [Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.AddAsync(new Event { ClientId = Telling.IdOr(clientId), Title = title, Category = (EventCategory)(int)category, Notes = notes ?? "", Time = tell.At(time) }, ct));
    }

    [NeedsFeature(Switches.Events)]
    [Rpc("GetEvent", "UpdateEvent", "ListBabies")]
    [McpServerTool(Name = "change_event", Title = "Change an event", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes an event. Only what's given changes.")]
    public async Task<string> ChangeEvent([Description(Id)] int id, string? title = null, Category? category = null, [Description(Notes)] string? notes = null, [Description(NewWhen)] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Event>("event", id, e =>
        {
            (e.Title, e.Notes, e.Time) = (title ?? e.Title, notes ?? e.Notes, tell.At(time) ?? e.Time);
            if (category is { } c) e.Category = (EventCategory)(int)c;
        }, ct));
    }

    [NeedsFeature(Switches.Solids)]
    [Rpc("CreateServings", "ListBabies")]
    [AsksFirst(Says = nameof(SaysSolids))]
    [McpServerTool(Name = "log_solids", Title = "Log solids", Destructive = false, OpenWorld = false)]
    [Description("Logs everything eaten at one sitting: foods from list_foods, meals from list_baby_meals, and new foods by name. All of it is recorded, or none. Something another child in alsoFor has reacted to asks first.")]
    public async Task<string> Solids(int[]? foodIds = null, int[]? mealIds = null, [Description("Only what isn't in list_foods. Say if it's a common allergen.")] NewFoodToLog[]? newFoods = null,
        [Description("Leave out to go by the time of day.")] DayMeal? meal = null, string? notes = null, [Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null,
        [Description(Telling.Child)] string? child = null, [Description(Telling.AlsoFor)] string[]? alsoFor = null, CancellationToken ct = default)
    {
        var others = await tell.ChildrenAsync(alsoFor);
        using var whose = tell.Only(await tell.ChildAsync(child));
        tell.Shared((newFoods ?? []).Select(f => f.Name));
        return await tell.OfAsync(await api.AddForAllAsync(new CreateServingsRequest
        {
            ClientId = Telling.IdOr(clientId), TimeZone = tell.Zone, Time = tell.At(time), MealOfDay = (MealOfDay)(int)(meal ?? 0), Notes = notes ?? "",
            FoodIds = { foodIds ?? [] }, MealIds = { mealIds ?? [] }, NewFoods = { (newFoods ?? []).Select(f => new NewFood { Name = f.Name, Allergen = f.Allergen }) },
            AlsoFor = { others.Select(b => b.Id) }, AlsoIfReacted = { tell.AlsoYes },
        }, ct));
    }

    /// <summary>Only about the others: what the child it's for has eaten is never a question.</summary>
    [Rpc("ListBabies", "ListFoods", "ListMeals")]
    private async Task<string?> SaysSolids(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var others = await tell.ChildrenAsync(Telling.HeldOr<string[]>(call, "alsoFor"));
        // Whose it is comes first, and the API says so.
        if (others.Count == 0 || await tell.ChildAsync(Telling.HeldOr<string>(call, "child")) is not { } first) return null;
        var (foodIds, mealIds, added) = (Telling.HeldOr<int[]>(call, "foodIds") ?? [], Telling.HeldOr<int[]>(call, "mealIds") ?? [], (Telling.HeldOr<NewFoodToLog[]>(call, "newFoods") ?? []).Select(f => f.Name.Trim()).ToList());
        var names = new HashSet<string>();
        if (await tell.AskEachAsync(first, others, false, async () =>
        {
            var foods = await api.FoodsAsync(tell.Zone, ct, deleted: true);
            var meals = mealIds.Length == 0 ? [] : (await api.MealsAsync(ct)).Where(m => mealIds.Contains(m.Id)).ToList();
            names.UnionWith([.. foods.Where(f => foodIds.Contains(f.Id)).Select(f => f.Name), .. meals.Select(m => m.Name), .. added]);
            var inMeals = meals.SelectMany(m => m.Foods).Select(f => f.FoodId).ToHashSet();
            return [.. foods.Where(f => foodIds.Contains(f.Id) || inMeals.Contains(f.Id) || (!f.Deleted && added.Contains(f.Name, StringComparer.OrdinalIgnoreCase))), .. added.SelectMany(name => FoodTools.InName(name, [], 0, foods))];
        }) is not { } question) return null;
        return $"Log {Telling.Named(names)}{await tell.ForAsync([first, .. others])}. {question} {tell.Shared(added)}".TrimEnd();
    }

    [NeedsFeature(Switches.Solids)]
    [Rpc("GetServing", "UpdateServing", "ListBabies")]
    [McpServerTool(Name = "change_solids", Title = "Change solids", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes when solids were given, which meal of the day it was, or the notes. change_sitting changes what was eaten, or everything eaten then at once. Only what's given changes.")]
    public async Task<string> ChangeSolids([Description("As list_entries gives it, such as food-12 or meal-7.")] string id, DayMeal? meal = null, [Description(Notes)] string? notes = null, [Description(NewWhen)] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var (kind, number) = id.Split('-') switch
        {
            ["food", var food] when int.TryParse(food, out var n) => ("solids", n),
            ["meal", var one] when int.TryParse(one, out var n) => ("meal", n),
            _ => throw new McpException("Give the id as list_entries does, such as food-12."),
        };
        return tell.Of(await tell.ChangeAsync<Serving>(kind, number, s =>
        {
            (s.Notes, s.Time) = (notes ?? s.Notes, tell.At(time) ?? s.Time);
            if (meal is { } m) s.MealOfDay = (MealOfDay)(int)m;
        }, ct));
    }

    [NeedsFeature(Switches.Solids)]
    [Rpc("CreateReaction", "ListBabies")]
    [McpServerTool(Name = "log_reaction", Title = "Record a reaction", Destructive = false, OpenWorld = false)]
    [Description("Records a reaction, and the foods it may have been to. Those are then never said to be due. If the baby has any of the guide's signs of an emergency, tell them to phone the emergency number in the guide first.")]
    public async Task<string> Reaction([Description("What was seen.")] string description, Severity severity, [Description("From list_foods. Leave out if it isn't known.")] int[]? foodIds = null, string? notes = null, [Description(When), NowIfLeftOut] string? time = null, [Description(Telling.Once)] string? clientId = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.AddAsync(new Reaction { ClientId = Telling.IdOr(clientId), Description = description, Severity = (ReactionSeverity)(int)severity, Notes = notes ?? "", Time = tell.At(time), FoodIds = { foodIds ?? [] } }, tell.Zone, ct));
    }

    [NeedsFeature(Switches.Solids)]
    [Rpc("GetReaction", "UpdateReaction", "ListBabies")]
    [McpServerTool(Name = "change_reaction", Title = "Change a reaction", Destructive = true, Idempotent = true, OpenWorld = false)]
    [AsksFirst(Says = nameof(SaysChangeReaction))]
    [Description("Changes a reaction. A given list of foods replaces the whole list; taking one off asks first, as it may then be said to be due again. Only what's given changes.")]
    public async Task<string> ChangeReaction([Description(Id)] int id, string? description = null, Severity? severity = null, int[]? foodIds = null, [Description(Notes)] string? notes = null, [Description(NewWhen)] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await tell.ChangeAsync<Reaction>("reaction", id, r =>
        {
            (r.Description, r.Notes, r.Time) = (description ?? r.Description, notes ?? r.Notes, tell.At(time) ?? r.Time);
            if (severity is { } s) r.Severity = (ReactionSeverity)(int)s;
            if (foodIds is null) return;
            r.FoodIds.Clear();
            r.FoodIds.Add(foodIds);
        }, ct));
    }

    [Rpc("GetReaction", "ListBabies")]
    private async Task<string?> SaysChangeReaction(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        var reaction = await api.GetAsync<Reaction>("reaction", Telling.Held<int>(call, "id"), ct);
        if (Telling.HeldOr<int[]>(call, "foodIds") is not { } foods) return null;
        var off = reaction.Foods.Where(f => !foods.Contains(f.Id)).Select(f => AsksFirstAttribute.Named(f.Name)).ToList();
        return off.Count == 0 ? null : tell.Say($"Say the reaction {AsksFirstAttribute.Named(reaction.Description)} wasn't to {Words.And(off)}, so it may be said to be due again.");
    }

    [ByKind]
    [Rpc("DeleteFeed", "DeleteNappy", "DeleteSleep", "DeleteDose", "DeleteMeasurement", "DeleteEvent", "DeleteServing", "DeleteReaction", "ListBabies")]
    [McpServerTool(Name = "delete_entry", Title = "Delete something logged", Destructive = true, Idempotent = true, OpenWorld = false)]
    [AsksFirst(Says = nameof(SaysDelete))]
    [Description("Deletes one thing that was logged. restore_entry brings it back. A dose or a reaction asks first. A feed takes the nappy recorded with it (withNappy) and a nappy its feed.")]
    public async Task<string> Delete(Entry kind, [Description("From get_timeline, with its kind.")] int id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        await api.DeleteAsync(Name(kind), id, ct);
        return tell.Say("Deleted. restore_entry brings it back.");
    }

    [Rpc("GetDose", "GetReaction", "ListBabies")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.ChildAsync(Telling.HeldOr<string>(call, "child")));
        var id = Telling.Held<int>(call, "id");
        switch (Telling.Held<Entry>(call, "kind"))
        {
            case Entry.Dose:
                var dose = await api.GetAsync<Dose>("dose", id, ct);
                return tell.Say($"Delete the dose of {AsksFirstAttribute.Named(dose.MedicineName)} given {tell.Said(dose.Time)}. The next may then be said to be due sooner.");
            case Entry.Reaction:
                var reaction = await api.GetAsync<Reaction>("reaction", id, ct);
                return tell.Say($"Delete the reaction {AsksFirstAttribute.Named(reaction.Description)} seen {tell.Said(reaction.Time)}. Its foods may then be said to be due again.");
            default: return null;
        }
    }

    [ByKind]
    [Rpc("RestoreFeed", "RestoreNappy", "RestoreSleep", "RestoreDose", "RestoreMeasurement", "RestoreEvent", "RestoreServing", "RestoreReaction", "ListBabies")]
    [McpServerTool(Name = "restore_entry", Title = "Restore something deleted", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back one thing that was deleted. get_timeline with deleted has them.")]
    public async Task<string> Restore(Entry kind, [Description("From get_timeline, with its kind.")] int id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        await api.RestoreAsync(Name(kind), id, ct);
        return tell.Say("Restored.");
    }

    private static string Name(Entry kind) => Enum.IsDefined(kind) ? kind.ToString().ToLowerInvariant() : throw new McpException("Check kind.");
}
