---
status: accepted
date: 2026-12-25
---

# ADR-0106. Refuse characters that change the direction of text

A reviewer trusts a rule because of what the page or the editor shows.
Unicode has nine characters that embed, override or isolate a text direction.
After one of them, an editor can show `"user" // admin` where the file holds a longer string, so the reviewer approves another rule than Trulic runs.
This attack has the name Trojan Source (CVE-2021-42574).

Refuse each of the nine characters with an [error](../language-reference.md#311-literals), also in a comment and a string.
A string can hold the same character as an escape, which each reader sees.

We considered a warning. A warning leaves the wrong code in the file, and the reviewer of a change does not see the build output.
We considered a refusal of each character that has no shape, such as a zero-width space.
Those hide a difference but do not reorder the code, and some scripts and emoji need them.
A failed row shows such a character as an escape instead.
Text in Arabic or Hebrew needs none of the nine, because an editor finds the direction of a word itself.
