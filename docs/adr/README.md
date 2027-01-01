# Why Trulic works this way

Trulic expresses the business rules of an application. The host owns I/O, persistence and orchestration.
These records explain the choices behind that boundary and the constraints that could change them.

For supported constructs and limits, use the [language reference](../language-reference.md).
For examples, start with the [usage guide](../guide/README.md).
The [glossary](../../CONTEXT.md) defines the terms used here.

Each record keeps its original number, date and link. Git preserves earlier versions.
The [contributor instructions](../../AGENTS.md#decision-records) explain when to add or revisit a decision.

## Language and domain boundaries

- [0001. Keep domain primitives in extern modules](0001-extern-restricted-to-extern-modules.md)
- [0005. The library supplies an extern and controls who can call it](0005-extern-host-implemented-not-host-callable.md)
- [0011. The host supplies every declared capability](0011-capabilities-required-host-supplied.md)
- [0015. Keep business policy in domain patterns](0015-stdlib-boundary-extern-only-core.md)
- [0016. Run verification separately from the .NET build](0016-verification-channels-not-dotnet-build.md)
- [0017. The language reference describes what ships](0017-spec-honesty-cuts-and-rejections.md)
- [0050. Give each project an explicit boundary](0050-projects-references-and-workspaces.md)
- [0058. Keep the domain library separate from host code by default](0058-standalone-domain-library-boundary.md)
- [0117. Keep business answers separate from verification](0117-business-decisions.md)
- [0119. Review each target of a business decision](0119-review-business-decisions.md)
- [0126. Ask about an input independently of its result](0126-generated-questions.md)

## Names, calls and expressions

- [0006. A namespace prefix preserves the module name](0006-emit-namespace-prefix-not-replacement.md)
- [0014. A module has one identity across hosts](0014-module-identity-and-folder-derived-names.md)
- [0030. Resolve a call in the scope that uses it](0030-a-call-head-is-a-spelling-not-a-call.md)
- [0038. Give each built-in type one spelling](0038-one-spelling-per-built-in.md)
- [0055. Reserve words only where the grammar needs them](0055-contextual-keywords-and-ternary-conditional.md)
- [0056. Give statements and list items different separators](0056-statement-and-item-list-separators.md)
- [0057. Distinguish an unused name from a misspelled case](0057-binding-use-and-repeated-let.md)
- [0060. Give a lambda one parameter list and one result](0060-lambda-parameter-lists-and-block-bodies.md)
- [0070. An import list limits qualified names too](0070-an-import-reaches-only-what-it-lists.md)
- [0071. A module constant has one value for the build](0071-module-constants.md)
- [0072. Evaluate operands once in source order](0072-operands-run-once-in-source-order.md)
- [0082. Call declared functions by name](0082-call-declared-functions-by-name.md)
- [0083. Bind labelled arguments by name and evaluate them in source order](0083-bind-call-arguments-by-name.md)
- [0141. Let the input bound a structural fold](0141-structural-folds.md)

## Values, decisions and transitions

- [0009. A proof must rule out defects on its domain](0009-defects-throw-verified-means-defect-free.md)
- [0013. Name the fields of a multi-field variant](0013-arity-based-variant-construction.md)
- [0020. Compare bytes by content at every depth](0020-bytes-compares-by-content.md)
- [0021. An entity's identity determines sameness](0021-sameness-is-entity-identity.md)
- [0027. Let a rule construct a map in source](0027-map-construction-without-entries.md)
- [0033. Prevent writes through a byte value](0033-bytes-is-an-immutable-value-type.md)
- [0036. Check orderability before a map or sort needs a comparison](0036-orderable-values-for-maps-and-sort.md)
- [0039. Put transitions and refusals on the state they govern](0039-transitions-on-the-state-type-never-claims-and-a-block-owned-refusal.md)
- [0040. Read pattern names the same way at every depth](0040-one-pattern-grammar-read-by-case.md)
- [0041. Treat entry into a constrained alias as a call that can reject](0041-a-landing-is-a-call-that-can-reject.md)
- [0042. Require proof where an alias rejection cannot propagate](0042-an-unproven-landing-does-not-build.md)
- [0053. Separate creation, changes and restoration](0053-domain-governance-explicit-restoration-and-living-docs.md)
- [0069. Declare the rejections of function checks](0069-a-function-check-declares-its-rejection.md)
- [0078. A list lookup returns an option](0078-list-lookups-return-an-option.md)
- [0081. Use one decision construct for one or several inputs](0081-match-decides-over-one-or-more-inputs.md)
- [0122. Let the input types select a transition's overload](0122-the-input-types-select-the-overload.md)
- [0130. Share a union’s transition graph](0130-share-a-unions-transition-graph.md)
- [0139. Keep absence and order explicit in collection and text operations](0139-collection-and-text-operations.md)
- [0140. Give a set the same order as map keys](0140-ordered-sets.md)

## Numbers, time and text

- [0007. Exclude floating point from domain values](0007-no-floating-point-types.md)
- [0008. Prove arithmetic over the integers a caller can supply](0008-bounded-runtime-integers-unbounded-verification.md)
- [0022. Require an offset at the boundary of an instant](0022-host-instants-must-carry-their-own-offset.md)
- [0026. Make the locale an explicit input to case mapping](0026-case-mapping-intrinsic-with-explicit-locale.md)
- [0029. Separate instants, civil time and calendar policy](0029-replace-the-time-model-with-instant-and-zone.md)
- [0032. Order text by Unicode code point](0032-string-orders-by-code-point.md)
- [0034. Make linguistic order a capability](0034-collation-is-a-capability.md)
- [0044. Keep fractional arithmetic exact until the rule chooses a grid](0044-exact-rational-arithmetic.md)
- [0045. Let the argument determine possible time rejections](0045-temporal-rejection-kinds-follow-the-argument.md)
- [0105. Read dates and times from ISO 8601 text only](0105-iso-text-for-dates-and-times.md)
- [0106. Refuse characters that change the direction of text](0106-text-direction-characters.md)
- [0107. Print a value the same at every depth](0107-one-text-for-a-value-at-every-depth.md)

## Examples, proofs and mutation analysis

- [0002. Use one verification runtime](0002-unified-verification-runtime.md)
- [0003. Check the rules a module implies](0003-whole-module-verification-conditions.md)
- [0010. A rejection needs a reachable input](0010-witness-first-rejection-completeness.md)
- [0012. A verification must say what it observes](0012-verify-subject-keyword-and-expectation-binder.md)
- [0019. Measure which changes the evidence can detect](0019-mutation-analysis-native-model.md)
- [0028. Prove collection operations only where the model preserves their meaning](0028-list-sequence-sort-and-its-refusal-boundary.md)
- [0035. Bind an optional proof export to one build](0035-opt-in-z3-proof-artifacts.md)
- [0037. Reuse the results of mutation rows](0037-mutation-variants-share-one-load-and-a-cache.md)
- [0065. Require evidence for each sampled assertion](0065-evidence-for-each-sampled-assertion.md)
- [0067. Apply one minimum verification standard to every module](0067-one-verification-standard.md)
- [0073. Put a function's verification last inside its body](0073-a-functions-verification-goes-last-in-its-body.md)
- [0080. A row checks what it says it compares](0080-a-row-checks-what-it-compares.md)
- [0087. Check fields inside event and rejection payloads](0087-a-payload-holds-pattern-items.md)
- [0090. Observe rejections before they restrict a claim](0090-rejection-claims.md)
- [0091. Carry state through a concrete history](0091-verify-histories.md)
- [0092. Deliver keyed facts in one transaction](0092-one-transaction-for-keyed-facts.md)
- [0095. Share a pure call within one sample](0095-reuse-in-samples.md)
- [0096. Count distinct inputs for each check](0096-exploration-inputs.md)
- [0097. Explore extra inputs on request](0097-opt-in-exploration.md) (superseded by [0102](0102-default-exploration.md))
- [0098. Share the exploration budget across open questions](0098-exploration-budget.md)
- [0099. Repeat the original failure before a reduction](0099-replay-original-input.md)
- [0100. Choose examples by the gaps still open](0100-example-suggestions.md)
- [0101. Start each history at a legal entry](0101-transition-histories.md)
- [0102. Check extra inputs on every build](0102-default-exploration.md)
- [0132. Search every state of a machine from its legal starts](0132-search-every-state-of-a-machine.md)
- [0103. Generate each input from its type and its checks](0103-exploration-values.md)
- [0128. Compare two rules on the same named inputs](0128-compare-two-rules.md)
- [0131. Separate revision replay from evidence and approval](0131-replay-across-revisions.md)
- [0133. Show a limit that Trulic finds apart from what the author requires](0133-discovered-limits.md)
- [0137. Check a change against an independent condition](0137-check-a-change-against-an-independent-condition.md)

## The .NET boundary and test tools

- [0023. Run concrete examples without a solver dependency](0023-verification-execution-package-split.md)
- [0024. Make claims visible even when the test runner skips them](0024-manifest-lists-undischarged-claims.md)
- [0025. Show verification rows in .NET test tools](0025-test-surface-on-microsoft-testing-platform.md)
- [0052. Check host inputs before a domain predicate can read them](0052-alias-default-guards-input-wire-casing-and-json-alignment.md)
- [0054. Preserve closed cases for C# callers](0054-net11-csharp15-closed-hierarchies.md)
- [0074. Check that a .NET caller supplied a value](0074-dotnet-caller-contract.md)
- [0109. Require a cast where C# puts a base value into an alias](0109-an-alias-is-entered-by-a-cast-in-csharp.md)
- [0110. Describe the errors of a parser in an OpenAPI file of its own](0110-parse-errors-in-openapi.md)
- [0113. Generate the examples of a domain library into its test projects](0113-examples-in-test-projects.md)
- [0114. Bind ASP.NET Core requests in a package of its own](0114-aspnetcore-adapter.md)
- [0116. Check a host in the test framework of its team](0116-check-a-host-in-its-own-tests.md)
- [0124. Trace calls from the selected .NET application](0124-trace-calls-from-managed-assemblies.md)
- [0136. Link host tests to the application and rule they compare](0136-link-host-tests-to-their-build.md)
- [0138. Keep private declarations out of the host API](0138-private-declarations-at-the-host-boundary.md)

## Compiler and verification runtime

- [0018. Break the compiler's dependency on its own generator](0018-bootstrap-via-checked-in-snapshot.md)
- [0031. Use the solver package from its upstream release](0031-solver-package-from-the-upstream-release.md)
- [0043. Keep pool threads alive across generated code unloads](0043-thread-pool-threads-outlive-generated-code.md)
- [0047. Use a small solver for frequent checks and retain Z3](0047-internal-smt-solver-and-z3-cross-check.md)
- [0048. Keep the written rule and its execution in separate representations](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md)
- [0049. Evaluate pure rules without a new compilation for each variant](0049-core-ir-evaluator.md)
- [0051. Preserve the author's source through a parse](0051-lossless-concrete-syntax-tree.md)
- [0104. Limit how deep code can nest](0104-nesting-limit.md)
- [0118. Check affected examples quickly from the CLI](0118-focused-cli-checks.md)
- [0125. Repeat a failure from the CLI report](0125-repeat-cli-failures.md)

## Editor and formatter

- [0004. Keep verification responsive as the author edits](0004-live-verification-lsp-integration.md)
- [0046. Give the editor immediate evidence from mutation rows](0046-live-editor-mutation-evidence.md)
- [0059. Check comment order across the whole formatted module](0059-formatter-checks-comment-order.md)
- [0085. Answer editor requests from the latest text](0085-editor-help-reads-a-draft-of-the-latest-text.md)
- [0086. Leave the result of an editor draft to the author](0086-editor-drafts-leave-the-result-to-the-author.md)

## Generated documentation and disclosure

- [0061. Attach evidence to the exact example that ran](0061-evidence-for-documented-examples.md)
- [0062. Derive both sides of a condition from the rule](0062-conditional-rule-explanations.md)
- [0063. Give each example one address within a build](0063-one-address-for-each-example.md)
- [0064. Resolve source links from the project that owns the file](0064-local-source-links.md)
- [0066. Separate tag arguments, propagation and redaction](0066-tag-arguments-and-redaction.md)
- [0068. Keep the rule, its evidence and its source together](0068-one-guide.md)
- [0121. Distinguish an attempted command from a completed transition](0121-route-evidence.md)
- [0075. Search the text that the guide shows](0075-search-the-text-the-guide-shows.md)
- [0076. Lead each module with what its build establishes](0076-lead-each-module-with-what-its-build-establishes.md)
- [0077. Protect inputs that could reveal a private decision](0077-a-protected-decision-protects-the-inputs-of-its-function.md)
- [0084. Show named calculations before the result](0084-named-calculations-in-the-guide.md)
- [0088. Distinguish event links from observed delivery](0088-event-links.md)

- [0094. Separate source access from protection of a rule](0094-guide-disclosure.md)
- [0108. Name the rules with the weakest evidence first](0108-weakest-evidence-first.md)
- [0111. Compare the evidence of two builds by what each claim says](0111-compare-evidence-by-the-claim.md)
- [0135. Give tags explicit protection and destinations](0135-tag-destinations.md)

## Distribution

- [0089. Keep one stable line while the next release develops on main](0089-release-channels.md)
- [0093. Match website claims to the stable release](0093-stable-website.md) (superseded by [0134](0134-match-each-guide-to-its-build.md))
- [0112. Bind a package to its evidence with a release record](0112-bind-a-package-to-its-evidence.md)
- [0115. Ship the language guide in the CLI](0115-the-language-guide-ships-in-the-cli.md)
- [0120. Preview release migrations before any edit](0120-preview-release-migrations.md)
- [0123. Preview project instructions before an edit](0123-project-instructions.md)
- [0127. Inspect a rule before an edit](0127-inspect-a-rule-before-an-edit.md)
- [0129. List one CLI package on NuGet.org](0129-cli-package-visibility.md)
- [0134. Match each guide to its build](0134-match-each-guide-to-its-build.md)
