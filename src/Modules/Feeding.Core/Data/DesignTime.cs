using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Feeding.Data;

/// <summary>Lets <c>dotnet ef migrations add</c> build the model with no host, and never against a database: it has no address.</summary>
internal sealed class DesignTime : IDesignTimeDbContextFactory<FeedingContext>
{
    public FeedingContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<FeedingContext>().UseNpgsql().Options);
}
