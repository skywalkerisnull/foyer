namespace Foyer.Tests;

/// <summary>What's usual of every setting, but for what a test says and what the device's cookies do: <c>new Chosen().With(setting, value)</c>.</summary>
internal sealed class Chosen : ISettings
{
    private readonly Dictionary<string, object> said = [];

    public Chosen With<T>(Setting<T> setting, T value) where T : notnull
    {
        said[setting.Id] = value;
        return this;
    }

    public T Get<T>(Setting<T> setting, Whom whom = default) =>
        setting.Cookie is { } cookie && setting.Read(whom.Device?.Cookies[cookie]) is { } kept ? setting.Of(kept)
        : said.TryGetValue(setting.Id, out var value) ? (T)value : setting.Of(setting.Usual);
}
