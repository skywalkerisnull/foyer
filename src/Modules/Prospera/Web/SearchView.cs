using Prospera.Contracts.V1;
using SearchHit = Prospera.Contracts.V1.SearchHit;

namespace Prospera.Server.Web;

/// <summary>One row of the results: what it is, what it is called, and where it leads.</summary>
public sealed record SearchRow(string Href, string Icon, string Title, string What, long? Cents = null, bool Flow = false, string Per = "", IReadOnlyList<string>? Facts = null, IReadOnlyList<string>? PersonIds = null, bool Joint = false);

/// <summary>A heading and its rows. <see cref="MoreHref"/> leads to the rest, where there are more than are shown.</summary>
public sealed record SearchSection(string Id, string Title, int Total, IReadOnlyList<SearchRow> Rows, string? MoreHref = null, string MoreLabel = "");

/// <summary>What /search shows for some text.</summary>
public sealed record SearchView(string Text, IReadOnlyList<SearchSection> Sections, IReadOnlyList<Person> People)
{
    private const int FewPlaces = 4;

    public int Total => Sections.Sum(s => s.Total);

    /// <summary>For a screen reader, and above the results.</summary>
    public string Status => Text.Length == 0 ? "" : Total switch
    {
        0 => "Nothing found.",
        1 => "1 result.",
        _ => FormattableString.Invariant($"{Total:N0} results."),
    };

    /// <summary>
    /// Searches for <paramref name="typed"/>. Nothing typed asks nothing. Someone who may not change records isn't offered a page that is only
    /// for that: what was found leads to the list it is in instead.
    /// </summary>
    internal static async Task<SearchView> ForAsync(ProsperaApiClient api, string? typed, bool mayChange, CancellationToken ct)
    {
        var text = (typed ?? "").Trim();
        if (text.Length > Search.SearchTerms.TextMax) text = text[..Search.SearchTerms.TextMax].Trim();
        if (text.Length == 0) return new("", [], []);

        var found = await api.SearchAsync(new() { Text = text }, ct);
        var people = found.Groups.Count > 0 ? await api.ListPeopleAsync(ct) : [];
        var sections = found.Groups.Select(g => Section(g, text, mayChange)).ToList();
        var (places, total, rank) = SearchPlaces.Find(text, FewPlaces, mayChange);
        if (total > 0)
        {
            var go = new SearchSection("places", "Pages and actions", places.Count, [.. places.Select(p => new SearchRow(p.Href, p.Icon, p.Label, ""))]);
            // Ahead of the records only when what was typed is its name, or the start of it.
            sections.Insert(rank <= Search.SearchTerms.Start ? 0 : sections.Count, go);
        }

        return new(text, sections, people);
    }

    private static SearchSection Section(SearchGroup group, string text, bool mayChange)
    {
        var (id, title, all) = group.Kind switch
        {
            SearchKind.Account => ("accounts", "Accounts and loans", "/prospera/accounts"),
            SearchKind.Holding => ("shares", "Shares", "/prospera/shares"),
            SearchKind.Transaction => ("transactions", "Transactions", new TransactionFilter { Search = text }.Url()),
            SearchKind.Bill => ("bills", "Bills and income", "/prospera/recurring"),
            SearchKind.Envelope => ("envelopes", "Envelopes", "/prospera/week"),
            SearchKind.Category => ("categories", "Categories", "/prospera/categories"),
            SearchKind.Goal => ("goals", "Goals", "/prospera/goals"),
            SearchKind.WhatIf => ("whatifs", "What-ifs", "/prospera/whatif"),
            _ => ("people", "People", "/prospera/people"),
        };
        var more = group.Total > group.Hits.Count;
        var label = group.Kind == SearchKind.Transaction
            ? FormattableString.Invariant($"See all {group.Total:N0}")
            : FormattableString.Invariant($"{group.Total - group.Hits.Count} more in {title.ToLowerInvariant()}");
        return new(id, title, group.Total, [.. group.Hits.Select(h => Row(group.Kind, h)).Select(r => mayChange || !AppPages.Changes(r.Href.Split('?', '#')[0]) ? r : r with { Href = all })], more ? all : null, more ? label : "");
    }

    private static SearchRow Row(SearchKind kind, SearchHit hit)
    {
        long? cents = hit.HasAmountCents ? hit.AmountCents : null;
        var date = hit.Date is null ? "" : DayText.Short(hit.Date);
        var id = Uri.EscapeDataString(hit.Id);
        return kind switch
        {
            SearchKind.Account => new($"/prospera/accounts/{id}", "accounts", hit.Name, AccountText.Name(hit.AccountKind), cents,
                Facts: Facts(hit.Context, hit.Inactive ? "Closed" : ""), PersonIds: hit.PersonIds, Joint: hit.Joint),
            SearchKind.Holding => new(ShareText.Link(Uri.EscapeDataString(hit.AccountId), id), "shares", hit.Name, date.Length > 0 ? $"Entry, {date}" : hit.Context, cents,
                Facts: Facts(date.Length > 0 ? hit.Context : "", hit.AccountName, hit.Inactive ? "Sold" : ""), PersonIds: hit.PersonIds, Joint: hit.Joint),
            SearchKind.Transaction => new($"/prospera/transactions/{id}", "list", hit.Name, "Transaction", cents, Flow: true,
                Facts: Facts(date, hit.AccountName, hit.Context)),
            SearchKind.Bill => new(RecurringForms.Url(null, ("edit", hit.Id)), "repeat", hit.Name, BillName(hit.RecurringKind), cents is { } c ? Math.Abs(c) : null,
                Facts: Facts(hit.Inactive ? "Ended" : $"Next due {date}", hit.AccountName), PersonIds: hit.PersonIds),
            SearchKind.Envelope => new($"/prospera/week/envelopes/{id}", "budget", hit.Name, "Envelope", cents, Per: "a week", PersonIds: hit.PersonIds, Joint: hit.Joint),
            SearchKind.Category => new(new TransactionFilter { CategoryId = hit.Id }.Url(), "tag", hit.Name, "Category", Facts: Facts(hit.Context)),
            SearchKind.Goal => new($"/prospera/goals/{id}", "flag", hit.Name, "Goal", cents, Per: "target", Facts: Facts(hit.AccountName)),
            SearchKind.WhatIf => new($"/prospera/whatif/{id}", "branch", hit.Name, "What if", Facts: Facts(hit.Context)),
            _ => new("/prospera/people", "people", hit.Name, "Person"),
        };
    }

    private static string BillName(RecurringKind kind) => kind switch
    {
        RecurringKind.Income => "Income",
        RecurringKind.Transfer => "Regular transfer",
        _ => "Bill",
    };

    private static string[] Facts(params string[] facts) => [.. facts.Where(f => f.Length > 0)];
}
