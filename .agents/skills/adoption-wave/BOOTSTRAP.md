# Bootstrapping an adoption

Wave 0 of [`adoption-wave`](SKILL.md): set up a host before any rule moves. Run it once per host, and again when the host's build or the toolchain's distribution changes under you.

Wave 0 ports nothing. Its smoke build is already a test of Trulic: a host build that rejects generated code is the first finding of the adoption. It ends when one trivial module builds inside the host under the host's own rules, and the findings file holds a queue that came from measurement.

How to wire Trulic into a .NET project is [getting started](../../../docs/getting-started.md#standalone-domain-library-recommended). This file covers the decisions that come before that, and what to look for when you do it.

## Choose the adoption root

The **adoption root** is the folder that holds the root `trulic.json`. Every `.trulic` file under it is one system, and every command acts on the whole system. No command takes a path to narrow it, so the root *is* the scope.

Put the root at the smallest folder that holds the host's rules and their tests. Two consequences:

- **You never need to extract code to work small.** Trulic never reads the host's C#. A system holds only the modules ported so far, so wave 1's system is one module, whatever the host's size.
- **Check the build closure, not the folder.** The rules project and its test project should build without the rest of the solution. If they pull in half the host, each wave pays for a host build.

Extracting the rules into a separate copy costs the two strongest checks a wave has: the host suite running unchanged against the host's signatures, and the host's build rules running over the generated code. It also starts a fork that falls behind the host. Extract only when wave 0 shows that the host build blocks Trulic completely, and record that as a finding.

## Keep the host's access rules

The adoption root, the findings file, the mutation baseline and the generated docs are the durable output of every wave. Keep them under version control, in a place with the host's own access rules. Normally that is a branch of the host repository.

Never keep them inside this repository. Its `artifacts/` folder is ignored by git, and the first adoption's whole tree, findings log included, was lost there. This repository is also headed for a public release, while a host's rules are usually proprietary.

That boundary holds for everything you send upstream. An issue, a probe or a reproducer carries a shrunk, renamed program, never host code. [`SURPRISES.md`](SURPRISES.md) says how to shrink.

## Keep the port off the host's main branch

The adoption exists to improve Trulic ([`SKILL.md`](SKILL.md#what-a-wave-is-for)), so the port does not merge into the host. It lives on a long-lived branch that gives the waves a real host to run against. Rebase that branch when the host's suite or build rules change enough to matter, so the waves keep testing against the current host.

Record the branch and adoption mode in the findings file. For a maintained sample, follow the [reference fork sequence](REFERENCE-FORK.md) before you add Trulic.

## Pin the toolchain

Use the [reference fork setup](REFERENCE-FORK.md#wave-0) for a maintained sample. For a private adoption, reference the toolchain from a stable checkout. Record its revision beside every count in the findings file.

A fix made upstream during a wave reaches the host only when that checkout moves. Move it on purpose, re-run the gate, and record the new revision.

## Smoke-build under the host's rules

Port nothing yet. Add one trivial module with one `verify` row, wire the generator into the rules project, and build the project with the configuration the host's CI uses. Watch for:

- **Warnings as errors.** A host that treats warnings as errors turns every warning in generated code into a broken build.
- **Analyzers over generated code.** Code-quality rule sets, banned-API lists, nullability analyzers and custom selector rules may or may not skip files marked as generated. Measure each one.
- **Formatters** that run during the build, and whether they touch generated output.
- **The test runner.** `Trulic.Testing` needs Microsoft.Testing.Platform. A host whose `global.json` keeps VSTest mode must run the verify project on its own, as [getting started](../../../docs/getting-started.md#verify-rows-as-tests) describes. `trulic compile` stays the gate either way.
- **Debug and Release.** Build both if the host's CI and local builds differ.

A host rule that rejects generated code is a Trulic surprise, not a host setting to switch off. Suppressing it in the host hides the finding from every later adopter.

## Check mutation analysis

Run `trulic compile` at the adoption root and check its `Mutation:` summary. Then run `trulic compile --update-baseline` to record the typed evidence, then commit the baseline. See [Mutation analysis](../../../docs/language-reference.md#612-mutation-analysis).

## Take the census

A large host cannot seed the next-waves queue by hand. Send scouts to classify every rule file:

| Axis | Why it matters |
| --- | --- |
| Shape — pure decision, or mixed with I/O, async or orchestration | Only the decision moves. A file that is mostly orchestration ports as a small module and a large adapter. |
| Constructs — collection handling, dates and time, money and rounding, parsing | Collection handling has blocked more rules than any type has. Measure each one against the toolchain in front of you. |
| Dependencies on other rule files | Port leaves first. A rule that calls another rule waits for it, or keeps a seam to it. |
| Coverage — retired scenarios, scenario count | An uncovered rule has no faithfulness check, and its first rows come from the rule alone. |
| Size | A port wave is one rule class and its scenarios. Split a larger area before it enters the queue. |

Write the result as the first queue, and date it. Order it by what each wave would teach about Trulic: constructs the examples never exercise, and blockers that many rules share, rank above rules that would simply port. The census is a snapshot like any other measurement. Re-take it when the toolchain closes a blocker that many rules share.

Make wave 1 the smallest fully covered leaf, even when a larger rule matters more. Wave 1 tests the setup, and a small rule keeps setup failures apart from porting failures.

## Start the findings file

Create `ADOPTION-FINDINGS.md` at the adoption root, with:

- **Setup.** The root, the toolchain revision and the decision on where the work lands.
- **Blocker table.** Each limit that the census measured, its shape, and the date.
- **Next-waves queue.** The census order.
- **Toolchain changes made here.** Every change to Trulic that a wave caused, as [`SURPRISES.md`](SURPRISES.md#then-file-or-fix) describes. This section, not the count of ported rules, measures the adoption.
- **Standing rules.** Start with the bar in [`SKILL.md`](SKILL.md#the-bar).
- **Waves.** One section per wave, newest last. Start with the setup results and every wave-0 finding.

Follow [Report each wave](REPORT.md) for the headings and current questions. Generate and commit the first HTML report with the log before wave 1 starts.
