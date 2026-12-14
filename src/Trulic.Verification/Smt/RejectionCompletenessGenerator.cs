using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.VerificationPolicy;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class RejectionCompletenessGenerator
{
    public static void Run(
        string sourceFile, BoundModule hir,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results, List<Diagnostic> diagnostics,
        IReadOnlySet<string>? witnessedVariants = null) =>
        ModuleVcSubject.RunAll(CollectSubjects(sourceFile, hir), verifiedProofs, results, diagnostics, witnessedVariants);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        string sourceFile,
        BoundModule hir)
    {
        var subjects = new List<ModuleVcSubject>();
        // One scan of the module serves every function's handed-on lookup.
        var handedOnFor = new System.Lazy<System.Func<BoundFunctionDecl, IReadOnlyList<BoundNode>, IReadOnlyList<RejectionKind>>>(() =>
        {
            var conversions = ContractValidator.TemporalConversions(hir.Analysis);
            return (function, skippedRoots) =>
            {
                var skippedCalls = RejectionSites.NewCallSiteSet();
                skippedCalls.UnionWith(skippedRoots.SelectMany(root => RejectionSites.FindCallSites(root.Syntax, hir.Analysis)).Select(site => site.Call));
                return ContractValidator.HandedOnRejections(function, hir.Analysis, conversions, skippedCalls);
            };
        });

        foreach (var decl in hir.Declarations)
        {
            // An extern's channel is its host's, which no body produces.
            if (decl is not BoundFunctionDecl { Rejects.Length: > 0 } fn) continue;
            var constructions = RejectionConstructions.For(fn, hir.Analysis.RejectionScope, hir);
            var family = new List<(ModuleVcSubject Subject, string Identity)>();
            foreach (var entry in constructions.Channels.Entries)
            {
                if (entry is { Member: null, Group: { IsError: true, IsAliasRejection: false } whole }
                    && DeclaredVariants(whole, hir) is { } variants)
                {
                    var at = whole.DeclaringModule == hir.Name ? null : entry.Location;
                    CollectFunction(sourceFile, fn, whole, entry.Spelling, variants, at, constructions, hir, handedOnFor, family);
                }
            }

            // Two owners of the clause can each declare a member of one name.
            // Only those results take the member's declaring identity, the key
            // a witness already uses, so no alias or module order decides it.
            var shared = family.DistinctBy(member => (member.Subject.EntryName, member.Identity))
                .CountBy(member => member.Subject.EntryName)
                .Where(name => name.Value > 1)
                .Select(name => name.Key)
                .ToHashSet(System.StringComparer.Ordinal);
            subjects.AddRange(family.Select(member => shared.Contains(member.Subject.EntryName)
                ? member.Subject with { EntryName = $"vc.reject.{fn.Name}.{member.Identity}" }
                : member.Subject));
        }

        return subjects;
    }

    private static void CollectFunction(
        string sourceFile,
        BoundFunctionDecl fn,
        VariantDomain error,
        string written,
        ImmutableArray<BoundVariant> variants,
        SourceLocation? at,
        RejectionConstructions constructions,
        BoundModule hir,
        System.Lazy<System.Func<BoundFunctionDecl, IReadOnlyList<BoundNode>, IReadOnlyList<RejectionKind>>> handedOnFor,
        List<(ModuleVcSubject Subject, string Identity)> family)
    {
        var constructed = new HashSet<string>(System.StringComparer.Ordinal);
        var shapeEntityNames = new HashSet<string>(System.StringComparer.Ordinal);
        var skippedRoots = new List<BoundNode>();
        var scratch = new List<BoundNode>(16);
        foreach (var d in hir.Declarations)
            if (d is BoundRecordDecl record)
                shapeEntityNames.Add(record.Name);
        foreach (var clause in fn.Checks)
        {
            if (TryAsBooleanLiteral(clause.Condition) == true)
            {
                skippedRoots.Add(clause.Rejects);
                continue;
            }
            foreach (var kind in RejectionHeads.ValueKinds(clause.Rejects, hir.Analysis))
                constructed.Add(kind.Identity);
            CollectConstructions(clause.Rejects, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
        }
        if (fn.Body is not null)
        {
            foreach (var reject in HirWalk.DescendantsAndSelf(fn.Body).OfType<BoundReject>())
                foreach (var kind in RejectionHeads.ValueKinds(reject.Error, hir.Analysis))
                    constructed.Add(kind.Identity);
            CollectConstructions(fn.Body, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
        }

        var hostOnly = ContractValidator.AliasEntryOnlyRejections(fn, constructions.Channels, hir.Analysis);
        var handedOn = new System.Lazy<IReadOnlyList<RejectionKind>>(() => handedOnFor.Value(fn, skippedRoots));

        var target = $"{hir.Name}.{fn.Name}";
        foreach (var variant in variants)
        {
            if (error.Variant(variant.Name) is not { } unionVariant)
                continue;
            var kind = new RejectionKind(error, unionVariant);
            var spelled = $"{written}.{variant.Name}";
            if (hostOnly.Any(entry => entry.SameAs(kind)))
                continue;
            var hasSite = constructed.Contains(kind.Identity);

            family.Add((new ModuleVcSubject(
                EntryName: $"vc.reject.{fn.Name}.{variant.Name}",
                SourceFile: sourceFile,
                Line: (at ?? variant.Location).Line,
                Column: (at ?? variant.Location).Column,
                TargetFunction: target,
                Claim: ModuleVcClaim.RejectionCompleteness,
                Tier: hasSite ? VcTier.Fast : VcTier.Instant,
                Discharge: (s, ctx) => DischargeVariant(
                    s, fn, kind, spelled, hir, hasSite, handedOn, ctx)), kind.Identity));
        }
    }

    private static VerificationResult DischargeVariant(
        ModuleVcSubject subject,
        BoundFunctionDecl fn,
        RejectionKind kind,
        string spelled,
        BoundModule hir,
        bool hasSite,
        System.Lazy<IReadOnlyList<RejectionKind>> handedOn,
        ModuleVcDischargeContext ctx)
    {
        var target = subject.TargetFunction;
        var hasWitness = ctx.WitnessedVariants.Contains(RejectionWitnessIndex.Key(target, kind.Identity));

        WitnessModel? symbolicWitness = null;
        var producibility = (hasWitness || !hasSite)
            ? RejectionProducibility.Verdict.Dead
            : RejectionProducibility.Check(fn, kind, hir, captureWitness: witness => symbolicWitness = witness);

        var isHandedOn = !hasWitness && !hasSite && handedOn.Value.Any(entry => entry.SameAs(kind));
        var discharge = VerificationPolicyFunctions.RejectionVerdict(
            hasWitness, hasSite, isHandedOn, producibility.ToPolicy());
        var state = VerificationStatePolicy.FromPolicy(discharge.RejectionState());
        var (tier, reason, message) = Render(discharge, fn.Name, kind.Variant.Name, spelled);

        return new VerificationResult(
            EntryName: subject.EntryName,
            SourceFile: subject.SourceFile,
            Line: subject.Line,
            Column: subject.Column,
            State: state,
            Message: message,
            TargetFunction: target,
            Claim: ModuleVcClaim.RejectionCompleteness,
            Witness: symbolicWitness,
            Reason: reason,
            Tier: tier);
    }

    private static (VcTier Tier, VerificationFailureReason? Reason, string? Message) Render(
        RejectionDischarge discharge, string fnName, string variantName, string spelled) => discharge switch
    {
        RejectionDischarge.Variants.Witnessed =>
            (VcTier.Instant, null,
             $"rejection variant `{variantName}` is producible: witnessed by a passing verify row"),
        RejectionDischarge.Variants.SymbolicLive =>
            (VcTier.Fast, null,
             $"rejection variant `{variantName}` is producible: its reject path condition is satisfiable (symbolic)"),
        RejectionDischarge.Variants.DeadNoSite =>
            (VcTier.Instant, VerificationFailureReason.RejectionVariantDead,
             $"declared rejection variant `{variantName}` is never produced by `{fnName}` (no construction site)"),
        RejectionDischarge.Variants.HandedOnUnwitnessed =>
            (VcTier.Instant, VerificationFailureReason.RejectionVariantDead,
             $"declared rejection variant `{variantName}` has no construction site in `{fnName}`, and no passing verify row of `{fnName}` rejects `{spelled}`; a function `{fnName}` calls declares it"),
        RejectionDischarge.Variants.DeadUnsat =>
            (VcTier.Fast, VerificationFailureReason.RejectionVariantDead,
             $"declared rejection variant `{variantName}` is never produced by `{fnName}` (its guard is unsatisfiable — a dead contract member)"),
        RejectionDischarge.Variants.RefusedUnknown =>
            (VcTier.Fast, VerificationFailureReason.RejectionProducibilityUnknown,
             $"producibility of rejection variant `{variantName}` could not be decided by the solver"),
        _ => (VcTier.Fast, VerificationFailureReason.RejectionProducibilityUnknown, null),
    };

    private static ImmutableArray<BoundVariant>? DeclaredVariants(VariantDomain error, BoundModule hir)
    {
        if (error.DeclaringModule is not { } name || hir.Analysis.ModuleNamed(name) is not { } declaring)
            return null;
        return hir.Declaring(declaring).Declaration<BoundErrorDecl>(error.Name)?.Variants;
    }

    private static void CollectConstructions(
        BoundNode? node,
        RejectionConstructions constructions,
        IReadOnlySet<string> shapeEntityNames,
        HashSet<string> constructed,
        List<BoundNode> skippedRoots,
        BoundModule hir,
        List<BoundNode> scratch)
    {
        if (node is null)
            return;
        if (node is BoundExpr expr)
            node = HirBinder.Unwrap(expr);

        if ((node is BoundPath { Parts.Length: >= 2 } or BoundReference
                || node is BoundRecord record
                    && (record.Written.Head.Contains('.') || !shapeEntityNames.Contains(record.Written.Head)))
            && constructions.IdentityOf(node) is { } identity)
        {
            constructed.Add(identity);
        }

        if (node is BoundIf statement)
        {
            CollectConstructions(statement.Condition, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            var constant = TryAsBooleanLiteral(statement.Condition);
            if (constant != false)
                CollectConstructions(statement.Then, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            else
                skippedRoots.Add(statement.Then);
            if (statement.Else is { } elseBlock)
            {
                if (constant != true)
                    CollectConstructions(elseBlock, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
                else
                    skippedRoots.Add(elseBlock);
            }
            return;
        }

        if (node is BoundBlock block)
        {
            if (block.Form == BoundBlockForm.Statement && block.Statements is [var only])
            {
                CollectConstructions(only, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
                return;
            }
            if (block.Form == BoundBlockForm.ExpressionStatement)
            {
                CollectConstructions(block.Result, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
                return;
            }
            var exited = false;
            foreach (var item in block.Statements)
            {
                CollectConstructions(item, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
                if (exited)
                    skippedRoots.Add(item);
                else
                    exited = BodyFlow.FallOff(item, hir, literalConditions: true) is null;
            }
            CollectConstructions(block.Result, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            if (exited && block.Result is { } trailing)
                skippedRoots.Add(trailing);
            return;
        }

        if (node is BoundConditional expression)
        {
            CollectConstructions(expression.Condition, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            var constant = TryAsBooleanLiteral(expression.Condition);
            if (constant != false)
                CollectConstructions(expression.Then, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            if (constant != true)
                CollectConstructions(expression.Else, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            return;
        }

        if (node is BoundRounded rounded)
        {
            CollectConstructions(rounded.Operand, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            return;
        }

        if (node is BoundFieldInit field)
        {
            CollectConstructions(field.Value, constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
            return;
        }

        if (node is BoundPattern or BoundIndexedFieldUpdate or BoundTypeRef or BoundTag)
            return;

        var start = scratch.Count;
        if (node is BoundMatch)
            HirWalk.AppendEvaluatedChildren(node, scratch);
        else
            HirWalk.AppendChildren(node, scratch);
        var count = scratch.Count - start;
        try
        {
            for (var i = 0; i < count; i++)
                CollectConstructions(scratch[start + i], constructions, shapeEntityNames, constructed, skippedRoots, hir, scratch);
        }
        finally
        {
            scratch.RemoveRange(start, count);
        }
    }

    private static bool? TryAsBooleanLiteral(BoundExpr? node) =>
        node is not null && HirBinder.Unwrap(node) is BoundLiteral { Kind: LiteralKind.Boolean } literal
            ? literal.Value is "true"
            : null;
}
