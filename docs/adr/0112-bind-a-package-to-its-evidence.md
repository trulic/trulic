---
status: accepted
date: 2026-12-26
---

# ADR-0112. Bind a package to its evidence with a release record

A team that installs a domain library cannot see which rules it runs. Two packages can have the same version and different rules, and the docs on a website can belong to neither.
`dotnet build` runs no claim ([ADR-0016](0016-verification-channels-not-dotnet-build.md)), so a package says nothing about its evidence.

`trulic release PACKAGE` compares a package with the docs of the last `trulic compile`, and writes a record of both.

- **The library names its inputs.** A production build writes digests of the `.trulic` files, the settings and the C# files behind `impl` clauses into the DLL, with the version of the generator. The docs hold the same digests. The command needs no source and no second build, and `dotnet build` stays free of the solver.
- **The docs name their files.** `docs.json` lists a digest of each page. A page of an earlier build is refused, also when `docs.json` is current.
- **The text of the sources, not the logic.** A changed comment needs a new package. A digest of the logic would accept a page that explains another version of the rule.
- **One reason at a time.** The command names the first input that differs, in the order that the author corrects them. It shows the errors of a failed build instead of an older success.
- **The record says what ran.** The checks ran on a verification build of the same inputs, not on the shipped DLL. The author tests the package in a host.
- **A record can be checked anywhere.** `--check` needs the package, the docs and the record. It ignores a signature that a feed adds to a package.
- **The library layout only.** An in-host DLL also holds C# that `trulic compile` does not read.

A domain library also ships its `///` comments as an XML documentation file, because an application developer reads the rules through the editor.

## Alternatives

Evidence inside the package makes each application download it, and a package cannot hold its own digest.
A file that only `trulic compile` and `trulic release` share binds the two steps to one machine. The docs already travel between the jobs of a build.
A task in `dotnet pack` would run Z3 in each build that makes a package.

## Limits

The record is not signed. It finds a mistake in a release, not an attack: a person who can replace the package can replace the record.
A digest covers the C# files behind `impl` clauses, not the packages that they use. The record lists the dependencies of the package.
Reopen this decision if a feed carries a signed statement about a package, or if a host needs to read the record at run time.
