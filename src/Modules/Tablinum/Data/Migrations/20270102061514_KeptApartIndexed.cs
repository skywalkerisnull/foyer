using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tablinum.Data.Migrations;

/// <summary>What's one of a kind in a home, and the indexes that find its rows, with the home first.</summary>
public partial class _20270102061514_KeptApartIndexed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.IndexTheHome(TablinumModule.Id, _20270102061440_KeptApart.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.TakeIndexesAway(TablinumModule.Id, _20270102061440_KeptApart.Tables);
}
