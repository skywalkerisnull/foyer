using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Feeding.Data;

/// <summary>For <c>dotnet ef migrations add</c>, which connects to nothing.</summary>
internal sealed class DesignTime : IDesignTimeDbContextFactory<FeedingContext>
{
    public FeedingContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<FeedingContext>().UseNpgsql("Host=nowhere").Options);
}
