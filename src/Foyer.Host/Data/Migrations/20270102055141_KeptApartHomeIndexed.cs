using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <summary>What's one of a kind in a home, and the indexes that find its rows, with the home first.</summary>
public partial class _20270102055141_KeptApartHomeIndexed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.IndexTheHome(HomeDbContext.Schema, _20270102055113_KeptApartHome.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.TakeIndexesAway(HomeDbContext.Schema, _20270102055113_KeptApartHome.Tables);
}
