using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Potager.Data.Migrations;

/// <summary>What's one of a kind in a home, and the indexes that find its rows, with the home first.</summary>
public partial class _20270102055338_KeptApartIndexed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.IndexTheHome(PotagerDbContext.Schema, _20270102055327_KeptApart.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.TakeIndexesAway(PotagerDbContext.Schema, _20270102055327_KeptApart.Tables);
}
