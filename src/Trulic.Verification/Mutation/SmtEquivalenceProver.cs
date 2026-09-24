using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The equivalence slot's prover seam: decide whether an indistinguishable
/// candidate computes the same function as the original over the declared
/// input domain — or refuse. A refusal is a first-class verdict: the
/// variant stays Indistinguishable and carries the refusal code and cause,
/// never silently Equivalent (ADR-0019).
/// </summary>
internal interface IEquivalenceProver
{
    EquivalenceAssessment Check(
        ModuleDecl originalModule,
        IReadOnlyList<ModuleDecl> allModules,
        MutationVariant variant,
        CancellationToken cancellationToken);
}

internal sealed record EquivalenceAssessment(
    EquivalenceVerdict Verdict,
    string? DiagnosticCode = null,
    string? Cause = null)
{
    public static EquivalenceAssessment Proved() => new(EquivalenceVerdict.Proved);
    public static EquivalenceAssessment Disproved() => new(EquivalenceVerdict.Disproved);

    public static EquivalenceAssessment Refused(string diagnosticCode, string cause) =>
        new(EquivalenceVerdict.Refused, diagnosticCode, cause);
}

/// <summary>
/// V1 equivalence check over the existing SMT fragment: express
/// <c>∀ params. Original(params) == Candidate(params)</c> as a synthetic
/// <c>proof</c> block on the original function, with the variant's mutated
/// declaration added to the module under a reserved candidate name, and
/// discharge it through <see cref="ProofDischargeEngine"/> — the same
/// refusal predicate, encoder, and ADR-0009 defect-freedom machinery every
/// real proof runs through. Defect-freedom is therefore established for the
/// whole equivalence assertion (both sides), which SUBSUMES the ADR-0019
/// side-condition delta: a variant that introduces a reachable defect the
/// original lacks can never discharge Verified — the engine either fails or
/// refuses. The conservative direction is always refusal.
/// <para>
/// The fragment is deliberately narrow, and everything outside it refuses
/// positively: only a <c>pure</c>, bodied, non-rejecting, check-free
/// function with at least one parameter is attempted (checks constrain the
/// declared domain in ways this synthetic proof does not model, and a
/// zero-parameter function quantifies over nothing); everything else —
/// unencodable parameter types, out-of-module calls, non-exact operators,
/// unprovable defect-freedom — is refused by the engine itself.
/// </para>
/// </summary>
internal sealed class SmtEquivalenceProver : IEquivalenceProver
{
    /// <summary>Reserved name the variant declaration is renamed to inside
    /// the synthetic module. Not spellable in Trulic source, so it can only
    /// collide with another tool-injected name.</summary>
    internal const string CandidateName = "__TrulicEquivalenceCandidate";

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
        if (variant.SubjectKind != MutationSubjectKind.Function)
            return Refused("the target does not resolve to a function in both the original and variant modules");
        var targetName = SimpleName(variant.TargetFqn);
        var original = FunctionNamed(originalModule, targetName);
        var mutated = FunctionNamed(variant.Module, targetName);
        if (original is null || mutated is null)
            return Refused("the target does not resolve to a function in both the original and variant modules");

        // The attempted fragment: pure, bodied, non-rejecting, check-free,
        // at least one parameter. Everything else refuses positively.
        if (original.Kind != FunctionKind.Pure) return Refused("the target function is not pure");
        if (original.Body is null || mutated.Body is null) return Refused("the target function has no body");
        if (original.Checks.Count > 0) return Refused("the target function has a check clause; constrained subject equivalence is outside the supported fragment");
        if (original.Rejects is not null) return Refused("the target function declares rejection behavior");
        if (original.Params.Count == 0) return Refused("the target function has no parameter to quantify");

        var location = original.Location;
        var candidate = mutated with
        {
            Name = CandidateName,
            VerifyBlocks = Array.Empty<VerifyBlock>(),
            ProofBlocks = Array.Empty<ProofBlock>(),
            ConjectureBlocks = Array.Empty<ConjectureBlock>(),
            Fulfills = Array.Empty<string>(),
        };

        var declarations = new List<AstNode>(originalModule.Declarations) { candidate };
        var synthetic = originalModule with { Declarations = declarations };

        // The engine's encoder and interpreter handle direct call targets
        // only, so lower UFCS the same way the dispatcher does before
        // discharging; the subject function is re-fetched from the rewritten
        // tree so the proof's enclosing function IS the encoded one.
        //
        // Rewritten against the CLOSURE, with the synthetic module standing in
        // for the original: a module-local rewrite starves the alias index and
        // the variant domains, so an imported alias or union in the candidate
        // resolves differently here than it does in the executed program — and
        // an equivalence verdict drawn from a differently-lowered tree is the
        // one answer this prover must never give.
        var rewriteScope = allModules
            .Select(m => ReferenceEquals(m, originalModule) ? synthetic : m)
            .ToList();
        var rewritten = UfcsRewriter.RewriteModule(
            synthetic,
            allModules: rewriteScope,
            moduleLookup: UfcsRewriter.BuildModuleLookup(rewriteScope),
            // Built here from the SAME scope the rewrite uses: the artifact and
            // the scope it describes must be paired by construction, and the
            // callee's fallback would build it from a set this method already
            // narrowed (ProjectWideWorkPlacementTests).
            calleeEmits: UfcsRewriter.BuildCalleeEmits(rewriteScope));
        var enclosing = FunctionNamed(rewritten, targetName);
        if (enclosing is null) return Refused("the rewritten target function cannot be resolved");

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
                    new IdentifierExpr(CandidateName, location), arguments, location),
                PatternItems: null,
                RejectsValue: null,
                EmitsValues: null,
                TaggedWith: null,
                Location: location),
            Location: location);
        var proof = new ProofBlock(
            Name: "equivalence",
            Bindings: bindings,
            Where: null,
            Assertions: new[] { assertion },
            Fulfills: Array.Empty<string>(),
            Location: location);

        var dischargeModules = Substitute(allModules, originalModule, rewritten);
        var analysis = ModuleAnalysis.Build(rewritten, dischargeModules);
        var externTaint = ExternTaintAnalyzer.Analyze(dischargeModules);
        var result = ProofDischargeEngine.Discharge(
            proof, enclosing, rewritten, analysis, externTaint);

        return result.Outcome switch
        {
            ProofDischargeEngine.Outcome.Verified => EquivalenceAssessment.Proved(),
            ProofDischargeEngine.Outcome.Failed => EquivalenceAssessment.Disproved(),
            ProofDischargeEngine.Outcome.Refused => EquivalenceAssessment.Refused(
                result.Reason == VerificationFailureReason.DefectFreedomUnproven
                    ? DiagnosticCodes.ProofRefusedDefectReachable
                    : DiagnosticCodes.ProofRefusedNonExactOperation,
                result.Detail ?? "the SMT encoder refused the equivalence assertion"),
            ProofDischargeEngine.Outcome.ExternTainted => EquivalenceAssessment.Refused(
                DiagnosticCodes.ProofTaintedByExtern,
                result.Detail ?? "the target reaches an extern function"),
            ProofDischargeEngine.Outcome.Unverified => EquivalenceAssessment.Refused(
                result.Reason == VerificationFailureReason.TimeoutInDischarge
                    ? DiagnosticCodes.ProofDischargeTimedOut
                    : DiagnosticCodes.ProofUndischarged,
                result.Detail ?? "the SMT solver did not decide the equivalence assertion"),
            _ => throw new InvalidOperationException($"Unmapped equivalence outcome: {result.Outcome}"),
        };
    }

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

    private static FunctionDecl? FunctionNamed(ModuleDecl module, string name) =>
        module.Declarations.OfType<FunctionDecl>()
            .FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified.Substring(idx + 1) : qualified;
    }
}
