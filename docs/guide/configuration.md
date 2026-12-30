# Choose the checks for each build

A shop offers free pickup for three items or more. Start in a project
created with `trulic init`. Replace its sample module with this rule.
Run `trulic compile` before you change any settings.

```trulic emit
module Shop.PickupFee

pure Fee(items: Integer): Integer {
    return items >= 3 ? 0 : 2

    verify "three items qualify" {
        (2) == 2
        (3) == 0
    }
}
```

## Find the project

Run commands in the directory that holds `trulic.json` or below it.
Trulic searches upward for that file. Keep the other settings in it.
Merge the entries below into the existing objects. Write each key once.

```json
{
  "formatting": { "lineWidth": 100, "indentStyle": "Spaces4" },
  "complexity": { "max": 1 },
  "verify": {
    "explore": { "budget": 100, "seed": 42, "engines": "both", "claims": true },
    "failOn": ["failed", "unverified", "refused", "sampled"]
  },
  "docs": { "formats": ["markdown", "json"] }
}
```

## Check the effect

1. Run `trulic compile fix --check` to preview layout changes. Use
   `Spaces2` or `Tab` for another indentation style. A plain
   `trulic compile fix` can also change the source to fix diagnostics.
2. Run `trulic compile`. The conditional price gives a complexity of 2,
   so the ceiling of 1 gives `TRULIC3023`. See [cyclomatic complexity](complexity.md).
3. Inspect the exploration summary. The project allows 100 inputs and
   requests a comparison with generated C#. See [exploration](language/exploration.md).
4. Open `docs/generated/docs.json`. Use [the JSON guide](json.md) to read it.
   The next build replaces the generated directory.

## Choose a verification policy

The default `verify.failOn` contains `failed` and `unverified`.
The list above also stops the build on a refused proof or a successful
sample. It replaces the list as a whole. A business rejection that
matches its example passes. A refusal by the prover gives no verdict.
The project cannot turn off mandatory errors with this setting.

For a proof review, [inspect the assumptions](tooling/README.md#check-the-assumptions-of-a-proof).
To limit concurrent solver work in the CLI and editor, set `verify.maxParallelSmt`
to a positive integer.

A workspace can supply defaults. A member's `verify` object replaces
the workspace's entire `verify` object. Keep each shared option that
the member still needs. For imports and folder names, see [modules](language/modules.md).
