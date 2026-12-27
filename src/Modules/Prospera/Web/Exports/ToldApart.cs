using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>
/// Names for the files. Two people, accounts, envelopes or goals may have one name, and in a file nothing else says which is which:
/// "Everyday (ends 1234)", or else "Trip (1)" and "Trip (2)" in the order they were added.
/// </summary>
internal static class ToldApart
{
    /// <param name="items">Each thing's id, its name, and what else tells it from others, if anything.</param>
    /// <returns>A name for each id, all different. A name that only one has stays as it is.</returns>
    public static IReadOnlyDictionary<string, string> Names(IEnumerable<(string Id, string Name, string Detail)> items)
    {
        // Ids are in the order things were added.
        var groups = items.OrderBy(i => i.Id, StringComparer.Ordinal).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var taken = groups.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>();
        foreach (var group in groups)
        {
            if (group.Count() == 1)
            {
                names[group.First().Id] = group.First().Name;
                continue;
            }

            foreach (var (id, name, detail) in group)
            {
                var free = detail.Length > 0 && group.Count(i => i.Detail == detail) == 1 ? $"{name} ({detail})" : "";
                for (var number = 1; free.Length == 0 || !taken.Add(free); number++) free = string.Create(CultureInfo.InvariantCulture, $"{name} ({number})");
                names[id] = free;
            }
        }

        return names;
    }

    /// <summary>The household with its people and accounts told apart.</summary>
    public static async Task<HouseholdNames> LoadAsync(ProsperaApiClient api, CancellationToken ct) => (await HouseholdNames.LoadAsync(api, ct)).With(
        accounts => Names(accounts.Select(a => (a.Id, a.Name, a.LastFour.Length > 0 ? $"ends {a.LastFour}" : ""))), people => Names(people.Select(p => (p.Id, p.DisplayName, ""))));

    /// <summary>A budget called what its person is.</summary>
    public static Budget Of(Budget budget, HouseholdNames names)
    {
        var told = budget.Clone();
        if (names.People.FirstOrDefault(p => p.Id == budget.PersonId) is { } person) told.Name = person.DisplayName;
        return told;
    }
}
