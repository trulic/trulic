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
        if (assessment.Verdict != EquivalenceVerdict.Refused
            || assessment.Reason == VerificationFailureReason.OperationalResourceFailure) return assessment;
        cancellationToken.ThrowIfCancellationRequested();
        if (variant.SubjectKind is not (MutationSubjectKind.Unknown or MutationSubjectKind.Function)) return assessment;
        var originalScope = allModules.ToArray();
        var candidateScope = allModules.Select(module => ReferenceEquals(module, originalModule) ? variant.Module : module).ToArray();
        var originalTaint = ExternTaintAnalyzer.Analyze(originalScope);
        var candidateTaint = ExternTaintAnalyzer.Analyze(candidateScope);
        if (originalTaint.ReachesExtern(variant.TargetFqn) || candidateTaint.ReachesExtern(variant.TargetFqn))
            return EquivalenceAssessment.Refused(DiagnosticCodes.ProofTaintedByExtern, "extern-tainted equivalence has only the row oracle");
        var name = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
        originalScope = originalScope.Select(module => Lower(module, originalScope)).ToArray();
        candidateScope = candidateScope.Select(module => Lower(module, candidateScope)).ToArray();
        var original = originalScope.Single(module => module.Name == originalModule.Name);
        var candidate = candidateScope.Single(module => module.Name == variant.Module.Name);
        var left = original.Declarations.OfType<FunctionDecl>().SingleOrDefault(function => function.Name == name);
        var right = candidate.Declarations.OfType<FunctionDecl>().SingleOrDefault(function => function.Name == name);
        if (left is null || right is null || left.Kind != FunctionKind.Pure || right.Kind != FunctionKind.Pure
            || left.Body is null || right.Body is null || left.Params.Count == 0) return assessment;
        var originalAnalysis = ModuleAnalysis.Build(original, originalScope);
        var candidateAnalysis = ModuleAnalysis.Build(candidate, candidateScope);
        var literals = Literals(originalScope, variant.TargetFqn).Concat(Literals(candidateScope, variant.TargetFqn)).ToArray();
        var sampled = ConjectureSampler.SampleEquivalence(left, right, originalAnalysis, candidateAnalysis,
            literals,
            (ulong)Policy.EquivalenceSampling.Seed, (int)Policy.EquivalenceSampling.Cases, cancellationToken);
        return sampled with { Sampling = sampled.Sampling! with
            { ProverDiagnosticCode = assessment.DiagnosticCode, ProverCause = assessment.Cause } };
    }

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
