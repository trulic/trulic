---
status: accepted
date: 2026-12-18
---

# ADR-0075. Search the text that the guide shows

## Context

Two modules declare `Allocate`. Their rules give the spare cent to different recipients (#1380).
A reader who remembers a phrase from a rule cannot find it by the declaration name alone (#1386).
The guide must open offline, keep redacted values out, and keep each verdict with the statement that it judges.

## Decision

The search reads each passage from the page itself: a description, a rationale, an author's reason, a rule, a check, an arrow, a `never` claim, a verify block or an example.
The page marks each passage with its kind and, for a verify block or a claim, its own result.
A row keeps its own result. A block result does not stand for its rows.

Each passage has one address in the build. The address follows [ADR-0063](0063-one-address-for-each-example.md): the module, the declaration, and the position in source order.
A check keeps its existing anchor. An arrow takes the scope of its checks, which tells apart overloads and repeated routes.
The new addresses exist only in the HTML page. The Markdown pages and all existing links stay the same.

This rests on one assumption: the page discloses only what the build may disclose ([ADR-0068](0068-one-guide.md)).

## Alternatives

- **An index that the emitter writes from the doc model.** A second copy of the text must repeat each disclosure rule of the page. A field that the page withholds could still reach the index.
- **A search index in `docs.json`.** It adds a public schema field for text that the model already holds.

## Consequences

A redacted value or a withheld listing cannot match, because the page does not show it.
A change to the page text changes what the search finds. A title edit changes the words that find a block, not its address or its result.
A reorder can change the passage at an address, as for an example.
The search needs the script. The passages stay readable when scripts are off.
