namespace Prospera.Server.Transactions;

/// <summary>The form of a description that rules, search and duplicate checks compare: upper case, single spaces.</summary>
public static class MatchText
{
    public static string From(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
