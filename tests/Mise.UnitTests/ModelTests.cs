using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Mise.Server.Data;

namespace Mise.UnitTests;

/// <summary>What the database layer makes of Mise's tables, without a database.</summary>
public class ModelTests
{
    private readonly List<string> warned = [];

    private MiseDbContext Context() => new(new DbContextOptionsBuilder<MiseDbContext>().UseNpgsql("Host=nowhere.example")
        .EnableServiceProviderCaching(false).LogTo(warned.Add, LogLevel.Warning).Options);

    /// <summary>A list kept in one column has to say so, or each start warns of it and a change inside one may be missed.</summary>
    [Fact]
    public void Nothing_is_warned_of_as_it_starts()
    {
        using var db = Context();
        Assert.NotEmpty(db.Model.GetEntityTypes());
        Assert.Empty(warned);
    }

    [Fact]
    public void A_change_inside_a_list_is_seen_and_tags_are_searched_in_the_database()
    {
        using var db = Context();
        var recipe = new RecipeEntity { Id = Guid.NewGuid(), Title = "Pie", Tags = ["quick"] };
        db.Attach(recipe);
        recipe.Tags[0] = "slow";
        Assert.True(db.ChangeTracker.HasChanges());
        Assert.Contains("array_to_string(r.tags, ' ')", db.Recipes.Where(r => EF.Functions.ILike(MiseDbContext.ArrayToString(r.Tags, " "), "%slow%")).ToQueryString());
    }
}
