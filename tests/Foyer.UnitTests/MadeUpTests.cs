using System.Text;
using Foyer.MadeUp;
using RefusedException = Prospera.DemoData.RefusedException;

namespace Foyer.UnitTests;

/// <summary>The invented household that deploy/try and the pictures are filled with.</summary>
public class MadeUpTests
{
    [Theory, InlineData("https://foyer.home.example/", "http://localhost:5621/foyer"), InlineData("http://192.0.2.10:5620/", "http://localhost:5621/foyer"), InlineData("http://localhost:5620/", "https://login.home.example/")]
    public async Task Only_a_Foyer_on_this_machine_is_filled(string server, string provider) =>
        Assert.Contains("on this machine", (await Assert.ThrowsAsync<RefusedException>(() => new Household(new(server), new(provider)).CheckAsync())).Message, StringComparison.Ordinal);

    [Fact]
    public void Days_and_times_are_the_homes_own()
    {
        // Ten in the evening in London is already tomorrow at home.
        var when = new When(new Stopped());
        Assert.Equal(("2026-10-22", "2026-10-21", "2026-10-22T07:40:00Z"), (when.Day(), when.Day(-1), when.Said(0, "17:40")));
        Assert.True(when.HasBeen(0, "08:00"));
        Assert.False(when.HasBeen(0, "08:01"));
    }

    [Fact]
    public void Recipes_are_whole_and_named_once()
    {
        Assert.Equal(Kitchen.Recipes.Length, Kitchen.Recipes.Select(r => r.Title).Distinct().Count());
        Assert.All(Kitchen.Recipes, r => Assert.True(r is { Ingredients.Length: > 0, Steps.Length: > 0, Servings: > 0 }, r.Title));
    }

    [Fact]
    public void A_papers_table_says_where_each_part_begins()
    {
        var pdf = Encoding.ASCII.GetString(Things.Pdf("Kelso (DW-600)", "User manual"));
        var table = int.Parse(pdf[(pdf.IndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0], null);
        Assert.StartsWith("xref\n0 6\n", pdf[table..], StringComparison.Ordinal);
        var starts = pdf[table..].Split('\n').Skip(3).Take(5).Select(l => int.Parse(l[..10], null)).ToList();
        Assert.All(starts.Select((at, i) => (at, i)), s => Assert.StartsWith($"{s.i + 1} 0 obj", pdf[s.at..], StringComparison.Ordinal));
        Assert.Contains("(Kelso \\(DW-600\\)) Tj", pdf, StringComparison.Ordinal);
    }

    private sealed class Stopped : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 10, 21, 22, 0, 0, TimeSpan.Zero);
    }
}
