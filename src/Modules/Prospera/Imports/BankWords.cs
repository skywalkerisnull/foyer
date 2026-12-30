using Prospera.Server.Data;
using Prospera.Server.Imports.Parsing;

namespace Prospera.Server.Imports;

/// <summary>The bank's own words for categories, as some files have them beside each row.</summary>
public static class BankWords
{
    private static readonly string[] ColumnNames = ["category", "categories"];

    /// <summary>The usual words of banks for the categories a new household starts with. Only where there is one meaning: anything else is asked.</summary>
    private static readonly Dictionary<string, string> Meanings = new (string Category, string Words)[]
    {
        ("Salary", "salary and wages, wages, salary or wages, pay"),
        ("Dividends", "dividend"),
        ("Rates", "council rates"),
        ("Repairs", "home repairs, repairs and maintenance, home maintenance"),
        ("Electricity and gas", "electricity, gas, energy, gas and electricity"),
        ("Internet and phone", "phone and internet, internet, phone, mobile and internet, telecommunications"),
        ("Groceries", "grocery, supermarkets, supermarket"),
        ("Eating out", "restaurants, dining out, cafes and restaurants, restaurants and cafes, restaurants and takeaway, takeaway, eating out and takeaway"),
        ("Fuel", "petrol, fuel and petrol, petrol stations"),
        ("Tolls", "toll, road tolls, road toll"),
        ("Medical", "health and medical, medical and health, doctors, pharmacy"),
        ("Fitness", "gym, gym and fitness, health and fitness"),
        ("Clothing", "clothes, clothing and shoes, clothing and accessories"),
        ("Personal grooming", "personal care, hair and beauty, hairdressers, health and beauty"),
        ("Gifts", "gifts and donations"),
        ("Childcare and school", "childcare, education and childcare"),
        ("Subscriptions", "subscription"),
        ("Professional memberships and events", "professional memberships, professional membership, professional events, professional development"),
        ("Holidays", "travel, holiday, travel and holidays"),
        ("Fees", "bank fees, fees and charges, fees and interest charges, bank fees and charges"),
    }.SelectMany(m => m.Words.Split(", ").Select(word => (Word: word, m.Category))).ToDictionary(m => m.Word, m => m.Category, StringComparer.Ordinal);

    /// <summary>The column that has them, by its name; null when none does.</summary>
    internal static int? Column(CsvRecord header)
    {
        var at = header.Cells.ToList().FindIndex(c => ColumnNames.Contains(Key(c)));
        return at < 0 ? null : at;
    }

    /// <summary>The word as it is shown: one line, without account numbers. Null when there is none, or it is too long to be one.</summary>
    internal static string? Read(string cell) => ImportText.Description(cell) is { Length: > 0 and <= BankCategoryEntity.NameMax } word ? word : null;

    /// <summary>The word as it is compared: neither capitals, spaces nor an ampersand make another word of it.</summary>
    public static string Key(string word) =>
        string.Join(' ', word.ToLowerInvariant().Replace("&", " and ", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Money moved between accounts has no category: <see cref="Transactions.PaymentLinker"/> finds both sides of it.</summary>
    public static bool IsTransfer(string word) => Key(word).Contains("transfer", StringComparison.Ordinal);

    /// <summary>The category with the same name, or with the one name the word plainly means; null when neither is there.</summary>
    /// <param name="word">The bank's word.</param>
    /// <param name="categories">Those in use, by name.</param>
    public static Guid? Meaning(string word, IReadOnlyList<(Guid Id, string Name)> categories)
    {
        var key = Key(word);
        // Two of one name, in different groups: it could be either.
        var same = Named(key);
        if (same.Count == 0 && Meanings.TryGetValue(key, out var meant)) same = Named(Key(meant));
        return same.Count == 1 ? same[0] : null;

        List<Guid> Named(string name) => [.. categories.Where(c => Key(c.Name) == name).Select(c => c.Id)];
    }
}
