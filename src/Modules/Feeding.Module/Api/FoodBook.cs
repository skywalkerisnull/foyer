using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Solids;
using Feeding.Services;
using Microsoft.EntityFrameworkCore;
using FoodState = Feeding.Contracts.V1.FoodState;
using FoodTier = Feeding.Contracts.V1.FoodTier;

namespace Feeding.Module.Api;

/// <summary>Every food with what's known of it. What one food is depends on the others: what's made from it, and what's been reacted to.</summary>
internal sealed class FoodBook(IDbContextFactory<FeedingContext> contexts, Ways ways)
{
    /// <summary>The field a yes comes in, whose refusal gives the ids to say it with.</summary>
    private const string Yes = "even_if_reacted";

    public sealed record Given(DateOnly First, DateOnly Last, int Times, int Lately, DateTime Began = default, string? Meal = null);

    public sealed class Page(IReadOnlyList<SolidFood> all, IReadOnlyDictionary<int, Given> given, IReadOnlySet<int> suspected, ILookup<int, int> meals, DateOnly today, int soon)
    {
        private IReadOnlyList<AllergenGroup>? groups;
        private IReadOnlySet<int>? reacted, within;
        private IReadOnlyList<SolidFood>? reactedFoods;
        private IReadOnlySet<int>? onlyNamed;
        private Dictionary<int, SolidFood>? byId;

        public IReadOnlyList<SolidFood> All => all;
        /// <summary>Worked out with the deleted foods, as a reaction to one is still a reaction, and one given was still given.</summary>
        public IReadOnlyList<AllergenGroup> Groups => groups ??= FoodRules.Groups(all, suspected);
        public IReadOnlySet<int> Reacted => reacted ??= FoodRules.Reacted(all, suspected);
        private Dictionary<int, SolidFood> ById => byId ??= all.ToDictionary(f => f.Id);
        public SolidFood? Find(int id) => ById.GetValueOrDefault(id);

        /// <summary>
        /// What there is to ask when any of <paramref name="these"/> has been reacted to, and about which: none is nothing. Never a ban: a doctor may have said to try it again. It names
        /// them all each time, and their ids are what a yes is said with, so a yes is to what was read and nothing else.
        /// </summary>
        public (string Text, IReadOnlyList<int> Asked) Question(IEnumerable<int> these, string before = "", string after = "")
        {
            var asked = these.Where(Reacted.Contains).Distinct().Order().ToList();
            if (asked.Count == 0) return ("", asked);
            // What the reaction was to, which for an omelette is the egg.
            var to = asked.SelectMany(id => suspected.Contains(id) ? [id] : suspected.Where(s => FoodRules.Reacted(all, [s]).Contains(id))).ToHashSet();
            var (causes, others) = (Named(to), Named(asked.Where(id => !to.Contains(id))));
            return ($"{before}A reaction to {causes} is recorded{(others.Length > 0 ? $", and it counts for {others} too" : "")}. Ask your doctor before giving {(asked.Count > 1 ? "them" : "it")} again.{after}", asked);
        }

        internal static void Question(Problems problems, string field, string text, IEnumerable<int> asked)
        {
            problems.Add(field, text);
            problems.Add(Yes, string.Join(',', asked));
        }

        /// <summary>What's in it that's an allergen, by name: these foods, and all they're made from. Deleting one takes it out of nothing.</summary>
        public IReadOnlyList<string> AllergensIn(IEnumerable<int> ids)
        {
            return [.. AllIn(ids).Where(FoodRules.IsAllergen).Select(f => f.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        }

        private IEnumerable<int> From(int id) => Find(id)?.HierarchyAsChild.Select(l => l.ParentId).Order() ?? Enumerable.Empty<int>();

        /// <summary>These, and all they're made from, each once.</summary>
        private IEnumerable<SolidFood> AllIn(IEnumerable<int> ids)
        {
            var (seen, next) = (new HashSet<int>(), new Queue<int>(ids));
            while (next.TryDequeue(out var id))
            {
                if (!seen.Add(id) || Find(id) is not { } food) continue;
                yield return food;
                foreach (var from in From(id)) next.Enqueue(from);
            }
        }

        /// <summary>Called after something that's been reacted to, as Lumen's drafts ask too. For what nobody said was made from it.</summary>
        public bool NamedReacted(string name) => FoodRules.NamedIn(name, reactedFoods ??= [.. all.Where(f => Reacted.Contains(f.Id))]) is not null;

        /// <summary>So called, or made from one that is, and not itself counted with what was reacted to. It may not be asked for either.</summary>
        public bool NamedReacted(int id) => !Reacted.Contains(id) && (onlyNamed ??= FoodRules.AndMadeFrom(all, [.. all.Where(f => !Reacted.Contains(f.Id) && NamedReacted(f.Name)).Select(f => f.Id)])).Contains(id);

        /// <summary>What's in the foods reactions are recorded to, and what's made from that, and isn't counted with them: it may have been that. What's only made from the culprit, or called after it, says nothing of the rest in it.</summary>
        public IReadOnlySet<int> Within => within ??= FoodRules.AndMadeFrom(all, [.. AllIn(suspected.SelectMany(From)).Select(f => f.Id)]).Where(id => !Reacted.Contains(id)).ToHashSet();

        /// <summary>Every one of them: what's left out of a question hasn't been asked.</summary>
        public string Named(IEnumerable<int> ids) => string.Join(", ", ids.Select(id => Find(id)?.Name).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase));

        public Food ToContract(SolidFood f)
        {
            var food = new Food
            {
                Id = f.Id, Name = f.Name, Tier = f.Tier == Models.Solids.FoodTier.Ingredient ? FoodTier.Ingredient : FoodTier.Food, Allergen = FoodRules.IsAllergen(f), Deleted = f.IsDeleted,
                KindIds = { f.Classifications.Where(c => !IsAllergen(c)).OrderBy(c => c.Name).Select(c => c.Id) },
                MadeFrom = { Names(f.HierarchyAsChild.Select(l => l.ParentId)) }, UsedIn = { Names(f.HierarchyAsParent.Select(l => l.ChildId)) }, MealIds = { meals[f.Id].Order() },
                UpdateTime = Records.Version(f).ToTimestamp(), ClientId = f.ClientId?.ToString() ?? "",
                MadeFromAllergens = { AllergensIn(f.HierarchyAsChild.Select(l => l.ParentId).Where(id => id != f.Id)) }, NamedReacted = NamedReacted(f.Id), WithinReacted = Within.Contains(f.Id),
            };
            if (f.DefaultFrequencyDays is { } own) food.EveryDays = own;
            // Yoghurt isn't due because it's an allergen: milk is, and yoghurt is one way to give it.
            var usual = f.DefaultFrequencyDays is null && Groups.Any(g => g.Top.Id != f.Id && g.Foods.Any(o => o.Id == f.Id)) ? null : FoodRules.EveryDays(f);
            // Due would be asking for it.
            if (food.NamedReacted || food.WithinReacted) usual = null;
            if (usual is { } days) food.UsualEveryDays = days;
            if (given.TryGetValue(f.Id, out var itself)) (food.FirstGiven, food.LastGiven, food.TimesGiven) = (Text(itself.First), Text(itself.Last), itself.Times);
            var ways = FoodRules.AndMadeFrom(all, [f.Id]);
            var last = Last(ways);
            food.LastHad = Text(last);
            // Itself first, when it was given beside what it's in.
            if (ways.Where(given.ContainsKey).OrderBy(id => given[id].First).ThenBy(id => given[id].Began).ThenBy(id => id != f.Id).ThenBy(id => id).Cast<int?>().FirstOrDefault() is { } first)
                (food.FirstHad, food.FirstHadVia) = (Text(given[first].First), given[first].Meal ?? (first == f.Id ? "" : Find(first)?.Name ?? ""));
            food.State = ToContract(FoodRules.State(last, usual, today, Reacted.Contains(f.Id), soon));
            return food;
        }

        public Allergen ToContract(AllergenGroup g)
        {
            var ids = g.Foods.Select(f => f.Id).ToHashSet();
            var (named, within) = (NamedReacted(g.Top.Id), Within.Contains(g.Top.Id));
            var (last, every) = (Last(ids), named || within ? null : FoodRules.EveryDays(g.Top));
            var state = FoodRules.State(last, every, today, g.Reacted, soon);
            return new()
            {
                FoodId = g.Top.Id, Name = g.Top.Name, NamedReacted = named, WithinReacted = within, State = ToContract(state), LastGiven = Text(last), EveryDays = every ?? 0,
                DueDate = state != Feeding.Services.FoodState.Reacted && last is { } day && every is > 0 ? Text(day.AddDays(every.Value)) : "",
                TimesThisWeek = ids.Sum(id => given.GetValueOrDefault(id)?.Lately ?? 0),
                Foods = { g.Foods.Where(f => !f.IsDeleted).OrderByDescending(f => given.GetValueOrDefault(f.Id)?.Last ?? DateOnly.MinValue).ThenBy(f => f.Name).Select(ToContract) },
            };
        }

        private DateOnly? Last(IEnumerable<int> ids) => ids.Select(id => given.GetValueOrDefault(id)?.Last).Max();
        private IEnumerable<int> Names(IEnumerable<int> ids) => ids.Where(id => Find(id) is { IsDeleted: false }).OrderBy(id => Find(id)!.Name);
        private static string Text(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

        private static FoodState ToContract(Feeding.Services.FoodState state) => state switch
        {
            Feeding.Services.FoodState.NotYet => FoodState.NotYet, Feeding.Services.FoodState.Fine => FoodState.Fine, Feeding.Services.FoodState.DueSoon => FoodState.DueSoon,
            Feeding.Services.FoodState.Due => FoodState.Due, Feeding.Services.FoodState.Overdue => FoodState.Overdue, _ => FoodState.Reacted,
        };
    }

    public static bool IsAllergen(FoodClassification kind) => string.Equals(kind.Name, "Allergen", StringComparison.OrdinalIgnoreCase);

    /// <summary>The kind that says a food's an allergen, made if there isn't one. As today's app sets it: at least once a week, which is ASCIA's advice.</summary>
    public static async Task<FoodClassification> AllergenAsync(FeedingContext db, DateTime now, CancellationToken ct) =>
        db.FoodClassifications.Local.FirstOrDefault(IsAllergen) ?? (await db.FoodClassifications.ToListAsync(ct)).FirstOrDefault(IsAllergen)
        ?? db.Add(new FoodClassification { Name = "Allergen", DefaultFrequencyDays = 7, CreatedAt = now }).Entity;

    public async Task<Page> OpenAsync(DateOnly today, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await OpenAsync(db, today, ct, ways.Get(FeedingSettings.DueSoon));
    }

    /// <summary>For the middle of a change: with its own connection, as many at once would wait for each other's.</summary>
    public static async Task<Page> OpenAsync(FeedingContext db, DateOnly today, CancellationToken ct, int soon = 2)
    {
        var foods = await db.SolidFoods.AsNoTrackingWithIdentityResolution().IgnoreQueryFilters([FeedingContext.Deleted])
            .Include(f => f.Classifications.Where(c => !c.IsDeleted)).Include(f => f.HierarchyAsChild).Include(f => f.HierarchyAsParent).AsSplitQuery()
            .OrderBy(f => f.Name.ToLower()).ThenBy(f => f.Id).ToListAsync(ct);
        var week = today.AddDays(-6);
        var given = await db.SolidFoodLogs.GroupBy(l => l.FoodId)
            .Select(g => new { g.Key, First = g.Min(l => l.LogDate), Last = g.Max(l => l.LogDate), Times = g.Count(), Lately = g.Count(l => l.LogDate >= week && l.LogDate <= today) })
            .ToDictionaryAsync(g => g.Key, g => new Given(g.First, g.Last, g.Times, g.Lately), ct);
        // What each was in, the first time. A meal that has been deleted since was still what it was.
        var began = await db.SolidFoodLogs.GroupBy(l => l.FoodId).Select(g => g.OrderBy(l => l.LogDate).ThenBy(l => l.LoggedAt).ThenBy(l => l.Id).Select(l => new { l.FoodId, l.LoggedAt, l.MealLogId }).First()).ToListAsync(ct);
        var sittings = began.Where(l => l.MealLogId != null).Select(l => l.MealLogId!.Value).Distinct().ToList();
        var named = await db.MealLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => sittings.Contains(m.Id)).Join(db.Meals.IgnoreQueryFilters([FeedingContext.Deleted]), m => m.MealId, m => m.Id, (sitting, meal) => new { sitting.Id, meal.Name }).ToDictionaryAsync(m => m.Id, m => m.Name, ct);
        foreach (var l in began) if (given.TryGetValue(l.FoodId, out var known)) given[l.FoodId] = known with { Began = l.LoggedAt, Meal = l.MealLogId is { } sitting ? named.GetValueOrDefault(sitting) : null };
        var suspected = await FoodReactionService.SuspectedAsync(db, foods, ct);
        var meals = (await db.Meals.SelectMany(m => m.Components.Select(c => new { c.FoodId, c.MealId })).ToListAsync(ct)).ToLookup(c => c.FoodId, c => c.MealId);
        return new(foods, given, suspected, meals, today, soon);
    }

    /// <summary>
    /// For a change to what's the household's: a meal or a food is given to any of the children who isn't put away, so each is asked about by their own reactions, all in one question. With one child a yes
    /// is to the foods; with several it's to each child's own (<see cref="AlsoFor.Pair"/>), as one read about somebody else's egg says nothing of this one's.
    /// </summary>
    public static async Task AskForEachAsync(FeedingContext db, DateOnly today, string field, IReadOnlyCollection<int> yes, IReadOnlyCollection<string> eachYes, Func<Page, (IEnumerable<int> These, string Before, string After)> about, CancellationToken ct)
    {
        var babies = await ChildNames.ReadAsync(db, ct);
        var away = await db.Babies.Where(b => b.PutAway).Select(b => b.Id).ToListAsync(ct);
        List<AlsoFor.Asked> asked = [];
        foreach (var (id, name) in babies.Count > 1 ? babies.Where(b => !away.Contains(b.Id)) : babies)
        {
            using var _ = WhoseRecords.Of(id);
            var page = await OpenAsync(db, today, ct);
            var (these, before, after) = about(page);
            var (text, foods) = page.Question(these, before, after);
            asked.Add(new(new(id, name, false), text, foods));
        }

        if (babies.Count == 1) AlsoFor.Ask(field, asked[0], yes, [], []);
        else AlsoFor.Ask(field, null, [], asked, eachYes, field);
    }

    public static DateOnly Today(DateTime now, string timeZone)
    {
        var (problems, zone) = (new Problems(), TimeZoneInfo.Utc);
        problems.Unless(timeZone.Length == 0 || LocalTimes.TryZone(timeZone, out zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        problems.ThrowIfAny();
        return LocalTimes.DayOf(now, zone);
    }
}
