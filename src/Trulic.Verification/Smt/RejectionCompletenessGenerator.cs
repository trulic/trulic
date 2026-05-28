using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: rejection completeness (ADR-0003).
/// For each <c>pure</c> / <c>contextual</c> function whose
/// <see cref="FunctionDecl.Rejects"/> is a union of variants, emits one
/// existential VC per variant asserting an input exists that produces
/// that variant under the function's preconditions.
///
/// <para>Day-1 implementation uses a structural reachability analysis:
/// a variant is reachable when its construction syntax appears anywhere
/// in the function's check clauses or body. The SMT upgrade — encoding
/// the guarding conditions and SAT-checking them — is a natural
/// follow-up that flips the VC's tier from <see cref="VcTier.Instant"/>
/// to <see cref="VcTier.Fast"/>. The structural pass is conservative:
/// a variant the analyzer cannot find by name is reported dead, but no
/// reachable variant is falsely flagged.</para>
/// </summary>
internal static class RejectionCompletenessGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, VerificationResult> verifiedProofs,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        // Build a name → variants lookup once per module so each function's
        // rejects-resolution is O(1).
        var variantsByErrorOrUnion = BuildVariantLookup(module);

        foreach (var decl in module.Declarations)
        {
            if (decl is not FunctionDecl fn) continue;
            if (fn.Rejects is null) continue;
            if (!variantsByErrorOrUnion.TryGetValue(fn.Rejects.Name, out var variants))
            {
                // Rejects an external / unresolved union — skip silently.
                // The semantic analyzer's UnresolvedImport / UndefinedType
                // diagnostics handle the user-visible side of this.
                continue;
            }

            EncodeFunction(module, sourceFile, fn, variants, variantsByErrorOrUnion, results);
        }
    }

    private static void EncodeFunction(
        ModuleDecl module,
        string sourceFile,
        FunctionDecl fn,
        IReadOnlyList<UnionVariant> variants,
        IReadOnlyDictionary<string, IReadOnlyList<UnionVariant>> variantsByErrorOrUnion,
        List<VerificationResult> results)
    {
        var constructed = new HashSet<string>(System.StringComparer.Ordinal);
        // The collector now consults the per-module union/error registry so
        // qualified names that don't address a real variant (e.g. a stdlib
        // call like `Math.Abs(x)`) never enter `constructed`. Without this
        // filter a function whose body called `Math.Abs` while declaring
        // `rejects Math` (contrived but possible) would falsely Verify the
        // `Math.Abs` variant.
        var collector = new VariantConstructionCollector(constructed, variantsByErrorOrUnion);

        foreach (var clause in fn.Checks)
        {
            // `check cond rejects Variant` produces Variant only when
            // `cond` is false at runtime. When the condition is the literal
            // `true`, the rejection is statically unreachable and must not
            // contribute to the constructed set — otherwise a clause like
            // `check true rejects DivError.ZeroDivisor` would mask a
            // genuinely dead variant. Conservative pre-pass; SMT
            // satisfiability over the condition is the natural follow-up.
            if (IsLiteralTrue(clause.Condition)) continue;
            collector.Visit(clause.RejectsExpr);
        }
        if (fn.Body is not null)
        {
            collector.Visit(fn.Body);
        }

        var target = $"{module.Name}.{fn.Name}";
        var rejectsName = fn.Rejects!.Name;
        foreach (var variant in variants)
        {
            var entryName = $"vc.reject.{fn.Name}.{variant.Name}";
            // Qualify the lookup so two unions sharing a variant name (e.g.
            // `Foo.Active` and `Bar.Active`) don't cross-contaminate the
            // reachability result.
            var verified = constructed.Contains($"{rejectsName}.{variant.Name}");

            results.Add(new VerificationResult(
                EntryName: entryName,
                SourceFile: sourceFile,
                Line: variant.Location.Line,
                Column: variant.Location.Column,
                State: verified ? VerificationState.Verified : VerificationState.Failed,
                Message: verified
                    ? null
                    : $"declared rejection variant `{variant.Name}` is never produced by `{fn.Name}`",
                TargetFunction: target,
                Claim: ModuleVcClaim.RejectionCompleteness,
                Reason: verified ? null : VerificationFailureReason.RejectionVariantDead,
                Tier: VcTier.Instant));
        }
    }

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
            && lit.RawValue is "true" or "True";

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

        public VariantConstructionCollector(
            HashSet<string> constructed,
            IReadOnlyDictionary<string, IReadOnlyList<UnionVariant>> variantsByErrorOrUnion)
        {
            _constructed = constructed;
            _variantsByErrorOrUnion = variantsByErrorOrUnion;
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
                    foreach (var asn in ce.Assignments) Visit(asn);
                    break;
                case SomeExpr se:
                    Visit(se.Value); break;
                case LambdaExpr la:
                    Visit(la.Body); break;
                case RoundedDivisionExpr rde:
                    Visit(rde.Left); Visit(rde.Right); break;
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
            return lit.RawValue is "true" or "True";
        }
    }
}
