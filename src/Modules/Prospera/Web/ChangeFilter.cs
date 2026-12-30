using System.Globalization;
using Microsoft.AspNetCore.Http.Extensions;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Web;

/// <summary>A kind of change to show alone.</summary>
/// <param name="Slug">For the address.</param>
/// <param name="Label">What it is called.</param>
/// <param name="Types">The record types it has.</param>
internal sealed record ChangeKind(string Slug, string Label, params string[] Types);

/// <summary>
/// Which changes /changes shows: its query. The API gives every change, or one record's, so who and what are looked for here,
/// a page of the API's at a time and no further back than <see cref="MostPages"/> of them.
/// </summary>
internal sealed record ChangeFilter
{
    /// <summary>More than this on one page is slow to open on a phone: then it goes on to a next page.</summary>
    public const int Most = 100;
    /// <summary>How many of the API's pages are looked through before a person is asked whether to go on.</summary>
    public const int MostPages = 20;

    /// <summary>In the order of the menu. Between them they have every type there is.</summary>
    public static readonly IReadOnlyList<ChangeKind> Kinds =
    [
        new("budget", "Budgets and envelopes", RecordTypes.Budget, RecordTypes.Envelope, RecordTypes.Move),
        new("bills", "Bills and income", RecordTypes.Recurring),
        new("accounts", "Accounts and balances", RecordTypes.Account),
        new("shares", "Shares and prices", RecordTypes.Security, RecordTypes.HoldingEntry, RecordTypes.ShareReport),
        new("goals", "Goals", RecordTypes.Goal),
        new("forecast", "Forecast and what-ifs", RecordTypes.Assumptions, RecordTypes.Scenario),
        new("transactions", "Transactions and transfers", RecordTypes.Transaction, RecordTypes.Transfer),
        new("imports", "Imports and bank feeds", RecordTypes.Import, RecordTypes.BankFeed),
        new("rules", "Categories and rules", RecordTypes.Rule, RecordTypes.Category),
        new("people", "People and AI assistants", RecordTypes.Person, RecordTypes.Assistant),
    ];

    /// <summary>Only changes to this record: an account's page links here with its id.</summary>
    public string RecordId { get; init; } = "";
    public string PersonId { get; init; } = "";
    public ChangeKind? Kind { get; init; }
    public string PageToken { get; init; } = "";
    /// <summary>0 for as many as the person chose (<see cref="ProsperaSettings.ChangesShown"/>).</summary>
    public int Show { get; init; }

    /// <summary>An address that was cut short shows more rather than an error.</summary>
    public static ChangeFilter Of(IQueryCollection query)
    {
        string Read(string name) => query[name].FirstOrDefault() ?? "";
        string IdOf(string name) => Guid.TryParse(Read(name), out var id) ? id.ToString() : "";
        return new()
        {
            RecordId = IdOf("record_id"),
            PersonId = IdOf("who"),
            Kind = Kinds.FirstOrDefault(k => k.Slug == Read("what")),
            PageToken = long.TryParse(Read("page_token"), NumberStyles.None, CultureInfo.InvariantCulture, out var token) ? token.ToString(CultureInfo.InvariantCulture) : "",
            Show = int.TryParse(Read("show"), NumberStyles.None, CultureInfo.InvariantCulture, out var show) ? Math.Min(show, Most) : 0,
        };
    }

    public bool IsSet => PersonId.Length > 0 || Kind is not null;

    public string Url()
    {
        IEnumerable<(string Name, string Value)> own =
        [
            ("record_id", RecordId), ("who", PersonId), ("what", Kind?.Slug ?? ""), ("page_token", PageToken),
            ("show", Show == 0 ? "" : Show.ToString(CultureInfo.InvariantCulture)),
        ];
        return "/prospera/changes" + new QueryBuilder(own.Where(p => p.Value.Length > 0).Select(p => KeyValuePair.Create(p.Name, p.Value))).ToQueryString();
    }

    private bool Has(Change change) => (PersonId.Length == 0 || change.PersonId == PersonId) && (Kind is null || Kind.Types.Contains(change.RecordType));

    /// <summary>The changes to show, newest first, and where the rest is.</summary>
    /// <param name="api">Where they are.</param>
    /// <param name="pageSize">How many someone is shown at first, and more each time.</param>
    /// <param name="ct">When they gave up.</param>
    public async Task<ChangeList> ReadAsync(ProsperaApiClient api, int pageSize, CancellationToken ct)
    {
        var rows = Math.Clamp(Show, pageSize, Most);
        var (found, token) = (new List<Change>(), PageToken);
        for (var pages = 1; ; pages++)
        {
            var page = await api.ListChangesAsync(new() { RecordId = RecordId, PageToken = token }, ct);
            found.AddRange(page.Changes.Where(Has));
            token = page.NextPageToken;
            // The next page starts where the API's does, so the longest page keeps the few over that were read with it.
            if (rows < Most && found.Count > rows) return new(found[..rows], this with { Show = Math.Min(rows + pageSize, Most) }, false);
            if (token.Length == 0) return new(found, null, false);
            if (pages == MostPages || (rows == Most && found.Count >= Most)) return new(found, this with { PageToken = token, Show = 0 }, found.Count < rows);
        }
    }
}

/// <param name="Changes">Newest first.</param>
/// <param name="More">The page with more; null when that is all.</param>
/// <param name="IsUnfinished">It stopped looking before it had found enough.</param>
internal sealed record ChangeList(IReadOnlyList<Change> Changes, ChangeFilter? More, bool IsUnfinished);
