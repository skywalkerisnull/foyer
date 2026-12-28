namespace Prospera.Server.Imports;

/// <summary>What tells which account a draft is from.</summary>
/// <param name="Id">The draft.</param>
/// <param name="AccountId">Its account, chosen or matched.</param>
/// <param name="Number">The fingerprint of the full number its file gives.</param>
/// <param name="Bsb">The fingerprint of the BSB with it, which not every file of an account has.</param>
/// <param name="Rows">What two files with the same rows share; only wanted without the first two.</param>
internal sealed record DraftSays(Guid Id, Guid? AccountId, string? Number, string? Bsb, string? Rows = null);

/// <summary>The drafts that are certainly for one account.</summary>
/// <param name="Drafts">In the order they were uploaded.</param>
/// <param name="AccountId">The account, when it is known.</param>
/// <param name="MayBe">The other groups that may be the same account, from 0: only a person can say.</param>
internal sealed record DraftGroup(IReadOnlyList<Guid> Drafts, Guid? AccountId, IReadOnlyList<int> MayBe);

/// <summary>Puts the drafts for the same account together, and no others.</summary>
internal static class DraftGroups
{
    public static IReadOnlyList<DraftGroup> Of(IReadOnlyList<DraftSays> drafts)
    {
        var numbers = drafts.Where(d => d.Number is not null).ToLookup(d => d.Number!);
        var groups = drafts.Select(d => (Draft: d, Key: KeyOf(d, numbers))).GroupBy(d => d.Key).ToList();
        return [.. groups.Select((group, at) => new DraftGroup([.. group.Select(d => d.Draft.Id)], group.Key.Account,
            [.. groups.Index().Where(o => o.Index != at && (group.Key.Account is null || o.Item.Key.Account is null) && MayBeOne(group.Select(d => d.Draft), o.Item.Select(d => d.Draft))).Select(o => o.Index)]))];
    }

    private static (Guid? Account, string Says) KeyOf(DraftSays draft, ILookup<string, DraftSays> numbers)
    {
        if (draft.AccountId is { } account) return (account, "");
        if (draft.Number is not { } number) return (null, draft.Rows is { } rows ? "rows " + rows : "draft " + draft.Id);
        // One without a BSB is any other's with the number, unless two of those are of different branches.
        var same = numbers[number].Where(d => draft.Bsb is null || d.Bsb is null || d.Bsb == draft.Bsb).ToList();
        var branches = numbers[number].Select(d => d.Bsb).OfType<string>().Distinct().Count();
        if (branches > 1) same = [.. same.Where(d => d.Bsb == draft.Bsb)];
        // Another draft with it may have its account already.
        return same.Select(d => d.AccountId).OfType<Guid>().Distinct().ToList() is [var known] ? (known, "") : (null, $"number {number} {(branches > 1 ? draft.Bsb ?? "none" : "")}");
    }

    /// <summary>The same number, and nothing that says it is another branch's.</summary>
    private static bool MayBeOne(IEnumerable<DraftSays> one, IEnumerable<DraftSays> other) =>
        one.Any(a => a.Number is not null && other.Any(b => a.Number == b.Number && (a.Bsb is null || b.Bsb is null || a.Bsb == b.Bsb)));
}
