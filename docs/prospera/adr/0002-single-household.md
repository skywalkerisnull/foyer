# ADR-0002: One household per deployment

**Status:** Accepted, 2026-12-25
**Deviates from:** ARCH-023 (tenant column and forced row-level security), IDN-033 (tenant from the token)

## Context

Both rules assume several customers share a deployment. Prospera serves one household on its own server, and both people in it see everything.

## Decision

1. No tenant column, row-level security policy or tenant claim.
2. Authorisation still applies: every request needs the `member` role, checked at the service (IDN-032, IDN-034).
3. Account ownership is reporting data. It is not an access rule.

## Consequences

- Simpler schema, queries and tests.
- Making some accounts private later, or adding a second household, needs a data migration and a review of every query.

## Revisit when

Either person wants something kept private, or a second household wants to share the deployment.
