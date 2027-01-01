using System.Text.RegularExpressions;
using Foyer.Host.Auth;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Notifications;

/// <summary>
/// Which addresses can be sent to a phone: a page of this Foyer's, path and query. Never another site's, a piece of a page, a file, the API, signing in or out, or one with something in it that lets
/// whoever has it in. Whether the page is there, and is theirs, is asked when it's opened. Pure.
/// </summary>
internal static partial class PageAddress
{
    public const int Longest = 1000;
    private static readonly Uri Here = new("https://foyer.invalid");
    private static readonly string[] NotPages = ["v1", "mcp", "health", "error", "denied", "send", "hubs", "offline"];

    /// <summary>The address as a browser would read it, or null when it isn't one to send.</summary>
    public static string? Of(string? given)
    {
        if (given is not { Length: > 0 and <= Longest } || !ComeBack.IsOurs(given) || given.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')) return null;
        if (!Uri.TryCreate(Here, given, out var at) || at.Host != Here.Host || at.Scheme != Here.Scheme || !ComeBack.IsOurs(at.PathAndQuery) || at.PathAndQuery.Length > Longest) return null;
        // Read as whoever routes it may: an encoded slash parts pieces too.
        var pieces = Uri.UnescapeDataString(at.AbsolutePath).Split('/', '\\')[1..];
        var last = pieces.Length > 1 && pieces[^1].Length == 0 ? pieces[..^1] : pieces;
        if (pieces[0].Length == 0 && pieces.Length > 1 || last.Length > 1 && last.Any(p => p.Length == 0) || last.Any(p => p is "." or ".." || p.StartsWith('_') || p.StartsWith('.') || p.Any(char.IsControl))) return null;
        // At the front or in a part, which has an API and hubs of its own.
        if (last.Take(2).Any(p => NotPages.Contains(p, StringComparer.OrdinalIgnoreCase)) || last[0].StartsWith("sign", StringComparison.OrdinalIgnoreCase) || IsFile().IsMatch(last[^1])) return null;
        if (ComeBack.IsFragment(at.AbsolutePath) || last is ["attention", _, ..] || QueryHelpers.ParseQuery(at.Query).Keys.Any(LetsIn().IsMatch)) return null;
        return at.PathAndQuery;
    }

    /// <summary>What it's called in the notification. Not the page's own title: a locked phone would show a medicine's name or an account's, and the page may not be open to whoever it's sent to.</summary>
    public static string Title(string part, ModuleSet modules) => Title(modules.Known.FirstOrDefault(m => m.Id == part));
    public static string Title(ModuleInfo? part) => $"A page in {part?.Name ?? "Foyer"}";

    [GeneratedRegex(@"\.[a-z0-9]{1,12}$", RegexOptions.IgnoreCase)]
    private static partial Regex IsFile();

    /// <summary>Names a key, or what comes back from signing in somewhere, goes by.</summary>
    [GeneratedRegex("token|secret|password|signature|ticket|credential|^(code|state|key|sig|nonce|auth|session_state|__.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex LetsIn();
}
