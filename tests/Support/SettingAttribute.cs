namespace Foyer.Tests;

/// <summary>Says that a test shows what this setting does, by its id. What holds of every setting is AllSettingsTests', which fails for one that no test names (ADR-0019).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
internal sealed class SettingAttribute(string id) : Attribute
{
    public string Id { get; } = id;
}
