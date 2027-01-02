# Doc-Artifact Schema Changelog

Changes to the JSON artifact shape emitted by `trulic compile`. The
shape is locked to `docs/spec/doc-artifact.schema.json` for each version.
Downstream tooling can rely on the schema for a given version; anything
not listed in the schema is not part of the stable contract.

When the shape changes:

1. Change the `DocSystem` records in `src/Trulic.Compiler/Docs/` and fill
   the new field in `DocSystemBuilder`. `docs.json` is the model
   serialized, so no emitter changes for the JSON.
2. Bump `DocSystem.ArtifactVersion`.
3. Regenerate `docs/spec/doc-artifact.schema.json` from the records:
   run `DocSchemaTests` with `UPDATE_GOLDENS=1`. The test fails while the
   committed schema differs from the generated one.
4. Add an entry below describing what changed and why.
5. Regenerate `docs/generated/` so the committed samples round-trip under
   the new schema.

## 0.88 — Structural folds

A rule of kind `cases` sets `isFold` to `true` for `return fold`.
Each child field gives its result to the parent. An ordinary `match` omits this field.

## 0.87 — Ordered sets

A function can include `Set` and its operations in `operations`.
A set literal in a rule or example retains its element type, even if the set is empty.

## 0.86 — Collection and text operations

A function can include `operations` for the built-ins that determine order, exactness or absence in its rule.
Each entry gives the operation name and its behavior. The guide omits the list for withheld rules.

## 0.85 — Prohibited destinations

Tag declarations and the declarations in `tagGovernance` list the destination tags in `blocks` when present.
Only `redacts` protects a value. The tag name grants no protection.

## 0.84 — Limits that no claim states (#1845)

A function can list `discoveredLimits`. Each entry gives the `side`, the `value`, the optional named `constant`, the inputs that the proof covers (`bindings`), the proof (`result`) and the number of inputs that a separate run checked (`checkedInputs`).
The entries describe the current code. The author requires none of them, and a result can stay inside a limit without reaching it.
The field is absent for a protected rule, and when the build found no limit or did not look.

## 0.83 — The states of a machine that can occur (#2105)

A `transitionGraph` can carry `reach`. It says how far Trulic searched from the legal starts of the machine.
`search` is `complete`, `bounded`, `sampled` or `notRun`, and `reason` says why a search is not complete. A bounded search gives `completeSteps`.
`states` has one entry for each declared state, with the answer `occurs`, `cannotOccur` or `notReached`. Only a complete search gives `cannotOccur`.
A state that occurs has the `steps`, the `start` and the `route` of the shortest history that the build found. A protected machine shows only its answers and `search`.
`storedInputs` names the inputs that no rule read. The search counts all values of each as one.
The value is absent when the whole record is the state, and in a build without exploration.

`reachableStates` leaves out a state that a complete search rules out, and `restorableOnlyStates` lists it.

`work.searches` leaves out the histories of a protected machine. The machine counts as one of the `hiddenSearches`.

## 0.82 — Find the records that share a state machine

A union's `transitionGraph.decoratedBy` lists the fully qualified names of the
documented shapes and entities that extend its graph, in ordinal order.
The list is absent when no record extends the graph. A field alone adds no entry.

## 0.81 — Match the review inputs for local inspection (#2113)

The optional `revision.reviewDigest` covers the source paths, disclosure settings,
review records and references. A change to these inputs can invalidate a review
without a change to the domain library.

## 0.80 — Generated questions beside examples (#1821)

A module can list `policyQuestions`. Each entry gives the rule, optional command key, comparison location and a reference (`sourceExample`) to the row that supplied the fixed inputs.
The `id` identifies the rule and full scenario across revisions. The `anchor` identifies the question in the guide.
Match `sourceDigest` to the project's revision before you use `execution` and `observed`.
The `input` and `question` contain no expected result. The replay adds no claim or approval.

## 0.79 — Route evidence and recorded histories (#2136, #2110)

Each transition can list the `examples` that reached it from its source state.
The optional `decisionTargets` link a route to public decisions on the command, fact or arrow.
A result distinguishes a verified transition, a verified rejection, a fact the rejection rolled back, a failed check and an unverified example.
The flags `explored` and `exploredRejection` describe observations from successful trials.
The search can include its `originalHistory`. Each arrow lists its `failureSteps` in that history and marks the last one with `explorationFailed`.

An authored history step can carry an `observation` with the states before and after the call, field changes, ordered events, outcome and mismatch.
The optional `mismatchValue` gives the observed field even if the step did not change it.
Absent values give no evidence. See [ADR-0121](../adr/0121-route-evidence.md).

## 0.78 — Approval of a linked example (#1756, #2135)

A decision target that is an example, a verification block or a claim can carry an `example` with its text, scope, result, outcome and approval. `cases` gives the result of each row of a block and each step of a history. The approval gives its own status and reasons, and the approved text when Trulic can show it. `review` still compares the whole target with the last review. A decision can list `lostApprovals` for approved examples without a single match. Their text is absent when a tag can protect it now. `missingExpectation` is `true` for a settled answer when no linked example or claim states an expected result.

## 0.77 — Review of business decisions (#1840)

A settled decision and each public target can carry a `review` with a status and change reasons.
A restricted decision exposes only the overall status and an empty list of reasons.

## 0.76 — Business decisions (#1836, #1837, #1838)

The optional `decisions` list connects open questions and settled answers to their targets. A public entry gives its definition, fields and citations. A check, verification block, claim or row with a public decision gives its location in `decisionTarget`. A restricted entry gives only `status` and `restricted`.

## 0.75 — The state of an example (#1769)

An example of a record whose state machine declares `init` has the optional `startKind`: `initial` in that state, and `assumed` in a later one. It has none when the state is protected, or when the build cannot compute it.

## 0.74 — What a build ran with (#1889, #1777)

`revision.toolchain` gives the version of Trulic that built the artifact, such as `0.5.0`, or `0.5.0-alpha.0.12` for a build between two releases. Earlier versions gave the version of an assembly.
The optional `revision.settings` lists each setting that differs from its default and can change the library, its evidence or which result stops the build. An option of the build, such as `--explore-budget`, counts over the setting in `trulic.json`. Each has a `name` and a `value`. In a workspace, `project` gives the folder of its member.
The optional `revision.implDigest` is the digest of the C# files behind `impl` clauses, those of referenced projects included. In a workspace, `revision.projects` gives the `sourceDigest` and the `implDigest` of each member.
The optional `code` lists each declaration of the project and of the projects that it references, with each transition and each named example. An entry has a `name` and a `kind`.
Its `digest` covers its own code, without layout, documentation, labels, tags, examples and claims. Two builds of the same code have the same digest, whether or not a page shows the code. Code that holds a protected value has none.
Its `uses` and `signature` give the qualified names that the code and the signature name.
A claim gives the names that it uses in `inputUses` and `expectedUses`, a law also in `bindingUses` and `whereUses`, and a check in `uses`. A part that hides a protected value has none.
The optional `files` lists the other files that the build wrote, each with its `name` and `sha256`.
A law has the `line` of its claim in the source.

## 0.73 — Weakest evidence (#2083)

The optional `weakEvidence` lists the rules that the build checked least, weakest first.
Each rule has a `cause` (`notChecked`, `survivor` or `unfinished`), a `detail` and a `nextStep`.
A survivor can give the `edit` and a `row` with a blank result. `protected` counts the protected rules that the list leaves out.
The totals in `work` have `unchecked`, the unresolved questions for which the search checked no input.
A module's `work` has `hiddenUnchecked` for its protected rules.

## 0.72 — Claim checks and exploration (#2038, #2040)

A module can report `work` for claims and optional exploration.
Each search identifies its rule or assertion, population, budget, outcome and limits.
The system and module totals count executions separately from assertion checks.
See [verification work](../language-reference.md#read-the-guide) for disclosure and scope.

## 0.71 — Source disclosure and protected functions (#2025)

A function can carry declaration `tags`. The governance target is `function`.
A `protected` function gives counts by result for examples and universal claims.
Its rule, checks and detailed evidence are withheld. A rejected claim can carry `protected: true`.
A protected evidence reference retains its kind and hides the host and entry.
The requirements index links protected claims to their function.
Mutation totals include withheld variants. A module reports `partialMutation` when only some declarations have measurements. The module summary lists disclosed examples and claims only.

The default omits `sourceFile` and whole-body rules. A missing `rule` no longer implies an extern.
See the [disclosure rules](../language-reference.md#96-generated-documentation-governance-406).

## 0.70 — Transactions across machines (#1580)

A fact group can carry a `key` in identity order. A fact arrow lists its
`emits` values. An event site can name the recipient fields with `by` and
the incoming case with `on`. An assertion with a `flow` names the command,
the other starting instances, the expected instances, the deliveries and
the observed trace. An empty list of deliveries can also mean the row did
not run. Check the result of the example.

## 0.69 — Events on command arrows (#1558)

Command arrows, graph edges and coverage cells carry an optional `emits` list.
Each item gives the case or union name and the event expression. Order and
duplicates matter. An event site can name a machine and its `command` key.

## 0.68 — Histories of a machine (#1574)

Each assertion in a history has a `history` object. Its `firstRow` and `step` start at one.
The `kind` is `command`, `facts` or `query`. Commands and queries also give the `name`.
The inputs omit the state that the previous step supplies. Each step retains its own evidence.
Later commands and fact lists keep an `assumed` start. Queries omit `startKind`.

## 0.67 — Verification reasons and rejection claims (#1574)

Example blocks and universal claims carry an optional `because` reason.
A universal row can expect `neverRejects` or name an error kind with `rejects`.
Each claim lists the calls that must return a value in `narrowedBy`.
Each call gives the target, one-based row, line and column.

## 0.66 — Event flow (#1586)

The optional `events` list joins each event case to its functions and fact groups.
The declaring module and union distinguish cases with the same name.
`emitters` includes callers. `possibleEmitters` lists functions for which the build knows only the union.
`handlers` includes a machine even when its arrow leaves the state unchanged.
An event site keeps its module, kind and name when a referenced project has no page. Only sites with a page include an `anchor`.

## 0.65 — Evidence for each command signature (#1835)

- Each entry in `stateCommands` has a `key`. A unique command keeps its name. Overloads include the parameter types, as in `Take(Integer)`. An overloaded creation command starts with `init `.
- Command edges, notes, reasons, requirements, fallback rejections, and `transitionCoverage` use that key. Each overload has its own column, checks, citations, and certification status.
- Evidence targets for overloads use `Name@position`. This keeps them distinct from written names such as `Take_0`.

## 0.64 — Named calculations before a result (#1678)

- A formula, conditional, set of cases or decision table can have `steps` in source order. Each step has a `name`, its written `type` if present, and a disclosed or redacted `value`. The result keeps the names that it reads. A rule without steps omits the field. A `source` rule keeps the whole body.

## 0.63 — Decisions over one or more inputs (#1677)

- A `match` over one input is a rule of the kind `cases`, so a former one-column `table` now emits `cases`. A `match` over two or more inputs is a rule of the kind `table`. Its `columns` hold two or more names or field paths, so `columns` is no longer empty. A row's `result` can be the `reject` of a declared rejection. The fields are unchanged.

## 0.62 — What a row checks, and no tag claims (#1673)

- A concrete assertion has `checks`: each path the row compares, in source order, with how it compares. `value` compares under the declared equality. `identity` marks the identity fields of an entity that the row compares whole. `predicate` marks a condition, `member` marks the rejection's member, and `events` marks the event list (count, order and cases). `notChecked` marks the events of a success row that states no `emits` for a function that can emit. A law has none. Checks hold paths only, so they disclose no value.
- `expected.emits` can follow any `compares` operator and a `matches` pattern, not only `==`.
- `compares.spelledIs` and `compares.tagged` are removed. `is v` is now `== v`, and a row no longer claims a tag.

## 0.61 — Capabilities shared by a function row (#1863)

- A concrete function assertion lists its `capabilities` in declaration order. Each entry gives the `name` and the zero-based `input` index in the written row for an explicit value. An omitted value has `verificationDefault` when the run reports it. A name alone means the row omits the input and has no recorded default. An override in the expectation stays with the call that names it.

## 0.60 — `assert` laws (#1672)

- A `forall` claim's assertion can have `expected.kind = "law"`. Its `condition` is the Boolean the law asserts for every input, and the assertion's `inputs` is empty. The condition is redacted the same way as a predicate item.

## 0.59 — Claims that verify.failOn rejects (#1949)

- A failed `build` has `rejectedClaims`: each verification claim whose result fails the build (an example, a `forall` claim, or a verification condition of a declaration), with its module, target, entry, the rejected `state` (`failed`, `unverified`, `refused` or `sampled`) and the `rule`. The rule `failOn` means that `verify.failOn` lists the result. The rule `greenBaseline` means that a verify row that is not green skipped the mutation analysis of its declaration.
- A module page uses `rejectedClaims` to say that its own claim fails the build. A claim keeps its own result in its module. The page names a verification condition by its declaration, and the index counts rejected results.

## 0.58 — Module evidence summary (#1047)

- A module has `summary` when the build ran its claims. `summary.examples` lists each concrete row of the module and `summary.forallClaims` lists each `forall` claim. Each entry gives the declaration, the label, the row position for an example, the reference, the result and, for a claim, its scope. A page counts these lists.
- An outcome in `evidence.outcomes` has `obligation`: the evidence that meets the outcome obligation (`TRULIC3005`). A failed or unverified row reaches the outcome but meets no obligation. `evidence` keeps the strongest evidence that reached the outcome.
- An outcome has `failedBy`: the failed rows that reached it. With no other evidence, the outcome was reached and failed, not left unvisited.

## 0.57 — Notes on laws, tags and transition blocks (#1671)

- A `forall` claim can include `docs`, the `///` note written above the law.
- A tag declaration can include `docs`, the `///` note written above the `tag`.
- A transition graph can include `docs`, the `///` note written above its `transitions` block. Each command keeps its own note.

## 0.56 — Module constants (#1674)

- Each module has a `constants` list. An entry gives the name, the visibility, the declared type, the initializer as `definition`, the computed `value`, and the tags.
- `value` is absent when the value has no literal spelling, such as a record, or when the build cannot compute it. `value` and `definition` are redacted when the constant carries a protected tag or reads a protected value. In `definition`, a value that a field with a redacting tag holds is redacted, and `value` is then redacted too.
- Each entry of `declarationLinks` has `reads`: the constants that the declaration reads. A target of kind `const` points into `constants`.

## 0.55 — Tag redaction (#1859)

- On tag declarations and in `tagGovernance[].declaredIn[]`, the Boolean `redacts` replaces the `blocks` list.
- The field records the explicit modifier. The guide also hides `@Secret` when `redacts` is false.
- `propagatesThrough` lists signatures that declare the tag. Inferred dependencies can also protect a result.

## 0.54 — Mutation evidence (#1883, #1849)

- `equivalentExhaustive` counts variants that agree on every input class. It replaces `equivalentSampled`.
- The variant and equivalence verdicts use `EquivalentByExhaustion`. The comparison kind `NoDifferenceFound` replaces `SampledEquivalent`.
- A sample that finds no difference leaves a survivor. The trust entry `unresolvedComparison` replaces `sampledEquivalence` and keeps the sample evidence.

## 0.53 — Local source files (#1816)

- A module can include `sourceFile`, the path relative to its project. In a workspace, prepend `project` to locate the file. Both fields use `/` between segments.

## 0.52 — State transition signatures (#1751)

- A transition graph can include `stateCommands`. Each entry gives the command name and ordered parameters, with types and tags. Whole-record commands retain their signatures in `commands`.

## 0.51 — Conditions in English (#1816)

- A conditional rule can include `test` with the parameter, comparison operator and canonical literal. Numeric literals keep their precision without digit separators. The original `condition` and both outcome identities remain available.
- The optional `explanations` object has `language` set to `en`. Its `items` map pairs each qualified function name with `whenTrue` and `whenFalse` labels. Tools can omit this object without loss of rule or evidence data.

## 0.50 — Examples that caught a mutation (#1816)

- A mutation variant can carry `caughtBy` references to the original examples that failed against it. These references use the same target, entry and kind as the example. The optional `row` remains a proposed example.
- A variant with no executable owner has an empty `owners` list. The module still counts it.

## 0.49 — Evidence for individual examples (#1752)

- Each concrete assertion has an `example` with its reference, source position, result and execution outcome. The optional `observed` value confirms a disclosed literal. A `forall` assertion has no example.
- `revision.evidenceRevision` must match the source digest. The artifact withholds evidence with an absent or different digest. A workspace combines digests in member order.

## 0.48 — Rules for statement bodies (#1667)

- `if` is a statement only, so a `conditional` rule now comes from a body that returns `cond ? a : b`, or from an `if` that returns one of two values (`if (c) { return a } else { return b }`, or `if (c) { return a }` then `return b`). The outcomes sit at the `if`. A longer `else if` chain is a `source` rule.
- A body that is a statement `match` is a `cases` rule. An arm that only returns a value shows that value; any other arm shows its statement or block.
- No field changes.

## 0.47 — Structured `conditional` rule for conditional value expressions (#1420)

- Add `conditional` (`DocRule.Conditional`: `condition`, `then`, `else`, `thenOutcome`, `elseOutcome`) to the `DocRule` union. A function whose body returns a conditional value expression (`cond ? a : b` or `if (cond) { a } else { b }`) emits a `conditional` rule carrying both branch `DocOutcomeId`s, rendered in Markdown and HTML as a `when` / `_otherwise_` table (or fenced `when` / `_otherwise_` blocks when a part spans multiple lines) with "shown by" evidence links.

## 0.46 — Domain revision, lifecycle creation/restoration/field-effect tables, start-kind provenance, and per-source-state citations (#1767, #1740)

- Add optional `revision` (`DocRevision`: `sourceDigest`, `logicDigest`, `toolchain`, `evidenceRevision`, `staleEvidence`) to `DocSystem`. When supplied evidence carries a mismatched revision, `staleEvidence` is true and stale verdicts are withheld rather than mixed with current rules.
- Add optional `lifecycle` (`DocLifecycle`: `creationMode`, `initState`, `creationInputs`, `restorationInputs`, `hostChoicePoint`, `reachableStates`, `restorableOnlyStates`, and `fieldEffects`) to `DocShape`, `DocEntity`, and `DocUnion`, showing how values start, change per field (including `=> unchanged` edits), and restore through `DomainRestorer`, separating reachability from restoration.
- Add optional `startKind` (`initial`, `demonstrated`, or `assumed`) to `DocAssertion` for transition verification rows so readers distinguish a demonstrated transition sequence from an assumed fixture start.
- Filter transition coverage row citations by actual runtime source state (#1740) while preserving the shared outcome obligation for multi-source arrows.

## 0.45 — Build outcome, diagnostics, and unavailable modules on failed builds (#939)

- Add the optional `build` object to the root artifact (`outcome`: `passed` or `failed`, and on failure optional `reasons`, `diagnostics`, and `unavailableModules`). `trulic compile` always sets `build` so readers and tools can separate the build outcome from per-claim verdicts and confirm whether a documentation set came from a passing build.
- On a failed build, `build.diagnostics` lists the error diagnostics of that attempt (with protected values redacted), and `build.unavailableModules` lists each module that could not be analyzed (`invalid` for its own parse or analysis errors, `blocked` with `blockedBy` naming the unavailable dependencies that prevented analysis). When no valid module model is available, `modules` is empty and `build` carries the diagnostics alone.

## 0.44 — The member that declares a module (#1650)

- Add the optional `project` to each module. The docs that a workspace compile writes (ADR-0050) set it to the folder of the member that declares the module, relative to the workspace, with `/` between segments. The docs of one project do not have it.

## 0.43 — Checks beside coverage arrows

- Add `checks` to each coverage arrow so a state table can show the conditions beside the arrow they govern.
- Disambiguate repeated transition routes with `/arrow/N` before `/check`. Graph and coverage use the same check fragment.

## 0.42 — Declaration links, imports and direct calls (#1385)

Import headers list modules and symbols without classifying import usage.
The declaration graph does not cover every use site. Declaration `kind` is
closed to `alias`, `trait`, `union`, `enum`, `error`, `shape`, `entity` and
`function`; `alias` refers to the module's `types` section.

Each module adds required `usedBy` and `declarationLinks` arrays. `usedBy`
lists importing modules, including unused imports, in sorted distinct order.
Each declaration has a target (`module`, `kind`, `name`, `anchor`), actual
cross-module `usedBy`, direct `calls`, inverse `calledBy`, and `types`.
Empty relations are empty arrays. Calls include a function's checks and
exclude constructions, verify rows and transitive calls. Cross-module calls
require an importable target. Measured `callers`
keeps its existing meaning.

The reverse relation renders as "Called by Trulic functions" to exclude
host callers. This wording does not change the artifact shape or version.

Targets come from declarations in the supplied model. Type text has its
canonical `text` and ordered `parts`; each part has `text` and an optional
`target`. Built-ins, punctuation, type parameters and names without one
visible declaration have no target. Types cover each displayed position, including
an extern's effective rejects type, and are sorted by spelling;
declarations by kind and name; calls by module, kind and name.

`referenceIndex` adds required `kind`, types used only inside function
bodies, and direct cross-module function references. Its entries are sorted
by module, kind and name, with sorted distinct module users. Emitters use
the same targets in every format.

## 0.41 — The error a group of facts rejects into

A fact's check may reject with a value, as a command's may
(`check N < 1 rejects Kind.Bad` beside a field `Kind` whose `Bad` holds a
`Fault`). The group's error is now the one the binder gives its first
check, so `handles[].rejects` names `Fault` there, not the `Kind` its
spelling looks like. It is spelled as the module spells it, qualified by
its module (`P.L.Fault`) where the module does not reach it by name. That
holds for a group whose check names its owner too, which 0.40 wrote by the
owner's name alone (`Fault`). A fact's check that reads a value renders with
its error (`Kind.Bad: Fault`), as a command's does since 0.40; a static
check's own text renders as before. `referenceIndex` reads each type name in
the module that writes it, where 0.40 read a name two modules declare as the
module listed last: a type case a fact's head or an arrow's source names is
read in its union's module. It lists a group of facts' error by its declaring
module, and a function's rejection channel by the owner it names, an error
or an alias's or a record's rejections. A qualified or member channel
(`rejects L.E.Low`), which 0.40 left out, has its entry, and a channel that
names an alias's rejection (`rejects Neg`) lists that alias.

- `handles[].rejects`: description changed.

## 0.40 — The error a value rejection rejects with

A transition may reject with a value, such as a field's member
(`otherwise rejects Kind.Bad` beside a field `Kind` whose `Bad` holds a
`Fault`). The value's type decides the error, not the owner its spelling
looks like, so each rendered rejection that reads a value is followed by
that declared error: `Kind.Bad: Fault`. A static rejection (`Fault.Bad`)
renders as before.

- `checks[].rejects`, `otherwise[].rejects`, `commands[].otherwise` and
  `coverage.cells[].otherwise`: the spelling, then `: ` and the error, where
  the rejection reads a value. The error is qualified by its module where
  the module that writes the rejection names another declaration so.

## 0.39 — The rule of a function and the outcomes each row took (#1384)

A function's entry holds the rule its body states, so a reader sees the
rule beside the rows that check it. Each table row and each case names its
outcome, and each verify row names the outcomes it took, so a row joins
its examples without matching line and column numbers.

- `functions[].rule`: one of `formula` (the returned expression),
  `table` (the columns, none for a table with no input column, and each
  row's cells, result and outcome),
  `cases` (the subject, and each case's pattern, `guard`, result and
  outcome) or `source` (the whole body). Every text is a `DocValue`, so a
  hidden value is `redacted`. Absent for an extern.
- `assertions[].taken`: the outcomes a verify row's subject took when the
  build ran it, each with its owner: the outcomes coverage credits to the
  row, so a call its inputs or expected value make takes none. Absent when
  the build did not run the row and on a forall claim's rows.
- `outcomeId`: `owner`, `line`, `column`, `kind` and `ordinal`. An
  outcome of `evidence.outcomes[]` now carries it as `id`, in place of its
  `line`, `column`, `kind` and `ordinal`, so each outcome keeps its owner
  in a module's and the system's totals.

## 0.38 — The declaration of each outcome owner (#1382)

Each entry of `outcomeOwners[]` names the declaration whose page section
shows it, so a page prints the evidence of a check, a transition or a fact
group on its type. Before, only `target` named the owner, and a reader had
to parse it to find the type.

- `declaration`: the fully qualified name of the function, the checked
  type, or the shape, entity or union that holds the transition or the
  fact group.
- `name` (optional): the transition, with its parameters where its name is
  overloaded (`Pay()`, `Pay(note: String)`), or the union of the fact
  group. It is absent for a function and for a declaration's checks.

## 0.37 — Typed mutation comparison evidence

Mutation variants can carry the comparison kind, both observed outcome kinds,
the compared input, and the variant rejection display. These typed fields let
tools reproduce mutation guidance without parsing author-facing text. The only
generated source is an offered row; the edit quotes the author's own code.
`rowNote` is removed because every offered row is now complete and validated.
Compared inputs, offered rows, witnesses, and rejection displays use the 0.36
disclosure projection, so documentation redacts values protected by a
`blocks` tag while the mutation baseline retains the measured values.

## 0.36 — Explicit claim results, values and expectations (#1392)

Each closed set of the model is now one object with a `kind`
discriminator, and the schema states it as `oneOf`.

- A claim always has a `result`. It replaces `status`, `sampleCount` and
  `assumptionEvidence` on `verifications[]` and `forallClaims[]`, and
  `status` on a `verification` anchor of `requirements[]`. The kinds are
  `notRun` (the build ran no claims), `noResult` (the build ran its claims
  and no row answered this one), `verified`, `proven` (with optional
  `assumptions`), `sampled` (with `cases`), `refused`, `unverified`,
  `failed` and `skipped`. A verify block is never `proven`, `sampled` or
  `skipped`; a forall claim is never `verified`. A `verification` anchor
  has a `result` exactly when its `kind` is `verification`.
- A value is `{ "kind": "shown", "text", "type"? }` or
  `{ "kind": "redacted" }`. A row's `inputs[]` are
  `{ "path"?, "value" }`: `path` is the name a named input writes. A value
  at a redacting parameter or field is `redacted` and no longer the text
  `[redacted]`; an authored string `"[redacted]"` is `shown`. A row of a
  function whose return carries a redacting tag now redacts its expected
  result (the compared value, each pattern item); before, it showed it.
  A rejection's payload is no returned value and stays shown. An example
  assignment's `value` is a value; `redacted` and `valueType` are removed.
  Inside a shown value, a value at a tagged field still reads `[redacted]`
  without quotes.
- `expected` is one of `compares` (`op`, `value`, `spelledIs`, `emits`,
  `tagged: { tags, not }`), `matches` (`items`) and `rejects` (`value`).
  `op` now names `==` too. `emits` follows `==` only, and `tagged` follows
  `is` only, so a tagged row now writes `spelledIs`. The `equality`,
  `pattern` and `unknown` kinds and `comparisonOp`, `valueType`,
  `fields`, `taggedWith` and `notTagged` are removed.
- A pattern item is `{ "kind": "field", "path", "value" }` or
  `{ "kind": "predicate", "condition" }`, where `condition` is a value.

## 0.35 — Type alias requirement links and outcomes

- A type alias's `verify` block may now declare `fulfills`. Its link shows
  in `requirements[].fulfilledBy[]` as a `verification` anchor with the new
  `typeAlias` field naming the alias. Exactly one of `function`, `shape` and
  `typeAlias` names the block's owner. The alias's own
  `types[].verifications[].fulfills`, which no build wrote before (see 0.34),
  now lists the block's references.
- A `verification` anchor gains `status`: the outcome of the verify block,
  as the block's own `status` reads. Absent when the build ran no claims.
  `REQUIREMENTS.md` writes the same outcome after the block's name.

## 0.34 — Typed doc model (#1381)

`docs.json` is now the `DocSystem` model serialized. The Markdown, HTML and
Mermaid output read the same model, and the schema is generated from its
records. The JSON gains the facts the pages showed but the JSON did not
have, and some values change shape:

- Root `trackers`: the tracker URL templates of the project, by prefix.
- Module `badge`: the worst outcome across the module's claims
  (`verified`, `failed` and so on), as the index page shows it. Absent when
  the build ran no claims.
- Transition graphs gain `states` (the states of the status union) and, on a
  union, `initState` (the state a creation seeds). A decorating block's
  `transitions` now include its creation arrows from `init`, as the diagram
  draws them.
- `never[]` holds one entry per claim as written, and its `from` is the
  claim's list of states. Before 0.34 a claim over several states wrote one
  entry per state, each with one `from` string.
- `transitionCoverage` is an object with `commands`, `rows` (the states in
  matrix order) and `cells`. Before 0.34 it was the list of cells.
- A fact handle's `members[]` and their `arrows[]` carry `text`: the source
  form of the fact and of the arrow.
- Verification assertions gain `inferred`: each input and expected value
  whose text does not name its type, with that type (`value`, `type`).
  Absent when there is none. A transition `rejects` row gains `notAllowed`:
  the `command` and the `state` (union) or `record` (entity) it refuses,
  with tagged fields redacted as the row is.
- A shape or entity example assignment gains `inferredType`.
- Transition graphs gain `decorates` (the union whose graph a decorating
  block takes over), `notes` (the block's own transitions that carry a doc
  comment), `rationale` (each `because` of a transition or an arrow) and
  `requirements` (each arrow that fulfils a reference). A command's
  `params[]` carry their `tags`.
- A function gains `callers`: the rows of other functions that took its
  outcomes, as the page quotes them. Present when the build measured them.
- A verification row's `expected` gains `spelledIs` (written with `is` or
  `is not`).
- A type alias's `verifications[]` use the same entry as a function's, so
  the schema admits `fulfills` there. No build writes it: TRULIC2004
  refuses `fulfills` on a type alias's verify block.
- The schema names each `$defs` entry after its model record:
  `checkClause` is `check`, `enumDecl` is `enumeration`, `errorDecl` is
  `error`, `forallBinding` is `binding`, `tagGovernanceEntry` is
  `tagGovernance`, `verifyAssertion` is `assertion` and `verifyPatternItem`
  is `patternItem`. The inline enums `forallStatus`, `verificationStatus` and
  `typeVisibility` are no longer entries of their own; the rules that narrow
  them stay. The `moduleVc` requirement anchor and its `moduleVcClaim`,
  which no build wrote, are gone.
- Tag applications (`shapes[].tags`, `entities[].tags`, `fields[].tags`,
  `params[].tags`, `returnTags`) are objects with `name` (without `@`) and
  `text` (the application as written, with each argument bound to a
  redacting field as `[redacted]`). Before 0.34 a shape's or entity's tag
  was its text, and any other tag its name.
- The schema keeps the bounds of 0.33: every integer except an enum
  member's `value` is at least 0, and the bounds 0.33 named (`cc` of an
  outcome owner and a variant's `occurrence` at least 1,
  `requiredHappyPaths` at most 1, an enum's `members` not empty,
  `valueType` and `inputTypes[]` not empty, `inputDigest` 64 hex digits)
  still hold.

## 0.33 — Exact Rational numeric model

Adds required `numericModel: "exact-rational-v1"`. Numeric type references include Rational; fractional operations and all grids retain it. Explicit exact conversions select bounded storage.

## 0.32 — 2026-11

- Measured owner, module and system `evidence` records contain coverage counts, mutation counts, CC and typed source-outcome references.
- JSON includes every mutation variant, its verdict and actual sampling provenance. Pages show counts and trust totals; zero variants says "no variants".
- Matrix arrows carry typed row and claim `references`.
- References identify the original recorded host, entry and kind. Checked-declaration mutation owners retain `check:` identities apart from same-named functions.
- `sampledEquivalence` replaces the retired `acceptedSurvivor` trust kind.
- The independently versioned mutation baseline moves once to 0.4, with typed verdicts and sample data. Retired acceptance keys are rejected.

## 0.31 — 2026-11

- Every module carries `outcomeOwners`, with each executable owner's target, kind and CC. Verified builds also record measured line and outcome counts.
- Matrix arrows carry `requiresEvidence`; plain arrows remain visible and owe no evidence.

## 0.30 — 2026-11

Forall claim scope (#1310).

- Schema descriptions now state that `forallClaims[].bindings` is the claim's
  complete scope (#1310). A binding can take its type from its uses, so an
  omitted `type` does not always mean that it inherited a parameter type.

The `private` modifier (#1247).

- Every function, type alias, trait, union, enum, error, shape and entity
  carries a required `visibility`. A type is `public` or `private`. A `pure`
  or `contextual` function is `public` or `private`. An `extern` stays
  `public` or `internal` (ADR-0005); before 0.30 only an extern had the field.
- A private declaration stays in its module's arrays, marked `private`.
- A private function has `requiredHappyPaths: 0`; a public body retains `1`.
  Rejection counts include valid caller evidence when the build supplies it.

## 0.29 — 2026-10

Record rejections (#751, ADR-0041).

- A shape's and an entity's check gains `rejection` and `message`, as a type
  alias's did in 0.28: the rejection the check raises, scoped to the record
  when the name is its own (`Account.Overdrawn`) or the declared member it
  names, and the check's message. A function's and a transition's check still
  carries neither.

## 0.28 — 2026-10

Alias rejections and the landing gate (#751, ADR-0041, ADR-0042).

- A type alias's `rejects` is removed: no source could write a Result-bearing
  alias, and the syntax tree no longer has one.
- A type alias's check gains `rejection`, the rejection the check raises
  (`WireId.OutOfRange`, or the declared member it names), and `message`, the
  check's message. The message is not a payload.
- A function's `rejects` is the clause as written, with several channels
  joined by ` | `. The new `rejectsChannels` lists each channel in order, and
  is present exactly when `rejects` is.
- `moduleVcClaim` gains `aliasLanding`, mirroring the new runtime claim
  family: one row per value that lands at a constrained alias and that the
  build does not judge as a constant. A landing whose checks the function
  does not all declare as rejections owes a proof that it passes them; one
  whose rejections the clause carries is read only for a sure failure.

## 0.27 — 2026-10

A union gains a required `cases` array (#1241, D8): every case in the order
the declaration lists them, each a `unionCase` with its `name` and a `kind`,
`type` for a case named by an existing type (with the `type` it holds) or
`inline` for a variant the union declares (with its `fields`). `variants`
keeps the inline cases alone, so a consumer of 0.25 reads what it read.

`projection` is retired (#744). A read model is a shape's `transitions`
block that takes its event union's facts, and its facts and rows already appear
in that shape's `transitionGraph`. A module object no longer carries a
`projections` array, the `projection` definition is gone, and a
`requirementAnchor` no longer carries `projection`: a `verification` anchor
names its owner by `function` or `shape`. A `transitionGraph` gains
`init`, the record a block's `init { … }` seeds, which a projection's `init`
carried until then. A `handles` group gains `members`, which a projection's
handlers carried: each fact as written, with its `binding`, and its `arrows`
as the Markdown page's fact rows show them, each with `from` (the states it
is taken from, or `_` on a whole record), `any` for an arrow written from
`_`, `to` or `unchanged`, its `with` updates, `when` and `checks`. Until
then a whole-record read model's artifact named its facts and nothing they
do.
A whole record's `transitionGraph` gains `commands`: each command with its
`params` and its `arrows` (`from`, `any`, `unchanged` or `with`, `when`,
`checks`, `fulfills`) and its `otherwise`. Its arrows start from `_` and
enter no state, so no `transitions` edge names them, and until then the
artifact left a whole record's commands out.
A fact member's arrow gains `uncertified` when the solver could not state
the guards of its chain, as a coverage cell's `uncertified` says of a
command's.
A `verifyAssertion` gains `from`, the state a row of facts names to
fold from (`[Ev.Refund] from Paid is Refunded`); its `inputs` then hold the
sequence alone.
A transition's rationale (§3.6.3) reaches the artifact:
- A `transitions` edge gains `because`, the rationale its arrow states with
  `because "…"` right after it (a fact's arrow included).
- An edge also gains `transitionBecause`, the rationale its transition's
  header states (`Name because "…" { … }`).
- A whole record's command gains `because` from its header, and each of
  its arrows gains `because` from the arrow.
- A fact member's arrow gains `because`.
A union's type cases (#744, #1241 D8) appear in a `transitionGraph` by
the name of their type, with no new field: as states in
`transitionCoverage`, `startStates`, `finalStates`, an edge's `from` and
`to` and a fact arrow's `from`, and as members of a `handles` group in its
`facts` and `members`. An edge into a type case names the type case, not
the value the arrow writes.
A source written as a pattern that binds (#744, #1241 D16: `Hold h`,
`Booked(g)`, `Hold { Until: u }`) reaches the artifact as written, since
the guard and the checks read its names: a fact member's arrow gains
`patterns`, keyed by state; a `transitions` edge, of a command or of a
fact, gains `pattern` for the source its `from` names; and a
`transitionCoverage` arrow gains `pattern` for its cell's state.

## 0.26 — 2026-10

Guarded arrows (#744). A `transitions` edge carries `when`, the rendered
guard, when its arrow is guarded; the arrows of one transition are read top
down and the first whose guard holds is taken. A `transitionGraph` gains an
optional `otherwise` array: for each guarded chain closed by
`otherwise rejects E.Member`, the source (`init` for a creation chain), the
transition's `name` and the rendered `rejects` value. `moduleVcClaim` gains
`transitionArrowReachability` and `transitionFallthrough`, mirroring the two
new runtime claim families. A `transitionGraph` gains an optional
`forallClaims` array in a function's `forallClaim` shape: the block's
`verify … forall` claims, each about one transition over its parameters and
the state, with the outcome filed under the declaring union, shape or entity.

The coverage matrix (#744). A `union`, `shape` or `entity` with a
`transitions` block gains an optional `transitionCoverage` array beside its
`transitionGraph`: one cell per state (`init` first when a command enters
from it) and command the command takes part in, with `allowed`, the
state's chain as `arrows` (`to`, `unchanged`, `when`), the `otherwise` value
the chain falls through to, and `uncertified` when the solver could not
state the chain's guards. The Markdown page prints the same cells as a
"Commands by state" table. The addition is optional and lands before 0.26
ships, so the version stays 0.26.

Facts and read models (#744). A `transitionGraph` gains an optional
`handles` array, one object per `handles` group with its `union`, its
`rejects` union when it has one, and the `facts` its members name, and an
optional `wholeRecord`, true for a shape's or an entity's block with no
field. A fact arrow with a target is an edge whose `name` is its variant.
The additions are optional and land before 0.26 ships, so the version stays
0.26.

## 0.25 — 2026-10

One `transitions` construct (#744). A `transitionGraph` describes a union's
own transitions block as well as a shape's or an entity's, so a `union`
object gains an optional `transitionGraph`. The graph's array of claims
that no arrow may make is renamed `never`, after the keyword, and each claim
carries `ever`: true for `never ever` (no route of any length), false for
`never` (no single arrow). The graph gains `startStates` (the states `init`
enters) and `finalStates` (the states no arrow leaves, which `IsTerminal`
answers for). A transition's `from` is `init` for a creation arrow, and an
arrow written `=> unchanged` carries `unchanged: true` with `to` equal to
`from`. A `variant` is no longer marked `injected` for a transition block:
the block refuses a state it lists no arrow from with its own `NotAllowed`,
outside the author's error union. A `requirementAnchor`'s `shape` can name a
union.

A verify assertion gains an optional `inputTypes` array, the inferred type of
each input, and its `expected` an optional `valueType` for an `equality` or
`rejects` value. An example's assignment gains an optional `valueType`
(#1241, D5). Each is the type the typing pass gives the value, as a program
writes it, so the artifact shows what the compiler, the editor and the proof
read.

## 0.24 — 2026-10

Modules gain a required `trust` array (#1047): what the module's claims rest
on. Each `trustEntry` has a `kind` (`externReached`, `refused`, `sampled`,
`contextualDefault` or `acceptedSurvivor`), the `declaration` it is about, the
`subject` it rests on, and a `reason` when one is stated. An accepted mutation
survivor is an `acceptedSurvivor` entry (#776).
The artifact stays the same bytes for the same source and baseline.

A function gains an optional `because` string, an extern's justification
(#1046), and an optional `obligations` object on every function with a body
(#204): the summary line, the happy-path rows against the requirement, and the
rejection kinds against the ones a row demonstrates.

## 0.23 — 2026-10

The optional `generatedAt` timestamp is removed, so the artifact is the same
bytes for the same source (#922).

## 0.22 — 2026-10

A forall claim's `status` gains `skipped`: a claim the run did not
discharge, because a verify row of the same function failed or did not run.
The row failure already fails the build, and the universal claims of logic
known to be wrong would spend solver time for no verdict (#922).
`trulic compile` always omits `generatedAt`; the `--deterministic` flag that
omitted it is removed.

## 0.21 — 2026-10

A `verify … forall` block replaces the `proof` and `conjecture` blocks (#922).
A function's `proofs` and `conjectures` arrays are gone. One `forallClaims`
array of `forallClaim` objects (the former `propertyBlock` shape) takes their
place. A forall claim's `status` is a `forallStatus`: `proven` when Z3 proved
it, or `sampled` when Z3 refused and the sampler held. A `sampled` status
carries `sampleCount`, the number of cases the sampler ran. `failed`,
`refused` and `unverified` are unchanged. The example rows of a `verify`
block without `forall` keep `verificationStatus`. A `requirementAnchor` loses
the `proof` and `conjecture` kinds and fields: a forall block's `fulfills`
anchor is a `verification` anchor that names the block.

A forall claim's `status` gains `skipped`: a claim the run did not
discharge, because a verify row of the same function failed or did not run.
The row failure already fails the build, and the universal claims of logic
known to be wrong would spend solver time for no verdict (#922).
The optional `generatedAt` timestamp is removed, so the artifact is the same
bytes for the same source; the `--deterministic` flag that omitted it is
removed too.

## 0.20 — 2026-10

An `example` object gains an optional `type` string: the type written after
the example's name, such as `Box<Integer>`. A generic shape's or entity's
example must spell its type arguments (#700), so the artifact shows which
instantiation the example builds.

## 0.19 — 2026-10

A projection's `verifications` objects gain an optional `fulfills` array, as
the function and `transitionGraph` ones already carried, because a verify
header now takes the clause (#978). A `requirementAnchor` of kind
`verification` names exactly one owner: `function`, `shape` (a transitions
block) or the new `projection`.

## 0.18 — 2026-10

Modules gain a required `enums` array (#353). Each entry carries the
declaration's `name`, `docs`, and `members`; each member carries its
effective `value` (the written discriminant or the host numbering) and,
when declared, its `alias` wire string.

## 0.17 — 2026-09

Type aliases gain a required `verifications` array with their direct construction rows (#753).

## 0.16 — 2026-09

Examples, named transitions, and verify blocks gain optional `docs` fields.
The fields preserve documentation from nested `///` comments (#742, #754).

## 0.15 — 2026-09

An opted-in verified proof gains `assumptionEvidence`. The Markdown emitter
shows the same per-obligation evidence below the proof. The field is absent
when collection is disabled. An unavailable evidence solve reports that state
without claiming that the assumptions are clean (#899).

## 0.14 — 2026-09

### 2026-09 — Per-claim status for transition and projection claims (#787, #504)

- The `verifications` objects under `transitionGraph` and under `projection`
  gain an optional `status`, the same `verificationStatus` enum the function
  tier already carried. #504 deferred this because there was no doc-artifact
  anchor to attach a status to; #519 shipped the anchor (names and rows) and
  left the status out. This fills it.
- **Why it had to land:** the module index folds every claim the verification
  driver files rows for, including these two tiers, so an artifact could
  report a module as `failed` while carrying no status on the claim that
  earned the verdict. ADR-0024's rule is to widen the per-claim surface rather
  than silence the summary.
- **Version bump 0.13 → 0.14.** Both objects are `additionalProperties: false`,
  so a `0.13` validator rejects an artifact carrying the new property. The
  change is not backwards-compatible under the schema, and the header rule
  ("Any change MUST bump the top-level `version` field") is unconditional.

## 0.13 — 2026-07

### 2026-07 — Decision-table module-VC claims (#394)

- The `moduleVcClaim` enum gains `decisionTableCoverage` and
  `decisionTableReachability` (#394), mirroring the two new runtime
  `VerificationResult.Claim` members (verification-result schema 0.2). Present
  only when `kind` is `moduleVc`.
- **Version bump 0.12 → 0.13.** `moduleVcClaim` is a *closed* enum, so a `0.12`
  validator rejects an artifact carrying either new member — the change is not
  backwards-compatible under the schema, and this schema's header rule ("Any
  change MUST bump the top-level `version` field") is unconditional. The earlier
  no-bump call (documented under 0.12) misread that rule by treating a closed-enum
  extension as additive-compatible; it is not. Mirrors the runtime
  verification-result 0.1 → 0.2 bump that added the same two claim members.

## 0.12 — 2026-07

### 2026-07 — Optional check labels + stable check anchors (#210)

- `checkClause` objects gain two optional properties: `label` — the author's
  chosen label when a check is written `check "at-least-18" value >= 18 …` — and
  `anchor` — a stable fragment addressing the check (`#/types/Age/check/at-least-18`
  when labelled, `#/types/Age/check/0` positionally when not). `anchor` is
  always emitted; both are kept **optional** (not `required`) so artifacts and
  consumers predating this addition stay valid under `0.12`. `label` is omitted
  when the check carries none. Additive and non-breaking — no version bump.

- `transitionGraph` gains two optional properties (#504): `capabilities` — the
  transitions block's `using [...]` clause — and `verifications` — its
  transition-level `verify` blocks (same shape as function verifications,
  minus per-claim status). Previously a shape verified exclusively through
  transition verifies documented zero verified behavior. Both are omitted when
  absent, so artifacts without them round-trip identically.
- `shape` and `entity` objects gain an optional `tags` array (#408): type-level
  tag applications rendered in full (e.g. `@DataOwner(Team: "Compliance")`) so
  governance owners are visible. Omitted when the type carries none.
- `shape` and `entity` objects gain an optional `implementBlocks` array (#408):
  the trait-field alias mappings (`implement Trait { Field = Source.Path }`)
  documenting how the type satisfies a trait contract. Omitted when absent.
- Example assignments are now `exampleAssignment` (ADR-0017, #406): either the
  existing `{ path, value }` pair or `{ path, redacted: true }` when the target
  field carries `@Secret` or any `blocks [...]`-bearing tag. The value is
  withheld — never serialized — and the assignment is flagged rather than
  omitted so consumers can tell "redacted" from "absent". Verify/proof/
  conjecture `inputs` bound to a redacting-tagged parameter render as
  `[redacted]`. This redaction is always on and non-configurable; `@PII`
  renders as-is.

## 0.11 — 2026-06

### 2026-06 — Injected error variants surfaced in the error surface (#380)

- An `error` object's `variants` array now includes variants codegen injects
  into the emitted type: `Unexpected` on any union an `extern` rejects
  (exception-safety boundary), and `InvalidState` on any union a transition
  block rejects (#415). Each injected variant carries `"injected": true` so a
  consumer can distinguish it from the source declaration. Previously the
  artifact listed only declared variants, understating the real (and verified)
  error surface a host must handle. Errors with no injected variants are
  unchanged.

## 0.10 — 2026-06

### 2026-06 — Boolean predicates in `is { … }` verify patterns (#290)

- Verify pattern items (`pattern`-kind `expected.fields`) may now be Boolean
  predicates as well as `Path: Value` equalities. A predicate item emits as a
  single `{ "predicate": "<rendered expression>" }` object (e.g.
  `{ "predicate": "Total > 50.00" }`) instead of the `{ "path", "value" }`
  pair. Existing equality items are unchanged, so artifacts without predicates
  round-trip identically.
- The `verifyPatternItem` definition is a strict `oneOf`: each branch forbids
  the other's keys, so an item is either `{ path, value }` or `{ predicate }`
  and a mixed object validates against neither.

## 0.9 — 2026-06

### 2026-06 — return-type tags and negated tag expectations (#117)

- `function` gains an optional `returnTags` array: the `@Tag` applications
  declared on the function's return type (`): @Tag Type`). For bodied
  functions these are the checked declassification contract (TRULIC2046);
  for extern functions they are the trusted output tags of the host
  implementation. Present only when the function declares return tags.
- Verify expectations gain an optional `notTagged` boolean sidecar:
  present (true) when the expectation is the negated `is x not tagged [@T]`
  form, which asserts the absence of the listed tags. Omitted for the
  positive `tagged [...]` form, so existing artifacts are unchanged.
- Tag-governance application sites gain two target kinds: `return` for
  return-type annotations and `variantField` for union/error variant
  fields (located as `Variant.Field`), which can now carry tags.

## 0.8 — 2026-06

### 2026-06 — emit namespace surfacing (ADR-0006, #306)

- `module` gains an optional `emitNamespace` string: the C# namespace
  generated code lands in when a namespace prefix (file-level `namespace`
  clause or trulic.json `namespace_prefix`) moves it away from the module
  name. Present **only** when it differs from `name`. The module `name`
  remains the identity used by imports, `fulfills`, and the
  `referenceIndex` — `emitNamespace` is purely a host-binding annotation.
- The schema pins `version` with `const` and the module object sets
  `additionalProperties: false`, so a validator using the `0.7` schema will
  reject a `0.8` artifact carrying `emitNamespace`. Consumers must update to
  the `0.8` schema; the `version` bump signals exactly that.

## 0.7 — 2026-05

### 2026-05 — extern visibility + impl binding (ADR-0005, #307)

- `module` gains an optional `implPaths` array: the host C#
  implementation file(s) bound to an `extern module` via its
  `impl "…"` clause, relative to the declaring `.trulic`. Present only
  on extern modules that declare the clause.
- `function` gains an optional `visibility` enum (`"public"` |
  `"internal"`), emitted only for `extern` functions — the only
  declaration kind with a visibility concept today. A bare `extern` is
  library-internal; `public extern` is host-callable. Absent on
  `pure`/`contextual`, which consumers treat as `public`.
- Both additions are optional *fields*, but the schema pins `version` with
  `const` and sets `additionalProperties: false` on module/function objects, so
  a validator using the `0.6` schema will **reject** a `0.7` artifact carrying
  `implPaths`/`visibility`. Consumers must update to the `0.7` schema to
  validate post-#307 artifacts; the `version` bump signals exactly that.

## 0.6 — 2026-04

### 2026-05 — `requirementAnchor.kind` gains `"moduleVc"` (backwards-compatible addition)

- `requirementAnchor.kind` accepts `"moduleVc"` so requirements coverage
  rendering can reflect `fulfills` claims on whole-module verification
  conditions (ADR-0003, #201). Module VCs are synthesized by the
  compiler — not authored — but they can still satisfy a `fulfills`
  edge through the proofs-as-axioms link (a `Verified` `proof` whose
  module-VC consumers cite it transitively fulfil any requirement the
  proof claims). Correction 2026-12-06 (#1565): no module VC cites a
  proof (ADR-0003), so no build wrote this edge; 0.34 removed the anchor.
- The companion `moduleVcClaim` field on `requirementAnchor` carries
  one of `rejectionCompleteness`, `invariantPreservation`,
  `checkSatisfiability`, `matchExhaustivenessUnderGuards`. It is
  emitted only when `kind == "moduleVc"`.
- The runtime `VerificationResult` schema extensions for the witness
  shape (`Witness`, `Reason`, `ConsumedSymbols`, `ConsumedProofs`)
  belong to the runtime result. This version of the doc artifact omits them.

### 2026-05 — `function.proofs` / `function.conjectures` arrays (backwards-compatible addition)

- Each `functions[]` entry can now carry `proofs[]` and `conjectures[]`
  arrays describing the `proof` and `conjecture` blocks introduced for
  property-based verification (#200, §6.9 / §6.10 of the language
  reference). Both arrays share the `propertyBlock` shape: a `name`,
  a `bindings[]` list of `forallBinding` entries (each carrying `name`
  and optional `type` — omitted when the binding inherits the
  enclosing parameter's type), an optional `where` predicate, an
  `assertions[]` list reusing the existing `verifyAssertion` shape,
  and an optional `fulfills[]`. Per-block `fulfills` entries also fold
  into the function-level `fulfills` so a single sweep surfaces every
  claim the function owns.
- Verify-row `expected` objects gain an optional `comparisonOp` field
  taking one of `!=`, `<`, `<=`, `>`, `>=`. Proof and conjecture rows
  use it to surface ordering operators (`(item, rate) <= item`)
  without changing the primary `kind: "equality"`. Verify rows always
  use the default `==` and omit the field, so existing artifacts stay
  byte-identical.
- Both arrays are emitted only when the function declares them. The
  fields are declared optional in the schema for backwards
  compatibility with artifacts produced by compilers predating them;
  the current compiler emits them whenever the source uses `proof` or
  `conjecture` blocks. No version bump.

### 2026-05 — `module.isExtern` field (backwards-compatible addition)

- Each `modules[]` entry now carries an `isExtern` boolean reflecting
  whether the source was declared `extern module Foo` (ADR-0001). The
  field is declared optional in the schema for backwards compatibility
  with artifacts produced by compilers predating it; the current
  compiler always emits it.
- This is a purely additive change to a non-required field. No version
  bump: existing 0.6 consumers that ignore unknown fields continue to
  work; consumers that want to surface the distinction can now do so
  without re-parsing source.

### Initial 0.6 — governance views

Adds derived governance views so renderers can produce Requirements
Coverage and Tag Governance pages without traversing the per-module
bodies themselves.

- New top-level `requirements[]` — one entry per unique identifier
  referenced by a `fulfills` annotation anywhere in the module graph.
  `fulfills(...)` accepts arbitrary external ids (e.g. `REQ-*`,
  `SPEC-*`, `GH-*`, `JIRA-*`), so the view is not restricted to a
  specific prefix. Each entry's `fulfilledBy[]` lists every site that
  claims to fulfil it: `kind: "function"` (function-level
  `fulfills`), `kind: "verification"` (per-verify-block `fulfills`),
  and `kind: "transition"` (arrows in a shape or entity `transitions`
  block). Sorted deterministically by `(module, kind, function,
  verification|shape, transition)`.
- New top-level `tagGovernance[]` — one entry per tag name the graph
  mentions. Combines: every `declaredIn[]` site (with its
  `propagates` flag and `blocks[]` capability list), every
  `appliedTo[]` site (`target` is one of `field`, `param`, `shape`,
  `entity`, `assertion`), and `propagatesThrough[]` — the
  fully-qualified functions a propagating tag's input parameters flow
  through. Tags applied without a matching declaration still appear
  (with empty `declaredIn[]`) so drift is visible to governance
  tooling.
- Both new arrays are always emitted; empty arrays stand in for "no
  fulfils in the repo" / "no tags in the repo".

## 0.5 — 2026-04

Adds cross-module navigation metadata so renderers can build a linked
site without re-parsing source.

- New top-level `referenceIndex[]` — one entry per cross-module type
  reference with fields `module`, `name`, and `referencedBy[]`.
  Deterministically ordered by `(module, name)`. Scope: cross-module
  **type** references only; function-call references would require full
  name resolution to distinguish a module prefix from a union-variant
  accessor (`OrderStatus.Draft`) and are deliberately deferred.
- New per-module `imports[]` array — each entry carries `module`, an
  optional `alias` (emitted only when the import explicitly declared
  one), and an optional `symbols[]` list (emitted only for selective
  imports like `import Foo.Bar { A, B }`).
- Both new arrays are always emitted; empty arrays stand in for "no
  cross-module references" / "no imports" so consumers can iterate
  unconditionally.

## 0.4 — 2026-04

First locked version. Covers every construct emitted by the current
compiler. Top-level shape:

```
{
  "version": "0.4",
  "generatedAt"?: <iso-timestamp>,
  "modules": [
    {
      "name": <module-name>,
      "rationale"?: <raw-text>,
      "tags": [...],
      "types": [...],
      "traits": [...],
      "unions": [...],
      "errors": [...],
      "shapes": [...],
      "entities": [...],
      "functions": [...],
      "projections": [...]
    }
  ]
}
```

Highlights:

- `rationale` is the raw body of a `rationale { ... }` block with CRLF /
  CR normalized to LF and a common-prefix dedent applied.
- Type / shape / entity `checks[]` entries carry `condition`, `rejects`,
  and optional `because` rationale text.
- Shape/entity `transitionGraph.transitions[]` entries carry per-arrow
  `checks[]` (with `because`) and `fulfills[]` references.
- Function `verifications[].assertions[]` entries carry full content: an
  `inputs` list plus an `expected` object with a primary `kind`
  (`equality` / `pattern` / `rejects` / `unknown`) and optional
  `emits` / `taggedWith` sidecars for compound forms.
- `projections[]` entries carry an `init[]` array of field assignments
  and a `handlers[]` table with event / binding / body-size.
- `generatedAt` is omitted when the CLI is invoked with
  `--deterministic` so committed artifacts round-trip byte-identically.
