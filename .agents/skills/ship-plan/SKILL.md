---
name: ship-plan
description: Deliver an issue, umbrella, or milestone end to end — analyze the work and related open issues, check that each issue still holds, settle open decisions with the user up front, then build it in as few well-scoped PRs as possible, review, and merge on green CI.
---

# Ship a plan

Take the requested work from issue to merged code. Analyze it first, gather everything related, check that each issue still holds, settle the open decisions with the user in one up-front conversation, then work independently: build, measure, review, and merge each PR when it is reviewed and CI is green.

A request to ship authorizes updating issue status, pushing branches, opening and publishing PRs, adding the `Reviewed locally:` line to the PR body, and merging reviewed PRs with green CI. User instructions in the request (reviewer model and effort, merge mode, PR count, scope) take precedence over the defaults below.

## 1. Analyze

Build a complete picture before planning.

- Read the target issue, its children, and all comments. Read the code that owns the behavior.
- Look through the other open issues in the same milestone, and issues that touch the same code. Bring related ones into the plan: work that shares code or a root cause is cheaper to do together.
- Check what is already underway (see [Check for work in progress](#check-for-work-in-progress)).
- List each capability the plan adds, changes or removes. Include the language, CLI, editor and host APIs. For each, identify who needs to act and what they need to know.
- Note where the work touches hot paths, so you know which benchmarks to watch.
- [Check that each issue still holds](#check-that-each-issue-still-holds) in today's Trulic, including the related ones.

### Check that each issue still holds

An issue describes Trulic as it was when its body was last written. Compare each one with `main` before the grilling: a dismissed issue takes its design questions with it.

1. Find [the date of the body](../../../docs/agents/issue-tracker.md#age-of-an-issue). It says where to start in the history. An edit can leave an old premise in place, so test the statements as well.
2. Run the reproduction, or try to reach the outcome with what `main` ships. Check that the syntax, diagnostics and terms still exist. `CONTEXT.md` lists retired names under _Avoid_.
3. Find what landed since that date: records on the same subject in the [decision index](../../../docs/adr/README.md), closed issues and merged PRs that reference the issue, and `git log --since` narrowed to its terms and the code that owns the behavior.
4. Ask whether a Trulic author still needs it. Compare it with what now ships and with the other open issues. If it contradicts a later ADR, recommend which of the two gives way.

Give each issue a verdict, with the evidence for it:

- **Build**: the need and the proposal both hold.
- **Amend**: the need holds, but the premise, terms, design or scope moved, or part of it already ships.
- **Dismiss**: it is solved, superseded, a duplicate, or no longer worth its cost.

Match the effort to the age. For an issue written in the last few days, the reproduction is usually enough.

## 2. Settle decisions with the user

Before writing the plan, use the [grilling](../grilling/SKILL.md) skill to walk the user through every direction or decision that the issues and code leave open: design choices, public-contract or soundness changes, scope boundaries, which related issues to include, merge mode, and the reviewer, plus personas or council where the work calls for them (see [Choose the reviewer](#choose-the-reviewer) and [Personas and council](#personas-and-council)). Give a recommendation with each question.

Start with the [verdicts](#check-that-each-issue-still-holds). Show them together, then ask about each issue to amend or dismiss before any question about its design. If every issue holds, say so in one line.

Settle everything in this phase, one question at a time, so the build can run without interruptions. If nothing is open, say so and move on.

Bring the tracker up to date with the answers before the build. Edit the body of an amended issue so that it states what will be built, and correct an umbrella that restates it. Close a dismissed issue with the reason and a link to what replaced it. If nothing is left to build, report that and finish.

Keep each answer after the conversation ends. Follow [Decision records](../../../AGENTS.md#decision-records) for when to add an ADR. Include the options and the user's reason. Put smaller decisions in the PR body.

For a business rule change, read the [agreed cases and reader question](../grilling/SKILL.md#before-a-business-rule-changes) before the edit. Fill gaps with the owner. Leave unresolved cases open and continue independent work. Other changes go straight to the usual plan and checks.

## 3. Plan few, large PRs

Bigger PRs carry more context — for the builder, the reviewer, and the reader. Aim for as few PRs as the work allows.

- Group by phase or subsystem, not by issue. One PR can close several issues.
- Split only when a lower layer must merge first, or when a PR would be too large to review well.
- When later work turns out to belong with a running PR, widen that branch instead of opening a new one.
- Present the PRs, which issues each closes, the build order, and the merge mode once. Start when the user agrees.
- For a multi-PR plan, keep a short `artifacts/ship-plan-<id>/state.md` with the PRs and their issues, PR URLs and SHAs, performance numbers, and leftovers for handoff.

A single clear issue is a one-PR plan: state the plan in a few lines and start building.

## Check for work in progress

Before starting an item, check native issue status and open PRs using [Work already underway](../../../docs/agents/issue-tracker.md#work-already-underway).

- If a named target is already underway elsewhere (and is not a PR you are adopting), raise it during the up-front decisions: adopt, wait, or skip. Give the issue link and the existing PR link.
- For an umbrella, plan around descendants already underway elsewhere and note them. Close the umbrella when its "Done means" checks hold.
- When work on an issue starts, set its native status to **In progress** per [Issue status](../../../docs/agents/issue-tracker.md#issue-status).

## 4. Build

- Before each later PR in a plan, check its issues against what merged since the analysis. Bring a changed verdict to the user.
- Change the code that owns the behavior. Reuse existing functions, types, and conventions.
- Follow `AGENTS.md`.
- Update the relevant documentation with each change. After the last implementation step, complete the [plan-wide review](#review-the-documentation-and-website) before PR review.
- When the code forces a design choice that the up-front decisions did not cover, bring a genuine design choice to the user as [Review](#5-review) says. Record each such decision as [step 2](#2-settle-decisions-with-the-user) says.
- Run focused checks while iterating. Check each process exit code and confirm that the expected tests ran.
- Bugs you find in code the PR already touches, or that share a root cause with the plan: fix them in the PR and list them in its body, even when `main` already has them. A ship request brings these into scope, so this overrides the "file what `main` already has" rule in `AGENTS.md`. Bugs elsewhere: collect them for [handoff](#file-what-does-not-ship).

### Check a changed business rule

Exercise the public entry point with each saved input. Compare the observed result or rejection with the original agreement, even if the edit changes or removes a local example. A mismatch blocks the change. Never rewrite the agreement to fit the result.

Use the [page checks](../adoption-wave/SKILL.md#check-the-generated-page) to answer the reader's question in the PR. Cite the exact example and report any gap. Keep protected details in the private record.

Reuse an existing run for each check it covers if the source, toolchain, settings and scope match. Repeat only missing or stale checks. A focused check cannot supply a generated page.

### Track performance

Keep an eye on performance throughout the plan.

- Before changing a hot path, record a baseline with the relevant benchmarks ([Running tests and benchmarks](../../../docs/agents/testing.md#running-tests-and-benchmarks)). Re-run them on the final head.
- Put before/after numbers in the PR body when they moved, and in `state.md` for multi-PR plans.
- Take improvements where they make sense: a clear win in code you are already changing belongs in the PR. Larger optimization ideas go in the handoff list.
- Treat a measurable slowdown as a regression to fix before merge, unless the user agreed to the trade-off.

### Review the documentation and website

Review the whole plan from a Trulic author's perspective, even when each PR has its own documentation.

- Check the README, setup and usage guides, language reference, examples, and relevant decision records against the final behavior.
- Compare the list of capabilities with the final behavior. Include questions left open [while you wrote Trulic](../../../docs/agents/compiler.md#dogfooding).
- For each question, find the answer where that reader would look. Use the [guide index](../../../docs/guide/README.md) and the table below. Extend an existing answer first. Remove obsolete instructions and link to details that belong elsewhere.
- Run `trulic guide <topic>` for each affected [language topic](../../../docs/guide/language/README.md) with the final build. Check the [topic budget](../../../docs/adr/0115-the-language-guide-ships-in-the-cli.md). Add a topic only for a distinct question an author needs offline.
- Try each changed workflow and check its result. Check the language statements and forms, including partial examples in a suitable module. Update the indexes, executable examples and tests.
- Check the homepage, installation steps and examples. Does the combined change deserve a new explanation or a better example? Follow the [website release rules](../../../CONTRIBUTING.md#website).
- Fix gaps in the final PR before review. If the code has already merged, use a documentation PR within the agreed scope. Leave accurate material alone outside the highlights below.
- Verify affected examples and both website builds for site changes. Repeat the affected checks if review changes the behavior.

| Reader’s question | Where to answer it |
|---|---|
| How do I write a rule or interpret a result? | Give a short answer and a runnable example in `trulic guide`. For example, show how full coverage can miss a boundary. |
| How do I set up a project, repeat a check, review a change or consume a report? | Put the workflow in a usage guide. Link to it from the relevant topic. Keep CI settings, editor steps and report formats out of the short answer. |
| Which exact forms, limits or fields apply? | Use the language reference, diagnostic catalog or artifact schema. Link from the workflow. |
| Why does the tool work this way, or how do I maintain it? | Use the relevant decision record or contributor documentation. Internal work alone needs no author guide. |

Check that the website leads readers to the right section under Learn Trulic, Verify Trulic, Integrate Trulic or Reference. Keep the stable site usable with the guides and CLI from its release.

For the [What’s next](../../../website/next.template.html) section, ask what would persuade a Trulic author to try the next release.

- Select only the most valuable new capabilities available in a preview or nightly. Skip bug fixes, internal changes and PR lists. Leave the section unchanged if nothing qualifies.
- Lead with what the reader can now do. Show why it matters with a concrete outcome and link to an example or guide.
- Keep each existing highlight for that release. If related work extends one, reword it to explain the combined benefit and preserve the original point.

## 5. Review

Every substantive PR gets an independent review, following [references/review.md](references/review.md) and [docs/agents/review.md](../../../docs/agents/review.md). Trivial changes (typos, formatting, doc-only edits) can go straight to the local CI gate.

### Choose the reviewer

This skill runs on many models, so ask the user which reviewer to use during the up-front decisions, unless the request already names one. Recommend a strong model from a different provider than the session's.

- **Local** — a delegate on a named model and reasoning effort, such as `sol` at `high`: any model that `orchestrator_capabilities` lists, at an effort that model offers. The user may also name the provider, as in "codex (sol high)". In T3 Code, call `orchestrator_capabilities` to resolve the name to a provider and model, then run it with `delegate_task`, passing the effort in `target.options`. If the model or effort is not available, say so and ask again. Use the same model and effort for every round. The review runs on the local branch before the PR is published.
- **Cloud** — a review on the GitHub PR: **Copilot** (request it as a PR reviewer) or **Codex** (post a PR comment `@codex review`). The review runs on the pushed draft PR.

### Review loop

- **Review in up to three rounds.** Triage each finding against the code yourself, batch the in-scope fixes into one commit, run the affected checks, and ask the reviewer again: send a local reviewer the delta, or re-request the cloud review on the new head. A round approves when it reports no blocker that the change introduces; file pre-existing or adjacent defects as issues and list minor findings in the PR. After round 3, merge on green CI. If round 3 still finds a blocker, check the approach and bring it to the user with a recommendation.
- Bring a finding to the user only when it is a genuine design choice that the up-front decisions did not cover.

### Personas and council

Two heavier reviews fit specific kinds of work. When the analysis shows one of these, recommend it with the reviewer question in the up-front decisions; run it when the user agrees or asks. [Extra review sources](references/review.md#extra-review-sources) says how each runs inside this skill.

**`/review-with-personas`: design feedback, once.** Use it when the shape of the change is the open question, not its correctness:

- a new or changed language construct, syntax, or meaning of existing source
- a public contract: CLI flags and output, diagnostic codes and messages, the `docs.json` schema, generated-doc layout
- a new ADR, or a change that supersedes one, or new `CONTEXT.md` terms
- a choice between designs that the grilling left open: run it on the plan, before the build

**`/council`: three reviewers in up to three rounds.** It replaces the single reviewer. Use it when a missed defect is expensive:

- a change to what the toolchain proves: verification, SMT encoding, VC generation, exhaustiveness, outcome analysis (the risk of a false clean result)
- a change where emitted C# or generated docs could disagree with the source: lowering, codegen, `DocSystem`
- a large cross-cutting refactor that many consumers depend on
- a finding that the single reviewer and the builder still disagree on after one reply: send it to the council rather than to the user

Everything else gets the single reviewer.

After a local review, add one line to the PR body above the closing references (a cloud review is already visible on the PR):

`Reviewed locally: <N> round(s) with <model> (<effort>). Verdict: <approved | stopped: reason>.`

## 6. Publish and merge

GitHub Actions runs full CI on every push to a published PR, so get the head right locally first and aim for one CI run per PR.

1. **Rebase** onto `origin/main` if needed.
2. **Run the local CI gate** on the final head in Release (`-c Release`). Check `.github/workflows/` (`dotnet-tests.yml`, `extension.yml`) and run the `pull_request` jobs that apply to this OS and the touched surfaces (`unit-tests`, `e2e-tests`, `lsp-tests`, `cli-tests`, `verification-tests`, plus `dogfood`, `benchmark-smoke`, `extension`, and docs/baseline checks when their inputs changed). For `dogfood`, run [workspace exploration and the control project](../../../docs/testing/verification-work.md#workspace-exploration) as well as the ordinary workspace build. CI covers the other operating systems.
3. **Open the PR.** With a local reviewer, open it ready for review. With a cloud reviewer, open it as a draft (CI skips most jobs on drafts), run the [review loop](#review-loop) there, and mark it ready once the reviewer approves.
4. **Wait for CI with `watch_pull_request`** in T3 Code. Unwatch before handing off or asking the user something.
5. **Fix CI failures** by reproducing locally and pushing one batched fix. Retry a confirmed infrastructure failure once. Rebase only for conflicts or overlapping changes.
6. **Merge** when the review is approved and required checks are green, through normal branch rules. Then start the next PR in the plan. Stop at ready-to-merge only when the user asked for that.

If GitHub Actions minutes run out (jobs fail with no steps), ask the user once whether to merge on the full local Release gate while CI cannot run, and note any unrun OS-only jobs on the PR.

## File what does not ship

At handoff, summarize what merged — PRs, issues closed, and performance changes — and collect what is left: bugs found outside the plan, deferred work, optimization ideas, and open owner decisions.

Report the documentation and website review. Link each capability to the answer for its reader. Group related capabilities. Explain any omission, identify new CLI topics and say what awaits a release.

- Re-check each leftover on `main`, and search existing issues first; comment on a match instead of duplicating it.
- Group by root cause or subsystem. Aim for a few issues, plus at most one `Decision` issue with one section per open owner question (evidence, options, recommendation, source SHA).
- Give each bug group a minimal reproduction, observed vs. expected output, and a "Done means" line, and set the issue type per [Issue types](../../../docs/agents/issue-tracker.md#issue-types).
- Show the proposed titles, types, and existing-issue links to the user, and file them once they agree.
