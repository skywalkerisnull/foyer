-- Whether anybody is in Foyer twice, before and after ADR-0014 is deployed, and whether its last step would shut anybody out. Counts only: no name, subject or id is ever in the answer.
-- One statement that reads. deploy/check-people.sh runs it so that it can't write. What needs a table this version hasn't got is "not known yet".
WITH asked (n, says, wants, needs, query) AS (VALUES
  (1, 'People', NULL, 'home.people', 'SELECT count(*) AS c FROM home.people'),
  (2, 'of them, with a sign-in', NULL, 'home.people', 'SELECT count(*) AS c FROM home.people WHERE subject IS NOT NULL'),
  (3, 'Subjects that are more than one person''s', '0', 'home.people', 'SELECT count(*) AS c FROM (SELECT FROM home.people WHERE subject IS NOT NULL GROUP BY subject HAVING count(*) > 1) t'),
  (4, 'First names more than one person has: ask someone who knows them whether they''re the same', NULL, 'home.people',
      'SELECT count(*) AS c FROM (SELECT FROM home.people GROUP BY lower(split_part(btrim(name), '' '', 1)) HAVING count(*) > 1) t'),
  (5, 'People with no sign-in: whoever signs in next could be asked if they''re one of them', NULL, 'home.people', 'SELECT count(*) AS c FROM home.people WHERE subject IS NULL'),
  (6, 'Lasting ids (oid) that are more than one person''s', '0', 'home.sign_ins',
      'SELECT count(*) AS c FROM (SELECT FROM home.sign_ins WHERE object_id IS NOT NULL GROUP BY issuer, object_id HAVING count(*) > 1) t'),
  (7, 'Sign-ins whose lasting id was somebody else''s already, so it wasn''t written: the same person twice', '0', 'home.sign_ins',
      'SELECT count(*) AS c FROM home.sign_ins WHERE issuer IS NOT NULL AND object_id IS NULL'),
  (8, 'Sign-ins not seen since the deploy: their lasting id isn''t known until they next sign in', NULL, 'home.sign_ins', 'SELECT count(*) AS c FROM home.sign_ins WHERE issuer IS NULL'),
  (9, 'Sign-ins that aren''t the one written on the person', '0', 'home.sign_ins',
      'SELECT count(*) AS c FROM home.people p FULL JOIN home.sign_ins s ON s.person_id = p.id WHERE p.subject IS DISTINCT FROM s.subject'),
  (10, 'Subjects Mise knows and Foyer doesn''t', '0', 'mise.people',
      'SELECT count(DISTINCT m.subject) AS c FROM mise.people m WHERE m.subject IS NOT NULL AND NOT EXISTS (SELECT FROM home.people p WHERE p.subject = m.subject)'),
  -- Prospera knows people by issuer and lasting id, which Foyer has written down only once everyone has signed in since the deploy.
  (11, 'Sign-ins Prospera knows and Foyer doesn''t', '0', 'prospera.people,home.sign_ins',
      'SELECT CASE WHEN EXISTS (SELECT FROM home.sign_ins WHERE issuer IS NULL) THEN ''not known yet'' ELSE (SELECT count(*) FROM prospera.people m WHERE m.subject IS NOT NULL
         AND NOT EXISTS (SELECT FROM home.sign_ins s WHERE s.issuer = m.issuer AND coalesce(s.object_id, s.subject) = m.subject))::text END AS c'),
  (12, 'People an assistant has done something for in the last 90 days: its token''s subject was theirs', NULL, 'home.assistant_acts', 'SELECT count(DISTINCT person_id) AS c FROM home.assistant_acts'),
  (13, 'People who let an assistant in, and it has done nothing since: try it, as its token''s subject may not be theirs', '0', 'home.assistant_grants',
      'SELECT count(DISTINCT g.person_id) AS c FROM home.assistant_grants g WHERE NOT EXISTS (SELECT FROM home.assistant_acts a WHERE a.person_id = g.person_id AND a.assistant = g.assistant)'),
  -- What somebody's membership says holds from ADR-0028's step 2c on, if their sign-in says no less. The first two shut somebody out.
  (14, 'People with no membership: they couldn''t get in. Each start fills in what''s missing', '0', 'home.memberships',
      'SELECT count(*) AS c FROM home.people p WHERE NOT EXISTS (SELECT FROM home.memberships m WHERE m.person_id = p.id)'),
  (15, 'GOING BACK to a version before step 2c: people who have been put out, and could get in again', NULL, 'home.memberships',
      'SELECT count(*) AS c FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.subject IS NOT NULL AND m.ends_on < current_date'),
  (16, 'People who last signed in as an adult and are a child by their membership, or the other way: an adult says which on their page', '0', 'home.memberships',
      'SELECT count(*) AS c FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.signed_in_as_adult IS NOT NULL AND (m.kind = 1) <> p.signed_in_as_adult'),
  (17, 'People shown as an adult or a child who are the other by their membership: from step 2c on the page shows that', NULL, 'home.memberships',
      'SELECT count(*) AS c FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE m.kind IN (1, 2) AND m.kind <> p.role'),
  (18, 'Adults who have signed in as one: with none, nobody could manage the home', NULL, 'home.memberships',
      'SELECT count(*) AS c FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.subject IS NOT NULL AND p.signed_in_as_adult AND m.kind = 1 AND (m.ends_on IS NULL OR m.ends_on >= current_date)'),
  (19, 'GOING BACK to a version before step 2c: people who were made a child, and are adults again if their sign-in says so', NULL, 'home.memberships',
      'SELECT count(*) AS c FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.subject IS NOT NULL AND m.kind = 2 AND m.updated_at > m.created_at'),
  -- What a sign-in said isn't kept when it's more than they are here, so these can only be looked at with the provider.
  (20, 'GOING BACK to a version before step 2c: all children who sign in. Look with the provider that none of their sign-ins says adult', NULL, 'home.memberships',
      'SELECT count(*) AS c FROM home.people p JOIN home.memberships m ON m.person_id = p.id WHERE p.subject IS NOT NULL AND m.kind = 2'))
SELECT says, CASE WHEN EXISTS (SELECT FROM unnest(string_to_array(needs, ',')) t WHERE to_regclass(t) IS NULL) THEN 'not known yet' ELSE (xpath('/row/c/text()', query_to_xml(query, false, true, '')))[1]::text END AS count,
  CASE WHEN wants IS NULL THEN '' ELSE 'should be ' || wants END AS should
FROM asked ORDER BY n;
