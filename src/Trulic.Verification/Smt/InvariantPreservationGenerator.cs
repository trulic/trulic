using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class InvariantPreservationGenerator
{
    public static void Run(
        string sourceFile, BoundModule hir,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results, List<Diagnostic> diagnostics) =>
        ModuleVcSubject.RunAll(CollectSubjects(sourceFile, hir), verifiedProofs, results, diagnostics);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        string sourceFile,
        BoundModule hir,
        bool proveOnly = false,
        Func<string, bool>? rootFilter = null)
    {
        var recursiveEnvelopes = RecursiveEnvelopeDetector.Collect(hir);

        var subjects = new List<ModuleVcSubject>();
        var hidden = new ProtectedValues(hir);
        foreach (var decl in hir.Declarations)
        {
            if (decl is not BoundRecordDecl { Checks.Length: > 0, Transitions: { } transitions } record)
                continue;
            if (rootFilter is not null && !rootFilter($"{hir.Name}.{record.Name}"))
                continue;
            CollectShape(sourceFile, hir, record, transitions, hidden,
                recursiveEnvelopes.Contains(record.Name), subjects, proveOnly);
        }
        return subjects;
    }

    private static ArrowError Named(VariantDomain error, BoundModule hir, BoundTransitions? block = null)
    {
        if (TransitionRejections.HiddenOf(error, hir.Analysis) is not { } hidden)
            return new(TransitionRejections.Spelling(error, hir.Analysis), null, null, null);
        if (hidden.Holder is not { } holder)
            return new(error.Name, hidden.Import, null, null);
        var free = hidden.HeldHere(hir.Analysis)
            ? $"renames the '{error.Name}' it declares"
            : $"imports only the names it uses from '{holder}', leaving out '{error.Name}',";
        return new(error.Name, hidden.Import, free,
            block is null ? null : TransitionRejections.FieldValueOf(block, error, hir.Analysis));
    }

    private static string? FactChannelWrittenUnion(BoundHandlesGroup group, BoundModule hir)
    {
        foreach (var fact in group.Facts)
            foreach (var arrow in fact.Arrows)
                foreach (var check in arrow.Checks)
                {
                    if (TransitionRejections.ReadsAValue(check.Rejects))
                        return null;
                    if (check.RejectionForm is { Owner: not null })
                        return check.WrittenErrorOwner;
                }
        return null;
    }

    private sealed record ArrowError(string Name, string? Import, string? FreeName, string? Value);

    private static void CollectShape(
        string sourceFile,
        BoundModule hir,
        BoundRecordDecl record,
        BoundTransitions transitions,
        ProtectedValues hidden,
        bool isRecursiveEnvelope,
        List<ModuleVcSubject> subjects,
        bool proveOnly)
    {
        var shapeName = record.Name;
        var checks = record.Checks;
        var targetField = transitions.TargetField;
        var blockError = transitions.ErrorIn(hir.Analysis) is { } error
            ? Named(error, hir, transitions)
            : null;

        var arrowsBefore = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in transitions.Entries)
        {
            var firstIndex = arrowsBefore.GetValueOrDefault(entry.Name);
            arrowsBefore[entry.Name] = firstIndex + entry.Arrows.Length;
            for (int at = 0; at < entry.Arrows.Length; at++)
            {
                var arrow = entry.Arrows[at];
                Add(entry.Name, entry.Name, firstIndex + at, arrow, transitions.SiteOf(entry, arrow),
                    isFact: false, blockError);
            }
        }

        foreach (var group in transitions.Handles)
        {
            var factArrowsBefore = new Dictionary<string, int>(StringComparer.Ordinal);
            var groupError = group.ErrorIn(hir.Analysis) is { } factError
                ? Named(factError, hir)
                : FactChannelWrittenUnion(group, hir) is { } written
                    ? new ArrowError(written, null, null, null)
                    : null;
            foreach (var fact in group.Facts)
            {
                var firstIndex = factArrowsBefore.GetValueOrDefault(fact.Name);
                factArrowsBefore[fact.Name] = firstIndex + fact.Arrows.Length;
                for (int at = 0; at < fact.Arrows.Length; at++)
                    Add($"{group.Union.Head}.{fact.Name}", fact.Name, firstIndex + at, fact.Arrows[at], fact.Arrows[at].Location,
                        isFact: true, groupError);
            }
        }

        void Add(string transformer, string shownName, int arrowIndex, BoundTransitionArrow arrow, SourceLocation site,
            bool isFact, ArrowError? errorUnion)
        {
            var assigned = CollectAssignedFields(
                arrow.IsUnchanged ? null : targetField, arrow.Updates);

            var disjointAt = new bool[checks.Length];
            for (int i = 0; i < checks.Length; i++)
            {
                var (referenced, hasCall) = CollectReferencedFields(checks[i].Condition);
                disjointAt[i] = !hasCall && !assigned.Overlaps(referenced);
            }

            var owed = Enumerable.Range(0, checks.Length).Where(i => !disjointAt[i]).ToList();
            var proved = new Lazy<LandingProofGenerator.ArrowAnswer>(
                () => LandingProofGenerator.ProveArrow(
                    new LandingProofGenerator.ArrowObligation(
                        record, arrow, hidden, shownName, targetField, isFact, errorUnion?.Name, errorUnion?.Import,
                        errorUnion?.FreeName, errorUnion?.Value),
                    owed, hir, proveOnly),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

            for (int i = 0; i < checks.Length; i++)
            {
                var checkIndex = i;
                var disjoint = disjointAt[i];

                subjects.Add(new ModuleVcSubject(
                    EntryName: $"vc.invariant.{shapeName}.{transformer}.{arrowIndex}.{checkIndex}",
                    SourceFile: sourceFile,
                    Line: site.Line,
                    Column: site.Column,
                    TargetFunction: $"{hir.Name}.{shapeName}.{transformer}",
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
        Lazy<LandingProofGenerator.ArrowAnswer> proved,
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
            Message: check.Message ?? $"Z3 proves the update keeps check #{checkIndex}",
            TargetFunction: subject.TargetFunction,
            Claim: ModuleVcClaim.InvariantPreservation,
            Reason: check.Reason,
            Witness: check.Witness,
            Tier: VcTier.Background,
            Help: check.Help,
            ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.ModuleVc);
    }

    private static HashSet<string> CollectAssignedFields(
        string? targetField, ImmutableArray<BoundFieldInit> withUpdates)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (targetField is not null)
            set.Add(targetField);
        foreach (var assign in withUpdates)
        {
            if (assign.Path.Length > 0)
                set.Add(assign.Path[0]);
        }
        return set;
    }

    private static (HashSet<string> Fields, bool HasCall) CollectReferencedFields(BoundExpr condition)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var hasCall = false;
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(condition);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is BoundExpr expr)
                current = HirBinder.Unwrap(expr);
            switch (current)
            {
                case BoundFieldReference field:
                    set.Add(field.Name);
                    break;
                case BoundReference reference:
                    set.Add(reference.Name);
                    break;
                case BoundPath { Parts.Length: > 0 } path:
                    set.Add(path.Parts[0]);
                    if (path.Parts.Length >= 2 && path.Parts[0] == "self")
                        set.Add(path.Parts[1]);
                    break;
                case BoundCall:
                    hasCall = true;
                    break;
            }
            scratch.Clear();
            HirWalk.AppendChildren(current, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
        return (set, hasCall);
    }
}
