# Use Trulic

[Check your first shipping rule](getting-started/first-rule.md). Install the CLI, find the price that two examples miss and check the correction.

Run `trulic guide` to list the [language topics](language/README.md) in your CLI.
The [website](https://trulic.io/guide/) opens the stable guides. Select **Development** when available for the guides and download from the same nightly.
The guides on `main` can describe changes since that build.

## Learn Trulic

[Set up a project](getting-started/README.md), [model a domain](modeling.md) or change a rule in a [worked example](worked-examples/README.md).

- **Write a rule** · [Modules](language/modules.md), [types](language/types.md), [aliases](language/aliases.md), [type inference](language/inference.md), [functions](language/functions.md), [rejections](language/rejections.md), [branching](language/branching.md) and [reuse](language/reuse.md)
- **Work with values** · [Collections](language/collections.md), [optional values](language/options.md), [arithmetic](language/arithmetic.md), [rounding](language/rounding.md), [time](language/time.md), [text](language/text.md) and the [standard library](language/stdlib.md)
- **Model changes** · [Updates](language/updates.md), [transitions](language/transitions.md), [state machines](language/machines.md), [events](language/events.md), [transactions](language/transactions.md) and [capabilities](language/capabilities.md)
- **Review a policy** · [Business decisions](language/decisions.md), [requirement links](language/modules.md#trace-the-requirement-across-modules) and [reviews in VS Code](tooling/README.md#review-a-business-decision)
- **Protect data** · [Tags](language/tags.md) and [data governance](language/governance.md)

## Verify Trulic

Start with [what a passing build establishes](language/verification.md). Check [common mistakes](language/traps.md) when a rule and its examples agree.

| I want to… | Start here |
|---|---|
| Investigate a wrong result | [Failed examples](language/failures.md) and [VS Code](tooling/README.md#investigate-a-failed-check-in-vs-code) |
| Try new inputs or replay a failure | [Exploration and fuzzing](language/exploration.md) and [repeatable searches](tooling/README.md#repeat-a-search) |
| Find edits the checks miss | [Mutation testing](language/mutation.md) and [baselines](tooling/README.md#keep-a-mutation-baseline) |
| See which paths the checks reach | [Code coverage](language/coverage.md) and [reports in CI](tooling/README.md#read-coverage-and-complexity-in-ci) |
| Set a limit on paths through a rule | [Cyclomatic complexity](complexity.md) |
| Find the example behind a result | [Evidence](language/evidence.md) and [proof assumptions](tooling/README.md#check-the-assumptions-of-a-proof) |
| Check callers, compare builds or upgrade | [Tooling](tooling/README.md) |
| Review a change to a rule | [Check a policy change](tooling/README.md#check-a-policy-change) and [recheck a discovered limit](tooling/README.md#recheck-a-discovered-limit) |

## Integrate Trulic

- [Check a host against its rules](integration/README.md#158-check-a-host-against-its-rules) and [review a host test](tooling/README.md#review-a-host-test).
- [Choose the checks for each build](configuration.md) and [require reviews in CI](tooling/README.md#require-reviews-in-ci).
- [Call a rule from C#](language/host.md), [validate requests or restore data](integration/README.md) and [implement a library primitive](integration/README.md#implement-a-library-primitive-in-c).
- Follow a requirement in [living documentation](language/documentation.md) or [read its examples from JSON](json.md).

## Reference

Look up [syntax and limits](../language-reference.md), [diagnostic codes](../diagnostic-codes.md), [coverage reports](../coverage.md) and the [documentation schema](../spec/doc-artifact.schema.json).
See the [reference index](../reference/README.md) for other formats and the [generated guide](../generated/README.md) for this workspace.
