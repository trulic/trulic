using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Contract verification obligations:
/// - Every function with a body must have at least 1 happy-path verification,
///   scaled by complexity (TCC) — see <see cref="ComplexityAnalyzer"/>
/// - Each rejection kind used in a reject statement must have a verification demonstrating it
/// - Closed rejection set: reject statements can only use variants from the declared rejects type
/// - Dead contract members: warn if a rejection variant is declared but never used
/// - Every transition entry whose arrows carry a guard or `with` update must have
///   at least one happy-path verify, plus a rejection verify per declared check.
///   No TCC scaling — an arrow is structurally bounded.
/// </summary>
public sealed class ContractValidator
{
    private readonly SymbolTable _symbols;
    private readonly List<Diagnostic> _diagnostics = new();

    public ContractValidator(SymbolTable symbols)
    {
        _symbols = symbols;
    }

    public IReadOnlyList<Diagnostic> Validate(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    ValidateFunction(func);
                    ValidateFulfills(func);
                    break;
                case ShapeDecl shape when shape.Transitions is not null:
                    ValidateTransitions(shape.Name, shape.Transitions);
                    break;
                case EntityDecl entity when entity.Transitions is not null:
                    ValidateTransitions(entity.Name, entity.Transitions);
                    break;
            }
        }

        return _diagnostics;
    }

    /// <summary>
    /// Per-entry verify obligation for transitions. An entry is "non-trivial"
    /// if any of its arrows carries a <c>check</c> clause or a <c>with</c>
    /// update — only these introduce behavior that example-based verification
    /// can guard against drift. Pure arrows like <c>Draft =&gt; Submitted</c>
    /// are tautological and produce no obligation. No TCC scaling: a
    /// transition arrow is structurally bounded (a few checks plus one
    /// <c>with</c>), so a single happy-path verify per non-trivial entry
    /// plus one verify per declared rejection kind gives strong coverage
    /// without taxing CRUD-style lifecycles.
    /// </summary>
    private void ValidateTransitions(string declName, TransitionsBlock transitions)
    {
        var verifyIndex = BuildTransitionVerifyIndex(transitions);

        foreach (var entry in transitions.Entries)
        {
            var hasGuard = entry.Arrows.Any(a => a.Checks.Count > 0);
            var hasWith = entry.Arrows.Any(a => a.WithUpdates.Count > 0);
            if (!hasGuard && !hasWith)
                continue; // tautological — no obligation

            var tally = verifyIndex.TryGetValue(entry.Name, out var v) ? v : new VerifyTally();

            if (tally.HappyPathCount == 0)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingHappyPathVerification,
                    $"Transition '{declName}.{entry.Name}' has guard or with-update logic but no happy-path verification",
                    DiagnosticSeverity.Error,
                    entry.Location));
            }

            foreach (var (variant, rejectsLocation) in CollectArrowRejectionVariants(entry))
            {
                if (!tally.Rejections.Contains(variant))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.MissingRejectionVerification,
                        $"Rejection '{variant}' is declared on transition '{declName}.{entry.Name}' but has no verification",
                        DiagnosticSeverity.Warning,
                        rejectsLocation));
                }
            }
        }
    }

    /// <summary>
    /// Single pass over a transitions block's verify assertions, indexed by
    /// transition name. Avoids re-scanning per entry (O(entries × assertions)
    /// becomes O(entries) + O(assertions)). Uses <see cref="ExtractVariantName"/>
    /// for the call target so qualified call expressions (e.g.
    /// <c>QualifiedIdentifierExpr</c>) are handled the same as plain identifiers.
    /// </summary>
    private static Dictionary<string, VerifyTally> BuildTransitionVerifyIndex(TransitionsBlock transitions)
    {
        var index = new Dictionary<string, VerifyTally>();
        foreach (var verify in transitions.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Inputs.Count == 0 || assertion.Inputs[0] is not CallExpr call)
                    continue;
                var transitionName = ExtractVariantName(call.Target);
                if (transitionName is null)
                    continue;

                if (!index.TryGetValue(transitionName, out var tally))
                {
                    tally = new VerifyTally();
                    index[transitionName] = tally;
                }

                if (assertion.Expected.RejectsValue is not null)
                {
                    var variantName = ExtractVariantName(assertion.Expected.RejectsValue);
                    if (variantName is not null)
                        tally.Rejections.Add(variantName);
                }
                else
                {
                    tally.HappyPathCount++;
                }
            }
        }
        return index;
    }

    /// <summary>
    /// Tally of verify assertions targeting one transition entry: happy-path
    /// count and the set of rejection variants that were verified.
    /// </summary>
    private sealed class VerifyTally
    {
        public int HappyPathCount;
        public readonly HashSet<string> Rejections = new();
    }

    /// <summary>
    /// Collects rejection variants declared by <c>check ... rejects ...</c> clauses
    /// across the entry's arrows, paired with the source location of the
    /// <c>rejects</c> expression so each diagnostic points at the clause it
    /// names (helpful when an entry has multiple checks). When the same variant
    /// is declared on multiple arrows, the first location wins.
    /// </summary>
    private static IEnumerable<(string Variant, SourceLocation Location)> CollectArrowRejectionVariants(TransitionEntry entry)
    {
        var seen = new HashSet<string>();
        foreach (var arrow in entry.Arrows)
        {
            foreach (var check in arrow.Checks)
            {
                var name = ExtractVariantName(check.RejectsExpr);
                if (name is not null && seen.Add(name))
                    yield return (name, check.RejectsExpr.Location);
            }
        }
    }

    private void ValidateFulfills(FunctionDecl func)
    {
        // v0.4: fulfills on function without verify blocks
        if (func.Fulfills.Count > 0 && func.VerifyBlocks.Count == 0)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FulfillsWithoutVerify,
                $"Function '{func.Name}' has fulfills references but no verify blocks",
                DiagnosticSeverity.Warning,
                func.Location));
        }
    }

    private void ValidateFunction(FunctionDecl func)
    {
        // Collect verified happy paths and rejection paths from verify blocks
        var happyPathCount = 0;
        var verifiedRejections = new HashSet<string>();

        foreach (var verify in func.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Expected.RejectsValue is not null)
                {
                    var variantName = ExtractVariantName(assertion.Expected.RejectsValue);
                    if (variantName is not null)
                        verifiedRejections.Add(variantName);
                }
                else
                {
                    // No rejects expectation means this is a happy-path assertion
                    happyPathCount++;
                }
            }
        }

        // Obligation 1: every function with a body needs happy-path
        // verification — a verify block is what guards it against drift.
        if (func.Body is not null)
        {
            if (happyPathCount == 0)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingHappyPathVerification,
                    $"Function '{func.Name}' has no happy-path verification",
                    DiagnosticSeverity.Error,
                    func.Location));
            }
            else
            {
                // Obligation 1b: TCC-scaled distinct-trace requirement (#42).
                // Count-based check here is a *necessary precondition* for
                // distinct-trace coverage — N distinct execution traces require
                // at least N verify rows. The runtime side of TRULIC3005 (in
                // compile verify) checks the actual distinct(traceHashes)
                // count after execution.
                var requiredDistinctTraces = ComplexityAnalyzer.RequiredDistinctTraces(func);
                if (happyPathCount < requiredDistinctTraces)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InsufficientHappyPathDistinctTraces,
                        $"Function '{func.Name}' requires {requiredDistinctTraces} distinct happy-path execution trace(s) (TCC-scaled) but has only {happyPathCount} verify row(s); add row(s) exercising different paths",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }
        }

        // The remaining obligations are specific to the rejection contract.
        if (func.Rejects is null)
            return;

        var rejectsTypeName = func.Rejects.Name;

        // Collect declared rejection variants from the error type
        var declaredVariants = GetErrorVariants(rejectsTypeName);

        // Collect rejection variants actually used in reject statements
        var usedVariants = func.Body is not null
            ? CollectRejectVariants(func.Body)
            : new HashSet<string>();

        // Obligation 2: each rejection kind used must have a verification
        foreach (var used in usedVariants)
        {
            if (!verifiedRejections.Contains(used))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingRejectionVerification,
                    $"Rejection '{used}' is used in function '{func.Name}' but has no verification",
                    DiagnosticSeverity.Warning,
                    func.Location));
            }
        }

        // Obligation 3: closed rejection set
        if (declaredVariants is not null)
        {
            foreach (var used in usedVariants)
            {
                if (!declaredVariants.Contains(used))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{used}' is not a variant of '{rejectsTypeName}' in function '{func.Name}'",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }

            // Obligation 4: dead contract members
            foreach (var declared in declaredVariants)
            {
                if (!usedVariants.Contains(declared))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.DeadContractMember,
                        $"Rejection variant '{declared}' is declared in '{rejectsTypeName}' but never used in function '{func.Name}'",
                        DiagnosticSeverity.Warning,
                        func.Location));
                }
            }
        }
    }

    /// <summary>Get the set of variant names from an error declaration, or null if not found.</summary>
    private HashSet<string>? GetErrorVariants(string errorTypeName)
    {
        var entry = _symbols.ResolveType(errorTypeName);
        if (entry?.Declaration is ErrorDecl errorDecl)
            return new HashSet<string>(errorDecl.Variants.Select(v => v.Name));

        return null;
    }

    /// <summary>Walk a function body collecting variant names from reject statements.</summary>
    private HashSet<string> CollectRejectVariants(Block block)
    {
        var variants = new HashSet<string>();
        CollectRejectVariantsFromBlock(block, variants);
        return variants;
    }

    private void CollectRejectVariantsFromBlock(Block block, HashSet<string> variants)
    {
        foreach (var stmt in block.Statements)
            CollectRejectVariantsFromNode(stmt, variants);

        if (block.TrailingExpr is not null)
            CollectRejectVariantsFromNode(block.TrailingExpr, variants);
    }

    private void CollectRejectVariantsFromNode(AstNode node, HashSet<string> variants)
    {
        // Recurse through every node that can transitively hold a `reject`
        // statement — a `reject` lives in a Block, and Blocks reach the body
        // via match arms, if branches, and value-bearing statements.
        switch (node)
        {
            case RejectStatement reject:
                var name = ExtractVariantName(reject.Error);
                if (name is not null)
                    variants.Add(name);
                break;
            case Block block:
                CollectRejectVariantsFromBlock(block, variants);
                break;
            case IfStatement ifStmt:
                CollectRejectVariantsFromNode(ifStmt.Condition, variants);
                CollectRejectVariantsFromBlock(ifStmt.ThenBlock, variants);
                if (ifStmt.ElseBlock is not null)
                    CollectRejectVariantsFromBlock(ifStmt.ElseBlock, variants);
                break;
            case IfExpr ifExpr:
                CollectRejectVariantsFromNode(ifExpr.Condition, variants);
                CollectRejectVariantsFromNode(ifExpr.ThenBranch, variants);
                CollectRejectVariantsFromNode(ifExpr.ElseBranch, variants);
                break;
            case MatchExpr matchExpr:
                CollectRejectVariantsFromNode(matchExpr.Subject, variants);
                foreach (var arm in matchExpr.Arms)
                {
                    if (arm.Guard is not null)
                        CollectRejectVariantsFromNode(arm.Guard, variants);
                    CollectRejectVariantsFromNode(arm.Body, variants);
                }
                break;
            case LetStatement let:
                CollectRejectVariantsFromNode(let.Value, variants);
                break;
            case ReturnStatement ret:
                CollectRejectVariantsFromNode(ret.Value, variants);
                break;
            case EmitStatement emit:
                CollectRejectVariantsFromNode(emit.Event, variants);
                break;
            case ExprStatement exprStmt:
                CollectRejectVariantsFromNode(exprStmt.Expression, variants);
                break;
        }
    }

    /// <summary>Extract a variant name from a reject/verify expression.</summary>
    private static string? ExtractVariantName(AstNode node)
    {
        return node switch
        {
            QualifiedIdentifierExpr q => q.Parts[^1],
            IdentifierExpr id => id.Name,
            CallExpr call => ExtractVariantName(call.Target),
            ConstructExpr construct => construct.Type.Name,
            _ => null
        };
    }
}
