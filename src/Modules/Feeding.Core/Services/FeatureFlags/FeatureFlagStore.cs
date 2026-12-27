using System.Collections.Concurrent;
using Feeding.Data;
using Feeding.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Feeding.Services.FeatureFlags;

/// <summary>
/// Singleton implementation of <see cref="IFeatureFlagStore"/>. Overrides are
/// persisted as <c>AppSettings</c> rows (key prefix <see cref="FeatureFlagKeys.OverrideKeyPrefix"/>)
/// and cached in memory; defaults come from the <c>FeatureManagement</c> config
/// section, falling back to the <see cref="FeatureFlagCatalog"/>. See ADR-0005.
/// </summary>
public sealed class FeatureFlagStore : IFeatureFlagStore, IKeptInMemory
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IConfiguration _config;
    private readonly IRealTimeService _realTime;
    private readonly ILogger<FeatureFlagStore> _logger;

    // Only keys with an explicit override appear here; absence = use the default.
    private readonly ConcurrentDictionary<string, bool> _overrides = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private volatile bool _loaded;

    public FeatureFlagStore(
        IDbContextFactory<FeedingContext> contextFactory,
        IConfiguration config,
        IRealTimeService realTime,
        ILogger<FeatureFlagStore> logger)
    {
        _contextFactory = contextFactory;
        _config = config;
        _realTime = realTime;
        _logger = logger;
    }

    public bool GetDefault(string key)
    {
        // Config wins as the "shipped" default; otherwise the catalog default.
        var configured = _config.GetValue<bool?>($"FeatureManagement:{key}");
        if (configured.HasValue) return configured.Value;
        return FeatureFlagCatalog.Find(key)?.Default ?? false;
    }

    public async Task<bool> IsEnabledAsync(string key)
    {
        await EnsureLoadedAsync();
        return _overrides.TryGetValue(key, out var v) ? v : GetDefault(key);
    }

    public async Task<bool?> GetOverrideAsync(string key)
    {
        await EnsureLoadedAsync();
        return _overrides.TryGetValue(key, out var v) ? v : null;
    }

    public async Task SetOverrideAsync(string key, bool? value)
    {
        await EnsureLoadedAsync();
        var rowKey = FeatureFlagKeys.OverrideKeyPrefix + key;

        using (var context = _contextFactory.CreateDbContext())
        {
            var existing = await context.AppSettings.FirstOrDefaultAsync(s => s.Key == rowKey);

            if (value is null)
            {
                // Clear the override — fall back to the configured default.
                if (existing is not null)
                {
                    context.AppSettings.Remove(existing);
                    await context.SaveChangesAsync();
                }
                _overrides.TryRemove(key, out _);
            }
            else
            {
                var text = value.Value ? "true" : "false";
                if (existing is not null)
                {
                    existing.Value = text;
                    existing.UpdatedAt = DateTime.UtcNow;
                }
                else
                {
                    context.AppSettings.Add(new AppSetting
                    {
                        Key = rowKey,
                        Value = text,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow,
                    });
                }
                await context.SaveChangesAsync();
                _overrides[key] = value.Value;
            }
        }

        _logger.LogInformation("Feature flag {Key} override set to {Value}", key, value);

        // Propagate to every connected circuit so open sessions re-evaluate
        // immediately, no restart (ADR-0005).
        await _realTime.NotifyDataChanged();
    }

    private async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        await _loadGate.WaitAsync();
        try
        {
            if (_loaded) return;
            await LoadAsync(CancellationToken.None);
            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>Reads the overrides again after another program changed one.</summary>
    public async Task ReloadAsync(CancellationToken ct)
    {
        await _loadGate.WaitAsync(ct);
        try
        {
            await LoadAsync(ct);
            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        using var context = _contextFactory.CreateDbContext();
        var rows = await context.AppSettings.AsNoTracking()
            .Where(s => s.Key.StartsWith(FeatureFlagKeys.OverrideKeyPrefix))
            .ToListAsync(ct);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var key = row.Key.Substring(FeatureFlagKeys.OverrideKeyPrefix.Length);
            if (!bool.TryParse(row.Value, out var b)) continue;
            _overrides[key] = b;
            found.Add(key);
        }

        // One that's been cleared goes back to its default.
        foreach (var gone in _overrides.Keys.Where(k => !found.Contains(k))) _overrides.TryRemove(gone, out _);
    }
}
