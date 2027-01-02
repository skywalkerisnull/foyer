using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20270102074821_HomesOfAnAccount : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The one question across homes (ADR-0028, section 3). It runs as its owner, for whom no policy holds, and answers for one account only. Whoever has the lasting id a provider gives is the
        // same account under a new subject, and a sign-in from before its provider was written down goes by its subject alone: as SignInRules has it.
        migrationBuilder.Sql("""
            CREATE FUNCTION home.homes_of(issuer text, subject text, object_id text)
            RETURNS TABLE (id uuid, name text, created_at timestamptz, kind smallint, ends_on date)
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                SELECT h.id, h.name::text, h.created_at, m.kind, m.ends_on
                FROM home.sign_ins s JOIN home.memberships m ON m.person_id = s.person_id JOIN home.households h ON h.id = m.household_id
                WHERE (s.subject = $2 AND (s.issuer = $1 OR s.issuer IS NULL)) OR (s.issuer = $1 AND s.object_id = $3)
            $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION home.homes_of(text, text, text);");
    }
}
