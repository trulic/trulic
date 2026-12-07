using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: rejection completeness (ADR-0003, ADR-0010).
/// For each <c>pure</c> / <c>contextual</c> function whose
/// <c>rejects</c> clause names a whole error or union (on any channel), emits one
/// existential VC per variant asserting an input exists that produces it.
/// A kind that only an alias check at the host entry can return owes no VC.
///
/// <para>Discharged witness-first, then symbolically (ADR-0010), never by a
/// bare syntactic match:</para>
/// <list type="number">
///   <item>A passing verify row that executes the rejection kind is a concrete
///     witness → <c>Verified</c> (reason <c>witness</c>), no solver.</item>
///   <item>Else, if no construction site exists at all, the always-sound
///     syntactic pre-pass reports the variant dead → <c>Failed</c>. A variant
///     only a call may hand on is <c>Failed</c> too, but its result asks for
///     the function's own witness row instead.</item>
///   <item>Else the guard/path condition is SAT-checked: SAT → <c>Verified</c>
///     (symbolic); UNSAT → <c>Failed</c> (a dead contract member — the
///     philosophy's "No Dead Contract Members" guarantee enforced); unknown →
///     <c>Refused</c> with the reason recorded.</item>
/// </list>
/// The verdict form is decided by <c>VerificationPolicy.RejectionVerdict</c>;
/// this generator only gathers the inputs and renders the row.
/// </summary>
internal static class RejectionCompletenessGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics,
        IReadOnlySet<string>? witnessedVariants = null)
    {
        var ctx = new ModuleVcDischargeContext(
            verifiedProofs, witnessedVariants ?? EmptyWitnesses, diagnostics);
        foreach (var subject in CollectSubjects(module, sourceFile, analysis))
            results.Add(subject.Discharge(subject, ctx));
    }

    private static readonly IReadOnlySet<string> EmptyWitnesses = new HashSet<string>(0);

    /// <summary>
    /// Enumerate the rejection-completeness obligations for
    /// <paramref name="module"/> without invoking the solver — one per
    /// declared variant of every <c>pure</c> / <c>contextual</c> function's
    /// rejects union. The syntactic construction-site scan is Z3-free, so it
    /// runs here and its per-variant result is captured; the discharge
    /// closure adds witness lookup + symbolic producibility (#311).
    /// </summary>
    public static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis)
    {
        var subjects = new List<ModuleVcSubject>();
        // One scan of the module serves every function's handed-on lookup.
        var conversions = new System.Lazy<IReadOnlyDictionary<CallExpr, TemporalMembers.Member>>(
            () => ContractValidator.TemporalConversions(analysis));

        foreach (var decl in module.Declarations)
        {
            // An extern's channel is its host's, which no body produces.
            if (decl is not FunctionDecl { Rejects: not null } fn) continue;
            // Each channel of `rejects A | B` that names a whole error owes
            // its declared variants (#751), whichever module declares the
            // error and however the clause spells it. A channel that names one
            // rejection, or a built-in error, is skipped: the contract checks
            // and the semantic analyzer handle those.
            var constructions = RejectionConstructions.For(fn, analysis.RejectionScope);
            var family = new List<(ModuleVcSubject Subject, string Identity)>();
            foreach (var entry in constructions.Channels.Entries)
            {
                if (entry is { Member: null, Group: { IsError: true, IsAliasRejection: false } whole }
                    && DeclaredVariants(whole, analysis) is { } variants)
                {
                    var at = whole.DeclaringModule == module.Name ? null : entry.Written.Location;
                    CollectFunction(module, sourceFile, fn, whole, entry.Written.Name, variants, at, constructions, analysis, conversions, family);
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
        ModuleAnalysis analysis,
        System.Lazy<IReadOnlyDictionary<CallExpr, TemporalMembers.Member>> conversions,
        List<(ModuleVcSubject Subject, string Identity)> family)
    {
        // Keyed by declaring identity: a qualified name that addresses no
        // declared member (a call like `Math.Abs(x)`) never enters it, and two
        // owners that share a name never meet in it.
        var constructed = new HashSet<string>(System.StringComparer.Ordinal);
        // A bare name shared with a shape/entity builds that type, not the error
        // variant; the collector skips it so building the shape never falsely
        // marks the same-named rejection variant constructed (ADR-0013).
        var shapeEntityNames = new HashSet<string>(System.StringComparer.Ordinal);
        // A call no execution reaches by the literal rules below (a branch a
        // literal condition never takes, a literal-true check, code after an
        // exit) hands nothing on.
        var skippedRoots = new List<AstNode>();
        foreach (var d in module.Declarations)
            switch (d)
            {
                case ShapeDecl s: shapeEntityNames.Add(s.Name); break;
                case EntityDecl e: shapeEntityNames.Add(e.Name); break;
            }
        foreach (var clause in fn.Checks)
        {
            // `check cond rejects Variant` produces Variant only when `cond`
            // is false at runtime. A literal-`true` condition never fires, so
            // it is not a construction site (the symbolic tier below never
            // sees it either).
            if (TryAsBooleanLiteral(clause.Condition) == true)
            {
                skippedRoots.Add(clause.RejectsExpr);
                continue;
            }
            foreach (var kind in RejectionHeads.ValueKinds(clause.RejectsExpr, analysis))
                constructed.Add(kind.Identity);
            CollectConstructions(clause.RejectsExpr, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
        }
        if (fn.Body is not null)
        {
            foreach (var head in RejectionSites.FindRejectStatements(fn.Body).Select(r => r.Error))
                foreach (var kind in RejectionHeads.ValueKinds(head, analysis))
                    constructed.Add(kind.Identity);
            CollectConstructions(fn.Body, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
        }

        var hostOnly = ContractValidator.AliasEntryOnlyRejections(fn, constructions.Channels, analysis);
        // The channel's variants share this lookup and force it only when
        // they have neither a witness nor a construction site.
        var handedOn = new System.Lazy<IReadOnlyList<RejectionKind>>(() =>
        {
            var skippedCalls = RejectionSites.NewCallSiteSet();
            skippedCalls.UnionWith(skippedRoots.SelectMany(RejectionSites.FindCallSites).Select(site => site.Call));
            return ContractValidator.HandedOnRejections(fn, analysis, conversions.Value, skippedCalls);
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
                // A construction site schedules the VC at Fast for the solver.
                // A passing verify row discharges it at Instant.
                Tier: hasSite ? VcTier.Fast : VcTier.Instant,
                Discharge: (s, ctx) => DischargeVariant(
                    s, module, fn, kind, spelled, analysis, hasSite, handedOn, ctx)), kind.Identity));
        }
    }

    private static VerificationResult DischargeVariant(
        ModuleVcSubject subject,
        ModuleDecl module,
        FunctionDecl fn,
        RejectionKind kind,
        string spelled,
        ModuleAnalysis analysis,
        bool hasSite,
        System.Lazy<IReadOnlyList<RejectionKind>> handedOn,
        ModuleVcDischargeContext ctx)
    {
        var target = subject.TargetFunction;
        var hasWitness = ctx.WitnessedVariants.Contains(RejectionWitnessIndex.Key(target, kind.Identity));

        // Only pay for the solver when the outcome actually depends on it:
        // a witness short-circuits to Verified, and no-site short-circuits
        // to Failed (the sound syntactic pre-pass).
        WitnessModel? symbolicWitness = null;
        var producibility = (hasWitness || !hasSite)
            ? RejectionProducibility.Verdict.Dead
            : RejectionProducibility.Check(module, fn, kind, analysis, captureWitness: witness => symbolicWitness = witness);

        // A call that may hand the kind on is no site the solver reads, and
        // no proof that the function returns it: only the function's own
        // passing row witnesses it.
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

    // Presentation for each discharge form. Witnessed / no-site verdicts close
    // without Z3 (Instant); the symbolic verdicts are Fast. The Message carries
    // the discharge reason (witness / symbolic) so consumers can tell the tiers
    // apart (ADR-0010; the #293 schema field mirrors it).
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

    /// <summary>The variants the declaration of <paramref name="error"/>
    /// writes, read in the module that declares it; null for a built-in
    /// error, which no source declares.</summary>
    private static IReadOnlyList<UnionVariant>? DeclaredVariants(VariantDomain error, ModuleAnalysis analysis)
    {
        if (error.DeclaringModule is not { } name || analysis.ModuleNamed(name) is not { } declaring)
            return null;
        foreach (var decl in declaring.Declarations)
            if (decl is ErrorDecl declared && declared.Name == error.Name)
                return declared.Variants;
        return null;
    }

    /// <summary>Collects each rejection construction that
    /// <see cref="RejectionConstructions"/> resolves.</summary>
    private static void CollectConstructions(
        AstNode? node,
        RejectionConstructions constructions,
        IReadOnlySet<string> shapeEntityNames,
        HashSet<string> constructed,
        List<AstNode> skippedRoots,
        ModuleAnalysis analysis)
    {
        if (node is null)
            return;

        if ((node is QualifiedIdentifierExpr { Parts.Count: >= 2 }
                || node is ConstructExpr construct
                    && (construct.Type.Name.Contains('.') || !shapeEntityNames.Contains(construct.Type.Name)))
            && constructions.IdentityOf(node) is { } identity)
        {
            constructed.Add(identity);
        }

        if (node is IfStatement statement)
        {
            CollectConstructions(statement.Condition, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
            var constant = TryAsBooleanLiteral(statement.Condition);
            if (constant != false)
                CollectConstructions(statement.ThenBlock, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
            else
                skippedRoots.Add(statement.ThenBlock);
            if (statement.ElseBlock is { } elseBlock)
            {
                if (constant != true)
                    CollectConstructions(elseBlock, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
                else
                    skippedRoots.Add(elseBlock);
            }
            return;
        }

        if (node is Block block)
        {
            // A site after an exit is still read (the solver judges it); only
            // its calls hand nothing on.
            var exited = false;
            foreach (var item in block.Statements)
            {
                CollectConstructions(item, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
                if (exited)
                    skippedRoots.Add(item);
                else
                    exited = ExpressionEmitter.FallOff(item, analysis, literalConditions: true) is null;
            }
            CollectConstructions(block.TrailingExpr, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
            if (exited && block.TrailingExpr is { } trailing)
                skippedRoots.Add(trailing);
            return;
        }

        if (node is IfExpr expression)
        {
            CollectConstructions(expression.Condition, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
            var constant = TryAsBooleanLiteral(expression.Condition);
            if (constant != false)
                CollectConstructions(expression.ThenBranch, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
            if (constant != true)
                CollectConstructions(expression.ElseBranch, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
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
            CollectConstructions(child, constructions, shapeEntityNames, constructed, skippedRoots, analysis);
    }

    private static bool? TryAsBooleanLiteral(AstNode? node) =>
        node is LiteralExpr { Kind: LiteralKind.Boolean } literal
            ? literal.RawValue is "true"
            : null;
}
