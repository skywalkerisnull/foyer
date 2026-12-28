using System.Text.Json;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;

namespace Foyer.UnitTests;

/// <summary>What someone cleared stays off their list for as long as it's the same thing, and no longer.</summary>
public class ClearedAttentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Oldest = Now.AddDays(-60);
    private static readonly AttentionItem Filter = new("Clean the filter", "Every 3 months", "/house/filter", "How", "2026-12-27");

    private static FromPart<List<AttentionItem>> From(string part, params AttentionItem[]? answer) => new(new Alpha().Info with { Id = part }, answer?.ToList());
    private static ClearedAttentionEntity Cleared(string part, AttentionItem item, int daysAgo = 0) => new() { PersonId = Guid.Empty, Part = part, Item = AttentionKey.Of(part, item).Item, At = Now.AddDays(-daysAgo) };

    private static (string[] Waiting, string[] Off, int Gone) Sort(FromPart<List<AttentionItem>>[] parts, params ClearedAttentionEntity[] cleared) =>
        ClearedAttention.Sort(parts, cleared, Oldest) is var (waiting, off, gone) ? ([.. waiting.Select(w => w.Title)], [.. off.Select(o => o.Title)], gone.Count) : default;

    [Fact]
    public void A_detail_that_changes_by_itself_doesnt_bring_it_back_and_the_next_time_round_does()
    {
        var was = Cleared("house", Filter);
        Assert.Equivalent((Array.Empty<string>(), new[] { Filter.Title }, 0), Sort([From("house", Filter with { Detail = "Was due yesterday" })], was));
        var (waiting, off, gone) = Sort([From("house", Filter with { Occasion = "2027-03-27" })], was);
        Assert.Equal([Filter.Title], waiting);
        Assert.Empty(off);
        // Last time's is done with.
        Assert.Equal(1, gone);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Without_an_occasion_any_change_is_something_new(string? none)
    {
        var bill = new AttentionItem("Joint is short", "By $40", "/money", Occasion: none);
        Assert.Equal(AttentionKey.Of("money", bill), AttentionKey.Of("money", bill with { Action = "Fix", Occasion = none is null ? "" : null }));
        foreach (var other in new[] { bill with { Detail = "By $50" }, bill with { Title = "Rent is short" }, bill with { Path = "/money/2" }, bill with { Occasion = "By $40" } }) Assert.NotEqual(AttentionKey.Of("money", bill), AttentionKey.Of("money", other));
        Assert.NotEqual(AttentionKey.Of("money", bill), AttentionKey.Of("house", bill));
        // Where one ends and the next begins counts.
        Assert.NotEqual(AttentionKey.Of("money", new("b", "", "a")), AttentionKey.Of("money", new("", "", "ab")));
    }

    [Fact]
    public void A_part_that_doesnt_answer_says_nothing_of_whats_gone()
    {
        Assert.Equal(0, Sort([From("house", null)], Cleared("house", Filter)).Gone);
        // One nobody asked: another part's, or one that's off.
        Assert.Equal(0, Sort([From("money")], Cleared("house", Filter)).Gone);
        Assert.Equal(1, Sort([From("house")], Cleared("house", Filter)).Gone);
        Assert.Equal(1, Sort([From("house", null)], Cleared("house", Filter, 61)).Gone);
    }

    [Fact]
    public void After_two_months_its_shown_again()
    {
        Assert.Empty(Sort([From("house", Filter)], Cleared("house", Filter, 59)).Waiting);
        Assert.Equal([Filter.Title], Sort([From("house", Filter)], Cleared("house", Filter, 61)).Waiting);
    }

    [Fact]
    public void A_key_says_nothing_of_what_its_about_and_only_a_key_is_one()
    {
        var key = AttentionKey.Of("house", Filter);
        Assert.Matches("^house\\.[0-9a-f]{64}$", key.ToString());
        Assert.Equal(key, AttentionKey.Parse(key.ToString()));
        foreach (var not in new[] { null, "", "house", key.Item, key + "0", key + "\n", key.ToString().ToUpperInvariant(), "." + key.Item, new string('h', 41) + "." + key.Item }) Assert.Null(AttentionKey.Parse(not));
    }

    /// <summary>A part in a container of its own may be older than the front, or newer.</summary>
    [Fact]
    public void A_part_of_another_version_is_understood()
    {
        var older = JsonSerializer.Deserialize<AttentionItem>("""{"title":"Clean the filter","detail":"Today","path":"/house/filter","action":"How"}""", JsonSerializerOptions.Web)!;
        Assert.Null(older.Occasion);
        Assert.Equal(AttentionKey.Of("house", older), AttentionKey.Of("house", older with { Occasion = "" }));
        Assert.Equal("2026-12-27", JsonSerializer.Deserialize<AttentionItem>(JsonSerializer.Serialize(Filter, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!.Occasion);
    }
}
