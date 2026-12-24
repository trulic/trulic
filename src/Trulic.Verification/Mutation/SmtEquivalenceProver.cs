using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal interface IEquivalenceProver
{
    EquivalenceAssessment Check(
        ParsedModule originalModule,
        IReadOnlyList<ParsedModule> allModules,
        MutationVariant variant,
        CancellationToken cancellationToken);
}

/// <summary>Precomputed baseline and single-function variant state shared across equivalence proof and sampling
/// so neither re-binds or re-lowers the surrounding module scope.</summary>
internal sealed record EquivalenceContext(
    BoundModule? OriginalHir = null,
    Compiler.CoreIr.Evaluation.CoreProgram? OriginalProgram = null,
    ExternTaintAnalyzer? OriginalTaint = null,
    CallGraph? OriginalCallGraph = null,
    bool HasExternInScope = true,
    BoundModule? CandidateHir = null,
    Compiler.CoreIr.Evaluation.CoreProgram? CandidateProgram = null);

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
        ParsedModule originalModule,
        IReadOnlyList<ParsedModule> allModules,
        MutationVariant variant,
        CancellationToken cancellationToken) =>
        CheckWithContext(originalModule, allModules, variant, context: null, cancellationToken);

    internal static EquivalenceAssessment CheckWithContext(
        ParsedModule originalModule,
        IReadOnlyList<ParsedModule> allModules,
        MutationVariant variant,
        EquivalenceContext? context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(originalModule);
        ArgumentNullException.ThrowIfNull(allModules);
        ArgumentNullException.ThrowIfNull(variant);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var executionCancellation = SolverBounds.UseExecutionCancellation(cancellationToken);
            return CheckCore(originalModule, allModules, variant, context);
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
        ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules, MutationVariant variant, EquivalenceContext? context)
    {
        if (variant.SubjectKind == MutationSubjectKind.TypeAlias)
            return CheckAlias(originalModule, allModules, variant, context);
        if (KindName(variant.SubjectKind) is { } kind)
            return Refused($"the target `{variant.TargetFqn}` is {kind}, and the equivalence check decides functions and aliases only");
        var targetName = SimpleName(variant.TargetFqn);
        var originalHir = context?.OriginalHir ?? EngineModules.Bind(originalModule, allModules);
        var original = originalHir.Declaration<BoundFunctionDecl>(targetName);
        if (original is null) return Refused($"no function `{targetName}` is declared in the original module");
        var candidateModules = Substitute(allModules, originalModule, variant.Module);
        var candidateHir = context?.CandidateHir ?? EngineModules.Bind(variant.Module, candidateModules);
        var mutated = candidateHir.Declaration<BoundFunctionDecl>(targetName);
        if (mutated is null) return Refused($"no function `{targetName}` is declared in the variant module");

        return CheckFunctions(originalHir, candidateHir, allModules, candidateModules, original, mutated, context);
    }

    private static EquivalenceAssessment CheckFunctions(
        BoundModule originalHir,
        BoundModule candidateHir,
        IReadOnlyList<ParsedModule> originalModules,
        IReadOnlyList<ParsedModule> candidateModules,
        BoundFunctionDecl original,
        BoundFunctionDecl mutated,
        EquivalenceContext? context = null)
    {
        if (original.Kind != FunctionKind.Pure) return Refused("the target function is not pure");
        if (original.Body is null || mutated.Body is null) return Refused("the target function has no body");
        if (original.Parameters.Length == 0) return Refused("the target function has no parameter to quantify");
        var edited = EditedCheck(original, mutated);
        if (edited is null && BodyRejects(original.Body))
            return Refused("the target function's body rejects; the equivalence check models its `check` preconditions, not a body's rejections");
        if (edited is { ConditionChanged: false })
            return Refused("the variant changes the error a check rejects with; the equivalence check decides where a check passes, not which error it names");

        var location = original.Location;
        BoundFunctionDecl enclosing;
        BoundFunctionDecl candidate;
        string candidateName;
        if (edited is { Index: var index })
        {
            enclosing = Predicate(original, OriginalCheckName, original.Checks[index].Condition);
            candidate = Predicate(mutated, CandidateCheckName, mutated.Checks[index].Condition);
            candidateName = CandidateCheckName;
        }
        else
        {
            enclosing = original;
            candidate = mutated with
            {
                Name = CandidateName,
                Verify = [],
                Forall = [],
                Fulfills = [],
            };
            candidateName = CandidateName;
        }

        var candidateTaint = context is { HasExternInScope: false, OriginalTaint: { } cleanTaint }
            ? cleanTaint
            : ExternTaintAnalyzer.Analyze(candidateModules);
        if (ProofRefusalPredicate.Check(null, [], edited is null ? mutated : candidate, candidateHir, candidateTaint) is { } candidateRefusal)
        {
            return candidateRefusal.RefusalKind == ProofRefusalPredicate.Kind.ExternTaint
                ? EquivalenceAssessment.Refused(DiagnosticCodes.ProofTaintedByExtern, candidateRefusal.Reason)
                : EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation, candidateRefusal.Reason);
        }

        var where = edited is { Index: var checkIndex }
            ? Conjoin([.. original.Checks.Take(checkIndex).Select(c => c.Condition)], location)
            : null;

        var bindings = original.Parameters
            .Select(p => new BoundForallBinding(Synthesis.NoSyntax, p.Name, ScopeTypeOf(p.Type), p.Type.Type, false)
            {
                Synthesized = true,
                SynthesizedAt = location,
            })
            .ToImmutableArray();
        var arguments = original.Parameters
            .Select(p => (BoundExpr)new BoundBinderReference(
                Synthesis.NoSyntax, p.Type.Type, p.Name, null)
            {
                Synthesized = true,
                SynthesizedAt = location,
            })
            .ToImmutableArray();
        var slots = original.Parameters
            .Select(p => new BoundRowSlot(p.Name, BoundRowSlotKind.Parameter, null, p.Type.Type))
            .ToImmutableArray();
        var inputs = original.Parameters
            .Select((p, i) => new BoundRowInput(Synthesis.NoSyntax, arguments[i], slots[i])
            {
                Synthesized = true,
                SynthesizedAt = location,
            })
            .ToImmutableArray();
        var calleeSymbol = new BoundDeclarationSymbol(originalHir.Name, candidateName);
        var callee = new BoundFunctionReference(Synthesis.NoSyntax, null, candidateName, calleeSymbol)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
        var call = new BoundCall(Synthesis.NoSyntax, enclosing.ReturnType.Type, callee, arguments, calleeSymbol, null, null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
        var expectation = new BoundExpectation(Synthesis.NoSyntax, call, "==", null, null, null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
        var row = new BoundVerifyRow(Synthesis.NoSyntax, inputs, slots, expectation, SubjectExplicit: false, StartsFromState: false)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
        var proof = new BoundForall(Synthesis.NoSyntax, "equivalence", bindings, where, [row], [], null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };

        var analysis = originalHir.Analysis;
        var externTaint = context?.OriginalTaint ?? ExternTaintAnalyzer.Analyze(originalModules);
        var result = ProofDischargeEngine.Discharge(
            proof, enclosing, originalHir, externTaint,
            resolveRecordWitnesses: true, compareCalleeRejections: true, extraFunctions: [candidate]);

        if (result.Outcome == ProofDischargeEngine.Outcome.Failed
            && original.Parameters.Any(parameter => ConjectureSampler.UsesFractional(parameter.Type, analysis))
            && EquivalenceWitness.Values(original.Parameters.Select(p => (p.Name, ScopeTypeOf(p.Type))), analysis, result.Witness).Values is null)
            return Refused("the full exact Rational witness could not be read");

        return result.Outcome switch
        {
            ProofDischargeEngine.Outcome.Verified => EquivalenceAssessment.Proved(),
            ProofDischargeEngine.Outcome.Failed => Disproved(
                enclosing, analysis, result.Witness, result.UnreadCheck),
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
        ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules, MutationVariant variant, EquivalenceContext? context)
    {
        var name = SimpleName(variant.TargetFqn);
        var originalHir = context?.OriginalHir ?? EngineModules.Bind(originalModule, allModules);
        var candidateModules = Substitute(allModules, originalModule, variant.Module);
        var candidateHir = context?.CandidateHir ?? EngineModules.Bind(variant.Module, candidateModules);
        var original = BoundCheckOwner.Of(originalHir)
            .SingleOrDefault(owner => owner.IsCheckedType && owner.Name == name);
        var candidate = BoundCheckOwner.Of(candidateHir)
            .SingleOrDefault(owner => owner.IsCheckedType && owner.Name == name);
        if (original is null || candidate is null)
            return Refused("the alias has no checked evaluation owner");
        if (original.Checks.Length != candidate.Checks.Length
            || original.Checks.Zip(candidate.Checks, (left, right) =>
                !SameText(left.Condition, right.Condition) || !SameText(left.Rejects, right.Rejects)).Count(changed => changed) != 1)
            return Refused("the alias variant does not edit one existing check");

        return CheckFunctions(originalHir, candidateHir, allModules, candidateModules, original.AsBoundFunction(), candidate.AsBoundFunction(), context);
    }

    private static EquivalenceAssessment Disproved(
        BoundFunctionDecl original,
        ModuleAnalysis analysis,
        WitnessModel? witness,
        string? unreadCheck)
    {
        var (arguments, complete) = EquivalenceWitness.Values(
            original.Parameters.Select(p => (p.Name, ScopeTypeOf(p.Type))), analysis, witness);
        if (arguments is null) return EquivalenceAssessment.Disproved();
        return EquivalenceAssessment.Disproved(EquivalenceWitness.Describe(original, analysis, arguments))
            with { Arguments = arguments, ArgumentsComplete = complete && unreadCheck is null };
    }

    internal static (int Index, bool ConditionChanged)? EditedCheck(BoundFunctionDecl original, BoundFunctionDecl mutated)
    {
        for (var i = 0; i < original.Checks.Length && i < mutated.Checks.Length; i++)
        {
            var condition = !SameText(original.Checks[i].Condition, mutated.Checks[i].Condition);
            if (condition || !SameText(original.Checks[i].Rejects, mutated.Checks[i].Rejects))
                return (i, condition);
        }
        return null;
    }

    private static bool SameText(BoundExpr a, BoundExpr b) =>
        string.Equals(a.Spelling, b.Spelling, StringComparison.Ordinal);

    private static ScopeType ScopeTypeOf(BoundTypeRef type) => ScopeType.Of(type);

    private static BoundFunctionDecl Predicate(BoundFunctionDecl owner, string name, BoundExpr condition)
    {
        var boolType = BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], owner.Location);
        return new BoundFunctionDecl(
            Synthesis.NoSyntax,
            name,
            owner.Visibility,
            null,
            FunctionKind.Pure,
            owner.Parameters,
            new BoundTypeRef(Synthesis.NoSyntax, boolType)
            {
                Synthesized = true,
                SynthesizedAt = owner.Location,
            },
            [],
            [],
            owner.Capabilities,
            [],
            [],
            [],
            new BoundBlock(Synthesis.NoSyntax, boolType, [], condition)
            {
                Synthesized = true,
                SynthesizedAt = owner.Location,
                SynthesizedForm = BoundBlockForm.Block,
            },
            [],
            null)
        {
            Synthesized = true,
            SynthesizedAt = owner.Location,
        };
    }

    private static BoundExpr? Conjoin(ImmutableArray<BoundExpr> conditions, SourceLocation location)
    {
        if (conditions.IsEmpty) return null;
        var boolType = BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], location);
        var result = conditions[0];
        for (var i = 1; i < conditions.Length; i++)
        {
            result = new BoundBinary(Synthesis.NoSyntax, boolType, result, "&&", conditions[i])
            {
                Synthesized = true,
                SynthesizedAt = location,
            };
        }
        return result;
    }

    private static bool BodyRejects(BoundBlock body) =>
        HirWalk.DescendantsAndSelf(body).OfType<BoundReject>().Any();

    private static EquivalenceAssessment Refused(string cause) =>
        EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation, cause);

    private static List<ParsedModule> Substitute(
        IReadOnlyList<ParsedModule> allModules, ParsedModule original, ParsedModule replacement)
    {
        var list = new List<ParsedModule>(allModules.Count);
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

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified.Substring(idx + 1) : qualified;
    }
}
