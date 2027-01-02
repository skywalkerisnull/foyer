using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>Who each of Prospera's people is in Foyer (ADR-0014, step 6). Filled as Foyer starts and as they next open Prospera (<see cref="People.ProsperaPeople"/>).</summary>
[CopiesFit(true, because: "who somebody is in Foyer is empty in an older copy, and is found again from their sign-in")]
public partial class _20270102055601_PeopleInFoyer : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "person_id",
            table: "people",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_people_person_id",
            table: "people",
            column: "person_id",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_people_people_person_id",
            table: "people",
            column: "person_id",
            principalSchema: "home",
            principalTable: "people",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_people_people_person_id",
            table: "people");

        migrationBuilder.DropIndex(
            name: "IX_people_person_id",
            table: "people");

        migrationBuilder.DropColumn(
            name: "person_id",
            table: "people");
    }
}
