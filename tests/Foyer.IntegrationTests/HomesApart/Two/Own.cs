using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>What the first home has, for asking about it: what an id in a question is an id of, by the name it's asked under, and one that's there.</summary>
public sealed partial class Own
{
    /// <summary>"mise" is the schema of the part's tables; what's Foyer's own is in "home".</summary>
    private static string SchemaOf(string part) => part is "foyer" ? "home" : part;

    /// <summary>Names that aren't their table's. By the part, or "" for every one.</summary>
    private static readonly Dictionary<string, string> Called = new()
    {
        ["home/conversation"] = "lumen_conversations", ["home/draft"] = "lumen_drafts", ["home/assistant_ask"] = "assistant_asks", ["home/merge"] = "merge_requests", ["home/job"] = "moving_jobs", ["home/device"] = "push_devices",
        ["home/message"] = "lumen_messages", ["home/keep"] = "people", ["home/other"] = "people", ["home/subject"] = "", ["home/part"] = "", ["home/step"] = "", ["home/feature"] = "", ["home/service"] = "", ["home/setting"] = "",
        ["home/model_part"] = "", ["home/choice"] = "", ["home/town"] = "", ["home/assistant"] = "", ["home/to"] = "homes", ["home/client"] = "", ["home/people_to_link"] = "", ["home/call"] = "assistant_acts",
        ["mise/session"] = "cook_sessions", ["mise/timer"] = "cook_session_timers", ["mise/entry"] = "meal_entries", ["mise/photo"] = "recipe_photos", ["mise/draft"] = "cook_help_drafts", ["mise/batch"] = "freezer_batches",
        ["mise/eater"] = "people", ["mise/week"] = "", ["mise/starter"] = "", ["mise/link"] = "product_links", ["mise/other"] = "people", ["mise/saved_pizza"] = "pizzas", ["mise/note_waits_for_recipe"] = "recipes", ["mise/recipe_change"] = "recipe_changes",
        ["mise/shopping_start"] = "", ["mise/ingredient"] = "", ["mise/part"] = "", ["mise/step"] = "", ["mise/week_start"] = "", ["mise/cook"] = "cook_sessions", ["mise/cook_person"] = "people", ["mise/meal"] = "meal_entries", ["mise/change"] = "recipe_changes", ["mise/guide"] = "roast_profiles", ["mise/leftovers_of_entry"] = "meal_entries", ["mise/place"] = "takeaway_places", ["mise/profile"] = "roast_profiles",
        ["potager/job"] = "", ["potager/packet"] = "seed_packets", ["potager/product"] = "spray_products", ["potager/move"] = "map_moves", ["potager/first"] = "plantings", ["potager/record"] = "chore_records",
        ["tablinum/bin_day"] = "", ["tablinum/paper"] = "papers", ["tablinum/battery"] = "consumables", ["tablinum/person"] = "@people", ["potager/person"] = "@people", ["potager/tree"] = "plantings", ["potager/wait"] = "chores",
        ["prospera/flow"] = "recurring_items", ["prospera/pay"] = "recurring_items", ["prospera/spending"] = "categories",
        ["prospera/entry"] = "holding_entries", ["prospera/item"] = "recurring_items", ["prospera/recurring"] = "recurring_items", ["prospera/scenario"] = "scenarios", ["prospera/bank_feed"] = "feed_connections", ["prospera/bank_feed_account"] = "feed_accounts",
        ["prospera/move"] = "envelope_moves", ["prospera/change"] = "changes", ["prospera/rule"] = "category_rules", ["prospera/card_payment"] = "recurring_items", ["prospera/feed"] = "feed_connections", ["prospera/holding"] = "accounts", ["prospera/out"] = "transactions",
        ["prospera/in"] = "transactions", ["prospera/alike"] = "recurring_items", ["prospera/record"] = "transactions", ["prospera/latest"] = "reconciliations", ["prospera/request"] = "", ["prospera/start_again"] = "start_agains", ["prospera/batch"] = "imports", ["prospera/whatif"] = "scenarios", ["prospera/if"] = "scenarios", ["prospera/other"] = "transactions", ["prospera/loan"] = "accounts", ["prospera/bank_feeds_account"] = "feed_accounts", ["prospera/import_share"] = "share_reports",
        ["prospera/scenario_change"] = "scenario_changes",
        ["feeding/baby"] = "Babies", ["feeding/food"] = "SolidFoods", ["feeding/medicine"] = "Medicines", ["feeding/meal"] = "Meals", ["feeding/sleep"] = "SleepSessions", ["feeding/sitting"] = "MealLogs", ["feeding/nappy"] = "FeedingEntries", ["feeding/serving"] = "SolidFoodLogs",
        ["feeding/feed"] = "FeedingEntries", ["feeding/dose"] = "MedicationDoses", ["feeding/reaction"] = "FoodReactions", ["feeding/conversation"] = "ChatConversations", ["feeding/draft"] = "ChatMessages", ["feeding/measurement"] = "Measurements", ["feeding/event"] = "Events",
        ["feeding/kind"] = "", ["feeding/entry"] = "FeedingEntries", ["feeding/client"] = "", ["feeding/start_client"] = "", ["feeding/but"] = "Measurements", ["feeding/child"] = "Babies",
    };

    private readonly Rows rows;
    private readonly Dictionary<string, List<JsonObject>> had = [];

    private Own(Rows rows) => this.rows = rows;

    public static async Task<Own> OfAsync(Rows rows, Guid home)
    {
        var own = new Own(rows);
        foreach (var table in rows.Tables) own.had[table] = await rows.ReadAsync(table, home, 10_000);
        return own;
    }

    /// <summary>The table that an id by this name is of. "" when it's of nothing a home has; null when it isn't known, which a test has to say.</summary>
    public string? TableOf(string part, string name)
    {
        var (schema, noun) = (SchemaOf(part), Snake(name));
        noun = Regex.Replace(noun, "_?ids?$", "");
        for (; noun.Length > 0; noun = noun.Contains('_', StringComparison.Ordinal) ? noun[(noun.IndexOf('_', StringComparison.Ordinal) + 1)..] : "")
        {
            foreach (var one in Singulars(noun))
            {
                if (Called.TryGetValue($"{schema}/{one}", out var called)) return called.Length == 0 ? "" : called[0] == '@' ? "home." + called[1..] : $"{schema}.{called}";
                if (Plurals(one).Select(p => $"{schema}.{p}").FirstOrDefault(had.ContainsKey) is { } table) return table;
            }
        }

        return null;
    }

    private static IEnumerable<string> Singulars(string noun)
    {
        yield return noun;
        if (noun.EndsWith("ies", StringComparison.Ordinal)) yield return noun[..^3] + "y";
        if (noun.EndsWith("es", StringComparison.Ordinal)) yield return noun[..^2];
        if (noun.EndsWith('s')) yield return noun[..^1];
        if (noun == "people") yield return "person";
    }

    private static IEnumerable<string> Plurals(string noun)
    {
        if (noun == "person") yield return "people";
        if (noun.EndsWith('y')) yield return noun[..^1] + "ies";
        yield return noun + "s";
        yield return noun + "es";
        yield return noun;
    }

    public static string Snake(string name) => Regex.Replace(name.Replace('-', '_'), "(?<=[a-z0-9])[A-Z]", m => "_" + m.Value).ToLowerInvariant();

    /// <summary>An id for each name, as one and the same thing's: a timer's with the session it's of. Another number gives other things.</summary>
    /// <returns>Nothing for a table without a row that has an id of its own.</returns>
    public Dictionary<string, string> Pick(IEnumerable<(string Name, string Table)> wanted, int nth)
    {
        Dictionary<string, string> found = [];
        List<(string Table, JsonObject Row)> chosen = [];
        // First what points at the others, so that they follow from it.
        var all = wanted.ToList();
        foreach (var (name, table) in all.OrderByDescending(w => rows.Catalogue.Points.Count(p => p.Table == w.Table && all.Any(o => o.Table == p.At && o.Table != w.Table))))
        {
            if (IdColumn(table) is not { } id || had[table] is not { Count: > 0 } here) continue;
            var fits = here;
            foreach (var (other, row) in chosen)
                foreach (var p in rows.Catalogue.Points.Where(p => p.Table == other && p.At == table && p.Columns.Length == 2))
                    if (p.Columns.Zip(p.AtColumns).First(c => c.First != Catalogue.Home) is var (from, at) && row[from] is { } said && here.Where(h => $"{h[at]}" == $"{said}").ToList() is { Count: > 0 } pointed) fits = pointed;
            // Two of a kind are two things.
            // Of people not the first, who's the one asking: what's done to them couldn't be asked afterwards.
            if (table.EndsWith(".people", StringComparison.Ordinal) && nth == 0) nth = 1;
            var one = fits[(nth + chosen.Count(c => c.Table == table)) % fits.Count];
            chosen.Add((table, one));
            found[name] = $"{one[id]}";
        }

        return found;
    }

    /// <summary>Whether its ids are of this type: "uuid", or "integer".</summary>
    public bool IsBy(string table, string type) => rows.ColumnsOf(table).Any(c => c.Name is "id" or "Id" && c.Type == type);

    private string? IdColumn(string table) => rows.ColumnsOf(table).FirstOrDefault(c => c.Name is "id" or "Id")?.Name;

    /// <summary>Whether it's the id of something the first home has, whichever table it's in.</summary>
    public bool Has(string id) => (ids ??= had.Values.SelectMany(r => r).SelectMany(r => r).Select(c => $"{c.Value}").Where(v => Theirs.Id().IsMatch(v) && v.Length == 36).ToHashSet()).Contains(id);

    private HashSet<string>? ids;
}
