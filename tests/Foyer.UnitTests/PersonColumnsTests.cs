using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Foyer.UnitTests;

/// <summary>
/// Two entries for one person become one (ADR-0014), so whatever names the second has to name the first. Every column that could hold a person's id is in one of these lists: a new one that isn't fails here,
/// and not the day somebody's records are found to be nobody's.
/// </summary>
public sealed partial class PersonColumnsTests
{
    /// <summary>By part, what its merging sees to. A part's own people who can't be made one yet are in <see cref="Apart"/>.</summary>
    private static readonly Dictionary<Type, Func<DbContext, IReadOnlyList<PersonColumn>>> SeenTo = new()
    {
        [typeof(HomeDbContext)] = db => db.PersonColumns<PersonEntity>(),
        [typeof(Mise.Server.Data.MiseDbContext)] = db => [.. Mise.Server.Household.MergedPeople.Naming(db), .. Mise.Server.Household.MergedPeople.HomeNaming(db)],
        [typeof(Potager.Data.PotagerDbContext)] = Potager.Data.GardenPeople.Naming,
        [typeof(Tablinum.Data.TablinumDbContext)] = Tablinum.Data.HousePeople.Naming,
        // Who each of its people is in Foyer. What names one of its own people stays as it is: there's one for each person, and two are never made one there.
        [typeof(Prospera.Server.Data.ProsperaDbContext)] = db => [.. Prospera.Server.People.ProsperaPeople.Naming(db), .. db.PersonColumns<Prospera.Server.Data.PersonEntity>()],
        // Its people are its own until they're linked, and nobody can be made one there yet.
        [typeof(Feeding.Data.FeedingContext)] = _ => [],
    };

    private const string Beside = "a sign-in, beside the person whose it is, for the version before until step 14";

    /// <summary>Columns of an id that isn't a person's, or a name that is one and may stay as it was written: what each is, by column or by table and column.</summary>
    private static readonly Dictionary<string, string> Others = new()
    {
        ["changing_people.holder"] = "a number made for a turn", ["left_with"] = "the move it was left behind in", ["move_id"] = "a move", ["thing_id"] = "a thing that's asked about in a move", ["ClientId"] = "made by the phone, so that a record sent twice is one",
        ["press"] = "one press of a button", ["reminder_trial.subject"] = "a sign-in, for as long as the trial goes on", ["for_budget_id"] = "a budget", ["sent_changes.sent_by"] = "a sign-in", ["plan_news.actor_subject"] = "a sign-in, for an hour at most",
        ["lumen_answering.conversation_id"] = "a conversation", ["lumen_answering.holder"] = "a number made for an answer", ["lumen_answering.subject"] = "a sign-in",
        ["HeldFiles.Person"] = "a sign-in, for some minutes", ["HeldFiles.Id"] = "a file that's held", ["files_mark.mark"] = "the mark of a file store", ["lumen_drafts.instead"] = "another draft", ["parts.instance"] = "a container", ["setting_trials.id"] = "a trial", ["settings_version.began"] = "a database", ["server_settings_version.began"] = "a database", ["running_parts.instance"] = "a container",
        ["server_setting_values.changed_by"] = "a copy of setting_values.changed_by, which the database keeps in step", ["server_setting_changes.changed_by"] = "the same",
        ["merges.other_id"] = "who is gone by now, and is meant to be", ["merges.by_name"] = "as they were called then", ["merges.by_subject"] = "a sign-in", ["merges.by_issuer"] = "a sign-in's", ["merges.by_object_id"] = "a sign-in's",
        ["access_changes.by_whom"] = "as they were called then", ["access_changes.who"] = "as they were called then", ["sign_ins.linked_by"] = "as they were called then",
        ["feature_choices.subject"] = "what a part looks after: a child's is moved by HouseholdSettings.FollowAsync", ["setting_changes.subject"] = "the same", ["setting_values.subject"] = "the same",
        ["job_ticks.about"] = "a bed, a plant or a planting", ["shopping_send_shares.entry_id"] = "a meal", ["cook_sessions.note_waits_for"] = "a recipe", ["recipe_change_lines.note_id"] = "a note", ["planting_moves.from_bed_id"] = "a bed", ["planting_moves.to_bed_id"] = "a bed",
        ["beds_before_move.area_id"] = "an area", ["plantings_before_move.bed_id"] = "a bed", ["plantings_before_move.support_id"] = "a support",
        ["chore_records.who"] = "as they were called then", ["chores.booked_who"] = "a tradesperson", ["work.person_name"] = "as they were called then",
        ["bill_reminders.what"] = "a bill", ["sent_forms.id"] = "a form that was sent, once for each person", ["changes.record_id"] = "what was changed", ["feed_left_out.payment"] = "a payment", ["feed_turns.claimed_by"] = "a container", ["feed_connections.limited_by"] = "a bank's limit", ["feed_paces.limited_by"] = "a bank's limit",
        ["imports.batch_id"] = "an import", ["imports.group_id"] = "an import", ["start_agains.copy_of"] = "a copy", ["kept_rows.copy_id"] = "a copy, and whom its rows name is found in them", ["kept_tables.copy_id"] = "a copy", ["scenario_changes.subject_name"] = "what a plan is about", ["transactions.settled_by"] = "a payment", ["transactions.settled_for"] = "a budget", ["transactions.transfer_id"] = "a transfer",
        ["scenario_changes.from_account_id"] = "an account", ["scenario_changes.to_account_id"] = "an account", ["scenario_changes.paid_from_account_id"] = "an account", ["scenario_changes.super_account_id"] = "an account", ["scenario_changes.subject_id"] = "what a plan is about",
        // The rest are kept by a sign-in's subject, which goes to whoever is kept.
        ["people.subject"] = "the sign-in itself", ["people.subject_name"] = "a sign-in's", ["sign_ins.subject"] = "the sign-in itself", ["kept_sign_ins.subject"] = "a sign-in",
        ["fill_notices.subject"] = Beside, ["frost_nights.subject"] = Beside, ["sow_notices.subject"] = Beside, ["spray_waits.subject"] = Beside,
        ["absences.created_by"] = "a sign-in", ["coles_sends.sent_by"] = "a sign-in", ["cook_once.said_by"] = "a sign-in", ["meal_entries.created_by"] = "a sign-in", ["meal_votes.voter_subject"] = "a sign-in", ["meal_votes.voter_name"] = "as they were called then",
        ["shopped_weeks.shopped_by"] = "a sign-in", ["shopping_got.by"] = "a sign-in", ["shopping_home.by"] = "a sign-in", ["shopping_sends.by"] = "a sign-in", ["shopping_starts.by"] = "a sign-in", ["shopping_starts.undone_by"] = "a sign-in",
        ["ChatConversations.CreatedByUserId"] = "a sign-in", ["ChatConversations.CreatedByName"] = "as they were called then", ["ChatMessages.DraftConfirmedBy"] = "as they were called then",
        ["week_changes.changed_by"] = "Mise's, a sign-in; Prospera's is one of its own people",
    };

    /// <summary>Prospera's own people, kept by id without a foreign key. Two of them are never made one, so these never move (ADR-0014, step 6).</summary>
    private static readonly HashSet<string> Apart =
    [
        "assistant_calls.person_id", "assistant_calls.person_name", "changes.person_id", "changes.person_name", "imports.created_by", "imports.removed_by", "scenario_change_owners.person_id", "scenario_changes.person_id", "sent_forms.person_id",
        "share_reports.created_by", "share_reports.removed_by", "start_agains.by_issuer", "start_agains.by_name", "start_agains.by_subject",
    ];

    [Fact]
    public void Whatever_names_somebody_is_seen_to_when_two_are_made_one()
    {
        var (unknown, used) = (new List<string>(), new HashSet<string>());
        foreach (var db in Contexts())
        {
            Assert.True(SeenTo.TryGetValue(db.GetType(), out var naming), $"{db.GetType().Name} is new: say here what in it names somebody.");
            var seen = naming(db).Select(c => c.ToString()).ToHashSet(StringComparer.Ordinal);
            foreach (var (type, column) in db.Model.GetEntityTypes().SelectMany(t => t.GetProperties().Select(p => (t, p))).Where(c => c.p.Name != HomesApart.Property && CouldName(c.t, c.p)))
            {
                var name = $"{type.GetTableName()}.{column.GetColumnName()}";
                if (seen.Contains(name)) continue;
                var known = Others.ContainsKey(name) ? name : Others.ContainsKey(column.GetColumnName()) ? column.GetColumnName() : Apart.Contains(name) && db is Prospera.Server.Data.ProsperaDbContext ? name : null;
                if (known is null) unknown.Add($"{db.GetType().Name}: {name}");
                else used.Add(known);
            }
        }

        Assert.Empty(unknown.Distinct());
        // One that's gone comes off the list.
        Assert.Empty(Others.Keys.Concat(Apart).Except(used));
    }

    /// <summary>A unique index that holds for some rows only can't be settled by the model: what's to be done where both have one is written out.</summary>
    [Fact]
    public void Where_there_is_one_of_a_kind_for_each_person_it_is_said_which_stays()
    {
        var some = Contexts().SelectMany(db => SeenTo[db.GetType()](db)).SelectMany(c => c.Type.GetIndexes().Where(i => i.IsUnique && i.GetFilter() is not null && i.Properties.Contains(c.Column)).Select(i => i.GetDatabaseName())).Order(StringComparer.Ordinal);
        Assert.Equal(["ux_cook_help_messages_asking", "ux_cook_help_photos_waiting"], some);
    }

    /// <summary>In Foyer's own tables each goes one way: with the sign-in, with what they chose, as each person's own, or to whoever is kept.</summary>
    [Fact]
    public void Each_of_Foyers_own_goes_one_way()
    {
        using var db = Contexts().OfType<HomeDbContext>().Single();
        var elsewhere = SignIns.GoWithIt.Concat(SignIns.StayWithThePerson).Concat(SignIns.GoAsSettings).Concat(HouseholdSettings.ChangedBy).ToHashSet();
        Assert.Equal(db.PersonColumns<PersonEntity>().Where(c => !elsewhere.Contains(c.Type.ClrType)).Select(c => c.ToString()), SignIns.SaysWho(db).Select(c => c.ToString()));
        Assert.Equal(["moves.planned_by", "moves.switched_by", "moves.taken_back_by", "moving_jobs.added_by", "moving_jobs.done_by", "moving_jobs.person_id", "setup_steps.person_id", "weather_place.set_by"], SignIns.SaysWho(db).Select(c => c.ToString()));
    }

    /// <summary>A uuid that isn't a row's own or a foreign key to something else, or text by the name of somebody.</summary>
    private static bool CouldName(IEntityType type, IProperty column)
    {
        if (column.GetColumnType() is "uuid" or "uuid[]") return !(column.IsPrimaryKey() && column.Name == "Id" && type.FindPrimaryKey()!.Properties.Count == 1) && !column.GetContainingForeignKeys().Any(k => !IsPerson(k.PrincipalEntityType));
        return column.ClrType == typeof(string) && Somebody().IsMatch(column.GetColumnName());
    }

    private static bool IsPerson(IEntityType type) => type.GetTableName() == "people";

    /// <summary>Every one of every part Foyer comes with.</summary>
    private static List<DbContext> Contexts()
    {
        var all = Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Where(f => File.Exists(Path.ChangeExtension(f, ".pdb"))).Select(f => System.Reflection.Assembly.Load(Path.GetFileNameWithoutExtension(f)))
            .SelectMany(a => a.GetTypes()).Where(t => t.IsSubclassOf(typeof(DbContext)) && !t.IsAbstract && t.Assembly != typeof(PersonColumnsTests).Assembly).ToList();
        Assert.Equal(SeenTo.Keys.Select(t => t.Name).Order(), all.Select(t => t.Name).Order());
        return [.. all.Select(t => (DbContext)Activator.CreateInstance(t, ((DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(t))!).UseNpgsql("Host=nowhere").Options)!)];
    }

    [GeneratedRegex(@"(^|_)(by|who|whom|person|people|subject|voter|cook|eater)(_|$)|By[A-Z]|By$|Person|Subject")]
    private static partial Regex Somebody();
}
