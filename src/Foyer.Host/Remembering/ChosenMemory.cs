using System.Diagnostics.CodeAnalysis;
using StackExchange.Redis;

namespace Foyer.Host.Remembering;

/// <summary>
/// Where what's remembered of homes is kept besides each container's own memory, as the server's files say: nowhere, or in Valkey (ADR-0028, section 7). Only they say it, as it's about what there is to run. Nothing is only there,
/// so when it can't be used Foyer says why and does without.
/// </summary>
internal sealed class ChosenMemory
{
    public const string Section = "Memory", Alone = "memory", InValkey = "valkey";

    public ChosenMemory(IConfiguration configuration)
    {
        if (TryRead(configuration, out var valkey, out var doubt)) Valkey = valkey;
        else Doubt = doubt;
    }

    /// <summary>How to reach it, or null for none.</summary>
    public ConfigurationOptions? Valkey { get; }

    /// <summary>Why it isn't used though it was asked for, by the name of the variable that's wrong and never what's in it.</summary>
    public string? Doubt { get; }

    public static bool TryRead(IConfiguration configuration, out ConfigurationOptions? valkey, [NotNullWhen(false)] out string? doubt)
    {
        (valkey, doubt) = (null, null);
        switch (Read(configuration, "Store")?.ToLowerInvariant() ?? Alone)
        {
            case Alone: return true;
            case InValkey: break;
            default:
                doubt = $"{Variable("Store")} isn't one of {Alone}, {InValkey}.";
                return false;
        }

        // What's kept there can be opened only with the key that wrote it. Without a folder for them each container makes its own, and a new one each time it starts.
        if (configuration["DataProtection:KeysPath"] is not { Length: > 0 }) doubt = "DataProtection__KeysPath is empty. What's in Valkey is locked with Foyer's keys, so they have to be in a folder that every container has.";
        else if (Read(configuration, "Address") is not { } address) doubt = $"{Variable("Address")} is empty. It says where Valkey is, such as valkey:6379.";
        else if (Parse(address) is not { EndPoints.Count: > 0 } options) doubt = $"{Variable("Address")} isn't an address such as valkey:6379.";
        else
        {
            if (Read(configuration, "Password") is { } password) options.Password = password;
            // A page never waits for it: what isn't there at once is read from the database.
            (options.AbortOnConnectFail, options.ConnectTimeout, options.AsyncTimeout, options.SyncTimeout) = (false, 2_000, 500, 500);
            (options.BacklogPolicy, options.ClientName) = (BacklogPolicy.FailFast, "foyer");
            // Only what every version and every other server of this kind knows.
            (options.AllowAdmin, options.SetClientLibrary, options.ConfigurationChannel) = (false, false, "");
            valkey = options;
        }

        return doubt is null;
    }

    private static ConfigurationOptions? Parse(string address)
    {
        try
        {
            return ConfigurationOptions.Parse(address);
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return null;
        }
    }

    private static string? Read(IConfiguration configuration, string name) => configuration[$"{Section}:{name}"] is { Length: > 0 } said && !string.IsNullOrWhiteSpace(said) ? said.Trim() : null;
    private static string Variable(string name) => $"{Section}__{name}";
}
