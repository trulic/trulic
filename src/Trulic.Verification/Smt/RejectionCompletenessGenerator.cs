using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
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
            foreach (var entry in constructions.Channels.Entries)
            {
                if (entry is { Member: null, Group: { IsError: true, IsAliasRejection: false } whole }
                    && DeclaredVariants(whole, analysis) is { } variants)
                {
                    var at = whole.DeclaringModule == module.Name ? null : entry.Written.Location;
                    CollectFunction(module, sourceFile, fn, whole, entry.Written.Name, variants, at, constructions, analysis, subjects);
                }
            }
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
        List<ModuleVcSubject> subjects)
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
        var skippedCalls = new HashSet<CallExpr>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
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
                SkipCalls(clause.RejectsExpr, skippedCalls);
                continue;
            }
            foreach (var kind in RejectionHeads.ValueKinds(clause.RejectsExpr, analysis))
                constructed.Add(kind.Identity);
            CollectConstructions(clause.RejectsExpr, constructions, shapeEntityNames, constructed, skippedCalls);
        }
        if (fn.Body is not null)
        {
            foreach (var head in RejectionSites.FindRejectStatements(fn.Body).Select(r => r.Error))
                foreach (var kind in RejectionHeads.ValueKinds(head, analysis))
                    constructed.Add(kind.Identity);
            CollectConstructions(fn.Body, constructions, shapeEntityNames, constructed, skippedCalls);
        }

        var hostOnly = ContractValidator.AliasEntryOnlyRejections(fn, constructions.Channels, analysis);
        // Read once per function, and only for a variant with neither a
        // witness nor a site of its own.
        var handedOn = new System.Lazy<IReadOnlyList<RejectionKind>>(
            () => ContractValidator.HandedOnRejections(fn, analysis, skippedCalls));

        var target = $"{module.Name}.{fn.Name}";
        foreach (var variant in variants)
        {
            var kind = new RejectionKind(error, variant);
            var spelled = $"{written}.{variant.Name}";
            if (hostOnly.Any(entry => entry.SameAs(kind)))
                continue;
            var hasSite = constructed.Contains(kind.Identity);

            subjects.Add(new ModuleVcSubject(
                EntryName: $"vc.reject.{fn.Name}.{variant.Name}",
                SourceFile: sourceFile,
                Line: (at ?? variant.Location).Line,
                Column: (at ?? variant.Location).Column,
                TargetFunction: target,
                Claim: ModuleVcClaim.RejectionCompleteness,
                // No construction site ⇒ the always-sound pre-pass closes the
                // VC Dead at Instant (a witness cannot exist without a site
                // either). A site means the outcome depends on the solver (or a
                // witness), so schedule it Fast; a passing verify row later
                // upgrades the discharged row to the Instant witness tier.
                Tier: hasSite ? VcTier.Fast : VcTier.Instant,
                Discharge: (s, ctx) => DischargeVariant(
                    s, module, fn, kind, spelled, analysis, hasSite, handedOn, ctx)));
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
        HashSet<CallExpr> skippedCalls)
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
            CollectConstructions(statement.Condition, constructions, shapeEntityNames, constructed, skippedCalls);
            var constant = TryAsBooleanLiteral(statement.Condition);
            if (constant != false)
                CollectConstructions(statement.ThenBlock, constructions, shapeEntityNames, constructed, skippedCalls);
            else
                SkipCalls(statement.ThenBlock, skippedCalls);
            if (statement.ElseBlock is not null && constant != true)
                CollectConstructions(statement.ElseBlock, constructions, shapeEntityNames, constructed, skippedCalls);
            else
                SkipCalls(statement.ElseBlock, skippedCalls);
            return;
        }

        if (node is Block block)
        {
            // A site after an exit is still read (the solver judges it); only
            // its calls hand nothing on.
            var exited = false;
            foreach (var item in block.Statements)
            {
                CollectConstructions(item, constructions, shapeEntityNames, constructed, skippedCalls);
                if (exited)
                    SkipCalls(item, skippedCalls);
                exited = exited || Exits(item);
            }
            CollectConstructions(block.TrailingExpr, constructions, shapeEntityNames, constructed, skippedCalls);
            if (exited)
                SkipCalls(block.TrailingExpr, skippedCalls);
            return;
        }

        if (node is IfExpr expression)
        {
            CollectConstructions(expression.Condition, constructions, shapeEntityNames, constructed, skippedCalls);
            var constant = TryAsBooleanLiteral(expression.Condition);
            if (constant != false)
                CollectConstructions(expression.ThenBranch, constructions, shapeEntityNames, constructed, skippedCalls);
            if (constant != true)
                CollectConstructions(expression.ElseBranch, constructions, shapeEntityNames, constructed, skippedCalls);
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
            CollectConstructions(child, constructions, shapeEntityNames, constructed, skippedCalls);
    }

    /// <summary>Whether a statement always leaves the body by the literal
    /// rules: a <c>return</c> or <c>reject</c>, or an <c>if</c> whose
    /// taken sides all leave.</summary>
    private static bool Exits(AstNode statement) => statement switch
    {
        ReturnStatement or RejectStatement => true,
        IfStatement branch => TryAsBooleanLiteral(branch.Condition) switch
        {
            true => branch.ThenBlock.Statements.Any(Exits),
            false => branch.ElseBlock?.Statements.Any(Exits) == true,
            null => branch.ThenBlock.Statements.Any(Exits) && branch.ElseBlock?.Statements.Any(Exits) == true,
        },
        _ => false,
    };

    private static void SkipCalls(AstNode? node, HashSet<CallExpr> skippedCalls)
    {
        if (node is null)
            return;
        if (node is CallExpr call)
            skippedCalls.Add(call);
        foreach (var child in AstWalk.Children(node))
            SkipCalls(child, skippedCalls);
    }

    private static bool? TryAsBooleanLiteral(AstNode? node) =>
        node is LiteralExpr { Kind: LiteralKind.Boolean } literal
            ? literal.RawValue is "true"
            : null;
}
