# Module: Trulic.Cli.CliPolicy

[Source file](../../src/Trulic.Cli/CliPolicy.trulic)

_Project: `src/Trulic.Cli`_

**Used by (imports):** [Trulic.Cli.ProofChecking](Trulic.Cli.ProofChecking.md)

## Rationale

> Single source of truth for the CLI's pure command-surface decisions:
> which report kinds `trulic compile --report` writes, and whether a
> requested proof artifact counts as checked. The commands call the
> functions generated from this module instead of re-implementing the
> rules — the toolchain is its own first adopter.

## Scenarios

- default build routing · `NeedsCompileDefault` · verified
- Report kind names · `ReportKindOf` · verified
- Artifact result mapping · `ProofArtifactIsChecked` · verified
- each source mode and member limit · `MemberSource` · verified
- a forward step between release lines · `SupportsMigration` · verified
- preserve local edits and allow repeated setup or removal · `PlanInstructions` · verified

**Evidence in this build** · source `6fbde467a6ef`

- **Build:** passed
- **Examples:** 40 passed ([NeedsCompileDefault](Trulic.Cli.CliPolicy.md#/declarations/function/4e65656473436f6d70696c6544656661756c74) 8, [ReportKindOf](Trulic.Cli.CliPolicy.md#/declarations/function/5265706f72744b696e644f66) 7, [ProofArtifactIsChecked](Trulic.Cli.CliPolicy.md#/declarations/function/50726f6f6641727469666163744973436865636b6564) 6, [MemberSource](Trulic.Cli.CliPolicy.md#/declarations/function/4d656d626572536f75726365) 9, [SupportsMigration](Trulic.Cli.CliPolicy.md#/declarations/function/537570706f7274734d6967726174696f6e) 4, [PlanInstructions](Trulic.Cli.CliPolicy.md#/declarations/function/506c616e496e737472756374696f6e73) 6)
- **Claims about all inputs:** none
- **Outcomes:** 17 of 17 with passing evidence (17 by examples: [ReportKindOf](Trulic.Cli.CliPolicy.md#/declarations/function/5265706f72744b696e644f66) 6, [ProofArtifactIsChecked](Trulic.Cli.CliPolicy.md#/declarations/function/50726f6f6641727469666163744973436865636b6564) 2, [MemberSource](Trulic.Cli.CliPolicy.md#/declarations/function/4d656d626572536f75726365) 5, [PlanInstructions](Trulic.Cli.CliPolicy.md#/declarations/function/506c616e496e737472756374696f6e73) 4)
- **Would we notice a change?** [24 changes](Trulic.Cli.CliPolicy.md#/evidence) · 23 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4e65656473436f6d70696c6544656661756c74"></a>

### `pure NeedsCompileDefault`(command: `String`, buildInvocation: `Boolean`, requestsHelp: `Boolean`): `Boolean`

Select the build before parsing its options; help remains on the branch.

**Rule:** `command == "compile" && buildInvocation && !requestsHelp`

**Verified behaviors:**

- **default build routing** _[verified]_ — listed examples checked
  - <a id="/functions/NeedsCompileDefault/verify/1/row/1"></a>`(command: "compile", buildInvocation: true, requestsHelp: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/2"></a>`(command: "compile", buildInvocation: true, requestsHelp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/3"></a>`(command: "compile", buildInvocation: false, requestsHelp: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/4"></a>`(command: "compile", buildInvocation: false, requestsHelp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/5"></a>`(command: "init", buildInvocation: true, requestsHelp: false)` == false _[verified]_ — returned a value
  - `(command: "init", buildInvocation: true, requestsHelp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/7"></a>`(command: "init", buildInvocation: false, requestsHelp: false)` == false _[verified]_ — returned a value
  - `(command: "init", buildInvocation: false, requestsHelp: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `(buildInvocation: Boolean, requestsHelp: Boolean) -> (requestsHelp: Boolean, buildInvocation: Boolean)` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 1](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/1), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 4](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 2](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/2), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 3](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/3), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 5](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/5), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 7](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/7)
- `&& -> ||` (occurrence 2) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 3](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/3), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 5](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/5)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 1](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/1), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 5](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/5)
- `!requestsHelp -> requestsHelp` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 1](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/1), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 2](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/2)

<a id="/declarations/function/5265706f72744b696e644f66"></a>

### `pure ReportKindOf`(name: `String`): [ReportKind](Trulic.Cli.CliPolicy.md#/declarations/union/5265706f72744b696e64)

The report kind a `--report` name selects. Names are case-sensitive.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"junit"` | `ReportKind.Junit` | ["Report kind names", row 1](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/1) |
| `"trx"` | `ReportKind.Trx` | ["Report kind names", row 2](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/2) |
| `"cobertura"` | `ReportKind.Cobertura` | ["Report kind names", row 3](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/3) |
| `"proofs"` | `ReportKind.Proofs` | ["Report kind names", row 4](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/4) |
| `"diagnostics"` | `ReportKind.Diagnostics` | ["Report kind names", row 5](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/5) |
| `_` | `ReportKind.Unknown` | ["Report kind names", row 6](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/6), ["Report kind names", row 7](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/7) |

**Verified behaviors:**

- **Report kind names** _[verified]_ — listed examples checked
  - <a id="/functions/ReportKindOf/verify/1/row/1"></a>`"junit"` == ReportKind.Junit _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/2"></a>`"trx"` == ReportKind.Trx _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/3"></a>`"cobertura"` == ReportKind.Cobertura _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/4"></a>`"proofs"` == ReportKind.Proofs _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/5"></a>`"diagnostics"` == ReportKind.Diagnostics _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/6"></a>`"JUnit"` == ReportKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/7"></a>`"coverage"` == ReportKind.Unknown _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `ReportKind.Junit -> ReportKind.Trx` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 1](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/1)
- `ReportKind.Trx -> ReportKind.Cobertura` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 2](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/2)
- `ReportKind.Cobertura -> ReportKind.Proofs` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 3](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/3)
- `ReportKind.Proofs -> ReportKind.Diagnostics` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 4](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/4)
- `ReportKind.Diagnostics -> ReportKind.Unknown` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 5](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/5)
- `ReportKind.Unknown -> ReportKind.Junit` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 6](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/6), `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 7](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/7)

<a id="/declarations/function/50726f6f6641727469666163744973436865636b6564"></a>

### `pure ProofArtifactIsChecked`(status: [ProofArtifactStatus](Trulic.Cli.CliPolicy.md#/declarations/union/50726f6f664172746966616374537461747573)): `Boolean`

Whether the operation produced a proof log that passed inspection and
the Z3 proof checker. Generation alone cannot satisfy the request.

**Rule:** cases of `status`

| case | result | shown by |
|---|---|---|
| `GeneratedAndChecked` | `true` | ["Artifact result mapping", row 2](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/2) |
| `_` | `false` | ["Artifact result mapping", row 1](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/1), ["Artifact result mapping", row 3](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/3), ["Artifact result mapping", row 4](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/4), ["Artifact result mapping", row 5](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/5), ["Artifact result mapping", row 6](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/6) |

**Verified behaviors:**

- **Artifact result mapping** _[verified]_ — listed examples checked
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/1"></a>`ProofArtifactStatus.Generated` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/2"></a>`ProofArtifactStatus.GeneratedAndChecked` == true _[verified]_ — returned `true`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/3"></a>`ProofArtifactStatus.ArtifactPathCollision` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/4"></a>`ProofArtifactStatus.GenerationRejected` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/5"></a>`ProofArtifactStatus.ProofRejected` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/6"></a>`ProofArtifactStatus.TimedOut` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 2](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/2)
- `false -> true` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 1](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/1), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 3](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/3), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 4](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/4), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 5](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/5), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 6](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/6)

<a id="/declarations/function/4d656d626572536f75726365"></a>

### `pure MemberSource`(requested: `String`, limit: `String`): `String`

A workspace request can narrow a member's explicit source limit.

**Rule:** decision table

| `requested` | `limit` | result | shown by |
|---|---|---|---|
| `"none"` | `_` | `"none"` | ["each source mode and member limit", row 1](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/1), ["each source mode and member limit", row 2](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/2), ["each source mode and member limit", row 3](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/3) |
| `_` | `"none"` | `"none"` | ["each source mode and member limit", row 4](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/4), ["each source mode and member limit", row 7](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/7) |
| `"links"` | `_` | `"links"` | ["each source mode and member limit", row 5](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/5), ["each source mode and member limit", row 6](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/6) |
| `_` | `"links"` | `"links"` | ["each source mode and member limit", row 8](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/8) |
| `_` | `_` | `"embedded"` | ["each source mode and member limit", row 9](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/9) |

**Verified behaviors:**

- **each source mode and member limit** _[verified]_ — listed examples checked
  - <a id="/functions/MemberSource/verify/1/row/1"></a>`(requested: "none", limit: "none")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/2"></a>`(requested: "none", limit: "links")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/3"></a>`(requested: "none", limit: "embedded")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/4"></a>`(requested: "links", limit: "none")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/5"></a>`(requested: "links", limit: "links")` == "links" _[verified]_ — returned `"links"`
  - <a id="/functions/MemberSource/verify/1/row/6"></a>`(requested: "links", limit: "embedded")` == "links" _[verified]_ — returned `"links"`
  - <a id="/functions/MemberSource/verify/1/row/7"></a>`(requested: "embedded", limit: "none")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/8"></a>`(requested: "embedded", limit: "links")` == "links" _[verified]_ — returned `"links"`
  - <a id="/functions/MemberSource/verify/1/row/9"></a>`(requested: "embedded", limit: "embedded")` == "embedded" _[verified]_ — returned `"embedded"`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 3 changes · 2 caught by examples · 1 equivalent on all inputs

- `("none", _); (_, "links") -> (_, "links"); ("none", _)` (occurrence 1) caught by `Trulic.Cli.CliPolicy.MemberSource` ["each source mode and member limit", row 2](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/2)
- `(_, "none"); ("links", _) -> ("links", _); (_, "none")` (occurrence 1) caught by `Trulic.Cli.CliPolicy.MemberSource` ["each source mode and member limit", row 4](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/4)

<a id="/declarations/function/537570706f7274734d6967726174696f6e"></a>

### `pure SupportsMigration`(source: `String`, target: `String`): `Boolean`

Only a release pair with a migration in this CLI can issue a preview.

**Rule:** `source == "0.4" && target == "0.5"`

**Verified behaviors:**

- **a forward step between release lines** _[verified]_ — listed examples checked
  - <a id="/functions/SupportsMigration/verify/1/row/1"></a>`(source: "0.4", target: "0.5")` == true _[verified]_ — returned a value
  - <a id="/functions/SupportsMigration/verify/1/row/2"></a>`(source: "0.5", target: "0.4")` == false _[verified]_ — returned a value
  - <a id="/functions/SupportsMigration/verify/1/row/3"></a>`(source: "0.4", target: "0.4")` == false _[verified]_ — returned a value
  - <a id="/functions/SupportsMigration/verify/1/row/4"></a>`(source: "0.3", target: "0.5")` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 4 caught by examples

- `(source: String, target: String) -> (target: String, source: String)` (occurrence 1) caught by `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 1](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/1), `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 2](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 3](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/3), `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 4](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/4)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 1](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/1), `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 4](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/4)
- `== -> !=` (occurrence 2) caught by `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 1](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/1), `Trulic.Cli.CliPolicy.SupportsMigration` ["a forward step between release lines", row 3](Trulic.Cli.CliPolicy.md#/functions/SupportsMigration/verify/1/row/3)

<a id="/declarations/function/506c616e496e737472756374696f6e73"></a>

### `pure PlanInstructions`(block: [InstructionBlock](Trulic.Cli.CliPolicy.md#/declarations/union/496e737472756374696f6e426c6f636b), remove: `Boolean`): [InstructionEdit](Trulic.Cli.CliPolicy.md#/declarations/union/496e737472756374696f6e45646974)

Only a single, intact block belongs to the CLI.

**Rule:** decision table

| `block` | `remove` | result | shown by |
|---|---|---|---|
| `Conflict` | `_` | `InstructionEdit.Decline` | ["preserve local edits and allow repeated setup or removal", row 5](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/5), ["preserve local edits and allow repeated setup or removal", row 6](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/6) |
| `Absent` | `false` | `InstructionEdit.Add` | ["preserve local edits and allow repeated setup or removal", row 1](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/1) |
| `Intact` | `true` | `InstructionEdit.Remove` | ["preserve local edits and allow repeated setup or removal", row 4](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/4) |
| `_` | `_` | `InstructionEdit.Unchanged` | ["preserve local edits and allow repeated setup or removal", row 2](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/2), ["preserve local edits and allow repeated setup or removal", row 3](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/3) |

**Verified behaviors:**

- **preserve local edits and allow repeated setup or removal** _[verified]_ — listed examples checked
  - <a id="/functions/PlanInstructions/verify/1/row/1"></a>`(block: InstructionBlock.Absent, remove: false)` == InstructionEdit.Add _[verified]_ — returned a value
  - <a id="/functions/PlanInstructions/verify/1/row/2"></a>`(block: InstructionBlock.Absent, remove: true)` == InstructionEdit.Unchanged _[verified]_ — returned a value
  - <a id="/functions/PlanInstructions/verify/1/row/3"></a>`(block: InstructionBlock.Intact, remove: false)` == InstructionEdit.Unchanged _[verified]_ — returned a value
  - <a id="/functions/PlanInstructions/verify/1/row/4"></a>`(block: InstructionBlock.Intact, remove: true)` == InstructionEdit.Remove _[verified]_ — returned a value
  - <a id="/functions/PlanInstructions/verify/1/row/5"></a>`(block: InstructionBlock.Conflict, remove: false)` == InstructionEdit.Decline _[verified]_ — returned a value
  - <a id="/functions/PlanInstructions/verify/1/row/6"></a>`(block: InstructionBlock.Conflict, remove: true)` == InstructionEdit.Decline _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `InstructionEdit.Decline -> InstructionEdit.Add` (occurrence 1) caught by `Trulic.Cli.CliPolicy.PlanInstructions` ["preserve local edits and allow repeated setup or removal", row 5](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/5), `Trulic.Cli.CliPolicy.PlanInstructions` ["preserve local edits and allow repeated setup or removal", row 6](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/6)
- `InstructionEdit.Add -> InstructionEdit.Remove` (occurrence 1) caught by `Trulic.Cli.CliPolicy.PlanInstructions` ["preserve local edits and allow repeated setup or removal", row 1](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/1)
- `InstructionEdit.Remove -> InstructionEdit.Unchanged` (occurrence 1) caught by `Trulic.Cli.CliPolicy.PlanInstructions` ["preserve local edits and allow repeated setup or removal", row 4](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/4)
- `InstructionEdit.Unchanged -> InstructionEdit.Decline` (occurrence 1) caught by `Trulic.Cli.CliPolicy.PlanInstructions` ["preserve local edits and allow repeated setup or removal", row 2](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/2), `Trulic.Cli.CliPolicy.PlanInstructions` ["preserve local edits and allow repeated setup or removal", row 3](Trulic.Cli.CliPolicy.md#/functions/PlanInstructions/verify/1/row/3)

## Unions

<a id="/declarations/union/5265706f72744b696e64"></a>

### `ReportKind`

A `--report <kind>=<path>` kind after vocabulary translation.

- **`Junit`** — JUnit XML of every verification result.
- **`Trx`** — Visual Studio TRX of every verification result.
- **`Cobertura`** — Cobertura XML of the .trulic lines and decisions the rows exercised.
- **`Proofs`** — A directory of checked Z3 proof artifacts for the verified proofs.
- **`Diagnostics`** — JSON of every diagnostic, with its fixes as text edits.
- **`Unknown`** — A kind the command does not write. The command line is rejected, because a CI job that asked for an artifact must not get none.

<a id="/declarations/union/50726f6f664172746966616374537461747573"></a>

### `ProofArtifactStatus`

**Used by:** [Trulic.Cli.ProofChecking](Trulic.Cli.ProofChecking.md)

The result of a requested proof artifact operation.

- **`Generated`**
- **`GeneratedAndChecked`**
- **`ArtifactPathCollision`**
- **`GenerationRejected`**
- **`ProofRejected`**
- **`TimedOut`**

<a id="/declarations/union/496e737472756374696f6e426c6f636b"></a>

### `InstructionBlock`

- **`Absent`**
- **`Intact`**
- **`Conflict`**

<a id="/declarations/union/496e737472756374696f6e45646974"></a>

### `InstructionEdit`

- **`Add`**
- **`Remove`**
- **`Unchanged`**
- **`Decline`**

## Verification work

- `Trulic.Cli.CliPolicy.NeedsCompileDefault` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 8, Boundary 5, Draw 24. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CliPolicy.ReportKindOf` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 7, Boundary 7, Draw 27. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CliPolicy.MemberSource` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 9, Boundary 9, Draw 17. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CliPolicy.SupportsMigration` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 4, Boundary 7, Draw 24. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CliPolicy.PlanInstructions` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 6, failures 0, unresolved 4.
- Inputs from the budget 136. Evaluator calls 136, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 17 outcomes · 17 by rows · CC 19

**Mutation:** 24 changes · 23 caught by examples · 1 equivalent on all inputs

## Trust

No trust entries.

