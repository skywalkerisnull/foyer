using Prospera.Server.Imports;

namespace Prospera.UnitTests.Imports;

/// <summary>Which drafts are certainly for one account, and which only may be.</summary>
public class DraftGroupsTests
{
    private static readonly Guid Account = Guid.NewGuid();

    private static DraftSays Draft(string? number = null, string? bsb = null, string? rows = null, Guid? account = null) => new(Guid.NewGuid(), account, number, bsb, rows);

    private static string Of(params DraftSays[] drafts)
    {
        var names = drafts.Index().ToDictionary(d => d.Item.Id, d => (char)('a' + d.Index));
        return string.Join(' ', DraftGroups.Of(drafts).Select(g => string.Concat(g.Drafts.Select(d => names[d])) + (g.AccountId is null ? "" : "!") + (g.MayBe.Count == 0 ? "" : "?" + string.Join(',', g.MayBe))));
    }

    [Fact]
    public void One_number_with_and_without_its_bsb_is_one_account() => Assert.Equal("ab", Of(Draft("1", "bsb"), Draft("1")));

    [Fact]
    public void One_number_at_two_branches_is_two_accounts() => Assert.Equal("a b", Of(Draft("1", "one"), Draft("1", "two")));

    [Fact]
    public void Without_a_bsb_beside_two_branches_someone_is_asked() => Assert.Equal("a?2 b?2 cd?0,1", Of(Draft("1", "one"), Draft("1", "two"), Draft("1"), Draft("1")));

    [Fact]
    public void A_draft_joins_the_account_another_with_its_number_has() => Assert.Equal("ab! c", Of(Draft("1", "bsb", account: Account), Draft("1"), Draft("2")));

    [Fact]
    public void A_number_two_accounts_have_joins_neither() =>
        Assert.Equal("a!?2 b!?2 c?0,1", Of(Draft("1", account: Account), Draft("1", account: Guid.NewGuid()), Draft("1")));

    [Fact]
    public void Without_a_number_only_the_same_rows_are_one() => Assert.Equal("ac b d", Of(Draft(rows: "x"), Draft(rows: "y"), Draft(rows: "x"), Draft()));

    [Fact]
    public void Only_as_much_as_fits_is_planned_and_never_another_persons_unasked()
    {
        var (me, other) = (Guid.NewGuid(), Guid.NewGuid());
        const long mb = 1024 * 1024;
        WaitingDraft[] waiting = [new(Guid.NewGuid(), me, 15 * mb), new(Guid.NewGuid(), other, mb), new(Guid.NewGuid(), me, 2 * mb), new(Guid.NewGuid(), me, 15 * mb)];

        Assert.Equal(new HashSet<Guid> { waiting[0].Id, waiting[2].Id }, DraftChoice.Of(waiting, new HashSet<Guid>(), me)!.ToHashSet());
        Assert.Equal(new HashSet<Guid> { waiting[1].Id }, DraftChoice.Of(waiting, new HashSet<Guid> { waiting[1].Id, Guid.NewGuid() }, me)!.ToHashSet());
        Assert.Null(DraftChoice.Of(waiting, new HashSet<Guid> { waiting[0].Id, waiting[3].Id }, me));
    }
}
