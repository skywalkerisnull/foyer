using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <summary>
/// The installation's own rows get tables of their own (ADR-0028, step 5). For one release every version writes the old tables, and the database copies what's the installation's to the new, which this one reads. So
/// the version before can run on them, and this one after it, with nothing lost. A later migration takes the copying away, and what it copied from.
/// </summary>
public partial class _20270102030335_SplitInTwo : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "running_parts",
            schema: "home",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                is_installed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                features = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                instance = table.Column<Guid>(type: "uuid", nullable: true),
                seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                files = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_running_parts", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "server_marks",
            schema: "home",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_server_marks", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "server_setting_changes",
            schema: "home",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                setting = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                level = table.Column<short>(type: "smallint", nullable: false),
                value_before = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                least = table.Column<int>(type: "integer", nullable: true),
                most = table.Column<int>(type: "integer", nullable: true),
                choices = table.Column<string[]>(type: "text[]", nullable: true),
                locked = table.Column<bool>(type: "boolean", nullable: false),
                changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                copy_of = table.Column<long>(type: "bigint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_server_setting_changes", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "server_setting_values",
            schema: "home",
            columns: table => new
            {
                setting = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                level = table.Column<short>(type: "smallint", nullable: false),
                value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                least = table.Column<int>(type: "integer", nullable: true),
                most = table.Column<int>(type: "integer", nullable: true),
                choices = table.Column<string[]>(type: "text[]", nullable: true),
                locked = table.Column<bool>(type: "boolean", nullable: false),
                fixed_at = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_server_setting_values", x => new { x.setting, x.level });
            });

        migrationBuilder.CreateTable(
            name: "server_settings_version",
            schema: "home",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                began = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_server_settings_version", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_server_setting_changes_copy_of",
            schema: "home",
            table: "server_setting_changes",
            column: "copy_of",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_server_setting_changes_setting_at",
            schema: "home",
            table: "server_setting_changes",
            columns: new[] { "setting", "at" });

        // Whoever changes a setting takes its version first, so this waits for them there, and then nobody writes until it's all in.
        migrationBuilder.Sql("""
            LOCK TABLE home.settings_version, home.setting_values, home.setting_changes, home.settings, home.parts IN SHARE ROW EXCLUSIVE MODE;

            CREATE FUNCTION home.copy_part() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'DELETE' THEN DELETE FROM home.running_parts WHERE id = OLD.id; RETURN NULL; END IF;
                INSERT INTO home.running_parts (id, is_installed, features, instance, seen_at, started_at, files)
                VALUES (NEW.id, NEW.is_installed, NEW.features, NEW.instance, NEW.seen_at, NEW.started_at, NEW.files)
                ON CONFLICT (id) DO UPDATE SET is_installed = excluded.is_installed, features = excluded.features, instance = excluded.instance, seen_at = excluded.seen_at, started_at = excluded.started_at, files = excluded.files;
                RETURN NULL;
            END $$;
            -- Not when only who it's on for was changed: that's the home's, and waits for nobody else's.
            CREATE TRIGGER copy_part AFTER INSERT OR DELETE ON home.parts FOR EACH ROW EXECUTE FUNCTION home.copy_part();
            CREATE TRIGGER copy_part_that_runs AFTER UPDATE ON home.parts FOR EACH ROW
                WHEN ((OLD.is_installed, OLD.features, OLD.instance, OLD.seen_at, OLD.started_at, OLD.files) IS DISTINCT FROM (NEW.is_installed, NEW.features, NEW.instance, NEW.seen_at, NEW.started_at, NEW.files))
                EXECUTE FUNCTION home.copy_part();

            -- Levels 2 and 3 are the server's files and whoever runs Foyer. From 4 on it's a home's.
            CREATE FUNCTION home.copy_setting_value() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE turn bigint;
            BEGIN
                IF TG_OP = 'DELETE' THEN DELETE FROM home.server_setting_values WHERE setting = OLD.setting AND level = OLD.level; RETURN NULL; END IF;
                -- Somebody who's gone, or is now another: nothing is said that wasn't.
                IF TG_OP = 'UPDATE' AND to_jsonb(NEW) - 'changed_by' = to_jsonb(OLD) - 'changed_by' THEN
                    UPDATE home.server_setting_values SET changed_by = NEW.changed_by WHERE setting = NEW.setting AND level = NEW.level;
                    RETURN NULL;
                END IF;
                UPDATE home.server_settings_version SET version = version + 1 WHERE id = 1 RETURNING version INTO STRICT turn;
                INSERT INTO home.server_setting_values (setting, level, value, least, most, choices, locked, fixed_at, version, changed_by, changed_at)
                VALUES (NEW.setting, NEW.level, NEW.value, NEW.least, NEW.most, NEW.choices, NEW.locked, NEW.fixed_at, turn, NEW.changed_by, NEW.changed_at)
                ON CONFLICT (setting, level) DO UPDATE SET value = excluded.value, least = excluded.least, most = excluded.most, choices = excluded.choices, locked = excluded.locked, fixed_at = excluded.fixed_at,
                    version = excluded.version, changed_by = excluded.changed_by, changed_at = excluded.changed_at;
                RETURN NULL;
            END $$;
            CREATE TRIGGER copy_setting_value AFTER INSERT OR UPDATE ON home.setting_values FOR EACH ROW WHEN (NEW.level < 4) EXECUTE FUNCTION home.copy_setting_value();
            CREATE TRIGGER copy_setting_value_gone AFTER DELETE ON home.setting_values FOR EACH ROW WHEN (OLD.level < 4) EXECUTE FUNCTION home.copy_setting_value();

            CREATE FUNCTION home.copy_setting_change() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'DELETE' THEN DELETE FROM home.server_setting_changes WHERE copy_of = OLD.id;
                ELSIF TG_OP = 'UPDATE' THEN UPDATE home.server_setting_changes SET changed_by = NEW.changed_by WHERE copy_of = NEW.id;
                ELSE
                    INSERT INTO home.server_setting_changes (setting, level, value_before, value, least, most, choices, locked, changed_by, at, copy_of)
                    VALUES (NEW.setting, NEW.level, NEW.value_before, NEW.value, NEW.least, NEW.most, NEW.choices, NEW.locked, NEW.changed_by, NEW.at, NEW.id);
                END IF;
                RETURN NULL;
            END $$;
            CREATE TRIGGER copy_setting_change AFTER INSERT OR UPDATE ON home.setting_changes FOR EACH ROW WHEN (NEW.level < 4) EXECUTE FUNCTION home.copy_setting_change();
            CREATE TRIGGER copy_setting_change_gone AFTER DELETE ON home.setting_changes FOR EACH ROW WHEN (OLD.level < 4) EXECUTE FUNCTION home.copy_setting_change();

            -- Emptied, they count as others from then on, as the old ones do.
            CREATE FUNCTION home.empty_setting_copies() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_TABLE_NAME = 'setting_changes' THEN DELETE FROM home.server_setting_changes WHERE copy_of IS NOT NULL;
                ELSE
                    DELETE FROM home.server_setting_values;
                    UPDATE home.server_settings_version SET version = version + 1, began = gen_random_uuid();
                END IF;
                RETURN NULL;
            END $$;
            CREATE TRIGGER empty_setting_copies AFTER TRUNCATE ON home.setting_values FOR EACH STATEMENT EXECUTE FUNCTION home.empty_setting_copies();
            CREATE TRIGGER empty_setting_copies AFTER TRUNCATE ON home.setting_changes FOR EACH STATEMENT EXECUTE FUNCTION home.empty_setting_copies();

            CREATE FUNCTION home.copy_mark() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'DELETE' THEN DELETE FROM home.server_marks WHERE id = OLD.id; RETURN NULL; END IF;
                INSERT INTO home.server_marks (id, value) VALUES (NEW.id, NEW.value) ON CONFLICT (id) DO UPDATE SET value = excluded.value;
                RETURN NULL;
            END $$;
            CREATE TRIGGER copy_mark AFTER INSERT OR UPDATE ON home.settings FOR EACH ROW WHEN (NEW.id = 'home.gateway_for') EXECUTE FUNCTION home.copy_mark();
            CREATE TRIGGER copy_mark_gone AFTER DELETE ON home.settings FOR EACH ROW WHEN (OLD.id = 'home.gateway_for') EXECUTE FUNCTION home.copy_mark();

            INSERT INTO home.running_parts (id, is_installed, features, instance, seen_at, started_at, files) SELECT id, is_installed, features, instance, seen_at, started_at, files FROM home.parts;
            INSERT INTO home.server_settings_version (id, version, began) VALUES (1, coalesce((SELECT max(version) FROM home.settings_version), 0), gen_random_uuid());
            INSERT INTO home.server_setting_values (setting, level, value, least, most, choices, locked, fixed_at, version, changed_by, changed_at)
                SELECT setting, level, value, least, most, choices, locked, fixed_at, version, changed_by, changed_at FROM home.setting_values WHERE level < 4;
            INSERT INTO home.server_setting_changes (setting, level, value_before, value, least, most, choices, locked, changed_by, at, copy_of)
                SELECT setting, level, value_before, value, least, most, choices, locked, changed_by, at, id FROM home.setting_changes WHERE level < 4 ORDER BY id;
            INSERT INTO home.server_marks (id, value) SELECT id, value FROM home.settings WHERE id = 'home.gateway_for';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Nothing is only in the new ones.
        migrationBuilder.Sql("""
            DROP FUNCTION home.copy_part() CASCADE;
            DROP FUNCTION home.copy_setting_value() CASCADE;
            DROP FUNCTION home.copy_setting_change() CASCADE;
            DROP FUNCTION home.empty_setting_copies() CASCADE;
            DROP FUNCTION home.copy_mark() CASCADE;
            """);

        migrationBuilder.DropTable(
            name: "running_parts",
            schema: "home");

        migrationBuilder.DropTable(
            name: "server_marks",
            schema: "home");

        migrationBuilder.DropTable(
            name: "server_setting_changes",
            schema: "home");

        migrationBuilder.DropTable(
            name: "server_setting_values",
            schema: "home");

        migrationBuilder.DropTable(
            name: "server_settings_version",
            schema: "home");
    }
}
