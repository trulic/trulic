# Code coverage: why can a fully covered rule fail the build?

The shipping price changes above 20 kg. A coverage report can tell you
that checks reached both branches. Which row checks the price at the limit?

```trulic emit
module Shop.Freight

pure Cost(kg: Integer): Integer {
    return kg > 20 ? 12 : 5

    verify "include the last light parcel" {
        (10) == 5
        (20) == 5
        (30) == 12
    }
}
```

## Try the boundary

Run `trulic compile --report cobertura=coverage.xml`.
Find `Shop.Freight.Cost` in the report. All three examples reach the
same line of Trulic source.

| Measure | With all three rows | Without `(20) == 5` |
|---|---|---|
| Lines covered | 1 of 1 | 1 of 1 |
| Branches covered | 2 of 2 | 2 of 2 |
| Hits on the return line | 3 | 2 |
| Does the build pass? | Yes | No, `TRULIC3017` |

Remove just the row for 20 and run the same command. Read the report
from that run even though the build failed. At 10 and 30, changing
`>` to `>=` preserves both answers. The missing row distinguishes the two rules. Restore it and run the command again.

## Use the right measure

- **Line coverage** tells you which executable lines a check reached.
  A proof or a sample can also supply evidence for a line.
- **Branch coverage** counts the outcomes reached. Here the checks reach both
  prices. A row can reach a branch and then fail its expectation.
- **Outcome evidence** in the generated guide tells you what passed.
  `TRULIC3005` names an outcome that still needs evidence. Test the
  missing path or correct an unreachable condition.
- **Mutation analysis** asks which edits the checks would notice.
  See `trulic guide mutation`. To look for a defect on extra inputs,
  see `trulic guide exploration`.

## What does complexity tell me?

Cyclomatic complexity counts independent paths through a rule.
`Cost` starts at one. The choice between two prices adds one, so
the report gives `complexity="2"`. Removing a row changes the evidence
and leaves that number alone. Here you need a third input to check the
boundary even though two examples cover both prices.

See `docs/guide/complexity.md` to count a compound condition or set a limit.
For coverage reports in CI, see `docs/guide/tooling/README.md`.
