# Living documentation: how do I find the rule behind a requirement?

A customer wants to collect a parcel on day three. A reviewer knows the
requirement as `pickup-window`. Both need the same answer.

```trulic emit
module Shop.Pickup

rationale {
    The shop keeps a parcel for three days.
    The day of arrival counts as day one.
}

/// Counts from the day the parcel reaches the shop.
pure CanCollect(day: Integer): Boolean {
    return day >= 1 && day <= 3

    verify "both ends of the window" fulfills("pickup-window") {
        (0) == false
        (1) == true
        (3) == true
        (4) == false
    }
}

type ParcelNumber: Integer
    check "positive-number" value > 0 rejects InvalidNumber
        because "The counter starts at one"

    verify "first parcel" {
        (0) rejects ParcelNumber.InvalidNumber
        (1) == 1
    }
```

## Follow the requirement

Run `trulic compile`. With the default settings, open these files under
`docs/generated/`.

1. Find `pickup-window` in `REQUIREMENTS.md`. It names `CanCollect`,
   the block **both ends of the window** and its result.
2. Open `Shop.Pickup.md`. The rationale explains when day one starts.
   Under **Verified behaviors**, day three gives `true` and day four gives
   `false`. Check the inputs as well as the verdict.
3. Find the change from `<=` to `<` under **Mutation**. The day three
   example catches it. See `trulic guide evidence` for the other results.
4. Open `README.md` for the module index and the revision of the build.
   Check the revision before you use a saved report to review a change.

## Put each fact where a reader needs it

| Write | What it tells a reader |
|---|---|
| `rationale` | Why the module exists. Its first sentence also introduces the module in the index |
| `///` | What one declaration means |
| `because` on a check | Why that check can refuse an input |
| `fulfills("pickup-window")` on a block | Which examples check this requirement |
| A decision marker | Which policy question or answer applies here. See `trulic guide decisions` |

## Link to one check

Find `positive-number` under `ParcelNumber` in `Shop.Pickup.md`.
The label comes just after `check`. The generated Markdown gives the
check the anchor `#/types/ParcelNumber/check/positive-number`.
A link keeps its target when the check moves within the type.
Keep the label when you reword the reason.

Use `fulfills` for a requirement that can span several rules. Use a label
to distinguish checks within one declaration. Two checks there with the
same label give `TRULIC2074`. Start with an ASCII letter and use up to
48 letters, digits, hyphens or underscores in total (`TRULIC2075`).

## Search offline

For an offline page as well as Markdown, set
`"docs": { "formats": ["markdown", "html"] }` in `trulic.json`.
Run `trulic compile` again. Open `docs/generated/index.html` from disk.
Search for `pickup-window` or `CanCollect`. Open **System evidence** to
find failures, gaps and assumptions across modules.

Add `"json"` to the formats for a tool that reads `docs.json`. Run
`trulic show Shop.Pickup.CanCollect --review` for the rule and its
current evidence. Run the build again after a source edit.

Keep your notes outside `docs/generated/`. The next build replaces that
folder. Review the examples and formulas before you share it, even when
the page omits source listings. See `trulic guide tags`.

Use `docs/guide/json.md` to find each example for a requirement in
`docs.json`. See `trulic guide coverage` for the separate source report.
