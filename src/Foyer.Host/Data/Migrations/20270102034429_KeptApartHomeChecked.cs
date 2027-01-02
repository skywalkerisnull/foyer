using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <summary>The rows there are, looked at against the new foreign keys.</summary>
public partial class _20270102034429_KeptApartHomeChecked : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CheckTheHome(HomeDbContext.Schema, _20270102034413_KeptApartHome.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
