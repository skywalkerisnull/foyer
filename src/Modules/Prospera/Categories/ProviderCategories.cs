using System.Collections.Frozen;
using Prospera.Contracts.V1;

namespace Prospera.Server.Categories;

/// <summary>A category of the household's, as far as a suggestion needs it.</summary>
internal sealed record KnownCategory(Guid Id, string Name, CategoryKind Kind);

/// <summary>
/// What a bank feed's own category for a payment is called here. Only ever a suggestion: nothing is sorted by it until somebody accepts it. The words are the public list many providers share
/// (https://plaid.com/documents/transactions-personal-finance-category-taxonomy.csv), whole or without the group in front, in any case and with any spacing. Anything else gives nothing: a word that
/// fits two of our categories, or says only "other", is no better than a guess.
/// </summary>
internal static class ProviderCategories
{
    /// <summary>Longer than any word of the list. What is longer isn't a category.</summary>
    public const int WordMax = 100;

    private static readonly (string Group, (string Word, string Ours)[] Words)[] Groups =
    [
        ("INCOME", [("WAGES", "Salary"), ("INTEREST_EARNED", "Interest"), ("DIVIDENDS", "Dividends")]),
        ("BANK_FEES", [("ATM_FEES", "Fees"), ("FOREIGN_TRANSACTION_FEES", "Fees"), ("INSUFFICIENT_FUNDS", "Fees"), ("OVERDRAFT_FEES", "Fees"), ("OTHER_BANK_FEES", "Fees"), ("INTEREST_CHARGE", "Loan interest")]),
        ("ENTERTAINMENT", [("MUSIC_AND_AUDIO", "Subscriptions"), ("TV_AND_MOVIES", "Subscriptions"), ("VIDEO_GAMES", "Hobbies")]),
        ("FOOD_AND_DRINK", [("GROCERIES", "Groceries"), ("COFFEE", "Eating out"), ("FAST_FOOD", "Eating out"), ("RESTAURANT", "Eating out"), ("VENDING_MACHINES", "Eating out"), ("BEER_WINE_AND_LIQUOR", "Alcohol")]),
        ("GENERAL_MERCHANDISE", [("CLOTHING_AND_ACCESSORIES", "Clothing"), ("GIFTS_AND_NOVELTIES", "Gifts"), ("SPORTING_GOODS", "Hobbies")]),
        ("HOME_IMPROVEMENT", [("HARDWARE", "Repairs"), ("REPAIR_AND_MAINTENANCE", "Repairs")]),
        ("MEDICAL", [("DENTAL_CARE", "Medical"), ("EYE_CARE", "Medical"), ("NURSING_CARE", "Medical"), ("PHARMACIES_AND_SUPPLEMENTS", "Medical"), ("PRIMARY_CARE", "Medical"), ("OTHER_MEDICAL", "Medical")]),
        ("PERSONAL_CARE", [("GYMS_AND_FITNESS_CENTERS", "Fitness"), ("HAIR_AND_BEAUTY", "Personal grooming")]),
        ("GENERAL_SERVICES", [("AUTOMOTIVE", "Registration and servicing"), ("CHILDCARE", "Childcare and school"), ("INSURANCE", "Insurance")]),
        ("TRANSPORTATION", [("GAS", "Fuel"), ("PUBLIC_TRANSIT", "Public transport"), ("TOLLS", "Tolls")]),
        ("TRAVEL", [("FLIGHTS", "Holidays"), ("LODGING", "Holidays")]),
        ("RENT_AND_UTILITIES", [("GAS_AND_ELECTRICITY", "Electricity and gas"), ("INTERNET_AND_CABLE", "Internet and phone"), ("TELEPHONE", "Internet and phone"), ("RENT", "Rent"), ("WATER", "Water")]),
    ];

    /// <summary>"Gas" alone is petrol where the list was written and a heating bill here, so it is only known with its group.</summary>
    private static readonly FrozenSet<string> OnlyWithGroup = FrozenSet.Create(StringComparer.Ordinal, "GAS");

    private static readonly FrozenDictionary<string, string> Ours = Groups
        .SelectMany(g => g.Words.SelectMany(w => OnlyWithGroup.Contains(w.Word) ? [KeyValuePair.Create($"{g.Group}_{w.Word}", w.Ours)]
            : new[] { KeyValuePair.Create($"{g.Group}_{w.Word}", w.Ours), KeyValuePair.Create(w.Word, w.Ours) }))
        .ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The names above, each once: every one is a starting category (<see cref="StarterCategories"/>).</summary>
    public static IReadOnlySet<string> Names { get; } = Ours.Values.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>A provider's word as it is kept: null when it says nothing, or can't be a category.</summary>
    public static string? Read(string? word) => word?.Trim() is { Length: > 0 and <= WordMax } its && !its.Any(char.IsControl) ? its : null;

    /// <summary>
    /// The household's category for a provider's word, or null when there is none to suggest. By name, so one that was renamed or archived isn't suggested. Income is only for money in and spending
    /// for money out: a refund could be of anything.
    /// </summary>
    public static Guid? Suggest(string? word, long amountCents, IEnumerable<KnownCategory> open)
    {
        if (amountCents == 0 || KeyOf(word) is not { } key || !Ours.TryGetValue(key, out var name)) return null;
        var kind = amountCents > 0 ? CategoryKind.Income : CategoryKind.Spending;
        var found = open.Where(c => c.Kind == kind && string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return found is [var only] ? only.Id : null;
    }

    /// <summary>A word as the list writes it: capitals, one underscore between words, "&amp;" as "and".</summary>
    private static string? KeyOf(string? word)
    {
        if (string.IsNullOrWhiteSpace(word) || word.Length > WordMax) return null;
        var letters = word.Replace("&", " and ", StringComparison.Ordinal).ToUpperInvariant().Select(c => char.IsAsciiLetter(c) ? c : ' ').ToArray();
        return string.Join('_', new string(letters).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
