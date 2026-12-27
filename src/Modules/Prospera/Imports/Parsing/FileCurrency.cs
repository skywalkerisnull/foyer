using System.Text.RegularExpressions;

namespace Prospera.Server.Imports.Parsing;

/// <summary>What a file says its amounts are in. Everything here is Australian dollars, so an amount in anything else is never read as if it were.</summary>
internal static partial class FileCurrency
{
    private const string Unnamed = "a currency other than Australian dollars";

    /// <summary>For a file whose rows are in more than one, none of them ours.</summary>
    public const string Several = "currencies other than Australian dollars";

    private static readonly string[] Ours = ["", "AUD", "$", "A$", "AU$", "AUSTRALIAN DOLLAR", "AUSTRALIAN DOLLARS"];

    /// <summary>Null for Australian dollars, or when nothing is said. Otherwise its code, or words for one that isn't a code: never what the file has.</summary>
    public static string? Other(string? said)
    {
        var plain = said?.Trim().ToUpperInvariant() ?? "";
        return Ours.Contains(plain) ? null : IsCode(plain) ? plain : Unnamed;
    }

    /// <summary>As <see cref="Other"/>, for the name of a column of amounts: "Amount (USD)".</summary>
    public static string? OtherInName(string name) => AtEnd().Match(name.Trim()) is { Success: true } found ? Other(found.Groups["code"].Value) : null;

    public static ImportFileException Refused(string other) => new($"This file is in {other}. Prospera only keeps Australian dollars.");

    /// <summary>For one amount among others that can be read.</summary>
    public static string Problem(string other) => IsCode(other) ? $"The amount is in {other}, not Australian dollars." : $"The amount is in {other}.";

    private static bool IsCode(string text) => text.Length == 3 && text.All(char.IsAsciiLetterUpper);

    // Only the codes a bank here is likely to have: a column's name can end in any other three letters.
    [GeneratedRegex(@"[\s(\[](?<code>AUD|USD|NZD|GBP|EUR|JPY|CNY|HKD|SGD|CAD|CHF|INR|IDR|THB|MYR|PHP|VND|KRW|TWD|FJD|PGK|XPF|ZAR|AED|SEK|NOK|DKK|PLN|BRL|MXN|TRY|ILS)[)\]]?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AtEnd();
}
