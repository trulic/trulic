---
status: accepted
date: 2026-12-20
---

# ADR-0078: List lookups return an Option

## Context

An order can have fewer items than a rule expects. The read `order.Items[i]` then throws a [defect](../../CONTEXT.md#validity-and-rejection) before the rule can decide what the absence means (#1873). A proof with a bound on `i` covers the inputs of that claim. Other callers can still supply an index outside the list.

## Decision

Use `items.get(i)` for a lookup by position. The result is `Some(item)` at a valid position and `None` otherwise. A rule can pass that choice to its caller by returning the option.

Retire direct reads until the compiler can establish the bounds at each use for every caller. This amends [ADR-0009](0009-defects-throw-verified-means-defect-free.md) for reads. A list update still requires an existing position. If the position is absent, the update cannot fulfil its contract and throws a defect.

## Consequences

The compiler points to the bracket and suggests `.get(i)`. A mechanical edit would change the type of the expression. An automatic unwrap would keep the defect. A default or a rejection would add a business rule. The author must decide.

The brackets in a list literal, a pattern and an update path retain their meanings. The .NET list API keeps its indexer.
