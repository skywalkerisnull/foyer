using Google.Protobuf.WellKnownTypes;
using System.Text.Json;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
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
        Sort(parts, [], cleared);

    private static (string[] Waiting, string[] Off, int Gone) Sort(FromPart<List<AttentionItem>>[] parts, Finding[] told, params ClearedAttentionEntity[] cleared) =>
        ClearedAttention.Sort(parts, told, cleared, Oldest) is var (waiting, off, gone) ? ([.. waiting.Select(w => w.Title)], [.. off.Select(o => o.Title)], gone.Count) : default;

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

    private static readonly AttentionItem Dose = new("Paracetamol, 5 mL", "Due at 2 pm", "/house/medicine", "Give", "2026-12-28T04:00Z", "medicine:1");
    private static Finding Told(Notice notice) => new() { Part = "house", Title = notice.Title, Key = Notices.KeyOf("house", notice, Now).ToString() };

    [Fact]
    public void The_same_thing_waiting_and_told_is_listed_once_and_cleared_once()
    {
        var told = Told(new("Paracetamol is due", "At 2 pm", "/house/medicine/1", "medicine-1", Dose.About, Dose.Occasion));
        Assert.Equal([Dose.Title], Sort([From("house", Dose)], [told]).Waiting);
        // Given: the part withdraws what it told. Until then it's there.
        Assert.Equal(["Paracetamol is due"], Sort([From("house")], [told]).Waiting);
        // Cleared by either, both are; and that's remembered while either is there.
        Assert.Equivalent((Array.Empty<string>(), new[] { Dose.Title }, 0), Sort([From("house", Dose)], [told], Cleared("house", Dose)));
        Assert.Equivalent((Array.Empty<string>(), new[] { "Paracetamol is due" }, 0), Sort([From("house")], [told], Cleared("house", Dose)));
        Assert.Equal(1, Sort([From("house")], Cleared("house", Dose)).Gone);
        // The next one is another.
        Assert.Equal([Dose.Title], Sort([From("house", Dose with { Occasion = "2026-12-28T08:00Z" })], Cleared("house", Dose)).Waiting);
    }

    [Fact]
    public void Clearing_whats_said_ahead_doesnt_hide_the_day_itself()
    {
        var ahead = new Notice("Paracetamol tomorrow", "At 2 pm", "/house/medicine/1", "medicine-1", Dose.About, Dose.Occasion + " ahead");
        var was = new ClearedAttentionEntity { Part = "house", Item = Notices.KeyOf("house", ahead, Now).Item, At = Now };
        Assert.Equal([Dose.Title], Sort([From("house", Dose)], [Told(ahead)], was).Waiting);
        // And it isn't listed beside it.
        Assert.Equal([Dose.Title], Sort([From("house", Dose)], [Told(ahead)]).Waiting);
        Assert.Equal(["Paracetamol tomorrow", Dose.Title], Sort([From("money", Dose)], [Told(ahead)]).Waiting.Order());
    }

    /// <summary>A dose cleared at 2 pm is no word on the one at 8, and the phone's notification of that is left where it is.</summary>
    [Fact]
    public void Something_cleared_hides_only_what_was_told_by_then()
    {
        Finding At(string occasion, int minutes) => new(Told(new("Paracetamol is due", occasion, "/house/medicine/1", "medicine-1", Dose.About, occasion))) { ToldAt = Timestamp.FromDateTimeOffset(Now.AddMinutes(minutes)) };
        string[] Titles(Finding notice, params ClearedAttentionEntity[] cleared) => Sort([From("house", Dose)], [notice], cleared).Waiting;
        var given = Cleared("house", Dose);
        var at = given.At - Now;
        Assert.Equal(["Paracetamol is due"], Titles(At("2026-12-28T10:00Z", (int)at.TotalMinutes + 5), given));
        // "Tomorrow", from before it was cleared, isn't uncovered by that.
        Assert.Empty(Titles(At(Dose.Occasion + " ahead", (int)at.TotalMinutes - 5), given));
        // The same occasion is the same thing, whenever it was told.
        Assert.Empty(Titles(At(Dose.Occasion!, (int)at.TotalMinutes + 5), given));
        // Not cleared, it stands for all of them.
        Assert.Equal([Dose.Title], Titles(At("2026-12-28T10:00Z", 5)));
        // Another of it that isn't cleared does too.
        Assert.Equal([Dose.Title], Sort([From("house", Dose, Dose with { Occasion = "late" })], [At("2026-12-28T10:00Z", (int)at.TotalMinutes + 5)], given).Waiting);
    }

    [Fact]
    public void What_a_part_calls_it_is_what_it_is_whatever_its_words()
    {
        var key = AttentionKey.Of("house", Dose);
        Assert.Equal(key, AttentionKey.Of("house", new("Panadol", "Late", "/elsewhere", Occasion: Dose.Occasion, About: Dose.About)));
        Assert.NotEqual(key, AttentionKey.Of("money", Dose));
        Assert.NotEqual(key, AttentionKey.Of("house", Dose with { About = "medicine:2" }));
        // The part can be told of it from the key alone.
        var read = AttentionKey.Parse(key.ToString())!;
        Assert.Equal((key, Dose.About, Dose.Occasion), (read, read.About, read.Occasion));
        Assert.Equal("", AttentionKey.Parse(AttentionKey.Of("house", Dose with { Occasion = null }).ToString())!.Occasion);
        Assert.DoesNotContain("Paracetamol", key.ToString(), StringComparison.Ordinal);
        // One that says it's about something else isn't a key.
        var other = AttentionKey.Of("house", Dose with { About = "medicine:2" }).ToString().Split('.');
        Assert.Null(AttentionKey.Parse(string.Join('.', [.. key.ToString().Split('.')[..2], .. other[2..]])));
        Assert.Null(AttentionKey.Parse(key + "."));
        Assert.Null(AttentionKey.Parse(string.Join('.', key.ToString().Split('.')[..3])));
        // Too long to keep, it goes by its words.
        Assert.Null(AttentionKey.Of("house", Dose with { About = new string('a', 121) }).About);
        Assert.Null(AttentionKey.Of("house", Dose with { About = "a\0b" }).About);
    }

    [Fact]
    public void The_same_words_told_another_time_are_another_notice()
    {
        var thaw = new Notice("Move the lasagne to the fridge", "It's for tomorrow's dinner.", "/house/plan", "thaw-1");
        Assert.Equal(Notices.KeyOf("house", thaw, Now), Notices.KeyOf("house", thaw, Now));
        Assert.NotEqual(Notices.KeyOf("house", thaw, Now), Notices.KeyOf("house", thaw, Now.AddDays(7)));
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
