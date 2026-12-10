using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal interface IEquivalenceProver
{
    EquivalenceAssessment Check(
        ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant,
        CancellationToken cancellationToken);
}

internal enum EquivalenceOutcomeKind { Returned, Rejected, Faulted, Unknown }

internal sealed record EquivalenceNamedValue(string Name, string Display);

internal sealed record EquivalenceObservation(
    EquivalenceOutcomeKind Original,
    EquivalenceOutcomeKind Variant,
    IReadOnlyList<EquivalenceNamedValue> ComparedInput,
    string? VariantRejectionDisplay);

internal sealed record EquivalenceAssessment(
    EquivalenceVerdict Verdict,
    string? DiagnosticCode = null,
    string? Cause = null,
    string? Witness = null,
    string? Row = null,
    EquivalenceSamplingEvidence? Sampling = null,
    VerificationFailureReason? Reason = null,
    IReadOnlyDictionary<string, object>? Arguments = null,
    bool ArgumentsComplete = false,
    EquivalenceEvidenceKind? EvidenceKind = null,
    EquivalenceObservation? Observation = null)
{
    public static EquivalenceAssessment Proved() => new(EquivalenceVerdict.Proved);
    public static EquivalenceAssessment Disproved(string? witness = null) =>
        new(EquivalenceVerdict.Disproved, Witness: witness);

    public static EquivalenceAssessment Refused(string diagnosticCode, string cause) =>
        new(EquivalenceVerdict.Refused, diagnosticCode, cause);
}

internal sealed class SmtEquivalenceProver : IEquivalenceProver
{
    internal const string CandidateName = "__TrulicEquivalenceCandidate";

    internal const string OriginalCheckName = "__TrulicEquivalenceCheck";
    internal const string CandidateCheckName = "__TrulicEquivalenceCandidateCheck";

    public EquivalenceAssessment Check(
        ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(originalModule);
        ArgumentNullException.ThrowIfNull(allModules);
        ArgumentNullException.ThrowIfNull(variant);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var executionCancellation = SolverBounds.UseExecutionCancellation(cancellationToken);
            return CheckCore(originalModule, allModules, variant);
        }
        catch (EncoderResourceException exception)
        {
            return new EquivalenceAssessment(EquivalenceVerdict.Refused, DiagnosticCodes.ProofUndischarged,
                exception.Message, Reason: VerificationFailureReason.OperationalResourceFailure);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // A prover crash must classify as an honest refusal, never poison the run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return EquivalenceAssessment.Refused(
                DiagnosticCodes.EncoderInternalFailure,
                $"the equivalence discharge stopped after an internal error: {ex.Message}");
        }
    }

    private static EquivalenceAssessment CheckCore(
        ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules, MutationVariant variant)
    {
        if (variant.SubjectKind == MutationSubjectKind.TypeAlias)
            return CheckAlias(originalModule, allModules, variant);
        if (KindName(variant.SubjectKind) is { } kind)
            return Refused($"the target `{variant.TargetFqn}` is {kind}, and the equivalence check decides functions and aliases only");
        var targetName = SimpleName(variant.TargetFqn);
        var original = FunctionNamed(originalModule, targetName);
        if (original is null) return Refused($"no function `{targetName}` is declared in the original module");
        var mutated = FunctionNamed(variant.Module, targetName);
        if (mutated is null) return Refused($"no function `{targetName}` is declared in the variant module");

        if (original.Kind != FunctionKind.Pure) return Refused("the target function is not pure");
        if (original.Body is null || mutated.Body is null) return Refused("the target function has no body");
        if (original.Params.Count == 0) return Refused("the target function has no parameter to quantify");
        var edited = EditedCheck(original, mutated);
        if (edited is null && BodyRejects(original.Body))
            return Refused("the target function's body rejects; the equivalence check models its `check` preconditions, not a body's rejections");
        if (edited is { ConditionChanged: false })
            return Refused("the variant changes the error a check rejects with; the equivalence check decides where a check passes, not which error it names");

        var location = original.Location;
        var extra = new List<AstNode>();
        string subjectName;
        string candidateName;
        if (edited is { Index: var index })
        {
            subjectName = OriginalCheckName;
            candidateName = CandidateCheckName;
            extra.Add(Predicate(original, OriginalCheckName, original.Checks[index].Condition));
            extra.Add(Predicate(original, CandidateCheckName, mutated.Checks[index].Condition));
        }
        else
        {
            subjectName = targetName;
            candidateName = CandidateName;
            extra.Add(mutated with
            {
                Name = CandidateName,
                VerifyBlocks = Array.Empty<VerifyBlock>(),
                ForallBlocks = Array.Empty<ForallBlock>(),
                Fulfills = Array.Empty<string>(),
            });
        }

        var declarations = new List<AstNode>(originalModule.Declarations);
        declarations.AddRange(extra);
        var synthetic = originalModule with { Declarations = declarations };

        var rewriteScope = allModules
            .Select(m => ReferenceEquals(m, originalModule) ? synthetic : m)
            .ToList();
        var rewritten = NormalizedModules.Rewrite(
            synthetic,
            rewriteScope,
            ModuleVisibility.BuildModuleLookup(rewriteScope),
            NormalizedModules.CalleeEmits(rewriteScope));
        var enclosing = FunctionNamed(rewritten, subjectName);
        if (enclosing is null) return Refused("the rewritten target function cannot be resolved");
        var where = edited is { Index: var checkIndex }
            ? Conjoin(FunctionNamed(rewritten, targetName)!.Checks.Take(checkIndex).Select(c => c.Condition).ToList(), location)
            : null;

        var bindings = original.Params
            .Select(p => (ForallBinding)new ForallBinding(p.Name, p.Type, location))
            .ToList();
        var arguments = original.Params
            .Select(p => (AstNode)new IdentifierExpr(p.Name, location))
            .ToList();
        var assertion = new VerifyAssertion(
            Inputs: arguments,
            Expected: new VerifyExpectation(
                EqualityValue: new CallExpr(
                    new IdentifierExpr(candidateName, location), arguments, location),
                PatternItems: null,
                RejectsValue: null,
                EmitsValues: null,
                TaggedWith: null,
                Location: location),
            Location: location);
        var proof = new ForallBlock(
            Name: "equivalence",
            Bindings: bindings,
            Where: where,
            Assertions: new[] { assertion },
            Fulfills: Array.Empty<string>(),
            Location: location);

        var dischargeModules = Substitute(allModules, originalModule, rewritten);
        var hir = NormalizedModules.Bind(rewritten, dischargeModules);
        var analysis = hir.Analysis;
        var externTaint = ExternTaintAnalyzer.Analyze(dischargeModules);
        var result = ProofDischargeEngine.Discharge(
            proof, enclosing, hir, externTaint,
            resolveRecordWitnesses: true, compareCalleeRejections: true);

        if (result.Outcome == ProofDischargeEngine.Outcome.Failed
            && original.Params.Any(parameter => ConjectureSampler.UsesFractional(parameter.Type, analysis))
            && EquivalenceWitness.Values(original.Params.Select(p => (p.Name, p.Type)), analysis, result.Witness).Values is null)
            return Refused("the full exact Rational witness could not be read");

        return result.Outcome switch
        {
            ProofDischargeEngine.Outcome.Verified => EquivalenceAssessment.Proved(),
            ProofDischargeEngine.Outcome.Failed => Disproved(
                FunctionNamed(rewritten, targetName)!, analysis, result.Witness),
            ProofDischargeEngine.Outcome.Refused => EquivalenceAssessment.Refused(
                result.Reason == VerificationFailureReason.DefectFreedomUnproven
                    ? DiagnosticCodes.ProofRefusedDefectReachable
                    : DiagnosticCodes.ProofRefusedNonExactOperation,
                result.Detail ?? "the SMT encoder refused the equivalence assertion"),
            ProofDischargeEngine.Outcome.ExternTainted => EquivalenceAssessment.Refused(
                DiagnosticCodes.ProofTaintedByExtern,
                result.Detail ?? "the target reaches an extern function"),
            ProofDischargeEngine.Outcome.Unverified when result.Reason == VerificationFailureReason.OperationalResourceFailure =>
                new EquivalenceAssessment(EquivalenceVerdict.Refused, DiagnosticCodes.ProofUndischarged,
                    result.Detail, Reason: result.Reason),
            ProofDischargeEngine.Outcome.Unverified => EquivalenceAssessment.Refused(
                result.Reason == VerificationFailureReason.TimeoutInDischarge
                    ? DiagnosticCodes.ProofDischargeTimedOut
                    : DiagnosticCodes.ProofUndischarged,
                result.Detail ?? "the SMT solver did not decide the equivalence assertion"),
            _ => throw new InvalidOperationException($"Unmapped equivalence outcome: {result.Outcome}"),
        };
    }

    private static EquivalenceAssessment CheckAlias(
        ModuleDecl originalModule, IReadOnlyList<ModuleDecl> allModules, MutationVariant variant)
    {
        var name = SimpleName(variant.TargetFqn);
        var original = CheckOwners.Functions(originalModule)
            .SingleOrDefault(owner => owner.IsCheckOwnerProjection && owner.Name == name);
        var candidate = CheckOwners.Functions(variant.Module)
            .SingleOrDefault(owner => owner.IsCheckOwnerProjection && owner.Name == name);
        if (original is null || candidate is null)
            return Refused("the alias has no checked evaluation owner");
        if (original.Checks.Count != candidate.Checks.Count
            || original.Checks.Zip(candidate.Checks, (left, right) =>
                !SameText(left.Condition, right.Condition) || !SameText(left.RejectsExpr, right.RejectsExpr)).Count(changed => changed) != 1)
            return Refused("the alias variant does not edit one existing check");

        FunctionDecl Project(FunctionDecl owner) => owner with
        {
            Name = EquivalenceChecker.AliasProjectionName,
            IsCheckOwnerProjection = false,
            VerifyBlocks = Array.Empty<VerifyBlock>(),
        };
        var projected = originalModule with
        {
            Declarations = originalModule.Declarations.Concat(new AstNode[] { Project(original) }).ToArray(),
        };
        var changed = originalModule with
        {
            Declarations = originalModule.Declarations.Concat(new AstNode[] { Project(candidate) }).ToArray(),
        };
        var assessment = CheckCore(projected, Substitute(allModules, originalModule, projected), variant with
        {
            Module = changed,
            TargetFqn = originalModule.Name + "." + EquivalenceChecker.AliasProjectionName,
            SubjectKind = MutationSubjectKind.Function,
        });
        return assessment;
    }

    private static EquivalenceAssessment Disproved(
        FunctionDecl original,
        ModuleAnalysis analysis,
        WitnessModel? witness)
    {
        var (arguments, complete) = EquivalenceWitness.Values(
            original.Params.Select(p => (p.Name, p.Type)), analysis, witness);
        if (arguments is null) return EquivalenceAssessment.Disproved();
        return EquivalenceAssessment.Disproved(EquivalenceWitness.Describe(original, analysis, arguments))
            with { Arguments = arguments, ArgumentsComplete = complete };
    }

    internal static (int Index, bool ConditionChanged)? EditedCheck(FunctionDecl original, FunctionDecl mutated)
    {
        for (var i = 0; i < original.Checks.Count && i < mutated.Checks.Count; i++)
        {
            var condition = !SameText(original.Checks[i].Condition, mutated.Checks[i].Condition);
            if (condition || !SameText(original.Checks[i].RejectsExpr, mutated.Checks[i].RejectsExpr))
                return (i, condition);
        }
        return null;
    }

    private static bool SameText(AstNode a, AstNode b) =>
        string.Equals(TrulicExpressionFormatter.Format(a), TrulicExpressionFormatter.Format(b), StringComparison.Ordinal);

    private static FunctionDecl Predicate(FunctionDecl owner, string name, AstNode condition) =>
        new(
            FunctionKind.Pure,
            name,
            owner.Params,
            TypeRef.Simple("Boolean"),
            Rejects: null,
            Capabilities: owner.Capabilities,
            Checks: Array.Empty<CheckClause>(),
            VerifyBlocks: Array.Empty<VerifyBlock>(),
            Body: new Block(Array.Empty<AstNode>(), condition, owner.Location),
            Doc: null,
            Fulfills: Array.Empty<string>(),
            Location: owner.Location);

    private static AstNode? Conjoin(List<AstNode> conditions, SourceLocation location)
    {
        if (conditions.Count == 0) return null;
        var result = conditions[0];
        for (var i = 1; i < conditions.Count; i++)
            result = new BinaryExpr(result, "&&", conditions[i], location);
        return result;
    }

    private static bool BodyRejects(Block body) =>
        RejectionSites.FindRejectStatements(body).Any();

    private static EquivalenceAssessment Refused(string cause) =>
        EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation, cause);

    private static List<ModuleDecl> Substitute(
        IReadOnlyList<ModuleDecl> allModules, ModuleDecl original, ModuleDecl replacement)
    {
        var list = new List<ModuleDecl>(allModules.Count);
        foreach (var module in allModules)
            list.Add(ReferenceEquals(module, original) ? replacement : module);
        return list;
    }

    private static string? KindName(MutationSubjectKind kind) => kind switch
    {
        MutationSubjectKind.TypeAlias => "a type alias",
        MutationSubjectKind.Shape => "a shape",
        MutationSubjectKind.Entity => "an entity",
        MutationSubjectKind.Union => "a union",
        _ => null,
    };

    private static FunctionDecl? FunctionNamed(ModuleDecl module, string name) =>
        module.Declarations.OfType<FunctionDecl>()
            .FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified.Substring(idx + 1) : qualified;
    }
}
