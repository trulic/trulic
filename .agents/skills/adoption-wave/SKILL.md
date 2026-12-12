---
name: adoption-wave
description: Run one wave of adopting Trulic into a host codebase to find and fix what Trulic lacks — port a rule as a probe, prove it, mutate it, render its docs, and turn every surprise into a Trulic change or a filed defect. The goal is a better Trulic, not a migrated host. Use when the user asks for the next adoption wave, asks to port a rule module to Trulic, asks to start adopting Trulic in a new codebase, or when the toolchain behaves unexpectedly mid-adoption.
---

# Adoption wave

Adoption proceeds in **waves**. One wave moves one thing into Trulic — a rule module, or a construct the port has been ignoring — and ends when the toolchain has been asked whether the move actually holds.

## What a wave is for

**While Trulic is early, a wave exists to improve Trulic, not to migrate the host.** The host is a test bed: real rules, real tests and a real build that the curated examples cannot supply. The ported rule is the probe. The host does not have to keep it, and no wave is judged by how much of the host has moved.

So expect every wave to change Trulic. A wave usually ends with a fix in the toolchain, a reshaped construct, a better diagnostic, or a filed design question. A wave that changes nothing in Trulic either met a rule the language already handles well — record which rule, and why it went well — or did not look hard enough.

Three consequences:

- **Fix the cause, not the port.** When Trulic cannot say something, the work is to make it able to, then show the port green without the workaround. A workaround that only gets the port green is lost progress, not saved time.
- **A blocker is a candidate wave, not a reason to skip.** A limit that gates many rules is often the most valuable wave in the queue.
- **Host progress never outranks a finding.** Do not trade a surprise for momentum on the port, and do not reshape a module to avoid a defect you have not yet shrunk.

Migrating the host for real is a later decision. It needs a released toolchain, and it is not a goal of any wave in this skill.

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

Findings have two destinations, kept apart:

- **Host defects** — bugs the port exposes in the codebase being adopted. Numbered `SA-n`, recorded with a measured reproduction, and left **unfixed**: fixing one changes behaviour and earns its own wave.
- **Trulic defects** — filed or fixed upstream per `AGENTS.md`.

**Host code never crosses into this repository.** A host's rules are usually proprietary, and this repository is headed for a public release. A Trulic defect goes upstream as a shrunk reproducer with the domain renamed — never a host module, a host type name, or a host figure. Shrinking first, as [`SURPRISES.md`](SURPRISES.md#shrink-first) requires, usually removes the host on its own; check what is left before you file.

## Scouts

A **scout** is a subagent sent to spend tokens elsewhere and return a paragraph. Dispatch one for work that is expensive to do and cheap to state:

- **Shrinking** a surprise to a minimal reproducer — many compile-run iterations, one file of output.
- **Measuring** scale across the codebase — how many call sites, functions, occurrences.
- **Prior art** — whether the tracker already holds this issue, whether it is open, and whether an open PR or another session is already changing the same code.
- **Outside prior art** — how other languages and verifiers treat a design question, through the [`research`](../research/SKILL.md) skill.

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

The host keeps its public signatures. The adapter translates representations and nothing else; the rule lives in the `.trulic` module.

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

Standing rule: no wave is complete until this has run and every surviving variant carries a pinning row. A green suite hides gaps — eight waves of green tests once hid 28 of 72 indistinguishable variants, including a `/` → `*` edit that survived because a money rule's entire capped branch had no row at all. A survivor on a public declaration fails the build (`TRULIC3017`).

Triage every survivor and equivalence verdict:

| Verdict | Action |
| --- | --- |
| **Survivor with a row offered** — Z3 or sampling found an input that tells the variant apart | Write the row. The error, and the editor's **Add verify row** quick fix, give it; its expected side is what the code does there now, so check it against the rule before you add it. |
| **Survivor with no row offered** — the equivalence check refused, or found an input it cannot spell as a row | Write the row by hand when you can. When no row can reach the edited construct, that is a Trulic defect: shrink it and fix or file it per [`SURPRISES.md`](SURPRISES.md). There is no acceptance in the baseline. Lowering `TRULIC3017` in `trulic.json` turns off the gate for the whole system, so do it only with the issue named in the findings file, and restore it when the fix lands. |
| **Equivalent (Z3)** — Z3 proves the edit does not change behaviour, and a run cross-checks the proof | Nothing to do: the build leaves it out of the count. |
| **Equivalent (sampled)** — sampling found no input that tells it apart, and Z3 could not decide | Read the `TRULIC3006` warning. A sampled equivalence on a rule the wave calls done is a question for the rule, and it is often a missing boundary row. |

Compute a pinning row's expected value **from the rule**, never by running the code and copying the output — a row fitted to the implementation is the tautology mutation analysis exists to catch. Two shapes recur: a rounding tie, where two rounding modes differ only at an exact `.5`; and a boundary, where a strict and a non-strict comparison differ only at equality.

Finish by writing the baseline, and commit it with the wave:

```
trulic compile --update-baseline
trulic compile
```

**A re-baseline does not turn a survivor green.** `--update-baseline` records the evidence, survivors included, and a recorded survivor still fails every later build. The only way to clear a survivor is a row, a proof of equivalence, or a Trulic fix. After a toolchain upgrade, the build measures the declarations again by itself. New survivors then usually come from new catalog edits that find real gaps, so triage them as in the table above.

### 5. Document

Every `trulic compile` renders `docs/generated` under the root. Commit it after the wave's last build, so the page shows the wave's final state — pinning rows included. Regenerating every wave makes the diff the doc review: a rule whose logic changed and whose page did not is a finding. A build deletes what an earlier build rendered and no longer produces, so a renamed module leaves no orphan page.

Always-current documentation derived from the source is the claim the adoption is testing, and only a rendered page tests it. Read the page as the domain reader who inherited the retired scenarios, not as the author who just wrote the module:

- **Everything the wave added renders.** A declaration that renders empty, or does not render at all, is a Trulic defect — `AGENTS.md` names the doc emitters and the artifact schema every user-visible construct must reach. Report it; do not reshape the module to please the renderer.
- **The prose survived the port.** `rationale` carries why the rule is what it is; the `///` doc comment carries what a thing is. Both reach the page, and so do `verify` block titles. A page of bare signatures means the port left the domain knowledge behind in the host. A sentence that does not reach the page is a Trulic defect: report it, and do not move the sentence to work around it.
- **Claim status is honest.** The rendered status badge is the signal, never the exit code. A row that is not verified, on a rule the wave calls done, is a finding rather than a rendering artifact.
- **Requirement links resolve** against the tracker template in `trulic.json` — an unconfigured prefix warns — and the wave's ids reach the generated requirements page. Traceability is what retiring a BDD suite gives up, and that register is what returns it.

### 6. Close the wave

Write the wave's section in the findings file: scope, counts, what the toolchain found that review would not have, every defect with its destination, and what the wave changed in Trulic — or why it changed nothing. Then update the blocker table and the next-waves queue.

**Send each generalizable lesson to its home.** A finding that would change how the *next* wave is run belongs in [`PORTING.md`](PORTING.md), [`SURPRISES.md`](SURPRISES.md) or, for setup, [`BOOTSTRAP.md`](BOOTSTRAP.md), not only in the log. Those files are public: write the lesson in general terms, with no host names or figures. The log is a dated record and nobody re-reads it before starting; these two files are what the next wave loads. A lesson left only in the log gets rediscovered several waves later, at full cost.

## Surprises

Reference: [`SURPRISES.md`](SURPRISES.md) — shrink, measure, prior art in the tracker and outside it, the persona panel for a language change, and what makes an issue land.

A **surprise** is any moment of "why didn't that work?" or "why is Trulic doing it like this?". Chase every one: they are the wave's most valuable output, worth more than the ported rule. Treat a defensible-but-unexplained behaviour as a surprise too — those become the language-design findings.

## The bar

A wave is done when all of these hold:

- The wave moved one rule class or adopted one construct, and the findings file names it.
- The findings file says what the wave changed in Trulic, or which rule went well and why. Each toolchain fix is proven on the port with its workaround removed.
- `trulic compile` is green, and its count is recorded with the revision it was measured at.
- The host builds with the configuration its CI uses, and the host suite is green, with its count recorded.
- The mutation step has run over the wave's declarations, and every survivor has a pinning row or a Trulic issue that the findings file names. Each sampled equivalence has been read against the rule.
- The docs are regenerated and committed, every declaration the wave added renders with its prose, and every claim's rendered status matches the wave's own result.
- Every surprise is shrunk to a minimal reproducer, measured for scale, checked against the tracker and the work in flight, and then filed or fixed — and nothing filed upstream carries host code. Every language change, as [`SURPRISES.md`](SURPRISES.md#look-outside-before-a-language-change) defines it, went through outside prior art and the persona panel first.
- The findings file names this wave's scope, defects, and the updated queue, and it is committed in the host repository. Every lesson that outlives the wave has been carried into `PORTING.md`, `SURPRISES.md` or `BOOTSTRAP.md`.
