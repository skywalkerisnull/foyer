using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Prospera.Server.Data;

/// <summary>Lets <c>dotnet ef migrations add</c> build the model without a database or the app host.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<ProsperaDbContext>
{
    public ProsperaDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ProsperaDbContext>()
            .UseNpgsql("Host=localhost;Database=prospera_design")
            .Options);
}
