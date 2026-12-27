using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Foyer.Host.Data;

/// <summary>For <c>dotnet ef</c> only: it writes migrations and never connects.</summary>
internal sealed class DesignTime : IDesignTimeDbContextFactory<HomeDbContext>
{
    public HomeDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql("Host=unused", n => n.MigrationsHistoryTable("__migrations", HomeDbContext.Schema)).Options);
}
