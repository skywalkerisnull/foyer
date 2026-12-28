-- Whether anybody is in Foyer twice, before and after ADR-0014 is deployed. Counts only: no name, subject or id is ever in the answer.
-- One statement that reads. deploy/check-people.sh runs it so that it can't write. A table this version hasn't got counts as "not here yet".
WITH asked (n, says, wants, needs, query) AS (VALUES
  (1, 'People', NULL, 'home.people', 'SELECT count(*) AS c FROM home.people'),
  (2, 'of them, with a sign-in', NULL, 'home.people', 'SELECT count(*) AS c FROM home.people WHERE subject IS NOT NULL'),
  (3, 'Subjects that are more than one person''s', '0', 'home.people', 'SELECT count(*) AS c FROM (SELECT FROM home.people WHERE subject IS NOT NULL GROUP BY subject HAVING count(*) > 1) t'),
  (4, 'First names more than one person has: ask someone who knows them whether they''re the same', '0', 'home.people',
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
  (11, 'Subjects Prospera knows and Foyer doesn''t', '0', 'prospera.people',
      'SELECT count(DISTINCT m.subject) AS c FROM prospera.people m WHERE m.subject IS NOT NULL AND NOT EXISTS (SELECT FROM home.people p WHERE p.subject = m.subject)'),
  (12, 'People an assistant has done something for in the last 90 days: its token''s subject was theirs', NULL, 'home.assistant_acts', 'SELECT count(DISTINCT person_id) AS c FROM home.assistant_acts'),
  (13, 'People who let an assistant in, and it has done nothing since: try it, as its token''s subject may not be theirs', '0', 'home.assistant_grants',
      'SELECT count(DISTINCT g.person_id) AS c FROM home.assistant_grants g WHERE NOT EXISTS (SELECT FROM home.assistant_acts a WHERE a.person_id = g.person_id AND a.assistant = g.assistant)'))
SELECT says, CASE WHEN to_regclass(needs) IS NULL THEN 'not here yet' ELSE (xpath('/row/c/text()', query_to_xml(query, false, true, '')))[1]::text END AS count,
  CASE WHEN wants IS NULL THEN '' ELSE 'should be ' || wants END AS should
FROM asked ORDER BY n;
