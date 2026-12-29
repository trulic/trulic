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
A digest lets the comparison detect a difference without copying the rule or the answer into a second file.
Use version control to read an old rule.

A person who accepts an example accepts a case, and that case must survive an edit to it.
When a rule and its example change together, the build passes and the current source no longer holds the agreed result (#1756, #2135).
A digest alone can only say that something changed. A source archive without Git history cannot supply the rest.
Keep the text of a public example beside its digest. A protected example keeps only the digest.
Protection can arrive after the approval. An old value has no place in the current source, so nothing can tell whether a new tag covers it.
Names in the text are not enough: an input can move to a protected parameter without a name.
The review file therefore records which places the tags protected. After a change to them, Trulic withholds the text of a lost approval. This can hide harmless text.
That text stays in the file and in Git until another review replaces it.

A review answers two questions: whether the target still fits the answer, and whether the example is still the case that the person accepted.
A new wording of the answer reopens the first question and leaves the agreed case alone.
One status for both made a lost case look like an editorial change.
Give each example an approval that depends only on the example and its result. The review still covers the whole target.
One command and one file serve both. A separate approval would ask the same person about the same case twice.
An approval needs a settled answer, because an open question gives nothing to approve against.

A lost approval has its own diagnostic, so a team can block a release on a changed case while rule reviews stay advisory.
A failed or absent result cannot receive approval at any severity.

An equivalent rewrite of a rule still asks for a review. A search that finds no difference cannot establish equivalence.
Reconsider this when Trulic can prove it across the approved inputs (#78).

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
An example with the same inputs in the same block is the same case, even when an edit expects another result. That match can only report a lost approval.
Two functions can have an equal example. A new name alone therefore cannot carry an approval: the rest of the function must be the same.
This asks for another review after a rename together with an edit of the rule.
The review file also records where an equal example already stood, with a marker or not. That place is not a new name for the approved one.
An existing function can lose its last review, or get the rule of a function that goes.
Keep a digest of each declaration name in the module so that a later comparison cannot mistake it for a renamed function and transfer approval.
A function that someone adds after the review with the rule of a removed one still looks like a rename.
An input without a label takes its meaning from its parameter. One new name is a rename.
When two parameters change, nothing tells a rename from an exchange of places, so the approval ends.

The editor and CLI use the same preview. A reviewer can spend time on a decision while the source changes.
Confirmation must still describe the reviewed target and evidence. A yes or no prompt alone cannot establish that.
A missing target needs a separate acknowledgement because its disappearance can remove a safeguard.
Keep the previous review until that action. Use an opaque selector because the old source may have been protected.
When both files disappear, only the repository can show that deletion.
