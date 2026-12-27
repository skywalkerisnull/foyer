# ADR-0001: Blazor static SSR with htmx for the web pages

**Status:** Accepted, 2026-12-25
**Deviates from:** ARCH-070 (Blazor Server + MudBlazor by default)

## Context

ARCH-070 makes interactive Blazor Server with MudBlazor the default. That holds a live connection and state for each user. Prospera is mostly lists, forms and server-drawn charts, often used on a phone. Mise made the same deviation in its ADR-0002, and Prospera is to be configured like Mise.

## Decision

1. Pages use Blazor static SSR only: no `@rendermode`, circuit or WebAssembly.
2. htmx provides partial updates, with endpoints returning component fragments.
3. Every action also works as a plain form post without JavaScript.
4. No MudBlazor. Components are plain HTML and CSS. ARCH-071 and ARCH-072 still apply.

## Consequences

- Stateless pages that tolerate poor connections and are easy to test over HTTP.
- We build our own components, and fragment endpoints are a second set of routes to maintain.

## Revisit when

Scenario comparison (release 3, forecast and what-ifs) needs client-side interaction that htmx makes awkward.
