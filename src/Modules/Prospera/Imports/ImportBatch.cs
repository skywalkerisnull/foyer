using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Imports;

/// <summary>The imports confirmed together.</summary>
internal static class ImportBatch
{
    /// <summary>Changes when removing them would take something else away: one of them, a transaction, or what was done to one since.</summary>
    public static string Token(IEnumerable<Import> batch) => string.Join(';', batch.Where(i => i.State == ImportState.Confirmed).OrderBy(i => i.Id, StringComparer.Ordinal)
        .Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Id}:{i.TransactionCount}:{i.CategorisedCount}:{i.SplitCount}:{i.NotedCount}:{i.TransferCount}:{i.ReconciledCount}")));
}
