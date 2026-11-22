using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Policy = Trulic.Verification.MutationPolicy;

namespace Trulic.Verification.Mutation;

internal sealed record EquivalenceSamplingEvidence(
    ulong Seed, int Requested, int Attempted, int Compared, int Excluded, int Lost,
    int RequiredBoundaryCases, bool BoundariesComplete, string? Limitation = null,
    string? ProverDiagnosticCode = null, string? ProverCause = null,
    IReadOnlyList<string>? BoundaryInputs = null, string? InputDigest = null,
    IReadOnlyList<string>? ParameterDomains = null);

internal sealed class EquivalenceChecker(
    IEquivalenceProver? prover = null,
    Func<EquivalenceAssessment>? sampleOverride = null) : IEquivalenceProver
{
    /// <summary>
    /// Sampled agreement establishes equivalence only after a solver refusal.
    /// After a solver disproof, sampling may confirm the disproof but cannot erase it.
    /// </summary>
    private enum SamplingPremise { Refusal, Disproof }

    internal const string AliasProjectionName = "__TrulicEquivalenceAlias";

    private readonly IEquivalenceProver _prover = prover ?? new SmtEquivalenceProver();
    private readonly Func<EquivalenceAssessment>? _sampleOverride = sampleOverride;

    public EquivalenceAssessment Check(ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(originalModule);
        ArgumentNullException.ThrowIfNull(allModules);
        ArgumentNullException.ThrowIfNull(variant);
        cancellationToken.ThrowIfCancellationRequested();
        try { return NormalizeEvidence(CheckCore(originalModule, allModules, variant, cancellationToken)); }
        catch (EncoderResourceException exception)
        {
            return NormalizeEvidence(new EquivalenceAssessment(EquivalenceVerdict.Refused, DiagnosticCodes.ProofUndischarged,
                exception.Message, Reason: VerificationFailureReason.OperationalResourceFailure));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            return EquivalenceAssessment.Refused(DiagnosticCodes.EncoderInternalFailure,
                $"equivalence preparation stopped: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static EquivalenceAssessment NormalizeEvidence(EquivalenceAssessment assessment) =>
        assessment.Reason == VerificationFailureReason.OperationalResourceFailure && assessment.Observation is null
            ? assessment with { EvidenceKind = null }
            : assessment;

    private EquivalenceAssessment CheckCore(ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant, CancellationToken cancellationToken)
    {
        var assessment = _prover.Check(originalModule, allModules, variant, cancellationToken);
        if (assessment.Reason == VerificationFailureReason.OperationalResourceFailure)
            return assessment;
        if (assessment.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement)
            return assessment;
        cancellationToken.ThrowIfCancellationRequested();
        var checkedAssessment = assessment.Verdict switch
        {
            EquivalenceVerdict.Refused => SampleRefusal(assessment, originalModule, allModules, variant, cancellationToken),
            EquivalenceVerdict.Proved => CrossCheckProof(assessment, originalModule, allModules, variant, cancellationToken),
            EquivalenceVerdict.Disproved => CrossCheckDisproof(
                assessment, originalModule, allModules, variant, cancellationToken),
            _ => assessment,
        };
        // Z3's input values are the prover's hand-off to the cross-check; the
        // witness text carries the same input onward.
        return checkedAssessment with { Arguments = null, ArgumentsComplete = false };
    }

    /// <summary>Samples a variant Z3 refused to decide, so the variant is
    /// equivalent by sampling or told apart at a drawn input.</summary>
    private EquivalenceAssessment SampleRefusal(EquivalenceAssessment assessment, ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules, MutationVariant variant, CancellationToken cancellationToken)
    {
        var (pair, tainted) = Prepare(originalModule, allModules, variant);
        if (tainted) return EquivalenceAssessment.Refused(DiagnosticCodes.ProofTaintedByExtern, "extern-tainted equivalence has only the row oracle");
        if (pair is null) return assessment;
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
        if (premise == SamplingPremise.Disproof && sampled.Verdict != EquivalenceVerdict.Disproved)
            return sampled.Reason == VerificationFailureReason.OperationalResourceFailure
                ? sampled with { Sampling = sampling }
                : assessment with { Verdict = EquivalenceVerdict.Refused, Row = null, Sampling = sampling, EvidenceKind = null };
        return sampled with
        {
            EvidenceKind = sampled.Verdict == EquivalenceVerdict.Disproved ? sampled.EvidenceKind : null,
            Sampling = sampling,
        };
    }

    /// <summary>
    /// Samples a variant Z3 proved equivalent (#1049). Sampling that agrees
    /// stays a proof, with the samples as its cross-check; sampling that
    /// cannot run stays a proof, with the reason in the evidence; a drawn input
    /// that tells the two apart makes the variant a survivor at that input,
    /// with <c>TRULIC3024</c>, because Z3 and the run disagree.
    /// </summary>
    private EquivalenceAssessment CrossCheckProof(EquivalenceAssessment assessment, ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules, MutationVariant variant, CancellationToken cancellationToken)
    {
        var (pair, _) = Prepare(originalModule, allModules, variant);
        if (pair is null) return assessment;
        var sampled = Sample(pair, cancellationToken);
        if (sampled.Reason == VerificationFailureReason.OperationalResourceFailure) return sampled;
        if (sampled.Verdict == EquivalenceVerdict.Disproved)
            sampled = ValidateSampledDisproof(sampled, pair);
        return sampled.Verdict == EquivalenceVerdict.Disproved
            ? sampled with
            {
                DiagnosticCode = DiagnosticCodes.ToolchainDisagreement,
                Cause = $"Z3 proved the variant equivalent, and the run tells it apart at {sampled.Witness}",
            }
            : assessment with { Sampling = sampled.Sampling, EvidenceKind = null };
    }

    /// <summary>
    /// Replays the predicates at Z3's input before it confirms a check edit
    /// (#1049). A confirmed operand drop then compares the whole subjects and
    /// samples them when that input is masked. Only an equivalent sample can
    /// support deletion guidance; a sampled difference supplies a killing row.
    /// </summary>
    private EquivalenceAssessment CrossCheckDisproof(EquivalenceAssessment assessment, ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules, MutationVariant variant, CancellationToken cancellationToken)
    {
        var (pair, _) = Prepare(originalModule, allModules, variant);
        if (pair is null) return EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation,
            "the interpreter cannot run this subject") with { Witness = assessment.Witness };
        if (assessment.Arguments is not { } arguments)
            return SampleAfterProverOutcome(
                EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation,
                    "Z3's input holds a value the interpreter cannot build") with { Witness = assessment.Witness },
                pair, SamplingPremise.Disproof, cancellationToken);
        var edited = SmtEquivalenceProver.EditedCheck(pair.Original, pair.Candidate)?.Index;
        if (edited is { } index)
        {
            var predicate = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalAnalysis,
                pair.CandidateAnalysis, arguments, index);
            EquivalenceAssessment Disputed(string what) => EquivalenceAssessment.Refused(
                DiagnosticCodes.ToolchainDisagreement,
                $"Z3 found an input that tells the variant apart, and {what}: {predicate.Detail}") with
                {
                    Witness = assessment.Witness,
                };
            if (predicate.Kind == ConjectureSampler.ReplayKind.Held)
                return Disputed("the run gives the same result for both there");
            if (predicate.Kind == ConjectureSampler.ReplayKind.OutsideDomain && assessment.ArgumentsComplete)
                return Disputed("that input is outside the function's checks when run");
            if (predicate.Kind != ConjectureSampler.ReplayKind.Falsified)
                return SampleAfterProverOutcome(Refused(assessment, pair.Original.Params.Any(parameter =>
                        ConjectureSampler.UsesFractional(parameter.Type, pair.OriginalAnalysis))
                    ? $"the full exact Rational witness could not be validated: {predicate.Detail}"
                    : $"not cross-checked: {predicate.Detail}"), pair, SamplingPremise.Disproof, cancellationToken);
        }

        var whole = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalAnalysis,
            pair.CandidateAnalysis, arguments, editedCheck: null, aliasOwner: pair.AliasOwner);
        if (whole.Kind == ConjectureSampler.ReplayKind.Falsified)
            return Distinguished(assessment, pair, arguments);
        if (whole.Original is not null && whole.Candidate is not null)
            assessment = assessment with { Observation = Observation(pair, arguments, whole) };
        if (whole.Kind == ConjectureSampler.ReplayKind.OutsideDomain && assessment.ArgumentsComplete)
            return EquivalenceAssessment.Refused(DiagnosticCodes.ToolchainDisagreement,
                $"Z3 found an input that tells the variant apart, and that input is outside the function's checks when run: {whole.Detail}") with
                {
                    Witness = assessment.Witness,
                };
        if (edited is null && whole.Kind == ConjectureSampler.ReplayKind.Held)
            return EquivalenceAssessment.Refused(DiagnosticCodes.ToolchainDisagreement,
                $"Z3 found an input that tells the variant apart, and the run gives the same result for both there: {whole.Detail}") with
                {
                    Witness = assessment.Witness,
                };
        if (whole.Kind != ConjectureSampler.ReplayKind.Held)
            return SampleAfterProverOutcome(Refused(assessment, edited is null && pair.Original.Params.Any(parameter =>
                    ConjectureSampler.UsesFractional(parameter.Type, pair.OriginalAnalysis))
                ? $"the full exact Rational witness could not be validated: {whole.Detail}"
                : $"not cross-checked: {whole.Detail}"), pair, SamplingPremise.Disproof, cancellationToken);

        var sampled = Sample(pair, cancellationToken);
        if (sampled.Reason == VerificationFailureReason.OperationalResourceFailure)
            return sampled with
            {
                EvidenceKind = EquivalenceEvidenceKind.OperationalLoss,
                Observation = assessment.Observation,
            };
        if (sampled.Verdict == EquivalenceVerdict.Disproved)
            return sampled.Arguments is { } sampledArguments
                ? Distinguished(sampled, pair, sampledArguments)
                : Inconclusive(assessment, "Whole-subject sampling found a difference but did not retain its input.");
        return sampled.Verdict == EquivalenceVerdict.EquivalentBySampling
            ? variant.Op == MutationOp.CheckOperandDrop
                ? assessment with
                {
                    Verdict = EquivalenceVerdict.Refused,
                    DiagnosticCode = sampled.DiagnosticCode,
                    Witness = null,
                    Row = null,
                    Sampling = sampled.Sampling,
                    Cause = $"Whole-subject sampling compared {sampled.Sampling?.Compared ?? 0} input(s) and found the same outcome.",
                    EvidenceKind = EquivalenceEvidenceKind.SampledEquivalent,
                    Observation = assessment.Observation,
                }
                : Inconclusive(assessment,
                    "The edited predicates differ, and whole-subject sampling found no distinguishing input.", sampled.Sampling)
            : Inconclusive(assessment,
                variant.Op == MutationOp.CheckOperandDrop
                    ? "The solver input is masked by a later step, and whole-subject sampling could not decide equivalence: "
                        + sampled.Cause
                    : "The edited predicates differ, and whole-subject sampling could not decide equivalence: " + sampled.Cause,
                sampled.Sampling);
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
        var compared = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalAnalysis,
            pair.CandidateAnalysis, chosen, editedCheck: null, aliasOwner: pair.AliasOwner);
        if (compared.Kind != ConjectureSampler.ReplayKind.Falsified)
            return Refused(assessment, "whole-subject comparison did not retain a distinguishing input");
        var row = ConjectureSampler.ValidatedEquivalenceRow(pair.Original, pair.Candidate,
            pair.OriginalAnalysis, pair.CandidateAnalysis, chosen, compared, pair.AliasOwner);
        return assessment with
        {
            Witness = EquivalenceWitness.Describe(pair.Original, pair.OriginalAnalysis, chosen),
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
            ? ConjectureSampler.RejectionKindOf(pair.Candidate, pair.CandidateAnalysis, pair.AliasOwner, rejected.Union)
            : null;
        return new EquivalenceObservation(
            Outcome(original.Kind), Outcome(candidate.Kind),
            EquivalenceWitness.NamedValues(pair.Original, pair.OriginalAnalysis, arguments),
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
        if (pair.Original.Params is not [var parameter]
            || pair.OriginalAnalysis.BaseTypeName(parameter.Type) != "Decimal") return null;
        foreach (var literal in pair.Literals)
        {
            if (literal.Kind != LiteralKind.Decimal
                || !decimal.TryParse(literal.RawValue, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out var boundary)) continue;
            foreach (var value in new[] { boundary - 0.1m, boundary + 0.1m })
            {
                if (!ConjectureSampler.AdmitsEquivalenceInput(pair.Original, parameter.Type, value, pair.OriginalAnalysis)) continue;
                var arguments = new Dictionary<string, object>(StringComparer.Ordinal) { [parameter.Name] = value };
                var compared = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalAnalysis,
                    pair.CandidateAnalysis, arguments, editedCheck: null, aliasOwner: pair.AliasOwner);
                if (compared.Kind == ConjectureSampler.ReplayKind.Falsified
                    && ConjectureSampler.ValidatedEquivalenceRow(pair.Original, pair.Candidate,
                        pair.OriginalAnalysis, pair.CandidateAnalysis, arguments, compared, pair.AliasOwner) is not null)
                    return arguments;
            }
        }
        return null;
    }

    /// <summary>The original and variant functions, or synthetic functions for
    /// an alias's whole check list, each lowered in its own scope as the
    /// sampler runs them. <c>Tainted</c> is true when either reaches an extern.</summary>
    private static (Pair? Pair, bool Tainted) Prepare(ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant)
    {
        if (variant.SubjectKind is not (MutationSubjectKind.Unknown or MutationSubjectKind.Function or MutationSubjectKind.TypeAlias))
            return (null, false);
        var originalScope = allModules.ToArray();
        var candidateScope = allModules.Select(module => ReferenceEquals(module, originalModule) ? variant.Module : module).ToArray();
        if (ExternTaintAnalyzer.Analyze(originalScope).ReachesExtern(variant.TargetFqn)
            || ExternTaintAnalyzer.Analyze(candidateScope).ReachesExtern(variant.TargetFqn)) return (null, true);
        var name = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
        originalScope = LowerClosure(originalModule, originalScope);
        candidateScope = LowerClosure(variant.Module, candidateScope);
        var original = originalScope.Single(module => module.Name == originalModule.Name);
        var candidate = candidateScope.Single(module => module.Name == variant.Module.Name);
        if (variant.SubjectKind == MutationSubjectKind.TypeAlias)
        {
            var leftAlias = CheckOwners.Functions(original)
                .SingleOrDefault(owner => owner.IsCheckOwnerProjection && owner.Name == name);
            var rightAlias = CheckOwners.Functions(candidate)
                .SingleOrDefault(owner => owner.IsCheckOwnerProjection && owner.Name == name);
            if (leftAlias is null || rightAlias is null) return (null, false);
            FunctionDecl Project(FunctionDecl owner) => owner with
            {
                Name = AliasProjectionName,
                ReturnType = owner.Params[0].Type,
                Body = new Block([], new IdentifierExpr(owner.Params[0].Name, owner.Location), owner.Location),
                IsCheckOwnerProjection = false,
                VerifyBlocks = Array.Empty<VerifyBlock>(),
            };
            var leftProjection = Project(leftAlias);
            var rightProjection = Project(rightAlias);
            original = original with { Declarations = original.Declarations.Concat(new AstNode[] { leftProjection }).ToArray() };
            candidate = candidate with { Declarations = candidate.Declarations.Concat(new AstNode[] { rightProjection }).ToArray() };
            originalScope = originalScope.Select(module => module.Name == original.Name ? original : module).ToArray();
            candidateScope = candidateScope.Select(module => module.Name == candidate.Name ? candidate : module).ToArray();
            var originalAliasAnalysis = ModuleAnalysis.Build(original, originalScope);
            var candidateAliasAnalysis = ModuleAnalysis.Build(candidate, candidateScope);
            var aliasLiterals = leftProjection.Checks.SelectMany(check => Walk(check.Condition))
                .Concat(rightProjection.Checks.SelectMany(check => Walk(check.Condition))).ToArray();
            return (new Pair(leftProjection, rightProjection, originalAliasAnalysis, candidateAliasAnalysis, aliasLiterals,
                AliasOwner: name), false);
        }
        var originalAnalysis = ModuleAnalysis.Build(original, originalScope);
        var candidateAnalysis = ModuleAnalysis.Build(candidate, candidateScope);
        var left = original.Declarations.OfType<FunctionDecl>().SingleOrDefault(function => function.Name == name);
        var right = candidate.Declarations.OfType<FunctionDecl>().SingleOrDefault(function => function.Name == name);
        if (left is null || right is null || left.Kind != FunctionKind.Pure || right.Kind != FunctionKind.Pure
            || left.Body is null || right.Body is null || left.Params.Count == 0) return (null, false);
        var literals = Literals(originalScope, variant.TargetFqn).Concat(Literals(candidateScope, variant.TargetFqn)).ToArray();
        return (new Pair(left, right, originalAnalysis, candidateAnalysis, literals, AliasOwner: null), false);
    }

    private EquivalenceAssessment Sample(Pair pair, CancellationToken cancellationToken) =>
        _sampleOverride?.Invoke()
        ?? ConjectureSampler.SampleEquivalence(pair.Original, pair.Candidate, pair.OriginalAnalysis, pair.CandidateAnalysis,
            pair.Literals, (ulong)Policy.EquivalenceSampling.Seed, (int)Policy.EquivalenceSampling.Cases, cancellationToken,
            aliasOwner: pair.AliasOwner);

    private sealed record Pair(FunctionDecl Original, FunctionDecl Candidate, ModuleAnalysis OriginalAnalysis,
        ModuleAnalysis CandidateAnalysis, IReadOnlyList<LiteralExpr> Literals, string? AliasOwner);

    private static ModuleDecl[] LowerClosure(ModuleDecl root, ModuleDecl[] scope)
    {
        var moduleLookup = UfcsRewriter.BuildModuleLookup(scope);
        var closureNames = new HashSet<string>(StringComparer.Ordinal) { root.Name };
        var queue = new Queue<ModuleDecl>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var import in current.Imports)
            {
                if (closureNames.Add(import.ModulePath)
                    && moduleLookup.TryGetValue(import.ModulePath, out var target))
                {
                    queue.Enqueue(target);
                }
            }
        }
        var closureModules = scope.Where(m => closureNames.Contains(m.Name)).ToList();
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(closureModules);
        var lowered = new ModuleDecl[scope.Length];
        for (var i = 0; i < scope.Length; i++)
        {
            lowered[i] = closureNames.Contains(scope[i].Name)
                ? UfcsRewriter.RewriteModule(scope[i], allModules: scope, moduleLookup: moduleLookup, calleeEmits: calleeEmits)
                : scope[i];
        }
        return lowered;
    }

    private static IEnumerable<LiteralExpr> Literals(IReadOnlyList<ModuleDecl> modules, string target)
    {
        var graph = CallGraph.Build(modules);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string name)
        {
            if (!reached.Add(name)) return;
            if (graph.Edges.TryGetValue(name, out var calls)) foreach (var call in calls) Visit(call);
        }
        Visit(target);
        foreach (var module in modules.OrderBy(module => module.Name, StringComparer.Ordinal))
        foreach (var declaration in module.Declarations)
        {
            var name = declaration is FunctionDecl function ? module.Name + "." + function.Name : null;
            if (name is null || !reached.Contains(name)) continue;
            foreach (var root in CodeRootEnumerator.Enumerate(module, declaration, modules))
            foreach (var literal in Walk(root.Node)) yield return literal;
        }
    }

    private static IEnumerable<LiteralExpr> Walk(AstNode node)
    {
        if (node is LiteralExpr literal) yield return literal;
        foreach (var child in AstWalk.Children(node))
        foreach (var nested in Walk(child)) yield return nested;
    }
}
