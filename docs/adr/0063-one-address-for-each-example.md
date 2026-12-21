---
status: accepted
date: 2026-12-17
---

# ADR-0063. Give each example one address within a build

A link to a failed example must identify the same row whether a reader starts from the rule or the evidence.
Two modules can declare the same name and use the same label.

Use the module, declaration kind and name, block position and row position.
A link then works offline without a server or a saved view ([ADR-0068](0068-one-guide.md)).
A change to the label alone cannot break it.

A reorder can place another example at the same address.
Use the revision and the row's own result to establish what ran ([ADR-0061](0061-evidence-for-documented-examples.md)).
An address alone cannot establish identity across builds.
