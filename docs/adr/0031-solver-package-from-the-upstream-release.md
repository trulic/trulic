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

- **A first build needs `github.com`.** A clean tree fetches 62 MiB before the
  restore resolves. The fetch is skipped once the file is in the feed, so it
  costs one download per tree, not one per build. `CONTRIBUTING.md` states it.
- **The native payload grows 2.26x**, from 70,512,392 bytes over three runtime
  identifiers to 159,286,784 bytes over six.
  `Z3PackageAcquisitionTests.TheAcquiredPackage_CarriesOneManagedAssemblyAndSixNativeRuntimes`
  asserts both the six identifiers and the total. Three of the six —
  `linux-arm64`, `osx-arm64`, `win-arm64` — are new, so most of the growth is
  reach rather than weight. **Whether `Trulic.Cli` ships all six stays open**;
  it ships all six today so the branch is testable on every host.
- **The `verify` execution core is unaffected.** ADR-0023 keeps the solver out of
  what an adopter deploys, and the `no-solver-probe` gate measures the same
  2,494,014 bytes under 4.11.2 and 5.1.0. The gate's budget does not move.
- **The managed API is unchanged for this repository.** 4.11.2 to 5.1.0 removes
  twenty members, all of them reference-counting plumbing (`Context.*_DRQ`,
  `IDecRefQueue`, `Tactic.DecRefQueue`, `Deprecated`). No call site here uses
  one, and the solution builds with no warning.
- **The native-init race of #524 still holds.** `Z3ContextGate` serializes
  context construction, and 5.1.0 changes nothing about that.
