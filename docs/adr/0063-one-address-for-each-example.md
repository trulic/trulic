---
status: accepted
date: 2026-12-17
---

# ADR-0063. Give each example one address in the build

## Context

A reader who finds a failed example must be able to inspect the contract and evidence for that same example.
Two modules can use the same declaration name and the same verification label.
The reader can open the page from disk, with no server or shared storage.

## Decision

Give the declaration and each concrete example one destination within the build.
Use the module, declaration kind and name, block position and row position for the example.
Use the author's label only for display.
[ADR-0068](0068-one-guide.md) supersedes the choice to keep the reader’s view in browser history.

The page takes each example's verdict from its own evidence ([ADR-0061](0061-evidence-for-documented-examples.md)).
An allowed arrow without a verified example from that source state stays visible as such.

## Consequences

One page avoids three copies of each example and a separate map to reconcile them.
Each link works within the build that produced it.
A reorder can change the example at that position, so a link alone cannot establish identity across revisions.
The page can show the rule and its evidence when scripts are off. Search needs the script.
