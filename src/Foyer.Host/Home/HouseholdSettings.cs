using System.Linq.Expressions;
using Foyer.Host.Data;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>Foyer's own.</summary>
internal static class HomeSettings
{
    public const string AssistantsOn = "Assistants:On";

    /// <summary>The home's, and anyone's own. Ask <see cref="IZones"/>: someone who hasn't chosen goes by where their browser is.</summary>
    public static Setting<string> TimeZone { get; } =
        Setting.Zone("home.time_zone", "Home:TimeZone", "Time zone", "When a day starts here, and what time things are due.", "Australia/Brisbane") with { Lowest = SettingLevel.Person, Children = true, Guests = true, Group = "Clock and dates", Everyday = true };

    /// <summary>How far the calendar's list goes.</summary>
    public static Setting<int> CalendarDays { get; } =
        Setting.Number("home.calendar_days", "Home:CalendarDays", "Calendar: days in the list", "How many the list shows at once. A week and a month are always whole.", 7, 1, 31)
            with { Lowest = SettingLevel.Person, Children = true, Guests = true, Measure = "days", Group = "Calendar and weather" };

    public static Setting<int> WeatherHours { get; } =
        Setting.Number("home.weather_hours_shown", "Home:WeatherHoursShown", "Weather: hours shown", "How far ahead the hour by hour table goes.", 48, 12, 72) with { Measure = "hours", Group = "Calendar and weather" };

    /// <summary>As many as are fetched, at most.</summary>
    public static Setting<int> WeatherDays { get; } =
        Setting.Number("home.weather_days_shown", "Home:WeatherDaysShown", "Weather: days shown", "Today is one of them.", 7, 3, 8) with { Measure = "days", Group = "Calendar and weather" };

    public static Setting<int> ClearedFor { get; } =
        Setting.Number("home.cleared_for", "Home:ClearedFor", "Cleared from Needs a look", "What someone clears comes back after this long, if it still needs a look.", 60, 7, 365) with { Measure = "days", Group = "Needs a look" };

    /// <summary>Whether Home says what's next in setup. Setup itself is always in an adult's menu.</summary>
    public static Setting<bool> SetupShown { get; } =
        Setting.Flag("home.setup_shown", "Home:SetupShown", "Setup on Home", "While something in setup is still to do, Home says what's next. Adults only.", on: true) with { Group = "Needs a look" };

    /// <summary>Foyer can't see a backup, so it goes by somebody's word, and that wears out.</summary>
    public static Setting<int> BackupsAsked { get; } =
        Setting.Number("home.backups_asked", "Home:BackupsAsked", "Backups: ask again after", "Setup asks whoever runs Foyer once more whether there are backups.", 365, 30, 730) with { Measure = "days", Group = "Needs a look" };

    public static Setting<int> TakeBackMove { get; } =
        Setting.Number("home.move_take_back", "Home:MoveTakeBack", "Moving home: how long it can be taken back", "After you've changed over to a new home, either adult can put it all back for this long.", 14, 1, 60) with { Measure = "days", Group = "Moving home" };

    /// <summary>The jobs of a move on someone's own calendar, under the switch for the move itself.</summary>
    public static Setting<bool> MovingJobsOnCalendar { get; } =
        Setting.Flag("home.calendar_moving_jobs", null, "Calendar: jobs for a move", "On the day each is for, until the next move.", on: true) with { Highest = SettingLevel.Person, Lowest = SettingLevel.Person, Group = "Calendar" };

    /// <summary>What's offered first when an assistant asks, in hours; "0" is until it's taken back.</summary>
    public static Setting<string> AssistantGrant { get; } =
        Setting.Choice("home.assistant_grant", "Home:AssistantGrant", "Assistants: how long to offer first", "What's chosen to begin with when one asks to use a part. You can always choose another.", "720", [("1", "an hour"), ("24", "a day"), ("720", "30 days"), ("0", "until I take it back")])
            with { Lowest = SettingLevel.Person, Group = "Assistants" };

    public static Setting<bool> Assistants { get; } =
        Setting.Flag("home.assistants", AssistantsOn, "Assistants", "Off, none can connect or do anything. What each was allowed is kept for when it's back on.", on: true) with { Group = "Assistants", Everyday = true };

    /// <summary>Anyone's own, and nobody's for them all: what a person shares of their calendars is theirs to say.</summary>
    public static Setting<string> NewCalendarSharing { get; } =
        Setting.Choice("home.calendar_sharing", null, "Calendar: what the family sees of one you connect", "What a calendar of yours starts as. Those already here stay as they are.", "busy",
                [("everything", "Everything"), ("busy", "Only when I'm busy"), ("nothing", "Nothing")])
            with { Highest = SettingLevel.Person, Lowest = SettingLevel.Person, Children = true, Group = "Calendar and weather" };

    public static IReadOnlyList<Setting> All { get; } =
    [
        TimeZone,
        CalendarDays,
        NewCalendarSharing,
        WeatherHours,
        WeatherDays,
        ClearedFor,
        SetupShown,
        BackupsAsked,
        TakeBackMove,
        MovingJobsOnCalendar,
        AssistantGrant,
        .. Notifications.QuietHours.All,
        HouseWeeks.Setting,
        .. HouseSettings.All,
        Assistants,
        .. Lumen.LumenSettings.Ours,
        .. Infrastructure.RequestLimits.All,
        Notifications.PagesSent.AnHour,
        .. ServerSettings.All,
    ];
}

/// <summary>What the household has chosen, over whatever the container was started with. Only settings a part declares, by the keys it gives.</summary>
internal sealed class LiveSettings : ConfigurationProvider, IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

    public void Apply(Dictionary<string, string?> chosen)
    {
        if (chosen.Count == Data.Count && chosen.All(c => Data.TryGetValue(c.Key, out var now) && now == c.Value)) return;
        Data = chosen;
        OnReload();
    }
}

/// <summary>What's kept of the home's own choice. <paramref name="Usual"/> is what holds while there's none; null while the part hasn't started with this version.</summary>
internal sealed record SettingRow(string? Value, string? Usual, string? ChangedBy, DateTimeOffset? ChangedAt);

/// <summary>What was chosen for one of what a part looks after.</summary>
internal sealed record SubjectRow(string Value, string? ChangedBy, DateTimeOffset? ChangedAt);

/// <summary>One change to make: what a level is to say, from what it says now.</summary>
internal sealed record SettingChange(string Setting, From At, Func<Said, Said> To, Guid? Person = null, string Subject = "")
{
    public static SettingChange Value(string setting, From at, string? value, Guid? person = null, string subject = "") => new(setting, at, s => s with { Value = value }, person, subject);
}

/// <summary>A change that isn't allowed, in words for whoever asked for it.</summary>
internal class SettingRefusedException(string message) : Exception(message);

/// <summary>A change that isn't theirs to make.</summary>
internal sealed class SettingNotTheirsException(string title) : SettingRefusedException($"{SettingRefusal.Named(title)} isn't yours to change.");

/// <summary>What whoever runs Foyer said of a setting, who last did, and whether it's only being tried.</summary>
internal sealed record PlatformRow(Said Says, string? ChangedBy, DateTimeOffset? ChangedAt);

/// <param name="Before">What it goes back to when it isn't kept; null for what's usual.</param>
internal sealed record SettingTrial(Guid Id, string? Before, DateTimeOffset Until);

/// <summary>
/// Reads and writes <c>home.setting_values</c> (ADR-0019), and keeps <see cref="SettingsReader"/> in step with it, and this container's configuration for as long as code still reads that. Every change moves
/// <c>home.settings_version</c> in its own transaction: that one row is what every container looks at, and what makes writers take turns. What the server's files and whoever runs Foyer say is read from
/// <c>home.server_setting_values</c>, which the database copies it to (<see cref="ServerSettingValueEntity"/>).
/// </summary>
internal sealed partial class HouseholdSettings(IServiceScopeFactory scopes, ModuleSet modules, IConfiguration configuration, LiveSettings live, SettingsReader reader, Services.ServiceStore outside, TimeProvider clock, ILogger<HouseholdSettings> log)
{
    private static readonly AsyncLocal<bool> Reading = new();
    /// <summary>Held while a home's are read: of two that find them gone one reads them.</summary>
    private readonly OneAtATime turns = new();
    private const string Turn = "home.settings";

    /// <summary>The home Foyer started in. Code that still reads configuration reads that one's, as configuration is one for the whole container.</summary>
    private Guid first;

    /// <summary>How long a <see cref="Setting.Risky"/> change is tried for.</summary>
    public static readonly TimeSpan TriedFor = TimeSpan.FromMinutes(10);

    /// <summary>Until it's in use in every container, a page that loads shows nothing. One that nobody was using takes it up before it shows one.</summary>
    private TimeSpan InUseAfter => reader.Get(ServerSettings.SettingsLook) + TimeSpan.FromSeconds(3);

    /// <summary>
    /// Begins: what the server's files say of the parts here is written down for the other containers, what an older version was told is taken up, and what's chosen is in memory before anything is answered.
    /// </summary>
    public async Task BeginAsync(CancellationToken ct)
    {
        first = CurrentHome.Id;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var version = await NextAsync(db, ct);
            var now = new KeptSettings(await RowsAsync(db, _ => true, ct), new Dictionary<string, Guid>());
            var moved = false;
            foreach (var setting in modules.Settings.Where(s => IsOurs(s.Part)).Select(s => s.Setting))
            {
                var said = reader.Files(setting.Id, KeptSettings.Nothing) ?? new();
                // The files can't say what one without a key is, only that it's fixed; there's a row for that and for when it no longer is.
                if ((now.Says(setting.Id, From.Files) ?? (setting.Key is null ? new() : null)) == said) continue;
                await KeepAsync(db, new(setting.Id, From.Files, null, "", said), version, null, null, ct);
                moved = true;
            }

            // One that kept Foyer from answering goes back though nobody could wait for it.
            moved |= await LapseAsync(db, version, ct);
            moved |= (await TakeUpOldAsync(db, now, version, ct)).Count > 0;
            if (moved) await transaction.CommitAsync(ct);
        }

        if (modules.IsFront && ServersOwn.Named(configuration, "Foyer:Fixed").Where(id => reader.Find(id) is null).ToList() is { Count: > 0 } unknown)
        {
            log.LogWarning("Foyer:Fixed names {Unknown}, and there's no such setting. Nothing is fixed by that", string.Join(", ", unknown));
        }

        if (reader.Ignoring) log.LogWarning("{Key} is set: Foyer started on what's built in and the server's files. What was chosen on its pages is kept and isn't used, but for what was turned off", SettingsReader.IgnoreKey);
        if (SettingsReader.Ignores(configuration[SettingsReader.IgnoreKey]) is null) log.LogWarning("{Key} is neither true nor false, so it's passed over: Foyer started with what was chosen on its pages", SettingsReader.IgnoreKey);
        await TakeUpAsync(ct);
        // From here on nobody is told what's usual for want of knowing what was chosen.
        reader.Missing = () => Reading.Value ? reader.Mine : Task.Run(() => TakeUpAsync(nothingYet: true, CancellationToken.None)).GetAwaiter().GetResult();
        // Last, so that nothing given to the container is over it.
        ((IConfigurationBuilder)configuration).Add(live);
        ((IConfigurationBuilder)configuration).Add(outside.Overlay);
    }

    /// <summary>Takes up what the old places say that isn't kept here: what an older version was told.</summary>
    private async Task<List<KeptSetting>> TakeUpOldAsync(HomeDbContext db, KeptSettings now, long version, CancellationToken ct)
    {
        var taken = new List<KeptSetting>();
        foreach (var old in OldPlaces.Differences(await OldPlaces.ReadAsync(db, ct), now, reader))
        {
            var before = now.Says(old.Setting, old.At, old.Person, old.Subject) ?? new();
            var row = new KeptSetting(old.Setting, old.At, old.Person, old.Subject, before with { Value = old.Value });
            await KeepAsync(db, row, version, old.By, old.When, ct);
            await NoteAsync(db, row, before.Value, old.By, old.When ?? clock.GetUtcNow(), ct);
            taken.Add(row);
        }

        return taken;
    }

    /// <summary>Takes up what has changed since last time, here or in another container, one of an older version too. When nothing has, that's one short question.</summary>
    public Task TakeUpAsync(CancellationToken ct) => TakeUpAsync(nothingYet: false, ct);

    /// <summary>A database that doesn't answer keeps nobody waiting longer than this when something is known.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// What a request begins with: this home's settings are here, and no older than they'd be in any other container. While <see cref="SettingsWatch"/> looks for it that's nothing to do. Without the database, what was
    /// last read holds.
    /// </summary>
    public async Task KnowAsync(CancellationToken ct)
    {
        if (reader.Missing is null) return;
        var mine = reader.Mine;
        if (mine.Kept == KeptSettings.Nothing)
        {
            await TakeUpAsync(nothingYet: true, ct);
            return;
        }

        if (clock.GetElapsedTime(mine.LookedAt) < InUseAfter) return;
        var came = clock.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        try
        {
            // Whoever comes while somebody looks waits for the same answer, and doesn't ask again.
            await TakeUpAsync(nothingYet: false, limit.Token, came);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Couldn't read a home's settings. The last known hold.");
            // Nobody else waits for it until it's time to look again.
            reader.TakeUpAll(reader.Mine with { LookedAt = clock.GetTimestamp() });
        }
    }

    /// <param name="nothingYet">Only when nobody else read them meanwhile.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="came">Only when nobody else has begun to look since then.</param>
    private async Task<HomesSettings> TakeUpAsync(bool nothingYet, CancellationToken ct, long came = long.MaxValue)
    {
        using (await turns.WaitAsync(Turn, ct))
        {
            Reading.Value = true;
            if (nothingYet && reader.Mine is var there && there.Kept != KeptSettings.Nothing) return there;
            if (reader.Mine.LookedAt >= came) return reader.Mine;
            var (mine, news) = await LookAsync(reader.Mine with { LookedAt = clock.GetTimestamp() }, ct);
            if (news is null) return mine;
            // Written with the version held, as every change is, and looked at again there: another container may have been first.
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var version = await NextAsync(db, ct);
                var now = new KeptSettings(await RowsAsync(db, _ => true, ct), new Dictionary<string, Guid>());
                var back = mine.Lapsed && await LapseAsync(db, version, ct);
                if ((await TakeUpOldAsync(db, now, version, ct)).Count > 0 || back) await transaction.CommitAsync(ct);
            }

            return (await LookAsync(mine with { Olds = news }, ct)).Now;
        }
    }

    /// <summary>Puts back what was only being tried and wasn't kept in time.</summary>
    private async Task<bool> LapseAsync(HomeDbContext db, long version, CancellationToken ct)
    {
        // Every trial begins, is kept and ends with the version held, so these are all that go.
        var over = await db.Set<SettingTrialEntity>().AsNoTracking().Where(t => t.Until <= DateTimeOffset.UtcNow).ToListAsync(ct);
        if (over.Count == 0) return false;
        var ids = over.Select(t => t.Id).ToList();
        await db.Set<SettingTrialEntity>().Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync(ct);
        foreach (var (setting, before) in over.Select(t => (t.Setting, t.ValueBefore)))
        {
            var tried = (await RowsAsync(db, v => v.Setting == setting && v.Level == (short)From.Platform, ct)).FirstOrDefault()?.Says.Value;
            var row = new KeptSetting(setting, From.Platform, null, "", new(before));
            await KeepAsync(db, row, version, null, clock.GetUtcNow(), ct);
            await NoteAsync(db, row, tried, null, clock.GetUtcNow(), ct);
            log.LogInformation("{Setting} was tried and not kept, so it's as it was", setting);
        }

        return true;
    }

    /// <returns>What's so now, which is then taken up already. And null, or when the old places say something else than what's kept or a trial is over, what marks the old places as they were then.</returns>
    private async Task<(HomesSettings Now, string? News)> LookAsync(HomesSettings mine, CancellationToken ct)
    {
        // Of one moment, or a change between two questions would be missed for good.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        // One question, asked every few seconds. Each of the others in a mark of its own: a different one, and somebody changed something there.
        var now = await db.Set<SettingsVersionEntity>().Select(v => new
        {
            v.Version, v.Began, Servers = db.Set<ServerSettingsVersionEntity>().Select(s => s.Version).SingleOrDefault(), ServersBegan = db.Set<ServerSettingsVersionEntity>().Select(s => s.Began).SingleOrDefault(),
            SignIns = db.People.Where(p => p.Subject != null).GroupBy(_ => 1).Select(all => HomeDbContext.Md5(string.Join(",", all.OrderBy(p => p.Id).Select(p => p.Id.ToString() + p.Subject)))).SingleOrDefault(),
            Models = db.Set<SettingEntity>().Where(s => s.Id.StartsWith(Models.ModelChoices.Choice) || s.Id.StartsWith(Models.ModelChoices.Agreement)).GroupBy(_ => 1)
                .Select(all => HomeDbContext.Md5(string.Join(",", all.OrderBy(s => s.Id).Select(s => s.Id + "=" + s.Value)))).SingleOrDefault(),
            OldSettings = db.Set<SettingEntity>().GroupBy(_ => 1).Select(all => HomeDbContext.Md5(string.Join(",", all.OrderBy(s => s.Id).Select(s => s.Id + (s.Value == null ? "" : "=" + s.Value))))).SingleOrDefault(),
            OldFeatures = db.Set<FeatureChoiceEntity>().GroupBy(_ => 1).Select(all => HomeDbContext.Md5(string.Join(",", all.OrderBy(f => f.Feature).ThenBy(f => f.Subject).Select(f => f.Feature + "=" + f.Subject + (f.On ? "=t" : "=f"))))).SingleOrDefault(),
            OldNotifications = db.NotificationChoices.GroupBy(_ => 1).Select(all => HomeDbContext.Md5(string.Join(",", all.OrderBy(n => n.PersonId).ThenBy(n => n.Kind)
                .Select(n => n.PersonId.ToString() + n.Kind + (n.Enabled ? "t" : "f") + (n.LeadDays == null ? "" : "=" + n.LeadDays) + (n.LeadTime == null ? "" : "=" + n.LeadTime))))).SingleOrDefault(),
            OldZones = db.People.Where(p => p.TimeZone != null).GroupBy(_ => 1).Select(all => HomeDbContext.Md5(string.Join(",", all.OrderBy(p => p.Id).Select(p => p.Id.ToString() + p.TimeZone)))).SingleOrDefault(),
            Lapsed = db.Set<SettingTrialEntity>().Any(t => t.Until <= DateTimeOffset.UtcNow),
        }).SingleOrDefaultAsync(ct);
        mine = mine with { Lapsed = now?.Lapsed ?? mine.Lapsed };
        var (mark, signIns, chosen) = (now is null ? default : new SettingsMark(now.Version, now.Began, now.Servers, now.ServersBegan), now?.SignIns ?? "", now?.Models ?? "");
        var old = $"{now?.OldSettings}/{now?.OldFeatures}/{now?.OldNotifications}/{now?.OldZones}";
        var before = mine.Kept;
        // Looked at by itself, not by the version: an agreement taken back in a container of an older version counts here at once too.
        // Read with the rest and taken up with it, so the choices are never newer than the gateway they were made for.
        var chosenRows = chosen != mine.Choices ? await ModelRowsAsync(db, ct) : null;

        if (before == KeptSettings.Nothing || before.Mark != mark || signIns != mine.People)
        {
            // Read first: a version is noted as taken up only once all that came with it has been, so a read that fails or is given up on is made again.
            var laid = await outside.ReadAsync(db, ct);
            var known = before.People;
            if (signIns != mine.People)
            {
                known = await db.People.Where(p => p.Subject != null).ToDictionaryAsync(p => p.Subject!, p => p.Id, StringComparer.Ordinal, ct);
            }

            // Each counts for itself, so what's new is after the one for a home's rows and after the other for the installation's.
            var (goesOn, home, servers) = (before.GoesOnTo(mark), before.Mark.Home, before.Mark.Servers);
            var changed = await RowsAsync(db, v => !goesOn || v.Version > (v.Level >= (short)From.Household ? home : servers), ct);
            // While the gateway changes under them, only what's chosen and agreed to both before and after holds: no old yes for the new one, and no new one for the old.
            mine = mine with { Kept = goesOn ? before.With(changed, known, mark) : new(changed, known, mark), People = signIns, Models = chosenRows is null ? mine.Models : Models.ModelChoices.Narrow(mine.Models, chosenRows) };
            reader.TakeUpAll(mine);
            if (CurrentHome.Id == first) live.Apply(InConfiguration(mine.Kept));
            outside.Overlay.Apply(laid);
        }

        if (chosenRows is not null) mine = mine with { Models = chosenRows, Choices = chosen };
        // An older version knows only the one home, so only what's said there can be news from it. For any other home the old places are empty, and would seem to say that everything was taken back.
        var ours = CurrentHome.Id == first;
        // One moment for both, and a change here is written to both at once, so any difference is an older version's.
        var news = ours && (mine.Lapsed || (old != mine.Olds && OldPlaces.Differences(await OldPlaces.ReadAsync(db, ct), mine.Kept, reader).Count > 0));
        if (ours && !news) mine = mine with { Olds = old };
        reader.TakeUpAll(mine);
        return (mine, news ? old : null);
    }

    /// <summary>
    /// The home's values by the keys code still reads. Always said, so that it reads just what the page shows, and not something the container was given that it can't be. What isn't known is left out: a
    /// part's own that hasn't started with this version.
    /// </summary>
    /// <param name="kept">As just read, and not looked for again: the memory may have no room for it.</param>
    private Dictionary<string, string?> InConfiguration(KeptSettings kept)
    {
        var all = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (part, setting) in modules.Settings)
        {
            if (setting.Key is not { } key) continue;
            var worked = reader.Work(setting, kept);
            if (IsOurs(part) || worked.Of > From.Followed || reader.Files(setting.Id) is not null) all[key] = setting.InConfiguration(worked.Value);
        }

        return all;
    }

    /// <summary>What's kept of the home's own, for the pages that show who changed it: with what's usual, once its part has started with this version.</summary>
    public async Task<IReadOnlyDictionary<string, SettingRow>> RowsAsync(CancellationToken ct)
    {
        // What another container has just kept, too, or a part that has just started would be said not to have.
        await TakeUpAsync(ct);
        var said = new Dictionary<string, SettingRow>(StringComparer.Ordinal);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        foreach (var v in await SaidAsync(db, v => v.Level == (short)From.Household, ct)) said[v.Setting] = new(v.Value, null, v.By, v.At);
        foreach (var setting in modules.Settings.Select(s => s.Setting))
        {
            if (HasStarted(reader, setting)) said[setting.Id] = (said.GetValueOrDefault(setting.Id) ?? new(null, null, null, null)) with { Usual = UsualOf(setting) };
        }

        return said;
    }

    /// <summary>Whether its part has started with this version, by what that wrote down of its files. One without a key is in no file, so nothing is written down for it and it's taken as started.</summary>
    internal static bool HasStarted(SettingsReader reader, Setting setting) => setting.Key is null || reader.Files(setting.Id) is not null;

    /// <summary>What it is while the home hasn't chosen.</summary>
    private string UsualOf(Setting setting) => reader.Work(setting, Whom.Platform).Value;

    /// <summary>What's said by whoever runs Foyer, by setting, and what of it is only being tried.</summary>
    public async Task<(IReadOnlyDictionary<string, PlatformRow> Said, IReadOnlyDictionary<string, SettingTrial> Trials)> PlatformAsync(CancellationToken ct)
    {
        await TakeUpAsync(ct);
        var (said, trials) = (new Dictionary<string, PlatformRow>(StringComparer.Ordinal), new Dictionary<string, SettingTrial>(StringComparer.Ordinal));
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        // One that's being tried has a row for what was said.
        var rows = await (from v in db.Set<ServerSettingValueEntity>()
                          where v.Level == (short)From.Platform
                          select new { v.Setting, By = db.People.Where(p => p.Id == v.ChangedBy).Select(p => p.Name).FirstOrDefault(), v.ChangedAt, Trial = db.Set<SettingTrialEntity>().FirstOrDefault(t => t.Setting == v.Setting) }).AsNoTracking().ToListAsync(ct);
        foreach (var v in rows)
        {
            said[v.Setting] = new(reader.Kept.Says(v.Setting, From.Platform) ?? new(), v.By, v.ChangedAt);
            if (v.Trial is { } trial) trials[v.Setting] = new(trial.Id, trial.ValueBefore, trial.Until);
        }

        return (said, trials);
    }

    /// <summary>Says something of a setting for all of Foyer, in place of whatever was said.</summary>
    /// <param name="seen">What the page it came from showed as said; null when that doesn't matter.</param>
    public Task SayAsync(Setting setting, Said says, Said? seen, Asker who, CancellationToken ct) =>
        WriteAsync([new(setting.Id, From.Platform, now => seen is null || seen == now ? says : throw new SettingRefusedException($"{SettingRefusal.Named(setting)} was changed since that page was opened, so nothing was changed. This is how it is now."))], who, ct);

    /// <summary>Keeps a change that was being tried.</summary>
    /// <param name="trial">Which: only a page loaded since that change knows.</param>
    public async Task KeepTrialAsync(Setting setting, Guid trial, Asker who, CancellationToken ct)
    {
        if (!SettingRules.MaySet(setting, From.Platform, who, limits: true)) throw new SettingNotTheirsException(setting.Title);
        // It isn't in use, so nobody can have seen that it works.
        if (reader.Ignoring) throw new SettingRefusedException("Foyer was started without what's chosen on its pages, so nothing can be kept here until it's started as usual.");
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Held as every change holds it, so it can't lapse meanwhile. Nothing in force changes.
        await NextAsync(db, ct);
        // Containers that were to look less often until just now may not have looked yet.
        var (look, usual, longer) = (ServerSettings.SettingsLook.Id, InUseAfter, ServerSettings.ShownEverywhere);
        var tried = await db.Set<SettingTrialEntity>().Where(t => t.Setting == setting.Id && t.Until > DateTimeOffset.UtcNow)
            .Select(t => new { t.Id, New = t.Since > DateTimeOffset.UtcNow - (db.Set<ServerSettingChangeEntity>().Any(c => c.Setting == look && c.At > DateTimeOffset.UtcNow - longer) ? longer : usual) }).FirstOrDefaultAsync(ct);
        if (tried?.Id != trial) throw new SettingRefusedException($"That change to {SettingRefusal.Named(setting)} is over: it went back, or was changed again. Nothing was kept.");
        if (tried.New) throw new SettingRefusedException($"{SettingRefusal.Named(setting)} has only just changed. Look round first, then keep it.");
        await db.Set<SettingTrialEntity>().Where(t => t.Setting == setting.Id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Begins a trial, or goes on with one: however often it's changed meanwhile, it's what was there before the first that it goes back to.</summary>
    private static async Task TryAsync(HomeDbContext db, string setting, string? before, string? after, CancellationToken ct)
    {
        // Its times are the database's, as containers' own may differ.
        await db.InsertMissingAsync(new SettingTrialEntity { Setting = setting, ValueBefore = before }, ct);
        await db.Set<SettingTrialEntity>().Where(t => t.Setting == setting)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.Id, Guid.NewGuid()).SetProperty(x => x.Since, _ => DateTimeOffset.UtcNow).SetProperty(x => x.Until, _ => DateTimeOffset.UtcNow + TriedFor), ct);
        // Back to what it was, there's nothing to try.
        await db.Set<SettingTrialEntity>().Where(t => t.Setting == setting && t.ValueBefore == after).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyDictionary<(string Setting, string Subject), SubjectRow>> SubjectRowsAsync(CancellationToken ct)
    {
        var rows = new Dictionary<(string, string), SubjectRow>();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        foreach (var v in await SaidAsync(db, v => v.Level == (short)From.Subject && v.Value != null, ct)) rows[(v.Setting, v.Subject)] = new(v.Value!, v.By, v.At);
        return rows;
    }

    /// <summary>Keeps what's chosen for one subject, the home's own answer too: it's to hold for this one if the home's is changed. Null, and it follows the household again.</summary>
    public Task ChooseAsync(Setting setting, string subject, string? value, Asker who, CancellationToken ct) =>
        WriteAsync([SettingChange.Value(setting.Id, From.Subject, value, subject: subject)], who, ct);

    /// <summary>Keeps the home's choice. One that's what is usual isn't kept, nor is none (null), so the setting follows its part again.</summary>
    public Task ChooseAsync(Setting setting, string? value, Asker who, CancellationToken ct) =>
        // Off is said out loud while what's stored is ignored, or what's stored would have it on again afterwards.
        WriteAsync([SettingChange.Value(setting.Id, From.Household, value == UsualOf(setting) && !reader.Ignoring ? null : value)], who, ct);

    /// <summary>Takes back the home's choice, if it's still the one that was seen. Looked at with the version held, so nothing newer slips in between.</summary>
    /// <param name="seen">Null when it doesn't matter what it was.</param>
    /// <param name="subject">Whose, or null for the home's.</param>
    public Task PutBackAsync(Setting setting, string? seen, Asker who, CancellationToken ct, string? subject = null)
    {
        // An order as they were shown it, which may name fewer (OrderSeen).
        return WriteAsync([new(setting.Id, subject is null ? From.Household : From.Subject, said => seen is null || said.Value is null || said.Value == seen || Shown(said.Value) == seen ? said with { Value = null }
            : throw new SettingRefusedException($"{SettingRefusal.Named(setting)} was changed to {SettingWords.Of(setting, Shown(said.Value))} since that page was opened, so it wasn't put back."), null, subject ?? "")], who, ct);

        string Shown(string value) => setting.Kind == SettingKind.Order ? setting.Read(value) ?? "" : value;
    }

    /// <summary>Everything chosen for a subject that's gone, features this version no longer has among them.</summary>
    public async Task ForgetAsync(string part, string subject, CancellationToken ct)
    {
        List<string> gone;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var its = part + ".";
            gone = await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Set<SettingValueEntity>().Where(v => v.Level == (short)From.Subject && v.Subject == subject && v.Setting.StartsWith(its)).Select(v => v.Setting).ToListAsync(ct);
        }

        await WriteAsync([.. gone.Select(id => new SettingChange(id, From.Subject, _ => new(), null, subject))], null, ct);
    }

    /// <summary>
    /// Makes changes, all of them or none, writes each in the history, and takes them up here at once. Whether each is theirs to make and can be kept is looked at here, against what the levels above say now. One that
    /// changes nothing leaves nothing.
    /// </summary>
    /// <param name="who">Null for Foyer itself, which only takes away what was chosen for something that's gone.</param>
    /// <exception cref="SettingNotTheirsException">One isn't theirs to change.</exception>
    /// <exception cref="SettingRefusedException">One can't be kept there.</exception>
    public async Task WriteAsync(IReadOnlyList<SettingChange> changes, Asker? who, CancellationToken ct)
    {
        if (changes.Count == 0) return;
        var changed = new List<KeptSetting>();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var (version, at) = (await NextAsync(db, ct), clock.GetUtcNow());
            // What an older version was told since the last look comes first, or writing to its tables below would undo it unseen.
            changed.AddRange(await TakeUpOldAsync(db, new(await RowsAsync(db, _ => true, ct), new Dictionary<string, Guid>()), version, ct));
            var said = new List<KeptSetting>();
            foreach (var change in changes)
            {
                var levels = await RowsAsync(db, v => v.Setting == change.Setting && (v.PersonId == null || v.PersonId == change.Person) && (v.Subject == "" || v.Subject == change.Subject), ct);
                var row = levels.FirstOrDefault(r => r.At == change.At && r.Person == change.Person && r.Subject == change.Subject) ?? new(change.Setting, change.At, change.Person, change.Subject, new());
                var after = change.To(row.Says);
                if (who is not null) await CheckAsync(db, change, who, limits: change.At == From.Platform || after.Value == row.Says.Value && after != row.Says, ct);
                if (after == row.Says)
                {
                    said.Add(row);
                    continue;
                }

                var setting = reader.Find(change.Setting);
                // Turning something off is all that can be seen to work meanwhile.
                if (reader.Ignoring && who is not null && change.At < From.Person && !(setting is not null && SettingRules.IsOff(setting, after.Value) && after with { Value = null, Locked = false } == row.Says with { Value = null, Locked = false }))
                {
                    throw new SettingRefusedException("Foyer was started without what's chosen on its pages, so until it's started as usual things can only be turned off here.");
                }

                if (setting is not null && who is not null && SettingRules.Unfit(setting, change.At, after) is { } unfit) throw new SettingRefusedException(unfit);
                if (after.Value is { } value)
                {
                    if (setting is null) throw new SettingRefusedException("There's no such setting.");
                    // What isn't in force meanwhile keeps nobody from turning something off: fixed on, it's on again when Foyer is started as usual, and off until then.
                    var above = levels.Where(r => r.At < change.At).Select(r => (r.At, Says: reader.Ignoring ? SettingRules.OnlyOff(setting, r.Says) : r.Says)).Where(r => r.Says is not null).ToDictionary(r => r.At, r => r.Says!);
                    if (reader.Files(setting.Id) is { } files) above[From.Files] = files;
                    above[change.At] = after;
                    if (SettingRules.Refusal(setting, change.At, value, above) is { } no) throw new SettingRefusedException(no);
                    after = after with { Value = setting.Read(value) };
                }

                var before = row.Says.Value;
                row = row with { Says = after };
                await KeepAsync(db, row, version, who?.Id, at, ct);
                await NoteAsync(db, row, before, who?.Id, at, ct);
                if (setting is { Risky: true } && change.At == From.Platform) await TryAsync(db, setting.Id, before, after.Value, ct);
                said.Add(row);
            }

            // One that's as it was here may not be where an older version looks. It was just said again, so that's what it is there too, or the other would be taken up later as the newer.
            await OldPlaces.WriteAsync(db, said, reader, version, who?.Id, at, ct);
            await transaction.CommitAsync(ct);
            changed.AddRange(said);
        }

        await AfterwardsAsync(changed);
    }

    private async Task CheckAsync(HomeDbContext db, SettingChange change, Asker who, bool limits, CancellationToken ct)
    {
        if (reader.Find(change.Setting) is not { } setting) throw new SettingRefusedException("There's no such setting.");
        var own = change.Person is not null && change.Person == who.Id;
        var childs = false;
        if (change.Person is { } person && !own)
        {
            childs = await db.People.Where(p => p.Id == person).Select(p => !(p.SignedInAsAdult ?? p.Role == (short)Contracts.Home.V1.HouseholdRole.Adult)).FirstOrDefaultAsync(ct);
        }

        if (!SettingRules.MaySet(setting, change.At, who, own, childs, limits)) throw new SettingNotTheirsException(setting.Title);
    }

    /// <summary>It's saved by now, so nothing that goes wrong here may say it isn't. What was changed is in use here at once either way, and the next look has the rest.</summary>
    private async Task AfterwardsAsync(IReadOnlyCollection<KeptSetting> changed)
    {
        reader.TellOthers();
        try
        {
            await TakeUpAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "A change was saved, and what's new couldn't be read after it. That's tried again in a moment");
            using (await turns.WaitAsync(Turn, CancellationToken.None))
            {
                // Under the version it had, so that the next look reads them again.
                if (reader.Mine.Kept is var before && before != KeptSettings.Nothing)
                {
                    var kept = before.With(changed, before.People, before.Mark);
                    reader.TakeUp(kept);
                    if (CurrentHome.Id == first) live.Apply(InConfiguration(kept));
                }
            }
        }
    }

    /// <summary>Keeps or forgets rows that aren't settings: which model, and what's agreed to. All of them or none, and each in the history.</summary>
    public async Task KeepAsync(IReadOnlyList<(string Id, string? Value)> rows, Guid? by, CancellationToken ct, Func<HomeDbContext, CancellationToken, Task>? still = null)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await NextAsync(db, ct);
            // With the version held, nothing else changes until this is done.
            if (still is not null) await still(db, ct);
            var at = clock.GetUtcNow();
            foreach (var (id, value) in rows)
            {
                var before = await db.Set<SettingEntity>().Where(s => s.Id == id).Select(s => s.Value).FirstOrDefaultAsync(ct);
                if (before != value) await NoteAsync(db, new(id, From.Household, null, "", new(value)), before, by, at, ct);
                if (value is null) await db.Set<SettingEntity>().Where(s => s.Id == id).ExecuteDeleteAsync(ct);
                else await db.UpsertAsync(new SettingEntity { Id = id, Value = value, ChangedBy = by, ChangedAt = at }, ct, change: s => new { s.Value, s.ChangedBy, s.ChangedAt });
            }

            await transaction.CommitAsync(ct);
        }

        await AfterwardsAsync([]);
    }

    /// <summary>
    /// A change to something besides settings that every container goes by, such as a service outside Foyer: all of it or none, and then taken up here at once and everywhere within seconds.
    /// </summary>
    /// <param name="change">Does it, and says which rows of <c>home.settings</c> no longer hold; those go too, each noted. Null for no change after all.</param>
    public async Task ChangeAsync(Func<HomeDbContext, CancellationToken, Task<IReadOnlyList<string>?>> change, Guid? by, CancellationToken ct)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // First, so that two changes take turns.
            await NextAsync(db, ct);
            if (await change(db, ct) is not { } drop) return;
            var at = clock.GetUtcNow();
            foreach (var id in drop)
            {
                var before = await db.Set<SettingEntity>().Where(s => s.Id == id).Select(s => s.Value).FirstOrDefaultAsync(ct);
                await NoteAsync(db, new(id, From.Household, null, "", new(null)), before, by, at, ct);
                await db.Set<SettingEntity>().Where(s => s.Id == id).ExecuteDeleteAsync(ct);
            }

            // Begun, it isn't stopped by a phone that's gone away.
            await transaction.CommitAsync(CancellationToken.None);
        }

        await AfterwardsAsync([]);
    }

    /// <summary>Says for the home what already holds of a switch, where nobody has said, so that it goes on holding when what made it usual is gone.</summary>
    public Task KeepOnAsync(Setting<bool> setting, CancellationToken ct) => WriteAsync([SettingChange.Value(setting.Id, From.Household, "true")], null, ct);

    /// <summary>Says for the home how a switch is just now, where the home has said nothing of it, so that it stays so once what made it that way is gone.</summary>
    public async Task KeepAsItIsAsync(Setting<bool> setting, CancellationToken ct)
    {
        var changed = new List<KeptSetting>();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var (version, at) = (await NextAsync(db, ct), clock.GetUtcNow());
            changed.AddRange(await TakeUpOldAsync(db, new(await RowsAsync(db, _ => true, ct), new Dictionary<string, Guid>()), version, ct));
            if (!await db.Set<SettingValueEntity>().AnyAsync(v => v.Setting == setting.Id && v.Level == (short)From.Household && v.PersonId == null && v.Value != null, ct))
            {
                var row = new KeptSetting(setting.Id, From.Household, null, "", new(AsItIs(setting)));
                await KeepAsync(db, row, version, null, at, ct);
                await NoteAsync(db, row, null, null, at, ct);
                // Where an older version looks, as any change is, or what's there would be taken back.
                await OldPlaces.WriteAsync(db, [row], reader, version, null, at, ct);
                changed.Add(row);
            }

            await transaction.CommitAsync(ct);
        }

        await AfterwardsAsync(changed);
    }

    /// <summary>
    /// How a switch the home has said nothing of would be with no lock on it, by the server's files and what's usual. A lock is whoever runs Foyer's, and goes on holding by itself: it's never made the home's
    /// own word.
    /// </summary>
    private string AsItIs(Setting setting) => SettingRules.Work(setting, reader.Files(setting.Id) is { } files ? new Dictionary<From, Said> { [From.Files] = files } : []).Value;

    /// <summary>The next version. Its row is held until the transaction ends, so whoever sees a version sees everything up to it.</summary>
    private static async Task<long> NextAsync(HomeDbContext db, CancellationToken ct)
    {
        var row = db.Set<SettingsVersionEntity>().Where(v => v.Id == 1);
        Task<int> MovedAsync() => row.ExecuteUpdateAsync(v => v.SetProperty(x => x.Version, x => x.Version + 1), ct);
        if (await MovedAsync() == 0)
        {
            await db.InsertMissingAsync(new SettingsVersionEntity { Began = Guid.NewGuid() }, ct);
            await MovedAsync();
        }

        return await row.Select(v => v.Version).SingleAsync(ct);
    }

    private static async Task<List<KeptSetting>> RowsAsync(HomeDbContext db, Expression<Func<SettingValueEntity, bool>> which, CancellationToken ct) =>
        [.. (await db.SettingValues().AsNoTracking().Where(which).ToListAsync(ct))
            .Select(v => new KeptSetting(v.Setting, (From)v.Level, v.PersonId, v.Subject, new(v.FixedAt ?? v.Value, v.Least, v.Most, v.Choices, v.FixedAt is not null || v.Locked), v.SaidOn))];

    private sealed record SaidBy(string Setting, string Subject, string? Value, string? By, DateTimeOffset? At);

    /// <summary>What was said, and who said it.</summary>
    private static Task<List<SaidBy>> SaidAsync(HomeDbContext db, Expression<Func<SettingValueEntity, bool>> which, CancellationToken ct) =>
        db.SettingValues().Where(which).Select(v => new SaidBy(v.Setting, v.Subject, v.Value, db.People.Where(p => p.Id == v.ChangedBy).Select(p => p.Name).FirstOrDefault(), v.ChangedAt)).ToListAsync(ct);

    private static async Task<IReadOnlyDictionary<string, string>> ModelRowsAsync(HomeDbContext db, CancellationToken ct) =>
        (await db.Set<SettingEntity>().Where(s => s.Value != null).Select(s => new { s.Id, Value = s.Value! }).ToListAsync(ct)).Where(s => Models.ModelChoices.IsOne(s.Id)).ToDictionary(s => s.Id, s => s.Value, StringComparer.Ordinal);

    /// <summary>
    /// Keeps what a level says. What the home would choose and is fixed at is kept where the version before this doesn't look: that one would hold to the lock and pass over what it's fixed at, and so turn on what was
    /// fixed off. There it's the home's choice that holds.
    /// </summary>
    private async Task KeepAsync(HomeDbContext db, KeptSetting row, long version, Guid? by, DateTimeOffset? at, CancellationToken ct)
    {
        var says = row.Says;
        var fixedAt = row is { At: From.Platform, Says: { Locked: true, Value: { } value } } && reader.Find(row.Setting) is { } setting && !SettingRules.Holds(setting, From.Platform) ? value : null;
        if (fixedAt is not null) says = says with { Value = null, Locked = false };
        await db.UpsertAsync(new SettingValueEntity
        {
            Setting = row.Setting, Level = (short)row.At, PersonId = row.Person, Subject = row.Subject, Value = says.Value, Least = says.Least, Most = says.Most, Choices = says.Choices?.ToArray(), Locked = says.Locked,
            Version = version, ChangedBy = by, ChangedAt = at, FixedAt = fixedAt,
        }, ct, on: v => new { v.Setting, v.Level, v.PersonId, v.Subject }, change: v => new { v.Value, v.Least, v.Most, v.Choices, v.Locked, v.Version, v.ChangedBy, v.ChangedAt, v.FixedAt });
    }

    private static Task NoteAsync(HomeDbContext db, KeptSetting row, string? before, Guid? by, DateTimeOffset at, CancellationToken ct) => db.BulkInsertAsync([new SettingChangeEntity
    {
        Setting = row.Setting, Level = (short)row.At, PersonId = row.Person, Subject = row.Subject, Value = row.Says.Value, Least = row.Says.Least, Most = row.Says.Most, Choices = row.Says.Choices?.ToArray(), Locked = row.Says.Locked,
        ValueBefore = before, ChangedBy = by, At = at,
    }], ct);

    private bool IsOurs(string part) => IsOurs(modules, part);
    private static bool IsOurs(ModuleSet modules, string part) => part == ModuleSet.Home ? modules.IsFront : modules.Here.Any(m => m.Info.Id == part);

    /// <summary>
    /// What this container was started with, of the settings that are its parts'. What can't be read is as if it weren't there. <c>Foyer:Fixed</c> names those no page may change, commas between: each is named to the
    /// container that has its part.
    /// </summary>
    public static IReadOnlyDictionary<string, Said> InFiles(ModuleSet modules, IConfiguration configuration)
    {
        var settled = ServersOwn.Named(configuration, "Foyer:Fixed");
        return modules.Settings.Where(s => IsOurs(modules, s.Part) && (s.Setting.Key is not null || settled.Contains(s.Setting.Id, StringComparer.Ordinal)))
            .ToDictionary(s => s.Setting.Id, s => new Said(s.Setting.Key is { } key ? s.Setting.Read(configuration[key]) : null, Locked: settled.Contains(s.Setting.Id, StringComparer.Ordinal)), StringComparer.Ordinal);
    }
}

/// <summary>Takes up what's been changed in another container: seldom with nobody there, when whoever comes has it done for them first (<see cref="Parts.Presence"/>). Without the database, what was last read holds.</summary>
internal sealed class SettingsWatch(HouseholdSettings settings, SettingsReader reader, Parts.Presence presence, TimeProvider clock, ILogger<SettingsWatch> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(reader.Get(ServerSettings.SettingsLook), clock);
        var (failing, last) = (false, clock.GetTimestamp());
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                // A timer is never quite on time.
                var look = reader.Get(ServerSettings.SettingsLook);
                if (presence.Keep(look) is var keep && keep > look && clock.GetElapsedTime(last) < keep - TimeSpan.FromMilliseconds(500)) continue;
                last = clock.GetTimestamp();
                try
                {
                    await settings.TakeUpAsync(stopping);
                    timer.Period = reader.Get(ServerSettings.SettingsLook);
                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    if (!failing) log.LogWarning(ex, "Couldn't read the household's settings. The last known hold.");
                    failing = true;
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }
}
