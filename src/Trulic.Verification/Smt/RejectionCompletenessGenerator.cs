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
///
/// <para>Discharged witness-first, then symbolically (ADR-0010), never by a
/// bare syntactic match:</para>
/// <list type="number">
///   <item>A passing verify row that executes the rejection kind is a concrete
///     witness → <c>Verified</c> (reason <c>witness</c>), no solver.</item>
///   <item>Else, if no construction site exists at all, the always-sound
///     syntactic pre-pass reports the variant dead → <c>Failed</c>.</item>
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

        // Build a name → variants lookup once per module so each function's
        // rejects-resolution is O(1).
        var variantsByErrorOrUnion = BuildVariantLookup(module);

        foreach (var decl in module.Declarations)
        {
            if (decl is not FunctionDecl fn) continue;
            // Each channel of `rejects A | B` that names a whole error owes
            // its variants (#751). A channel that names one rejection, or an
            // external / unresolved union, is skipped silently: the contract
            // checks and the semantic analyzer handle those.
            foreach (var channel in fn.RejectsChannels)
            {
                // A whole error behind the module's own name (`rejects M.E`)
                // is the module's `E`.
                var name = RejectionChannels.Resolve(channel, analysis.RejectionDomains) is
                    { Group: { } whole, Member: null } && whole.DeclaringModule == module.Name
                    ? whole.Name
                    : channel.Name;
                if (variantsByErrorOrUnion.TryGetValue(name, out var variants))
                    CollectFunction(module, sourceFile, fn, name, variants, variantsByErrorOrUnion, analysis, subjects);
            }
        }

        return subjects;
    }

    private static void CollectFunction(
        ModuleDecl module,
        string sourceFile,
        FunctionDecl fn,
        string rejectsName,
        IReadOnlyList<UnionVariant> variants,
        IReadOnlyDictionary<string, IReadOnlyList<UnionVariant>> variantsByErrorOrUnion,
        ModuleAnalysis analysis,
        List<ModuleVcSubject> subjects)
    {
        var constructed = new HashSet<string>(System.StringComparer.Ordinal);
        // The collector consults the per-module union/error registry so
        // qualified names that don't address a real variant (e.g. a stdlib
        // call like `Math.Abs(x)`) never enter `constructed`. Without this
        // filter a function whose body called `Math.Abs` while declaring
        // `rejects Math` (contrived but possible) would falsely seed the
        // `Math.Abs` variant.
        // A bare name shared with a shape/entity builds that type, not the error
        // variant; the collector skips it so building the shape never falsely
        // marks the same-named rejection variant constructed (ADR-0013).
        var shapeEntityNames = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var d in module.Declarations)
            switch (d)
            {
                case ShapeDecl s: shapeEntityNames.Add(s.Name); break;
                case EntityDecl e: shapeEntityNames.Add(e.Name); break;
            }
        var collector = new VariantConstructionCollector(constructed, variantsByErrorOrUnion, shapeEntityNames);

        foreach (var clause in fn.Checks)
        {
            // `check cond rejects Variant` produces Variant only when `cond`
            // is false at runtime. A literal-`true` condition never fires, so
            // it is not a construction site (the symbolic tier below never
            // sees it either).
            if (IsLiteralTrue(clause.Condition)) continue;
            collector.Visit(clause.RejectsExpr);
        }
        if (fn.Body is not null)
        {
            collector.Visit(fn.Body);
        }

        var target = $"{module.Name}.{fn.Name}";
        foreach (var variant in variants)
        {
            // Qualify the lookup so two unions sharing a variant name (e.g.
            // `Foo.Active` and `Bar.Active`) don't cross-contaminate the result.
            var variantKey = $"{rejectsName}.{variant.Name}";
            var hasSite = constructed.Contains(variantKey);
            var capturedVariant = variant;

            subjects.Add(new ModuleVcSubject(
                EntryName: $"vc.reject.{fn.Name}.{variant.Name}",
                SourceFile: sourceFile,
                Line: variant.Location.Line,
                Column: variant.Location.Column,
                TargetFunction: target,
                Claim: ModuleVcClaim.RejectionCompleteness,
                // No construction site ⇒ the always-sound pre-pass closes the
                // VC Dead at Instant (a witness cannot exist without a site
                // either). A site means the outcome depends on the solver (or a
                // witness), so schedule it Fast; a passing verify row later
                // upgrades the discharged row to the Instant witness tier.
                Tier: hasSite ? VcTier.Fast : VcTier.Instant,
                Discharge: (s, ctx) => DischargeVariant(
                    s, module, fn, rejectsName, capturedVariant, analysis, hasSite, ctx)));
        }
    }

    private static VerificationResult DischargeVariant(
        ModuleVcSubject subject,
        ModuleDecl module,
        FunctionDecl fn,
        string rejectsName,
        UnionVariant variant,
        ModuleAnalysis analysis,
        bool hasSite,
        ModuleVcDischargeContext ctx)
    {
        var target = subject.TargetFunction;
        var hasWitness = ctx.WitnessedVariants.Contains($"{target}::{rejectsName}.{variant.Name}");

        // Only pay for the solver when the outcome actually depends on it:
        // a witness short-circuits to Verified, and no-site short-circuits
        // to Failed (the sound syntactic pre-pass).
        WitnessModel? symbolicWitness = null;
        var producibility = (hasWitness || !hasSite)
            ? RejectionProducibility.Verdict.Dead
            : RejectionProducibility.Check(module, fn, rejectsName, variant, analysis, captureWitness: witness => symbolicWitness = witness);

        var discharge = VerificationPolicyFunctions.RejectionVerdict(
            hasWitness, hasSite, producibility.ToPolicy());
        var state = VerificationStatePolicy.FromPolicy(discharge.RejectionState());
        var (tier, reason, message) = Render(discharge, fn.Name, variant.Name);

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
        RejectionDischarge discharge, string fnName, string variantName) => discharge switch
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
        RejectionDischarge.Variants.DeadUnsat =>
            (VcTier.Fast, VerificationFailureReason.RejectionVariantDead,
             $"declared rejection variant `{variantName}` is never produced by `{fnName}` (its guard is unsatisfiable — a dead contract member)"),
        RejectionDischarge.Variants.RefusedUnknown =>
            (VcTier.Fast, VerificationFailureReason.RejectionProducibilityUnknown,
             $"producibility of rejection variant `{variantName}` could not be decided by the solver"),
        _ => (VcTier.Fast, VerificationFailureReason.RejectionProducibilityUnknown, null),
    };

    private static Dictionary<string, IReadOnlyList<UnionVariant>> BuildVariantLookup(ModuleDecl module)
    {
        var map = new Dictionary<string, IReadOnlyList<UnionVariant>>(System.StringComparer.Ordinal);
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ErrorDecl e:
                    map[e.Name] = e.Variants;
                    break;
                case UnionDecl u:
                    map[u.Name] = u.Variants;
                    break;
            }
        }
        return map;
    }

    private static bool IsLiteralTrue(AstNode node)
        => node is LiteralExpr { Kind: LiteralKind.Boolean } lit
            && lit.RawValue is "true";

    /// <summary>
    /// Walks an AST collecting the names of every variant construction it
    /// encounters as <c>UnionName.VariantName</c> keys — the last two
    /// segments of the qualified identifier — but only when both segments
    /// address a real union/error+variant pair in the module. Qualified
    /// identifiers that don't (e.g. <c>Math.Abs(x)</c>, module-qualified
    /// imports, calls to in-module types that aren't unions) never enter
    /// the set, so they cannot collide with a function's declared rejects
    /// type by accident.
    /// </summary>
    private sealed class VariantConstructionCollector
    {
        private readonly HashSet<string> _constructed;
        private readonly IReadOnlyDictionary<string, IReadOnlyList<UnionVariant>> _variantsByErrorOrUnion;
        private readonly HashSet<string> _shapeEntityNames;

        public VariantConstructionCollector(
            HashSet<string> constructed,
            IReadOnlyDictionary<string, IReadOnlyList<UnionVariant>> variantsByErrorOrUnion,
            HashSet<string> shapeEntityNames)
        {
            _constructed = constructed;
            _variantsByErrorOrUnion = variantsByErrorOrUnion;
            _shapeEntityNames = shapeEntityNames;
        }

        /// <summary>Records a named-record variant construction whose type is
        /// <paramref name="constructTypeName"/> (either <c>Union.Variant</c> or a
        /// bare <c>Variant</c>), keyed as <c>Union.Variant</c> to match the
        /// reachability set — only when the name resolves to a real declared
        /// variant, mirroring the qualified-identifier guard.</summary>
        private void RecordConstructedVariant(string constructTypeName)
        {
            var parts = constructTypeName.Split('.');
            var variantName = parts[^1];
            if (parts.Length >= 2)
            {
                var unionName = parts[^2];
                if (_variantsByErrorOrUnion.TryGetValue(unionName, out var siblings)
                    && siblings.Any(v => v.Name == variantName))
                    _constructed.Add($"{unionName}.{variantName}");
                return;
            }
            // A bare name shared with a shape/entity builds that type, not the
            // variant — don't record it as a rejection variant.
            if (_shapeEntityNames.Contains(variantName))
                return;
            // Bare variant name: record only when the owning union/error is
            // unambiguous. Marking every owner sharing the name would suppress a
            // genuine dead-rejection finding for a same-named sibling variant.
            var owners = _variantsByErrorOrUnion
                .Where(kv => kv.Value.Any(v => v.Name == variantName))
                .Select(kv => kv.Key)
                .ToList();
            if (owners.Count == 1)
                _constructed.Add($"{owners[0]}.{variantName}");
        }

        public void Visit(AstNode? node)
        {
            if (node is null) return;
            switch (node)
            {
                case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                    // Last two segments collapse `pkg.Mod.Foo.Active` and
                    // `Foo.Active` to the same `Foo.Active` key. Filter to
                    // pairs where `Foo` is a real union/error in the module
                    // AND `Active` is one of its variants — otherwise
                    // unrelated calls (e.g. `Math.Abs(...)`) would seed the
                    // set and could accidentally satisfy a reachability
                    // check whose rejects-type prefix collided with the
                    // call's qualifier.
                    var last = q.Parts.Count - 1;
                    var unionName = q.Parts[last - 1];
                    var variantName = q.Parts[last];
                    if (_variantsByErrorOrUnion.TryGetValue(unionName, out var siblings))
                    {
                        foreach (var v in siblings)
                        {
                            if (v.Name == variantName)
                            {
                                _constructed.Add($"{unionName}.{variantName}");
                                break;
                            }
                        }
                    }
                    break;
                case CallExpr call:
                    Visit(call.Target);
                    foreach (var arg in call.Arguments) Visit(arg);
                    break;
                case Block block:
                    foreach (var stmt in block.Statements) Visit(stmt);
                    if (block.TrailingExpr is not null) Visit(block.TrailingExpr);
                    break;
                case IfStatement ifs:
                    Visit(ifs.Condition);
                    // Skip the branch a constant-Boolean guard makes
                    // statically unreachable. The full SMT-based
                    // reachability upgrade (ADR-0003 §Rejection
                    // completeness — natural follow-up) handles arbitrary
                    // conditions; this narrow pre-pass closes the most
                    // common false-positive without it.
                    var ifsConstant = TryAsBooleanLiteral(ifs.Condition);
                    if (ifsConstant != false) Visit(ifs.ThenBlock);
                    if (ifs.ElseBlock is not null && ifsConstant != true) Visit(ifs.ElseBlock);
                    break;
                case ReturnStatement ret:
                    Visit(ret.Value);
                    break;
                case RejectStatement rej:
                    Visit(rej.Error);
                    break;
                case LetStatement let:
                    Visit(let.Value);
                    break;
                case BinaryExpr b:
                    Visit(b.Left); Visit(b.Right); break;
                case UnaryExpr u:
                    Visit(u.Operand); break;
                case IfExpr ife:
                    Visit(ife.Condition);
                    var ifeConstant = TryAsBooleanLiteral(ife.Condition);
                    if (ifeConstant != false) Visit(ife.ThenBranch);
                    if (ifeConstant != true) Visit(ife.ElseBranch);
                    break;
                case MemberAccessExpr m:
                    Visit(m.Object); break;
                case MatchExpr me:
                    Visit(me.Subject);
                    foreach (var arm in me.Arms)
                    {
                        if (arm.Guard is not null) Visit(arm.Guard);
                        Visit(arm.Body);
                    }
                    break;
                case ExprStatement es:
                    Visit(es.Expression); break;
                case EmitStatement em:
                    Visit(em.Event); break;
                // Compound expression containers — a variant construction
                // nested inside any of these would otherwise be invisible
                // to the reachability set and the variant falsely reported
                // dead.
                case ListExpr le:
                    foreach (var e in le.Elements) Visit(e);
                    break;
                case IndexExpr ix:
                    Visit(ix.Collection); Visit(ix.Index); break;
                case WithExpr we:
                    Visit(we.Base);
                    foreach (var asn in we.Assignments) Visit(asn);
                    break;
                case FieldAssignment fa:
                    Visit(fa.Value);
                    break;
                case ConstructExpr ce:
                    // Named-record variant construction `E.Variant { … }`
                    // (ADR-0013) reaches the variant just as the positional
                    // `E.Variant(…)` form does — record it so the rejection is
                    // not falsely reported dead. The variant name is the last
                    // dotted segment of the construct type.
                    RecordConstructedVariant(ce.Type.Name);
                    foreach (var asn in ce.Assignments) Visit(asn);
                    break;
                case SomeExpr se:
                    Visit(se.Value); break;
                case LambdaExpr la:
                    Visit(la.Body); break;
                case RoundedExpr rounded:
                    Visit(rounded.Operand); break;
                case TableExpr te:
                    foreach (var iv in te.InputVars) Visit(iv);
                    foreach (var row in te.Rows)
                    {
                        foreach (var p in row.Patterns) Visit(p);
                        Visit(row.Result);
                    }
                    break;
                // Other node forms (identifier, literal, NoneExpr) cannot
                // contribute a variant construction; falling through is
                // intentional.
            }
        }

        /// <summary>
        /// Returns the Boolean value if <paramref name="node"/> is a
        /// Boolean literal; null otherwise. Lets the if-arm walker drop
        /// statically-dead branches without invoking the SMT engine, which
        /// would be the full ADR-0003 reachability upgrade.
        /// </summary>
        private static bool? TryAsBooleanLiteral(AstNode? node)
        {
            if (node is not LiteralExpr lit) return null;
            if (lit.Kind != LiteralKind.Boolean) return null;
            return lit.RawValue is "true";
        }
    }
}
