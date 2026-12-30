---
status: accepted
date: 2026-12-29
---

# ADR-0125. Repeat a failure from the CLI report

Two rules can give their examples the same name. A tool that copies a label from a build log can run the wrong example or disclose a protected value (#2114).

Offer [compact text and versioned JSON](../guide/getting-started/README.md#repeat-a-failure) for the same run.
Keep the [focused check](0118-focused-cli-checks.md), full build and [replay](0099-replay-original-input.md) distinct.
A successful replay confirms a failure. A tool that treats every zero exit as a passing rule would miss it.
The report of editor fixes has a different purpose. A tool needs the verdict even when the compiler offers no edit.

Assume that the caller uses the same source and directory.
Give the executable and its arguments separately so a tool needs no shell.
Select a rule and line, and state the scope because several rows can share a line.
Reuse the saved case for exploration. Never reconstruct its input from a message.
Omit a command when disclosure rules or a missing case prevent a safe repeat.

A selected branch explains what the rule did. A public [decision](0117-business-decisions.md) identifies the policy a reviewer can check.
Report both when available. Neither establishes that the author intended the result.
