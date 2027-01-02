using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Prospera.IntegrationTests;

/// <summary>A household that has its categories already gets those added since, once, and nothing it has of its own changes.</summary>
public class NewCategoriesMigrationTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    [Theory]
    [InlineData("Transport", "Fuel", "Tolls")]
    [InlineData("Transport", "tolls", null)]
    [InlineData("Personal", "Clothing", "Personal grooming")]
    [InlineData("Personal", "Haircuts", null)]
    [InlineData("Other", "Fees", "Professional memberships and events")]
    [InlineData("Car", "Fuel", null)]
    public async Task Each_is_added_beside_its_group_unless_it_is_there(string group, string name, string? added)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ProsperaFixture.TablesAsync(fixture.NewDatabase());
        using var here = ProsperaFixture.InTheHomeOf(db);
        await db.GetService<IMigrator>().MigrateAsync("20261230024537_PendingPayments", ct);
        await db.Database.ExecuteSqlAsync($"INSERT INTO categories (id, name, group_name, kind, archived) VALUES ({Guid.NewGuid()}, {name}, {group}, 'Spending', false)", ct);
        await db.Database.MigrateAsync(ct);

        var all = await db.Categories.OrderBy(c => c.Name).ToListAsync(ct);
        Assert.Equal(added is null ? [name] : [name, added], all.Select(c => c.Name));
        Assert.All(all, c => Assert.Equal((group, all[0].Kind), (c.Group, c.Kind)));
    }
}
