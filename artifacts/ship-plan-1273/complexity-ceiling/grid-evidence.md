# C3: independent owner and source-root grid

Repair base 8f41bffe5423518b270104aeeba4d029482b37d0; underlying pinned base b3441358f76d127e98e079656777780375732621 remains unchanged.

## Independent populations

ComplexityOwnerGridTests reads every return of ParseDeclarationAfterModifiers and resolves its parser helper's declared AST return type. The ten module-level declaration kinds are independently derived from the parser, then checked against the classified population. An unfamiliar return shape/type fails. This population does not use DocOutcomeOwners, CheckOwners or TransitionOwners. The separate fourteen-record AST census also includes ModuleDecl, ImportDecl, FieldDecl and ParamDecl as structural records.

Five module-level kinds carry executable owners: FunctionDecl, TypeAliasDecl, ShapeDecl, EntityDecl and UnionDecl. EnumDecl, ErrorDecl, TagDecl and TraitDecl are declarative; ProjectionDecl is retired and analysis drops it. Unchecked data declarations and both bodyless extern visibilities explicitly produce no owners. FunctionKind is independently bounded at Pure/Contextual/Extern. Public/private source visibility is crossed; Internal is an extern-only visibility and is checked with the bodyless exclusions.

A separate census scans node-bearing public properties of all five governed declaration types plus CheckClause, TransitionArrow, TransitionEntry and TransitionsBlock. It includes nested generic/array node containers and refuses unfamiliar properties instead of filtering by the expected names. The 53 current boundary properties include structural/metadata carriers as well as executable roots. Parameters, type references, docs, tags, examples, verify/forall blocks, patterns and never declarations are not executable owner bodies; container members route to the tested roots. Shared record init seeds lie outside a local handler/command body and do not acquire a new owner in this change. Existing binder convergence gates cover expression interiors; retained CC/BranchSites tests cover lambdas, callee exclusion, boolean spines, dead/shadowed arms and nested tables.

## Axes and exact counts

| Axis | Complete covered population |
|---|---|
| Declaration | Function 48; alias 16; shape 100; entity 100; union 72 |
| Form | Pure 24; Contextual 24; checked data 40; command 136; facts 112 |
| Visibility | Public 168; Private 168 |
| Decision | Linear 86; if 86; match 86; table 78 |
| Root | Body 16; check condition 84; check rejection 84; target 48; guard 48; update 32; command fallback 24 |
| Threshold relation | 1,008 theoretical cells; 24 have maximum 0 and cannot express a positive ceiling; 984 valid cells: 312 above, 336 equal, 336 below |

The 336 source cases assert exact independent target/declaration/kind/location/CC tuples, then exact diagnostic counts and severity/location at every applicable threshold. CC expectations come from the authored expression forms and root semantics, never the measured descriptor. Locations come from source markers before parsing, including private modifiers and group/command headers. The six-family descriptor-to-itself test is replaced by this stronger population and grid.

## Explicit omitted sub-cubes

The full chosen owner/root/visibility/decision product has 368 cells. Exactly 32 source cells are excluded:

- Eight direct-field table-input cells: shape/entity checked declarations x check condition/rejection x public/private x table. The parser requires a value-name table input and refuses the direct type-name-spelled field. Linear/if/match remain crossed there; alias value-name tables remain covered. Fact tables use whole-event named patterns and remain included. No claim covers a table reached through an additional lambda/local-binding construction on those check surfaces.
- Twenty-four fact-entry otherwise cells: union/shape/entity x public/private x four decisions. Current fact syntax rejects otherwise and permits rejection through checks. No new syntax is introduced. FallbackPayloadComplexity_IsCountedOnceAndReported covers the AST field seam with plain/if payloads and one/two guarded arrows; it does not claim parsed fact-fallback execution or fact-binder scope. The nested AST payload uses a constant condition because this otherwise scope does not bind the fact value.

Separately, 24 CC-1 source cases cannot use a lower positive maximum; the gate pins these exclusions and all 984 valid threshold cells. The four inherited cases cross local/imported decoration with plain/nested local clauses. They pin both overload identities, original source locations, duplicate diagnostics at the same decorating header, namespace-prefix independence, nested update/check-rejection counts and exclusion of lender fallback bodies. A five-owner fixture pins a same-named function and checked type, two command overloads and two fact entries.

## Sensitivity and evidence

PopulationAndRootAssertions_DetectOmissionMutants removes the function declaration (zero actual owners), then replaces its nested body with a linear one (actual CC 1). Both must fail the same independent whole-owner comparison; neither failure is a parser/typing error. The repaired grid uses the existing production count owners, not a second production enumeration.

C1 has a separate eight-case red control against the retained unfixed Compiler binary: four nested cases fail exact CC, four plain controls pass. This detects omission of command/fact fallback roots and verifies once-per-entry counting across multiple arrows. r1-unfixed-binary.json identifies both binaries. The old retained binary predates this repair; it is not represented as an exact clean 8f41 build. Only the test output's Compiler.dll was swapped, restored in finally, and its restored hash checked. Production source and the Verification/test assemblies stayed unchanged during that control.

See validation.md for native counts and fixture corrections. Early malformed fact syntax/scope and direct-field table fixtures are not claimed as regression evidence. All archives preserve original native reports. Independent review round 1 is spent; this repaired batch still needs its scoped re-check.
