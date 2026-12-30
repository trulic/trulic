# Trulic language guide

Trulic holds the rules of a .NET application: which values are valid, which changes
are allowed, and how a decision follows from its inputs. The rules are in `.trulic`
files, one module in each. Each rule has its examples in a `verify` block. The C#
application calls the generated code, and it keeps the clock, the database and the
network.

```trulic emit
module Shop.Fees

/// The shipping fee. An order of 50.00 or more ships free.
pure ShippingFee(subtotal: Decimal): Decimal {
    return subtotal >= 50.00 ? 0.00 : 4.90

    verify "the threshold" {
        (49.99) == 4.90
        (50.00) == 0.00
    }
}
```

| Command | What it does |
|---|---|
| `trulic init my-rules` | Creates a project with a first module |
| `trulic instructions` | Previews optional project instructions for a coding agent |
| `trulic show NAME --review` | Shows one current rule with its callers, examples, decisions and available evidence. Use `--json` for a tool |
| `trulic map` | Lists declarations and signatures in the current source. See `trulic guide host` for .NET callers |
| `trulic check` | Checks the source and runs only the examples that an edit affects. Finish with `trulic compile` |
| `trulic check --compact` | Shows failures and how to repeat them. Use `--json` for a tool |
| `trulic compile` | Runs the examples, answers the claims, looks for rules that no example pins, and writes the documentation |
| `trulic compare rules Fees.Original Fees.Revised` | Looks for an input where two pure functions give different answers. Agreement on a sample cannot prove equivalence |
| `trulic compare revisions ./before ./after Shop.Fees.ShippingFee` | Replays the same inputs in two project directories. Shows both results and any lost evidence separately |
| `trulic migrate --from 0.4 --to 0.5` | Previews C# edits and questions about alias conversions offline |
| `trulic compile fix` | Applies the automatic fixes and formats the files |
| `trulic explain TRULIC3020` | Explains a diagnostic code |

`dotnet build` generates the C# and runs no example. In a project with a tool
manifest, write `dotnet trulic` for the version that the project pins.

An example in this guide that starts with `module` is complete. Save it as a
`.trulic` file in a project and run `trulic compile`. Each other example is a part of
a module.

## Topics

- `trulic guide modules`: how do two files share a rule?
- `trulic guide types`: which type fits a value?
- `trulic guide functions`: how does a rule compute a result or refuse?
- `trulic guide collections`: what if a lookup finds nothing?
- `trulic guide decisions`: how does a rule choose between cases?
- `trulic guide reuse`: how can two types share a rule?
- `trulic guide transitions`: which state changes are allowed?
- `trulic guide events`: how does a read model follow a payment?
- `trulic guide capabilities`: how does a rule read the clock?
- `trulic guide verification`: what does a passing build establish?
- `trulic guide mutation`: would the checks notice a change?
- `trulic guide tags`: how do I keep a rule out of generated documentation?
- `trulic guide host`: how does C# call a rule?
- `trulic guide traps`: which mistakes are common?
