# Set a cyclomatic complexity limit

The shop accepts returns through day 7. On days 8 through 14 it accepts
only sealed boxes. A negative day must never qualify.

```trulic emit
module Shop.ReturnWindow

pure Eligible(days: Integer, sealedBox: Boolean): Boolean {
    if (days < 0 || days > 14) {
        return false
    }
    return days <= 7 || sealedBox

    verify "after a week the box must be sealed" {
        (-1, true) == false
        (0, false) == true
        (7, false) == true
        (8, false) == false
        (14, true) == true
        (15, true) == false
    }
}
```

## Count the decisions

Run `trulic compile --report cobertura=coverage.xml`.
Find the class `Shop.ReturnWindow.Eligible` in the report.
Its `complexity` is **3**.

| Part of this rule | Contribution |
|---|---|
| One path into the function | 1 |
| The `if` statement | 1 |
| The OR operator in its condition | 1 |

The final `return` computes a Boolean value. Its `||` adds no decision
to this count. Changing the answer for a sealed box can still break
the policy. The examples at days 8 and 14 check both answers after day 7.

Count the decisions in the Trulic source. An `if`, a conditional value
with `? :`, a `check` or a `when` guard adds one. Each `&&` or `||` in
the chain that controls such a decision adds one. A `match` adds the
number of arms the compiler keeps minus one. The same calculation applies
to a table of several inputs. Count a called function separately.

## Set a limit for the project

Add `"complexity": { "max": 2 }` to `trulic.json`. Compile again.
`TRULIC3023` warns that `Eligible` exceeds the limit. To make the
warning fail CI, use both entries together.

```json
{
  "complexity": { "max": 2 },
  "diagnostics": { "TRULIC3023": "error" }
}
```

A limit of 3 accepts this function. Without a limit, the build still
measures complexity. The limit applies to each owner separately, including
commands and groups of checks. The report sums the values at the package
and project levels. Compare a limit with the individual class.

See [the coverage reference](../coverage.md) for the report format.

## Decide what to change

First look for independent policies or a condition that repeats.
Split a rule when you can give each part a clear contract. Keep examples
for the boundaries and the order of the checks.

Complexity sets no quota for examples. In this rule, the `if` has two
outcomes. Each comparison in its condition also has two outcomes.
At day −1, the first comparison succeeds and the second never runs.
The report gives six covered outcomes in total. See [code coverage](language/coverage.md)
for what that count establishes and [the JSON guide](json.md) for the data.
