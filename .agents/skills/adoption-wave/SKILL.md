---
name: adoption-wave
description: Adopt Trulic one rule at a time in a host or reference fork. Use for initial setup, the next adoption wave, a rule port, or unexpected behaviour during adoption. Verify the port and report host defects, missing business rules and toolchain limits.
---

# Adoption wave

Adoption proceeds in **waves**. One wave moves one thing into Trulic — a rule module, or a construct the port has been ignoring — and ends when the toolchain has been asked whether the move actually holds.

## What a wave is for

By default, use a private adoption branch to test Trulic against real rules, tests and build constraints. The host need not keep the port.

For a maintained sample on an existing fork, use **`reference-fork`** mode. Read [Reference forks](REFERENCE-FORK.md) before wave 0 and on each subsequent wave. Keep the application runnable at every commit. Record the mode in the findings file so the next wave resumes it.

Record what each wave teaches about Trulic. A wave can expose a missing business decision even when the toolchain works as designed.

Three consequences:

- **Fix the cause, not the port.** When Trulic cannot say something, the work is to make it able to, then show the port green without the workaround. A workaround that only gets the port green is lost progress, not saved time.
- **A blocker is a candidate wave, not a reason to skip.** A limit that gates many rules is often the most valuable wave in the queue.
- **Host progress never outranks a finding.** Do not trade a surprise for momentum on the port, and do not reshape a module to avoid a defect you have not yet shrunk.

Production adoption by the original host remains a separate decision.

Repo conventions — issue types, probe capture, "fix what the change breaks; file what `main` already has", regression-test rules — live in [`AGENTS.md`](../../../AGENTS.md) and apply unchanged. This skill covers what is specific to adopting into a host codebase.

## Trulic is early

`AGENTS.md` sets the posture — nothing is settled, breaking changes are allowed and expected, and a compatibility cost never argues for a worse design. One consequence is specific to a wave:

- **Measure, never recall.** Any claim about what the toolchain does today — what a construct supports, what a blocker gates, which tier can discharge what — is a snapshot with a short half-life. Re-measure against the toolchain in front of you before planning around it, and date every claim you write down.

So this skill records **how to run a wave**, not what Trulic can currently do. Where it has to talk about a limit, it names the *shape* of the limit and tells you to go check it — never the state of one.

## Wave 0

The **adoption root** is the host folder that holds the root `trulic.json`: everything under it is the system a wave builds. A host with no adoption root, or no findings file, has not had wave 0. Run [`BOOTSTRAP.md`](BOOTSTRAP.md) first — it chooses the root, decides where the work lands, smoke-builds under the host's rules and takes the census that seeds the queue.

## The findings file

`<adoption-root>/ADOPTION-FINDINGS.md` is the wave log. Read it before anything else: it carries the blocker table, the next-waves queue, the standing rules, and every prior wave's findings. Read it as a **dated record**, not as current fact — its blocker table ages the moment the toolchain moves.

**The adoption root must be under version control, with the host's access rules.** A wave produces a specification, a mutation baseline, a requirement register and a findings log, and every one of them is the durable artifact `AGENTS.md` requires a spike to leave behind. An adoption tree sitting in an ignored directory is one `clean` away from losing all of it, and nothing in the exercise will warn you — the first adoption lost its whole tree in this repository's ignored `artifacts/`. Keep the root in the host repository, never in this one.

Keep [host defects and rule decisions](PORTING.md#account-for-the-rule) in the host log. Record them even if the wave stops before it compiles. Fix or file Trulic defects under [Surprises](SURPRISES.md). Follow [Report each wave](REPORT.md) to refresh the host's HTML report whenever the log changes, including blocked waves.

**Host code never crosses into this repository.** A host's rules are usually proprietary, and this repository is headed for a public release. A Trulic defect goes upstream as a shrunk reproducer with the domain renamed — never a host module, a host type name, or a host figure. Shrinking first, as [`SURPRISES.md`](SURPRISES.md#shrink-first) requires, usually removes the host on its own; check what is left before you file.

## Scouts

A **scout** is a subagent sent to spend tokens elsewhere and return a paragraph. Dispatch one for work that is expensive to do and cheap to state:

- **Shrinking** a surprise to a minimal reproducer — many compile-run iterations, one file of output.
- **Measuring** scale across the codebase — how many call sites, functions, occurrences.
- **Prior art** — whether the tracker already holds this issue, whether it is open, and whether an open PR or another session is already changing the same code.
- **Outside prior art** — how other languages and verifiers treat a design question, researched from primary sources.

Keep in the main session the work that needs the domain in view: reading the rule, choosing what it means, writing verify rows, triaging mutation output.

## Steps

### 1. Pick the wave

Read the next-waves queue, then **re-establish its blockers against the toolchain in front of you**. Two failure modes, both seen:

- **A blocker closes and the queue does not notice.** Check the capability, not the ticket — a blocker is often lifted by work filed under a different heading, so an open ticket is not evidence the limit still bites. Write the smallest module that needs the thing and run it.
- **A blocker is recorded under the wrong cause.** A queue entry names the reason someone guessed at the time. Re-derive it: what looked like a missing type has turned out to be a missing capability on a neighbouring construct, which gates a different and larger set of rules.

Re-measure reachability rather than trusting the queue's note. A coarse grep for a *type* does not predict portability, because collection manipulation blocks more rules than any type does.

Then send a scout through the tracker for the constructs the candidate wave will use: open issues, open PRs and recent merges that touch them. An open issue may name the limit before you meet it. An open PR may change the ground under the wave — wait for it, build on it, or pick another wave, and write down which.

Rank the queue by what a wave would teach about Trulic, not by what it would move in the host. A blocker shared by many rules ranks high: lift it in the toolchain, then port the first rule it gated, to prove the fix.

When every queued port is blocked, audit which language constructs the port has never used and take the most-used-elsewhere one as the wave. Constructs skipped for many waves have produced the sharpest findings.

**A port wave is one rule class and the scenarios that cover it; a construct wave adopts one construct.** A larger area is a sequence of waves: split it before you start, along its dependencies, leaves first. A wave that moves several rules at once cannot say which rule a surprise belongs to, and its mutation output is too long to triage with the domain in view.

### 2. Port

Reference: [`PORTING.md`](PORTING.md) — the host seam, absence, sentinels, tri-state, and the modelling moves that survive contact.

Start with [the original rule and its evidence](PORTING.md#account-for-the-rule). The host keeps its public signatures. The adapter translates representations and nothing else. The rule lives in the `.trulic` module.

Take the syntax of the module and its adapter from `trulic guide`, printed by the toolchain that the wave uses. The rule and its expected results still come from the host's evidence. An adopter starts with the guide, so a wave is the best test of it. Go to the language reference when the guide does not answer, and note the question: it is a [surprise](#surprises) even when the reference answers it.

### 3. Prove it

```
trulic compile fix
trulic compile
```

The editor compiles and runs the rows you touch as you type. Only `trulic compile` runs every claim, runs the mutation step and renders the docs, so a wave's claim rests on it and never on the editor alone.

Every side of a `check` and every outcome a function can return needs a row that reaches it (`TRULIC3005`). `trulic compile fix` adds each missing row with `___` as its expected side. Fill each `___` from the rule, never by running the code: a row fitted to the implementation is the tautology that step 4 exists to catch.

Then build the host and run its suite. Record both counts — verifications and tests — in the findings file, with the date and the toolchain revision they were measured at. A retired `.feature` file's scenarios passing unchanged is the strongest evidence a port is faithful; keep them and say what they now cover.

Build the host with the configuration its CI uses. Its warnings-as-errors setting, analyzers and formatters run over the generated code, and they are part of what the wave tests. A host rule that rejects generated code is a Trulic surprise: chase it, and do not switch the rule off in the host.

### 4. Mutate

```
trulic compile
```

The build's mutation step measures every declaration whose own rows pass and that has no current evidence in the project's `mutation-baseline.json`: a declaration the file does not name, one whose logic or judging rows changed, and every declaration after the mutation catalog or the toolchain changes. A wave's new and edited declarations are therefore always measured once their rows pass. With no baseline file, the build measures every such declaration; `trulic compile --update-baseline` records the evidence so later builds reuse it. [Language reference §6.12](../../../docs/language-reference.md#612-mutation-analysis) owns the catalog, the outcomes and the baseline schema.

Standing rule: no wave is complete until this has run and every surviving variant carries a pinning row. A green suite hides gaps — eight waves of green tests once hid 28 of 72 indistinguishable variants, including a `/` → `*` edit that survived because a money rule's entire capped branch had no row at all. A survivor fails the build (`TRULIC3017`).

Triage every survivor and equivalence verdict:

| Verdict | Action |
| --- | --- |
| **Survivor with a row offered** — the comparison found an input that tells the variant apart | The diagnostic and the editor's **Add verify row** quick fix offer a draft with `___`. Supply the answer from the host's rule record. Ask the owner if the record leaves it open. |
| **Survivor with no row offered** — the samples agree, the comparison cannot decide, or it cannot express the input as a row | Check the boundaries of the rule. Write the row by hand when you can. If no row can reach the edit, reduce the example and fix or file the Trulic defect per [`SURPRISES.md`](SURPRISES.md). A project cannot lower `TRULIC3017` or accept a survivor in the baseline ([ADR-0067](../../../docs/adr/0067-one-verification-standard.md)). |
| **Equivalent (Z3)** — Z3 proves the edit does not change behaviour, and a run cross-checks the proof | Nothing to do: the build leaves it out of the count. |
| **Equivalent (exhaustive)** — both versions agree on every combination of literal names, fresh names and union cases | No action is necessary. The build excludes the variant from the count. |

Compute a pinning row's expected value **from the rule**, never by running the code and copying the output — a row fitted to the implementation is the tautology mutation analysis exists to catch. Two shapes recur: a rounding tie, where two rounding modes differ only at an exact `.5`; and a boundary, where a strict and a non-strict comparison differ only at equality.

Finish by writing the baseline, and commit it with the wave:

```
trulic compile --update-baseline
trulic compile
```

**A re-baseline does not turn a survivor green.** `--update-baseline` records the evidence, survivors included, and a recorded survivor still fails every later build. The only way to clear a survivor is a row, a proof of equivalence, or a Trulic fix. After a toolchain upgrade, the build measures the declarations again by itself. New survivors then usually come from new catalog edits that find real gaps, so triage them as in the table above.

### 5. Document

Check the output of the wave's final `trulic compile` before you commit or publish it. Compare the page with the rule and the [host's evidence](PORTING.md#account-for-the-rule). Report any difference.

#### Check the generated page

1. **Check the build.** Require exit code 0. A failed build can write a current page with verified examples. Use it only for diagnosis.
2. **Check the revision.** Open the output folder the run reports. Record the source revision from the index with the command and exit code. For reuse, match that revision and the page to the saved output. The [Logic Hash](../../../CONTEXT.md#verification) alone can miss an example edit. Never substitute an older page after a parse error. Withhold publication if the write failed, the evidence is stale or the page's origin is uncertain.
3. **Check each claim separately.** Cite the revision and link to the exact declaration and example on the module page. Match the input, expected result and observed outcome to the public call. A block verdict cannot establish a row result. Report missing or unknown results as such. For a claim about all inputs, give the proof scope and assumptions or the sample size. See [verification results](../../../docs/agents/reader-language.md).

#### Review the port

Read the page as the domain reader who inherited the retired scenarios.

- **Everything the wave added renders.** A declaration that renders empty, or does not render at all, is a Trulic defect — `AGENTS.md` names the doc emitters and the artifact schema every user-visible construct must reach. Report it; do not reshape the module to please the renderer.
- **The prose survived the port.** `rationale` carries why the rule is what it is; the `///` doc comment carries what a thing is. Both reach the page, and so do `verify` block titles. A page of bare signatures means the port left the domain knowledge behind in the host. A sentence that does not reach the page is a Trulic defect: report it, and do not move the sentence to work around it.
- **Each claim has support.** Report any claim the wave calls verified without the corresponding evidence.
- **Requirement links resolve** against the tracker template in `trulic.json` — an unconfigured prefix warns — and the wave's ids reach the generated requirements page. Traceability is what retiring a BDD suite gives up, and that register is what returns it.

### 6. Close the wave

Write the wave's section in the findings file: scope, counts, what the toolchain found that review would not have, every defect with its destination, and what the wave changed in Trulic — or why it changed nothing. Then update the blocker table and the next-waves queue.

Generate and inspect the [HTML report](REPORT.md) with the latest unfiltered `trulic decisions list --json` output. Check each marked rule and example against the decision log. Report any difference. Leave review and acknowledgement to the reviewer. Apply the [disclosure rules](REPORT.md#protect-sensitive-decisions) to the handoff and any host PR. Link the wave and list each public host finding and each check or code addition required by the port. State the observable effect, decision status and finding ID. Link the evidence. Report blocked work the same way, even if the rest of the suite passes.

**Send each generalizable lesson to its home.** A finding that would change how the *next* wave is run belongs in [`PORTING.md`](PORTING.md), [`SURPRISES.md`](SURPRISES.md) or, for setup, [`BOOTSTRAP.md`](BOOTSTRAP.md), not only in the log. Those files are public: write the lesson in general terms, with no host names or figures. The log is a dated record and nobody re-reads it before starting; these two files are what the next wave loads. A lesson left only in the log gets rediscovered several waves later, at full cost.

## Surprises

Reference: [`SURPRISES.md`](SURPRISES.md) — shrink, measure, prior art in the tracker and outside it, the persona panel for a language change, and what makes an issue land.

A **surprise** is any moment of "why didn't that work?" or "why is Trulic doing it like this?". Chase every one: they are the wave's most valuable output, worth more than the ported rule. Treat a defensible-but-unexplained behaviour as a surprise too — those become the language-design findings.

A question that `trulic guide` does not answer, or answers wrongly, is a gap in Trulic. [Correct the topic](../../../docs/agents/compiler.md#dogfooding) in general terms, without the host's rule.

## The bar

A wave is done when all of these hold:

- The wave moved one rule class or adopted one construct, and the findings file names it.
- The [rule record](PORTING.md#account-for-the-rule) accounts for every added constraint and observed difference. No new policy awaits approval. Questions about unchanged behaviour can remain open in the report. In `reference-fork` mode, complete the [fork checks](REFERENCE-FORK.md#each-specification) too.
- The findings file says what the wave changed in Trulic, or which rule went well and why. Each toolchain fix is proven on the port with its workaround removed.
- `trulic compile` is green, and its count is recorded with the revision it was measured at.
- The host builds with the configuration its CI uses, and the host suite is green, with its count recorded.
- The mutation step has run over the wave's declarations, and every survivor has a pinning row or a Trulic issue that the findings file names.
- The committed docs pass the [page checks](#check-the-generated-page). Each new declaration appears with its prose.
- Every surprise is shrunk to a minimal reproducer, measured for scale, checked against the tracker and the work in flight, and then filed or fixed — and nothing filed upstream carries host code. Every language change, as [`SURPRISES.md`](SURPRISES.md#look-outside-before-a-language-change) defines it, went through outside prior art and the persona panel first.
- The host commit includes the updated findings log and its [HTML report](REPORT.md). Both show the wave's scope, defects, open questions and updated queue. Every lesson that outlives the wave has been carried into `PORTING.md`, `SURPRISES.md` or `BOOTSTRAP.md`.
