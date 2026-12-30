using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Prospera.Contracts.V1;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public class ImportChoicesTests
{
    private static FormCollection Form(int[] ticked, int[] shownNew, int[] shownSimilar) => new(new Dictionary<string, StringValues>
    {
        ["row"] = ticked.Select(t => t.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
        ["shown_new"] = ImportChoices.Pack(shownNew),
        ["shown_similar"] = ImportChoices.Pack(shownSimilar),
    });

    private static ImportChoices ThroughAddress(ImportChoices choices) =>
        ImportChoices.Of(new QueryCollection(QueryHelpers.ParseQuery(choices.ToQuery(1).Value)));

    [Fact]
    public void Choices_from_several_pages_add_up_and_can_be_taken_back()
    {
        var choices = new ImportChoices(7);
        choices.Read(Form(ticked: [0, 3], shownNew: [0, 1], shownSimilar: [2, 3]));
        choices = ThroughAddress(choices);
        choices.Read(Form(ticked: [], shownNew: [100], shownSimilar: []));
        choices = ThroughAddress(choices);

        Assert.Equal(7u, choices.Version);
        Assert.Equal([true, false, false, true, false],
            [choices.IsTicked(0, ImportRowState.New), choices.IsTicked(1, ImportRowState.New), choices.IsTicked(2, ImportRowState.PossibleDuplicate),
             choices.IsTicked(3, ImportRowState.PossibleDuplicate), choices.IsTicked(100, ImportRowState.New)]);

        choices.Read(Form(ticked: [1, 100], shownNew: [1, 100], shownSimilar: [3]));
        Assert.True(choices.IsEmpty);
        Assert.Equal("?page=2", choices.ToQuery(2).Value);
    }

    [Fact]
    public void The_largest_file_fits_in_an_address()
    {
        var all = Enumerable.Range(0, 20_000).ToArray();
        var choices = new ImportChoices(uint.MaxValue);
        choices.Read(Form(ticked: all[10_000..], shownNew: all[..10_000], shownSimilar: all[10_000..]));

        // A server takes a first line of 8 KB.
        Assert.InRange(choices.ToQuery(200).Value!.Length, 1, 7_500);
        Assert.False(ThroughAddress(choices).IsTicked(9_999, ImportRowState.New));
        Assert.True(ThroughAddress(choices).IsTicked(19_999, ImportRowState.PossibleDuplicate));
    }

    [Theory]
    [InlineData("%%%")]
    [InlineData("A")]
    public void What_cannot_be_read_is_no_choice(string text) => Assert.Empty(ImportChoices.Unpack(text));

    [Fact]
    public void Too_much_is_not_read() => Assert.Empty(ImportChoices.Unpack(new string('_', 100_000)));

    [Fact]
    public void A_later_fetch_keeps_the_rows_chosen_from_the_one_before()
    {
        var before = ImportChoices.Of(new QueryCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues> { ["v"] = "7", ["out"] = ImportChoices.Pack([1]), ["add"] = ImportChoices.Pack([2]) }));

        var after = before.For(8);

        Assert.Equal((8u, 7u), (after.Version, before.Version));
        Assert.Equal([true, false, true], new[] { after.IsTicked(0, ImportRowState.New), after.IsTicked(1, ImportRowState.New), after.IsTicked(2, ImportRowState.PossibleDuplicate) });
    }
}
