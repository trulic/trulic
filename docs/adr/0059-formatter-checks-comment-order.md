---
status: accepted
date: 2026-12-16
---

# ADR-0059. Check comment order across the whole formatted module

An explanation of one limit can appear to justify another if two comments trade places.
Local decisions about where to print each comment cannot establish their order across a whole module.

Parse the output again and compare the comments with the source in order.
A comment follows its clause when the formatter deliberately reorders clauses.
Ignore spaces removed at line ends. Require a second format to leave the output unchanged.
Otherwise a later run could move the explanation again.

These extra passes cost time but let the formatter refuse an unsafe edit before it replaces the source.
Use the same diagnostic for a lost or displaced comment because both require the author to adjust its placement.
The check depends on the complete syntax tree ([ADR-0051](0051-lossless-concrete-syntax-tree.md)).
