namespace Foyer.IntegrationTests.HomesApart;

/// <summary>
/// Whose each thing is, and what has to become of it before there can be two homes (ADR-0028; the steps are in docs/design/homes-apart.md). This is all that's decided by hand. What there is, <see cref="Found"/> finds.
/// As a step is done, its lines go from a list of what has to change to one of what's fine, or off the list.
/// </summary>
public static class Whose
{
    /// <summary>Tables above homes, and why. Every other table is a home's: everything a home wrote, chose or was told, and what was worked out or fetched for it.</summary>
    public static readonly Dictionary<string, string> Installations = new()
    {
        ["home.__migrations"] = "which migrations have run",
        ["mise.__EFMigrationsHistory"] = "which migrations have run",
        ["prospera.__EFMigrationsHistory"] = "which migrations have run",
        ["feeding.__EFMigrationsHistory"] = "which migrations have run",
        ["potager.__migrations"] = "which migrations have run",
        ["tablinum.__migrations"] = "which migrations have run",
        ["home.households"] = "the list of homes. Reached through functions alone",
        ["home.kept_sign_ins"] = "a browser's session, found by its random id. An account's sessions are ended across its homes (ADR-0029). Gains which home it's for",
        ["home.vapid_keys"] = "one push key for the installation, or phones would need signing up again",
        ["home.due"] = "when each piece of work is next due, the homes' and the installation's own: whose, which and when, and nothing of what. The loop asks for every home at once, and opens one at a time",
        ["home.setting_trials"] = "trials of the installation's own settings",
        ["home.files"] = "the file store, when it's the database: as in any other store, a file's name says whose it is, and only the store reads it",
        ["home.files_mark"] = "whose the file store is: this installation's",
        ["home.files_looked_at"] = "when each part's folder was last tidied: one round over the store",
        ["home.running_parts"] = "which parts are set up here, and which container runs each",
        ["home.server_setting_values"] = "what the server's files and whoever runs Foyer say of a setting, for every home",
        ["home.server_setting_changes"] = "the history of those",
        ["home.server_settings_version"] = "moves with each of those",
        ["home.server_marks"] = "what Foyer notes for itself: which gateway the yeses were for",
        ["feeding.DataProtectionKeys"] = "keys of the app Feeding was. Nothing writes it now",
        ["feeding.DistributedCache"] = "a cache of the app Feeding was. Nothing writes it now",
        ["feeding.SeedHistory"] = "which seeds ran, in the app Feeding was",
        ["potager.plant_figures"] = "the figures as each release shipped them, to tell what a home has changed. Nothing in it is a home's",
        ["potager.plant_months"] = "when each plant is sown in each climate, as each release shipped it. Only a migration writes it: a home that takes them, or has its own, has them on its `plants`",
    };

    /// <summary>
    /// Tables that hold both kinds of row. The installation's are read from tables of their own, and are still here for the version before (step 5). A release later they go, with the copying, and each of these goes on
    /// to <see cref="NotYet"/>: step 10 needs this list empty too.
    /// </summary>
    public static readonly Dictionary<string, string> Both = new()
    {
        ["home.parts"] = "what's running is the installation's; on or off, and who may open it, is a household's",
        ["home.setting_values"] = "the server's files' and Running Foyer's rows are the installation's; a home's, a child's or a person's are a household's",
        ["home.setting_changes"] = "the history of those, split the same way",
        ["home.settings_version"] = "one row for the installation and one for each home",
        ["home.settings"] = "from before setting_values: models chosen and agreed to are a household's, the gateway's recipient is the installation's",
    };

    /// <summary>A home's tables with no home in them yet, or not in each key and index: step 6 takes them off, a part at a time, and step 10 needs this empty. A new table is better made with the home in it, and then needs no list.</summary>
    public static readonly Dictionary<string, string[]> NotYet = new()
    {
    };

    /// <summary>
    /// A home's tables with an old key or index still beside the new one that has the home, for the version before: step 6 puts them here as it takes them off <see cref="NotYet"/>, and step 14 takes
    /// them off. It has to be empty before a second home may be begun.
    /// </summary>
    public static readonly Dictionary<string, string[]> OldKeys = new()
    {
        ["feeding"] =
        [
            "AppSettings", "Babies", "ChartInsights", "ChatConversations", "ChatMessages", "Events", "FeedingEntries", "FoodPlans", "FoodReactionFoods", "FoodReactions",
            "MealComponents", "MealLogs", "Meals", "Measurements", "MedicationDoses", "Medicines", "MedicinesForBabies", "PumpSessionSegments", "SleepSessions", "SolidFoodClassifications", "SolidFoodHierarchy",
            "SolidFoodLogs", "SolidFoods",
        ],
        ["home"] =
        [
            "assistant_acts", "assistant_asks", "assistant_grants", "calendar_events", "calendars", "cleared_attention", "climate_months", "connections", "feature_choices", "heard_back", "home_months",
            "lumen_conversations", "lumen_drafts", "lumen_messages", "lumen_use", "memberships", "merge_requests", "merges", "model_use", "moves", "moving_jobs", "notices", "notification_choices", "notifications_sent",
            "people", "person_access", "push_devices", "setup_own_steps", "setup_steps", "sign_ins", "weather_days", "weather_hours", "weather_place",
        ],
        ["tablinum"] =
        [
            "battery_changes", "bin_changes", "bin_holidays", "bin_turns", "bins_out", "bookings", "consumables", "job_things", "job_uses", "jobs", "moving_answers", "paper_files", "papers", "purchases",
            "room_checks", "rooms", "rounds_before_move", "work", "work_uses",
        ],
        ["potager"] =
        [
            "areas", "beds", "beds_before_move", "chore_records", "chores", "fill_notices", "fills", "frost_nights", "grounds", "harvests", "job_ticks", "map_moves", "months_before_move", "moving_answers",
            "planting_moves", "plantings", "plantings_before_move", "plants", "seed_packets", "sow_notices", "spray_beds", "spray_grounds", "spray_plantings", "spray_products", "spray_waits", "sprays",
            "supports",
        ],
        ["mise"] =
        [
            "absences", "coles_sends", "cook_help_drafts", "cook_help_messages", "cook_help_photos", "cook_help_uses", "cook_once", "cook_session_cooks", "cook_session_dishes", "cook_session_steps", "cook_session_ticks",
            "cook_session_timers", "cook_sessions", "files_to_remove", "freezer_batches", "kitchen_timers", "meal_entries", "meal_entry_cooks", "meal_entry_eaters", "meal_entry_parts", "meal_lines", "meal_votes",
            "moving_answers", "pantry_items", "people", "pizza_made", "pizza_toppings", "pizzas", "plan_news", "product_links", "product_search_results", "product_searches", "products_not_same", "recipe_change_lines",
            "recipe_changes", "recipe_ingredients", "recipe_notes", "recipe_photos", "recipe_steps", "recipes", "reminder_trial", "roast_timings", "saved_meal_choices", "saved_meal_dishes", "saved_meal_parts", "saved_meals",
            "shop_products", "shopped_weeks", "shopping_began", "shopping_checks", "shopping_got", "shopping_home", "shopping_send_shares", "shopping_sends", "shopping_starts", "takeaway_places",
            "week_change_meals", "week_changes",
        ],
        ["prospera"] =
        [
            "account_csv_mappings", "account_number_keys", "account_numbers", "account_offsets", "account_rate_steps", "account_shares", "account_terms", "assistant_agreements", "assumptions",
            "bank_categories", "bill_reminders", "budget_accounts", "budgets", "calendar_hidden_categories", "category_rules", "changed_fields", "envelope_accounts", "envelope_amounts",
            "envelope_categories", "envelope_moves", "envelopes", "feed_accounts", "feed_banks", "feed_connections", "feed_ids", "feed_left_out", "feed_paces", "feed_pending", "feed_turns", "goals", "holding_entries",
            "household_version", "import_answers", "import_given_ids", "import_recognised", "imports", "movement_words", "owed_openings", "pay_details", "payment_answers", "people",
            "person_tax", "reconciliation_ticks", "reconciliations", "recorded_values", "recurring_amounts", "recurring_dismissals", "recurring_exceptions", "recurring_items", "rental_details", "rental_flows", "rule_counts",
            "scenario_change_owners", "scenario_changes", "scenarios", "securities", "security_past_codes", "security_prices", "security_splits", "sent_forms", "share_report_numbers", "share_report_recognised",
            "share_reports", "transaction_splits", "transactions", "week_changes",
        ],
    };

    /// <summary>A home's tables whose key is the same in every home, so that a second couldn't have its row. Each goes the way of the others, and comes off here as its old key goes (step 14).</summary>
    public static readonly Dictionary<string, string> FixedKeys = new()
    {
        ["home.weather_place"] = "one row. Step 6, with home's tables, puts one with the home beside it, and step 14 drops this one",
        ["prospera.assumptions"] = "one row, held to one id by `ck_assumptions_one_row`, which may stay. A key with the home is beside it, and step 14 drops this one",
        ["prospera.budgets"] = "the house's own budget has one id, by `ck_budgets_id_says_whose`, which may stay. A key with the home is beside it and in what points at it, and step 14 drops this one",
    };

    public static IEnumerable<string> NotYetTables => NotYet.SelectMany(s => s.Value.Select(t => s.Key + "." + t));
    public static IEnumerable<string> OldKeyTables => OldKeys.SelectMany(s => s.Value.Select(t => s.Key + "." + t));

    /// <summary>A home's tables with rows in them before anyone has signed in. Each home is given its own as it begins (step 9).</summary>
    public static readonly Dictionary<string, string> BeginsWith = new()
    {
        ["feeding.Babies"] = "a first child without a name, from when Feeding was one family's",
        ["mise.roast_profiles"] = "the guides for roasting",
        ["mise.roast_timings"] = "their times",
        ["mise.shopping_began"] = "when the list for the shop began: one row",
        ["potager.plants"] = "the plants to begin with. Each home's own, as it renames them, notes on them and chooses among them. Another home's get ids of their own, as the first's are written in the migrations; `key` says which plant each is, and is how a later migration finds it",
        ["prospera.budgets"] = "the house's own budget",
        ["prospera.categories"] = "the categories to begin with",
        ["prospera.household_version"] = "the counts that its version is the sum of. Another home's are made with its first write, by the trigger",
    };

    /// <summary>Of those, what a home that begins later doesn't get, and why. All the others come from the part's <c>IBeginsAHome</c>, and have to be the same as the first home's were.</summary>
    public static readonly Dictionary<string, string> BeginsWithout = new();

    /// <summary>Functions that triggers call.</summary>
    public static readonly Dictionary<string, string> Triggers = new()
    {
        ["prospera.household_moved"] = "moves the counts of the home whose row it is, in `household_version`, and makes them the first time",
        ["home.copy_part"] = "copies to `running_parts` what's the installation's. All five that copy go a release after step 5",
        ["home.copy_setting_value"] = "copies to `server_setting_values`, and moves their version",
        ["home.copy_setting_change"] = "copies to `server_setting_changes`",
        ["home.empty_setting_copies"] = "empties the copies when a test empties the table",
        ["home.copy_mark"] = "copies to `server_marks`",
    };

    /// <summary>Rules that no two rows overlap.</summary>
    public static readonly Dictionary<string, string> Overlaps = new()
    {
        ["prospera.ex_account_offsets_days"] = "no two stretches for one account: its first column is an account's id, so homes can't meet there",
    };

    /// <summary>Kept in memory, and right as it is with many homes.</summary>
    public static readonly Dictionary<string, string> MemoryIsFine = new()
    {
        ["Foyer.Host.Remembering.MemorySignal"] = "one connection that listens. Each notice names its home",
        ["Foyer.Host.Remembering.ValkeyLink"] = "the one connection to Valkey",
        ["Foyer.HomesTables"] = "which of each part's tables are a home's: the same for every home",
        ["Foyer.SaysTheHome.Listening"] = "a connection's own, for what PostgreSQL says while it asks",
        ["Foyer.HomeMemory"] = "the one cache: what's remembered of homes, each by itself and with one limit for all (ADR-0028, section 7)",
        ["Prospera.Server.Infrastructure.HouseholdMemory"] = "by home: what's being worked out in this container, and which answers it has kept. The answers are in HomeMemory",
        ["Prospera.Server.Feeds.FeedRounds"] = "by home: when its time of day was last looked at, until the shared loop asks the database (step 4)",
        ["Mise.Server.Plans.WeekRule"] = "whether somebody is writing down a first day just now. The day is in HomeMemory",
        ["Prospera.Server.Mcp.AssistantTurns"] = "who's asking just now, by home and person",
        ["Prospera.Server.Web.SentForms"] = "what's being done just now, by home, person and form. The answers are in HomeMemory",
        ["Feeding.Module.Api.Answers"] = "by home and conversation",
        ["Feeding.Module.Web.CameraWatchers"] = "by home and picture",
        ["Feeding.Services.SubmissionDedupService"] = "by home, in the cache's key",
        ["Foyer.Host.Home.HouseholdSettings"] = "which home Foyer started in, whose values code that still reads configuration gets, and by home whether they're being read just now",
        ["Foyer.Host.Home.HouseholdSettings.Reading"] = "whether this very work is reading settings just now",
        ["Foyer.Host.Home.SettingsReader"] = "the installation's, the same for all, and by home what takes effect when Foyer starts. The rest is in HomeMemory",
        ["Foyer.Host.Lumen.Answers"] = "by home and conversation",
        ["Foyer.Host.Notifications.PagesSent"] = "by home and person",
        ["Foyer.Host.Assistants.ToolSet"] = "which tools there are",
        ["Foyer.Host.Infrastructure.LivePages"] = "open connections, each with the home of the sign-in it was opened with",
        ["Feeding.Module.Api.Turn.Held"] = "the request's own",
        ["Feeding.Module.Live"] = "counted, and not remembered: by home, and what may have changed in any",
        ["Feeding.Module.ModuleChanges"] = "says which home changed",
        ["Feeding.Services.ChangeSignal"] = "one connection that listens. Each notice names its home",
        ["Foyer.Upserts.Known"] = "which keys each table has, with the home and without",
        ["Foyer.Host.Auth.KeptSignIns"] = "by the session's id, which is random",
        ["Foyer.Host.Calendar.CalendarWatch"] = "by calendar, a random id",
        ["Foyer.Host.Calendar.WebCalendarWatch"] = "by calendar, a random id",
        ["Foyer.Host.Due.DueLoop"] = "which work there is in this container",
        ["Foyer.Host.Files.FilesWatch"] = "one round over the store; rows are asked for home by home",
        ["Foyer.Host.Files.StoreMark"] = "whose the file store is: this installation's",
        ["Foyer.Host.Home.HouseholdFeatures"] = "what the parts declare",
        ["Foyer.Host.Infrastructure.Assets"] = "prints of Foyer's own files",
        ["Foyer.Host.Infrastructure.QuietFailures"] = "loggers, by name",
        ["Foyer.Host.Lumen.Gateway"] = "which models the gateway has",
        ["Foyer.Host.Models.ModelProof"] = "single-use, random, and for one home",
        ["Foyer.Host.Notifications.VapidKeys"] = "the installation's",
        ["Foyer.Host.Home.Homes"] = "which homes are here",
        ["Foyer.Host.Parts.FrontProof"] = "single-use, random, and for one home",
        ["Foyer.Host.Parts.ModuleSet"] = "the parts there are",
        ["Foyer.Host.Parts.PartsStore"] = "when this container began, how long a part may say nothing, and by home whether somebody is asking just now. What it knows of a home is in HomeMemory",
        ["Foyer.OwnCall"] = "the last word made and the last read, each with its home",
        ["Foyer.Host.Parts.Presence"] = "whether anybody at all is using this container, and nothing of who",
        ["Mise.Server.Coles.SearchToken"] = "the installation's agreement with a search",
        ["Prospera.Server.Feeds.FeedProviders"] = "the kinds of feed there are",
        ["Foyer.AccessTokenHandler.Already"] = "a mark on a request",
        ["Mise.Server.Data.DoneOnceHandler.Calls"] = "a mark on a request",
        ["Foyer.OwnCall"] = "the last word made and the last read, each with its home",
        ["Foyer.CurrentHome.Now"] = "the request's or the job's own",
        ["Foyer.Wording.Now"] = "the request's own",
        ["Feeding.Data.WhoseRecords.Current"] = "the request's own",
        ["Prospera.Server.ProsperaSettings.all"] = "the settings there are",
        ["Prospera.Server.Web.AppPages.routes"] = "the pages there are",
        ["Prospera.Server.Web.AppPages.matchers"] = "the pages there are",
        ["Foyer.Host.Weather.Towns.All"] = "a list Foyer comes with",
        ["Foyer.Host.Models.StrictJson.Faults"] = "by type",
        ["Foyer.Host.About.Libraries.<Unsaid>k__BackingField"] = "a list Foyer comes with",
    };

    /// <summary>Kept in memory, and wrong with two homes (step 7, and step 4 for what the shared loop takes over).</summary>
    public static readonly Dictionary<string, string> MemoryHasToChange = new()
    {
        ["Feeding.Module.Api.RoomReadings"] = "one sensor station for the whole installation: not offered where there are many homes (step 12)",
        ["Feeding.Module.Web.CameraSource"] = "one camera for the whole installation: not offered where there are many homes (step 12)",
        ["Foyer.Host.Connections.AccessTokens"] = "household in the key: outside tokens by connection",
        ["Foyer.Host.Due.DueTimes"] = "when each home was last noted as used, by home. The bell only wakes the loop",
        ["Foyer.Host.Infrastructure.RequestLimits"] = "a limit for a home beside each person's",
        ["Mise.Server.Notifications.ReminderTrial"] = "by home: what was noted already, by subject. It goes with the trial, in a week or so",
        ["Prospera.Server.Feeds.FeedWorker"] = "the shared loop",
    };

    /// <summary>Wrong, or only looser, once two containers run the same part, whether or not there are two homes (step 13).</summary>
    public static readonly Dictionary<string, string> SeveralContainers = new()
    {
        ["Feeding.Module.Live"] = "each container counts from when it started: a page would go back and forth. The version comes from the database",
        ["Feeding.Services.SubmissionDedupService"] = "a second press may reach the other container. The database says what was sent",
        ["Foyer.Host.Parts.FrontProof"] = "the same as `ModelProof`",
        ["Foyer.Host.Models.ModelProof"] = "a proof is good once in each container. Good once is the database's to say, or it names the container it's for",
        ["Foyer.Host.Infrastructure.RequestLimits"] = "each container counts by itself, so a limit is as many times larger. Let be: it's against floods",
        ["Foyer.Host.Notifications.PagesSent"] = "the same",
        ["Foyer.Host.Parts.Presence"] = "each container knows only of its own pages, so one that nobody uses hears later of what was changed in another: in 30 seconds and not 5. Let be",
        ["Feeding.Module.Web.CameraWatchers"] = "each container closes only what it opened. Let be",
        ["Prospera.Server.Infrastructure.HouseholdMemory"] = "each works an answer out for itself. Let be: it goes by the home's version",
    };

    /// <summary>Background services that do the installation's work.</summary>
    public static readonly Dictionary<string, string> WorkIsFine = new()
    {
        ["Foyer.Host.Remembering.MemorySignal"] = "the installation's: one connection that listens, and each notice names its home",
        ["Foyer.Host.Remembering.ValkeyWatch"] = "the installation's: whether Valkey is there",
        ["Foyer.Host.Parts.Heartbeat"] = "the installation's: what's running",
        ["Foyer.Host.Home.SettingsWatch"] = "the installation's: one question for every home's version, then only those that changed",
        ["Feeding.Services.ChangeSignal"] = "the installation's: one connection that listens, and each notice names its home",
        ["Feeding.Module.Web.CameraWatchers"] = "the installation's: closes what nobody watches",
    };

    /// <summary>Background services that do a home's work, and know of one. The shared loop takes most of them (docs/design/due-and-sync.md).</summary>
    public static readonly Dictionary<string, string> WorkHasToChange = new()
    {
        ["Feeding.Module.Web.CameraSource"] = "one home's: the camera in the server's files",
        ["Feeding.Module.Api.RoomReadings"] = "one home's: the station in the server's files",
        ["Foyer.Host.Due.DueLoop"] = "the shared loop: it opens the home that the row names, in the one place where it opens one",
        ["Mise.Server.Cooking.Help.CookHelpTidy"] = "the shared loop, a home at a time",
        ["Mise.Server.Notifications.NotificationWorker"] = "the shared loop, a home at a time",
        ["Potager.Notifications.NoticeWorker"] = "the shared loop, a home at a time",
        ["Prospera.Server.Assistant.AssistantCallCleaner"] = "the shared loop, a home at a time",
        ["Prospera.Server.Feeds.FeedWorker"] = "the shared loop, a home at a time",
        ["Prospera.Server.Imports.ImportDraftCleaner"] = "the shared loop, a home at a time",
        ["Prospera.Server.Imports.ImportLinker"] = "the shared loop, a home at a time",
        ["Prospera.Server.Recurring.BillReminderWorker"] = "the shared loop, a home at a time",
        ["Prospera.Server.StartAgain.KeptCopyCleaner"] = "the shared loop, a home at a time",
        ["Prospera.Server.Web.SentFormCleaner"] = "the shared loop, a home at a time",
        ["Tablinum.Upkeep.ReminderWorker"] = "the shared loop, a home at a time",
    };

    /// <summary>In the code, and never started.</summary>
    public static readonly string[] NeverStarted = ["ContainersSignal", "EcowittCaptureService"];

    /// <summary>Files that use a cache by themselves. What's remembered of homes goes through HomeMemory, which puts the home in every key, and through nothing else (ADR-0028, section 7).</summary>
    public static readonly Dictionary<string, string> Caches = new()
    {
        ["Foyer.Shared/HomeMemory.cs"] = "the one way to what's remembered: the home in every key and as every entry's tag, and it fails without one",
        ["Foyer.Host/Remembering/SharedMemory.cs"] = "what's behind it in Valkey, locked and signed",
        ["Foyer.Host/Remembering/ValkeyWatch.cs"] = "the one connection to Valkey",
        ["Modules/Feeding.Core/Services/SubmissionDedupService.cs"] = "what was just sent, by the press's id: the home in the key",
        ["Modules/Feeding.Module/FeedingModule.cs"] = "registers it",
        ["Modules/Feeding.Module/Web/FileEndpoints.cs"] = "a file between two pages, by home and person. In the database once there are two containers",
        ["Modules/Feeding.Module/Web/Pages/Files.razor"] = "the same",
        ["Modules/Feeding.Core/Data/FeedingContext.cs"] = "names the table of a cache from before Foyer: nothing writes it",
        ["Modules/Feeding.Core/Models/Persistence/PersistenceEntities.cs"] = "the same",
        ["Modules/Feeding.Core/Services/Persistence/PostgresDistributedCache.cs"] = "the same, and never registered",
    };

    /// <summary>Kinds that every container may have from Valkey, by the file that declares each. None says who may do what, and none is a secret. Each key says what it was worked out from, so none is ever out of date.</summary>
    public static readonly Dictionary<string, string> SharedKinds = new()
    {
        ["Modules/Prospera/Infrastructure/HouseholdMemory.cs"] = "answers that take seconds to work out, by the version of the records, the date, the settings, who asks and the question",
        ["Modules/Prospera/Recurring/BillReminders.cs"] = "coming bills, by the version of the records, the date and the settings",
        ["Modules/Prospera/Recurring/RecurringSuggestions.cs"] = "what seems to recur, by the same",
        ["Modules/Prospera/Web/Attention.cs"] = "what needs a look, by the same",
        ["Modules/Prospera/Web/Forms/SentForms.cs"] = "which page a sent form led to, by person and form. It never changes, and the other container may be asked",
    };

    /// <summary>Files that make a queue in memory.</summary>
    public static readonly Dictionary<string, string> Channels = new()
    {
    };

    /// <summary>Live pages.</summary>
    public static readonly Dictionary<string, string> Hubs = new()
    {
        ["FeedingHub"] = "a group for each home, which `LivePages` puts each connection in as it opens",
        ["CookHub"] = "the same, and its own groups have the home in their names",
    };

    /// <summary>Files that tell live pages something, or put them in a group.</summary>
    public static readonly Dictionary<string, string> ToldByHubs = new()
    {
        ["Foyer.Host/Infrastructure/LivePages.cs"] = "puts each connection in its home's group, and ends them",
        ["Modules/Feeding.Module/Live.cs"] = "tells the home that changed. What may be any home's is told to each. It hears of other containers' changes by `ChangeSignal`",
        ["Modules/Feeding.Module/Api/FeedingHub.cs"] = "tells only who has just come",
        ["Modules/Mise/Cooking/CookSessionNotifier.cs"] = "a cook's group and the kitchen's have the home in their names",
        ["Modules/Mise/Cooking/CookHub.cs"] = "joins those groups",
    };

    /// <summary>SQL by hand, as <c>RawSqlTests</c> has it: what becomes of each.</summary>
    public static readonly Dictionary<string, string> Sql = new()
    {
        ["Foyer.Host/Infrastructure/BeforeReplaced.cs"] = "by home: when a home's records were replaced becomes a row",
        ["Foyer.Shared/Data/HomePolicies.cs"] = "what keeps homes apart: as the owner, for every home at once. It reads no rows",
        ["Foyer.Shared/Data/SaysTheHome.cs"] = "what says it",
        ["Foyer.Shared/Data/TurnTaking.cs"] = "the household goes into each name",
        ["Foyer.Shared/Data/Upserts.cs"] = "`ON CONFLICT` takes the household",
        ["Foyer.Shared/ContainersSignal.cs"] = "the home's id and the kind of thing are what's said; listens on a connection with no home",
        ["Foyer.Shared/ModuleDatabase.cs"] = "the owner's connection",
        ["Modules/Feeding.Module/Api/Kept.cs"] = "the size of the home's own rows: it names the home in each table's part",
        ["Modules/Prospera/Data/HouseholdVersion.cs"] = "the home's own version, by its id, and the owner's connection for its triggers",
        ["Modules/Prospera/Data/ProsperaDatabase.cs"] = "the owner's connection",
        ["Modules/Prospera/StartAgain/KeptCopies.cs"] = "a home's own rows, by its id. It still reads and drops the schemas that the version before made of a copy, which is the owner's to do: out once a release is a week old, and before the app has a role of its own (step 10)",
        ["Modules/Prospera/Transactions/StraightThrough.cs"] = "names the home, and the policy holds",
        ["Modules/Prospera/Transactions/TransferCandidates.cs"] = "names the home, and the policy holds",
    };

    /// <summary>Files that open a connection of their own, beside the one way to the database (ModuleDatabase). Nothing else may.</summary>
    public static readonly Dictionary<string, string> OpensByHand = new()
    {
        ["Foyer.Shared/ContainersSignal.cs"] = "listens for as long as Foyer runs, with no home",
        ["Foyer.Shared/ModuleDatabase.cs"] = "the one pool, and what's outside it: the owner's, for migrations",
    };

    /// <summary>Parts that keep files, and under which names. The home goes in front of each, put there by <c>PartFiles</c> and not by the part (step 8).</summary>
    public static readonly Dictionary<string, string> Files = new()
    {
        ["mise"] = "`recipe-photos/{photo}/large.jpg` and `small.jpg`",
    };

    /// <summary>Everything Foyer asks over HTTP: what it is, and whose.</summary>
    public static readonly Dictionary<string, string> Clients = new()
    {
        ["BankSyncClient.Name"] = "a bank feed's company. Each home's own key",
        ["RedbarkClient.Name"] = "a bank feed's company. Each home's own key",
        ["OpenMeteo.Client"] = "the weather, for a rounded place. Shared pace, a home's own place",
        ["HomeAssistantLink.Client"] = "a home's own Home Assistant, at a private address: on a hosted Foyer that would be the host's network, so it's off there",
        ["Calendar.WebCalendars.Client"] = "calendars by address. Public addresses only. A home's own",
        ["Microsoft365Link.Client"] = "each person's calendars, by the installation's registration",
        ["GoogleLink.Client"] = "each person's calendars, by the installation's registration",
        ["ServiceTries.Client"] = "whoever runs Foyer, trying a service",
        ["Gateway.Client"] = "the model gateway: the installation's. Which company, and the agreement, are a home's",
        ["ModelsAtFront.Client"] = "our own front. Carries the home",
        ["IPushTransport, WebPushTransport"] = "push services, by the installation's key",
        ["PartsGateway"] = "our own parts. Carries the home",
        ["TClient"] = "our own API, for pages and links. Carries the home",
        ["MiseApiClient"] = "our own API. Carries the home",
        ["ProsperaApiClient"] = "our own API. Carries the home",
        ["IProductSearch, ProductSearch"] = "the Coles search partner: one agreement, the installation's; off for other homes until they have their own",
        ["RecipeImporter"] = "recipe pages by address. Public addresses only",
        ["IEcowittClient, EcowittClient"] = "the weather station in the server's files: one home's",
        ["CameraEndpoints.Client"] = "the camera's server in the server's files: one home's",
        ["CameraSource.Client"] = "the same",
        ["ILiteLlmClient, LiteLlmClient"] = "Feeding's old chat, which is off for good",
        ["PartsAboutPeople.Client"] = "our own parts, about people. Carries the home",
    };

    /// <summary>Files that open a connection to somewhere without a named client, or say how one is opened.</summary>
    public static readonly Dictionary<string, string> Sockets = new()
    {
        ["Foyer.Host/Connections/HomeAssistantLink.cs"] = "a home's own Home Assistant, at an address inside its house: absent where there are many homes",
        ["Foyer.Host/Files/ChosenStore.cs"] = "the file store, the installation's",
        ["Foyer.Host/Parts/PartRoutes.cs"] = "our own parts: carries the home",
        ["Foyer.Host/Services/ServiceTries.cs"] = "whoever runs Foyer, trying a service",
        ["Foyer.Shared/HomeAddress.cs"] = "services at an address inside the host's network, which only whoever runs Foyer may name",
        ["Foyer.Shared/SafeHttp.cs"] = "what refuses private addresses",
    };

    /// <summary>What only the server's files say (<c>ServersOwn</c>), and whose it is. What a setting may be changed by is in its own declaration.</summary>
    public static readonly Dictionary<string, string> ServersFiles = new()
    {
        ["Foyer"] = "the installation's",
        ["Home:FirstIn"] = "one home's: who is its first adult",
        ["Modules"] = "the installation's",
        ["Remote"] = "the installation's",
        ["Self"] = "the installation's",
        ["ConnectionStrings"] = "the installation's",
        ["Auth"] = "the installation's",
        ["Policies"] = "the installation's: whether PostgreSQL itself keeps homes apart",
        ["Authentication"] = "the installation's",
        ["Authorization"] = "the installation's",
        ["DataProtection"] = "the installation's",
        ["ForwardedHeaders"] = "the installation's",
        ["Kestrel"] = "the installation's",
        ["AllowedHosts"] = "the installation's",
        ["Urls"] = "the installation's",
        ["Logging"] = "the installation's",
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "the installation's",
        ["Push"] = "the installation's: one key for every phone",
        ["Microsoft365"] = "the installation's: its registration",
        ["Google"] = "the installation's: its registration",
        ["Weather"] = "the installation's: which service, and how fast it's asked",
        ["Features"] = "the installation's",
        ["Lumen:LiteLlm"] = "the installation's gateway",
        ["Lumen:SentTo"] = "the installation's: who the gateway sends to. Agreeing is a home's",
        ["Lumen:Models"] = "the installation's",
        ["Files"] = "the installation's",
        ["Camera"] = "one home's: absent where there are many",
        ["Ecowitt"] = "one home's: absent where there are many",
        ["Coles"] = "one home's: one agreement with a search",
    };
}
