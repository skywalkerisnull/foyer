using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261227063401_Notifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "notification_choices",
            schema: "home",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                lead_days = table.Column<short>(type: "smallint", nullable: true),
                lead_time = table.Column<TimeOnly>(type: "time", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_notification_choices", x => new { x.person_id, x.kind });
                table.CheckConstraint("ck_notification_choices_lead", "lead_days BETWEEN 0 AND 7");
                table.ForeignKey(
                    name: "FK_notification_choices_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "notifications_sent",
            schema: "home",
            columns: table => new
            {
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                about = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_notifications_sent", x => new { x.person_id, x.kind, x.about, x.due_at });
                table.ForeignKey(
                    name: "FK_notifications_sent_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "push_devices",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: false),
                is_adult = table.Column<bool>(type: "boolean", nullable: false),
                endpoint = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                p256dh = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                auth = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                label = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                failures = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_push_devices", x => x.id);
                table.ForeignKey(
                    name: "FK_push_devices_people_person_id",
                    column: x => x.person_id,
                    principalSchema: "home",
                    principalTable: "people",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "vapid_keys",
            schema: "home",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false),
                public_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                private_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_vapid_keys", x => x.id);
                table.CheckConstraint("ck_vapid_keys_one", "id = 1");
            });

        migrationBuilder.CreateIndex(
            name: "IX_notifications_sent_sent_at",
            schema: "home",
            table: "notifications_sent",
            column: "sent_at");

        migrationBuilder.CreateIndex(
            name: "IX_push_devices_endpoint",
            schema: "home",
            table: "push_devices",
            column: "endpoint",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_push_devices_person_id",
            schema: "home",
            table: "push_devices",
            column: "person_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "notification_choices",
            schema: "home");

        migrationBuilder.DropTable(
            name: "notifications_sent",
            schema: "home");

        migrationBuilder.DropTable(
            name: "push_devices",
            schema: "home");

        migrationBuilder.DropTable(
            name: "vapid_keys",
            schema: "home");
    }
}
