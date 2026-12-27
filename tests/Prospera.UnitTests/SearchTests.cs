using Prospera.Server.Search;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public class SearchTests
{
    [Theory]
    [InlineData("42.50", 4250L)]
    [InlineData("$1,200", 120_000L)]
    [InlineData("-$42.5", 4250L)]
    [InlineData("4821", 482_100L)]
    [InlineData("grocer", null)]
    [InlineData("1,20", null)]
    public void A_word_that_reads_as_money_is_an_amount_too(string typed, long? cents) =>
        Assert.Equal(cents, Assert.Single(SearchTerms.Parse(typed).Terms).Cents);

    [Fact]
    public void Nothing_typed_finds_nothing()
    {
        Assert.True(SearchTerms.Parse("  $ ").IsEmpty);
        Assert.Null(SearchTerms.Parse("").Rank("Everyday", []));
    }

    [Theory]
    [InlineData("home loan", "Home loan", SearchTerms.Exact)]
    [InlineData("HOME", "Home loan", SearchTerms.Start)]
    [InlineData("loan", "Home loan", SearchTerms.WordStart)]
    [InlineData("loan home", "Home loan", SearchTerms.WordStart)]
    [InlineData("oan", "Home loan", SearchTerms.Anywhere)]
    public void The_nearer_the_name_the_higher(string typed, string name, int rank) =>
        Assert.Equal(rank, SearchTerms.Parse(typed).Rank(name, []));

    [Fact]
    public void Every_word_has_to_match_something()
    {
        var search = SearchTerms.Parse("harbour 4821");
        Assert.Equal(SearchTerms.Anywhere, search.Rank("Everyday", ["Harbour Bank", "4821"]));
        Assert.Null(search.Rank("Everyday", ["Harbour Bank", "1111"]));
    }

    [Theory]
    [InlineData("mortgage", true)]
    [InlineData("mortg", true)]
    [InlineData("home loan", true)]
    [InlineData("car", false)]
    public void A_kind_is_found_by_its_words_typed_whole_or_far_enough(string typed, bool found) =>
        Assert.Equal(found, SearchTerms.Parse(typed).Rank("Bendigo", [], "mortgage home loan card") is not null);

    [Fact]
    public void Naming_the_kind_is_as_good_as_starting_the_name() =>
        Assert.Equal(SearchTerms.Start, SearchTerms.Parse("loan").Rank("Home loan", [], "mortgage loan"));

    [Fact]
    public void An_amount_matches_either_way()
    {
        Assert.NotNull(SearchTerms.Parse("42.50").Rank("Power", [], cents: -4250));
        Assert.NotNull(SearchTerms.Parse("$42.50").Rank("Power", [], cents: 4250));
        Assert.Null(SearchTerms.Parse("42.50").Rank("Power", [], cents: -4251));
    }

    [Theory]
    [InlineData("theme", "/prospera/profile#theme")]
    [InlineData("dark", "/prospera/profile#theme")]
    [InlineData("upload", "/prospera/import")]
    [InlineData("undo import", "/prospera/import")]
    [InlineData("remove import", "/prospera/import")]
    [InlineData("new what if", "/prospera/whatif/new")]
    [InlineData("excel", "/prospera/export")]
    public void Things_to_do_are_found_by_other_words_for_them(string typed, string href) =>
        Assert.Contains(SearchPlaces.Find(typed, 10).Places, p => p.Href == href);

    [Fact]
    public void Only_pages_that_exist_are_offered() =>
        Assert.All(SearchPlaces.All, p => Assert.True(AppPages.Exists(p.Page), p.Page));
}
