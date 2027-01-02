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
        ["home.ended_sessions"] = "sessions of the accounts, which are the installation's, by their random ids. Every container reads which have ended (ADR-0029)",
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
        ["accounts.__migrations"] = "which migrations have run",
        ["accounts.accounts"] = "who can sign in: an account may be in several homes, and home.sign_ins says which (ADR-0029)",
        ["accounts.passkeys"] = "an account's",
        ["accounts.authenticator_keys"] = "an account's",
        ["accounts.passwords_aside"] = "an account's, while a new password is on trial",
        ["accounts.recovery_codes"] = "an account's",
        ["accounts.sessions"] = "an account's, and ended in all its homes at once",
        ["accounts.devices"] = "an account's",
        ["accounts.one_time_codes"] = "asked for before anyone is signed in. Gains the home it lets into, as what the code says and not as whose the row is",
        ["accounts.attempts"] = "wrong tries, counted before anyone is known",
        ["accounts.spent"] = "what was good once, by its hash",
        ["accounts.signing_keys"] = "what Foyer signs its tokens with, for every home",
        ["accounts.clients"] = "the apps that may ask for somebody's sign-in",
        ["accounts.authorizations"] = "what an account allowed an app",
        ["accounts.tokens"] = "an account's",
        ["accounts.scopes"] = "what an app may ask for",
        ["feeding.DataProtectionKeys"] = "keys of the app Feeding was. Nothing writes it now",
        ["feeding.DistributedCache"] = "a cache of the app Feeding was. Nothing writes it now",
        ["feeding.SeedHistory"] = "which seeds ran, in the app Feeding was",
        ["potager.plant_figures"] = "the figures as each release shipped them, to tell what a home has changed. Nothing in it is a home's",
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
        ["feeding"] =
        [
            "AppSettings", "Babies", "ChartInsights", "ChatConversations", "ChatMessages", "EnvironmentReadings", "Events", "FeedingEntries", "FoodClassifications", "FoodPlans", "FoodReactionFoods", "FoodReactions",
            "MealComponents", "MealLogs", "Meals", "Measurements", "MedicationDoses", "Medicines", "MedicinesForBabies", "PumpSessionSegments", "PumpSessions", "SleepSessions", "SolidFoodClassifications", "SolidFoodHierarchy",
            "SolidFoodLogs", "SolidFoods",
        ],
        ["mise"] =
        [
            "absences", "coles_sends", "cook_help_drafts", "cook_help_messages", "cook_help_photos", "cook_help_uses", "cook_once", "cook_session_cooks", "cook_session_dishes", "cook_session_steps", "cook_session_ticks",
            "cook_session_timers", "cook_sessions", "files_to_remove", "freezer_batches", "kitchen_timers", "meal_entries", "meal_entry_cooks", "meal_entry_eaters", "meal_entry_parts", "meal_lines", "meal_votes",
            "moved", "moving_answers", "pantry_items", "people", "pizza_made", "pizza_toppings", "pizzas", "plan_news", "product_links", "product_search_results", "product_searches", "products_not_same", "recipe_change_lines",
            "recipe_changes", "recipe_ingredients", "recipe_notes", "recipe_photos", "recipe_steps", "recipes", "reminder_trial", "roast_profiles", "roast_timings", "saved_meal_choices", "saved_meal_dishes", "saved_meal_parts", "saved_meals",
            "sent_changes", "shop_products", "shopped_weeks", "shopping_began", "shopping_checks", "shopping_got", "shopping_home", "shopping_send_shares", "shopping_sends", "shopping_starts", "takeaway_places",
            "week_change_meals", "week_changes",
        ],
        ["potager"] =
        [
            "areas", "beds", "beds_before_move", "chore_records", "chores", "fill_notices", "fills", "frost_nights", "grounds", "harvests", "job_ticks", "map_moves", "months_before_move", "moved", "moving_answers",
            "plant_months", "planting_moves", "plantings", "plantings_before_move", "plants", "seed_packets", "sow_notices", "spray_beds", "spray_grounds", "spray_plantings", "spray_products", "spray_waits", "sprays",
            "supports",
        ],
        ["prospera"] =
        [
            "account_csv_mappings", "account_number_keys", "account_numbers", "account_offsets", "account_rate_steps", "account_shares", "account_terms", "accounts", "assistant_agreements", "assistant_calls", "assumptions",
            "bank_categories", "bill_reminders", "budget_accounts", "budgets", "calendar_hidden_categories", "categories", "category_rules", "changed_fields", "changes", "envelope_accounts", "envelope_amounts",
            "envelope_categories", "envelope_moves", "envelopes", "feed_accounts", "feed_banks", "feed_connections", "feed_ids", "feed_left_out", "feed_paces", "feed_pending", "feed_turns", "goals", "holding_entries",
            "household_version", "import_answers", "import_files", "import_given_ids", "import_recognised", "imports", "link_lots", "movement_words", "owed_openings", "pay_details", "payment_answers", "people",
            "person_tax", "reconciliation_ticks", "reconciliations", "recorded_values", "recurring_amounts", "recurring_dismissals", "recurring_exceptions", "recurring_items", "rental_details", "rental_flows", "rule_counts",
            "scenario_change_owners", "scenario_changes", "scenarios", "securities", "security_past_codes", "security_prices", "security_splits", "sent_forms", "share_report_numbers", "share_report_recognised",
            "share_reports", "start_agains", "transaction_splits", "transactions", "week_changes",
        ],
        ["tablinum"] =
        [
            "battery_changes", "bin_changes", "bin_holidays", "bin_turns", "bins", "bins_out", "bookings", "consumables", "job_things", "job_uses", "jobs", "moved", "moving_answers", "paper_files", "papers", "purchases",
            "room_checks", "rooms", "rounds_before_move", "things", "trades", "work", "work_uses",
        ],
    };

    /// <summary>
    /// A home's tables with an old key or index still beside the new one that has the home, for the version before: step 6 puts them here as it takes them off <see cref="NotYet"/>, and step 14 takes
    /// them off. It has to be empty before a second home may be begun.
    /// </summary>
    public static readonly Dictionary<string, string[]> OldKeys = new()
    {
        ["home"] =
        [
            "assistant_acts", "assistant_asks", "assistant_grants", "calendar_events", "calendars", "cleared_attention", "climate_months", "connections", "feature_choices", "heard_back", "home_months",
            "lumen_conversations", "lumen_drafts", "lumen_messages", "lumen_use", "memberships", "merge_requests", "merges", "model_use", "moves", "moving_jobs", "notices", "notification_choices", "notifications_sent",
            "people", "person_access", "push_devices", "setup_own_steps", "setup_steps", "sign_ins", "weather_days", "weather_hours", "weather_place",
        ],
    };

    /// <summary>A home's tables whose key is the same in every home, so that a second couldn't have its row. Each goes the way of the others, and comes off here as its old key goes (step 14).</summary>
    public static readonly Dictionary<string, string> FixedKeys = new()
    {
        ["home.weather_place"] = "one row. Step 6, with home's tables, puts one with the home beside it, and step 14 drops this one",
        ["prospera.assumptions"] = "one row, held to one id by `ck_assumptions_one_row`. Step 6, with Prospera's tables, puts one with the home beside it, and step 14 drops this one. The check may stay",
        ["prospera.budgets"] = "the house's own budget has one id, by `ck_budgets_id_says_whose`. Step 6, with Prospera's tables, puts a key with the home beside it and in what points at it, and step 14 drops this one. The check may stay",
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
        ["potager.plant_months"] = "when each plant is sown and picked",
        ["potager.plants"] = "the plants to begin with",
        ["prospera.budgets"] = "the house's own budget",
        ["prospera.categories"] = "the categories to begin with",
        ["prospera.household_version"] = "one row for each kind of thing that changes",
    };

    /// <summary>Functions that triggers call.</summary>
    public static readonly Dictionary<string, string> Triggers = new()
    {
        ["prospera.household_moved"] = "moves rows of `household_version`, of which each home needs its own",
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
        ["Foyer.Host.Auth.EndedSessions"] = "the installation's: which sessions of its accounts have ended, by an id nobody guesses",
        ["Foyer.Host.Accounts.FirstPerson+Somebody"] = "whether anyone at all has an account yet",
        ["Foyer.Host.Accounts.OwnProvider"] = "what Foyer's own provider says of itself",
        ["Foyer.Host.Accounts.ProviderSetup+Tidying"] = "when the used-up tokens were last cleared away",
        ["Foyer.Host.Accounts.Runners"] = "who runs Foyer, which is no home's to say. Looked at again after two seconds",
        ["Foyer.Host.Accounts.SigningKeys"] = "what Foyer signs its tokens with, for every home",
        ["Foyer.Host.Accounts.SlowHashes"] = "how many passwords are looked at at once, for the memory it takes",
        ["Foyer.Host.Assistants.ToolSet"] = "which tools there are",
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
        ["Feeding.Module.Api.Answers"] = "by conversation, of a chat that's off for good; goes with it",
        ["Feeding.Module.Api.RoomReadings"] = "one sensor station for the whole installation: a home's own, or absent",
        ["Feeding.Module.Api.Turns"] = "household in the key: a turn is named by child",
        ["Feeding.Module.Live"] = "a version for each home",
        ["Feeding.Module.ModuleChanges"] = "says which home changed",
        ["Feeding.Module.Web.CameraSource"] = "one camera for the whole installation: the first home's, and absent for others",
        ["Feeding.Module.Web.CameraWatchers"] = "household in the key",
        ["Feeding.Services.ChangeSignal"] = "the home's id goes with the notice",
        ["Feeding.Services.SleepStateSingleton"] = "household in the key: by child today, from all rows",
        ["Feeding.Services.SubmissionDedupService"] = "household in the key",
        ["Foyer.Host.Connections.AccessTokens"] = "household in the key: outside tokens by connection",
        ["Foyer.Host.Due.DueTimes"] = "when each home was last noted as used, by home. The bell only wakes the loop",
        ["Foyer.Host.Home.HouseholdSettings"] = "by home: who signs in by which subject, what's been chosen",
        ["Foyer.Host.Home.SettingsReader"] = "by home: every chosen value",
        ["Foyer.Host.Infrastructure.RequestLimits"] = "a limit for a home beside each person's",
        ["Foyer.Host.Lumen.Answers"] = "household in the key: answers being written",
        ["Foyer.Host.Models.ModelChoices"] = "by home: which model, and who was agreed to",
        ["Foyer.Host.Notifications.PagesSent"] = "household in the key: by subject",
        ["Foyer.Host.Parts.PartsStore"] = "by home, then by subject: what's on, who may open what, zones, who's confirmed. By subject alone one account in two homes would have one home's rights in the other",
        ["Mise.Server.Notifications.ReminderTrial"] = "by home: what was noted already, by subject. It goes with the trial, in a week or so",
        ["Mise.Server.Plans.WeekRule"] = "by home: which day weeks start on",
        ["Prospera.Server.Feeds.FeedRounds"] = "the shared loop",
        ["Prospera.Server.Feeds.FeedWorker"] = "the shared loop",
        ["Prospera.Server.Infrastructure.HouseholdMemory"] = "household in the key: every worked-out figure. Still one worked out at a time, for the memory it takes, and homes take turns",
        ["Prospera.Server.Infrastructure.SideBySide"] = "homes take turns: how many forecasts at once",
        ["Prospera.Server.Mcp.AssistantTurns"] = "household in the key",
        ["Prospera.Server.Recurring.ComingBillsMemory"] = "by home: the bills to come",
        ["Prospera.Server.Recurring.SuggestionsMemory"] = "by home",
        ["Prospera.Server.Web.AttentionMemory"] = "by home: what needs a look",
        ["Prospera.Server.Web.ExportTurn"] = "homes take turns",
        ["Prospera.Server.Web.SentForms"] = "by the form's id, random; the home in the key all the same",
        ["Mise.Server.Infrastructure.PhotoMaker.Turn"] = "homes take turns: one picture at a time, for the memory it takes",
        ["Prospera.Server.Imports.ImportGrpcService.OnePlan"] = "homes take turns: one import worked out at a time",
    };

    /// <summary>Wrong, or only looser, once two containers run the same part, whether or not there are two homes (step 13).</summary>
    public static readonly Dictionary<string, string> SeveralContainers = new()
    {
        ["Foyer.Host.Lumen.Answers"] = "an answer being written is in one container. A page that asks another finds none: kept in `lumen_messages` as it grows, every second or so",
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
    public static readonly string[] NeverStarted = ["EcowittCaptureService"];

    /// <summary>Files that use a cache everybody shares.</summary>
    public static readonly Dictionary<string, string> Caches = new()
    {
        ["Modules/Feeding.Core/Services/SubmissionDedupService.cs"] = "what was just sent, by the press's id: the home in the key",
        ["Modules/Feeding.Module/FeedingModule.cs"] = "registers it",
        ["Modules/Feeding.Module/Web/FileEndpoints.cs"] = "a file between two pages: the home in the key, and in the database once there are two containers",
        ["Modules/Feeding.Module/Web/Pages/Files.razor"] = "the same",
        ["Modules/Feeding.Core/Data/FeedingContext.cs"] = "names the table of a cache from before Foyer: nothing writes it",
        ["Modules/Feeding.Core/Models/Persistence/PersistenceEntities.cs"] = "the same",
        ["Modules/Feeding.Core/Services/Persistence/PostgresDistributedCache.cs"] = "the same, and never registered",
    };

    /// <summary>Files that make a queue in memory.</summary>
    public static readonly Dictionary<string, string> Channels = new()
    {
    };

    /// <summary>Live pages.</summary>
    public static readonly Dictionary<string, string> Hubs = new()
    {
        ["FeedingHub"] = "a group for each home",
        ["CookHub"] = "a cook is found in the home first, and then its group joined",
    };

    /// <summary>Files that tell live pages something, or put them in a group.</summary>
    public static readonly Dictionary<string, string> ToldByHubs = new()
    {
        ["Modules/Feeding.Module/Live.cs"] = "tells everybody: has to tell one home. And each container tells only its own pages, so it has to hear of the others' changes",
        ["Modules/Feeding.Module/Api/FeedingHub.cs"] = "tells only who has just come",
        ["Modules/Mise/Cooking/CookSessionNotifier.cs"] = "a cook's group goes by a random id, the kitchen's has to be a home's",
        ["Modules/Mise/Cooking/CookHub.cs"] = "joins those groups",
    };

    /// <summary>SQL by hand, as <c>RawSqlTests</c> has it: what becomes of each.</summary>
    public static readonly Dictionary<string, string> Sql = new()
    {
        ["Foyer.Host/Infrastructure/BeforeReplaced.cs"] = "by home: when a home's records were replaced becomes a row",
        ["Foyer.Shared/Data/SaysTheHome.cs"] = "what says it",
        ["Foyer.Shared/Data/TurnTaking.cs"] = "the household goes into each name",
        ["Foyer.Shared/Data/Upserts.cs"] = "`ON CONFLICT` takes the household",
        ["Foyer.Shared/ModuleDatabase.cs"] = "the owner's connection",
        ["Modules/Feeding.Core/Services/ChangeSignal.cs"] = "the home's id is what's said; listens on a connection with no home",
        ["Modules/Feeding.Module/Api/Kept.cs"] = "the size of a table is every home's: count the home's own rows",
        ["Modules/Prospera/Data/HouseholdVersion.cs"] = "a version for each home, and the owner's connection for its triggers",
        ["Modules/Prospera/Data/ProsperaDatabase.cs"] = "the owner's connection",
        ["Modules/Prospera/StartAgain/KeptCopies.cs"] = "makes schemas, which the app may no longer do: copies become rows with a household",
        ["Modules/Prospera/Transactions/StraightThrough.cs"] = "through the home's connection, and the policy holds",
        ["Modules/Prospera/Transactions/TransferCandidates.cs"] = "through the home's connection, and the policy holds",
    };

    /// <summary>Files that open a connection of their own, beside the one way to the database (ModuleDatabase). Nothing else may.</summary>
    public static readonly Dictionary<string, string> OpensByHand = new()
    {
        ["Foyer.Host/Accounts/AccountsSetup.cs"] = "the accounts' one connection. They're the installation's and no home's, with a database user of their own",
        ["Foyer.Shared/ModuleDatabase.cs"] = "the one pool, and what's outside it: the owner's, for migrations",
        ["Modules/Feeding.Core/Services/ChangeSignal.cs"] = "listens for as long as Foyer runs, with no home",
        ["Modules/Prospera/Data/ProsperaDatabase.cs"] = "an extension, as the owner",
    };

    /// <summary>Whole tables that are held, which would stop every home writing.</summary>
    public static readonly Dictionary<string, string> WholeTables = new()
    {
        ["Modules/Prospera/Categories/CategoryGrpcService.cs: CategoryEntity"] = "a home's turn",
        ["Modules/Prospera/Categories/CategoryGrpcService.cs: CategoryRuleEntity"] = "a home's turn",
        ["Modules/Prospera/Categories/StarterCategories.cs: CategoryEntity"] = "a home's turn",
        ["Modules/Prospera/Goals/GoalGrpcService.cs: GoalEntity"] = "a home's turn",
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
        ["ToTheProvider.Client"] = "Foyer's own provider, by each container: the front's inside address and no other. The installation's",
        ["ServiceTries.Client"] = "whoever runs Foyer, trying a service",
        ["Gateway.Client"] = "the model gateway: the installation's. Which company, and the agreement, are a home's",
        ["ModelsAtFront.Client"] = "our own front. Carries the home",
        ["StolenPasswords.Client"] = "Pwned Passwords: five characters of a hash, and nothing of whose. The installation's",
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
