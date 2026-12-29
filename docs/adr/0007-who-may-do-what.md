# ADR-0007: Who may do what

27 December 2026. Built, except what it says of assistants, which comes with ADR-0006.

## Context

Someone is an adult or a child, from their sign-in, and a part is open to everyone or to adults. That can't say "this child may add recipes", "Gran may
look at the garden and nothing else", or "this assistant may read the plan". ADR-0006 needs the last.

## Decision

- **Two questions, asked by the shell for every part.** May this person open it? May they do this in it?
- **A part lists its permissions** in `ModuleInfo`, as it does its notifications: an id (`mise.plan`), a title ("Change the week's plan") and who has it to begin with,
  adults, everyone, or nobody at all (`StartsOff`, for what can't be undone: an adult gives it to whoever should have it, themselves too). Few, and named for what someone would say, not for methods.
- **An adult changes either, per person**, on that person's page: open or closed for each part, and each permission given or taken away. Unsaid, what the part began with holds.
  So nothing changes for anyone until an adult changes it.
- **A part is open to everyone, to adults, or only to those let in** (28 December 2026). A person's own yes or no beats all three, so one child can be let into an adults' part.
  For one only those let in may open (Prospera), an adult who's in decides who else is, what they may do there, and whether it opens wider, and the last adult stays. The first in is
  someone the server's settings name (`Home:FirstIn`), never whoever signs in first; they can always let themselves in, which is also the way back when the only one in has lost their sign-in.
  Only someone who has signed in can be let in: until then they're a name, and whoever signs in by it first would have their place. Someone whose sign-in changes between adult and child is let in afresh. Who was let in and put out, and by whom, is shown to the adults who are in. Changing a part to this keeps in the adults
  who can open it. A part not ready for children says so (`NoChildren`), and letting one in isn't offered.
- **One limit stays.** Only adults
  manage people, parts and permissions: that comes from the sign-in, so nobody can lock every adult out.
- **A policy per permission.** `[Authorize(Policy = "mise.plan")]` on a method, a page or a form's address, and `user.May("mise.plan")` where a page decides what to show. The answer is
  worked out in the container that's asked, from `home`, a second old at most like the parts themselves, and never put in a token or a session.
  The second (`Home:PartsKept`) is counted from when the database was asked, not from when it answered, and in the container a change is made in it counts at once.
- **While the database doesn't answer, the last answer does for up to 30 seconds** (`Home:PartsMakeDo`), so that a stumble doesn't close the house. Someone put out just before it can still get in for
  as long, in any container but the one it was done in. That was decided, knowing it.
- **An assistant has the smaller of two**: what its person may do, and what was approved for it (ADR-0006). A permission says whether assistants may be given it at all.
- A refusal is as now: a closed part doesn't exist, and a permission someone hasn't got is "That's for adults" reworded to "That isn't yours to change".

## Consequences

- Mise's single "adults only" rule becomes a few permissions. Its API's rules stay where they are; only the policy's name changes.
- Notifications, search, Home's cards, links between parts and `/mcp` all ask the same question, so they follow without work of their own.
- Mise has five: `mise.plan`, `mise.recipes`, `mise.shopping`, `mise.freezer` (which marks meals cooked) and `mise.kitchen`. Adults have them all to begin with.
- Who the household is (removing and merging people, moving sign-ins) is no permission: it stays with adults, in Mise too.
- Closing a part to one person holds if the part is opened wider later.
- The API takes only tokens given to Foyer's own programs (`Auth:ApiClients`, Foyer itself unless said), so another program's can't arrive as someone nobody has set anything for.
- What was said is kept in `home.person_access`, only where it differs; for someone not yet seen signing in, always. Whether someone counts as an adult is still asked of the sign-in in front of us; `people.signed_in_as_adult`
  only lets their page show it.
- A sign-in no person is linked to has what anyone new has. An assistant with a registration of its own must therefore carry the same subject as its person, or be refused (ADR-0006).
- A person has to be known in `home` before anything is changed for them, which signing in once does.
