using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Feeding.Migrations;

/// <inheritdoc />
public partial class _20270102080620_MedicineMadeOnce : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "Medicines",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Medicines_ClientId",
            table: "Medicines",
            column: "ClientId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Medicines_ClientId",
            table: "Medicines");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "Medicines");
    }
}
