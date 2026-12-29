namespace Potager.UnitTests;

/// <summary>Settings as a home has them: what we'd have fixed, but for what's chosen.</summary>
internal sealed class Chosen(params (Setting Setting, object Value)[] chosen) : ISettings
{
    public T Get<T>(Setting<T> setting, Whom whom = default) => chosen.Where(c => c.Setting.Id == setting.Id).Select(c => (T)c.Value).DefaultIfEmpty(setting.Of(setting.Usual)).First();
}
