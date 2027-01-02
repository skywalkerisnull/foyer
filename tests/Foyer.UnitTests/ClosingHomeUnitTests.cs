using Foyer.Host.ClosingHome;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

public sealed class ClosingHomeUnitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_table_is_emptied_after_all_that_point_at_it_and_a_ring_at_once()
    {
        var order = HomesRows.InOrder(["a", "b", "c", "tree", "x", "y", "z"], [("b", "a"), ("c", "b"), ("tree", "tree"), ("x", "y"), ("y", "x"), ("z", "x"), ("x", "a")]);
        var said = order.Select(o => string.Join('+', o.Tables) + (o.AtOnce ? "!" : "")).ToList();
        Assert.Equal(6, said.Count);
        Assert.Equal(["tree!", "x+y!"], said.Where(s => s.EndsWith('!')).Order(StringComparer.Ordinal));
        Assert.True(said.IndexOf("c") < said.IndexOf("b") && said.IndexOf("b") < said.IndexOf("a"));
        Assert.True(said.IndexOf("z") < said.IndexOf("x+y!") && said.IndexOf("x+y!") < said.IndexOf("a"));
    }

    [Fact]
    public void A_mark_says_the_home_and_when_and_is_read_again()
    {
        var (home, at) = (Guid.NewGuid(), new DateTimeOffset(2027, 2, 1, 13, 5, 9, TimeSpan.FromHours(10)));
        var name = DeletedMarks.NameOf(home, at);
        Assert.Equal($"{home}/20270201t030509z.txt", name);
        Assert.True(FileNames.IsOne(name));
        Assert.Equal((home, at), DeletedMarks.Read(name));
        Assert.Null(DeletedMarks.Read("lost-and-found/x.txt"));
        Assert.Null(DeletedMarks.Read($"{home}/notes.txt"));
    }

    [Theory]
    [InlineData("/var/lib/foyer/deleted", true)]
    [InlineData("/var/lib/foyer/deleted/", true)]
    [InlineData("/var/lib/foyer/deleted/marks", true)]
    [InlineData("/var/lib/foyer/deleted-too", false)]
    [InlineData("/var/lib/foyer", false)]
    public void In_a_container_a_folder_counts_only_when_something_was_put_there(string folder, bool counts) =>
        Assert.Equal(counts, DeletedMarks.IsOnItsOwn(folder, ["/", "/proc", "/var/lib/foyer/deleted"]));

    private static DeletedMarks Marks(params (string Key, string Value)[] said) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(said.Select(s => new KeyValuePair<string, string?>("Deleting:" + s.Key, s.Value))).Build(), new ServiceCollection().BuildServiceProvider());

    [Fact]
    public async Task Marks_are_kept_outside_and_a_place_thats_named_and_no_use_is_never_passed_over()
    {
        var folder = Directory.CreateTempSubdirectory("foyer-deleted-").FullName;
        try
        {
            var (home, first) = (Guid.NewGuid(), new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero));
            var marks = Marks(("Folder", folder));
            Assert.True(marks.AreOutside);
            await marks.AddOutsideAsync(home, first.AddDays(3), Ct);
            await marks.AddOutsideAsync(home, first, Ct);
            Assert.Equal([new(home, first)], await marks.OutsideAsync(Ct));
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        // Nobody named a place, and the usual one isn't there: there's none, and that's fine.
        var none = Marks();
        Assert.False(none.AreOutside);
        Assert.Empty(await none.OutsideAsync(Ct));
        foreach (var wrong in (DeletedMarks[])[Marks(("Folder", folder)), Marks(("Store", "database")), Marks(("Store", "azure")), Marks(("Store", "elsewhere"))])
        {
            Assert.False(wrong.AreOutside);
            Assert.Contains("Deleting__", (await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.OutsideAsync(Ct))).Message, StringComparison.Ordinal);
        }
    }
}
