using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>The rows there are, looked at against the new foreign keys.</summary>
[CopiesFit(true, because: "it changes nothing")]
public partial class _20270102060050_KeptApartChecked : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CheckTheHome("prospera", _20270102060036_KeptApart.Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
