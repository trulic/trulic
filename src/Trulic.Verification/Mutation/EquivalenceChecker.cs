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

internal sealed class EquivalenceChecker(IEquivalenceProver? prover = null) : IEquivalenceProver
{
    private readonly IEquivalenceProver _prover = prover ?? new SmtEquivalenceProver();

    public EquivalenceAssessment Check(ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(originalModule);
        ArgumentNullException.ThrowIfNull(allModules);
        ArgumentNullException.ThrowIfNull(variant);
        cancellationToken.ThrowIfCancellationRequested();
        try { return CheckCore(originalModule, allModules, variant, cancellationToken); }
        catch (EncoderResourceException exception)
        {
            return new EquivalenceAssessment(EquivalenceVerdict.Refused, DiagnosticCodes.ProofUndischarged,
                exception.Message, Reason: VerificationFailureReason.OperationalResourceFailure);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            return EquivalenceAssessment.Refused(DiagnosticCodes.EncoderInternalFailure,
                $"equivalence preparation stopped: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private EquivalenceAssessment CheckCore(ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant, CancellationToken cancellationToken)
    {
        var assessment = _prover.Check(originalModule, allModules, variant, cancellationToken);
        if (assessment.Reason == VerificationFailureReason.OperationalResourceFailure
            || assessment.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement) return assessment;
        cancellationToken.ThrowIfCancellationRequested();
        var checkedAssessment = assessment.Verdict switch
        {
            EquivalenceVerdict.Refused => SampleRefusal(assessment, originalModule, allModules, variant, cancellationToken),
            EquivalenceVerdict.Proved => CrossCheckProof(assessment, originalModule, allModules, variant, cancellationToken),
            EquivalenceVerdict.Disproved => CrossCheckDisproof(assessment, originalModule, allModules, variant),
            _ => assessment,
        };
        // Z3's input values are the prover's hand-off to the cross-check; the
        // witness text carries the same input onward.
        return checkedAssessment with { Arguments = null, ArgumentsComplete = false };
    }

    /// <summary>Samples a variant Z3 refused to decide, so the variant is
    /// equivalent by sampling or told apart at a drawn input.</summary>
    private static EquivalenceAssessment SampleRefusal(EquivalenceAssessment assessment, ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules, MutationVariant variant, CancellationToken cancellationToken)
    {
        var (pair, tainted) = Prepare(originalModule, allModules, variant);
        if (tainted) return EquivalenceAssessment.Refused(DiagnosticCodes.ProofTaintedByExtern, "extern-tainted equivalence has only the row oracle");
        if (pair is null) return assessment;
        var sampled = Sample(pair, cancellationToken);
        return sampled with { Sampling = sampled.Sampling! with
            { ProverDiagnosticCode = assessment.DiagnosticCode, ProverCause = assessment.Cause } };
    }

    /// <summary>
    /// Samples a variant Z3 proved equivalent (#1049). Sampling that agrees
    /// stays a proof, with the samples as its cross-check; sampling that
    /// cannot run stays a proof, with the reason in the evidence; a drawn input
    /// that tells the two apart makes the variant a survivor at that input,
    /// with <c>TRULIC3024</c>, because Z3 and the run disagree.
    /// </summary>
    private static EquivalenceAssessment CrossCheckProof(EquivalenceAssessment assessment, ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules, MutationVariant variant, CancellationToken cancellationToken)
    {
        var (pair, _) = Prepare(originalModule, allModules, variant);
        if (pair is null) return assessment;
        var sampled = Sample(pair, cancellationToken);
        if (sampled.Reason == VerificationFailureReason.OperationalResourceFailure) return sampled;
        return sampled.Verdict == EquivalenceVerdict.Disproved
            ? sampled with
            {
                DiagnosticCode = DiagnosticCodes.ToolchainDisagreement,
                Cause = $"Z3 proved the variant equivalent, and the run tells it apart at {sampled.Witness}",
            }
            : assessment with { Sampling = sampled.Sampling };
    }

    /// <summary>
    /// Runs both functions at the input Z3 chose to tell them apart (#1049).
    /// When the two differ there, Z3 is confirmed and the disproof stands.
    /// When they agree, Z3 and the run disagree: the variant is not counted
    /// as told apart, and it carries <c>TRULIC3024</c>. A run that cannot
    /// answer leaves the disproof as it is, with the reason as its cause.
    /// </summary>
    private static EquivalenceAssessment CrossCheckDisproof(EquivalenceAssessment assessment, ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules, MutationVariant variant)
    {
        if (assessment.Arguments is not { } arguments)
            return assessment with { Cause = "not cross-checked: Z3's input holds a value the interpreter cannot build" };
        var (pair, _) = Prepare(originalModule, allModules, variant);
        if (pair is null) return assessment with { Cause = "not cross-checked: the interpreter cannot run this function" };
        var edited = SmtEquivalenceProver.EditedCheck(pair.Original, pair.Candidate)?.Index;
        var replay = ConjectureSampler.ReplayEquivalence(pair.Original, pair.Candidate, pair.OriginalAnalysis,
            pair.CandidateAnalysis, arguments, edited);
        EquivalenceAssessment Disputed(string what) => EquivalenceAssessment.Refused(DiagnosticCodes.ToolchainDisagreement,
            $"Z3 found an input that tells the variant apart, and {what}: {replay.Detail}") with { Witness = assessment.Witness };
        return replay.Kind switch
        {
            ConjectureSampler.ReplayKind.Falsified => assessment,
            ConjectureSampler.ReplayKind.Held => Disputed("the run gives the same result for both there"),
            ConjectureSampler.ReplayKind.OutsideDomain when assessment.ArgumentsComplete =>
                Disputed("that input is outside the function's checks when run"),
            _ when pair.Original.Params.Any(parameter => ConjectureSampler.UsesFractional(parameter.Type, pair.OriginalAnalysis)) =>
                EquivalenceAssessment.Refused(DiagnosticCodes.ProofUndischarged,
                    $"the full exact Rational witness could not be validated: {replay.Detail}"),
            _ => assessment with { Cause = $"not cross-checked: {replay.Detail}" },
        };
    }

    /// <summary>The original and the variant's function, each lowered in its
    /// own scope as the sampler runs them; null when it is not a pure,
    /// bodied function with a parameter. <c>Tainted</c> is true when either
    /// reaches an extern.</summary>
    private static (Pair? Pair, bool Tainted) Prepare(ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant)
    {
        if (variant.SubjectKind is not (MutationSubjectKind.Unknown or MutationSubjectKind.Function)) return (null, false);
        var originalScope = allModules.ToArray();
        var candidateScope = allModules.Select(module => ReferenceEquals(module, originalModule) ? variant.Module : module).ToArray();
        if (ExternTaintAnalyzer.Analyze(originalScope).ReachesExtern(variant.TargetFqn)
            || ExternTaintAnalyzer.Analyze(candidateScope).ReachesExtern(variant.TargetFqn)) return (null, true);
        var name = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
        originalScope = originalScope.Select(module => Lower(module, originalScope)).ToArray();
        candidateScope = candidateScope.Select(module => Lower(module, candidateScope)).ToArray();
        var original = originalScope.Single(module => module.Name == originalModule.Name);
        var candidate = candidateScope.Single(module => module.Name == variant.Module.Name);
        var left = original.Declarations.OfType<FunctionDecl>().SingleOrDefault(function => function.Name == name);
        var right = candidate.Declarations.OfType<FunctionDecl>().SingleOrDefault(function => function.Name == name);
        if (left is null || right is null || left.Kind != FunctionKind.Pure || right.Kind != FunctionKind.Pure
            || left.Body is null || right.Body is null || left.Params.Count == 0) return (null, false);
        var literals = Literals(originalScope, variant.TargetFqn).Concat(Literals(candidateScope, variant.TargetFqn)).ToArray();
        return (new Pair(left, right, ModuleAnalysis.Build(original, originalScope),
            ModuleAnalysis.Build(candidate, candidateScope), literals), false);
    }

    private static EquivalenceAssessment Sample(Pair pair, CancellationToken cancellationToken) =>
        ConjectureSampler.SampleEquivalence(pair.Original, pair.Candidate, pair.OriginalAnalysis, pair.CandidateAnalysis,
            pair.Literals, (ulong)Policy.EquivalenceSampling.Seed, (int)Policy.EquivalenceSampling.Cases, cancellationToken);

    private sealed record Pair(FunctionDecl Original, FunctionDecl Candidate, ModuleAnalysis OriginalAnalysis,
        ModuleAnalysis CandidateAnalysis, IReadOnlyList<LiteralExpr> Literals);

    private static ModuleDecl Lower(ModuleDecl module, IReadOnlyList<ModuleDecl> scope) =>
        UfcsRewriter.RewriteModule(module, allModules: scope, moduleLookup: UfcsRewriter.BuildModuleLookup(scope),
            calleeEmits: UfcsRewriter.BuildCalleeEmits(scope));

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
