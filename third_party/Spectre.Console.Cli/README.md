# Spectre.Console.Cli

This is the MIT-licensed 0.55.0 source at
[`6f30fcabec457a6e5c10870cefb62fe8259ecb1c`](https://github.com/spectreconsole/spectre.console.cli/tree/6f30fcabec457a6e5c10870cefb62fe8259ecb1c).
`upstream.json` pins the official archive and every original/current file hash.
Only the two files in `owner.patch` differ from that source.

The patch selects a branch's registered default in the parser's token stream,
preserves ancestor help, and removes argument insertion that can fabricate a
missing option value. `RegistrationReportTests` and `PublicMissingValueProbeTests`
protect the CLI contract. `VendoredSpectreTests` checks the independent archive
tree identity, full file population, patch reversal, assembly identity and symbols.

The Trulic CLI dependency-maintenance role owns updates. For an update, obtain
official source, check its archive identity/license, reapply or retire the patch,
and refresh the manifest from that independent archive. Run the CLI contract,
the pinned upstream suite and `eng/verify-cli-package.py`. Retire vendoring only
after a released package passes those checks, including the original missing-value
and help regressions. A version number alone does not establish a fix.

The source project builds only net10.0 and uses the repository's central Console
and OpenCLI versions. It keeps upstream's SDK `AnalysisLevel=latest` inside this
project; Trulic's stricter recommended-rule selection remains unchanged elsewhere.
Warnings-as-errors, security/reliability escalation and NuGet auditing remain on.
The project omits upstream's build-tool graph, including its obsolete Source Link
package; SDK Source Link maps these patched files to the actual Trulic commit.
Assembly metadata records the separate upstream identity. Upstream's published
signing key preserves assembly identity; it is not an authenticity credential.

Checkout builds use committed source, with no source-archive fetch or private feed.
This costs ownership of the source, patch, notices and regression checks. No
upstream examples, test tooling or release pipeline are part of the runtime build.
The original project file is retained as provenance and is not imported or built.

`LICENSE.md` preserves Spectre's notice. `OpenCLI-LICENSE.md` preserves the notice
for the existing OpenCli.Sources dependency. The CLI copies both notices to
build, publish and tool-package output. OpenCLI source/build assets stay private
to this project; its runtime dependencies propagate to the CLI.
