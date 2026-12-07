---
status: accepted
date: 2026-09-01
---

# The solver package comes from the upstream release, not from nuget.org

`Trulic.Verification` discharges every proof through `Microsoft.Z3`, and the
package was pinned at 4.11.2. #832 asked for a phased upgrade to 4.16.0 and then
to 5.1.0. Two of its premises do not hold.

The repository never used 4.15.2; central package management pinned 4.11.2. And
nuget.org carries no `Microsoft.Z3` past **4.12.2**, published 2023-05-12.
Probed on 2026-09-01: 4.12.2 answers 200, and 4.15.2, 4.16.0 and 5.1.0 each
answer 404. **The phased 4.16.0 step is therefore not available on any feed**,
and no amount of validation makes it available.

Z3 5.1.0 does exist. Upstream released it on 2026-08-16 at commit `0b6cdcdb`,
and the release attaches `Microsoft.Z3.5.1.0.nupkg` as an asset. Microsoft
builds the package and does not publish it. So the only route to any solver
newer than 4.12.2 leaves nuget.org.

## Decision

**The pinned `Microsoft.Z3` version comes from the upstream GitHub release
asset, through a local feed the build fills at restore time.**

- `src/Directory.Packages.props` pins the version, as it pins every other
  package. Nothing else states it.
- `src/Z3Acquisition.targets` reads that version, fetches
  `Microsoft.Z3.<version>.nupkg` from the matching release tag into
  `artifacts/z3-feed/`, and **checks the file against a SHA-256 the file itself
  pins**. A file that does not match is deleted and the restore stops. Only
  `Trulic.Verification` imports it, and every project that needs the solver
  reaches that project.
- The root `nuget.config` clears every inherited source and names two: the local
  feed, then nuget.org. A machine's own feeds therefore decide nothing.
- **A package source mapping sends `Microsoft.Z3` to the local feed and
  everything else to nuget.org.** It is load-bearing twice. It keeps the solver
  on the checked feed even if nuget.org later publishes the pinned version. And
  NuGet reads no source that the restore in hand maps nothing to, so a restore
  graph without the solver never touches — and never validates — a feed
  directory the acquisition has not made. Without it such a restore fails
  `NU1301` as soon as the package cache is cold, which is every clean runner.
  **A mapping is inherited, and `clear` does not reset it.** `clear` resets the
  source list only, and mappings merge per source KEY, so a nested
  `nuget.config` that clears every source still carries this file's
  `Microsoft.Z3` pattern and still cannot reach the solver: `z3-feed` is not one
  of its sources, and the pattern it inherited outranks its own `*`. A nested
  config that needs the solver has to name that pattern again itself. The one
  the repository has — `src/Trulic.Testing.Probe/nuget.config` — must NOT reach
  the solver (ADR-0023), and precedence is what holds that line: its own `*`
  never wins against the exact pattern it inherits. `NuGetConfigMappingTests`
  states the weaker rule that actually catches the defect seen here: every
  source a config adds is mapped. That rule reads keys and never patterns, so it
  cannot see an inherited one.
- `Z3PackageAcquisitionTests` drives the checksum gate against a package whose
  bytes are wrong, drives the fetch in both directions, and pins the payload.

The version bump is one line in the props file plus the new checksum. A
checksum left stale fails the next restore, which is the intended failure.

**The recommendation #832 asks for: take 5.1.0 now.** Deferring buys a solver
whose newest published build is from 2023, and it does not buy the 4.16.0 step,
which no feed has.

## Considered options

- **Stay on 4.11.2.** Rejected. It leaves the toolchain three years behind on a
  component every proof runs through, and the measured discharge cost is roughly
  twice 5.1.0's.
- **Take 4.12.2, the newest on nuget.org.** Rejected. It keeps the feed simple
  and buys one patch release. The acquisition below is needed for anything
  after it, so the work is only deferred.
- **Vendor the native libraries into the repository.** Rejected. It puts 152 MiB
  of binary in git history and forfeits the package's own layout, which the SDK
  already resolves per runtime identifier.
- **Republish the package to a private feed.** Rejected. It adds a service the
  project must run and a credential every contributor and every CI job must
  hold, to distribute bytes the upstream release already serves.

## Consequences

- **A cold build needs `github.com`.** A clean local tree fetches 62 MiB before
  the restore resolves, then skips the fetch on later builds, so it costs one
  download per tree rather than one per build. In CI, every workflow job whose
  restore graph reaches `Trulic.Verification` caches `artifacts/z3-feed/`
  through `.github/actions/cache-z3-feed` keyed on `runner.os`, the pinned
  `Microsoft.Z3` version, and `Z3PackageSha256`. A warm cache avoids pulling the
  release asset on each job and insulates solver jobs from GitHub Releases
  hiccups; only a cache miss (a new pin or an evicted cache) reaches
  `github.com`, with three retries. `AcquireZ3Package` still hashes the restored
  file against `Z3PackageSha256` on every restore, so a cache hit never bypasses
  the checksum gate. `CONTRIBUTING.md` states the local cost.
- **The tool ships all six runtime identifiers.** The native payload grows
  2.26x, from 70,512,392 bytes over three identifiers to 159,286,784 bytes over
  six.
  `Z3PackageAcquisitionTests.TheAcquiredPackage_CarriesOneManagedAssemblyAndSixNativeRuntimes`
  asserts the six identifiers, the total, and the per-identifier bounds. Three of
  the six — `linux-arm64`, `osx-arm64`, `win-arm64` — are new, so most of the
  growth buys reach on hosts the tool could not run on before. Trimming back to
  the three x64 identifiers 4.11.2 carried would recover most of the size, and
  it is declined: an Apple silicon or arm64 Linux developer is the one who then
  cannot install the tool.
- **The `verify` execution core is unaffected.** ADR-0023 keeps the solver out of
  what an adopter deploys, so the payload cannot reach the `no-solver-probe`
  gate: its output directory measured byte-identical under 4.11.2 and 5.1.0, at
  2,494,014 bytes on 2026-09-01. That figure moves with the length of the
  version string MinVer stamps, so the gate holds a budget rather than a size,
  and the budget does not move.
- **The managed API is unchanged for this repository.** 4.11.2 to 5.1.0 removes
  twenty members, all of them reference-counting plumbing (`Context.*_DRQ`,
  `IDecRefQueue`, `Tactic.DecRefQueue`, `Deprecated`). No call site here uses
  one, and the solution builds with no warning.
- **The same jump adds 121 members in three classes worth naming, two of which
  reach a surface the language has left open.** The survey, so it does not live
  in one author's head:
  - **A native finite-set sort** (`MkFiniteSetSort`, `MkFiniteSetMember`,
    `MkFiniteSetSubset`, the union / intersect / difference / map / filter /
    size / range family). `SmtTypeMapping` encodes a `Map`, and every collection
    that is not a `List`, as a per-name uninterpreted sort, so no proof reasons
    about membership or size today (#891).
  - **Higher-order sequence operations** (`MkSeqMap`, `MkSeqMapi`,
    `MkSeqFoldLeft`, `MkSeqFoldLeftI`). A `List` already encodes as a Z3
    sequence, but over one opaque element (#729, ADR-0028), so a map or fold
    over a list is not expressible. `SmtTypeMapping` already names "a sequence
    carrying its real element type" as the follow-up these operations serve.
  - **Simplifiers as a first-class stage** and **quantifier elimination**
    (`MkSimplifier`, `MkSolver(Solver, Simplifier)`, `QeLite`, `QeModelProject`).
    These reach the discharge path rather than the language: a `proof … forall`
    builds a quantified goal, and `SolverBounds` meters the search. They are a
    cost and completeness knob, not a new claim an author can write.

  The rest reach nothing here. Real closed fields (`RCFNum`, 41 members) answer a
  question ADR-0007 does not ask, and `Decimal` already encodes as an exact Real.
  Polymorphic datatypes and type variables need generics the language does not
  have. Solver introspection and theory callbacks (`UserPropagator`, `OnClause`,
  congruence, `Trail`, `ToDimacs`) are plugin and debugging hooks with no
  Trulic-side caller.

  Adopting any of the first two is an encoder change with its own proof
  obligations, so none of it rides here.
- **#524 is not a Z3 fault.** This ADR first named a Z3 native-init race. The
  cause is a .NET runtime defect; [ADR-0043](0043-thread-pool-threads-outlive-generated-code.md)
  records it and supersedes that statement.
