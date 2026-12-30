# Find the examples for a requirement in docs.json

A warehouse must pack the order before dispatch. A release tool needs
to find the evidence for `dispatch-ready` without reading a Markdown table.

```trulic emit
module Shop.Dispatch

pure CanSend(packed: Boolean): Boolean {
    return packed

    verify "pack before dispatch" fulfills("dispatch-ready") {
        (false) == false
        (true) == true
    }
}
```

## Produce the artifact

Set `"docs": { "formats": ["markdown", "json"] }` in `trulic.json`.
Keep any other `docs` settings. Run `trulic compile`.
The file `docs/generated/docs.json` describes the build across modules.
The `--json` option of `trulic show` gives a separate view of one target.

## Read the build before the rows

1. Check the command's exit code and `build.outcome`. A failed build
   can still write documentation. An older file can survive an interrupted
   run. Keep the build result and artifact together.
2. Check `version` against the [documentation schema](../spec/doc-artifact.schema.json) your reader supports.
   The tool version is `revision.toolchain`. Capture `revision.sourceDigest`
   with the artifact so you can identify the source you reviewed.
3. Find `dispatch-ready` in `requirements`. Its `fulfilledBy` entries
   identify the module, function and verification block for this example.
   Read each result. A link alone establishes no verdict.

With `jq` installed, run this command in a POSIX shell from the project directory.

```sh
jq -r '.requirements[] | select(.id == "dispatch-ready")
  | .fulfilledBy[] | [.module, .function, .result.kind] | @tsv' docs/generated/docs.json
```

Here the output has one line with `Shop.Dispatch`, `CanSend` and
`verified`. To check the individual rows, select the module and function
by name. Under `verifications`, find `pack before dispatch`.
Each of its two assertions has an `example.result.kind` of `verified`.

## Check what changes

Change `(false) == false` to `(false) == true` and compile again.
The requirement still links to the block. The first example fails and
the second still passes. Restore the original row and rebuild.

- Read `forallClaims` separately for claims about all inputs. Preserve
  the distinction between a sample and a proof.
- For each module, `outcomeOwners` gives the `target` and its `cc`.
  See [cyclomatic complexity](complexity.md).
- To [compare builds](tooling/README.md#compare-the-evidence-of-two-builds), copy the first artifact outside the
  generated folder. Run `trulic compare before.json docs/generated/docs.json`
  after the second build.

Respect withheld values. An absent value can reflect disclosure settings.
Use [tags](language/tags.md) before you publish an artifact and
[living documentation](language/documentation.md) to follow the same evidence in a browser.
