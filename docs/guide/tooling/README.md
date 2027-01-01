# Check and change rules

- [Investigate a failed check in VS Code](#investigate-a-failed-check-in-vs-code)
- [Read coverage and complexity in CI](#read-coverage-and-complexity-in-ci)
- [Keep a mutation baseline](#keep-a-mutation-baseline)
- [Read JSON documentation in a tool](#read-json-documentation-in-a-tool)
- [Check the assumptions of a proof](#check-the-assumptions-of-a-proof)
- [Checked proof artifacts](#checked-proof-artifacts)
- [Check extra inputs for one rule](#check-extra-inputs-for-one-rule)
- [Explore beyond a proven claim](#explore-beyond-a-proven-claim)
- [Upgrade from 0.4 to 0.5](#upgrade-from-04-to-05)
- [Inspect one rule before an edit](#inspect-one-rule-before-an-edit)
- [Check business decisions](#check-business-decisions)
- [Review a business decision in VS Code](#review-a-business-decision)
- [Trace calls from a .NET application](#trace-calls-from-a-net-application)
- [Review a host test](#review-a-host-test)
- [Compare two rules](#compare-two-rules)
- [Compare two revisions](#compare-two-revisions)
- [Check a policy change](#check-a-policy-change)
- [Find limits that no claim states](#find-limits-that-no-claim-states)
- [Recheck a discovered limit](#recheck-a-discovered-limit)
- [Compare the evidence of two builds](#compare-the-evidence-of-two-builds)
- [16. Authoring & Refactoring](#16-authoring--refactoring)

## Investigate a failed check in VS Code

Start with the [balance example](../language/failures.md). Change the expected
amount, save and run `trulic compile`. The failure shows the inputs and the
value of `shortfall`. Hover over the row. Select **Show expected/actual diff**
to compare the two values when both are available.

If the label above a rule says `1 refused`, the verifier gave no verdict on that claim.
In `verified · 1 refused`, other checks passed. Select the label to see
the [result of each check](../language/verification.md).

For a rule whose examples pass, select the mutation status above the function.
The Trulic output channel shows the verification details. The live mutation check uses
only the rows. A build also checks claims and can establish
that an edit makes no difference. Confirm the result with `trulic compile`.

| Finding | What to try |
|---|---|
| A comparison lacks an example on its boundary | Use **Add boundary rows** where the parameter type defines an increment. Supply the expected results for the limit and its neighbors. |
| A change survives (`TRULIC3017`) | Inspect the [changed rule](../language/mutation.md). Draft a row for the distinguishing input and ask the policy owner for the expected answer. |
| No input reaches a branch (`TRULIC3022`) | Inspect the earlier conditions. If they express the policy, use **Remove dead outcome** when available. Edit a wrong condition before you remove a branch. |
| No history enters a state (`TRULIC3028`) | Ask whether the state must occur. Correct the update, guard or check that keeps it out, or remove the state. See [Can this state occur?](../language/exploration.md#can-this-state-occur) |
| The current examples leave a question open | Place the cursor in the rule and run **Trulic: Explore Current Rule**. Confirm a failure in a build. |

Run `trulic check` for quick feedback on the affected examples.
Finish with `trulic compile`. Recheck the original failure and any claims
that the earlier build skipped.

## Read coverage and complexity in CI

Run `trulic compile --report cobertura=coverage/trulic.xml`.
Keep the command's exit code. Upload the report even on a failed build
if this run wrote it. Inspect the number of measured lines before the
percentage. Check the class for the rule that changed.

- [Code coverage](../language/coverage.md) shows why a rule can reach both prices
  and still miss an edit at 20 kg.
- [Cyclomatic complexity](../complexity.md) shows why a rule with a
  complexity of three can have six outcomes. Set `complexity.max` for an
  advisory ceiling. Raise `TRULIC3023` to an error for a mandatory limit.
- [Mutation testing](../language/mutation.md) identifies which edits the checks
  missed. [Exploration](../language/exploration.md) tries extra inputs on the
  original rule. Both can find gaps after you reach full branch coverage.

Check `lines-valid` and `branches-valid` with the rates. A file with zero
measured lines can report `line-rate="1"`. A rule with no decisions can
have no branches. In the parcel example, `condition-coverage="100% (2/2)"`
means that the checks reached both prices.

Look for `proven="true"` or `sampled="true"` on lines that only claims cover.
A line with `unverified="true"` has only an unverified row. Keep the original
report when another tool drops these details. Measure C# with your .NET
coverage tools. For a combined report, see [coverage pipelines](../../coverage.md#feeding-an-existing-coverage-pipeline).

## Keep a mutation baseline

Run `trulic compile --update-baseline` after a successful change. Commit
`mutation-baseline.json` with the rules. A later build can reuse a current,
complete measurement. A change to a caller, a named example, verification
rows or the toolchain can require a new measurement. A baseline cannot
excuse a survivor.

Exploration plans its search from the baseline at the start of the build.
After a baseline change, compile again before you publish documentation.
In the [parcel example](../language/mutation.md), check the link to the
20 kg row under **Mutation**. A tool can read that link from `caughtBy`.

## Read JSON documentation in a tool

Run the [dispatch example](../json.md) to read a requirement and
the examples that support it. Use the [artifact schema](../../spec/doc-artifact.schema.json)
for the toolchain that built the file. Check [schema changes](../../spec/doc-artifact.CHANGELOG.md)
before you upgrade. Reject a version your tool cannot read.

| Question | Where to look |
|---|---|
| Did this build pass? | The exit code and `build.outcome` |
| Which source did it use? | `revision.sourceDigest` and `revision.toolchain` |
| Did the executable rules change? | `revision.logicDigest`. Examples, comments and business decisions can change while this stays the same. |
| Which requirement has a failed example? | `requirements[].fulfilledBy[]` and the named block under the module's function |
| Which declarations exceed our complexity limit? | Each module's `outcomeOwners[]`, with `target` and `cc` |

Archive the artifact outside the generated folder. Use [the comparison command](#compare-the-evidence-of-two-builds)
before you replace a previous baseline. Treat a withheld example as protected data.
The [disclosure rules](../../language-reference.md#96-generated-documentation-governance-406)
also apply to JSON.

## Check the assumptions of a proof

Use the [discount module](../language/verification.md). Add
`"collectProofEvidence": true` under `verify` in `trulic.json`.
Run `trulic compile -v`. Find `never above the price` in the output.
Trulic asks the solver which assumptions it used for each obligation.

`TRULIC3018` can name an assumption absent from one proof. Check the
other obligations before you remove it. Different proofs can use
different assumptions. A proof only covers inputs that meet its filter.
If no inputs qualify, check the types, filter and rule together (`TRULIC3025`).

## Checked proof artifacts

Run `trulic compile --report proofs=proofs` for the canonical SMT query,
its Z3 proof log and the check result. Keep the export outside `docs/generated/`.

1. Open `proofs/trulic-proofs/current.json`. Match `buildId` to the ID that the
   command prints and `sourceDigest` to the guide's revision. Without a match,
   use no proof for this build.
2. Check `buildStatus`. A failed build can still prove a different claim.
   A sampled, skipped, refused, failed or unverified claim has no artifact.
3. For each artifact, open `<buildId>/<artifact.directory>/` beside the
   manifest. Check the three files against `artifact.sha256`. Treat all
   unlisted files as historical or incomplete.

The [manifest schema](../../spec/proof-manifest.schema.json) describes the fields.
A request with no eligible proof fails and still lists the outcomes.
The export bypasses the proof cache. Z3 checks its own log for the primary
query only. [ADR-0035](../../adr/0035-opt-in-z3-proof-artifacts.md) explains the
assumptions, the separate defect-freedom check and the limits of this evidence.

## Check extra inputs for one rule

By default, `trulic compile` tries up to 1,000 extra inputs per project with the evaluator.
Run this command from the repository root to focus the search on the parcel fee and compare both engines.

```sh
trulic compile --explore-rule Examples.MutationStrengthened.ParcelFee --explore-budget 50 --explore-engines both
```

The search builds orders, texts, dates and a `Moment` from the [types of the rule](../../language-reference.md#input-values).
When a check relates several fields of a shape, the search starts from the records in the rows of the rule. Add an `example` to the shape if no row holds one.

The two engines can agree on a wrong fee. Keep an example for the exact threshold or a claim that states the expected price.
To run the same search on every build, set `verify.explore` in the project’s `trulic.json`.

```json
{
  "verify": {
    "explore": { "rule": "Examples.MutationStrengthened.ParcelFee", "budget": 50, "engines": "both" }
  }
}
```

If the build prints a `trulic compile replay` command, run it before you edit the rule.
Compare the original input with the smallest case the search found.
Write the expected answer from the business rule. The observed answer can contain the defect.
See [Replay a failure](../../language-reference.md#6102-replay-a-failure) for the possible results.

A build without a failure can still leave a rule unchecked. The front page of the guide names the rules that the build checked least.
Start with its first row and do its next step. See [Read the guide](../../language-reference.md#read-the-guide) for the order.

### Repeat a search

Run `trulic compile --explore --explore-seed 42 --explore-budget 100 --explore-claims on`.
Options override individual `verify.explore` settings. Use `-v` to see how
the build divides the budget. A gap can mean that the search ran out of
inputs or could not generate a value.

- Keep the project, mutation baseline, settings and toolchain fixed to
  repeat a seed. Keep the replay file for a specific failure.
- Use `--explore-claims off` to skip extra inputs for assertions.
  The build still checks the claims themselves.
- Use `--no-explore` alone to skip exploration for one build.
  The build still checks examples and mutations.

See [project settings](../configuration.md) for a project that compares
both engines and [exploration controls](../../language-reference.md#6101-explore-extra-inputs) for the full list.

### Turn an editor suggestion into a row

In VS Code, run **Trulic: Explore Current Rule** with the cursor in a rule.
After a build, hover over the rule. The report in `.trulic/exploration.json`
lists confirmed failures first.
Choose **Add draft** for an input that exercises a missed case. Supply the expected
answer in place of `___` and run `trulic compile` again. Changing the source or
its imports can invalidate the saved report.

If the project sets `verify.explore`, **Local evaluator** marks observations
from the current edit. Confirm them with a build. See [Exploration](../language/exploration.md)
for a reproducible overflow and a search through transition histories.

## Explore beyond a proven claim

Trulic proves that [`Abs`](https://github.com/trulic/trulic/blob/76a423806fe42e780b3ff0506f0c9290182678df/examples/PropertyVerification.trulic#L66-L81) returns every non-negative integer unchanged.
The example for `-5` also passes. What happens at the smallest integer?

Copy that version of `PropertyVerification.trulic` into an empty project. Run these commands there. Expect the second build to fail.

```sh
trulic compile --no-explore
trulic compile
```

The build reports overflows in `Double` and `Abs`. Run both replay commands. The replay for `Abs` confirms an overflow at `-9223372036854775808`.
The positive result exceeds the largest `Integer`. The proof still holds because its `where n >= 0` filter excludes this input.
The [current example](../../../examples/PropertyVerification.trulic) rejects that input with `IntegerError.ResultOutOfRange` before it changes the sign.
Run the same two commands on the current example. Both builds pass.

Exploration found [overflows in five rules](https://github.com/trulic/trulic/issues/2067) that passed their examples and claims.

## Upgrade from 0.4 to 0.5

**Keep the 0.4 results.** Build and test the application with the old packages.
Include `"json"` in `docs.formats` and run the 0.4 CLI's `compile` command.
For a workspace, compile at the root. After a successful build, copy `docs/generated/docs.json` to `accepted/docs.json` outside the generated folder.
Keep the old source and settings too.

**Preview with 0.5.** Leave the project on 0.4. [Install the new CLI separately](../getting-started/README.md#standalone-cli).
Run `dotnet tool install Trulic.Cli --tool-path ./tools --version 0.5.0` from the parent of the project folder.
Call that executable directly. In a project that still pins 0.4, `dotnet trulic` runs the old CLI.

Run the preview in the Trulic project. For a workspace, repeat it in each member.
This example assumes the CLI is in `../tools` and the C# application is in `../Host`. Omit `--host ../Host` for callers inside the project.

```sh
../tools/trulic --version
../tools/trulic migrate --from 0.4 --to 0.5 --host ../Host
```

If the preview cannot parse or resolve the Trulic source, run `../tools/trulic check --errors-only` in the same folder.
Correct the source and preview again. For example, replace the date `"12/31/2025"` with `"2025-12-31"`.

The preview works offline and writes nothing. It lists C# locations and the related Trulic declarations, type references and calls.
The scan covers two C# changes.

| In 0.4 | In 0.5 | Action |
|---|---|---|
| A union with type cases such as `union Input(Request, Integer)` has a JSON converter called `InputWireForm`. | Its name is `__Trulic5InputWireForm`. | The CLI can rename a direct call such as `new global::Shop.Refunds.InputWireForm()` when both names resolve to the generated types. Review short names and other references. |
| C# accepts `ElapsedDays days = 30L`. | [Entry into an alias requires an explicit conversion](../../adr/0109-an-alias-is-entered-by-a-cast-in-csharp.md). | Decide how to handle invalid input. Use `ElapsedDays.Create(value)` to handle rejection. A cast can throw. |

A comparison can still compile and give a different result. In 0.4, `days == -1L` can put the number into `ElapsedDays` and throw.
In 0.5, C# can compare the underlying numbers without that check. Decide whether the application must reject the input first.

Review the proposed edits. If the preview offers a token, repeat the same command with `--apply` and that token to accept the edits.
If an input changes, preview again. The CLI leaves questions open and preserves examples, baselines, package versions and layout.
A new preview after the edit can still show questions.

The scan reads UTF-8 C# files under the project and host folders. It skips hidden folders, folder links, `bin`, `obj` and `node_modules`.
It uses the available source and the generated API. It does not evaluate MSBuild, restore dependencies or run the application.
External types, conditional code and project-specific imports can leave calls unresolved or invisible.
The CLI warns about unresolved names. One unresolved type can also hide calls in other files.
The scan cannot see inactive branches or model every overload.
Use one host at a time. Review the diff before you update the packages.

Exit 0 means the preview or edit succeeded. Exit 1 indicates source errors, an unsupported release pair, an expired preview or a scan or write failure.

**Update the project.** Resolve the questions. Set the CLI version in each `.config/dotnet-tools.json` and all Trulic package references to the same 0.5 version.
For a standalone library, use the [generator and runtime references](../integration/README.md#156-release-a-domain-library-as-a-package) that a new library uses.
Run `dotnet tool restore` beside each manifest. For a local feed, [supply it to both restores](../getting-started/README.md#local-feed).
Check `dotnet trulic --version`, rebuild the application and run its tests. Update the CLI that CI and the editor use too.

**Check the rules.** Run `dotnet trulic compile` in the project. For a workspace, use the 0.5 executable at the root.
Check these changes even when the preview finds no edits.

- [Exploration](#explore-beyond-a-proven-claim) now runs by default. The 0.4 starter passes its example for `Double(3)`, but doubling a large `Integer` can overflow.
  Follow the replay command in the report. The 0.5 starter uses `Rational`. Choose the range and type your rule requires.
- Use [ISO dates and times](../../language-reference.md#31-primitives) in source and at the application boundary.
  Check stored keys and snapshots that use [`.Text`](../../language-reference.md#312-string-semantics) for nested values.
- Split expressions that exceed the [nesting limit](../../language-reference.md#24-nesting-limit). Replace [forbidden text characters](../../language-reference.md#311-literals) in strings with escapes.
- Review the guide before you share it. [Source listings and links](../getting-started/README.md#what-a-build-writes-and-what-it-overwrites) now require an explicit choice.
  Formulas, checks and examples can still reveal a rule. Check [schema changes](../../spec/doc-artifact.CHANGELOG.md) if a tool reads `docs.json`.

**Compare the results.** After a successful build, run `dotnet trulic compare accepted/docs.json docs/generated/docs.json` beside the updated manifest.
For a workspace without a root manifest, use the same 0.5 executable at the root.
Review [lost evidence, changed behavior and unmatched claims](#compare-the-evidence-of-two-builds) before you accept a new baseline.
The 0.4 file lacks dependency information. If the comparison cannot match claims, compile the old source separately with 0.5 and compare again.
If that build fails, keep the original evidence and review the differences by hand.

## Inspect one rule before an edit

In the [Orders example](../../../examples/Orders.trulic), checkout can pay a draft order.
To see the check on the amount and the rejections, run these commands from the workspace root.

```sh
trulic show Commerce.Orders.Order.Pay
trulic show Commerce.Orders.Order.Pay --review --json
```

Use a module name for its signatures and select a declaration for its evidence. Use a short name such as `Pay` when only one declaration matches.
For an ambiguous name, copy one of the selectors in the error. Quote a selector with parentheses, such as `'transition:Shop.Light.Go(Integer)'`.

| Option | What to look for |
|---|---|
| `--callers` | Direct calls in Trulic, separate from verification examples. Add the [application options](#trace-calls-from-a-net-application) to see possible .NET paths. |
| `--examples` | Authored examples and `forall` claims, with results when available. |
| `--obligations` | Required examples or routes and measured gaps in the evidence. |
| `--mutation` | How many changes the examples and other checks caught. |
| `--review` | All four views, linked decisions, open questions, reviews and approved expectations. |
| `--json` | Version 1 of the selected view, with the exact target and revision. |

The contract and authored examples come from the current source. A generated question asks the author to decide.
Its observed result describes the current rule. Only an author can state the expected result.
The guide can withhold protected details.

`show` runs no checks and writes no files. The default build produces Markdown.
For results and review status, add `"json"` to `docs.formats` in `trulic.json` and run `trulic compile`.
The command checks the guide against the source, settings, implementations, toolchain, disclosure, review records and cited files.
A change can leave all the evidence in a workspace stale. A link also needs the matching page and the exact anchor.

## Check business decisions

Start with [Business decisions](../language/decisions.md) to turn a generated question into an approved example.
Use these commands from the project root to find work that remains.

| Command | What to do next |
|---|---|
| `trulic decisions list --open` | Ask the owner for the answer to a recorded question. |
| `trulic decisions list --needs-review` | Compare each rule or example with the settled answer. |
| `trulic decisions list --unconfirmed` | Restore the missing evidence or correct the failed example. |
| `trulic decisions check` | Check the decisions without an update to the reviews or generated documentation. |

For a sampled claim, read the scope and sample count. Add `--accept-sampled`
to the confirmation only when you accept that level of evidence.
See [Business decisions](../language/decisions.md) for the marker on a row,
a block or a whole claim.

If a reviewed target disappears, check the pending changes in `trulic decisions list`.
Restore an accidental deletion. For an intentional removal, use the pending selector with
[`trulic decisions acknowledge`](../../language-reference.md#record-a-review) and give a reason.

### Require reviews in CI

By default, a lost approval gives a warning. To require current reviews for settled
decisions, merge these entries into the project's `trulic.json`.

```json
{
  "diagnostics": {
    "TRULIC4028": "error",
    "TRULIC4029": "error",
    "TRULIC4031": "error"
  }
}
```

Run `trulic decisions check` in CI. A missing or stale review, unconfirmed
evidence or a lost example approval now gives a nonzero exit code.
Keep only `TRULIC4031` if the policy covers lost approvals alone.
Add `"TRULIC4026": "error"` if an open question must also stop the build.

Try the [overpayment example](../language/decisions.md) before and after review.
The command checks the current evidence and never writes an approval.
Keep `trulic compile` as the full project check.

## Trace calls from a .NET application

Run `trulic map` in the domain project or workspace to list declarations and signatures from the current source.
The command needs no build and writes no files.

To see which discount checkout can call, select the managed application and the domain library from its output folder.
For example, with a Release build of `Checkout`, `Domain` and `Shop.Tests`, run:

```sh
trulic map --app Checkout.dll --assembly Domain.dll \
  --test Shop.Tests.dll --test-entry DiscountTests.Premium
```

- The production search starts at the executable entry point. Add a method with `--entry Shop.Checkout.Buy` for a library or a framework callback.
- Repeat `--assembly` for each helper library. Only the files you select participate. Use one file per assembly identity.
- The test search can also reach the production assemblies. Give each test assembly a `--test-entry`. A test runner can supply an empty `Main`, so the search starts only at the tests you name. Use a signature such as `'Shop.Checkout.Buy(System.Int64)'` to select an overload.
- Read one shortest path per rule in each search. A check such as `CanPay` has a separate path. The count of verification examples comes from the source.
- Use `--json` for version 1 of the report. It names each assembly and its digest, the roots, the rule revision and the exact target.
  The application revision covers all selected production assemblies. A test file has no effect on it.

A path is possible. Only an observation can tell you which branch ran.
`noPathFound` covers direct calls in the selected code. The search includes initializers and possible callbacks from method references. For an instance entry point, it includes each constructor of the type. Another consumer can call a library.
The search leaves framework and Trulic runtime internals outside its scope.
It reports `unknown` when it lacks a root or cannot resolve a path through dispatch, reflection or a missing assembly.
A known path stays visible even when another call is unknown.

Use a production domain library from the same source, settings, `impl` files and toolchain.
A comment edit can invalidate that match. An older library without method metadata or an `in-host` build gives no confirmed path.
The report is advisory. Run `trulic compile` to verify the rules.

## Review a host test

Checkout refuses an underpayment but saves the order as paid. A retry for the full price would hide the wrong save.
[Export the test](../integration/README.md#export-a-host-test) and inspect the first difference from the domain project or workspace.

```sh
trulic map --app Checkout.dll --assembly Domain.dll --host-report checkout.json
trulic show Commerce.Orders.Order.Pay --app Checkout.dll --assembly Domain.dll --host-report checkout.json
```

Use the binaries from the test. Repeat `--assembly` for helpers and `--host-report` for separate reports.
Use only reports from tests you trust. The test author selects the binaries and the rule to compare.
A possible path under Production or Tests says nothing about which steps ran.

`map` shows all cases. `show` keeps the full case for a selected command, type or module.
For example, the payment case can show this excerpt:

```text
  Case 1 — differs
    1. transition:Commerce.Orders.Order.Pay — differs
      First difference — Status
      Compared — answers, rejection details, Id, Total, Status (case only), events
      Ignored — DueAt
      Guide — docs/generated/Commerce.Orders.md#/entities/Order/command/Pay
    2. transition:Commerce.Orders.Order.Pay — not run
```

`agrees` covers only the parts that the step compared. A case stops at its first difference.
A failed reset, call or read gives no verdict. Later steps in that case did not run.
For a link, [build the matching guide](#inspect-one-rule-before-an-edit) with JSON and Markdown or HTML.

Use `--json` to read `host.observations.reports` in file order.
Each report identifies the test, application revision and domain binary when available.
The report status describes the match. Read the separate case and step results for the comparison.

| Status | What to check |
|---|---|
| `current` | Read each step, the fields it compared or ignored and the first difference. |
| `absent` | Supply a report file that includes the selected rule. |
| `unavailable` | Export a readable report with a supported version. |
| `staleApplication` | Select the same set of application, domain and helper binaries. |
| `staleRule` | Check the domain library against the current source, settings, implementations and toolchain. |
| `unresolved` | Use a generated command. A custom step or a command without production metadata has no confirmed target. |

A step with `match: "unresolved"` keeps its test result but has no rule or guide link.
A missing or invalid guide page removes the link. The comparison stays visible.

Neither command runs a test or changes the guide. The exit code reports command errors.
The test runner reports failures. A host test cannot prove a rule or establish production use.

## Compare two rules

Two proposals charge the same fee at 99 and 101 units. Which fee should apply at exactly 100?

```trulic emit
module Fees

pure Original(units: Integer): Integer {
    return units >= 100 ? 10 : 5

    verify "higher fee from 100" {
        (99) == 5
        (100) == 10
    }
}

pure Revised(units: Integer): Integer {
    return units > 100 ? 10 : 5

    verify "higher fee after 100" {
        (100) == 5
        (101) == 10
    }
}
```

Save the module in a project and run `trulic compare rules Fees.Original Fees.Revised`.
The command exits with 1 and shows the case to take to the policy owner.

```text
Difference confirmed by replay.
Input: units = 100
Fees.Original returns 10
Fees.Revised returns 5
What should the rule do for this input?
```

Ask the owner for the expected answer before you change a `verify` row.
The [comparison](../../language-reference.md#6106-compare-two-rules) can also find a difference when neither rule has an example at the boundary.

## Compare two revisions

Does a payment of 20.01 settle an order for 20.00?
Put a copy of [Orders](../../../examples/Orders.trulic) in each of two projects.
In the candidate, replace `amount == Total` with `amount >= Total`.

```sh
trulic compare revisions ./baseline ./candidate Commerce.Orders.Order.Pay
```

The command tries 20.01 on the same draft in both projects.
The baseline rejects the payment with `InvalidPayment`. The candidate returns the order with status `Paid`.
The command exits with 1. Neither project needs an example for 20.01.

To include evidence, enable `json` in `docs.formats` and run `trulic compile` in each project first.
If the candidate drops an example, the comparison still tries the baseline input.
A lost example can leave every replay in agreement. Use the [evidence command](#compare-the-evidence-of-two-builds) to fail a build on that loss.

Add `--json` to get the same observations for a tool.
Check the [replay limits and exit codes](../../language-reference.md#6107-compare-two-revisions) before you use the result in CI.

## Check a policy change

Raise the discount from 10% to 15% for active premium members.
Suspended members keep their rate. Expired memberships must still give the same rejection, including the number of days.

Create three directories called `baseline`, `candidate` and `request`. Put `{}` in a `trulic.json` in each.
Save this rule as `baseline/Shop.trulic`.

```trulic emit
module Shop
error Refusal { Expired(Days: Integer) }
pure Discount(premium: Boolean, suspended: Boolean, expired: Boolean): Integer rejects Refusal
    check !expired rejects Refusal.Expired(30)
{
    return premium && !suspended ? 10 : 0
    verify "rates" {
        (premium: true, suspended: false, expired: false) == 10
        (premium: true, suspended: true, expired: false) == 0
        (premium: false, suspended: false, expired: false) == 0
        (premium: true, suspended: false, expired: true) rejects Refusal.Expired(30)
    }
}
```

Copy the file to `candidate/Shop.trulic`. Change 10 to 15 in the rule and its example.
Save the reviewer's policy as `request/Request.trulic`. The inputs match by name, so their order can differ.

```trulic emit
module Request
pure Required(expired: Boolean, premium: Boolean, suspended: Boolean): Boolean {
    return premium && !expired && !suspended
    verify "who qualifies" {
        (premium: true, suspended: false, expired: false) == true
        (premium: true, suspended: true, expired: false) == false
        (premium: true, suspended: false, expired: true) == false
        (premium: false, suspended: false, expired: false) == false
    }
}
pure Expected(suspended: Boolean, premium: Boolean, expired: Boolean): Integer {
    return Required(expired, premium, suspended) ? 15 : 0
    verify "the requested rate" {
        (premium: true, suspended: false, expired: false) == 15
        (premium: true, suspended: true, expired: false) == 0
    }
}
```

Run `trulic compile` in each project. From the parent directory, run the check.

```sh
trulic compare policy ./baseline ./candidate Shop.Discount --policy ./request
```

The check covers all eight inputs. One result changes. The command exits with 0.
Put 10 back in the candidate. Both projects agree, but the policy check exits with 1 and shows this case.

```text
Required, expected 15 — violation
  expired = false, premium = true, suspended = false
  Baseline returns 10
  Candidate returns 10
```

A new 5% discount for standard members also fails.
To allow any successful result for a group, add a Boolean function called `Permitted` to the request.
Use it only if **every** successful result is acceptable. A change from a returned `Denied` to a returned `Approved` would qualify.
A rejection must still match in full. [Check the precedence and evidence limits](../../language-reference.md#6109-check-a-change).

## Find limits that no claim states

This rule charges 490 cents below 5,000 cents. Did anyone decide that postage never costs more?

```trulic emit
module Postage

pure Fee(total: Integer): Integer {
    return total >= 5000 ? 0 : 490

    verify "free from 5000" {
        (4999) == 490
        (5000) == 0
    }
}
```

`trulic compile -v` lists the limits that the current rule keeps.

```text
Discovered Postage.Fee: every result is at most 490, proven and checked on 200 inputs.
Discovered Postage.Fee: every result is at least 0, proven and checked on 200 inputs.
```

The guide shows them as **Discovered limits**. They describe the code. If a later edit charges 590 in the rule and its example, the build passes and the guide shows the new limit.
Ask the policy owner which limits the policy requires. Write each one as a claim, such as `verify "at most 490" forall (total) { (total) <= 490 }`.
The build then lists only the lower limit, and an edit that charges 590 fails.

Run `trulic discover Postage.Fee` to also compare the fee with its inputs and with zero.
The command changes nothing and shows an input for each limit that does not hold.
See [Discover limits](../../language-reference.md#6108-discover-limits) for the rules it covers and how to turn the search off.

## Recheck a discovered limit

Put the original `Postage` module above in a baseline project. Copy it to a candidate project.
Change 490 to 590 in both the rule and the example. Leave out the optional claim.

```sh
trulic compare limits ./baseline ./candidate Postage.Fee
```

The command checks the old ceiling of 490. It shows the same subtotal in both projects, with fees of 490 and 590.
It exits with 1. Decide whether the higher fee was intentional.
Add `--json` to either [change check](../../language-reference.md#6109-check-a-change) for a tool.

## Compare the evidence of two builds

A build can pass with less evidence than before. In this rule for a shipping fee, the threshold moved to an imported function:

```diff
 pure Fee(kg: Integer): Integer {
-    return kg > 20 ? 12 : 5
+    return kg > Limit() ? 12 : 5

     verify "price" forall (kg) { (kg) == (kg <= 20 ? 5 : 12) }
 }
```

Add `"json"` to `docs.formats`, and keep the `docs.json` of a build that you accept. Compare a later build with it:

```sh
trulic compare accepted/docs.json docs/generated/docs.json
```

```text
Lost evidence (1)

  Shipping.Rates.Fee "price" forall (kg: Integer): (kg) == (kg <= 20 ? 5 : 12)
    Proven before, sampled on 200 inputs now. Held on 200 sampled case(s); Z3 refused to prove it: call to `Limit` reaches a function whose body is not visible in this module.
    The rule of Fee changed too.
    old: accepted/Shipping.Rates.md#/functions/Fee/forall/1  line 13
    new: docs/generated/Shipping.Rates.md#/functions/Fee/forall/1  line 15

Rules that changed: Shipping.Rates.Fee
1 lost, 0 changed, 0 unmatched. 3 claims kept their evidence, and 1 is new.
```

The report has three groups:

- **Lost evidence**: a claim that is gone, covers fewer inputs or has a weaker result; an outcome without its example; a new assumption; a mutation that no claim finds now.
- **Changed behavior**: the rule changed, and its claims expect another result for the same inputs.
- **Unmatched claims**: claims whose inputs have no known relation, or whose new expectation says less. The command does not guess.

A claim can change below its text. When a constant in the check of an alias changes, a law over that alias is about other values. The report names the constant, also when it belongs to a referenced project.

The command exits with 1 for lost evidence or an unmatched claim. When you accept the change, replace the kept file.
[ADR-0111](../../adr/0111-compare-evidence-by-the-claim.md) gives the reasons.

## 16. Authoring & Refactoring

The Trulic LSP (VS Code extension, or any LSP client) ships a refactoring suite built on a workspace-wide symbol graph. Every operation is all-or-nothing: when an edit cannot be applied safely it is refused with a `TRULIC5xxx` diagnostic naming the reason — never partially applied.

### Find All References

On a [business decision](../../language-reference.md#226-business-decisions), use **Go to Definition** on the name or number to read the record.
Use **Find All References** on the record to see each target and citation. The Trulic References view lists them in separate groups.
The editor omits protected decisions and citations from protected records. It refuses a rename that would need a hidden reference.

References also work on types, functions, constants, fields, union variants, tags, modules, examples, and `fulfills` spec IDs. Each reference carries a usage kind (type position, value position, in pattern, in with-expression, in verify block, import, tag application). In VS Code, *Trulic: Find All References* populates the **Trulic References** view grouped by usage kind; `fulfills` IDs group every declaration that fulfills a given spec.

### Rename

Renaming rewrites the definition and every reference across all modules in the workspace, including imports, patterns, and with-expressions. Renaming a module also renames its `.trulic` file (when the file follows the last-segment naming convention and the client supports file operations). Applied renames append to `.trulic/renames.json` (see `docs/spec/rename-manifest.schema.json`) so external tooling can follow.

**Rename** on a decision changes the definition, every target and each citation in the project, even in a module without an import.
A module rename updates the qualifiers in these references and keeps any prefix that comes from folders.
Fix syntax errors in the project before you rename a module. A number can replace a name only for one target with no qualified references.
Rename and extraction refuse a name that an unresolved decision reference already uses.

Rename refuses, with the offending name and location:

| Refusal | Code |
|---|---|
| Built-in types and intrinsics | `TRULIC5001` |
| Symbols defined outside the workspace root (stdlib, vendored libraries) | `TRULIC5002` |
| `fulfills` spec IDs (owned by external systems) | `TRULIC5003` |
| The new name collides with a visible declaration, or with a name that a transition binds or reads, for that transition's parameter. A name in a module would mean something else after the rename, such as a constant that a field then hides | `TRULIC5004` |
| The new name violates Trulic naming conventions | `TRULIC5005` |
| The symbol has more than one declaration with the same name (duplicate declarations, or same-named bindings in sibling scopes), or is a union transition's parameter that a decorating clause reads for several overloads | `TRULIC5010` |

### Move

Moving a top-level declaration to another module cuts its full span (doc comments, tags, nested examples and verifies) and inserts it into the target, adjusting imports everywhere: the target gains imports for the declaration's dependencies, the source gains an import if it still uses the declaration, consumers' selective imports split between old and new homes, and emptied imports are stripped. Moves refuse when the target is an extern module (`TRULIC5007`) or when the move would create an import cycle (`TRULIC5006`, naming the cycle).

Comments travel by one rule. The declaration takes its doc comment, the comments on their own lines directly above it (no blank line between), and the comments after it on its last line. A comment that a blank line separates from the declaration stays where it is. A move never drops a comment: when an import it would remove holds a comment, or an import it would rewrite holds a comment inside its braces, the move refuses with `TRULIC5011`.

### Review a business decision

Save your changes. In a trusted local project, run **Trulic: Review Decision Target** from the Command Palette.
Choose one target and enter your name. The preview shows the current rule, or the approved example beside the current one and its result.
Check the answer before you approve. Press Escape to cancel.
A sample requires **Approve Sampled Evidence**. A failed example cannot receive approval.

For example, the contract includes day 14. The rule changes from `days <= 14` to `days < 14`.
The example changes from `(14) == true` to `(14) == false`.
Both now agree, but the decision log says **Approval lost** and still shows `(14) == true` as the approved case.
Compare the targets with `trulic decisions show Orders.Window`. Correct the rule and example or ask the owner to change the answer.
Review each target separately. Commit the review file beside the decision definition.

Use **Trulic: Acknowledge Decision Change** to acknowledge a removal, detachment or reopening. Give a reason and confirm.
See [Record a review](../../language-reference.md#record-a-review) for the equivalent CLI commands.

### Extract

- **Extract to decision record** - Put the cursor in one inline question. Accept the next number above all numbers in this module or type a name such as `RefundWindow`. The editor replaces only that question and appends the record to the module. Press Escape to cancel.
- **Extract type alias** — on a function `check` clause constraining a single parameter: the check becomes a named `type` alias, with each read of the parameter rewritten to `value`, and the parameter is retyped. Every other check in the module that reads the same once its parameter is written `value` is replaced the same way, and each parameter is retyped once. A check that reads its parameter where it binds `value` itself is refused (`TRULIC5009`), since the read would name that binding in the alias; such a check is never a match either. The comments in the selected clause, before it on its first line and after it on its last line go to the alias. An identical clause that holds a comment stays as written.
- **Extract function** — on a selected expression: free variables become typed parameters and the new function's kind follows the selection's capability footprint (`contextual` carrying the capability when the selection touches one, `pure` otherwise).

### Convert `if`-reject to a precondition `check`

An imperative guard at the top of a function body —

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects ItemLimitError
{
  if (order.Items.Length >= 10) {
    reject ItemLimitError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 }
  }
  return order with { Items: order.Items.add(item) }
}
```

— says the same thing as a declarative `check` precondition, but hides it from the generated docs, from structured error-data inference, and from proof lowering. The analyzer flags such guards (`TRULIC6001`/`TRULIC6002`, advisory `note` severity) and suggests the rewrite:

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects ItemLimitError
  check order.Items.Length < 10 rejects ItemLimitError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 }
{
  return order with { Items: order.Items.add(item) }
}
```

The fix negates the guard condition (`>= 10` → `< 10`) and converts stacked guards in source order. The function must declare a `rejects` clause. A movable predicate cannot emit or propagate a rejection. The fix inlines a leading `let` only when the guard is its sole consumer and the initializer is safe to delay or repeat. Compound conditions (`a && b`, `TRULIC6003`) and `if`/`else if` reject chains (`TRULIC6004`) receive advice for manual conversion.
Analysis withholds a conversion and its advice when the guard or its leading
`let` bindings contain an error or a [decision marker](../../language-reference.md#226-business-decisions).
It also withholds both when the rejection cannot move to the check. When a guard raises a leading `let` binding, the check's rejection
channel must carry each result of the initializer.

Apply it from the editor with the **Convert to precondition check** quick-fix, or across a tree with `compile fix` (in place by default, or `--check` to list what would change). Either path reprints the file canonically. Setting `TRULIC6001` or `TRULIC6002` to `none` in the `diagnostics` section of `trulic.json` hides the note. Both conversions remain available.
