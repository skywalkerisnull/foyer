# A sign-in that is lost

Only the person who is linked can undo their link, so nobody can take someone else's place. When a sign-in is gone for good (the account was deleted, say), whoever looks after the server frees the
person, having checked with them. The commands take the PostgreSQL container and its administrator to be called `postgres`, and the database `foyer`:

```bash
docker exec -it postgres psql -U postgres -d foyer
```
```sql
BEGIN;
SELECT id, display_name FROM prospera.people;
UPDATE prospera.people SET issuer = NULL, subject = NULL WHERE id = '<their id>';
DELETE FROM prospera.assistant_agreements;  -- everyone's, as when a person unlinks themselves
COMMIT;
```

They sign in with the new account, are let into Prospera, open it and choose their name. Until they do, any adult who can open Prospera and has no person yet could choose it, so do it together.
