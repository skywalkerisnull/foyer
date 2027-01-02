using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <summary>Unique keys and indexes with the home first, beside the old.</summary>
public partial class _20270102092540_MiseKeptApartIndexed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.IndexTheHome("mise", _20270102092128_MiseKeptApart.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.TakeIndexesAway("mise", _20270102092128_MiseKeptApart.Tables);
}
