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
| `trulic decisions list --open` | Lists the business questions that authors have recorded and still need to settle |
| `trulic map` | Lists declarations and signatures in the current source. See `trulic guide host` for .NET callers |
| `trulic check` | Checks the source and runs only the examples that an edit affects. Finish with `trulic compile` |
| `trulic check --compact` | Shows failures and how to repeat them. Use `--json` for a tool |
| `trulic compile --report cobertura=coverage.xml` | Writes source coverage and cyclomatic complexity. See `trulic guide coverage` |
| `trulic compile` | Runs the examples, answers the claims, looks for rules that no example pins, and writes the documentation |
| `trulic compare rules Fees.Original Fees.Revised` | Looks for an input where two pure functions give different answers. Agreement on a sample cannot prove equivalence |
| `trulic compare revisions ./before ./after Shop.Fees.ShippingFee` | Replays the same inputs in two project directories. Shows both results and any lost evidence separately |
| `trulic compare policy ./before ./after Shop.Discount --policy ./request` | Checks the requested result and which other inputs must keep their answers |
| `trulic compare limits ./before ./after Shop.Fees.ShippingFee` | Rechecks the limits that Trulic proved on the earlier rule |
| `trulic discover` | Lists limits on numeric results that hold in the current code and that no claim states |
| `trulic migrate --from 0.4 --to 0.5` | Previews C# edits and questions about alias conversions offline |
| `trulic compile fix` | Applies the automatic fixes and formats the files |
| `trulic explain TRULIC3020` | Explains a diagnostic code |

`dotnet build` generates the C# and runs no example. In a project with a tool
manifest, write `dotnet trulic` for the version that the project pins.

An example in this guide that starts with `module` is complete. Save it as a
`.trulic` file in a project and run `trulic compile`. Each other example is a part of
a module.

For project settings, reports and editor workflows, see `docs/guide/README.md`
in the source for your CLI version.

## Topics

- `trulic guide modules`: how do two files share a rule?
- `trulic guide types`: which type fits a value?
- `trulic guide aliases`: when can I pass one number as another type?
- `trulic guide inference`: when do I need to name the type?
- `trulic guide functions`: how does a rule compute a result or refuse?
- `trulic guide rejections`: how can a caller handle one refusal and pass on another?
- `trulic guide arithmetic`: when should I round a share?
- `trulic guide rounding`: how much cash changes hands at a tie?
- `trulic guide collections`: what if a lookup finds nothing?
- `trulic guide options`: how do I tell a missing name from a request to clear it?
- `trulic guide branching`: how does a rule choose between cases?
- `trulic guide updates`: how do I change one item in a record?
- `trulic guide reuse`: how can two types share a rule? How do I count every package in a tree?
- `trulic guide transitions`: which state changes are allowed?
- `trulic guide machines`: how does a record add checks to a lifecycle?
- `trulic guide events`: how does a read model follow a payment?
- `trulic guide transactions`: how does one payment change the right order?
- `trulic guide capabilities`: how does a rule read the clock?
- `trulic guide time`: when does a monthly renewal fall due?
- `trulic guide text`: which name comes first?
- `trulic guide stdlib`: how do I read a binary label?
- `trulic guide verification`: what does a passing build establish?
- `trulic guide failures`: where did the answer go wrong?
- `trulic guide exploration`: what can fuzzing find beyond my examples?
- `trulic guide decisions`: how do I turn a question into an approved example?
- `trulic guide mutation`: would the checks notice a mutation?
- `trulic guide coverage`: why can a fully covered rule fail the build?
- `trulic guide evidence`: did the gate open or did someone just try the ticket?
- `trulic guide documentation`: how do I find the rule behind a requirement?
- `trulic guide tags`: how do I keep a rule out of generated documentation?
- `trulic guide governance`: which values can appear on a public badge?
- `trulic guide host`: how does C# call a rule?
- `trulic guide traps`: which mistakes are common?
