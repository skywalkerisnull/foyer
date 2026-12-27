using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The file being checked, for the panels over its page.</summary>
internal static class ImportDrafts
{
    /// <summary>A file that was imported or dropped since the page was opened has no such panel any more.</summary>
    public static async Task<ImportPreview> DraftAsync(this ProsperaApiClient api, Guid id)
    {
        try
        {
            return await api.GetImportPreviewAsync(id.ToString());
        }
        catch (ApiPreconditionException)
        {
            throw new ApiNotFoundException();
        }
    }
}
