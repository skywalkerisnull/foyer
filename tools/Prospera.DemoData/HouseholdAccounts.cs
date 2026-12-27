using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>The accounts of a household that was loaded earlier.</summary>
/// <param name="FirstName">What the first person's accounts call them, whatever their name is now.</param>
/// <param name="SecondName">What the second person's accounts call them.</param>
internal sealed record HouseholdAccounts(IReadOnlyDictionary<AccountKey, Account> Accounts, string FirstName, string SecondName)
{
    /// <summary>What the budget needs, beside the three everyday accounts.</summary>
    public static readonly AccountKey[] ForBudget = [Card, Rainy, HomeLoan, Offset, UnitLoan, CarLoan, Funds];

    /// <summary>What the forecast needs, beside the three everyday accounts.</summary>
    public static readonly AccountKey[] ForForecast = [.. ForBudget, Home, Unit, Car, FirstSuper, SecondSuper];

    private static string NameOf(AccountKey key, string first, string second) => key switch
    {
        Card => AccountNames.Card,
        Rainy => AccountNames.Rainy,
        HomeLoan => AccountNames.HomeLoan,
        Offset => AccountNames.Offset,
        UnitLoan => AccountNames.UnitLoan,
        CarLoan => AccountNames.CarLoan,
        Funds => AccountNames.Funds,
        Home => AccountNames.Home,
        Unit => AccountNames.Unit,
        Car => second + AccountNames.CarOf,
        FirstSuper => first + AccountNames.SuperOf,
        SecondSuper => second + AccountNames.SuperOf,
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    /// <summary>The household's accounts by the names they were loaded with. Refused, naming each that can't be used.</summary>
    /// <param name="orClosed">Whether one of <paramref name="wanted"/> may have been closed since; it is then left out.</param>
    public static async Task<HouseholdAccounts> FindAsync(ProsperaApi api, IReadOnlyCollection<AccountKey> wanted, CancellationToken ct, bool orClosed = false)
    {
        var all = (await api.GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true", ct)).Accounts;
        var found = new Dictionary<AccountKey, Account>();
        var problems = new List<string>();
        void Find(AccountKey key, string called, Func<Account, bool> matches, bool mayBeClosed = false)
        {
            var named = all.Where(matches).ToList();
            var open = named.Where(a => a.ClosedOn is null).ToList();
            if (open.Count == 1) found[key] = open[0];
            else if (open.Count > 1 || named.Count == 0 || !mayBeClosed) problems.Add(open.Count > 1 ? $"{called} is the name of more than one account" : named.Count > 0 ? $"{called} is closed" : $"{called} is missing or has another name");
        }

        void Named(AccountKey key, string name) => Find(key, $"\"{name}\"", a => a.Name == name, orClosed && key != Joint);

        // The people may have been renamed since, and their accounts keep the names they had.
        void Everyday(AccountKey key, string bank, string whose) => Find(key, $"The {whose} person's \"... everyday\" account at {bank}",
            a => a.Kind == AccountKind.Transaction && a.Institution == bank && a.Name != AccountNames.Joint && a.Name.EndsWith(AccountNames.EverydayOf, StringComparison.Ordinal));

        Named(Joint, AccountNames.Joint);
        Everyday(First, AccountNames.FirstBank, "first");
        Everyday(Second, AccountNames.SecondBank, "second");
        // The rest by what the second person's everyday account calls them, where that is part of the name.
        var (one, two) = (NameIn(found.GetValueOrDefault(First)), NameIn(found.GetValueOrDefault(Second)));
        foreach (var key in wanted) Named(key, NameOf(key, one, two));
        if (problems.Count > 0) throw new RefusedException($"This isn't the invented household as it was loaded, so nothing was added: {string.Join("; ", problems)}.");

        foreach (var key in new[] { First, Second })
        {
            if (found[key].Owners.Count != 1) problems.Add($"\"{found[key].Name}\" has more than one owner");
        }

        foreach (var key in new[] { Joint, Card }.Where(found.ContainsKey))
        {
            if (found[key].Owners.Count < 2) problems.Add($"\"{found[key].Name}\" has one owner");
        }

        if (problems.Count == 0 && found[First].Owners[0].PersonId == found[Second].Owners[0].PersonId) problems.Add("both everyday accounts have the same owner");
        if (problems.Count > 0) throw new RefusedException($"The accounts' owners have changed, so it wouldn't come out as meant and nothing was added: {string.Join("; ", problems)}.");
        return new(found, one, two);

        static string NameIn(Account? everyday) => everyday?.Name[..^AccountNames.EverydayOf.Length] ?? "...";
    }
}
