namespace Feeding.Services.FeatureFlags;

/// <summary>
/// DB-backed source of truth for runtime feature-flag state (ADR-0005).
///
/// Effective value = the persisted override if one exists, otherwise the
/// configured default (the <c>FeatureManagement</c> config section) or the
/// catalog default. Overrides live as <c>AppSettings</c> rows keyed
/// <c>FeatureFlag:{key}</c>, are cached in memory, and a change pushes to all
/// connected circuits via <see cref="IRealTimeService.NotifyDataChanged"/> so
/// open sessions re-evaluate without a restart.
///
/// Backs both the custom <c>IFeatureDefinitionProvider</c> (so
/// <c>IFeatureManager</c> reflects DB state) and the admin toggle UI.
/// </summary>
public interface IFeatureFlagStore
{
    /// <summary>Effective on/off value (override ?? default).</summary>
    Task<bool> IsEnabledAsync(string key);

    /// <summary>The persisted override, or <c>null</c> when the default is in effect.</summary>
    Task<bool?> GetOverrideAsync(string key);

    /// <summary>The configured/catalog default, ignoring any override.</summary>
    bool GetDefault(string key);

    /// <summary>Set an override; pass <c>null</c> to clear it and fall back to the default.</summary>
    Task SetOverrideAsync(string key, bool? value);
}
