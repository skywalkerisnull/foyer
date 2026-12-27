using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Mise.Server.Data;

/// <summary>For <c>dotnet ef</c> only: it writes migrations and never connects.</summary>
internal sealed class DesignTime : IDesignTimeDbContextFactory<MiseDbContext>
{
    public MiseDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<MiseDbContext>().UseNpgsql("Host=unused", n => n.MigrationsHistoryTable("__EFMigrationsHistory", MiseModule.Id)).Options);
}
