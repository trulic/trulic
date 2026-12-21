---
status: accepted
date: 2026-12-18
---

# ADR-0075. Search the text that the guide shows

Two modules can declare the same allocation rule by name and give the spare cent to different recipients.
A reader may remember the phrase that explains the difference.

Build search from the passages on the page.
A second copy of the text would have to reproduce all disclosure decisions and could expose a value the page hides.
This relies on the page itself observing the disclosure policy ([ADR-0068](0068-one-guide.md)).

Give each passage its own address and associate a result only with the statement it judges ([ADR-0063](0063-one-address-for-each-example.md)).
A change to the title changes the words that find it.
The title alone cannot identify the passage or its verdict.

Search requires the script. The page and its links remain useful offline even when the script cannot run.
