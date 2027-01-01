using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;
using Trulic.Verification.Smt;
using Policy = Trulic.Verification.MutationPolicy;
using Trulic.Verification.MutationPolicy;
using Trulic.Verification.ProofPolicy;

namespace Trulic.Verification.Mutation;

internal sealed record EquivalenceSamplingEvidence(
    ulong Seed, int Requested, int Attempted, int Compared, int Excluded, int Lost,
    int RequiredBoundaryCases, bool BoundariesComplete, string? Limitation = null,
    string? ProverDiagnosticCode = null, string? ProverCause = null,
    IReadOnlyList<string>? BoundaryInputs = null, string? InputDigest = null,
    IReadOnlyList<string>? ParameterDomains = null);

internal sealed class EquivalenceChecker(
    IEquivalenceProver? prover = null,
    Func<EquivalenceAssessment>? sampleOverride = null,
    bool keepInputs = false) : IEquivalenceProver
{
    internal const string AliasProjectionName = "__TrulicEquivalenceAlias";

    private readonly IEquivalenceProver _prover = prover ?? new SmtEquivalenceProver();
    private readonly Func<EquivalenceAssessment>? _sampleOverride = sampleOverride;

    public EquivalenceAssessment Check(ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules,
        MutationVariant variant, CancellationToken cancellationToken) =>
        Check(originalModule, allModules, variant, context: null, cancellationToken);

    internal EquivalenceAssessment Check(ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules,
        MutationVariant variant, EquivalenceContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(originalModule);
        ArgumentNullException.ThrowIfNull(allModules);
        ArgumentNullException.ThrowIfNull(variant);
        cancellationToken.ThrowIfCancellationRequested();
        try { return NormalizeEvidence(CheckCore(originalModule, allModules, variant, context, cancellationToken)); }
        catch (EncoderResourceException exception)
        {
            return NormalizeEvidence(new EquivalenceAssessment(EquivalenceVerdict.Refused, DiagnosticCodes.ProofUndischarged,
                exception.Message, Reason: VerificationFailureReason.OperationalResourceFailure));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            return EquivalenceAssessment.Refused(DiagnosticCodes.EncoderInternalFailure,
                $"equivalence preparation stopped: {CoreEvaluationRefusal.Told(exception)}");
        }
    }

    private static EquivalenceAssessment NormalizeEvidence(EquivalenceAssessment assessment) =>
        assessment.Reason == VerificationFailureReason.OperationalResourceFailure && assessment.Observation is null
            ? assessment with { EvidenceKind = null }
            : assessment;

    private EquivalenceAssessment CheckCore(ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules,
        MutationVariant variant, EquivalenceContext? context, CancellationToken cancellationToken)
    {
        var assessment = _prover is SmtEquivalenceProver
            ? SmtEquivalenceProver.CheckWithContext(originalModule, allModules, variant, context, cancellationToken)
            : _prover.Check(originalModule, allModules, variant, cancellationToken);
        if (MutationPolicyFunctions.StopComparison(assessment.Reason == VerificationFailureReason.OperationalResourceFailure,
                assessment.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement))
            return assessment;
        cancellationToken.ThrowIfCancellationRequested();
        var checkedAssessment = MutationPolicyFunctions.AfterProver(MutationOutcomePolicy.ToPolicy(assessment.Verdict)) switch
        {
            ComparisonStep.Sample => SampleRefusal(assessment, originalModule, allModules, variant, context, cancellationToken),
            ComparisonStep.CheckProof => CrossCheckProof(assessment, originalModule, allModules, variant, context, cancellationToken),
            ComparisonStep.CheckDisproof => CrossCheckDisproof(assessment, originalModule, allModules, variant, context, cancellationToken),
            ComparisonStep.Complete => assessment,
            _ => throw new InvalidOperationException("Unmapped comparison step."),
        };
        return keepInputs ? checkedAssessment : checkedAssessment with { Arguments = null, ArgumentsComplete = false };
    }

    private EquivalenceAssessment SampleRefusal(EquivalenceAssessment assessment, ParsedModule originalModule,
        IReadOnlyList<ParsedModule> allModules, MutationVariant variant, EquivalenceContext? context, CancellationToken cancellationToken)
    {
        var (pair, tainted) = Prepare(originalModule, allModules, variant, context);
        if (tainted) return EquivalenceAssessment.Refused(DiagnosticCodes.ProofTaintedByExtern, "extern-tainted equivalence has only the row oracle");
        if (pair is null) return assessment;
        if (pair.AliasOwner is null && ConjectureSampler.ExhaustiveComparison(
                pair.Original, pair.Candidate, pair.OriginalHir, pair.CandidateHir, cancellationToken,
                pair.OriginalProgram, pair.CandidateProgram) is { } exhaustive)
            return exhaustive.Verdict == EquivalenceVerdict.Disproved
                ? Distinguished(exhaustive, pair, exhaustive.Arguments!) : exhaustive;
        return SampleAfterProverOutcome(assessment, pair, SamplingPremise.Refusal, cancellationToken);
    }

    private EquivalenceAssessment SampleAfterProverOutcome(
        EquivalenceAssessment assessment, Pair pair, SamplingPremise premise, CancellationToken cancellationToken)
    {
        var sampled = Sample(pair, cancellationToken);
        if (sampled.Verdict == EquivalenceVerdict.Disproved)
            sampled = ValidateSampledDisproof(sampled, pair);
        var sampling = sampled.Sampling! with
            { ProverDiagnosticCode = assessment.DiagnosticCode, ProverCause = assessment.Cause };
        var action = MutationPolicyFunctions.AfterSample(premise, sampled.Verdict == EquivalenceVerdict.Disproved,
            sampled.Reason == VerificationFailureReason.OperationalResourceFailure);
        if (action == SampleAction.UseSample) return sampled with { Sampling = sampling };
        var cause = UnresolvedCause(assessment.Cause, premise, sampled.Cause);
        return action switch
        {
            SampleAction.Loss => sampled with { Sampling = sampling, Cause = cause },
            SampleAction.Refuse => assessment with
            {
                Verdict = EquivalenceVerdict.Refused, Row = null, Sampling = sampling, EvidenceKind = null, Cause = cause,
            },
            SampleAction.Unresolved => sampled with { Sampling = sampling, Cause = cause, EvidenceKind = null },
            _ => throw new InvalidOperationException("Unmapped sample after refusal or disproof."),
        };
    }

    /// <summary>A survivor names both steps that left it open, the prover's first (§6.12): a moved helper
    /// can cost the proof while the sample result stays the same.</summary>
    private static string? UnresolvedCause(string? prover, SamplingPremise premise, string? sampled)
    {
        if (string.IsNullOrWhiteSpace(prover)) return sampled;
        var first = premise == SamplingPremise.Refusal ? $"Z3 did not prove it: {prover}" : prover;
        return string.IsNullOrWhiteSpace(sampled) ? first : $"{first}; {sampled}";
    }

    private EquivalenceAssessment CrossCheckProof(EquivalenceAssessment assessment, ParsedModule originalModule,
        IReadOnlyList<ParsedModule> allModules, MutationVariant variant, EquivalenceContext? context, CancellationToken cancellationToken)
    {
        var (pair, _) = Prepare(originalModule, allModules, variant, context);
        if (pair is null) return assessment;
        var sampled = Sample(pair, cancellationToken);
        var lost = sampled.Reason == VerificationFailureReason.OperationalResourceFailure;
        if (!lost && sampled.Verdict == EquivalenceVerdict.Disproved)
            sampled = ValidateSampledDisproof(sampled, pair);
        return MutationPolicyFunctions.AfterSample(SamplingPremise.Proof, sampled.Verdict == EquivalenceVerdict.Disproved, lost) switch
        {
            SampleAction.Loss => sampled,
            SampleAction.Dispute => sampled with
            {
                DiagnosticCode = DiagnosticCodes.ToolchainDisagreement,
                Cause = $"Z3 proved the variant equivalent, and the run tells it apart at {sampled.Witness}",
            },
            SampleAction.KeepProof => assessment with { Sampling = sampled.Sampling, EvidenceKind = null },
            _ => throw new InvalidOperationException("Unmapped sample after proof."),
        };
    }

    private EquivalenceAssessment CrossCheckDisproof(EquivalenceAssessment assessment, ParsedModule originalModule,
        IReadOnlyList<ParsedModule> allModules, MutationVariant variant, EquivalenceContext? context, CancellationToken cancellationToken)
    {
        var (pair, _) = Prepare(originalModule, allModules, variant, context);
        var ordered = assessment.ComparesOrder;
        var decides = $"the order of the {(variant.Op == MutationOp.CheckReorder ? "checks" : "arms")} decides an input";
        if (pair is null) return EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation,
            ordered ? decides : "the interpreter cannot run this subject") with
            {
                Witness = assessment.Witness,
                FoundOrder = ordered && variant.Op == MutationOp.CheckReorder,
            };
        if (assessment.Arguments is not { } arguments)
            return SampleAfterProverOutcome(
                EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation,
                    "Z3's input holds a value the interpreter cannot build") with { Witness = assessment.Witness },
                pair, SamplingPremise.Disproof, cancellationToken);
        // A new order edits no condition, so only the whole subject can replay it.
        var edited = ordered ? null : SmtEquivalenceProver.EditedCheck(pair.Original, pair.Candidate)?.Index;
        if (edited is { } index)
        {
            var predicate = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalHir,
                pair.CandidateHir, arguments, index, originalProgram: pair.OriginalProgram, candidateProgram: pair.CandidateProgram);
            var check = ProofPolicyFunctions.ReplayDifference(predicate.Kind, assessment.ArgumentsComplete, WitnessSource.Subject);
            if (check is WitnessAction.DisputeAgreement or WitnessAction.DisputeOutside)
                return Disputed(check, predicate.Detail);
            if (check != WitnessAction.Difference)
                return SampleAfterProverOutcome(Refused(assessment, pair.Original.Parameters.Any(parameter =>
                        ConjectureSampler.UsesFractional(parameter.Type, pair.OriginalHir.Analysis))
                    ? $"the full exact Rational witness could not be validated: {predicate.Detail}"
                    : $"not cross-checked: {predicate.Detail}"), pair, SamplingPremise.Disproof, cancellationToken);
        }

        var whole = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalHir,
            pair.CandidateHir, arguments, editedCheck: null, aliasOwner: pair.AliasOwner,
            originalProgram: pair.OriginalProgram, candidateProgram: pair.CandidateProgram);
        var source = ordered ? WitnessSource.Order : edited.HasValue ? WitnessSource.Predicate : WitnessSource.Subject;
        var action = ProofPolicyFunctions.ReplayDifference(whole.Kind, assessment.ArgumentsComplete, source);
        if (action == WitnessAction.Difference)
            return Distinguished(assessment, pair, arguments);
        if (whole.Original is not null && whole.Candidate is not null)
            assessment = assessment with { Observation = Observation(pair, arguments, whole) };
        if (action is WitnessAction.DisputeAgreement or WitnessAction.DisputeOutside)
            return Disputed(action, whole.Detail);
        if (action == WitnessAction.Sample)
            return SampleAfterProverOutcome(Refused(assessment, edited is null && pair.Original.Parameters.Any(parameter =>
                    ConjectureSampler.UsesFractional(parameter.Type, pair.OriginalHir.Analysis))
                ? $"the full exact Rational witness could not be validated: {whole.Detail}"
                : $"not cross-checked: {whole.Detail}"), pair, SamplingPremise.Disproof, cancellationToken);

        var differs = ordered ? "T" + decides[1..] : "The edited predicates differ";
        var sampled = Sample(pair, cancellationToken);
        var result = MutationPolicyFunctions.AfterMaskedInput(sampled.Reason == VerificationFailureReason.OperationalResourceFailure,
            sampled.Verdict == EquivalenceVerdict.Disproved, sampled.Arguments is not null,
            sampled.EvidenceKind == EquivalenceEvidenceKind.NoDifferenceFound, variant.Op == MutationOp.CheckOperandDrop);
        return result switch
        {
            MaskedResult.Loss => sampled with
            {
                EvidenceKind = EquivalenceEvidenceKind.OperationalLoss,
                Observation = assessment.Observation,
            },
            MaskedResult.Difference => Distinguished(sampled, pair, sampled.Arguments!),
            MaskedResult.MissingInput => Inconclusive(assessment, "Whole-subject sampling found a difference but did not retain its input."),
            MaskedResult.Agreement => assessment with
            {
                Verdict = EquivalenceVerdict.Refused,
                DiagnosticCode = sampled.DiagnosticCode,
                Witness = null,
                Row = null,
                Sampling = sampled.Sampling,
                Cause = $"Whole-subject sampling compared {sampled.Sampling?.Compared ?? 0} input(s) and found the same outcome.",
                EvidenceKind = EquivalenceEvidenceKind.NoDifferenceFound,
            },
            MaskedResult.NoWitness => Inconclusive(assessment,
                $"{differs}, and whole-subject sampling found no distinguishing input.", sampled.Sampling),
            MaskedResult.Unresolved => Inconclusive(assessment,
                "The solver input is masked by a later step, and whole-subject sampling could not decide equivalence: " + sampled.Cause,
                sampled.Sampling),
            MaskedResult.Inconclusive => Inconclusive(assessment,
                $"{differs}, and whole-subject sampling could not decide equivalence: " + sampled.Cause, sampled.Sampling),
            _ => throw new InvalidOperationException("Unmapped whole-subject sample."),
        };

        EquivalenceAssessment Disputed(WitnessAction dispute, string detail)
        {
            var what = dispute == WitnessAction.DisputeOutside
                ? "that input is outside the function's checks when run"
                : "the run gives the same result for both there";
            return EquivalenceAssessment.Refused(DiagnosticCodes.ToolchainDisagreement,
                $"Z3 found an input that tells the variant apart, and {what}: {detail}") with { Witness = assessment.Witness };
        }
    }

    private static EquivalenceAssessment Inconclusive(
        EquivalenceAssessment assessment, string cause, EquivalenceSamplingEvidence? sampling = null) =>
        assessment with
        {
            Verdict = EquivalenceVerdict.Refused,
            DiagnosticCode = DiagnosticCodes.ProofUndischarged,
            Row = null,
            Cause = cause,
            Sampling = sampling ?? assessment.Sampling,
            EvidenceKind = EquivalenceEvidenceKind.Inconclusive,
        };

    private static EquivalenceAssessment Refused(EquivalenceAssessment assessment, string cause) =>
        assessment with
        {
            Verdict = EquivalenceVerdict.Refused,
            DiagnosticCode = DiagnosticCodes.ProofRefusedNonExactOperation,
            Row = null,
            Cause = cause,
            EvidenceKind = null,
        };

    private static EquivalenceAssessment ValidateSampledDisproof(EquivalenceAssessment assessment, Pair pair) =>
        assessment.Arguments is { } arguments
            ? Distinguished(assessment, pair, arguments)
            : Refused(assessment, "whole-subject sampling found a difference but did not retain its input");

    private static EquivalenceAssessment Distinguished(
        EquivalenceAssessment assessment, Pair pair, IReadOnlyDictionary<string, object> arguments)
    {
        var chosen = pair.AliasOwner is null ? arguments : ReadableAliasDifference(pair) ?? arguments;
        var compared = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalHir,
            pair.CandidateHir, chosen, editedCheck: null, aliasOwner: pair.AliasOwner,
            originalProgram: pair.OriginalProgram, candidateProgram: pair.CandidateProgram);
        if (compared.Kind != ReplayKind.Falsified)
            return Refused(assessment, "whole-subject comparison did not retain a distinguishing input");
        var row = ConjectureSampler.ValidatedEquivalenceRow(pair.Original, pair.Candidate,
            pair.OriginalHir, pair.CandidateHir, chosen, compared, pair.AliasOwner);
        return assessment with
        {
            Witness = EquivalenceWitness.Describe(pair.Original, pair.OriginalHir.Analysis, chosen),
            Row = row,
            Arguments = chosen,
            ArgumentsComplete = true,
            EvidenceKind = EquivalenceEvidenceKind.DistinguishedAtInput,
            Observation = Observation(pair, chosen, compared),
        };
    }

    private static EquivalenceObservation Observation(
        Pair pair, IReadOnlyDictionary<string, object> arguments, ConjectureSampler.ReplayResult compared)
    {
        var original = compared.Original!.Value;
        var candidate = compared.Candidate!.Value;
        var candidateKind = candidate.Value is ConjectureSampler.VariantValue rejected
            ? ConjectureSampler.RejectionKindOf(pair.Candidate, pair.CandidateHir, pair.AliasOwner, rejected.Union)
            : null;
        return new EquivalenceObservation(
            Outcome(original.Kind), Outcome(candidate.Kind),
            EquivalenceWitness.NamedValues(pair.Original, pair.OriginalHir.Analysis, arguments),
            candidate is { Kind: ConjectureSampler.SubjectOutcomeKind.Rejected,
                Value: ConjectureSampler.VariantValue variantRejection }
                ? EquivalenceWitness.Rejection(variantRejection, candidateKind, pair.AliasOwner)
                : null);
    }

    private static EquivalenceOutcomeKind Outcome(ConjectureSampler.SubjectOutcomeKind kind) => kind switch
    {
        ConjectureSampler.SubjectOutcomeKind.Returned => EquivalenceOutcomeKind.Returned,
        ConjectureSampler.SubjectOutcomeKind.Rejected => EquivalenceOutcomeKind.Rejected,
        ConjectureSampler.SubjectOutcomeKind.Faulted => EquivalenceOutcomeKind.Faulted,
        ConjectureSampler.SubjectOutcomeKind.Unknown => EquivalenceOutcomeKind.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static Dictionary<string, object>? ReadableAliasDifference(Pair pair)
    {
        if (pair.Original.Parameters is not [var parameter]) return null;
        var baseType = parameter.Type.Type is { } boundType
            ? pair.OriginalHir.Analysis.BaseTypeName(boundType)
            : pair.OriginalHir.Analysis.BaseTypeName(parameter.Type.Spelling);
        if (baseType != "Decimal") return null;
        foreach (var number in pair.Seeds.Numbers)
        {
            decimal boundary;
            try { boundary = number.ToDecimalExact(); }
            catch (Exception failed) when (failed is InvalidOperationException or OverflowException) { continue; }
            foreach (var value in new[] { boundary - 0.1m, boundary + 0.1m })
            {
                if (!ConjectureSampler.AdmitsEquivalenceInput(pair.Original, parameter.Type, value, pair.OriginalHir)) continue;
                var arguments = new Dictionary<string, object>(StringComparer.Ordinal) { [parameter.Name] = value };
                var compared = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalHir,
                    pair.CandidateHir, arguments, editedCheck: null, aliasOwner: pair.AliasOwner,
                    originalProgram: pair.OriginalProgram, candidateProgram: pair.CandidateProgram);
                if (compared.Kind == ReplayKind.Falsified
                    && ConjectureSampler.ValidatedEquivalenceRow(pair.Original, pair.Candidate,
                        pair.OriginalHir, pair.CandidateHir, arguments, compared, pair.AliasOwner) is not null)
                    return arguments;
            }
        }
        return null;
    }

    private static (Pair? Pair, bool Tainted) Prepare(ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules,
        MutationVariant variant, EquivalenceContext? context = null)
    {
        if (variant.SubjectKind is not (MutationSubjectKind.Unknown or MutationSubjectKind.Function or MutationSubjectKind.TypeAlias))
            return (null, false);
        var originalScope = ImportClosureOf(originalModule, allModules);
        var candidateScope = originalScope.Select(module => ReferenceEquals(module, originalModule) ? variant.Module : module).ToArray();
        var originalTaint = context?.OriginalTaint ?? ExternTaintAnalyzer.Analyze(originalScope);
        if (originalTaint.ReachesExtern(variant.TargetFqn))
            return (null, true);
        if (context is not { HasExternInScope: false } && ExternTaintAnalyzer.Analyze(candidateScope).ReachesExtern(variant.TargetFqn))
            return (null, true);
        var name = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
        var original = originalScope.Single(module => module.Name == originalModule.Name);
        var candidate = candidateScope.Single(module => module.Name == variant.Module.Name);
        var originalHir = context?.OriginalHir ?? EngineModules.Bind(original, originalScope);
        var candidateHir = context?.CandidateHir ?? EngineModules.Bind(candidate, candidateScope);
        if (variant.SubjectKind == MutationSubjectKind.TypeAlias)
        {
            var leftAlias = BoundCheckOwner.Of(originalHir)
                .SingleOrDefault(owner => owner.IsCheckedType && owner.Name == name);
            var rightAlias = BoundCheckOwner.Of(candidateHir)
                .SingleOrDefault(owner => owner.IsCheckedType && owner.Name == name);
            if (leftAlias is null || rightAlias is null) return (null, false);
            static BoundFunctionDecl Project(BoundCheckOwner owner)
            {
                var bound = owner.AsBoundFunction();
                var parameter = bound.Parameters[0];
                var body = new BoundBlock(
                    Synthesis.NoSyntax,
                    parameter.Type.Type,
                    [],
                    new BoundParameterReference(
                        Synthesis.NoSyntax, parameter.Type.Type, parameter.Name, new BoundParameterSymbol(parameter.Name))
                    {
                        Synthesized = true,
                        SynthesizedAt = bound.Location,
                    })
                {
                    Synthesized = true,
                    SynthesizedAt = bound.Location,
                    SynthesizedForm = BoundBlockForm.Block,
                };
                return bound with
                {
                    Name = AliasProjectionName,
                    ReturnType = parameter.Type,
                    Verify = [],
                    Forall = [],
                    Body = body,
                };
            }
            var leftProjection = Project(leftAlias);
            var rightProjection = Project(rightAlias);
            var leftProtects = Protection(originalHir, originalScope);
            var rightProtects = Protection(candidateHir, candidateScope);
            var aliasSeeds = Seeds(leftProjection.Checks.Select(check => (originalHir, (BoundNode)check.Condition, leftProtects))
                .Concat(rightProjection.Checks.Select(check => (candidateHir, (BoundNode)check.Condition, rightProtects))));
            return (new Pair(leftProjection, rightProjection, originalHir, candidateHir, aliasSeeds,
                AliasOwner: name), false);
        }
        var left = originalHir.Declaration<BoundFunctionDecl>(name);
        var right = candidateHir.Declaration<BoundFunctionDecl>(name);
        if (left is null || right is null || left.Kind == FunctionKind.Extern || right.Kind == FunctionKind.Extern
            || left.Body is null || right.Body is null || ConjectureSampler.InputsOf(left).Length == 0) return (null, false);
        var seeds = Seeds(Reached(originalHir, originalScope, variant.TargetFqn, context?.OriginalCallGraph)
            .Concat(Reached(candidateHir, candidateScope, variant.TargetFqn,
                context?.CandidateHir is not null ? context.OriginalCallGraph : null,
                candidateOverride: context?.CandidateHir is not null ? right : null)));
        return (new Pair(left, right, originalHir, candidateHir, seeds, AliasOwner: null,
            OriginalProgram: context?.OriginalProgram, CandidateProgram: context?.CandidateProgram), false);
    }

    private EquivalenceAssessment Sample(Pair pair, CancellationToken cancellationToken) =>
        _sampleOverride?.Invoke()
        ?? ConjectureSampler.SampleEquivalence(pair.Original, pair.Candidate, pair.OriginalHir, pair.CandidateHir,
            pair.Seeds, (ulong)Policy.EquivalenceSampling.Seed, (int)Policy.EquivalenceSampling.Cases, cancellationToken,
            aliasOwner: pair.AliasOwner, originalProgram: pair.OriginalProgram, candidateProgram: pair.CandidateProgram);

    private sealed record Pair(BoundFunctionDecl Original, BoundFunctionDecl Candidate, BoundModule OriginalHir,
        BoundModule CandidateHir, EquivalenceSeeds Seeds, string? AliasOwner,
        CoreProgram? OriginalProgram = null, CoreProgram? CandidateProgram = null);

    internal static ParsedModule[] ImportClosureOf(ParsedModule root, IReadOnlyList<ParsedModule> allModules)
    {
        var moduleLookup = ModuleVisibility.BuildModuleLookup(allModules);
        var closureNames = new HashSet<string>(StringComparer.Ordinal) { root.Name };
        var queue = new Queue<ParsedModule>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
                continue;
            foreach (var import in syntax.Imports)
            {
                if (import.ModulePath is { } path
                    && closureNames.Add(path)
                    && moduleLookup.TryGetValue(path, out var target))
                {
                    queue.Enqueue(target);
                }
            }
        }
        return allModules.Where(m => closureNames.Contains(m.Name)).ToArray();
    }

    internal static EquivalenceSeeds SeedsFor(BoundModule hir, BoundFunctionDecl function, IEnumerable<BoundNode> assertion)
    {
        var hasCalls = false;
        foreach (var check in function.Checks)
        {
            if (ContainsCall(check.Condition) || ContainsCall(check.Rejects)) { hasCalls = true; break; }
        }
        if (!hasCalls && function.Body is { } body && ContainsCall(body))
            hasCalls = true;
        if (!hasCalls)
        {
            Func<BoundDeclarationSymbol, bool> lazyProtects = constant =>
            {
                var scope = ImportClosureOf(hir.Syntax, SampleProgram.ModulesFor(hir));
                return new DocRedaction([.. scope.Select(module => Bound(hir, module))]).Results.Contains(constant);
            };
            var direct = new List<(BoundModule Hir, BoundNode Root, Func<BoundDeclarationSymbol, bool> Protects)>();
            foreach (var check in function.Checks)
            {
                direct.Add((hir, check.Condition, lazyProtects));
                direct.Add((hir, check.Rejects, lazyProtects));
            }
            if (function.Body is { } directBody)
                direct.Add((hir, directBody, lazyProtects));
            foreach (var node in assertion)
                direct.Add((hir, node, lazyProtects));
            return Seeds(direct);
        }
        var modules = ImportClosureOf(hir.Syntax, SampleProgram.ModulesFor(hir));
        var protects = Protection(hir, modules);
        return Seeds(Reached(hir, modules, hir.Name + "." + function.Name)
            .Concat(assertion.Select(node => (hir, node, protects))));
    }

    private static bool ContainsCall(BoundNode root)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
            if (node is BoundCall { Target: BoundDeclarationSymbol })
                return true;
        return false;
    }

    /// <summary>The checks and bodies of each function that <paramref name="target"/> reaches, each with the module
    /// that binds it.</summary>
    private static IEnumerable<(BoundModule Hir, BoundNode Root, Func<BoundDeclarationSymbol, bool> Protects)> Reached(
        BoundModule rootHir, ParsedModule[] modules, string target, CallGraph? precomputedGraph = null,
        BoundFunctionDecl? candidateOverride = null)
    {
        var protects = Protection(rootHir, modules);
        var graph = precomputedGraph ?? CallGraph.Build(modules);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string name)
        {
            if (!reached.Add(name)) return;
            if (candidateOverride is not null && string.Equals(name, target, StringComparison.Ordinal))
            {
                foreach (var check in candidateOverride.Checks)
                {
                    VisitBoundCalls(check.Condition);
                    VisitBoundCalls(check.Rejects);
                }
                if (candidateOverride.Body is { } body)
                    VisitBoundCalls(body);
                return;
            }
            if (graph.Edges.TryGetValue(name, out var calls)) foreach (var call in calls) Visit(call);
        }
        void VisitBoundCalls(BoundNode root)
        {
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (node is BoundCall { Target: BoundDeclarationSymbol sym })
                    Visit(sym.Module + "." + sym.Name);
            }
        }
        Visit(target);
        foreach (var module in modules.OrderBy(module => module.Name, StringComparer.Ordinal))
        {
            var hir = Bound(rootHir, module);
            foreach (var function in hir.DeclarationsOf<BoundFunctionDecl>())
            {
                if (!reached.Contains(hir.Name + "." + function.Name)) continue;
                foreach (var check in function.Checks)
                {
                    yield return (hir, check.Condition, protects);
                    yield return (hir, check.Rejects, protects);
                }
                if (function.Body is { } body)
                    yield return (hir, body, protects);
            }
        }
    }

    private static BoundModule Bound(BoundModule rootHir, ParsedModule module) =>
        string.Equals(module.Name, rootHir.Name, StringComparison.Ordinal) ? rootHir : rootHir.Declaring(module);

    /// <summary>Whether a constant of the scope holds a protected value (§9.6). A seed would show that value as a
    /// sampled input, so the seeds leave it out. The analysis runs when the seeds first read a constant.</summary>
    private static Func<BoundDeclarationSymbol, bool> Protection(BoundModule rootHir, ParsedModule[] modules)
    {
        var results = new Lazy<TaintAnalyzer.ProtectedResults>(() =>
            new DocRedaction([.. modules.Select(module => Bound(rootHir, module))]).Results);
        return constant => results.Value.Contains(constant);
    }

    /// <summary>The seeds that <paramref name="roots"/> name. A constant counts by the value that the module which
    /// reads it establishes, so a named threshold seeds the sample as its literal would.</summary>
    private static EquivalenceSeeds Seeds(
        IEnumerable<(BoundModule Hir, BoundNode Root, Func<BoundDeclarationSymbol, bool> Protects)> roots)
    {
        var texts = new List<string>();
        var numbers = new List<Rational>();
        var hosts = new List<object>();
        void AddHost(object? value)
        {
            if (value is EvaluatedAlias alias) AddHost(alias.Value);
            else if (HostScalar.Of(value) is { } scalar) hosts.AddRange([value!, .. scalar.Near(value!)]);
        }
        foreach (var (hir, root, protects) in roots)
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            if (node is BoundLiteral { Kind: LiteralKind.String } text)
            {
                texts.Add(text.Value);
                if (text.Type is { } type) AddHost(HostScalar.Named(hir.Analysis.BaseTypeName(type))?.TryRead(text.Value));
            }
            else if (node is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } literal)
                numbers.Add(Rational.ParseExact(literal.Value));
            else if (node is BoundConstReference { Symbol: BoundDeclarationSymbol constant } && !protects(constant)
                     && hir.TryConstantValue(constant, out var held))
            {
                if (Number(held) is { } number) numbers.Add(number);
                else AddHost(held);
            }
        }
        return new EquivalenceSeeds(texts, numbers.Distinct().ToArray()) { HostValues = hosts };
    }

    private static Rational? Number(object? value) => value switch
    {
        EvaluatedAlias alias => Number(alias.Value),
        long whole => whole,
        int whole => (long)whole,
        BigInteger whole => new Rational(whole),
        decimal number => number,
        Rational number => number,
        _ => null,
    };
}
