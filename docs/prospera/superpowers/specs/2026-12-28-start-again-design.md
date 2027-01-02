# Start again: clearing Prospera, and putting it back

28 December 2026. A page that clears all of Prospera's data. It deletes a household's whole financial history if it goes wrong, so being right comes
before being quick or handsome.

## What was promised

- Only someone who is in Prospera and may change its records (`prospera.change`) can do it. Never a child or an assistant.
- The full Excel export is offered first.
- A phrase is typed to confirm, and the API checks it.
- Everyone in Prospera sees who did it and when.
- The data is kept for 7 days, or as many as the home had chosen when it was cleared, and can be put back. Then it is deleted for good.

## How it works

`StartAgainService` (`StartAgain/`) has three calls: what happened and what is kept, start again, and put back. The work is `KeptCopies`, in one transaction, all or nothing.

**Starting again**

1. Hold all that's the home's (below). Refuse if somebody has started again or put something back since the page was opened.
2. Drop uploaded files nobody has imported, and everyone's agreement to assistants.
3. Copy each table's rows to `kept_rows`, each as JSON with its table's name, and to `kept_tables` which columns they had. Both have the home, as every table has ([homes kept apart](../../../design/homes-apart.md)). Count both sides, and stop if they differ.
4. Delete the rows, children before parents, and put back what a new installation starts with.
5. Write down who, when, and until when the copy is kept.

**Putting back** does 1 to 3 for what is there now, deletes it, inserts the kept rows, parents before children, and drops the copy they came from. So it is a swap: what was entered since is itself kept
for 7 days, and can be put back.

### Which tables

Every table in Prospera's schema, found in the database's own catalogue, except those named in `KeptCopies.LeftAlone`. A table that a later migration adds is therefore copied and cleared without anybody
remembering to; a test lists the tables by name, and fails until somebody has looked at the new one.

| Left alone | Why |
|---|---|
| `__EFMigrationsHistory` | It says what the tables look like, which doesn't change. |
| `household_version` | It only moves forward. Were it to go back, an answer remembered from before could be taken for today's. |
| `start_agains` | The record itself. |
| `kept_rows`, `kept_tables` | What's kept. |

Two that could have gone either way:

- **`account_number_keys` goes with the rest.** It is the key that the remembered account numbers were made with, so it belongs with them: it comes back with them, and is deleted for good with them. A cleared
  Prospera makes a new one at its first import, as a new one does.
- **`sent_forms` goes with the rest.** Its rows are about forms of people who are no longer there, and a cleared Prospera should be as a new one. Put back, a form from before is still known to have been sent.
  What it can't do is stop *this* form being done twice, since clearing removes the row. So each request carries an id of its own, which is the record's key: the same id again is answered and not done.

Only the home's own rows are copied, cleared and put back: every question names it. What goes back is the home's that puts it back.

Nobody in `home` is changed. Who somebody is in Foyer (`people.person_id`) comes back as it is by then: two who were made one there are so in the copy as well, and someone who has gone is nobody there. While a copy has them,
Prospera says it has something of theirs. Who is let in stays. People in Prospera choose their name again.

### What a new installation starts with

The migrations insert nothing but the 32 rows of `household_version`. The rest is put there at start-up: the starter categories, and the joint budget. Clearing calls the same two functions, so there is no
second list to keep. A test compares a cleared Prospera with a new one, table by table.

### DELETE, not TRUNCATE

TRUNCATE is quicker, but someone who is in the middle of reading (an export, a forecast) would see half of a household: it takes rows away from snapshots taken before it. After DELETE they finish with what
they began with. DELETE also moves `household_version` through the trigger on each row, as any change does.

### Someone else at work

Whoever writes moves one of their home's 32 counts in `household_version` and holds it until they've saved. So whoever clears takes all 32, and then every row of the home's: nobody is in the middle of a save then, and whoever
begins one waits. Reading goes on, and so does every other home. They are asked for all at once and never waited for while some are held, so they can't deadlock with somebody's save. If they can't be had within five seconds it is
refused, in plain words, with nothing changed.

A save that was waiting then finds its account, person or category gone and is answered as for anything deleted meanwhile. The foreign keys see to it that nothing is attached to what isn't there.

Two people pressing at once: the second is told that Prospera has just been started again, because the page's form says which event it knew of last.

### A migration in between

Rows go back by column name. A column the copy hasn't got takes its default. Whatever can't be done like that (a table or column that is gone, a new column that must have a value, a rule the old
rows break) refuses the whole thing and changes nothing; the copy is still there.

What the names can't show is a migration that gives a column another meaning, or that fills a new table or column from old records: that would be empty after putting back, and figures would be wrong.
So each copy has the list of migrations it was made under. It goes back only if every migration since has said that older copies fit, with `[CopiesFit(true, because: "…")]`. One that said false, or nothing,
refuses it in the same words, and the copy stays. A unit test fails for a migration that says nothing. Refusing after any migration would be simpler, but releases are frequent and would break the promise of
7 days. The whole list is kept rather than the latest: a migration from a branch that took longer has an earlier date than one that is there already, and would be missed.

### Getting rid of it

`KeptCopyCleaner` deletes what is past its 7 days every ten minutes, and at start-up, also while Prospera is turned off, as with uploaded files. One that is past its time and not yet dropped can't be put back.

Three copies are kept at most. At the limit starting again is refused, and says when the oldest goes: none is ever dropped to make room. Putting back swaps one for one, so it always works.

**Uploaded files.** People were told that a file they upload is gone within a day. Seven more in a copy would break that, so drafts are discarded first, and the page says so.

**Agreement to AI assistants.** A person agrees for themselves. In between they may have thought better of it, and somebody else's press shouldn't agree for them. So it isn't brought back, and
everyone is asked again, as when a sign-in is unlinked.

**The backups.** Backups are of the whole database and are kept for a while. One has what's kept in it as well, so the old
data stays in those made until it is deleted, for as long as the last of them is kept. The page says this.

**Copies from before.** Until January 2027 each copy was a schema of its own, `prospera_kept_<id>`. One that's there can be put back until its days are over, and is dropped then. The nightly backup holds its tables while it reads
them: putting it back is refused meanwhile, and the cleaner leaves it to its next round. The code for them can go once every home has had a version with rows for a week.

**Going back a version.** The version before refuses to clear or put back, as it doesn't know of `people.person_id`, and changes nothing. A copy past its days it marks as gone and leaves the rows, which this version then deletes.

### Nothing remembered survives

`HouseholdMemory` and `AttentionMemory` go by `household_version`, which moves in the same transaction. The form is sent as an ordinary one, so the browser loads a new page and what its scripts had fetched
ahead is gone.

## The page

`/prospera/profile/start-again`, linked at the foot of "Your profile" and nowhere in the menu. Search finds it. It says what goes, what stays, how long it can be undone, and what the backups keep; then offers the export; then has the
phrase, "clear everything". Under it, what is kept, each with its button, and what happened before.

It works for somebody who hasn't chosen their name again, and "Which of these is you?" has a line to it for as long as something can be put back. Everyone but the one who did it has a line in "Needs a look"
for as long.

Putting back asks for no phrase: it is a swap, and can itself be undone.

No amounts or names go in the log. The record keeps the name of who did it.
