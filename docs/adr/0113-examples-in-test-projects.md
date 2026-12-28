---
status: accepted
date: 2026-12-26
---

# ADR-0113. Generate the examples of a domain library into its test projects

A test of a repository or an endpoint needs a valid order in some state. The rules hold one as an [attached example](../language-reference.md#8-attached-examples), but the DLL of the library does not: an application could start with an order that no transition made (#1762).
Each team then wrote the same value again as JSON for a `DomainRestorer`, and the copy did not follow the rules.

A test project sets `TrulicExamples="true"` on its reference to the domain library. Its own build then generates a typed member for each example, such as `OrderExamples.Paid`.

- **The library does not change.** Debug and release builds, the package and each application stay without examples. The build refuses the attribute in a project that is not a test project.
- **The value comes from the evaluator that runs the `verify` rows.** The generated member restores that value with the public `DomainRestorer`, so the referenced DLL checks it again. The generator needs no private constructor and no second way to construct a value.
- **The members are internal.** A test project cannot pass them on to an application through a reference.
- **The name says example.** `OrderExamples.Paid` is a value that the author states. It is no evidence that `Pay` can make it. Its comment and the generated docs say so.
- **An example that fails a check is an error in the test project.** The library's .NET build judges the examples that hold constants, and `trulic compile` runs the others. One that calls a function can fail here first when a test project builds before `trulic compile` runs. A test must not get a value that the rules refuse.
- **An example that the generator cannot give stays visible.** The generator cannot compute some values, and the test project cannot name a private type. The member of such an example gives an error with the reason when a test uses it. A missing member would look like a wrong name.

## Alternatives

Examples in a debug build of the library make a debug and a release build differ in what an application can call.
A second package of fixtures needs its own version, and can hold values of older rules.
JSON files beside the docs give a test no type and no compiler error after a renamed field.
A test could run the transitions to the state that it needs. That is the better test of the transitions, but a test of a repository then fails when a transition does.

## Limits

The test project reads the `.trulic` files, so it needs a project reference. A package of the library gives no examples.
The evaluator refuses a branch, a lambda and an `extern` function in an example. The JSON that restores the value cannot hold `Some(None)`.
Reopen this decision if a team with only the package needs the examples.
