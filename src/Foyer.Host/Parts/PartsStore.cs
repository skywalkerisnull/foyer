using System.Collections.Concurrent;
using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Parts;

/// <summary>
/// Reads and writes <c>home.parts</c>, and reads what adults have said of each person. One short query, kept for a second, answers every "is it there?" and "may they?" on a page.
/// What's known is each home's, and by sign-in within it: one account may be an adult in one home and a child in another, and what one of them allows is nothing in the other (ADR-0028).
/// </summary>
public sealed class PartsStore : IParts
{
    private readonly IServiceScopeFactory scopes;
    private readonly ModuleSet modules;
    private readonly Assets assets;
    private readonly ISettings settings;
    private readonly TimeProvider clock;
    private readonly HomeMemory memory;
    private readonly Presence presence;
    private readonly Settles silence;
    /// <summary>Never shared: it decides who may open what, and it's one short question.</summary>
    internal const string Kept = "home.parts";
    private static readonly Remembered<Answer<Known>> Parts = new(Kept, TimeSpan.FromHours(1), a => a.Value.Bytes);
    /// <summary>For each home, whether somebody is asking just now. What was answered is in <see cref="HomeMemory"/>.</summary>
    private readonly ConcurrentDictionary<Guid, KeptAnswer<Known>> asking = new();
    private readonly Guid instance = Guid.NewGuid();
    private DateTimeOffset? started;

    public PartsStore(IServiceScopeFactory scopes, ModuleSet modules, Assets assets, ISettings settings, HomeMemory memory, Presence presence, TimeProvider clock)
    {
        (this.scopes, this.modules, this.assets, this.settings, this.memory, this.presence, this.clock) = (scopes, modules, assets, settings, memory, presence, clock);
        silence = new(clock, longerIsSafe: true);
    }

    /// <summary>
    /// The longest that what's taken away from someone still holds, in every container, counted from when it's saved to when they ask. With nobody there what's known is used for longer, and not for whoever comes next (<see cref="Presence"/>). In the one it's changed in, it holds no longer at all.
    /// While the database doesn't answer it can be <see cref="ServerSettings.PartsMakeDo"/>: that's decided (ADR-0007).
    /// </summary>
    public static TimeSpan LagOf(ISettings settings) => settings.Moment(ServerSettings.PartsKept);

    /// <param name="Said">By sign-in, what an adult has said of that person.</param>
    /// <param name="Zones">By sign-in, the time zone their device was last in.</param>
    /// <param name="SignIns">The sign-ins people have.</param>
    /// <param name="Unconfirmed">Those of them nobody has confirmed (ADR-0014).</param>
    /// <param name="AdultWithout">There's an adult without a sign-in, who may have one.</param>
    /// <param name="ChildWithout">The same of a child.</param>
    /// <param name="May">What the installation lets this home do.</param>
    private sealed record Known(IReadOnlyDictionary<string, PartStatus> Parts, IReadOnlyDictionary<string, Dictionary<string, bool>> Said, IReadOnlyDictionary<string, string> Zones, IReadOnlyList<KnownSignIn> SignIns, IReadOnlySet<string> Unconfirmed, bool AdultWithout, bool ChildWithout, HomeMay May)
    {
        public IReadOnlyDictionary<string, bool>? Of(ClaimsPrincipal user) => PeopleRules.Read(user) is { } signIn ? Said.GetValueOrDefault(signIn.Subject) : null;

        /// <summary>About how much memory it takes.</summary>
        public long Bytes => 1000 + 1500L * Parts.Count + Said.Sum(s => 400 + 100L * s.Value.Count) + 200L * Zones.Count + 400L * SignIns.Count;
    }

    public async Task<PartState> StateAsync(string id, ClaimsPrincipal user, string? feature = null, CancellationToken ct = default)
    {
        var known = await KnownAsync(ct);
        return PartRules.For(known.Parts.GetValueOrDefault(id), user, clock.GetUtcNow(), feature, known.Of(user), Silence);
    }

    /// <summary>How long a part may say nothing before it's taken to have stopped.</summary>
    public TimeSpan Silence => silence.Now(PartSettings.SilenceOf(settings));

    /// <summary>What they may do in a part: nothing in one they can't open.</summary>
    public async Task<IReadOnlySet<string>> PermissionsAsync(string id, ClaimsPrincipal user, CancellationToken ct = default) => In(await KnownAsync(ct), modules.Known.Where(m => m.Id == id), user);

    /// <summary>What they may do in every part, for what isn't in one.</summary>
    public async Task<IReadOnlySet<string>> PermissionsAsync(ClaimsPrincipal user, CancellationToken ct = default) => In(await KnownAsync(ct), modules.Known, user);

    private static HashSet<string> In(Known known, IEnumerable<ModuleInfo> which, ClaimsPrincipal user)
    {
        var said = known.Of(user);
        return [.. which.Where(m => known.Parts.GetValueOrDefault(m.Id) is { } part && PartRules.MayOpen(part, user.IsMember(), user.IsAdult(), said))
            .SelectMany(m => m.Permissions ?? []).Where(p => PartRules.Has(p, user.IsAdult(), said) && (p.Assistants || !user.IsAssistant())).Select(p => p.Id)];
    }

    /// <summary>The name of the time zone a person's browser last was in, or null when it hasn't said.</summary>
    public async Task<string?> ZoneAsync(string subject, CancellationToken ct) => (await KnownAsync(ct)).Zones.GetValueOrDefault(subject);

    /// <summary>Whether a sign-in is known, as of a moment ago.</summary>
    internal async Task<SignInAnswer> WhoseAsync(SignIn signIn, CancellationToken ct)
    {
        var known = await KnownAsync(ct);
        return SignInRules.Whose(signIn, known.SignIns, signIn.IsAdult ? known.AdultWithout : known.ChildWithout).Answer;
    }

    /// <summary>Whether they have only their own word for who they are, as of a moment ago.</summary>
    internal async Task<bool> IsUnconfirmedAsync(ClaimsPrincipal user, CancellationToken ct) => PeopleRules.Read(user) is { } signIn && (await KnownAsync(ct)).Unconfirmed.Contains(signIn.Subject);

    /// <summary>What was kept of this home is out of date: an adult has just changed something here. The other containers are told.</summary>
    public void Forget()
    {
        ForgetHere();
        memory.TellOthers(Parts);
    }

    /// <summary>The same, as another container has told this one.</summary>
    internal void ForgetHere() => Mine.Forget();

    public async Task<bool> IsOnAsync(string id, CancellationToken ct = default) => (await AllAsync(ct)).GetValueOrDefault(id) is { On: true };

    /// <summary>Every installed part, whoever may open it.</summary>
    public async Task<IReadOnlyDictionary<string, PartStatus>> AllAsync(CancellationToken ct = default) => (await KnownAsync(ct)).Parts;

    /// <summary>What the installation lets this home do, as of a moment ago.</summary>
    public async Task<HomeMay> MayAsync(CancellationToken ct = default) => (await KnownAsync(ct)).May;

    /// <summary>The same, never older than it would be with people there: for what's done to somebody by itself, such as sending them something.</summary>
    public async Task<IReadOnlyDictionary<string, PartStatus>> AllNowAsync(CancellationToken ct) => (await Mine.GetAsync(ct, LagOf(settings))).Parts;

    private Task<Known> KnownAsync(CancellationToken ct) => Mine.GetAsync(ct);

    /// <summary>What's kept of the home this is asked for.</summary>
    private KeptAnswer<Known> Mine => asking.GetOrAdd(CurrentHome.Id, static (_, own) => new(own.clock, () => own.presence.Keep(LagOf(own.settings)), () => own.settings.Get(ServerSettings.PartsMakeDo), own.ReadAsync, new Place(own.memory)), this);

    private sealed class Place(HomeMemory memory) : IPlace<Answer<Known>>
    {
        public Answer<Known>? Kept
        {
            get => memory.Find(Parts);
            set
            {
                if (value is not null) memory.Keep(Parts, "", value);
                else memory.Forget(Parts);
            }
        }
    }

    private Task<Known> ReadAsync(CancellationToken ct) => AskAsync(async db =>
    {
        var (now, mark) = (clock.GetUtcNow(), HomeMay.MarkOf(CurrentHome.Id));
        // All of it in one question, as every page waits for it: which parts there are, then what's been said of each person, then where their devices are, whose each sign-in is, who has none, and what the home may do.
        // What's running is the installation's, and who it's on for the home's. One the home has no word of isn't there for it.
        var rows = await db.RunningParts.Where(r => r.IsInstalled).Join(db.Parts, r => r.Id, p => p.Id, (r, p) => new
            {
                // How long ago, by the database's clock: containers' own may differ.
                Kind = 1, Of = (string?)p.Id, What = (string?)r.Files, Yes = p.IsOn, p.AdultsOnly, p.LetInOnly, Features = (string[]?)r.Features, Ago = (TimeSpan?)(DateTimeOffset.UtcNow - r.SeenAt), Person = (Guid?)null, ObjectId = (string?)null,
            })
            .Concat(db.PersonAccess.Join(db.People.Where(p => p.Subject != null), a => a.PersonId, p => p.Id, (a, p) => new
            {
                Kind = 2, Of = p.Subject, What = (string?)a.What, Yes = a.Allowed, AdultsOnly = false, LetInOnly = false, Features = (string[]?)null, Ago = (TimeSpan?)null, Person = (Guid?)null, ObjectId = (string?)null,
            }))
            .Concat(db.People.Where(p => p.Subject != null && p.DeviceZone != null).Select(p => new
            {
                Kind = 3, Of = p.Subject, What = p.DeviceZone, Yes = false, AdultsOnly = false, LetInOnly = false, Features = (string[]?)null, Ago = (TimeSpan?)null, Person = (Guid?)null, ObjectId = (string?)null,
            }))
            .Concat(db.People.Where(p => p.Subject != null).GroupJoin(db.SignIns, p => new { Person = p.Id, p.Subject }, s => new { Person = s.PersonId, Subject = (string?)s.Subject }, (p, s) => new { p, s }).SelectMany(x => x.s.DefaultIfEmpty(), (x, s) => new
            {
                Kind = 4, Of = x.p.Subject, What = s!.Issuer, Yes = (bool?)s.Unconfirmed ?? false, AdultsOnly = false, LetInOnly = false, Features = (string[]?)null, Ago = (TimeSpan?)null, Person = (Guid?)x.p.Id, s.ObjectId,
            }))
            .Concat(db.People.Where(p => p.Subject == null && !p.NeverSignsIn).Select(p => new
            {
                Kind = 5, Of = (string?)null, What = (string?)null, Yes = p.SignedInAsAdult ?? p.Role == MembershipEntity.Adult, AdultsOnly = false, LetInOnly = false, Features = (string[]?)null, Ago = (TimeSpan?)null, Person = (Guid?)p.Id, ObjectId = (string?)null,
            }))
            .Concat(db.Set<ServerMarkEntity>().Where(m => m.Id == mark).Select(m => new
            {
                Kind = 6, Of = (string?)null, What = m.Value, Yes = false, AdultsOnly = false, LetInOnly = false, Features = (string[]?)null, Ago = (TimeSpan?)null, Person = (Guid?)null, ObjectId = (string?)null,
            }))
            .ToListAsync(ct);
        var may = HomeMay.Read(rows.FirstOrDefault(r => r.Kind == 6)?.What);
        var parts = rows.Where(r => r.Kind == 1).ToDictionary(r => r.Of!, r => new PartStatus(r.Of!, r.Yes && !may.Without.Contains(r.Of!), r.AdultsOnly, now - r.Ago, r.Features!.ToHashSet(), r.What!, r.LetInOnly, modules.Known.Any(m => m.NoChildren && m.Id == r.Of), may.Without.Contains(r.Of!)));
        var said = rows.Where(r => r.Kind == 2).GroupBy(r => r.Of!, StringComparer.Ordinal).ToDictionary(of => of.Key, of => of.ToDictionary(r => r.What!, r => r.Yes, StringComparer.Ordinal), StringComparer.Ordinal);
        return new Known(parts, said, rows.Where(r => r.Kind == 3).ToDictionary(r => r.Of!, r => r.What!, StringComparer.Ordinal),
            [.. rows.Where(r => r.Kind == 4).Select(r => new KnownSignIn(r.Person!.Value, r.Of!, r.What, r.ObjectId))], rows.Where(r => r.Kind == 4 && r.Yes).Select(r => r.Of!).ToHashSet(StringComparer.Ordinal), rows.Any(r => r.Kind == 5 && r.Yes), rows.Any(r => r.Kind == 5 && !r.Yes), may);
    });

    /// <summary>The front says which parts there are. Those no longer in its settings keep their row and their data.</summary>
    public Task InstallAsync(CancellationToken ct) => AskAsync(async db =>
    {
        var installed = modules.Known.Where(m => modules.IsInstalled(m.Id)).ToList();
        await db.UpsertAllAsync(installed.Select(RowOf), ct, change: p => p.IsInstalled);
        var ids = installed.Select(p => p.Id).ToList();
        return await db.Parts.Where(p => !ids.Contains(p.Id)).ExecuteUpdateAsync(p => p.SetProperty(x => x.IsInstalled, false), ct);
    });

    /// <summary>One that's new here, as it starts.</summary>
    private static PartEntity RowOf(ModuleInfo part) => new() { Id = part.Id, AdultsOnly = part.AdultsOnly, LetInOnly = part.StartsClosed };

    /// <summary>The parts running here are running. Of several containers with the same part the newest one's word stands, as while an older one finishes, until it stops or says nothing.</summary>
    public Task BeatAsync(CancellationToken ct) => AskAsync(async db =>
    {
        var here = modules.Here.Select(m => m.Info).ToList();
        if (here.Count == 0) return 0;
        if (started is null)
        {
            await db.InsertAllMissingAsync(here.Select(RowOf), ct);
            started = await db.Parts.OrderBy(p => p.Id).Select(_ => DateTimeOffset.UtcNow).FirstAsync(ct);
        }

        // One that has died is taken over from before anyone would take the part for stopped: this one says so once a beat.
        var (began, beat) = (started.Value, settings.Get(PartSettings.Beat));
        var quiet = PartSettings.Longer(beat, Silence - (1.5 * beat));
        foreach (var part in here)
        {
            // Its row is nearly always there. One that isn't says nothing yet, so it's this one's to say.
            if (await SayAsync(part) == 0 && await db.InsertMissingAsync(RowOf(part), ct) == 1) await SayAsync(part);
        }

        return here.Count;

        Task<int> SayAsync(ModuleInfo part)
        {
            var (features, files) = (part.Features.ToArray(), assets.PartHash(part));
            return db.Parts.Where(p => p.Id == part.Id && (p.Instance == null || p.Instance == instance || p.StartedAt <= began || p.SeenAt < DateTimeOffset.UtcNow - quiet))
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.Features, features).SetProperty(x => x.Instance, instance).SetProperty(x => x.StartedAt, began).SetProperty(x => x.Files, files).SetProperty(x => x.SeenAt, _ => DateTimeOffset.UtcNow), ct);
        }
    });

    /// <summary>They're stopping: say so now rather than leave others to notice.</summary>
    public Task StopAsync(CancellationToken ct) => AskAsync(db => db.Parts.Where(p => p.Instance == instance).ExecuteUpdateAsync(p => p.SetProperty(x => x.Instance, (Guid?)null).SetProperty(x => x.SeenAt, (DateTimeOffset?)null), ct));

    /// <summary>An adult's choice, and a line in the home's history; null leaves that as it is. False when there's no such part.</summary>
    public async Task<bool> SetAsync(string id, bool? on, bool? adultsOnly, bool? letInOnly, Guid by, CancellationToken ct, Func<HomeDbContext, Task>? last = null)
    {
        var changed = await AskAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await db.Parts.AsNoTracking().Where(p => p.Id == id && db.RunningParts.Any(r => r.Id == id && r.IsInstalled)).ForUpdate().FirstOrDefaultAsync(ct) is not { } was) return false;
            var (at, isOn, adults, letIn) = (clock.GetUtcNow(), on ?? was.IsOn, adultsOnly ?? was.AdultsOnly, letInOnly ?? was.LetInOnly);
            var (before, now) = (Says(was.IsOn, was.AdultsOnly, was.LetInOnly), Says(isOn, adults, letIn));
            if (before != now) await db.BulkInsertAsync([new SettingChangeEntity { Setting = SettingChanges.OfPart + id, Level = (short)From.Household, ValueBefore = before, Value = now, ChangedBy = by, At = at }], ct);
            if (letIn && !was.LetInOnly)
            {
                // Closed to all but those let in, it keeps the adults who can open it now: nobody takes it from the others, and what was said of someone who has never signed in doesn't count,
                // nor is one kept in who only says who they are (ADR-0014).
                var keep = await db.People.Where(p => p.Subject != null && p.SignedInAsAdult == true && !db.SignIns.Any(s => s.PersonId == p.Id && s.Unconfirmed)).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);
                await db.InsertAllMissingAsync(keep.Select(p => new PersonAccessEntity { PersonId = p, What = id, Allowed = true, UpdatedAt = at }), ct);
                await db.PersonAccess.Where(a => a.What == id && a.Allowed && db.People.Any(p => p.Id == a.PersonId && p.SignedInAsAdult == null)).ExecuteDeleteAsync(ct);
            }
            else if (!letIn && was.LetInOnly)
            {
                // Opened wider, adults' yeses go: they'd outlast their being adults.
                await db.PersonAccess.Where(a => a.What == id && a.Allowed && db.People.Any(p => p.Id == a.PersonId && p.SignedInAsAdult == true)).ExecuteDeleteAsync(ct);
            }

            await db.Parts.Where(p => p.Id == id).ExecuteUpdateAsync(p => p.SetProperty(x => x.IsOn, isOn).SetProperty(x => x.AdultsOnly, adults).SetProperty(x => x.LetInOnly, letIn), ct);
            if (last is not null) await last(db);
            await transaction.CommitAsync(ct);
            return true;
        });
        Forget();
        return changed;

        static string Says(bool on, bool adultsOnly, bool letInOnly) => (on ? "on" : "off") + (letInOnly ? ", for those let in" : adultsOnly ? ", for adults" : ", for everyone");
    }

    private async Task<T> AskAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }
}

/// <summary>The database hasn't said which parts there are for a while. Nothing is shown on a guess.</summary>
public sealed class PartsUnknownException(Exception? why) : Exception("The database didn't answer.", why);

/// <summary>Says every few seconds that the parts here are running, and says so when they stop.</summary>
internal sealed class Heartbeat(PartsStore parts, Remembering.MemorySignal others, ISettings settings, TimeProvider clock, ILogger<Heartbeat> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stopping) => BackgroundWork.UntilStoppedAsync(WorkAsync(stopping), stopping);

    private async Task WorkAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        var beats = new Beats(settings, clock);
        do
        {
            if (!beats.IsDue()) continue;
            try
            {
                await parts.BeatAsync(stopping);
            }
            catch (Exception ex) when (!stopping.IsCancellationRequested)
            {
                beats.Missed();
                log.LogWarning(ex, "Couldn't record that these parts are running. Trying again shortly.");
            }
        }
        while (await timer.WaitForNextTickAsync(stopping));
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        try
        {
            await parts.StopAsync(ct);
            await others.SayStoppedAsync();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Couldn't record that these parts have stopped. Others will notice within {Silence}.", parts.Silence);
        }
    }
}
