using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>
/// The trigger's function finds its table whatever the search path of the connection that writes, such as someone's at psql. Migrations run with
/// Prospera's own schema first, so that is the one it is given.
/// </summary>
public partial class _20261227100000_CountWritesFromAnywhere : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$
        BEGIN
            EXECUTE format('ALTER FUNCTION household_moved() SET search_path = %I, pg_temp', current_schema());
        END
        $$;
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("ALTER FUNCTION household_moved() RESET search_path;");
}
