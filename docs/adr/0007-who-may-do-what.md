# ADR-0007: Who may do what

27 December 2026. Proposed; not built.

## Context

Someone is an adult or a child, from their sign-in, and a part is open to everyone or to adults. That can't say "this child may add recipes", "Gran may
look at the garden and nothing else", or "this assistant may read the plan". ADR-0006 needs the last.

## Decision

- **Two questions, asked by the shell for every part.** May this person open it? May they do this in it?
- **A part lists its permissions** in `ModuleInfo`, as it does its notifications: an id (`mise.plan`), a title ("Change the week's plan") and who has it to begin with,
  adults or everyone. Few, and named for what someone would say, not for methods.
- **An adult changes either, per person**, on that person's page: open or closed for each part, and each permission given or taken away. Unsaid, what the part began with holds.
  So nothing changes for anyone until an adult changes it.
- **A part can say every adult has all of it** (`ModuleInfo.AdultsAlways`), as Prospera does: money held jointly isn't one adult's to close to the other. It's checked where the answer is
  worked out, not only on the page, and a person's page shows it as fixed. It says nothing about assistants, who still need approving.
- **Two limits stay.** A part that says it's for adults only (Prospera) can't be opened to a child until an adult opens the part itself to children in Settings. And only adults
  manage people, parts and permissions: that comes from the sign-in, so nobody can lock every adult out.
- **A policy per permission.** `[Authorize(Policy = "mise.plan")]` on a method, a page or a form's address, and `user.May("mise.plan")` where a page decides what to show. The answer is
  worked out in the container that's asked, from `home`, a second old at most like the parts themselves, and never put in a token or a session.
- **An assistant has the smaller of two**: what its person may do, and what was approved for it (ADR-0006). A permission says whether assistants may be given it at all.
- A refusal is as now: a closed part doesn't exist, and a permission someone hasn't got is "That's for adults" reworded to "That isn't yours to change".

## Consequences

- Mise's single "adults only" rule becomes a few permissions. Its API's rules stay where they are; only the policy's name changes.
- Notifications, search, Home's cards, links between parts and `/mcp` all ask the same question, so they follow without work of their own.
- A person has to be known in `home` before anything is changed for them, which signing in once does.
