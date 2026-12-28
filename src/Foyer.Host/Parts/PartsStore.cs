using System.Security.Claims;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Npgsql;

namespace Foyer.Host.Parts;

/// <summary>Reads and writes <c>home.parts</c>, and reads what adults have said of each person. One short query, kept for a second, answers every "is it there?" and "may they?" on a page.</summary>
public sealed class PartsStore(NpgsqlDataSource data, ModuleSet modules, Assets assets, TimeProvider clock) : IParts
{
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(1);
    /// <summary>How long the last answer does while the database doesn't.</summary>
    private static readonly TimeSpan MakeDo = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim turn = new(1, 1);
    private readonly Guid instance = Guid.NewGuid();
    private DateTimeOffset? started;
    // Kept by a clock that only goes forward.
    private (long At, Known Known)? kept;
    private long? failed;

    /// <param name="Said">By sign-in, what an adult has said of that person.</param>
    /// <param name="Zones">By sign-in, the time zone their device was last in.</param>
    /// <param name="SignIns">The sign-ins people have.</param>
    /// <param name="AdultWithout">There's an adult without a sign-in, who may have one.</param>
    /// <param name="ChildWithout">The same of a child.</param>
    private sealed record Known(IReadOnlyDictionary<string, PartStatus> Parts, IReadOnlyDictionary<string, Dictionary<string, bool>> Said, IReadOnlyDictionary<string, string> Zones, IReadOnlyList<KnownSignIn> SignIns, bool AdultWithout, bool ChildWithout)
    {
        public IReadOnlyDictionary<string, bool>? Of(ClaimsPrincipal user) => PeopleRules.Read(user) is { } signIn ? Said.GetValueOrDefault(signIn.Subject) : null;
    }

    public async Task<PartState> StateAsync(string id, ClaimsPrincipal user, string? feature = null, CancellationToken ct = default)
    {
        var known = await KnownAsync(ct);
        return PartRules.For(known.Parts.GetValueOrDefault(id), user, clock.GetUtcNow(), feature, known.Of(user));
    }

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

    /// <summary>What was kept is out of date: an adult has just changed something here.</summary>
    public void Forget() => kept = null;

    public async Task<bool> IsOnAsync(string id, CancellationToken ct = default) => (await AllAsync(ct)).GetValueOrDefault(id) is { On: true };

    /// <summary>Every installed part, whoever may open it.</summary>
    public async Task<IReadOnlyDictionary<string, PartStatus>> AllAsync(CancellationToken ct = default) => (await KnownAsync(ct)).Parts;

    private async Task<Known> KnownAsync(CancellationToken ct)
    {
        if (kept is { } k && clock.GetElapsedTime(k.At) < Keep) return k.Known;
        await turn.WaitAsync(ct);
        try
        {
            if (kept is { } again && clock.GetElapsedTime(again.At) < Keep) return again.Known;
            // Those who waited for one that failed don't each wait for their own.
            if (failed is { } f && clock.GetElapsedTime(f) < Keep) return LastKnown(null);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            try
            {
                var known = await ReadAsync(limit.Token);
                kept = (clock.GetTimestamp(), known);
                failed = null;
                return known;
            }
            catch (Exception ex) when (ex is NpgsqlException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                failed = clock.GetTimestamp();
                return LastKnown(ex);
            }
        }
        finally
        {
            turn.Release();
        }
    }

    private Known LastKnown(Exception? why) =>
        kept is { } k && clock.GetElapsedTime(k.At) < MakeDo ? k.Known : throw new PartsUnknownException(why);

    private async Task<Known> ReadAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var parts = new Dictionary<string, PartStatus>();
        // How long ago, by the database's clock: containers' own may differ.
        await using var command = data.CreateCommand("""
            SELECT id, is_on, adults_only, features, extract(epoch FROM now() - seen_at)::float8, files, let_in_only FROM home.parts WHERE is_installed;
            SELECT p.subject, a.what, a.allowed FROM home.person_access a JOIN home.people p ON p.id = a.person_id WHERE p.subject IS NOT NULL;
            SELECT subject, device_zone FROM home.people WHERE subject IS NOT NULL AND device_zone IS NOT NULL;
            SELECT p.id, p.subject, s.issuer, s.object_id FROM home.people p LEFT JOIN home.sign_ins s ON s.person_id = p.id AND s.subject = p.subject WHERE p.subject IS NOT NULL;
            SELECT coalesce(bool_or(kind = 1), false), coalesce(bool_or(kind = 2), false)
                FROM (SELECT CASE signed_in_as_adult WHEN true THEN 1 WHEN false THEN 2 ELSE role END AS kind FROM home.people WHERE subject IS NULL AND NOT never_signs_in) without
            """);
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            parts[rows.GetString(0)] = new PartStatus(rows.GetString(0), rows.GetBoolean(1), rows.GetBoolean(2),
                rows.IsDBNull(4) ? null : now - TimeSpan.FromSeconds(rows.GetDouble(4)), rows.GetFieldValue<string[]>(3).ToHashSet(), rows.GetString(5), rows.GetBoolean(6), modules.Known.Any(m => m.NoChildren && m.Id == rows.GetString(0)));
        }

        var said = new Dictionary<string, Dictionary<string, bool>>(StringComparer.Ordinal);
        await rows.NextResultAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            if (!said.TryGetValue(rows.GetString(0), out var of)) said[rows.GetString(0)] = of = new(StringComparer.Ordinal);
            of[rows.GetString(1)] = rows.GetBoolean(2);
        }

        var zones = new Dictionary<string, string>(StringComparer.Ordinal);
        await rows.NextResultAsync(ct);
        while (await rows.ReadAsync(ct)) zones[rows.GetString(0)] = rows.GetString(1);
        var signIns = new List<KnownSignIn>();
        await rows.NextResultAsync(ct);
        while (await rows.ReadAsync(ct)) signIns.Add(new(rows.GetGuid(0), rows.GetString(1), rows.IsDBNull(2) ? null : rows.GetString(2), rows.IsDBNull(3) ? null : rows.GetString(3)));
        await rows.NextResultAsync(ct);
        await rows.ReadAsync(ct);
        return new Known(parts, said, zones, signIns, rows.GetBoolean(0), rows.GetBoolean(1));
    }

    /// <summary>The front says which parts there are. Those no longer in its settings keep their row and their data.</summary>
    public async Task InstallAsync(CancellationToken ct)
    {
        foreach (var part in modules.Known.Where(m => modules.IsInstalled(m.Id)))
        {
            await RunAsync("INSERT INTO home.parts (id, adults_only, let_in_only) VALUES ($1, $2, $3) ON CONFLICT (id) DO UPDATE SET is_installed = true", ct, part.Id, part.AdultsOnly, part.StartsClosed);
        }

        await RunAsync("UPDATE home.parts SET is_installed = false WHERE NOT id = ANY($1)", ct, (object)modules.Known.Select(m => m.Id).Where(modules.IsInstalled).ToArray());
    }

    /// <summary>The parts running here are running. While an older container finishes, the newer one's word stands.</summary>
    public async Task BeatAsync(CancellationToken ct)
    {
        if (started is null)
        {
            await using var command = data.CreateCommand("SELECT now()");
            started = new DateTimeOffset((DateTime)(await command.ExecuteScalarAsync(ct))!);
        }

        foreach (var part in modules.Here.Select(m => m.Info))
        {
            await RunAsync("""
                INSERT INTO home.parts AS p (id, adults_only, features, instance, started_at, files, seen_at, let_in_only) VALUES ($1, $2, $3, $4, $5, $6, now(), $7)
                ON CONFLICT (id) DO UPDATE SET features = excluded.features, instance = excluded.instance, started_at = excluded.started_at, files = excluded.files, seen_at = excluded.seen_at
                WHERE p.instance IS NULL OR p.instance = excluded.instance OR p.started_at <= excluded.started_at OR p.seen_at < now() - interval '15 seconds'
                """, ct, part.Id, part.AdultsOnly, part.Features.ToArray(), instance, started, assets.PartHash(part), part.StartsClosed);
        }
    }

    /// <summary>They're stopping: say so now rather than leave others to notice.</summary>
    public Task StopAsync(CancellationToken ct) => RunAsync("UPDATE home.parts SET instance = NULL, seen_at = NULL WHERE instance = $1", ct, instance);

    /// <summary>An adult's choice, and a line in the home's history; null leaves that as it is. False when there's no such part.</summary>
    public async Task<bool> SetAsync(string id, bool? on, bool? adultsOnly, bool? letInOnly, Guid by, CancellationToken ct)
    {
        // Closed to all but those let in, it keeps the adults who can open it now: nobody takes it from the others, and what was said of someone who
        // has never signed in doesn't count, nor is one kept in who only says who they are (ADR-0014). Opened wider, adults' yeses go: they'd outlast their being adults.
        var changed = await RunAsync("""
            WITH was AS (SELECT id, is_on, adults_only, let_in_only FROM home.parts WHERE id = $1 AND is_installed FOR UPDATE),
            said AS (SELECT CASE WHEN is_on THEN 'on' ELSE 'off' END || CASE WHEN let_in_only THEN ', for those let in' WHEN adults_only THEN ', for adults' ELSE ', for everyone' END AS was,
                CASE WHEN coalesce($2::boolean, is_on) THEN 'on' ELSE 'off' END || CASE WHEN coalesce($4::boolean, let_in_only) THEN ', for those let in' WHEN coalesce($3::boolean, adults_only) THEN ', for adults' ELSE ', for everyone' END AS now FROM was),
            noted AS (INSERT INTO home.setting_changes (setting, level, subject, value_before, value, locked, changed_by, at) SELECT $7, $8, '', was, now, false, $6, $5 FROM said WHERE was <> now),
            kept AS (INSERT INTO home.person_access (person_id, what, allowed, updated_at)
                SELECT p.id, $1, true, $5 FROM home.people p, was WHERE $4::boolean AND NOT was.let_in_only AND p.subject IS NOT NULL AND p.signed_in_as_adult
                    AND NOT EXISTS (SELECT 1 FROM home.sign_ins s WHERE s.person_id = p.id AND s.unconfirmed) ON CONFLICT DO NOTHING),
            dropped AS (DELETE FROM home.person_access a USING home.people p, was WHERE a.person_id = p.id AND a.what = $1 AND a.allowed
                AND (($4::boolean AND NOT was.let_in_only AND p.signed_in_as_adult IS NULL) OR (NOT $4::boolean AND was.let_in_only AND p.signed_in_as_adult)))
            UPDATE home.parts p SET is_on = coalesce($2::boolean, p.is_on), adults_only = coalesce($3::boolean, p.adults_only), let_in_only = coalesce($4::boolean, p.let_in_only) FROM was WHERE p.id = was.id
            """, ct, id, on, adultsOnly, letInOnly, clock.GetUtcNow(), by, SettingChanges.OfPart + id, (short)From.Household);
        kept = null;
        return changed > 0;
    }

    private async Task<int> RunAsync(string sql, CancellationToken ct, params object?[] values)
    {
        await using var command = data.CreateCommand(sql);
        foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>The database hasn't said which parts there are for a while. Nothing is shown on a guess.</summary>
public sealed class PartsUnknownException(Exception? why) : Exception("The database didn't answer.", why);

/// <summary>Says every few seconds that the parts here are running, and says so when they stop.</summary>
internal sealed class Heartbeat(PartsStore parts, TimeProvider clock, ILogger<Heartbeat> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(PartRules.Beat, clock);
        do
        {
            try
            {
                await parts.BeatAsync(stopping);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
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
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Couldn't record that these parts have stopped. Others will notice within {Silence}.", PartRules.Silence);
        }
    }
}
