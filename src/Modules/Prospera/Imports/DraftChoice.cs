namespace Prospera.Server.Imports;

/// <summary>A waiting draft, without its file.</summary>
/// <param name="Id">The draft.</param>
/// <param name="By">The person who uploaded it.</param>
/// <param name="Bytes">How large its file is.</param>
internal sealed record WaitingDraft(Guid Id, Guid By, long Bytes);

/// <summary>Which drafts are planned together. All of one account's files are in memory at once, so there is a most.</summary>
internal static class DraftChoice
{
    /// <summary>About 200,000 transactions, which take some 100 MB while they are planned when all are one account's. The rest wait for the next time.</summary>
    public const long MaxBytes = 20 * 1024 * 1024;
    public const int MaxDrafts = 40;

    /// <summary>Those asked for; without any, as many of the person's own as fit, the earliest first. Null when too much was asked for.</summary>
    public static IReadOnlySet<Guid>? Of(IReadOnlyList<WaitingDraft> waiting, IReadOnlySet<Guid> asked, Guid me)
    {
        var chosen = new HashSet<Guid>();
        var bytes = 0L;
        foreach (var draft in waiting.Where(d => asked.Count == 0 ? d.By == me : asked.Contains(d.Id)))
        {
            if (bytes + draft.Bytes > MaxBytes || chosen.Count == MaxDrafts)
            {
                if (asked.Count > 0) return null;
                break;
            }

            chosen.Add(draft.Id);
            bytes += draft.Bytes;
        }

        return chosen;
    }
}
