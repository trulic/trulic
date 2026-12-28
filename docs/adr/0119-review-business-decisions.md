---
status: accepted
date: 2026-12-28
---

# ADR-0119. Review each target of a business decision

A refund rule and its examples can change together and still pass verification (#1840).
[Settlement](0117-business-decisions.md) records the intended behavior. Review records that a person checked one implementation or example against that answer.

Keep the latest explicit review of each target beside the module that defines the decision.
The team can compare a checkout offline, including a source archive without Git history.
Ordinary builds must leave that evidence intact. The repository controls write access and retains earlier reviews.
A digest lets the comparison detect a difference without copying the rule, the answer or customer values into a second file.
It cannot explain the old behavior. Use version control for that comparison.

A whole function hash would force review after an edit to an unrelated branch.
The review of a rule covers the construct, what controls its execution and its executable dependencies.
The review of an example covers what it asks and what the run observes.
A different implementation can give the same evidence. A successful verdict alone can hide a change to an output field.
The verifier draws samples from a seed that depends on the implementation.
An equivalent rewrite can change the cases it draws. A separate sample with a seed from the claim keeps the comparison repeatable.
This costs another sample for a marked claim when the cache lacks the evidence. It leaves the verifier’s verdict and coverage intact.
For a shared decision the guide shows the most urgent status and keeps each reason.
See [Review a settled decision](../language-reference.md#review-a-settled-decision).

A location alone cannot identify a target after a move. Match unchanged content within a module only when the pairing is unambiguous.
A false match can hide the need for review. A missed match costs another review.
A function can lose its last review while it remains in the project.
Keep its identity as a digest so that a later comparison cannot mistake it for a renamed function and transfer approval.

The editor and CLI use the same preview. A reviewer can spend time on a decision while the source changes.
Confirmation must still describe the reviewed target and evidence. A yes or no prompt alone cannot establish that.
A missing target needs a separate acknowledgement because its disappearance can remove a safeguard.
Keep the previous review until that action. Use an opaque selector because the old source may have been protected.
When both files disappear, only the repository can show that deletion.
