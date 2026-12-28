---
name: reader-trial
description: Compare how AI personas interpret two versions of a guide, diagnostic, onboarding step or website. Use for simulated comprehension trials. Use review-with-personas for expert design feedback.
---

# Simulate a reader trial

## Prepare the comparison

Choose a task that calls for a decision. Give both versions the same facts, values and task. Preserve the wording under study. If one version reveals the answer, compare the same stage in both. Record the exact excerpts and their revisions.

Write the answer key first. Derive it from the policy and evidence independently of either explanation. Include what remains unknown, who decides it and what action the reader can take. Keep the key outside the reader sessions.

## Run one fresh session per role and version

Use all six roles for a full trial. Keep each role's goal and model fixed across versions.

| Role | Goal |
|---|---|
| Business analyst | Check requirements |
| Product owner | Decide what to approve |
| Domain expert | Check the policy |
| Compliance officer | Identify the evidence for a claim |
| Operations manager | Explain an exception |
| Executive sponsor | Assess risk |

In T3 Code, use the models from `orchestrator_capabilities` and start a new `delegate_task` for each response. Distribute roles across providers when available. Elsewhere use fresh agents without inherited conversation. Give each reader only the role, goal, one excerpt and task. Exclude repository files, tools, prior answers, the alternative, preferred wording and extra definitions. Record any limits on isolation or model diversity.

Ask for the decision, reason and next action in the reader's own words. Permit “I don't know” and requests for help. Collect these answers before any feedback on the wording. A question about the text must not hint at the missing case.

## Compare answers

Label the record **AI simulation**. Preserve prompts, material, model and replies by role and version. Check each answer against the key. Track correct conclusions, confident unsupported claims, unclear terms and requests for help separately. Distinguish an incorrect answer from an omission. Cite the phrase behind each proposed edit when the reply supports that link.

Repeat unclear passages in fresh sessions after revision. Report unchanged results and disagreements too. Do not pool responses with human observations or infer a population success rate. Name the questions real readers still need to answer. Keep this trial outside CI.
