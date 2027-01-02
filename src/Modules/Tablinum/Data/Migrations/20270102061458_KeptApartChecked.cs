using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <summary>The rows there are, looked at against the new foreign keys.</summary>
public partial class _20270102061458_KeptApartChecked : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CheckTheHome(TablinumModule.Id, _20270102061440_KeptApart.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
