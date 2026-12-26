#!/usr/bin/env python3
"""Deterministic, balanced class-level test sharding for `dotnet test`.

Discovers every test in the compiled assembly with `--list-tests`, groups by
full class name, and greedily assigns classes to N shards (Longest Processing
Time first) so every class lands in exactly one shard.
"""
import collections
import os
import subprocess
import sys

# Relative weights for known heavy test classes so they spread across shards.
# Membership always comes from `--list-tests`, never from this map.
WEIGHT_HINTS = {
    # Trulic.Verification.Tests (calibrated to CI wall-clock shard timings)
    "Trulic.Verification.Tests.Coverage.TrulicCoverageTests": 1150,
    "Trulic.Verification.Tests.Mutation.IncrementalAnalysisParityTests": 600,
    "Trulic.Verification.Tests.PropertyVerificationIntegrationTests": 565,
    "Trulic.Verification.Tests.Mutation.DecisionEquivalenceTests": 550,
    "Trulic.Verification.Tests.Smt.ExplorationTypeTests": 520,
    "Trulic.Verification.Tests.CoreEvaluation.CoreEvaluatorDifferentialTests": 430,
    "Trulic.Verification.Tests.TransitionClaimTests": 430,
    "Trulic.Verification.Tests.Smt.MatchEncodingTests": 390,
    "Trulic.Verification.Tests.Mutation.MutationProofAndEquivalenceTests": 340,
    "Trulic.Verification.Tests.DeadOutcomeRuleTests": 340,
    "Trulic.Verification.Tests.OutcomeObligationTests": 305,
    "Trulic.Verification.Tests.VerifyRunnerTests": 300,
    "Trulic.Verification.Tests.Smt.ArrowStateProofTests": 280,
    "Trulic.Verification.Tests.Mutation.MutationRunnerTests": 270,
    "Trulic.Verification.Tests.CoreEvaluation.ValueRedactionTests": 260,
    "Trulic.Verification.Tests.CoreEvaluation.CoreEvaluatorFixtureTests": 230,
    "Trulic.Verification.Tests.DeadOutcomeRemovalTests": 220,
    "Trulic.Verification.Tests.Mutation.MutationExecutionTests": 200,
    "Trulic.Verification.Tests.Smt.InternalSmtSolverTests": 195,
    "Trulic.Verification.Tests.Smt.OutcomeReachabilityTests": 180,
    "Trulic.Verification.Tests.Smt.ManagedSmtIrAndWorkerTests": 155,
    "Trulic.Verification.Tests.Smt.SmtDefectFreedomTests": 155,
    "Trulic.Verification.Tests.Smt.DecisionTableGeneratorTests": 100,
    "Trulic.Verification.Tests.Mutation.MutationRunnerLifecycleTests": 80,
    "Trulic.Verification.Tests.Mutation.SampledEquivalenceTests": 75,
    # Trulic.Lsp.Tests
    "Trulic.Lsp.Tests.Refactoring.PatternFieldRenameGridTests": 900,
    "Trulic.Lsp.Tests.Refactoring.SymbolGraphWalkerCoverageTests": 650,
    "Trulic.Lsp.Tests.Refactoring.TransitionExpressionLspTests": 600,
    "Trulic.Lsp.Tests.Refactoring.RenameEngineTests": 320,
    "Trulic.Lsp.Tests.Verification.LiveMutationFeedbackTests": 240,
    "Trulic.Lsp.Tests.Refactoring.TransitionWholeBindingLspTests": 210,
    "Trulic.Lsp.Tests.Refactoring.LandingQuickFixTests": 160,
    "Trulic.Lsp.Tests.Verification.CallerRowGatingTests": 160,
    "Trulic.Lsp.Tests.Verification.LiveVerificationCoordinatorTests": 140,
    # Trulic.Cli.Tests
    "Trulic.Cli.Tests.CallerProvenanceHistoryProofsWarmTests": 250,
    "Trulic.Cli.Tests.CallerProvenanceTests": 230,
    "Trulic.Cli.Tests.CallerProvenanceHistoryWarmTests": 200,
    "Trulic.Cli.Tests.CallerProvenanceHistoryProofsColdTests": 150,
    "Trulic.Cli.Tests.CallerProvenanceHistoryColdTests": 140,
    "Trulic.Cli.Tests.CompileCommandTests": 120,
    "Trulic.Cli.Tests.CompileFixCommandTests": 100,
    "Trulic.Cli.Tests.CommandEventTests": 90,
    "Trulic.Cli.Tests.MutationGateTests": 70,
    "Trulic.Cli.Tests.ProjectReferenceCompileTests": 65,
    # Trulic.Compiler.Tests.E2E (calibrated to CI wall-clock shard timings)
    "Trulic.Compiler.Tests.E2E.CodeGenExecutionTests": 700,
    "Trulic.Compiler.Tests.E2E.EmittedCodeExecutionTests": 650,
    "Trulic.Compiler.Tests.E2E.RejectingCallHandlingFormE2ETests": 465,
    "Trulic.Compiler.Tests.E2E.CodeGenCompilationTests": 265,
    "Trulic.Compiler.Tests.E2E.DocSnippetsEvaluatorParityTests": 260,
    "Trulic.Compiler.Tests.E2E.GenericBraceVariantFixedFieldTests": 255,
    "Trulic.Compiler.Tests.E2E.LandingConversionE2ETests": 225,
    "Trulic.Compiler.Tests.E2E.ImportSpellingE2ETests": 210,
    "Trulic.Compiler.Tests.E2E.TransitionHandlesExecutionTests": 185,
    "Trulic.Compiler.Tests.E2E.BoundaryParserCoercionTests": 175,
    "Trulic.Compiler.Tests.E2E.CallSiteEffectLoweringE2ETests": 160,
    "Trulic.Compiler.Tests.E2E.DomainGovernanceE2ETests": 155,
    "Trulic.Compiler.Tests.E2E.BoundaryInputCasingJsonTests": 135,
    "Trulic.Compiler.Tests.E2E.GeneratedModuleTests": 120,
    "Trulic.Compiler.Tests.E2E.TransitionHostApiExecutionTests": 115,
    "Trulic.Compiler.Tests.E2E.CodegenSnapshotCompilationTests": 95,
    "Trulic.Compiler.Tests.E2E.EndToEndTests": 95,
    "Trulic.Compiler.Tests.E2E.UnionJsonRoundTripTests": 95,
    # Trulic.Compiler.Tests
    "Trulic.Compiler.Tests.Syntax.NestingLimitTests": 190,
    "Trulic.Compiler.Tests.Formatting.FormatterCommentTests": 180,
    "Trulic.Compiler.Tests.Analysis.MutationTextEditTests": 155,
    "Trulic.Compiler.Tests.CodeGen.DocRuleDisclosureTests": 90,
    "Trulic.Compiler.Tests.CodeGen.DocumentationJsonEmitterTests": 85,
    "Trulic.Compiler.Tests.Syntax.SyntaxTreeTests": 65,
    "Trulic.Compiler.Tests.Analysis.ValueMatchExhaustivenessTests": 60,
    "Trulic.Compiler.Tests.Analysis.AnalysisResultModulesTests": 58,
    "Trulic.Compiler.Tests.Formatting.GeneratedFormatTests": 50,
    # Trulic.Testing.Tests
    "Trulic.Testing.Tests.StandaloneDomainLibraryTests": 400,
    "Trulic.Testing.Tests.DogfoodAgreementTests": 300,
    "Trulic.Testing.Tests.Net11PackagedConsumerTests": 250,
    "Trulic.Testing.Tests.ReferenceBuildTests": 150,
    "Trulic.Testing.Tests.AdopterProjectTests": 100,
    "Trulic.Testing.Tests.PackageLayoutTests": 100,
}


def discover_classes(dll_path: str) -> dict[str, int]:
    out = subprocess.check_output(["dotnet", "test", dll_path, "--list-tests"], text=True)
    assembly_prefix = os.path.splitext(os.path.basename(dll_path))[0] + "."
    counts: dict[str, int] = collections.Counter()
    in_list = False
    for line in out.splitlines():
        if "The following Tests are available:" in line:
            in_list = True
            continue
        if in_list and line.startswith("    "):
            fqn = line.strip().split("(", 1)[0]
            if not fqn.startswith(assembly_prefix) or "." not in fqn:
                raise SystemExit(
                    f"Unexpected test name in {dll_path}: {line.strip()!r} "
                    f"(expected prefix {assembly_prefix!r}; custom DisplayName breaks class-level sharding)"
                )
            cls = fqn.rsplit(".", 1)[0]
            counts[cls] += 1
    if not counts:
        raise SystemExit(f"No tests discovered in {dll_path}")
    return dict(counts)


def partition(counts: dict[str, int], total_shards: int) -> list[list[str]]:
    weighted = sorted(
        counts.keys(),
        key=lambda cls: (-max(WEIGHT_HINTS.get(cls, 0), counts[cls]), cls),
    )
    buckets: list[list[str]] = [[] for _ in range(total_shards)]
    loads = [0] * total_shards
    for cls in weighted:
        target = min(range(total_shards), key=lambda idx: (loads[idx], idx))
        buckets[target].append(cls)
        loads[target] += max(WEIGHT_HINTS.get(cls, 0), counts[cls])
    return buckets


def main() -> None:
    if len(sys.argv) != 3 or "/" not in sys.argv[2]:
        raise SystemExit("Usage: shard-tests.py <test.dll> <index>/<total>")
    dll_path = sys.argv[1]
    index_str, total_str = sys.argv[2].split("/", 1)
    shard_index = int(index_str)
    total_shards = int(total_str)
    if shard_index < 1 or shard_index > total_shards:
        raise SystemExit(f"Invalid shard {shard_index}/{total_shards}")

    counts = discover_classes(dll_path)
    buckets = partition(counts, total_shards)
    # Every discovered class must belong to exactly one shard.
    assigned = [cls for bucket in buckets for cls in bucket]
    if len(assigned) != len(counts) or set(assigned) != set(counts.keys()):
        raise SystemExit("Shard partition mismatch")

    selected = sorted(buckets[shard_index - 1])
    if not selected:
        raise SystemExit(f"Shard {shard_index}/{total_shards} has no classes")
    print("|".join(f"FullyQualifiedName~{cls}." for cls in selected))


if __name__ == "__main__":
    main()
