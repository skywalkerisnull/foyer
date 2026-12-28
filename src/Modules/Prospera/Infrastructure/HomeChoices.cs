using System.Globalization;

namespace Prospera.Server.Infrastructure;

/// <summary>
/// The settings, as they are in force for the home. Everything that works something out from the household's records reads them here, and never from <see cref="ISettings"/>: what is worked out is
/// remembered and shown to everyone (<see cref="HouseholdMemory"/>), so it can't go by one person's choice. What may be a person's or a screen's own is read where they ask, and is part of the question.
/// </summary>
public sealed class HomeChoices(ISettings settings)
{
    internal T Get<T>(Setting<T> setting) => setting.Lowest <= SettingLevel.Household ? settings.Get(setting, Whom.Home)
        : throw new InvalidOperationException($"{setting.Id} can be a person's own. Read it where they ask, and make it part of the question.");

    /// <summary>
    /// Every setting of Prospera's with its value in force: two of these differ when any of them does, whether the home chose otherwise or whoever runs Foyer set a limit. It has all there are,
    /// so one that is added later is in it too.
    /// </summary>
    internal string InForce() => string.Join('\n', ProsperaSettings.All.Select(s => $"{s.Id}={Said(s)}"));

    private string Said(Setting setting) => setting switch
    {
        Setting<bool> s => Home(s) ? "true" : "false",
        Setting<int> s => Home(s).ToString(CultureInfo.InvariantCulture),
        Setting<string> s => Home(s),
        Setting<TimeSpan> s => Home(s).ToString("c", CultureInfo.InvariantCulture),
        Setting<TimeOnly> s => Home(s).ToString("O", CultureInfo.InvariantCulture),
        Setting<DayOfWeek> s => Home(s).ToString(),
        Setting<IReadOnlyList<int>> s => string.Join(',', Home(s)),
        Setting<IReadOnlyList<string>> s => string.Join(',', Home(s)),
        _ => throw new InvalidOperationException($"Nothing says how to compare {setting.Id}."),
    };

    private T Home<T>(Setting<T> setting) => settings.Get(setting, Whom.Home);
}
