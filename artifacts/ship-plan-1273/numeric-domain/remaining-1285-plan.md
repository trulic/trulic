# Remaining #1285 plan

Source: approved foundation fe42ff6cad3042279cdc0606c42f9a9d6d23f946, based on 013ceae5171cb6b94436da628ec575e9da634c0d. Read-only investigation; no current mutation remeasurement or new solver reproduction. Stored acceptance reasons are historical assertions, not current verdicts. Numeric foundation tests establish domain and mappings, not SMT equivalence.

Read: current #1285 body (comments empty), #1280 body/comments, #1254 body/comments, parent state.md and original-state.md at C:/Dev/trulic/artifacts/ship-plan-1273, recovered state-current.md, and the owner files below. The issue's old description of String/shape support is not assumed current.

## Decisions and dependencies

Keep recovered decisions: extern-only variants remain real survivors unless rows distinguish them; typed EquivalentBySampling in MutationPolicy; String samples include every compared literal in each position plus an unseen name; expand String SMT support only if necessary; migration order stays numeric type, engine, schema. Q4 requires TRULIC3006 for sampled equivalence, including effective error overrides. Unknown/refused equivalence goes to sampling; this does not change ordinary claim unknown policy (#1256).

Decide-yourself recommendation: fixed seed and 1000 cases, named in MutationPolicy.trulic, no config key. Use one reproducible shared assignment schedule for original/candidate; preserve actual measured count, seed, exclusions and truncated boundary information. Numeric seed value is an implementation constant, not a user decision. Reuse existing record/projection/equality support and defer broad datatype/String theory to #1254/#1255/#1258. #1254 requires #1049 before widening; do not silently introduce general solver widening here. Sampling still needs a bounded String generator and literal interpreter support; current raw-String refusal cannot be called sampled equivalence. No new user choice is needed for the next shared-defect slice. Revisit a concrete unsupported migration case only after reproduction establishes it.

#1280 owns per-owner counts, unchanged-declaration persistence, evidence rendering and hash work. Its baseline example already names EquivalentZ3 and EquivalentSampled. Agree typed runtime verdict/count fields before schema integration; coordinate one schema bump rather than forks. Removing Accepted also requires an explicit old-key rejection naming #1285. Baseline migration, docs schema, Markdown/JSON/HTML, trust entries and diagnostic override behavior ship together after all variants receive evidence.

## Cause and owner map

| Requirement | Owner and present boundary | Next observable |
|---|---|---|
| Shared defects | Mutation/SmtEquivalenceProver.cs synthesizes equality and calls Smt/ProofDischargeEngine.cs; Smt/SmtEncoder.cs BuildVerifiedResult calls DischargeDefectFreedom for both sides | Prove same fault-input set; compare observations only where neither faults; changed fault domain fails/refuses, ordinary forall still TRULIC3016 |
| Checks/rejections | SmtEquivalenceProver EditedCheck, preceding-check domain, compareCalleeRejections; EquivalenceWitness.cs | Retain edited-check domain and callee rejection/payload distinctions; infrastructure loss never becomes equal faults |
| Literal facts | SmtExprEncoder.DomainAxioms and SmtEncoder assumption collection | Derive only facts entailed by actual literals; duplicate data cannot acquire invented distinctness; row count exact if represented |
| Current rank rules | Compiler/Analysis/ConversionLatticePolicy.trulic RankOf is a String match, not a literal data table | Reproduce NumericJoin/ScalarStep before choosing a table-specific fix; account for String-literal refusal first |
| Closed String/shape support | SmtTypeMapping uses opaque sorts; SmtExprEncoder supports record construction, projections, with, declared equality and case recognizers, but EncodeStringLiteral refuses ordinary String | Reuse supported subset; do not infer Money equivalence from partial shape support |
| Sampling | Smt/ConjectureSampler.cs has numeric boundaries, seeded draws, checked records and loss reporting; raw String bindings refuse, and String literal interpretation requires Collation | New equivalence comparison reuses generation/interpreter ownership, adds only required bounded String/field support; distinguish samples, reject domain exhaustion, preserve exclusions |
| Verdicts | MutationPolicy.trulic, Mutation/MutationOutcomePolicy.cs, SmtEquivalenceProver EquivalenceAssessment, MutationRunner.ApplyEquivalence | Full verdict-to-outcome/denominator mapping with exact counts, including sampled witness and extern no-sample rule |
| Persistence/render | Mutation/MutationRatchet.cs schema 0.3, MutationResults.cs, IMutationRunner.cs; Cli/Build/MutationGate.cs; Compiler/CodeGen/TrustReport.cs and doc emitters | #1280 integration preserves measured figures across unchanged builds; sampled list survives incremental reload; TRULIC3006 overrides affect exit |

## Current 12 acceptances

Population reproduced by reading all Declarations[*].Accepted from unchanged mutation-baseline.json at fe42. Exact identities remain in that file and acceptance-preservation.json. Historical numbers are from #1285; expected steps below are hypotheses until targeted reproduction. Current stored parameter edit text still says String for the five narrowed variants; remap through generated variant identities, never delete to get green.

| Historical row | Declaration suffix | Op / edit / occurrence | Expected route and evidence to obtain |
|---|---|---|---|
| 1 | Examples.PropertyVerification.Abs | RelationalSwap, < to <=, 1 | Step 1; stored reason cites shared Integer.Min overflow; reproduce with direct engine and ordinary-claim negative control |
| 2 | Patterns.Money.Add | ParameterTransposition, a/b MoneyValue, 1 | Existing shape subset plus shared Decimal defect handling if sufficient; otherwise sampled record route; check currencies and rejection domain before verdict |
| 3 | ConversionLatticePolicy.NumericJoin | ParameterTransposition, left/right String, 1 | Sampled String route unless existing closed encoding suffices; String theory widening deferred |
| 4 | ConversionLatticePolicy.NumericJoin | RelationalSwap, < to <=, 1 | Step 2 concrete RankOf facts plus String support; stored reason requires distinct nonzero ranks, not arbitrary table-column distinctness |
| 5 | ConversionLatticePolicy.ScalarStep | RelationalSwap, > to >=, 1 | Same rank cause as row 4; pair distinct/equal names and zero ranks |
| 7 | ScalarArithmeticPolicy.NumericResult | ParameterTransposition, left/right, 1 | Approved type foundation; measure closed-kind swap through prover |
| 8 | ScalarArithmeticPolicy.NumericResult | ArgumentTransposition, SumResult left/right, 1 | Same closed-kind domain; preserve occurrence identity |
| 9 | ScalarArithmeticPolicy.NumericResult | ArgumentTransposition, SumResult left/right, 2 | Same domain, separate operator arm |
| 10 | ScalarArithmeticPolicy.NumericResult | ArgumentTransposition, SumResult left/right, 3 | Same domain, separate operator arm |
| 11 | ScalarArithmeticPolicy.SumResult | ParameterTransposition, left/right, 1 | Same type foundation; full 2 by 2 domain has runtime mapping evidence, solver result unmeasured |
| 12 | ScalarArithmeticPolicy.TemporalResult | ArgumentTransposition, TimelineOrderResult left/right, 1 | Follows row 13 via call; must retain imported/callee scope and rejection behavior |
| 13 | ScalarArithmeticPolicy.TimelineOrderResult | ParameterTransposition, left/right String, 1 | Sampled String route; equality and name literals plus unseen classes |

Historical row 6 RequiredTraces is absent from current baseline; preserve the historical 13-row migration inventory and document its retirement separately. There are 12 records across 8 declarations, not 12 distinct declarations.

## Sequence and validation

1. Approved foundation remains separate. Next: shared-defect equivalence, with an equivalence-only mode at existing owners. New tests independently reproduce Abs-shaped shared overflow, introduced/removed/asymmetric defects, and ordinary forall refusal. Keep check edits, preceding-check domains, callee rejections/payloads, cancellation and unknown honest. No sampler or schema changes.
2. Derive fact tests from actual RankOf implementation. Reproduce blockers before adding literal facts. Retain duplicate-value and unequal-rank controls. Avoid an invented literal-table subsystem for a match-based owner.
3. Add deterministic equivalence sampling at existing owners, including bounded literal String classes, record fields and transitive compared constants; boundary 0/plus-minus1/min/max and body constants; same arguments for both versions; shared faults agree, asymmetric faults distinguish, unknown interpreter loss stays unmeasured. Extern-tainted closure never samples host effects. Add seeded repeatability, rejection-domain, exhausted-domain and cancellation controls.
4. Integrate typed policy/outcome changes with #1280 counts, then remove acceptance schema/path with migration diagnostics and all consumers. Demonstrate sampled Decimal rendering, distinguishing input TRULIC3017, TRULIC3006 override, and unchanged-declaration persistence. Update all design restatements and root artifacts in serialized integration.

Ownership: #1277 owns SmtEncoder.Outcomes.cs, transition/dead/source-outcome/proof mapping, shared instrumentation IDs and schema figures. Shared SmtEncoder.cs/ProofDischargeEngine.cs changes need exact ownership check before edits. #1280 owns persistence/evidence/doc fields. No concurrent root mutation-baseline or docs regeneration. Parent sequences integration and independent review; no extra PR.

Relevant existing assertions: MutationProofAndEquivalenceTests has record witness, callee rejects-more/less, different rejection payload and namespace/kind controls. ConjectureSamplerTests.Refuses_RawString_PerDay1Scope and Refuses_AliasOfRawString pin current refusal; sampler boundary/record/totality suites pin generation and loss. These are inspected source assertions, not fresh execution in this planning phase.

For each slice: demonstrate regression red against unfixed source, then focused Release tests with native TRX counts/exit, source patch identity and full mapping counts. Expand only to affected proof/defect/callee suites. Native Windows only; other OS CI-only. Parent runs the full gate after integrated #1285, including baseline/docs drift, all migration verdicts, schemas, extension where relevant and final review. No remeasurement performed here, no current equivalence verdict claimed, and #1285 remains incomplete.

## Owner investigation and bounded step 1 update

Parent approved foundation fe42 independently with no findings (review-round1.md). The parent then authorized implementation of step 1. The primary #1277 checkout has no changes against the pinned base in SmtEncoder.cs, ProofDischargeEngine.cs, SmtExprEncoder.cs or SmtEquivalenceProver.cs at the ownership check. SmtEncoder.Outcomes.cs remains excluded and untouched. No overlap required serialization for these edits.

Step 1 reuses the existing CompareCalleeRejections mode: equal range-fault predicates and equal successful observations; ordinary claims keep defect-freedom. No new seam or shared transition file is required. Own-check arithmetic stays under the existing safety obligation; inlined callee checks gate only subsequent arithmetic. The runtime-domain regression additionally prevents an out-of-range Integer witness. The existing coreFallback option handles the documented bounded-linear strategy limit without changing the solver budget or ordinary claim behavior.

See step1-state.md and step1-validation.md for current implementation evidence. Only the Abs-shaped fixture is newly classified; no root acceptance is remeasured. Literal facts/String sampling/#1280 schema integration remain next, subject to parent sequence and independent review. Broad encoding widening remains deferred. Root docs and baseline integration, including superseding ADR-0019's shared-overflow refusal statements, remain explicitly outstanding under the current scope restriction.

## Sampling mechanism update

Parent independently approved step 1 at 97fca, then authorized the sampling mechanism phase. The current implementation and exact evidence are in sampling-state.md, sampling-validation.md and sampling-build-report.md. Their current migration test supersedes the planning hypotheses above: rows 1/2 are Proved and the other ten current rows are EquivalentBySampling, with no losses. The original twelve root acceptances and historical retired row 6 remain preserved; root artifacts are not regenerated.

Investigation settled step 2 at its actual cause: RankOf is match-defined, so concrete literal harvesting and the existing interpreter supply its facts. Changing Decimal's rank to equal Integer's disproves all three rank identities. No literal-table or broad String/shape encoding is needed for this migration. Money.Add uses existing shape encoding; closed NumericKind functions currently sample their String-valued outputs honestly.

The primary's 47130d11 Block projection in SmtEncoder.cs was inspected against 8a539612. It delegates to the same EncodeBlock, preserving the shared-fault mode and ordinary forall safety. There is no overlap blocker; retain that two-line repair during serialized integration. This phase leaves both shared encoder files untouched.

Independent next action is parent review of this sampling commit. Next implementation slice is serialized #1280/#1285 verdict/sample persistence and rendering, then coordinated acceptance schema/path removal and old-key rejection. It must preserve unchanged-build sample evidence, replay effective TRULIC3006 severity, show Decimal sampled evidence on all required surfaces, retire root acceptances from the preserved migration set, regenerate baseline/docs, reconcile shared restatements and run the integrated full gate. No separate schema fork, extra PR or additional encoding expansion is authorized by this bounded handoff.

## Sampling round 1 review repair

Round 1 returned CHANGES at 7078e94e for S1-1. Shared Eval now consumes binder-recorded conversions, including the declaring table of a foreign check. The original review probe and agreeing control become emitted/executed CI regressions, with a whole conversion-kind grid and a cause sweep of other storage routes. See sampling-r1-repair.md and sampling-r1-validation.md. Next action is sampling round 2 review of the repair; the serialized integration requirements above remain unchanged. Prior numeric/shared-fault approvals and historical migration evidence remain retained.

## Authorized combined persistence and evidence integration

Parent approved sampling repair 3018 and authorized combined #1280/#1285 integration. Merge 69ab preserves that commit and immutable approved #1277 aef. The local patch completes typed verdict/sample persistence, unchanged evidence and diagnostic replay, schema 0.4 acceptance retirement, owner/module/trust evidence rendering, full JSON variants and transition references. It also repairs the confirmed global string-token hash dependency through source-bound binder identities and audits the oracle/LSP consumers. See ../evidence-integration/state.md, cause-audit.md and validation.md.

Current root measurement preserves all twelve migration identities (2 proved, 10 sampled), the historical retired row and the approved NumericKind remapping. Root generation and the next zero-variant build retain identical output. This supersedes the earlier plan's pending baseline/docs status only for the current local base; it does not certify the forthcoming named-row integration.

Next independent action is to preserve a validated clean checkpoint. Parent must supply the immutable reviewed #1277 + fe6ef2b85 reconciliation before final integration. Then merge that dependency locally, retain typer-owned named-row slots and recorded conversions, regenerate once, rerun affected native checks, and request parent independent review. No broad String/datatype encoder, literal-table subsystem, human acceptance, extra schema fork or #1282 ceiling is required here.
