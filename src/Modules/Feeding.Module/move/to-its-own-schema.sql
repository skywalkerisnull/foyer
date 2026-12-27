-- For a copy of the old app's database, never the one it uses: its tables, sequences and types, from "public" to "feeding".
-- The old app's sign-in keys and its cache stay behind: the tables come, empty, as the migrations expect them.
BEGIN;
TRUNCATE public."DataProtectionKeys", public."DistributedCache";
CREATE SCHEMA feeding;
DO $$
DECLARE t record;
BEGIN
    -- A table brings its indexes, and the sequences its ids come from.
    FOR t IN SELECT tablename FROM pg_tables WHERE schemaname = 'public' LOOP
        EXECUTE format('ALTER TABLE public.%I SET SCHEMA feeding', t.tablename);
    END LOOP;
END $$;
ALTER EXTENSION pg_trgm SET SCHEMA feeding;
COMMIT;
