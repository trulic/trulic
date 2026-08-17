---
name: adoption-wave
description: Run one wave of adopting Trulic into a host codebase — port a rule, prove it, mutate it, render its docs, and turn every surprise into a filed or fixed defect. Use when the user asks for the next adoption wave, asks to port a rule module to Trulic, or when the toolchain behaves unexpectedly mid-adoption.
---

# Adoption wave

Adoption proceeds in **waves**. One wave moves one thing into Trulic — a rule module, or a construct the port has been ignoring — and ends when the toolchain has been asked whether the move actually holds.

Repo conventions — issue types, probe capture, "fix what you find, filing is the last resort", regression-test rules — live in [`AGENTS.md`](../../../AGENTS.md) and apply unchanged. This skill covers what is specific to adopting into a host codebase.

## The findings file

`<adoption-root>/ADOPTION-FINDINGS.md` is the wave log. Read it before anything else: it carries the blocker table, the next-waves queue, the standing rules, and every prior wave's findings.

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

Read the next-waves queue, then **re-check its blockers against the tracker** — blockers close, and a closed one changes what is reachable. Re-measure the claim rather than trusting the queue's note: a coarse grep for a *type* does not predict portability, because collection manipulation blocks more rules than any type does.

When every queued port is blocked, audit which language constructs the port has never used and take the most-used-elsewhere one as the wave. Constructs skipped for eleven waves have produced the sharpest findings.

### 2. Port

Reference: [`PORTING.md`](PORTING.md) — the host seam, absence, sentinels, tri-state, and the modelling moves that survive contact.

The host keeps its public signatures. The adapter translates representations and nothing else; the rule lives in the `.trulic` module.

### 3. Prove it

```
compile format --input <domain>
compile verify --input <domain>
```

`compile check` is the fast analyzer gate and catches plenty on its own — an unguarded divisor, a forbidden transition reachable transitively, an alias crossing its nominal boundary. What it does **not** establish is that the emitted C# compiles: it stops before emission, and ~30 open issues are programs that analyse clean and fail at Roslyn. `compile verify` emits, compiles and executes, so a wave's claim rests on it.

Then build the host and run its suite. Record both counts — verifications and tests — in the findings file. A retired `.feature` file's scenarios passing unchanged is the strongest evidence a port is faithful; keep them and say what they now cover.

### 4. Mutate

```
compile mutate --input <domain>
```

Standing rule: no wave is complete until this has run and every **addressable** surviving variant carries a pinning row. A green suite hides gaps — eight waves of green tests hid 28 of 72 indistinguishable variants, including a `/` → `*` edit that survived because a money rule's entire capped branch had no row at all.

Triage every survivor into one of three buckets:

| Bucket | Action |
| --- | --- |
| **Real gap** — a row can distinguish it | Write the row. |
| **Equivalent** — no row can, because behaviour is unchanged | Reason it out and record it. `--prove-equivalence` cannot yet prove these (#752). |
| **Alias `check`** — flagged and unverifiable (#753) | Record it. |

Compute a pinning row's expected value **from the rule**, never by running the code and copying the output — a row fitted to the implementation is the tautology mutation analysis exists to catch. Two shapes recur: a rounding tie, where `HalfEven` and `HalfUp` differ only at an exact `.5`; and a boundary, where `<=` and `<` differ only at equality.

Finish by refreshing the baseline when the wave changed logic:

```
compile mutate --input <domain> --write-baseline mutation-baseline.json
compile mutate --input <domain> --fail-on-new mutation-baseline.json
```

**Never re-baseline on a red gate without first checking the ratio and the
survivor list.** The gate keys on the Logic Hash, which moves when the
compiler's AST schema changes and not only when the rule does — a toolchain
upgrade flipped it red on 8 of 27 declarations with byte-identical sources
(trulic#774). Regenerating restores green either way, so the one-line remedy
looks identical whether nothing changed or a real gap just arrived. Confirm the
distinguished ratio and the survivor list are unchanged first; then it is a
version artifact and the refresh is safe.

### 5. Document

```
compile docs --input <domain> --output <docs-dir> --deterministic --include-mermaid
```

Run this last, so the page renders the wave's final state — pinning rows included — and commit the output. Regenerating every wave makes the diff the doc review: a rule whose logic changed and whose page did not is a finding. Keep the flags identical from wave to wave; a run deletes what an earlier run emitted and no longer produces, so dropping one quietly removes committed pages.

Always-current documentation derived from the source is the claim the adoption is testing, and only a rendered page tests it. Read the page as the domain reader who inherited the retired scenarios, not as the author who just wrote the module:

- **Everything the wave added renders.** A declaration that renders empty, or does not render at all, is a Trulic defect — `AGENTS.md` names the doc emitters and the artifact schema every user-visible construct must reach. Report it; do not reshape the module to please the renderer.
- **The prose survived the port.** `rationale` carries why, `///` carries what, and `verify` titles carry the sentences comments cannot (#742, #754). A page of bare signatures means the port left the domain knowledge behind in the host.
- **Claim status is honest.** `compile docs` discharges the claims and annotates each one (#407), and it exits 0 whatever they say — the badge on the page is the signal, never the exit code. A row that is not verified, on a rule the wave calls done, is a finding rather than a rendering artifact.
- **`fulfills` links resolve** against the `trackers` template in `trulic.json` — an unconfigured prefix warns — and the wave's ids reach the generated `REQUIREMENTS.md`. Traceability is what retiring a BDD suite gives up, and that register is what returns it.

### 6. Close the wave

Write the wave's section in the findings file: scope, counts, what the toolchain found that review would not have, and every defect with its destination. Then update the blocker table and the next-waves queue.

## Surprises

Reference: [`SURPRISES.md`](SURPRISES.md) — shrink, measure, prior art, and what makes an issue land.

A **surprise** is any moment of "why didn't that work?" or "why is Trulic doing it like this?". Chase every one: they are the wave's most valuable output, worth more than the ported rule. Treat a defensible-but-unexplained behaviour as a surprise too — those become the language-design findings.

## The bar

A wave is done when all of these hold:

- `compile verify` is green, and its count is recorded.
- The host suite is green, and its count is recorded.
- `compile mutate` has run, every addressable survivor has a pinning row, and each remaining survivor is recorded with its bucket.
- The docs are regenerated and committed, every declaration the wave added renders with its prose, and every claim's rendered status matches the wave's own result.
- Every surprise is shrunk to a minimal reproducer, measured for scale, checked against the tracker, and then filed or fixed.
- The findings file names this wave's scope, defects, and the updated queue.
