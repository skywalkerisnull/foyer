using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>Adds the categories for road tolls, for haircuts and the like, and for professional memberships and events, each where its group is there already and none has such a name. A new household has it from the start.</summary>
[CopiesFit(true, because: "a few categories more or less change nothing about what a copy holds")]
public partial class _20261230095500_MoreCategories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        """
        INSERT INTO categories (id, name, group_name, kind, archived)
        SELECT gen_random_uuid(), n.name, n.group_name, 'Spending', false
        FROM (VALUES ('Tolls', 'Transport', ARRAY['toll', 'tolls', 'road tolls']),
                     ('Personal grooming', 'Personal', ARRAY['personal grooming', 'grooming', 'personal care', 'haircuts', 'hair and beauty']),
                     ('Professional memberships and events', 'Other', ARRAY['professional memberships and events', 'professional memberships', 'professional events', 'memberships'])) AS n (name, group_name, names)
        WHERE EXISTS (SELECT 1 FROM categories c WHERE c.group_name = n.group_name AND c.kind = 'Spending' AND NOT c.archived)
          AND NOT EXISTS (SELECT 1 FROM categories c WHERE lower(c.name) = ANY (n.names));
        """);

    /// <summary>It stays: something may have it by now.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
