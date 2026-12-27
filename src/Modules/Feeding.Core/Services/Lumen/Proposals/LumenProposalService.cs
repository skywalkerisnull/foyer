using System.Text.Json;
using Feeding.Models.Events;
using Feeding.Models.Solids;
using Microsoft.Extensions.Logging;

namespace Feeding.Services.Lumen.Proposals;

/// <summary>
/// Builds and commits Lumen "propose-confirm" write proposals (ADR-0008). The
/// <c>Stage*</c> methods resolve a staging-tool's args into a previewable proposal
/// and perform NO writes. The <c>Commit*</c> methods run the actual writes through
/// the existing domain services — only ever called from the app on explicit
/// caregiver confirmation, never by the model.
/// </summary>
public sealed class LumenProposalService
{
    public static readonly JsonSerializerOptions Json =
        new() { PropertyNameCaseInsensitive = true };

    private readonly EventService _events;
    private readonly SolidsService _solids;
    private readonly MealService _meals;
    private readonly FoodPlanService _plans;
    private readonly ITimezoneSessionService _tz;
    private readonly ILogger<LumenProposalService> _logger;

    public LumenProposalService(
        EventService events, SolidsService solids, MealService meals, FoodPlanService plans,
        ITimezoneSessionService tz, ILogger<LumenProposalService> logger)
    {
        _events = events;
        _solids = solids;
        _meals = meals;
        _plans = plans;
        _tz = tz;
        _logger = logger;
    }

    // ── Event ────────────────────────────────────────────────────────────────

    /// <summary>Resolve a propose_event call into an envelope JSON (no writes).</summary>
    public async Task<string> StageEventAsync(JsonElement args)
    {
        // Bulk: an `events` array → a row-by-row confirm card with dup flags.
        if (args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("events", out var arr)
            && arr.ValueKind == JsonValueKind.Array
            && arr.GetArrayLength() > 0)
        {
            return await StageBulkEventsAsync(arr);
        }

        var category = ParseCategory(Str(args, "category"));
        var title = Clamp(Str(args, "title"), 160) ?? "";
        var notes = Clamp(Str(args, "notes"), 2000);

        if (!TryWhen(args, out var occurredUtc)) return CantRead(args);

        // Same-day hint so an accidental re-log is visible.
        var localDay = _tz.ConvertUtcToUserLocal(occurredUtc).Date;
        var dayStart = _tz.ConvertUserLocalToUtc(localDay);
        var dayEnd = _tz.ConvertUserLocalToUtc(localDay.AddDays(1));
        var sameDay = (await _events.GetEventsInRangeAsync(dayStart, dayEnd))
            .Select(e => $"{e.Category}: {e.Title}").ToList();

        var proposal = new EventProposal(category.ToString(), title, notes, occurredUtc, sameDay);
        return Envelope(LumenProposalMarker.Event, proposal);
    }

    /// <summary>Local unless it says how far from UTC it is, day first when it's not year first, and now only when nothing was said.</summary>
    private bool TryWhen(JsonElement of, out DateTime utc)
    {
        utc = DateTime.UtcNow;
        if (Str(of, "occurredAt") is not { } said || string.IsNullOrWhiteSpace(said)) return true;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        said = said.Trim();
        if (DateTime.TryParseExact(said, LocalForms, culture, System.Globalization.DateTimeStyles.None, out var local))
            utc = _tz.ConvertUserLocalToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified));
        else if (DateTimeOffset.TryParseExact(said, OffsetForms, culture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at))
            utc = at.UtcDateTime;
        else return false;
        return true;
    }

    private static readonly string[] LocalForms = [.. from day in new[] { "yyyy-MM-dd", "d/M/yyyy" } from time in new[] { "", "'T'H:mm", "'T'H:mm:ss", "'T'H:mm:ss.FFFFFFF", " H:mm", " H:mm:ss" } select day + time];
    private static readonly string[] OffsetForms = [.. from form in LocalForms.Where(f => f.Contains("H:mm")) from zone in new[] { "zzz", "'Z'" } select form + zone];

    /// <summary>Back to the model, which can ask or work it out. A guess would be saved as what happened.</summary>
    private static string CantRead(JsonElement of) =>
        JsonSerializer.Serialize(new { error = $"Nothing was drafted: the time '{Str(of, "occurredAt")}' can't be read. Send occurredAt as local time, YYYY-MM-DDTHH:MM, or ask the caregiver when it was." }, Json);

    public async Task<ProposalCommitResult> CommitEventAsync(EventProposal p)
    {
        if (string.IsNullOrWhiteSpace(p.Title))
            return new ProposalCommitResult(false, "An event needs a title.");
        await _events.CreateEventAsync(new BabyEvent
        {
            OccurredAt = p.OccurredAtUtc,
            Category = ParseCategory(p.Category),
            Title = Clamp(p.Title, 160)!,
            Notes = Clamp(p.Notes, 2000),
        });
        return new ProposalCommitResult(true, $"Logged “{p.Title}”.");
    }

    // ── Bulk events ────────────────────────────────────────────────────────────

    /// <summary>Resolve a propose_event call carrying an <c>events</c> array into a
    /// bulk envelope, flagging rows that look like duplicates of an existing event
    /// (or of an earlier row in the same batch).</summary>
    private async Task<string> StageBulkEventsAsync(JsonElement arr)
    {
        var rows = new List<(string Category, string Title, string? Notes, DateTime OccurredUtc)>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var title = Clamp(Str(item, "title"), 160);
            if (string.IsNullOrWhiteSpace(title)) continue;
            var category = ParseCategory(Str(item, "category")).ToString();
            var notes = Clamp(Str(item, "notes"), 2000);
            if (!TryWhen(item, out var occurredUtc)) return CantRead(item);
            rows.Add((category, title!, notes, occurredUtc));
        }

        // Load existing events spanning the batch (+/- 7d) once, for dup checks.
        var existing = new List<BabyEvent>();
        if (rows.Count > 0)
        {
            var from = rows.Min(r => r.OccurredUtc).AddDays(-7);
            var to = rows.Max(r => r.OccurredUtc).AddDays(7);
            existing = await _events.GetEventsInRangeAsync(from, to);
        }

        var proposed = new List<ProposedEvent>();
        foreach (var r in rows)
        {
            // Flag against existing events first, then earlier rows in this batch.
            var dup = FindSimilar(r.Title, r.OccurredUtc,
                          existing.Select(e => (e.Title, e.Category.ToString(), e.OccurredAt)))
                   ?? FindSimilar(r.Title, r.OccurredUtc,
                          proposed.Select(p => (p.Title, p.Category, p.OccurredAtUtc)));
            proposed.Add(new ProposedEvent(
                r.Category, r.Title, r.Notes, r.OccurredUtc,
                Include: dup is null,   // a flagged duplicate starts unchecked
                DuplicateOf: dup));
        }

        return Envelope(LumenProposalMarker.Events, new BulkEventProposal(proposed));
    }

    public async Task<ProposalCommitResult> CommitEventsAsync(BulkEventProposal p)
    {
        var toAdd = p.Events
            .Where(e => e.Include && !string.IsNullOrWhiteSpace(e.Title))
            .Select(e => new BabyEvent
            {
                OccurredAt = e.OccurredAtUtc,
                Category = ParseCategory(e.Category),
                Title = Clamp(e.Title, 160)!,
                Notes = Clamp(e.Notes, 2000),
            })
            .ToList();
        if (toAdd.Count == 0)
            return new ProposalCommitResult(false, "Nothing selected to log.");
        var n = await _events.CreateEventsAsync(toAdd);
        return new ProposalCommitResult(true, n == 1 ? "Logged 1 event." : $"Logged {n} events.");
    }

    /// <summary>A short description of a similar candidate (same / contained title
    /// within ±7 days), or null. Drives the "possible duplicate" flag.</summary>
    private string? FindSimilar(string title, DateTime occurredUtc,
        IEnumerable<(string Title, string Category, DateTime OccurredUtc)> candidates)
    {
        var nt = NormTitle(title);
        if (nt.Length == 0) return null;
        foreach (var c in candidates)
        {
            if (Math.Abs((c.OccurredUtc - occurredUtc).TotalDays) > 7) continue;
            var ct = NormTitle(c.Title);
            if (ct.Length == 0) continue;
            var similar = ct == nt
                || (nt.Length >= 4 && ct.Contains(nt))
                || (ct.Length >= 4 && nt.Contains(ct));
            if (similar)
                return $"{c.Category}: {c.Title} ({_tz.ConvertUtcToUserLocal(c.OccurredUtc):d MMM})";
        }
        return null;
    }

    private static string NormTitle(string? s) =>
        System.Text.RegularExpressions.Regex.Replace((s ?? string.Empty).ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();

    // ── Catalog (P1: a meal of reuse-or-new ingredients) ──────────────────────

    public async Task<string> StageCatalogAsync(JsonElement args)
    {
        var mealName = Clamp(Str(args, "mealName"), 200);
        var mealNotes = Clamp(Str(args, "mealNotes"), 500);

        var existingFoods = await _solids.GetFoodsAsync();
        var existingClasses = await _solids.GetClassificationsAsync();
        var reacted = await _solids.GetReactedAsync();

        var ingredients = new List<ProposedIngredient>();
        if (args.TryGetProperty("ingredients", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                var name = Clamp(Str(el, "name"), 100);
                if (string.IsNullOrWhiteSpace(name)) continue;

                var match = existingFoods.FirstOrDefault(f => Norm(f.Name) == Norm(name));
                var tags = new List<ProposedTag>();
                if (el.TryGetProperty("classifications", out var cls) && cls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in cls.EnumerateArray())
                    {
                        var cname = c.GetString();
                        if (string.IsNullOrWhiteSpace(cname)) continue;
                        var cmatch = existingClasses.FirstOrDefault(x => Norm(x.Name) == Norm(cname));
                        if (cmatch is not null) tags.Add(new ProposedTag(cmatch.Name, cmatch.Id));
                        // unmatched classifications are dropped (model may not invent groups)
                    }
                }
                var bad = match is not null && reacted.Ids.Contains(match.Id) || FoodRules.NamedIn(match?.Name ?? name!, reacted.Foods) is not null;
                ingredients.Add(new ProposedIngredient(
                    match?.Name ?? name!, IsNew: match is null, match?.Id, tags, Include: !bad, Reacted: bad));
            }
        }

        return Envelope(LumenProposalMarker.Catalog, new CatalogProposal(mealName, mealNotes, ingredients));
    }

    public async Task<ProposalCommitResult> CommitCatalogAsync(CatalogProposal p)
    {
        var items = p.Ingredients.Where(i => i.Include).ToList();
        if (items.Count == 0)
            return new ProposalCommitResult(false, "Nothing selected to add.");

        var componentIds = new List<int>();
        var created = 0;
        foreach (var ing in items)
        {
            if (ing.ExistingId is { } id)
            {
                componentIds.Add(id);
            }
            else
            {
                var classIds = ing.Classifications.Where(t => t.Include).Select(t => t.ExistingId).Distinct().ToList();
                var food = await _solids.AddFoodAsync(ing.Name.Trim(), null, classIds, FoodTier.Ingredient);
                componentIds.Add(food.Id);
                created++;
            }
        }

        if (!string.IsNullOrWhiteSpace(p.MealName))
        {
            await _meals.CreateMealAsync(
                p.MealName!.Trim(), p.MealNotes,
                componentIds.Select(id => (id, (string?)null)).ToList());
            return new ProposalCommitResult(true,
                $"Added meal “{p.MealName}” ({items.Count} item{(items.Count == 1 ? "" : "s")}, {created} new).");
        }

        return new ProposalCommitResult(true,
            $"Added {created} new ingredient{(created == 1 ? "" : "s")} to your catalog.");
    }

    // ── Meal plan (14-day) ────────────────────────────────────────────────────

    public async Task<string> StagePlanAsync(JsonElement args)
    {
        var replace = args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("replaceExisting", out var r) && r.ValueKind == JsonValueKind.True;
        var foods = await _solids.GetFoodsAsync();
        var meals = await _meals.GetMealsAsync();
        var existingClasses = await _solids.GetClassificationsAsync();

        var reacted = await _solids.GetReactedAsync();
        var leftOut = new List<string>();
        var entries = new List<PlanProposalEntry>();
        if (args.TryGetProperty("entries", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                var dateStr = Str(el, "date");
                var item = Clamp(Str(el, "item"), 100);
                if (string.IsNullOrWhiteSpace(dateStr) || string.IsNullOrWhiteSpace(item)) continue;
                if (!DateOnly.TryParse(dateStr, out var date)) continue;
                if (!Enum.TryParse<MealType>(Str(el, "meal"), true, out var meal)) continue;

                var d = date.ToString("yyyy-MM-dd");
                var mealMatch = meals.FirstOrDefault(m => Norm(m.Name) == Norm(item));
                if (mealMatch is not null && (mealMatch.Components.Any(c => reacted.Ids.Contains(c.FoodId)) || FoodRules.NamedIn(mealMatch.Name, reacted.Foods) is not null))
                {
                    leftOut.Add(mealMatch.Name);
                    continue;
                }
                if (mealMatch is not null)
                {
                    entries.Add(new PlanProposalEntry(d, meal.ToString(), mealMatch.Name, "meal", null, mealMatch.Id));
                    continue;
                }
                var foodMatch = foods.FirstOrDefault(f => Norm(f.Name) == Norm(item));
                // By name as well: "Scrambled eggs" is egg whether or not anyone has said so, and one deleted since its reaction would look new.
                if (foodMatch is not null && reacted.Ids.Contains(foodMatch.Id) || FoodRules.NamedIn(foodMatch?.Name ?? item!, reacted.Foods) is not null)
                {
                    leftOut.Add(foodMatch?.Name ?? item!);
                    continue;
                }
                if (foodMatch is not null)
                {
                    // Distinguish a single ingredient (allergen unit) from a derived food.
                    var type = foodMatch.Tier == FoodTier.Ingredient ? "ingredient" : "food";
                    entries.Add(new PlanProposalEntry(d, meal.ToString(), foodMatch.Name, type, foodMatch.Id, null));
                    continue;
                }
                // NEW — not in the catalog. Capture how to create it (tier + allergen
                // groups matched to EXISTING classifications) so confirm can add + plan it.
                var tier = string.Equals(Str(el, "tier"), "Ingredient", StringComparison.OrdinalIgnoreCase) ? "Ingredient" : "Food";
                var tags = new List<ProposedTag>();
                if (el.TryGetProperty("classifications", out var cls) && cls.ValueKind == JsonValueKind.Array)
                    foreach (var c in cls.EnumerateArray())
                    {
                        var match = existingClasses.FirstOrDefault(x => Norm(x.Name) == Norm(c.GetString() ?? ""));
                        if (match is not null) tags.Add(new ProposedTag(match.Name, match.Id));
                    }
                entries.Add(new PlanProposalEntry(d, meal.ToString(), item!, "new", null, null, true, tier, tags));
            }
        }

        var clears = new List<PlanSlotRef>();
        if (args.TryGetProperty("clearSlots", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var el in cs.EnumerateArray())
            {
                if (!DateOnly.TryParse(Str(el, "date"), out var d)) continue;
                if (!Enum.TryParse<MealType>(Str(el, "meal"), true, out var m)) continue;
                clears.Add(new PlanSlotRef(d.ToString("yyyy-MM-dd"), m.ToString()));
            }

        leftOut = [.. leftOut.Distinct()];
        // Nothing to confirm, so no draft: the model hears why.
        if (entries.Count == 0 && clears.Count == 0 && leftOut.Count > 0)
            return JsonSerializer.Serialize(new { planned = 0, leftOut, why = "A reaction to these, or to something in them, is on record. Don't suggest them: the child's doctor decides whether they're given again." }, Json);
        return Envelope(LumenProposalMarker.Plan, new PlanProposal(replace, entries, clears, leftOut));
    }

    public async Task<ProposalCommitResult> CommitPlanAsync(PlanProposal p)
    {
        var parsed = new List<(DateOnly Date, MealType Meal, PlanProposalEntry E)>();
        foreach (var e in p.Entries.Where(e => e.Include))
            if (DateOnly.TryParse(e.Date, out var d) && Enum.TryParse<MealType>(e.Meal, true, out var m))
                parsed.Add((d, m, e));

        // Again now: a reaction may have been recorded since it was drafted.
        var reacted = await _solids.GetReactedAsync();
        var mealsWithIt = (await _meals.GetMealsAsync()).Where(x => x.Components.Any(c => reacted.Ids.Contains(c.FoodId))).Select(x => x.Id).ToHashSet();
        bool Bad(PlanProposalEntry e) => e.FoodId is { } f && reacted.Ids.Contains(f) || e.MealId is { } m && mealsWithIt.Contains(m)
            || FoodRules.NamedIn(e.ItemName, reacted.Foods) is not null;
        var leftOut = parsed.Where(x => Bad(x.E)).Select(x => x.E.ItemName).Distinct().ToList();
        parsed.RemoveAll(x => Bad(x.E));
        var without = leftOut.Count == 0 ? "" : $" Left out, as a reaction is on record: {string.Join(", ", leftOut)}.";

        var clearSlots = new HashSet<(DateOnly, MealType)>();
        foreach (var s in (p.ClearSlots ?? Array.Empty<PlanSlotRef>()).Where(s => s.Include))
            if (DateOnly.TryParse(s.Date, out var d) && Enum.TryParse<MealType>(s.Meal, true, out var m))
                clearSlots.Add((d, m));

        if (parsed.Count == 0 && clearSlots.Count == 0)
            return new ProposalCommitResult(false, "Nothing to change." + without);

        // Slots to clear first: explicit clears + (when replacing) every slot we're adding to.
        var toClear = new HashSet<(DateOnly, MealType)>(clearSlots);
        if (p.ReplaceExisting) foreach (var x in parsed) toClear.Add((x.Date, x.Meal));

        var removed = 0;
        if (toClear.Count > 0)
        {
            var allDates = toClear.Select(x => x.Item1).Concat(parsed.Select(x => x.Date)).ToList();
            var minDate = allDates.Min();
            var maxDate = allDates.Max();
            var existing = await _plans.GetPlanAsync(minDate, maxDate.DayNumber - minDate.DayNumber + 1);
            foreach (var ex in existing.Where(x => toClear.Contains((x.PlanDate, x.MealType))))
            {
                await _plans.DeletePlanEntryAsync(ex.Id);
                removed++;
            }
        }

        var added = 0;
        var created = 0;
        foreach (var (d, m, e) in parsed)
        {
            if (e.MealId is { } mid)
            {
                await _plans.AddMealPlanEntryAsync(mid, d, m);
            }
            else if (e.FoodId is { } fid)
            {
                await _plans.AddPlanEntryAsync(fid, d, m);
            }
            else if (e.ItemType == "new")
            {
                // Create the new food/ingredient (allergen groups already matched to
                // existing ones), then plan it.
                var tier = string.Equals(e.Tier, "Ingredient", StringComparison.OrdinalIgnoreCase) ? FoodTier.Ingredient : FoodTier.Food;
                var classIds = (e.Classifications ?? Array.Empty<ProposedTag>()).Where(t => t.Include).Select(t => t.ExistingId).Distinct().ToList();
                var food = await _solids.AddFoodAsync(e.ItemName.Trim(), null, classIds, tier);
                await _plans.AddPlanEntryAsync(food.Id, d, m);
                created++;
            }
            else continue;
            added++;
        }
        var parts = new List<string>();
        if (added > 0) parts.Add($"planned {added} item{(added == 1 ? "" : "s")}" + (created > 0 ? $" ({created} new added to your catalog)" : ""));
        if (removed > 0) parts.Add($"removed {removed}");
        var msg = parts.Count > 0 ? char.ToUpper(parts[0][0]) + string.Join(", ", parts)[1..] + "." : "No changes.";
        return new ProposalCommitResult(true, msg + without);
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private static string Envelope(string kind, object payload) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [LumenProposalMarker.Property] = kind,
            ["payload"] = payload,
        }, Json);

    private static EventCategory ParseCategory(string? s) =>
        Enum.TryParse<EventCategory>(s, ignoreCase: true, out var c) ? c : EventCategory.Milestone;

    private static string? Str(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static string? Clamp(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : (s.Trim().Length <= max ? s.Trim() : s.Trim()[..max]);

    /// <summary>Crude singular/case-insensitive normalisation so "Eggs" reuses "Egg".</summary>
    private static string Norm(string s) => s.Trim().ToLowerInvariant().TrimEnd('s');
}
