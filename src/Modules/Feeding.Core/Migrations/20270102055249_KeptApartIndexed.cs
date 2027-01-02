using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>What's one of a kind in a home, and the indexes that find its rows, with the home first.</summary>
public partial class _20270102055249_KeptApartIndexed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.IndexTheHome(_20270102055236_KeptApart.Schema, _20270102055236_KeptApart.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.TakeIndexesAway(_20270102055236_KeptApart.Schema, _20270102055236_KeptApart.Tables);
}
