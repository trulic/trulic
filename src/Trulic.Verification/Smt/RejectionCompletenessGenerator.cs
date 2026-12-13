using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.VerificationPolicy;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class RejectionCompletenessGenerator
{
    public static void Run(
        ModuleDecl module, string sourceFile, BoundModule hir,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results, List<Diagnostic> diagnostics,
        IReadOnlySet<string>? witnessedVariants = null) =>
        ModuleVcSubject.RunAll(CollectSubjects(module, sourceFile, hir), verifiedProofs, results, diagnostics, witnessedVariants);

    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        BoundModule hir)
    {
        var subjects = new List<ModuleVcSubject>();
        // One scan of the module serves every function's handed-on lookup.
        var conversions = new System.Lazy<IReadOnlyDictionary<CallExpr, TemporalMembers.Member>>(
            () => ContractValidator.TemporalConversions(hir.Analysis));

        foreach (var decl in module.Declarations)
        {
            // An extern's channel is its host's, which no body produces.
            if (decl is not FunctionDecl { Rejects: not null } fn) continue;
            var constructions = RejectionConstructions.For(fn, hir.Analysis.RejectionScope, hir);
            var family = new List<(ModuleVcSubject Subject, string Identity)>();
            foreach (var entry in constructions.Channels.Entries)
            {
                if (entry is { Member: null, Group: { IsError: true, IsAliasRejection: false } whole }
                    && DeclaredVariants(whole, hir) is { } variants)
                {
                    var at = whole.DeclaringModule == module.Name ? null : entry.Written.Location;
                    CollectFunction(module, sourceFile, fn, whole, entry.Written.Name, variants, at, constructions, hir, conversions, family);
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
        ModuleDecl module,
        string sourceFile,
        FunctionDecl fn,
        VariantDomain error,
        string written,
        IReadOnlyList<UnionVariant> variants,
        SourceLocation? at,
        RejectionConstructions constructions,
        BoundModule hir,
        System.Lazy<IReadOnlyDictionary<CallExpr, TemporalMembers.Member>> conversions,
        List<(ModuleVcSubject Subject, string Identity)> family)
    {
        var constructed = new HashSet<string>(System.StringComparer.Ordinal);
        var shapeEntityNames = new HashSet<string>(System.StringComparer.Ordinal);
        var skippedRoots = new List<AstNode>();
        foreach (var d in module.Declarations)
            switch (d)
            {
                case ShapeDecl s: shapeEntityNames.Add(s.Name); break;
                case EntityDecl e: shapeEntityNames.Add(e.Name); break;
            }
        foreach (var clause in fn.Checks)
        {
            if (TryAsBooleanLiteral(clause.Condition) == true)
            {
                skippedRoots.Add(clause.RejectsExpr);
                continue;
            }
            foreach (var kind in RejectionHeads.ValueKinds(clause.RejectsExpr, hir.Analysis))
                constructed.Add(kind.Identity);
            CollectConstructions(clause.RejectsExpr, constructions, shapeEntityNames, constructed, skippedRoots, hir);
        }
        if (fn.Body is not null)
        {
            foreach (var head in RejectionSites.FindRejectStatements(fn.Body).Select(r => r.Error))
                foreach (var kind in RejectionHeads.ValueKinds(head, hir.Analysis))
                    constructed.Add(kind.Identity);
            CollectConstructions(fn.Body, constructions, shapeEntityNames, constructed, skippedRoots, hir);
        }

        var hostOnly = ContractValidator.AliasEntryOnlyRejections(fn, constructions.Channels, hir.Analysis);
        var handedOn = new System.Lazy<IReadOnlyList<RejectionKind>>(() =>
        {
            var skippedCalls = RejectionSites.NewCallSiteSet();
            skippedCalls.UnionWith(skippedRoots.SelectMany(root => RejectionSites.FindCallSites(root, hir.Analysis)).Select(site => site.Call));
            return ContractValidator.HandedOnRejections(fn, hir.Analysis, conversions.Value, skippedCalls);
        });

        var target = $"{module.Name}.{fn.Name}";
        foreach (var variant in variants)
        {
            var kind = new RejectionKind(error, variant);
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
                    s, module, fn, kind, spelled, hir, hasSite, handedOn, ctx)), kind.Identity));
        }
    }

    private static VerificationResult DischargeVariant(
        ModuleVcSubject subject,
        ModuleDecl module,
        FunctionDecl fn,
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
            : RejectionProducibility.Check(module, fn, kind, hir, captureWitness: witness => symbolicWitness = witness);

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

    private static IReadOnlyList<UnionVariant>? DeclaredVariants(VariantDomain error, BoundModule hir)
    {
        if (error.DeclaringModule is not { } name || hir.Analysis.ModuleNamed(name) is not { } declaring)
            return null;
        foreach (var decl in declaring.Declarations)
            if (decl is ErrorDecl declared && declared.Name == error.Name)
                return declared.Variants;
        return null;
    }

    private static void CollectConstructions(
        AstNode? node,
        RejectionConstructions constructions,
        IReadOnlySet<string> shapeEntityNames,
        HashSet<string> constructed,
        List<AstNode> skippedRoots,
        BoundModule hir)
    {
        if (node is null)
            return;

        if ((node is QualifiedIdentifierExpr { Parts.Count: >= 2 } or IdentifierExpr
                || node is ConstructExpr construct
                    && (construct.Type.Name.Contains('.') || !shapeEntityNames.Contains(construct.Type.Name)))
            && constructions.IdentityOf(node) is { } identity)
        {
            constructed.Add(identity);
        }

        if (node is IfStatement statement)
        {
            CollectConstructions(statement.Condition, constructions, shapeEntityNames, constructed, skippedRoots, hir);
            var constant = TryAsBooleanLiteral(statement.Condition);
            if (constant != false)
                CollectConstructions(statement.ThenBlock, constructions, shapeEntityNames, constructed, skippedRoots, hir);
            else
                skippedRoots.Add(statement.ThenBlock);
            if (statement.ElseBlock is { } elseBlock)
            {
                if (constant != true)
                    CollectConstructions(elseBlock, constructions, shapeEntityNames, constructed, skippedRoots, hir);
                else
                    skippedRoots.Add(elseBlock);
            }
            return;
        }

        if (node is Block block)
        {
            var exited = false;
            foreach (var item in block.Statements)
            {
                CollectConstructions(item, constructions, shapeEntityNames, constructed, skippedRoots, hir);
                if (exited)
                    skippedRoots.Add(item);
                else
                    exited = BodyFlow.FallOff(item, hir.Analysis, literalConditions: true) is null;
            }
            CollectConstructions(block.TrailingExpr, constructions, shapeEntityNames, constructed, skippedRoots, hir);
            if (exited && block.TrailingExpr is { } trailing)
                skippedRoots.Add(trailing);
            return;
        }

        if (node is IfExpr expression)
        {
            CollectConstructions(expression.Condition, constructions, shapeEntityNames, constructed, skippedRoots, hir);
            var constant = TryAsBooleanLiteral(expression.Condition);
            if (constant != false)
                CollectConstructions(expression.ThenBranch, constructions, shapeEntityNames, constructed, skippedRoots, hir);
            if (constant != true)
                CollectConstructions(expression.ElseBranch, constructions, shapeEntityNames, constructed, skippedRoots, hir);
            return;
        }

        IEnumerable<AstNode> children = node switch
        {
            MatchExpr => AstWalk.EvaluatedChildren(node),
            RoundedExpr rounded => [rounded.Operand],
            FieldAssignment field => [field.Value],
            BindingPattern or IndexedFieldAssignment => [],
            _ => AstWalk.Children(node),
        };
        foreach (var child in children)
            CollectConstructions(child, constructions, shapeEntityNames, constructed, skippedRoots, hir);
    }

    private static bool? TryAsBooleanLiteral(AstNode? node) =>
        node is LiteralExpr { Kind: LiteralKind.Boolean } literal
            ? literal.RawValue is "true"
            : null;
}
