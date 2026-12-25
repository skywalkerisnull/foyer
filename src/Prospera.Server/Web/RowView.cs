using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>
/// What a transaction's row in /transactions is opened to: its categories, its split, or all that can be changed about it. The page's query
/// says which row, such as <c>edit=id</c>, so that the page and the row fetched alone show the same.
/// </summary>
/// <param name="Id">The transaction's id.</param>
/// <param name="Kind">One of the names below.</param>
/// <param name="OtherHalves">With <see cref="Find"/>, what could be the other half of its transfer.</param>
public sealed record RowView(string Id, string Kind, IReadOnlyList<Transaction> OtherHalves)
{
    public const string Choose = "choose";
    public const string Edit = "edit";
    /// <summary>Edit, with the search for the other half of a transfer open.</summary>
    public const string Find = "find";

    /// <summary>The form that splits it between categories.</summary>
    public const string Split = "split";

    public static async Task<RowView?> OfAsync(IQueryCollection query, ProsperaApiClient api, CancellationToken ct = default)
    {
        foreach (var kind in new[] { Find, Split, Edit, Choose })
        {
            if (query[kind].FirstOrDefault() is not { Length: > 0 } id) continue;
            try
            {
                return new(id, kind, kind == Find ? await api.ListOtherHalvesAsync(id, ct) : []);
            }
            catch (Exception ex) when (ex is ApiPreconditionException or ApiNotFoundException or ApiValidationException)
            {
                // It has become a transfer or gone since the link was made: show it as it is.
                return new(id, Edit, []);
            }
        }

        return null;
    }
}
