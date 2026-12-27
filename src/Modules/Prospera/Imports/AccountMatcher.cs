using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Imports;

/// <summary>An account as matching sees it.</summary>
/// <param name="CanImport">Open, with its balance from transactions.</param>
public sealed record MatchAccount(Guid Id, string Name, string? LastFour, AccountKind Kind, bool CanImport);

/// <summary>What a file says, its number and BSB already as fingerprints.</summary>
public sealed record MatchFile(string? NumberPrint, string? BsbPrint, string? LastFour, AccountKind? Kind, bool FromFileName);

/// <summary>The account a file is from, when that is settled; otherwise why it might not be obvious.</summary>
public sealed record Matched(Guid? AccountId, ImportAccountMatch How, string Note = "");

/// <summary>
/// Settles which account a file is from. Certain: its full number was confirmed for that account before. Looks like: exactly one
/// account, closed ones counted, fits by last four digits and kind, and it can take a file. Otherwise someone is asked.
/// </summary>
public static class AccountMatcher
{
    public static Matched Match(MatchFile file, IReadOnlyList<MatchAccount> accounts, IReadOnlyList<AccountNumberEntity> numbers)
    {
        var known = Known(file, numbers).Select(n => n.AccountId).Distinct().ToList();
        if (known.Count == 1 && accounts.FirstOrDefault(a => a.Id == known[0]) is { } before)
        {
            if (before.CanImport) return new(before.Id, ImportAccountMatch.Certain);
            return new(null, ImportAccountMatch.Unspecified, $"This file's number was last imported into {before.Name}, which can't take a file now.");
        }

        if (known.Count > 1 || file.LastFour is null) return new(null, ImportAccountMatch.Unspecified);
        var fits = accounts.Where(a => a.LastFour == file.LastFour && SameFamily(file.Kind, a.Kind) && !HasOtherNumber(file, a.Id, numbers)).ToList();
        if (fits is [{ CanImport: true } only]) return new(only.Id, ImportAccountMatch.LooksLike);
        if (fits.Count == 0) return new(null, ImportAccountMatch.Unspecified);
        return new(null, ImportAccountMatch.Unspecified, fits.Count == 1
            ? $"{fits[0].Name} ends {file.LastFour}, but it can't take a file now."
            : fits.Exists(a => !a.CanImport) ? $"More than one account ends {file.LastFour}, counting those that can't take a file now." : "");
    }

    /// <summary>How the file disagrees with what is known of an account; empty when it doesn't.</summary>
    public static string Mismatch(MatchFile file, MatchAccount account, IReadOnlyList<AccountNumberEntity> numbers)
    {
        if (Known(file, numbers).Any(n => n.AccountId == account.Id)) return "";
        // Digits from a file's name are only a hint.
        if (file.LastFour is not null && !file.FromFileName && account.LastFour is { Length: > 0 } && account.LastFour != file.LastFour)
        {
            return $"The file says its account ends {file.LastFour}. {account.Name} ends {account.LastFour}.";
        }

        return HasOtherNumber(file, account.Id, numbers) ? $"This file's number is not the one imported into {account.Name} before." : "";
    }

    /// <summary>The stored numbers that are the file's.</summary>
    private static IEnumerable<AccountNumberEntity> Known(MatchFile file, IReadOnlyList<AccountNumberEntity> numbers) =>
        file.NumberPrint is null ? [] : numbers.Where(n => n.NumberPrint == file.NumberPrint && (n.BsbPrint is null || file.BsbPrint is null || n.BsbPrint == file.BsbPrint));

    private static bool HasOtherNumber(MatchFile file, Guid accountId, IReadOnlyList<AccountNumberEntity> numbers) =>
        file.NumberPrint is not null && numbers.Any(n => n.AccountId == accountId) && !Known(file, numbers).Any(n => n.AccountId == accountId);

    /// <summary>Banks are loose with savings, offset and everyday, so those are one family; cards and loans are others.</summary>
    private static bool SameFamily(AccountKind? file, AccountKind account) => file is not { } kind || Family(kind) == Family(account);

    private static int Family(AccountKind kind) => kind switch
    {
        AccountKind.CreditCard => 1,
        AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan => 2,
        _ => 0,
    };
}
