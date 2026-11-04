# Step 1: equivalence modulo shared defects

Base: fe42ff6cad3042279cdc0606c42f9a9d6d23f946, independently approved with no findings per parent review-round1.md. The approved numeric foundation remains unchanged and separate. Branch: t3/narrow-numeric-kind-domain. Native Windows / .NET 10.0.400.

User authorized this next bounded build under decide-yourself / drive-ready. Scope: existing SMT equivalence comparison and focused tests. No new seam, sampler, literal/String/shape widening, policy/baseline schema, acceptance removal, root docs, root mutation remeasurement or transition source changes. No other checkout, agent, external action, push, PR, issue, bot request, merge or watch. Phase review rounds 0; correction unused; historical ledgers unchanged; usage unavailable.

Requirements:
- E1: prove equal modeled fault domains and equal observations only where both sides do not fault.
- E2: changed fault domains or successful values must remain distinguishable/refused honestly; retain check domains and callee rejection/payload comparison.
- E3: ordinary forall still requires defect-freedom and keeps TRULIC3016; unsupported precision/faults remain refused.
- E4: demonstrated red, complete affected native validation, preserved acceptance evidence and separate bounded commit.

Decisions: reuse CompareCalleeRejections, whose sole enabling caller is SmtEquivalenceProver through ProofDischargeEngine. Compare the range-fault predicates derived from existing guarded obligations; retain exactness obligations on the successful region. Own-check arithmetic stays under its existing safety check; candidate own-check arithmetic does not become a unilateral body fault. Inlined callee checks guard only obligations after their recorded floor. The modeled fragment supplies overflow predicates; division and other unencoded operations do not gain support.

Related cause audit found an out-of-domain Integer witness (MaxValue + 1). Include existing runtime input-width bounds on the equivalence goal. Do not change ordinary forall quantification. Enable the existing bounded-core fallback only in comparison mode: SmtWorkerProtocol.SpentItsLimit documents the bounded-linear default-strategy failure reproduced by these queries. Preserve limits and honest unknown behavior.

Ownership check: git diff from pinned 013ceae5 in primary t3-e9f9fc43 showed no changes in SmtEncoder.cs, ProofDischargeEngine.cs, SmtExprEncoder.cs or SmtEquivalenceProver.cs before edits. The implementation touches only SmtEncoder.cs and the SmtEquivalenceProver summary; ProofDischargeEngine needs no change. SmtEncoder.Outcomes.cs and transition/dead/source-outcome/proof-mapping files remain untouched.

Build phase complete, pending parent independent review. Evidence: step1-validation.md. All 12 acceptance records and root docs remain unchanged. No solver verdict is claimed for the root migration population. Full integrated #1285 gate remains the parent's later phase.

Next: review this phase; serialize integration with #1277/#1280, then reproduce literal-fact/String blockers and sequence the remaining plan. ADR-0019, CONTEXT.md, language-reference.md and MutationPolicy/MutationOutcomePolicy equivalence descriptions need synchronized restatement at integration; root-doc restrictions defer that work explicitly. Do not call this whole #1285 complete or ready.
