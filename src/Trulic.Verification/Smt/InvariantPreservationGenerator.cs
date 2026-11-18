using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: invariant preservation (ADR-0003).
/// For each transition arrow on a shape / entity with one or more
/// shape-level <c>check</c> clauses, emits one VC per
/// (transformer × individual check): for every pre-state satisfying the
/// check, the post-state (after the transformer applies its
/// <c>with</c> updates) satisfies the same check. A fact's arrow (#744)
/// updates the record as a command's does and owes the same, named
/// <c>{Union}.{Fact}</c>.
///
/// <para>This slice ships the <strong>structural short-circuit pre-pass</strong>
/// (ADR-0003 §Structural short-circuit on invariant preservation). When
/// the post-state's assigned-field set is disjoint from a check's
/// referenced-field set, the VC closes at tier <see cref="VcTier.Instant"/>
/// without invoking Z3 — a check on a field the transformer does not
/// touch is trivially preserved. The pre-pass is load-bearing for
/// #276's P50 latency target.</para>
///
/// <para>A non-disjoint (transformer, check) pair is a landing of the record
/// (#751, S6b): Z3 proves the check over the fields after the update, from the
/// state's own checks, the arrow's guards and the types of what it reads
/// (<see cref="LandingProofGenerator.ProveArrow"/>), or a condition on the
/// arrow restates it. A command and a fact follow one rule: an arrow Z3 cannot
/// prove is TRULIC3020, and its remedy is the arrow's own <c>when</c> or
/// <c>check … rejects E.Member</c>; a record check never refuses an arrow
/// implicitly. One Z3 run serves an arrow's checks, and the arrow reports one
/// error, at the first check it cannot prove.</para>
/// </summary>
internal static class InvariantPreservationGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        var ctx = new ModuleVcDischargeContext(verifiedProofs, EmptyWitnesses, diagnostics);
        foreach (var subject in CollectSubjects(module, sourceFile, analysis))
            results.Add(subject.Discharge(subject, ctx));
    }

    private static readonly IReadOnlySet<string> EmptyWitnesses = new HashSet<string>(0);

    /// <summary>
    /// Enumerate the invariant-preservation obligations for
    /// <paramref name="module"/> without discharging any — one per
    /// (transformer × check clause). The structural disjointness test is
    /// Z3-free, so it is computed here and captured; the discharge closure
    /// only renders the row (#311).
    /// </summary>
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        // Recursive envelopes (#399 case 2): the SMT encoder maps every envelope
        // to a single uninterpreted sort, which cannot model a self-referential
        // structure soundly. Rather than discharge an invariant-preservation VC
        // against an opaque sort and risk a misleading Verified, obligations whose
        // subject is a recursive envelope are refused (the honest four-state
        // outcome, matching the purity-gate precedent). Computed once per module.
        var recursiveEnvelopes = RecursiveEnvelopeDetector.Collect(module);

        var subjects = new List<ModuleVcSubject>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl shape when shape.Checks.Count > 0 && shape.Transitions is not null:
                    CollectShape(module, sourceFile, analysis, shape, shape.Name, shape.Checks, shape.Transitions,
                        recursiveEnvelopes.Contains(shape.Name), subjects);
                    break;
                case EntityDecl entity when entity.Checks.Count > 0 && entity.Transitions is not null:
                    CollectShape(module, sourceFile, analysis, entity, entity.Name, entity.Checks, entity.Transitions,
                        recursiveEnvelopes.Contains(entity.Name), subjects);
                    break;
            }
        }
        return subjects;
    }

    /// <summary>The error a remedy names: as the module writes it, or by the
    /// name the import brings in, with that import, where the module does not
    /// import it by name and so cannot write it (O5-S1).</summary>
    /// <remarks>Where another type holds the name in the module (O5-S3), the
    /// import collides until the module gives the name up, which the remedy
    /// says first; an arrow of <paramref name="block"/> may instead reject
    /// with a field's value of the error, which names no type.</remarks>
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

    /// <summary>The error a remedy names, and what the module writes to
    /// reach it (<see cref="LandingProofGenerator.ArrowObligation"/>).</summary>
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
        List<ModuleVcSubject> subjects)
    {
        var targetField = transitions.TargetField;
        var record = CheckedType.OfRecord(host)!;
        var blockError = TransitionRejections.BlockError(transitions, analysis) is { } error
            ? Named(error, analysis, transitions)
            : null;

        // The arrows a transition's name has before each entry's, so the
        // overloads of one name (#744: a decorating block takes each overload
        // of its union's) number their arrows on from one another.
        var arrowsBefore = new Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var entry in transitions.Entries)
        {
            var firstIndex = arrowsBefore.GetValueOrDefault(entry.Name);
            arrowsBefore[entry.Name] = firstIndex + entry.Arrows.Count;
            for (int at = 0; at < entry.Arrows.Count; at++)
            {
                var arrow = entry.Arrows[at];
                // An inherited arrow's position is the union's, which may be
                // another module's: the obligation stands at the shape's.
                Add(entry.Name, entry.Name, firstIndex + at, arrow, TransitionDecoration.SiteOf(transitions, entry, arrow),
                    isFact: false, blockError);
            }
        }

        // A fact's arrow (#744) updates the record as a command's does, so
        // it owes the same obligations. Two groups may name a variant alike,
        // so a fact's obligations carry its union; a fact is never named like
        // a command (TRULIC2003), and a union's name is no command's either
        // way since the name has two parts.
        foreach (var group in transitions.Handles)
        {
            var factArrowsBefore = new Dictionary<string, int>(System.StringComparer.Ordinal);
            // A fact is refused only through its own check, whose union
            // becomes the group's (§3.6.1, Facts, rule 3).
            var groupError = group.Facts
                .SelectMany(fact => fact.Arrows)
                .SelectMany(arrow => arrow.Checks)
                .Select(check => TransitionRejections.ErrorOf(check.RejectsExpr, analysis) is { } checkError
                    ? Named(checkError, analysis)
                    : TransitionRejections.ErrorUnionOf(check.RejectsExpr) is { } written
                        ? new ArrowError(written, null, null, null)
                        : null)
                .FirstOrDefault(union => union is not null);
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
            // An arrow assigns the target-field (the field the transitions
            // block is keyed on) unless it keeps the state (`=> unchanged`,
            // #744). Anything else the arrow touches is in WithUpdates.
            var assigned = CollectAssignedFields(
                arrow.IsUnchanged ? null : targetField, arrow.WithUpdates);

            var disjointAt = new bool[checks.Count];
            for (int i = 0; i < checks.Count; i++)
            {
                var (referenced, hasCall) = CollectReferencedFields(checks[i].Condition);
                // A function call inside a check can transitively read any
                // field of `Self`, so the assigned/referenced disjointness
                // test no longer bounds what the post-state actually
                // observes. Refuse the short-circuit conservatively
                // (ADR-0003 §Structural short-circuit on invariant preservation).
                disjointAt[i] = !hasCall && !assigned.Overlaps(referenced);
            }

            // The checks the update may break owe a proof (#751, S6b), one
            // Z3 run per arrow: proven, or the arrow checks it itself, or it
            // is TRULIC3020.
            var owed = Enumerable.Range(0, checks.Count).Where(i => !disjointAt[i]).ToList();
            var proved = new System.Lazy<LandingProofGenerator.ArrowAnswer>(
                () => LandingProofGenerator.ProveArrow(
                    new LandingProofGenerator.ArrowObligation(
                        module, record, arrow, shownName, targetField, isFact, errorUnion?.Name, errorUnion?.Import,
                        errorUnion?.FreeName, errorUnion?.Value),
                    owed, analysis),
                System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

            for (int i = 0; i < checks.Count; i++)
            {
                var checkIndex = i;
                var disjoint = disjointAt[i];

                subjects.Add(new ModuleVcSubject(
                    // The arrow index discriminates the VCs of a transformer
                    // with more than one arrow (`A => C` and `B => C` under
                    // one `T()`), which otherwise collide on the same
                    // `{shape}.{transformer}.{check}` name and crash the LSP's
                    // per-name reconcile (#311). It is stable across
                    // location-only edits, so a shifted arrow repositions
                    // rather than churning identity.
                    EntryName: $"vc.invariant.{shapeName}.{transformer}.{arrowIndex}.{checkIndex}",
                    SourceFile: sourceFile,
                    Line: site.Line,
                    Column: site.Column,
                    TargetFunction: $"{module.Name}.{shapeName}.{transformer}",
                    Claim: ModuleVcClaim.InvariantPreservation,
                    // A recursive envelope is refused without touching Z3
                    // (Instant). Otherwise disjoint pairs close structurally
                    // without Z3 at Instant; overlapping pairs defer to
                    // Background, where Z3 proves them.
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
            // #399 case 2: the envelope is self-referential, so the encoder's
            // single-uninterpreted-sort model cannot reason about its structure.
            // Refuse rather than discharge against an opaque sort — the honest
            // four-state outcome, never a silent Verified.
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
                // Dotted paths like `Audit.UpdatedAt` only "own" their root
                // field for the purposes of the short-circuit — a check
                // that references a different root is unaffected.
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
                case IdentifierExpr id:
                    // Bare identifiers inside a shape's check are the shape's
                    // own fields (when not `value`, which is the alias-target
                    // convention). The "value" pseudonym is the alias-target
                    // value of a refined-type alias; on shape-level checks it
                    // shouldn't appear. Conservatively treat both as field
                    // references — the structural short-circuit is intentionally
                    // conservative (false negatives are OK; false positives
                    // would be unsound).
                    sink.Add(id.Name);
                    break;
                case MemberAccessExpr m:
                    Walk(m.Object, sink, ref hasCall);
                    break;
                case BinaryExpr b:
                    Walk(b.Left, sink, ref hasCall); Walk(b.Right, sink, ref hasCall); break;
                case UnaryExpr u:
                    Walk(u.Operand, sink, ref hasCall); break;
                case IfExpr ie:
                    Walk(ie.Condition, sink, ref hasCall); Walk(ie.ThenBranch, sink, ref hasCall); Walk(ie.ElseBranch, sink, ref hasCall); break;
                case CallExpr c:
                    hasCall = true;
                    Walk(c.Target, sink, ref hasCall);
                    foreach (var a in c.Arguments) Walk(a, sink, ref hasCall);
                    break;
                case MatchExpr me:
                    // Subject, every guard, and every arm body can reference
                    // fields. Missing any of them would let a check whose
                    // match secretly reads `Balance` short-circuit when the
                    // transformer writes `Balance`.
                    Walk(me.Subject, sink, ref hasCall);
                    foreach (var arm in me.Arms)
                    {
                        Walk(arm.Guard, sink, ref hasCall);
                        Walk(arm.Body, sink, ref hasCall);
                    }
                    break;
                // Compound expression containers must recurse into their
                // children — a check expression that wraps a field reference
                // inside a list literal, an index, or a shape construction
                // still references that field, and missing it would let the
                // structural short-circuit falsely fire.
                case ListExpr le:
                    foreach (var e in le.Elements) Walk(e, sink, ref hasCall);
                    break;
                case IndexExpr ix:
                    Walk(ix.Collection, sink, ref hasCall);
                    Walk(ix.Index, sink, ref hasCall);
                    break;
                case WithExpr we:
                    Walk(we.Base, sink, ref hasCall);
                    foreach (var asn in we.Assignments) Walk(asn, sink, ref hasCall);
                    break;
                case FieldAssignment fa:
                    Walk(fa.Value, sink, ref hasCall);
                    break;
                case ConstructExpr ce:
                    foreach (var asn in ce.Assignments) Walk(asn, sink, ref hasCall);
                    break;
                case SomeExpr se:
                    Walk(se.Value, sink, ref hasCall);
                    break;
                case LambdaExpr la:
                    Walk(la.Body, sink, ref hasCall);
                    break;
                case RoundedExpr rounded:
                    Walk(rounded.Operand, sink, ref hasCall);
                    break;
                case TableExpr te:
                    foreach (var iv in te.InputVars) Walk(iv, sink, ref hasCall);
                    foreach (var row in te.Rows)
                    {
                        foreach (var p in row.Patterns) Walk(p, sink, ref hasCall);
                        Walk(row.Result, sink, ref hasCall);
                    }
                    break;
                case QualifiedIdentifierExpr q when q.Parts.Count > 0:
                    sink.Add(q.Parts[0]); break;
                // Literals and NoneExpr contribute nothing; falling through is
                // intentional.
            }
        }
    }
}
