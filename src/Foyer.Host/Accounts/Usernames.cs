using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>A name to sign in with, made from what somebody is called. A passkey needs none; a password and a recovery code do, so everyone has one from the start and it's on the paper with their codes.</summary>
internal static class Usernames
{
    /// <summary>Those that would look like Foyer's own.</summary>
    private static readonly HashSet<string> Foyers = new(StringComparer.OrdinalIgnoreCase) { "admin", "administrator", "support", "accounts", "account", "foyer", "root", "system", "help", "security" };

    public static bool IsFoyers(string username) => Foyers.Contains(username);

    /// <summary>One nobody has.</summary>
    public static async Task<string> FreeAsync(AccountsDbContext db, string name, CancellationToken ct)
    {
        var plain = From(name, _ => false).TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').ToUpperInvariant();
        var taken = (await db.Accounts.Where(a => a.UsernameKey!.StartsWith(plain)).Select(a => a.UsernameKey!).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return From(name, taken.Contains);
    }

    /// <summary>Plain letters and figures: what anyone can type on any keyboard.</summary>
    /// <param name="name">What they're called.</param>
    /// <param name="taken">Whether somebody has it.</param>
    public static string From(string name, Func<string, bool> taken)
    {
        var plain = new string([.. name.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).Select(char.ToLowerInvariant).Where(char.IsAsciiLetterOrDigit)]);
        // A name in another alphabet, or of one letter.
        if (plain.Length < 2) plain = "person" + plain;
        plain = plain[..Math.Min(plain.Length, AccountRules.UsernameMax - 4)];
        for (var n = 1; ; n++)
        {
            var one = n == 1 ? plain : plain + n.ToString(CultureInfo.InvariantCulture);
            if (!IsFoyers(one) && !taken(one)) return one;
        }
    }
}
