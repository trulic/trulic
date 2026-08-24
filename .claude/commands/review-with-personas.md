---
description: Review code or documentation through expert personas tuned to this repo (Language Designer, Domain Purist, Functional Modeler, Verification Semanticist, Toolchain Surface Auditor, Pragmatic Engineer) for design-level feedback.
---

Read the skill definition from `.agents/skills/review-with-personas/SKILL.md` and follow its instructions exactly.

Spawn a subagent for each selected persona to analyze the provided code or document from its specific perspective, synthesize the feedback, and provide a final recommendation that weighs these views.

The subject under review (a PR ID or URL, a diff, or the code, document, or plan itself) is: $ARGUMENTS
