using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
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

/// <param name="Witness">On a disproof, the distinguishing input, as the message
/// names it (<c>n = 10</c>); null when it could not be read.</param>
/// <param name="Row">On a disproof, the verify row that kills the variant:
/// the witness input and what the original does there, or a blank expected
/// side for sampling. Null when no suitable literal row can be written.</param>
/// <param name="RowNote">What <paramref name="Row"/> leaves out, when it
/// states a rejection's member without the payload; null otherwise.</param>
/// <param name="Sampling">Measured inputs and prover provenance when the
/// comparison used sampling, or when sampling cross-checked Z3's proof
/// (#1049); null for an SMT-only assessment.</param>
/// <param name="Arguments">On a Z3 disproof, Z3's input as interpreter
/// values, so the cross-check can run both functions there (#1049).
/// <see cref="EquivalenceChecker"/> clears it after the cross-check, and it
/// is never persisted.</param>
/// <param name="ArgumentsComplete">Whether Z3 chose every value in
/// <paramref name="Arguments"/>; false when one was left free and took its
/// zero.</param>
internal sealed record EquivalenceAssessment(
    EquivalenceVerdict Verdict,
    string? DiagnosticCode = null,
    string? Cause = null,
    string? Witness = null,
    string? Row = null,
    string? RowNote = null,
    EquivalenceSamplingEvidence? Sampling = null,
    VerificationFailureReason? Reason = null,
    IReadOnlyDictionary<string, object>? Arguments = null,
    bool ArgumentsComplete = false)
{
    public static EquivalenceAssessment Proved() => new(EquivalenceVerdict.Proved);
    public static EquivalenceAssessment Disproved(string? witness = null, string? row = null, string? rowNote = null) =>
        new(EquivalenceVerdict.Disproved, Witness: witness, Row: row, RowNote: rowNote);

    public static EquivalenceAssessment Refused(string diagnosticCode, string cause) =>
        new(EquivalenceVerdict.Refused, diagnosticCode, cause);
}

/// <summary>
/// Equivalence check over the existing SMT fragment: express
/// <c>∀ params. Original(params) == Candidate(params)</c> as a synthetic
/// <c>verify … forall</c> block on the original function, with the variant's mutated
/// declaration added to the module under a reserved candidate name, and
/// discharge it through <see cref="ProofDischargeEngine"/> — the same
/// refusal predicate and encoder every real proof runs through. The
/// comparison mode requires equal fault domains and equal observations
/// wherever neither side faults; ordinary claims still require defect-freedom.
/// See <see cref="SmtEncoder.CompareCalleeRejections"/>.
/// <para>
/// The checks of the functions either side calls are not assumed, as a proof
/// row assumes them, because whether a call rejects is part of what the two
/// sides compute. Under the function's own checks, the original's callees
/// must reject exactly where the candidate's do, and the two must return the
/// same value where neither does. Assuming them would compare the bodies only
/// where both callees pass, so a variant that makes a callee reject more would
/// read as equivalent.
/// </para>
/// <para>
/// The function's <c>check</c> preconditions are antecedents, as they are for
/// any proof row (#499): the bodies are compared only where the checks admit
/// the input, which is where either body runs. That holds only while both
/// sides have the same checks, so a variant that edits a check is decided
/// apart: the two are equivalent exactly when the edited check passes on the
/// same inputs as the original wherever the checks before it pass (the bodies
/// are the same, and a later check sees the same inputs).
/// </para>
/// <para>
/// The fragment is deliberately narrow, and everything outside it refuses
/// positively: only a <c>pure</c>, bodied function with at least one
/// parameter whose body rejects nothing itself is attempted for body edits (a zero-parameter
/// function quantifies over nothing, and a rejecting body is a partiality the
/// encoder does not model); everything else — unencodable parameter types,
/// out-of-module calls, non-exact operators, unmodelled defects — is
/// refused by the engine itself. Check edits compare predicates independently
/// of the unchanged body; checked aliases use <see cref="CheckOwners"/> parameters.
/// </para>
/// <para>
/// A disproof carries Z3's input and, where it can be spelled, the row that
/// states what the original does there (<see cref="EquivalenceWitness"/>).
/// </para>
/// </summary>
internal sealed class SmtEquivalenceProver : IEquivalenceProver
{
    /// <summary>Reserved name the variant declaration is renamed to inside
    /// the synthetic module. Not spellable in Trulic source, so it can only
    /// collide with another tool-injected name.</summary>
    internal const string CandidateName = "__TrulicEquivalenceCandidate";

    /// <summary>Reserved names of the two predicates a check-edit variant is
    /// decided by: the original's edited check and the variant's.</summary>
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
            return Refused($"the target `{variant.TargetFqn}` is {kind}, and the equivalence check decides functions only");
        var targetName = SimpleName(variant.TargetFqn);
        var original = FunctionNamed(originalModule, targetName);
        if (original is null) return Refused($"no function `{targetName}` is declared in the original module");
        var mutated = FunctionNamed(variant.Module, targetName);
        if (mutated is null) return Refused($"no function `{targetName}` is declared in the variant module");

        // The attempted fragment: pure, bodied, at least one parameter, and a
        // body that rejects nothing itself. Everything else refuses positively.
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
            // A check edit: the bodies are the same, so compare the edited
            // check with the original's wherever the checks before it pass.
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
        var analysis = ModuleAnalysis.Build(rewritten, dischargeModules);
        var externTaint = ExternTaintAnalyzer.Analyze(dischargeModules);
        var result = ProofDischargeEngine.Discharge(
            proof, enclosing, rewritten, analysis, externTaint,
            resolveRecordWitnesses: true, compareCalleeRejections: true);

        if (result.Outcome == ProofDischargeEngine.Outcome.Failed
            && original.Params.Any(parameter => ConjectureSampler.UsesFractional(parameter.Type, analysis)))
        {
            var replayOriginal = FunctionNamed(rewritten, subjectName)!;
            var replayCandidate = FunctionNamed(rewritten, candidateName)!;
            var inputs = EquivalenceWitness.Values(replayOriginal.Params.Select(p => (p.Name, p.Type)), analysis, result.Witness).Values;
            if (inputs is null)
                return Refused("the full exact Rational witness could not be read");
            var replay = ConjectureSampler.ReplayEquivalence(replayOriginal, replayCandidate, analysis, analysis, inputs, null);
            if (replay.Kind == ConjectureSampler.ReplayKind.Held)
                return EquivalenceAssessment.Refused(DiagnosticCodes.ToolchainDisagreement,
                    $"Z3 found an input that tells the variant apart, and the run gives the same result for both there: {replay.Detail}");
            if (replay.Kind != ConjectureSampler.ReplayKind.Falsified)
                return Refused($"the full exact Rational witness did not replay a value or fault-domain difference: {replay.Detail}");
        }

        return result.Outcome switch
        {
            ProofDischargeEngine.Outcome.Verified => EquivalenceAssessment.Proved(),
            ProofDischargeEngine.Outcome.Failed => Disproved(
                FunctionNamed(rewritten, targetName)!, analysis, result.Witness,
                Callable(rewritten, dischargeModules, analysis)),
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

        const string projectionName = "__TrulicEquivalenceAlias";
        FunctionDecl Project(FunctionDecl owner) => owner with
        {
            Name = projectionName,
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
            TargetFqn = originalModule.Name + "." + projectionName,
            SubjectKind = MutationSubjectKind.Function,
        });
        // A Boolean predicate row is not a checked-alias constructor row.
        return assessment with { Row = null, RowNote = null };
    }

    private static EquivalenceAssessment Disproved(
        FunctionDecl original,
        ModuleAnalysis analysis,
        WitnessModel? witness,
        IReadOnlyDictionary<string, FunctionDecl> callable)
    {
        var (arguments, complete) = EquivalenceWitness.Values(
            original.Params.Select(p => (p.Name, p.Type)), analysis, witness);
        if (arguments is null) return EquivalenceAssessment.Disproved();
        var row = EquivalenceWitness.Row(original, analysis, arguments, callable, out var note);
        return EquivalenceAssessment.Disproved(
            EquivalenceWitness.Describe(original, analysis, arguments), row, note)
            with { Arguments = arguments, ArgumentsComplete = complete };
    }

    /// <summary>
    /// The functions a row's expected side may run: the module's own, then
    /// those of the modules it imports. An imported name two of those modules
    /// declare is left out rather than guessed, so its call stays unknown and
    /// the error names the input alone.
    /// </summary>
    private static Dictionary<string, FunctionDecl> Callable(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules, ModuleAnalysis analysis)
    {
        var callable = new Dictionary<string, FunctionDecl>(analysis.FunctionsByName, StringComparer.Ordinal);
        var imported = module.Imports
            .SelectMany(import => modules.Where(m => string.Equals(m.Name, import.ModulePath, StringComparison.Ordinal)))
            .Distinct()
            .SelectMany(m => m.Declarations.OfType<FunctionDecl>())
            .GroupBy(f => f.Name, StringComparer.Ordinal);
        foreach (var group in imported)
        {
            if (group.Count() == 1) callable.TryAdd(group.Key, group.Single());
        }
        return callable;
    }

    /// <summary>The check a variant edits, and whether the edit is in its
    /// condition; null when the checks read the same.</summary>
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

    /// <summary>A check-free predicate over the function's parameters that
    /// returns <paramref name="condition"/>.</summary>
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

    /// <summary>The declaration kind a non-function subject names in a
    /// refusal; null for a function, or for a variant that records no kind,
    /// which is then looked up as a function.</summary>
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
