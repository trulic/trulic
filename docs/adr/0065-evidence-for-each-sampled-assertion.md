---
status: accepted
date: 2026-12-18
---

# ADR-0065. Require evidence for each sampled assertion

One assertion can pass hundreds of cases while a second admits none of those inputs.
A total sample count would conceal that gap.
Requiring one input to reach every assertion would instead exclude claims about disjoint domains.

Require each assertion to pass at least one admitted case.
Report the lowest count as the guarantee common to all assertions.
A completed sample that misses an assertion leaves the claim unverified unless another case fails.
A finite search cannot establish an empty domain.

Refuse a binding if the sampler cannot draw the payload of every case.
For example, a sampler that can draw only `None` could report a successful sample for a rule that fails for every `Some`.
Even an example of that case cannot supply the missing generator. A supported generator still gives no guarantee that a finite sample reaches every case.

Try relevant example inputs and comparison boundaries within the [sample budget](../language-reference.md#610-sampling-when-z3-refuses).
A transition claim can reuse inputs from its own command's rows.
It keeps its own state, guards and filter. The example supplies no verdict.

Include those dependencies in the cache key and keep the random seed independent of example edits.
Targeted inputs leave fewer random draws. Even a successful sample can miss a defect ([ADR-0009](0009-defects-throw-verified-means-defect-free.md)).
