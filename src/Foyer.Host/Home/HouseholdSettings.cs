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
        Setting.Flag("home.assistants", AssistantsOn, "Assistants", "Off, none can connect or do anything. What each was allowed is kept for when it's back on.", on: true),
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

/// <summary>Reads and writes <c>home.settings</c>, and keeps this container's configuration in step with it.</summary>
internal sealed class HouseholdSettings(NpgsqlDataSource data, ModuleSet modules, IConfiguration configuration, LiveSettings live, TimeProvider clock, ILogger<HouseholdSettings> log)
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
                if (rows.GetValueOrDefault(setting.Id) is not { } row || (row.Value ?? (IsOurs(part) ? null : row.Usual)) is not { } value) continue;
                if (setting.Read(value) is { } good) chosen[setting.Key] = good;
                else if (!live.TryGet(setting.Key, out _)) log.LogDebug("What's kept for {Setting} isn't one it can have in this version.", setting.Id);
            }

            live.Apply(chosen);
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

    /// <summary>Keeps a choice. One that's what is usual isn't kept, so the setting follows its part again.</summary>
    public async Task ChooseAsync(Setting setting, string value, Guid? by, CancellationToken ct)
    {
        await using (var command = data.CreateCommand("""
            INSERT INTO home.settings AS s (id, value, changed_by, changed_at) VALUES ($1, nullif($2, $3), $4, $5)
            ON CONFLICT (id) DO UPDATE SET value = nullif($2, coalesce(s.usual, $3)), changed_by = excluded.changed_by, changed_at = excluded.changed_at
            """))
        {
            command.Parameters.Add(new() { Value = setting.Id });
            command.Parameters.Add(new() { Value = value });
            command.Parameters.Add(new() { Value = setting.Usual });
            command.Parameters.Add(new() { Value = (object?)by ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
            command.Parameters.Add(new() { Value = clock.GetUtcNow() });
            await command.ExecuteNonQueryAsync(ct);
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
                catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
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
