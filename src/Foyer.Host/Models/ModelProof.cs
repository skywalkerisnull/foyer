using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Models;

/// <summary>
/// Goes with a question a part's container puts to the front: it's one of ours, for this home and just this question at just this address, once, within half a minute. Made with the keys the
/// containers share, so nothing outside can make one. Whether anyone is signed in doesn't come into it.
/// </summary>
internal sealed class ModelProof(IDataProtectionProvider keys, TimeProvider clock)
{
    public const string Header = "X-Foyer-Model-Question";
    private static readonly TimeSpan Lasts = TimeSpan.FromSeconds(30);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.model-question.v1");
    /// <summary>Those used, until they'd be too old anyway.</summary>
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> used = new();

    private sealed record Said(Guid Once, string Of, DateTimeOffset Until, Guid? Home);

    public string Make(string path, byte[] body) => protector.Protect(JsonSerializer.Serialize(new Said(Guid.NewGuid(), Of(path, body), clock.GetUtcNow() + Lasts, CurrentHome.Id)));

    /// <summary>Whether it's a proof at all, for the home this request is for, before the question it's for is read.</summary>
    public bool IsOne(string? header) => Read(header) is not null;

    /// <summary>Whether it's for this question and hasn't been used. It has now.</summary>
    public bool Take(string? header, string path, byte[] body)
    {
        if (Read(header) is not { } said || said.Of != Of(path, body)) return false;
        foreach (var (old, until) in used) if (until < clock.GetUtcNow()) used.TryRemove(old, out _);
        return used.TryAdd(said.Once, said.Until);
    }

    private Said? Read(string? header)
    {
        if (string.IsNullOrEmpty(header)) return null;
        try
        {
            return JsonSerializer.Deserialize<Said>(protector.Unprotect(header)) is { Home: { } home } said && home == CurrentHome.IdOrNone && said.Until >= clock.GetUtcNow() ? said : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static string Of(string path, byte[] body) => Convert.ToHexStringLower(SHA256.HashData([.. Encoding.UTF8.GetBytes(path + "\n"), .. body]));
}
