using Foyer.Host.Parts;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>Foyer's own.</summary>
internal static class HomeSettings
{
    public const string AssistantsOn = "Assistants:On";

    public static IReadOnlyList<Setting> All { get; } =
    [
        new("home.time_zone", "Home:TimeZone", "Time zone", "When a day starts here, and what time things are due.", SettingKind.TimeZone, "Australia/Brisbane"),
        HouseWeeks.Setting,
        Setting.Flag("home.assistants", AssistantsOn, "Assistants", "Off, none can connect or do anything. What each was allowed is kept for when it's back on.", on: true),
        .. Lumen.LumenSettings.Ours,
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

/// <summary>What's kept of one setting. <paramref name="Usual"/> is what holds while nothing is chosen, as the container that has the part last said.</summary>
internal sealed record SettingRow(string? Value, string? Usual, string? ChangedBy, DateTimeOffset? ChangedAt);

/// <summary>What was chosen of a feature for one subject.</summary>
internal sealed record FeatureRow(bool On, string? ChangedBy, DateTimeOffset ChangedAt);

/// <summary>Reads and writes <c>home.settings</c> and <c>home.feature_choices</c>, and keeps this container's configuration in step with it.</summary>
internal sealed class HouseholdSettings(NpgsqlDataSource data, ModuleSet modules, IConfiguration configuration, LiveSettings live, Models.ModelChoices models, TimeProvider clock)
{
    private readonly SemaphoreSlim turn = new(1, 1);

    /// <summary>Begins: what's usual for the parts here is written down for the others, and what's chosen is taken up before anything is answered.</summary>
    public async Task BeginAsync(CancellationToken ct)
    {
        foreach (var setting in modules.Settings.Where(s => IsOurs(s.Part)).Select(s => s.Setting))
        {
            await using var command = data.CreateCommand("INSERT INTO home.settings (id, usual) VALUES ($1, $2) ON CONFLICT (id) DO UPDATE SET usual = excluded.usual WHERE settings.usual IS DISTINCT FROM excluded.usual");
            command.Parameters.Add(new() { Value = setting.Id });
            command.Parameters.Add(new() { Value = Beneath(setting) });
            await command.ExecuteNonQueryAsync(ct);
        }

        await TakeUpAsync(ct);
        // Last, so that nothing given to the container is over it.
        ((IConfigurationBuilder)configuration).Add(live);
    }

    /// <summary>A front and a part in a container of its own must agree, so what's usual for another's settings is what it said, not what's said here.</summary>
    public async Task TakeUpAsync(CancellationToken ct)
    {
        await turn.WaitAsync(ct);
        try
        {
            var rows = await RowsAsync(ct);
            var chosen = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (part, setting) in modules.Settings)
            {
                // Always said, so that code reads just what the page shows: not something the container was given that it can't be.
                var row = rows.GetValueOrDefault(setting.Id);
                if ((setting.Read(row?.Value) ?? (IsOurs(part) ? Beneath(setting) : setting.Read(row?.Usual))) is { } value) chosen[setting.Key] = value;
            }

            foreach (var ((id, subject), row) in await FeatureRowsAsync(ct))
            {
                if (modules.Features.TryGetValue(id, out var found) && found.Feature.ForEach) chosen[HouseholdFeatures.KeyOf(found.Feature, subject)] = row.On ? "true" : "false";
            }

            live.Apply(chosen);
            models.TakeUp(rows.Where(r => Models.ModelChoices.IsOne(r.Key) && r.Value.Value is not null).ToDictionary(r => r.Key, r => r.Value.Value!, StringComparer.Ordinal));
        }
        finally
        {
            turn.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, SettingRow>> RowsAsync(CancellationToken ct)
    {
        var rows = new Dictionary<string, SettingRow>(StringComparer.Ordinal);
        await using var command = data.CreateCommand("SELECT s.id, s.value, s.usual, p.name, s.changed_at FROM home.settings s LEFT JOIN home.people p ON p.id = s.changed_by");
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct))
        {
            rows[read.GetString(0)] = new(read.IsDBNull(1) ? null : read.GetString(1), read.IsDBNull(2) ? null : read.GetString(2), read.IsDBNull(3) ? null : read.GetString(3),
                read.IsDBNull(4) ? null : read.GetFieldValue<DateTimeOffset>(4));
        }

        return rows;
    }

    public async Task<IReadOnlyDictionary<(string Feature, string Subject), FeatureRow>> FeatureRowsAsync(CancellationToken ct)
    {
        var rows = new Dictionary<(string, string), FeatureRow>();
        await using var command = data.CreateCommand("SELECT c.feature, c.subject, c.on_, p.name, c.changed_at FROM home.feature_choices c LEFT JOIN home.people p ON p.id = c.changed_by");
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct)) rows[(read.GetString(0), read.GetString(1))] = new(read.GetBoolean(2), read.IsDBNull(3) ? null : read.GetString(3), read.GetFieldValue<DateTimeOffset>(4));
        return rows;
    }

    /// <summary>Keeps what's chosen of a feature for one subject; null, and it follows the household again.</summary>
    public async Task ChooseAsync(Feature feature, string subject, bool? on, Guid? by, CancellationToken ct)
    {
        await using (var command = data.CreateCommand(on is null ? "DELETE FROM home.feature_choices WHERE feature = $1 AND subject = $2" : """
            INSERT INTO home.feature_choices (feature, subject, on_, changed_by, changed_at) VALUES ($1, $2, $3, $4, $5)
            ON CONFLICT (feature, subject) DO UPDATE SET on_ = excluded.on_, changed_by = excluded.changed_by, changed_at = excluded.changed_at
            """))
        {
            command.Parameters.Add(new() { Value = feature.Id });
            command.Parameters.Add(new() { Value = subject });
            if (on is { } said)
            {
                command.Parameters.Add(new() { Value = said });
                command.Parameters.Add(new() { Value = (object?)by ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
                command.Parameters.Add(new() { Value = clock.GetUtcNow() });
            }

            await command.ExecuteNonQueryAsync(ct);
        }

        await TakeUpAsync(ct);
    }

    /// <summary>Everything chosen for a subject that's gone, features this version no longer has among them.</summary>
    public async Task ForgetAsync(string part, string subject, CancellationToken ct)
    {
        await using (var command = data.CreateCommand("DELETE FROM home.feature_choices WHERE subject = $1 AND starts_with(feature, $2)"))
        {
            command.Parameters.Add(new() { Value = subject });
            command.Parameters.Add(new() { Value = part + "." });
            await command.ExecuteNonQueryAsync(ct);
        }

        await TakeUpAsync(ct);
    }

    /// <summary>Keeps a choice. One that's what is usual isn't kept, nor is none (null), so the setting follows its part again.</summary>
    public async Task ChooseAsync(Setting setting, string? value, Guid? by, CancellationToken ct)
    {
        await using (var command = data.CreateCommand("""
            UPDATE home.settings SET value = nullif($2, usual), changed_by = $3, changed_at = $4 WHERE id = $1
            """))
        {
            command.Parameters.Add(new() { Value = setting.Id });
            command.Parameters.Add(new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            command.Parameters.Add(new() { Value = (object?)by ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
            command.Parameters.Add(new() { Value = clock.GetUtcNow() });
            await command.ExecuteNonQueryAsync(ct);
        }

        await TakeUpAsync(ct);
    }

    /// <summary>Keeps or forgets rows that aren't settings: which model, and what's agreed to. All of them or none.</summary>
    public async Task KeepAsync(IReadOnlyList<(string Id, string? Value)> rows, Guid? by, CancellationToken ct)
    {
        await using (var connection = await data.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            foreach (var (id, value) in rows)
            {
                await using var command = new NpgsqlCommand(value is null ? "DELETE FROM home.settings WHERE id = $1"
                    : "INSERT INTO home.settings (id, value, changed_by, changed_at) VALUES ($1, $2, $3, $4) ON CONFLICT (id) DO UPDATE SET value = excluded.value, changed_by = excluded.changed_by, changed_at = excluded.changed_at", connection, transaction);
                command.Parameters.Add(new() { Value = id });
                if (value is not null)
                {
                    command.Parameters.Add(new() { Value = value });
                    command.Parameters.Add(new() { Value = (object?)by ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
                    command.Parameters.Add(new() { Value = clock.GetUtcNow() });
                }

                await command.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        await TakeUpAsync(ct);
    }

    private bool IsOurs(string part) => part == ModuleSet.Home ? modules.IsFront : modules.Here.Any(m => m.Info.Id == part);

    /// <summary>What this container was started with, whatever has been chosen since.</summary>
    private string Beneath(Setting setting)
    {
        foreach (var provider in ((IConfigurationRoot)configuration).Providers.Reverse().Where(p => p != live))
        {
            if (provider.TryGet(setting.Key, out var value)) return setting.Read(value) ?? setting.Usual;
        }

        return setting.Usual;
    }
}

/// <summary>Takes up what's been changed in another container. Without the database, what was last read holds.</summary>
internal sealed class SettingsWatch(HouseholdSettings settings, TimeProvider clock, ILogger<SettingsWatch> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(Every, clock);
        var failing = false;
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                try
                {
                    await settings.TakeUpAsync(stopping);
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
