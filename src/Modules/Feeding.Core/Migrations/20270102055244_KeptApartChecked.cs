using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <summary>The rows there are are checked against the new foreign keys. By itself, so that a dose can be saved meanwhile.</summary>
public partial class _20270102055244_KeptApartChecked : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CheckTheHome(_20270102055236_KeptApart.Schema, _20270102055236_KeptApart.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The keys go with the column.
    }
}
