---
status: accepted
date: 2027-01-01
---

# ADR-0137. Check a change against an independent condition

A reviewer can ask for a discount of 15% and get 10% in both revisions ([#2125](https://github.com/trulic/trulic/issues/2125)).
An edit can also raise a fee above a limit that nobody required ([#1824](https://github.com/trulic/trulic/issues/1824)).
[Revision replay](0131-replay-across-revisions.md) can show the difference. It cannot say which result the reviewer asked for.

Keep the condition independent of the candidate. Give [policy and limits](../language-reference.md#6109-check-a-change) separate verdicts.
A requested change can break a [discovered limit](0133-discovered-limits.md) on purpose.
A single verdict would turn the observation into a requirement.

Let a reviewer supply the policy in a separate Trulic project.
A reviewer can express a calculated expectation with the same types and rules as the application.
We assume that the reviewer controls the project and checks that the inputs keep their meaning.
Separate files prevent a direct dependency on the edited rule. They cannot detect a copy of the same mistake.
An approval or an example alone cannot say what must happen for other inputs.

For a discovered limit, keep the original number even if its name now means something else.
A fresh search of the candidate alone could miss the old question after a refactor.
The guide can omit a proven bound that the result type implies. A comparison must keep it because the type can change too.
A rule that refuses more calls can also keep a ceiling on fewer results.
Require evidence for the scope as well as the bound.

One replay on a common input can establish a violation.
Agreement on samples cannot exclude an untested change. A policy therefore needs exhaustive coverage for success.
This leaves large domains unresolved until Trulic can prove the conditions across revisions.
Neither comparison can grant approval or replace a build.
