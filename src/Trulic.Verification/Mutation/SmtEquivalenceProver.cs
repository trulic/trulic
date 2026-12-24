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
using Trulic.Verification.Coverage;
using Trulic.Verification.Smt;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Lowering;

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
    /// <summary>Whether the prover compared which arm or check decides an input, not the whole result. A disproof then
    /// names an input that the order decides, and the results there can still be equal.</summary>
    internal bool ComparesOrder { get; init; }

    /// <summary>Whether Z3 found an input that gets another rejection when two checks change places, where no run could
    /// replay it.</summary>
    internal bool FoundOrder { get; init; }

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
        if (variant.Op == MutationOp.CheckReorder)
            return CheckOrder(originalModule, allModules, variant, context) with { ComparesOrder = true };
        if (variant.SubjectKind == MutationSubjectKind.TypeAlias)
            return CheckAlias(originalModule, allModules, variant, context);
        if (KindName(variant.SubjectKind) is not null && variant.Op == MutationOp.UpdateDeletion
            && CheckRemovedUpdate(originalModule, allModules, variant, context) is { } update)
            return update;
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

        original = WithCapabilities(original);
        mutated = WithCapabilities(mutated);
        var whole = CheckFunctions(originalHir, candidateHir, allModules, candidateModules, original, mutated, context);
        return variant.Op == MutationOp.ArmReorder && whole.Verdict == EquivalenceVerdict.Refused
            && whole.Reason != VerificationFailureReason.OperationalResourceFailure
            && ArmOrder() is { Verdict: not EquivalenceVerdict.Refused } order
                ? order with { ComparesOrder = true } : whole;

        // Whether each input takes one arm in both orders. It decides where the results of the arms do not encode.
        EquivalenceAssessment? ArmOrder()
        {
            if (original.Body is null || mutated.Body is null || original.Parameters.IsEmpty) return null;
            foreach (var decision in HirWalk.DescendantsAndSelf(original.Body))
            {
                var arms = ArmsOf(decision);
                var from = arms.FindIndex(arm => arm.Location == variant.Location);
                if (from < 0) continue;
                var to = arms.FindIndex(arm => arm.End == variant.End);
                if (to <= from || HirWalk.DescendantsAndSelf(mutated.Body)
                    .FirstOrDefault(node => node.Location == decision.Location && ArmsOf(node).Count == arms.Count) is not BoundExpr moved)
                    return null;
                var numbers = Enumerable.Range(0, arms.Count).ToList();
                var written = DecisionNumber.OfArm(original.Body, (BoundExpr)decision, [.. numbers]);
                numbers.RemoveAt(from);
                numbers.Insert(to, from);
                return written is not null && DecisionNumber.OfArm(mutated.Body, moved, numbers) is { } reordered
                    ? Compare(
                        Decision(original, OriginalCheckName, "Integer", written), Decision(mutated, CandidateCheckName, "Integer", reordered),
                        Conjoin([.. original.Checks.Select(check => check.Condition)], original.Location),
                        refusedFor: null, originalHir, candidateHir, allModules, candidateModules, context, whereDecided: true)
                    : null;
            }
            return null;
        }

        static List<BoundNode> ArmsOf(BoundNode node) => node switch
        {
            BoundMatch match => [.. match.Arms],
            BoundTable table => [.. table.Rows],
            _ => [],
        };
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
        if (original.Kind == FunctionKind.Extern) return Refused("the host implements the target function");
        if (!original.CommandEvents.IsEmpty || !mutated.CommandEvents.IsEmpty) return Refused("the target function emits an event");
        if (original.Body is null || mutated.Body is null) return Refused("the target function has no body");
        if (original.Parameters.Length == 0) return Refused("the target function has no parameter to quantify");
        var edited = EditedCheck(original, mutated);
        if (edited is { ConditionChanged: false })
            return Refused("the variant changes the error a check rejects with; the equivalence check decides where a check passes, not which error it names");

        if (edited is { Index: var index })
            return Compare(
                Decision(original, OriginalCheckName, "Boolean", original.Checks[index].Condition),
                Decision(mutated, CandidateCheckName, "Boolean", mutated.Checks[index].Condition),
                Conjoin([.. original.Checks.Take(index).Select(c => c.Condition)], original.Location),
                refusedFor: null, originalHir, candidateHir, originalModules, candidateModules, context);
        return Compare(
            original, mutated with { Name = CandidateName, Verify = [], Forall = [], Fulfills = [] },
            where: null, refusedFor: mutated, originalHir, candidateHir, originalModules, candidateModules, context);
    }

    /// <summary>Whether the exchange of two adjacent checks changes which rejection an input gets. Both orders become a
    /// function that numbers its outcome: neither check fails, or the first or the second one rejects.</summary>
    private static EquivalenceAssessment CheckOrder(
        ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules, MutationVariant variant, EquivalenceContext? context)
    {
        var name = SimpleName(variant.TargetFqn);
        var originalHir = context?.OriginalHir ?? EngineModules.Bind(originalModule, allModules);
        var candidateModules = Substitute(allModules, originalModule, variant.Module);
        var candidateHir = context?.CandidateHir ?? EngineModules.Bind(variant.Module, candidateModules);
        var isType = KindName(variant.SubjectKind) is not null;
        if (Owner(originalHir) is { } original && Owner(candidateHir) is { } candidate
            && EditedCheck(original, candidate) is { Index: var at })
        {
            var where = Conjoin([.. original.Checks.Take(at).Select(check => check.Condition)], original.Location);
            return Exchanged(original.Checks, candidate.Checks, at) is var (written, reordered)
                ? Decided(original, candidate, written, reordered, where, []) : Refused(OpenPayload);
        }

        // An arrow's checks run where the state, the guard and the earlier arrows let the arrow take the input.
        return Every(ArrowsOf(originalHir, allModules).Zip(ArrowsOf(candidateHir, candidateModules), (before, after) =>
            Exchanged(before.Checks, after.Checks, before.At) is not var (written, reordered) ? Refused(OpenPayload)
            : Reached(before, written) is not { } first || Reached(after, reordered) is not { } second ? Refused(NoArrow)
            : Decided(before.Projection.Function, after.Projection.Function, first, second, where: null, before.Projection.Dependencies)))
            ?? Refused(NoArrow);

        BoundFunctionDecl? Owner(BoundModule hir) => BoundCheckOwner.Of(hir)
            .SingleOrDefault(owner => owner.IsCheckedType == isType && owner.Name == name)?.AsBoundFunction() is { } owned
            ? WithCapabilities(owned) : null;

        EquivalenceAssessment Decided(BoundFunctionDecl before, BoundFunctionDecl after, BoundExpr written, BoundExpr reordered,
            BoundExpr? where, IReadOnlyList<BoundFunctionDecl> dependencies) => Compare(
                Decision(before, OriginalCheckName, "Integer", written), Decision(after, CandidateCheckName, "Integer", reordered),
                where, refusedFor: null, originalHir, candidateHir, allModules, candidateModules, context, whereDecided: true, dependencies);

        // The two orders of the checks at `at`, or null when the payloads of one kind cannot be compared part by part.
        (BoundExpr Written, BoundExpr Reordered)? Exchanged(ImmutableArray<BoundCheck> before, ImmutableArray<BoundCheck> after, int at)
        {
            if (!ComparePayloads(after[at + 1].Rejects, after[at].Rejects, messages: isType, candidateHir, out var equal)) return null;
            var location = before[at].Location;
            BoundExpr Number(int value) => DecisionNumber.Of(value, location);
            return (If(before[at].Condition, If(before[at + 1].Condition, Number(0), Number(2)), Number(1)),
                If(after[at].Condition, If(after[at + 1].Condition, Number(0), Number(1)),
                    equal is null ? Number(2) : If(after[at + 1].Condition, Number(2), If(equal, Number(1), Number(2)))));
        }

        IEnumerable<(TransitionOutcomeFunctions.Projection Projection, ImmutableArray<BoundCheck> Checks, int At)> ArrowsOf(
            BoundModule hir, IReadOnlyList<ParsedModule> modules)
        {
            foreach (var projection in TransitionOutcomeFunctions.Build(hir, ModuleVisibility.BuildModuleLookup(modules)))
                foreach (var arrow in projection.Owner.Arrows)
                    for (var at = 0; at + 1 < arrow.Checks.Length; at++)
                        if (arrow.Checks[at].Location == variant.Location) yield return (projection, arrow.Checks, at);
        }

        static BoundExpr? Reached((TransitionOutcomeFunctions.Projection Projection, ImmutableArray<BoundCheck> Checks, int At) arrow, BoundExpr number) =>
            arrow.Projection.Function.Body is { } body && HirWalk.DescendantsAndSelf(body).OfType<BoundConditional>()
                .FirstOrDefault(step => ReferenceEquals(step.Condition, arrow.Checks[arrow.At].Condition)) is { } decision
                ? DecisionNumber.In(body, decision, number, elsewhere: 0) : null;
    }

    /// <summary>The answer for a clause that several transitions run: an input that one of them tells apart, then the
    /// first refusal, then a proof. Null when no transition runs it.</summary>
    private static EquivalenceAssessment? Every(IEnumerable<EquivalenceAssessment> assessments)
    {
        EquivalenceAssessment? answer = null;
        foreach (var assessment in assessments)
        {
            if (assessment.Verdict == EquivalenceVerdict.Disproved) return assessment;
            if (answer is null or { Verdict: EquivalenceVerdict.Proved }) answer = assessment;
        }
        return answer;
    }

    /// <summary>Whether an arrow gives each input that it accepts the same field without its update: the field holds the
    /// written value already. Null when the comparison does not read the update.</summary>
    private static EquivalenceAssessment? CheckRemovedUpdate(
        ParsedModule originalModule, IReadOnlyList<ParsedModule> allModules, MutationVariant variant, EquivalenceContext? context)
    {
        var hir = context?.OriginalHir ?? EngineModules.Bind(originalModule, allModules);
        return Every(TransitionOutcomeFunctions.Build(hir, ModuleVisibility.BuildModuleLookup(allModules))
            .SelectMany(projection => projection.Owner.Arrows
                .Select(arrow => (Projection: projection, Site: projection.Owner.SiteOf(arrow).Location, arrow.Checks,
                    Update: arrow.Updates.OfType<BoundFieldInit>().FirstOrDefault(update => update.Location == variant.Location)))
                .Where(arrow => arrow.Update is not null))
            .Select(arrow => Kept(arrow.Projection, arrow.Site, arrow.Checks, arrow.Update!) ?? Refused(NoArrow)))
            is { Verdict: not EquivalenceVerdict.Refused } answer ? answer : null;

        EquivalenceAssessment? Kept(
            TransitionOutcomeFunctions.Projection projection, SourceLocation site, ImmutableArray<BoundCheck> checks, BoundFieldInit update)
        {
            var function = projection.Function;
            if (function.Body is not { } body || function.Parameters.FirstOrDefault(parameter => parameter.Name == "self") is not { } self
                || HirWalk.DescendantsAndSelf(body).OfType<BoundConditional>().FirstOrDefault(step =>
                    projection.Keys.TryGetValue(OutcomeKey.At(step.Location, BranchSiteKind.If, 1), out var key)
                    && key == OutcomeKey.At(site, BranchSiteKind.Arrow, 0)) is not { } taken)
                return null;
            BoundExpr held = new BoundParameterReference(Synthesis.NoSyntax, self.Type.Type, "self", new BoundParameterSymbol("self"))
                { Synthesized = true, SynthesizedAt = update.Location };
            foreach (var part in update.Path)
            {
                if (held.Type is not { } owner || hir.Analysis.MemberTypeOf(owner, part) is not { } type) return null;
                held = new BoundMemberAccess(Synthesis.NoSyntax, type, held, part, null) { Synthesized = true, SynthesizedAt = update.Location };
            }
            if (Same(update.Value, held, held.Type, hir.Analysis, update.Location) is not { } same) return null;
            BoundExpr? Accepted(int changed) => DecisionNumber.In(body, taken, checks.Reverse().Aggregate(
                (BoundExpr)If(same, DecisionNumber.Of(0, update.Location), DecisionNumber.Of(changed, update.Location)),
                (accepted, check) => If(check.Condition, accepted, DecisionNumber.Of(0, update.Location))), elsewhere: 0);
            return Accepted(1) is { } written && Accepted(2) is { } removed
                ? Compare(Decision(function, OriginalCheckName, "Integer", written), Decision(function, CandidateCheckName, "Integer", removed),
                    where: null, refusedFor: null, hir, hir, allModules, allModules, context, whereDecided: true, projection.Dependencies)
                : null;
        }
    }

    private static BoundConditional If(BoundExpr condition, BoundExpr then, BoundExpr otherwise) =>
        new(Synthesis.NoSyntax, then.Type, condition, then, otherwise) { Synthesized = true, SynthesizedAt = condition.Location };

    private const string OpenPayload = "the two checks reject with one kind, and the comparison cannot read what each one reports";
    private const string NoArrow = "the equivalence check cannot read the transition that holds the two checks";

    /// <summary>Whether two rejections can be compared, and the condition <paramref name="equal"/> under which an author
    /// sees one rejection for both: null when their kinds differ. The kinds of a checked type hold
    /// <paramref name="messages"/> only, which no row reads.</summary>
    private static bool ComparePayloads(BoundExpr first, BoundExpr second, bool messages, BoundModule hir, out BoundExpr? equal)
    {
        equal = null;
        if (RejectionForms.Resolve(first) is not { } left || RejectionForms.Resolve(second) is not { } right) return false;
        if (left.Variant != right.Variant) return true;
        if (left.Owner is null != right.Owner is null) return false;
        var scope = hir.Analysis.RejectionScope;
        if (left.Owner is not null && RejectionForms.IdentityOf(first, scope) != RejectionForms.IdentityOf(second, scope)) return true;

        var boolean = BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], first.Location);
        equal = new BoundLiteral(Synthesis.NoSyntax, boolean, LiteralKind.Boolean, "true") { Synthesized = true, SynthesizedAt = first.Location };
        if (messages && left.Owner is null) return true;
        if (Parts(first) is not { } ours || Parts(second) is not { } theirs || !ours.Select(part => part.Name).SequenceEqual(theirs.Select(part => part.Name)))
            return false;
        if (ours.Count == 0) return true;
        var same = ours.Zip(theirs, (a, b) => Same(a.Value, b.Value, a.Value.Type ?? b.Value.Type, hir.Analysis, first.Location)).ToList();
        if (same.Contains(null)) return false;
        equal = Conjoin([.. same.OfType<BoundExpr>()], first.Location);
        return true;

        static List<(string Name, BoundExpr Value)>? Parts(BoundExpr rejection) => HirBinder.Unwrap(rejection) switch
        {
            BoundCall call => [.. call.Arguments.Select(argument => ("", argument))],
            BoundRecord record => [.. record.Fields.Select(field => (string.Join(".", field.Path), field.Value)).OrderBy(field => field.Item1, StringComparer.Ordinal)],
            BoundReference or BoundPath => [],
            _ => null,
        };
    }

    /// <summary>Whether two values of <paramref name="type"/> agree in each field that a row can state. <c>==</c> reads
    /// only the identity of an entity (§3.7.5), so a record that holds one is compared field by field. Null when a case or
    /// a collection holds the entity.</summary>
    private static BoundExpr? Same(BoundExpr left, BoundExpr right, BoundType? type, ModuleAnalysis analysis, SourceLocation at)
    {
        if (type is null || analysis.ResolveBaseType(type)?.Base is not { } written || !HoldsEntity(written, []))
            return new BoundBinary(Synthesis.NoSyntax, BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], at), left, "==", right)
                { Synthesized = true, SynthesizedAt = at };
        if (analysis.DeclarationOf(written)?.Declaration is not RecordDeclarationSyntax record) return null;
        var fields = record.Fields.Select(field => analysis.MemberTypeOf(written, field.Name!) is { } held
            ? Same(Read(left, field.Name!, held), Read(right, field.Name!, held), held, analysis, at) : null).ToList();
        return fields.Contains(null) ? null : Conjoin([.. fields.OfType<BoundExpr>()], at);

        BoundMemberAccess Read(BoundExpr value, string field, BoundType held) =>
            new(Synthesis.NoSyntax, held, value, field, null) { Synthesized = true, SynthesizedAt = at };

        bool HoldsEntity(BoundType value, HashSet<string> seen)
        {
            if (analysis.ResolveBaseType(value)?.Base is not { } resolved || !seen.Add(resolved.Identity + ":" + resolved.Name.Format())) return false;
            return resolved.TypeArguments.Any(argument => HoldsEntity(argument, seen)) || analysis.DeclarationOf(resolved) is { } found && (found.Declaration switch
            {
                EntityDeclarationSyntax => true,
                RecordDeclarationSyntax shape => shape.Fields.Any(field => analysis.MemberTypeOf(resolved, field.Name!) is { } held && HoldsEntity(held, seen)),
                UnionDeclarationSyntax => CheckCarriers.CasesOf(resolved, found, analysis).Any(@case => @case.Payload.Any(part => HoldsEntity(part.Type, seen))),
                _ => false,
            });
        }
    }

    /// <summary>Whether <paramref name="enclosing"/> and <paramref name="candidate"/> give each input that
    /// <paramref name="where"/> admits one result. A refusal reads <paramref name="refusedFor"/> when it is not the
    /// candidate. <paramref name="whereDecided"/> leaves out an input on which <paramref name="enclosing"/>, which numbers
    /// its outcomes, faults: no row can state a result there.</summary>
    private static EquivalenceAssessment Compare(
        BoundFunctionDecl enclosing,
        BoundFunctionDecl candidate,
        BoundExpr? where,
        BoundFunctionDecl? refusedFor,
        BoundModule originalHir,
        BoundModule candidateHir,
        IReadOnlyList<ParsedModule> originalModules,
        IReadOnlyList<ParsedModule> candidateModules,
        EquivalenceContext? context,
        bool whereDecided = false,
        IReadOnlyList<BoundFunctionDecl>? dependencies = null)
    {
        var location = enclosing.Location;
        var candidateTaint = context is { HasExternInScope: false, OriginalTaint: { } cleanTaint }
            ? cleanTaint
            : ExternTaintAnalyzer.Analyze(candidateModules);
        if (ProofRefusalPredicate.Check(null, [], refusedFor ?? candidate, candidateHir, candidateTaint, dependencies) is { } candidateRefusal)
        {
            return candidateRefusal.RefusalKind == ProofRefusalPredicate.Kind.ExternTaint
                ? EquivalenceAssessment.Refused(DiagnosticCodes.ProofTaintedByExtern, candidateRefusal.Reason)
                : EquivalenceAssessment.Refused(DiagnosticCodes.ProofRefusedNonExactOperation, candidateRefusal.Reason);
        }

        var bindings = enclosing.Parameters
            .Select(p => new BoundForallBinding(Synthesis.NoSyntax, p.Name, ScopeTypeOf(p.Type), p.Type.Type, false)
            {
                Synthesized = true,
                SynthesizedAt = location,
            })
            .ToImmutableArray();
        var arguments = enclosing.Parameters
            .Select(p => (BoundExpr)new BoundBinderReference(
                Synthesis.NoSyntax, p.Type.Type, p.Name, null)
            {
                Synthesized = true,
                SynthesizedAt = location,
            })
            .ToImmutableArray();
        var slots = enclosing.Parameters
            .Select(p => new BoundRowSlot(p.Name, BoundRowSlotKind.Parameter, null, p.Type.Type))
            .ToImmutableArray();
        var inputs = enclosing.Parameters
            .Select((p, i) => new BoundRowInput(Synthesis.NoSyntax, arguments[i], slots[i])
            {
                Synthesized = true,
                SynthesizedAt = location,
            })
            .ToImmutableArray();
        var calleeSymbol = new BoundDeclarationSymbol(originalHir.Name, candidate.Name);
        var callee = new BoundFunctionReference(Synthesis.NoSyntax, null, candidate.Name, calleeSymbol)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
        var call = new BoundCall(Synthesis.NoSyntax, enclosing.ReturnType.Type, callee, arguments, calleeSymbol, null, null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
        if (whereDecided && enclosing.Body?.Result is { } outcome)
        {
            var boolean = BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], location);
            var decided = new BoundBinary(Synthesis.NoSyntax, boolean, outcome, ">=", DecisionNumber.Of(0, location))
            {
                Synthesized = true,
                SynthesizedAt = location,
            };
            where = where is null ? decided : Conjoin([where, decided], location);
        }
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
            resolveRecordWitnesses: true, compareCalleeRejections: true, extraFunctions: [candidate, .. dependencies ?? []]);

        if (result.Outcome == ProofDischargeEngine.Outcome.Failed
            && enclosing.Parameters.Any(parameter => ConjectureSampler.UsesFractional(parameter.Type, analysis))
            && EquivalenceWitness.Values(enclosing.Parameters.Select(p => (p.Name, ScopeTypeOf(p.Type))), analysis, result.Witness, whereDecided).Values is null
            && !(whereDecided && EquivalenceWitness.ReadsFractions(enclosing, analysis, result.Witness)))
            return Refused("the full exact Rational witness could not be read");

        return result.Outcome switch
        {
            ProofDischargeEngine.Outcome.Verified => EquivalenceAssessment.Proved(),
            ProofDischargeEngine.Outcome.Failed => Disproved(
                enclosing, analysis, result.Witness, readCases: whereDecided),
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
        bool readCases)
    {
        var (arguments, complete) = EquivalenceWitness.Values(
            original.Parameters.Select(p => (p.Name, ScopeTypeOf(p.Type))), analysis, witness, readCases);
        if (arguments is null) return EquivalenceAssessment.Disproved(readCases ? EquivalenceWitness.Describe(original, analysis, witness) : null);
        return EquivalenceAssessment.Disproved(EquivalenceWitness.Describe(original, analysis, arguments))
            with { Arguments = arguments, ArgumentsComplete = complete };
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

    /// <summary><paramref name="function"/> with each capability that it reads as a parameter, so that the comparison holds
    /// for every value the host can supply. The proof tier encodes no collation.</summary>
    private static BoundFunctionDecl WithCapabilities(BoundFunctionDecl function)
    {
        if (function.Kind != FunctionKind.Contextual) return function;
        var read = ConjectureSampler.InputsOf(function).Where(input => input.Capability && input.Name != "Collation")
            .Select(input => new BoundParameter(Synthesis.NoSyntax, input.Name, TypeRef(input.Name == "Moment" ? "Instant" : "Uuid", function.Location), [])
            { Synthesized = true, SynthesizedAt = function.Location });
        return function with { Kind = FunctionKind.Pure, Capabilities = [], Parameters = [.. function.Parameters, .. read] };
    }

    private static BoundTypeRef TypeRef(string builtIn, SourceLocation at) =>
        new(Synthesis.NoSyntax, BoundType.Made(builtIn, new BoundTypeIdentity.BuiltIn(builtIn), [], at))
        { Synthesized = true, SynthesizedAt = at };

    /// <summary>A function of <paramref name="owner"/>'s parameters, without checks, that returns
    /// <paramref name="result"/>.</summary>
    private static BoundFunctionDecl Decision(BoundFunctionDecl owner, string name, string typeName, BoundExpr result)
    {
        var type = BoundType.Made(typeName, new BoundTypeIdentity.BuiltIn(typeName), [], owner.Location);
        return new BoundFunctionDecl(
            Synthesis.NoSyntax,
            name,
            owner.Visibility,
            null,
            FunctionKind.Pure,
            owner.Parameters,
            TypeRef(typeName, owner.Location),
            [],
            [],
            owner.Capabilities,
            [],
            [],
            [],
            new BoundBlock(Synthesis.NoSyntax, type, [], result)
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
