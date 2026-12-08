using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

internal static class InvariantPreservationGenerator
{
    public static void Run(
        ModuleDecl module, string sourceFile, ModuleAnalysis analysis,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results, List<Diagnostic> diagnostics) =>
        ModuleVcSubject.RunAll(CollectSubjects(module, sourceFile, analysis), verifiedProofs, results, diagnostics);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        bool proveOnly = false,
        Func<string, bool>? rootFilter = null)
    {
        var recursiveEnvelopes = RecursiveEnvelopeDetector.Collect(module);

        var subjects = new List<ModuleVcSubject>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl shape when shape.Checks.Count > 0 && shape.Transitions is not null:
                    if (rootFilter is not null && !rootFilter($"{module.Name}.{shape.Name}"))
                        break;
                    CollectShape(module, sourceFile, analysis, shape, shape.Name, shape.Checks, shape.Transitions,
                        recursiveEnvelopes.Contains(shape.Name), subjects, proveOnly);
                    break;
                case EntityDecl entity when entity.Checks.Count > 0 && entity.Transitions is not null:
                    if (rootFilter is not null && !rootFilter($"{module.Name}.{entity.Name}"))
                        break;
                    CollectShape(module, sourceFile, analysis, entity, entity.Name, entity.Checks, entity.Transitions,
                        recursiveEnvelopes.Contains(entity.Name), subjects, proveOnly);
                    break;
            }
        }
        return subjects;
    }

    private static ArrowError Named(VariantDomain error, ModuleAnalysis analysis, TransitionsBlock? block = null)
    {
        if (TransitionRejections.HiddenOf(error, analysis) is not { } hidden)
            return new(TransitionRejections.Spelling(error, analysis), null, null, null);
        if (hidden.Holder is not { } holder)
            return new(error.Name, hidden.Import, null, null);
        var free = hidden.HeldHere(analysis)
            ? $"renames the '{error.Name}' it declares"
            : $"imports only the names it uses from '{holder}', leaving out '{error.Name}',";
        return new(error.Name, hidden.Import, free,
            block is null ? null : TransitionRejections.FieldValueOf(block, error, analysis));
    }

    private sealed record ArrowError(string Name, string? Import, string? FreeName, string? Value);

    private static void CollectShape(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        AstNode host,
        string shapeName,
        IReadOnlyList<CheckClause> checks,
        TransitionsBlock transitions,
        bool isRecursiveEnvelope,
        List<ModuleVcSubject> subjects,
        bool proveOnly)
    {
        var targetField = transitions.TargetField;
        var record = CheckedType.OfRecord(host)!;
        var blockError = TransitionRejections.BlockError(transitions, analysis) is { } error
            ? Named(error, analysis, transitions)
            : null;

        var arrowsBefore = new Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var entry in transitions.Entries)
        {
            var firstIndex = arrowsBefore.GetValueOrDefault(entry.Name);
            arrowsBefore[entry.Name] = firstIndex + entry.Arrows.Count;
            for (int at = 0; at < entry.Arrows.Count; at++)
            {
                var arrow = entry.Arrows[at];
                Add(entry.Name, entry.Name, firstIndex + at, arrow, TransitionDecoration.SiteOf(transitions, entry, arrow),
                    isFact: false, blockError);
            }
        }

        foreach (var group in transitions.Handles)
        {
            var factArrowsBefore = new Dictionary<string, int>(System.StringComparer.Ordinal);
            var groupError = TransitionRejections.FactError(group, analysis) is { } factError
                ? Named(factError, analysis)
                : TransitionRejections.FactChannelPayload(group, analysis.Typed) is { } decides
                  && !TransitionRejections.ReadsAValue(decides, analysis.Typed)
                  && TransitionRejections.ErrorUnionOf(decides) is { } written
                    ? new ArrowError(written, null, null, null)
                    : null;
            foreach (var fact in group.Facts)
            {
                var firstIndex = factArrowsBefore.GetValueOrDefault(fact.Name);
                factArrowsBefore[fact.Name] = firstIndex + fact.Arrows.Count;
                for (int at = 0; at < fact.Arrows.Count; at++)
                    Add($"{group.Union.Name}.{fact.Name}", fact.Name, firstIndex + at, fact.Arrows[at], fact.Arrows[at].Location,
                        isFact: true, groupError);
            }
        }

        void Add(string transformer, string shownName, int arrowIndex, TransitionArrow arrow, SourceLocation site,
            bool isFact, ArrowError? errorUnion)
        {
            var assigned = CollectAssignedFields(
                arrow.IsUnchanged ? null : targetField, arrow.WithUpdates);

            var disjointAt = new bool[checks.Count];
            for (int i = 0; i < checks.Count; i++)
            {
                var (referenced, hasCall) = CollectReferencedFields(checks[i].Condition);
                disjointAt[i] = !hasCall && !assigned.Overlaps(referenced);
            }

            var owed = Enumerable.Range(0, checks.Count).Where(i => !disjointAt[i]).ToList();
            var proved = new System.Lazy<LandingProofGenerator.ArrowAnswer>(
                () => LandingProofGenerator.ProveArrow(
                    new LandingProofGenerator.ArrowObligation(
                        module, record, arrow, shownName, targetField, isFact, errorUnion?.Name, errorUnion?.Import,
                        errorUnion?.FreeName, errorUnion?.Value),
                    owed, analysis, proveOnly),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

            for (int i = 0; i < checks.Count; i++)
            {
                var checkIndex = i;
                var disjoint = disjointAt[i];

                subjects.Add(new ModuleVcSubject(
                    EntryName: $"vc.invariant.{shapeName}.{transformer}.{arrowIndex}.{checkIndex}",
                    SourceFile: sourceFile,
                    Line: site.Line,
                    Column: site.Column,
                    TargetFunction: $"{module.Name}.{shapeName}.{transformer}",
                    Claim: ModuleVcClaim.InvariantPreservation,
                    Tier: isRecursiveEnvelope || disjoint ? VcTier.Instant : VcTier.Background,
                    Discharge: (s, ctx) => BuildResult(s, shapeName, checkIndex, disjoint, isRecursiveEnvelope, proved, ctx)));
            }
        }
    }

    private static VerificationResult BuildResult(
        ModuleVcSubject subject,
        string shapeName,
        int checkIndex,
        bool disjoint,
        bool isRecursiveEnvelope,
        System.Lazy<LandingProofGenerator.ArrowAnswer> proved,
        ModuleVcDischargeContext ctx)
    {
        if (isRecursiveEnvelope)
        {
            return new VerificationResult(
                EntryName: subject.EntryName,
                SourceFile: subject.SourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Refused,
                Message: $"invariant preservation for recursive envelope '{shapeName}' is refused: a "
                    + "self-referential type is encoded as an opaque uninterpreted sort, so its structural "
                    + "obligations are not discharged (recursive types are allowed; their proofs are refused)",
                TargetFunction: subject.TargetFunction,
                Claim: ModuleVcClaim.InvariantPreservation,
                Reason: VerificationFailureReason.RecursiveEnvelope,
                Tier: VcTier.Instant);
        }

        if (disjoint)
        {
            return new VerificationResult(
                EntryName: subject.EntryName,
                SourceFile: subject.SourceFile,
                Line: subject.Line,
                Column: subject.Column,
                State: VerificationState.Verified,
                Message: $"transformer assigns no field referenced by check #{checkIndex}",
                TargetFunction: subject.TargetFunction,
                Claim: ModuleVcClaim.InvariantPreservation,
                Tier: VcTier.Instant);
        }

        var answer = proved.Value;
        var check = answer.Checks[checkIndex];
        // The arrow reports one error, at the first check it cannot prove.
        if (answer.Diagnostic is { } diagnostic && answer.DiagnosticCheck == checkIndex)
            ctx.Diagnostics.Add(diagnostic);
        return new VerificationResult(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: check.State,
            Message: check.Message is null
                ? $"Z3 proves the update keeps check #{checkIndex}"
                : check.Help is null ? check.Message : check.Message + "\n" + check.Help,
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.InvariantPreservation,
            Reason: check.Reason,
            Witness: check.Witness,
            Tier: VcTier.Background);
    }

    private static HashSet<string> CollectAssignedFields(
        string? targetField, IReadOnlyList<FieldAssignment> withUpdates)
    {
        var set = new HashSet<string>(System.StringComparer.Ordinal);
        if (targetField is not null)
            set.Add(targetField);
        foreach (var assign in withUpdates)
        {
            if (assign.Path.Count > 0)
            {
                set.Add(assign.Path[0]);
            }
        }
        return set;
    }

    private static (HashSet<string> Fields, bool HasCall) CollectReferencedFields(AstNode condition)
    {
        var set = new HashSet<string>(System.StringComparer.Ordinal);
        var hasCall = false;
        Walk(condition, set, ref hasCall);
        return (set, hasCall);

        static void Walk(AstNode? node, HashSet<string> sink, ref bool hasCall)
        {
            if (node is null) return;
            switch (node)
            {
                case IdentifierExpr id: sink.Add(id.Name); break;
                case QualifiedIdentifierExpr { Parts.Count: > 0 } q: sink.Add(q.Parts[0]); break;
                case CallExpr: hasCall = true; break;
            }
            foreach (var child in AstWalk.Children(node))
                Walk(child, sink, ref hasCall);
        }
    }
}
