---
name: adoption-wave
description: Run one wave of adopting Trulic into a host codebase — port a rule, prove it, mutate it, render its docs, and turn every surprise into a filed or fixed defect. Use when the user asks for the next adoption wave, asks to port a rule module to Trulic, or when the toolchain behaves unexpectedly mid-adoption.
---

# Adoption wave

Adoption proceeds in **waves**. One wave moves one thing into Trulic — a rule module, or a construct the port has been ignoring — and ends when the toolchain has been asked whether the move actually holds.

Repo conventions — issue types, probe capture, "fix what you find, filing is the last resort", regression-test rules — live in [`AGENTS.md`](../../../AGENTS.md) and apply unchanged. This skill covers what is specific to adopting into a host codebase.

## Trulic is early

`AGENTS.md` sets the posture — nothing is settled, breaking changes are allowed and expected, and a compatibility cost never argues for a worse design. One consequence is specific to a wave:

- **Measure, never recall.** Any claim about what the toolchain does today — what a construct supports, what a blocker gates, which tier can discharge what — is a snapshot with a short half-life. Re-measure against the toolchain in front of you before planning around it, and date every claim you write down.

So this skill records **how to run a wave**, not what Trulic can currently do. Where it has to talk about a limit, it names the *shape* of the limit and tells you to go check it — never the state of one.

## The findings file

`<adoption-root>/ADOPTION-FINDINGS.md` is the wave log. Read it before anything else: it carries the blocker table, the next-waves queue, the standing rules, and every prior wave's findings. Read it as a **dated record**, not as current fact — its blocker table ages the moment the toolchain moves.

**The adoption root must be under version control.** A wave produces a specification, a mutation baseline, a requirement register and a findings log, and every one of them is the durable artifact `AGENTS.md` requires a spike to leave behind. An adoption tree sitting in an ignored directory is one `clean` away from losing all of it, and nothing in the exercise will warn you. Check this before the first wave, not at the end.

Findings have two destinations, kept apart:

- **Host defects** — bugs the port exposes in the codebase being adopted. Numbered `SA-n`, recorded with a measured reproduction, and left **unfixed**: fixing one changes behaviour and earns its own wave.
- **Trulic defects** — filed or fixed upstream per `AGENTS.md`.

## Scouts

A **scout** is a subagent sent to spend tokens elsewhere and return a paragraph. Dispatch one for work that is expensive to do and cheap to state:

- **Shrinking** a surprise to a minimal reproducer — many compile-run iterations, one file of output.
- **Measuring** scale across the codebase — how many call sites, functions, occurrences.
- **Prior art** — whether the tracker already holds this issue, and whether it is open.

Keep in the main session the work that needs the domain in view: reading the rule, choosing what it means, writing verify rows, triaging mutation output.

## Steps

### 1. Pick the wave

Read the next-waves queue, then **re-establish its blockers against the toolchain in front of you**. Two failure modes, both seen:

- **A blocker closes and the queue does not notice.** Check the capability, not the ticket — a blocker is often lifted by work filed under a different heading, so an open ticket is not evidence the limit still bites. Write the smallest module that needs the thing and run it.
- **A blocker is recorded under the wrong cause.** A queue entry names the reason someone guessed at the time. Re-derive it: what looked like a missing type has turned out to be a missing capability on a neighbouring construct, which gates a different and larger set of rules.

Re-measure reachability rather than trusting the queue's note. A coarse grep for a *type* does not predict portability, because collection manipulation blocks more rules than any type does.

When every queued port is blocked, audit which language constructs the port has never used and take the most-used-elsewhere one as the wave. Constructs skipped for many waves have produced the sharpest findings.

### 2. Port

Reference: [`PORTING.md`](PORTING.md) — the host seam, absence, sentinels, tri-state, and the modelling moves that survive contact.

The host keeps its public signatures. The adapter translates representations and nothing else; the rule lives in the `.trulic` module.

### 3. Prove it

```
trulic compile fix
trulic compile
```

The editor's analysis catches plenty on its own. What it does **not** do is emit: it stops before code generation, so it cannot establish that the generated code compiles. `trulic compile` emits, compiles and executes, so a wave's claim rests on it and never on the editor alone.

Then build the host and run its suite. Record both counts — verifications and tests — in the findings file, with the date and the toolchain revision they were measured at. A retired `.feature` file's scenarios passing unchanged is the strongest evidence a port is faithful; keep them and say what they now cover.

### 4. Mutate

```
trulic compile
```

The build's mutation step mutates every declaration that `mutation-baseline.json` at the root does not name, or whose logic or judging rows changed since, so a wave's new and edited declarations are always measured. A project with no baseline file runs no mutation: create one that names nothing (`{ "SchemaVersion": "0.4", "Catalog": 3, "Declarations": { } }`) and the first build mutates every declaration.

Standing rule: no wave is complete until this has run and every **addressable** surviving variant carries a pinning row. A green suite hides gaps — eight waves of green tests once hid 28 of 72 indistinguishable variants, including a `/` → `*` edit that survived because a money rule's entire capped branch had no row at all.

Triage every survivor into one of three buckets:

| Bucket | Action |
| --- | --- |
| **Real gap** — a row can distinguish it | Write the row. When Z3 disproved the equivalence, the error names the input and a row; the row's expected side is what the code does there now, so check it against the rule before you add it. A disproved survivor can never be accepted. |
| **Equivalent** — the SMT check proves the edit does not change behaviour | Nothing to do: the build excludes it with the certificate. |
| **Not addressable by a row** — the check refused, and the edited construct is one the verification surface cannot reach | `trulic compile --update-baseline` records it in `mutation-baseline.json` with an empty `Reason`; write the reason, with the refusal's code and cause and any manual argument. A change to the declaration or its rows voids the acceptance, so a survivor parked here is a standing question, not a closed one. |

Compute a pinning row's expected value **from the rule**, never by running the code and copying the output — a row fitted to the implementation is the tautology mutation analysis exists to catch. Two shapes recur: a rounding tie, where two rounding modes differ only at an exact `.5`; and a boundary, where a strict and a non-strict comparison differ only at equality.

Finish by refreshing the baseline when the wave changed logic:

```
trulic compile --update-baseline
trulic compile
```

**Never re-baseline on a red gate without first checking the ratio and the survivor list.** A red gate has two possible causes and the one-line remedy looks identical for both: the rule's logic changed, or the toolchain underneath it did. Regenerating restores green either way. Confirm the distinguished ratio and the survivor list are unchanged first; then it is a version artifact and the refresh is safe. This has fired on an upgrade with byte-identical sources, so treat it as expected rather than as evidence of a real gap.

### 5. Document

Every `trulic compile` renders `docs/generated` under the root. Commit it after the wave's last build, so the page shows the wave's final state — pinning rows included. Regenerating every wave makes the diff the doc review: a rule whose logic changed and whose page did not is a finding. A build deletes what an earlier build rendered and no longer produces, so a renamed module leaves no orphan page.

Always-current documentation derived from the source is the claim the adoption is testing, and only a rendered page tests it. Read the page as the domain reader who inherited the retired scenarios, not as the author who just wrote the module:

- **Everything the wave added renders.** A declaration that renders empty, or does not render at all, is a Trulic defect — `AGENTS.md` names the doc emitters and the artifact schema every user-visible construct must reach. Report it; do not reshape the module to please the renderer.
- **The prose survived the port.** `rationale` carries why the rule is what it is; the doc comment carries what a thing is. Where either is refused or relocated, carry the sentence in a block's title instead — titles reach the generated docs. A page of bare signatures means the port left the domain knowledge behind in the host.
- **Claim status is honest.** The rendered status badge is the signal, never the exit code. A row that is not verified, on a rule the wave calls done, is a finding rather than a rendering artifact.
- **Requirement links resolve** against the tracker template in `trulic.json` — an unconfigured prefix warns — and the wave's ids reach the generated requirements page. Traceability is what retiring a BDD suite gives up, and that register is what returns it.

### 6. Close the wave

Write the wave's section in the findings file: scope, counts, what the toolchain found that review would not have, and every defect with its destination. Then update the blocker table and the next-waves queue.

**Send each generalizable lesson to its home.** A finding that would change how the *next* wave is run belongs in [`PORTING.md`](PORTING.md) or [`SURPRISES.md`](SURPRISES.md), not only in the log. The log is a dated record and nobody re-reads it before starting; these two files are what the next wave loads. A lesson left only in the log gets rediscovered several waves later, at full cost.

## Surprises

Reference: [`SURPRISES.md`](SURPRISES.md) — shrink, measure, prior art, and what makes an issue land.

A **surprise** is any moment of "why didn't that work?" or "why is Trulic doing it like this?". Chase every one: they are the wave's most valuable output, worth more than the ported rule. Treat a defensible-but-unexplained behaviour as a surprise too — those become the language-design findings.

## The bar

A wave is done when all of these hold:

- `trulic compile` is green, and its count is recorded with the revision it was measured at.
- The host suite is green, and its count is recorded.
- The mutation step has run over the wave's declarations, every addressable survivor has a pinning row, and each remaining survivor is recorded with its bucket and its argument.
- The docs are regenerated and committed, every declaration the wave added renders with its prose, and every claim's rendered status matches the wave's own result.
- Every surprise is shrunk to a minimal reproducer, measured for scale, checked against the tracker, and then filed or fixed.
- The findings file names this wave's scope, defects, and the updated queue — and every lesson that outlives the wave has been carried into `PORTING.md` or `SURPRISES.md`.
