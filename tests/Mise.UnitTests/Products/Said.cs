using Microsoft.Extensions.Options;

namespace Mise.UnitTests;

/// <summary>Options that stay as they were given.</summary>
internal sealed class Said<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
