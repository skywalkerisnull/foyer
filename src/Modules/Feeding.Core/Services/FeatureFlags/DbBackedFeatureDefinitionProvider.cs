using Microsoft.FeatureManagement;

namespace Feeding.Services.FeatureFlags;

/// <summary>
/// Microsoft.FeatureManagement provider that resolves feature definitions from
/// the DB-backed <see cref="IFeatureFlagStore"/> (config defaults overlaid with
/// persisted overrides), so <c>IFeatureManager</c> reflects live DB state.
///
/// Boolean on/off maps onto the framework's reserved <c>"AlwaysOn"</c> sentinel
/// filter — the same shorthand the built-in configuration provider emits for a
/// <c>"Feature": true</c> entry. Registered <b>before</b> <c>AddFeatureManagement()</c>
/// in Program.cs so the library's <c>TryAdd</c> of the default configuration
/// provider is a no-op and this one wins. See ADR-0005.
/// </summary>
public sealed class DbBackedFeatureDefinitionProvider : IFeatureDefinitionProvider
{
    private const string AlwaysOnFilter = "AlwaysOn";

    private readonly IFeatureFlagStore _store;

    public DbBackedFeatureDefinitionProvider(IFeatureFlagStore store) => _store = store;

    public async Task<FeatureDefinition> GetFeatureDefinitionAsync(string featureName)
        => Build(featureName, await _store.IsEnabledAsync(featureName));

    public async IAsyncEnumerable<FeatureDefinition> GetAllFeatureDefinitionsAsync()
    {
        foreach (var flag in FeatureFlagCatalog.RuntimeFlags)
        {
            yield return Build(flag.Key, await _store.IsEnabledAsync(flag.Key));
        }
    }

    private static FeatureDefinition Build(string name, bool enabled) => new()
    {
        Name = name,
        EnabledFor = enabled
            ? new[] { new FeatureFilterConfiguration { Name = AlwaysOnFilter } }
            : Array.Empty<FeatureFilterConfiguration>(),
    };
}
