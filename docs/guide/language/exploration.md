# Exploration: what can fuzzing find beyond my examples?

A rewards card holds up to 100 stamps. On Tuesdays each stamp earns two
points. The example checks three stamps. What else can the build try?

```trulic emit
module Shop.Rewards

type Stamps: Integer
    check value >= 0 && value <= 100 rejects OutOfRange

    verify "a full card" {
        (-1) rejects Stamps.OutOfRange
        (0) == 0
        (100) == 100
        (101) rejects Stamps.OutOfRange
    }

pure Double(stamps: Stamps): Integer {
    return stamps * 2

    verify "double points" { (3) == 6 }
}
```

## What does fuzzing try?

Trulic calls its input search **exploration**. It generates values from
the parameter types and their checks. Part of the budget goes to
independent draws. Other inputs come from examples, numeric boundaries
and gaps in the evidence. A caller's guard leaves the helper's own
input domain unchanged. A helper can therefore fail on an input that
no example of its caller supplies.

The search runs the original rule. Mutation testing changes a copy of
the rule and asks whether the existing checks notice. See `trulic guide mutation`.

## Find an overflow

Run `trulic compile --explore-rule Shop.Rewards.Double`.
This limits the search to one rule. The build still checks the examples elsewhere in the project.

Change only the parameter of `Double` from `stamps: Stamps` to `stamps: Integer`.
Repeat the command. The example still gives six points. The search now
finds `ArithmeticOverflow` because a large integer can double past the
largest value that fits.

1. Copy the `trulic compile replay` command from the failure. Run it before
   you change the source.
2. Compare the original input with the best input the replay found.
   The search can simplify a case without finding the smallest one.
3. Restore `stamps: Stamps` and run `trulic compile`. The type checks the
   actual limit on a card. Keep its rows for 100 and 101.

A search checks the inputs it tries. Two engines can agree on the wrong
policy. See `trulic guide verification` for claims about all eligible inputs.

A search can run out of inputs or fail to generate a value. Check the
gaps even when the build reports zero failures. For repeatable searches,
project settings and draft examples in VS Code, see `docs/guide/tooling/README.md`.

## Can this state occur?

An arrow to `Open` does not mean that a door can open. A check can wait for
two approvals while each command clears the other. Every row can still pass,
because a row can start from a record that no command gives.

On each build, Trulic takes every command and fact from each legal start and
follows the states that result. The module page lists the states:

- **After 3 steps** shows a shortest history. Read it as a policy question:
  is one approval missing from it?
- **Cannot occur** means that no history enters the state. The build warns
  with `TRULIC3028`. Run `trulic explain TRULIC3028` for the lock and its correction.
- **Not reached** leaves the state open. The line above the table says why,
  such as a rule that reads an amount or a counter without a maximum.

To get a full answer, keep the inputs of the rules small: a `Boolean`, an enum,
a union or a type with few values. A text that the rules only store is no obstacle.

## Explore a history

With the locker example from `trulic guide verification`, run
`trulic compile --explore-rule Shop.Lockers.Locker`.
Select the owner of the transitions. A history costs one input and tries
up to four commands or facts. Inspect **Verification work** on the module
page for skipped steps.

This sample skips commands with capabilities or overloads. It checks events
from a fact without delivering them to other records. For that delivery,
write a history with `given` and `expect`. See `trulic guide transactions`.
