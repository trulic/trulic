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
/// - Every non-trivial projection `when` handler must be exercised by at least one
///   verify event sequence. A handler is trivial iff its body is exactly
///   <c>return state;</c>. No rejections (projections are total) and no TCC scaling.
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
                case ProjectionDecl projection:
                    ValidateProjection(projection);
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

    /// <summary>
    /// Per-handler verify obligation for projections. A <c>when</c> handler is
    /// "non-trivial" if its body does anything beyond <c>return state;</c> — a
    /// pass-through has no behavior to drift against. Each non-trivial handler
    /// must be exercised by at least one verify event sequence (a list whose
    /// elements include an event of the handler's variant). No rejections —
    /// projections are total folds; no TCC scaling — a single-event reducer
    /// step is structurally bounded.
    /// </summary>
    private void ValidateProjection(ProjectionDecl projection)
    {
        if (projection.Handlers.Count == 0)
            return;

        var verifiedVariants = CollectProjectionVerifiedVariants(projection);

        foreach (var handler in projection.Handlers)
        {
            if (IsTrivialPassthrough(handler.Body))
                continue;

            if (!verifiedVariants.Contains(handler.EventVariantName))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.MissingHappyPathVerification,
                    $"Projection '{projection.Name}' handler for '{handler.EventVariantName}' has non-trivial body but no verify case exercises it",
                    DiagnosticSeverity.Error,
                    handler.Location));
            }
        }
    }

    /// <summary>
    /// A trivial pass-through handler body is exactly <c>return state;</c> with
    /// no preceding statements and no trailing expression — pattern-matching
    /// stricter than "any body returning state" because anything else
    /// (intermediate <c>let</c>s, conditional state, even an inline
    /// <c>state with { ... }</c> update) is real logic that benefits from a
    /// verify.
    /// </summary>
    private static bool IsTrivialPassthrough(Block body)
    {
        if (body.TrailingExpr is not null) return false;
        if (body.Statements.Count != 1) return false;
        return body.Statements[0] is ReturnStatement { Value: IdentifierExpr { Name: "state" } };
    }

    /// <summary>
    /// Collects the set of event-variant names referenced by any element of any
    /// verify event-list assertion on the projection. A single multi-event
    /// verify case covers each handler whose variant appears in its list.
    /// </summary>
    private static HashSet<string> CollectProjectionVerifiedVariants(ProjectionDecl projection)
    {
        var variants = new HashSet<string>();
        foreach (var verify in projection.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                if (assertion.Inputs.Count == 0 || assertion.Inputs[0] is not ListExpr eventList)
                    continue;
                foreach (var evt in eventList.Elements)
                {
                    var name = ExtractEventVariantName(evt);
                    if (name is not null)
                        variants.Add(name);
                }
            }
        }
        return variants;
    }

    /// <summary>
    /// Extracts the variant name from an event literal. Construct expressions
    /// (<c>OrderEvent.OrderSubmitted { ... }</c>) carry the qualified union+variant
    /// in their <see cref="TypeRef.Name"/>; qualified identifiers
    /// (<c>CountEvent.Reset</c>) carry their parts list; positional factory
    /// calls (<c>OrderEvent.OrderSubmitted(...)</c>) parse as a
    /// <see cref="CallExpr"/> whose target is a qualified identifier. The
    /// last segment is the variant.
    /// </summary>
    private static string? ExtractEventVariantName(AstNode node) => node switch
    {
        ConstructExpr c => LastSegment(c.Type.Name),
        QualifiedIdentifierExpr q => q.Parts[^1],
        CallExpr { Target: QualifiedIdentifierExpr q } => q.Parts[^1],
        _ => null,
    };

    private static string LastSegment(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx < 0 ? qualified : qualified[(idx + 1)..];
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
        // The judgement is dogfooded Trulic (ObligationPolicy.JudgeHappyPaths,
        // ADR-0018): no rows at all, or fewer rows than the TCC-scaled
        // distinct-trace requirement (#42). The row-count check here is the
        // *necessary precondition* — N distinct execution traces require at
        // least N verify rows. The runtime complement (CheckDistinctTraceCoverage
        // in VerifyRunner) walks the actually-recorded trace hashes after
        // execution and emits TRULIC3005 when distinct traces fall short,
        // catching the case where enough rows exist but they all exercise
        // the same branch.
        if (func.Body is not null)
        {
            var requiredDistinctTraces = ComplexityAnalyzer.RequiredDistinctTraces(func);
            switch (ObligationPolicy.ObligationPolicyFunctions.JudgeHappyPaths(happyPathCount, requiredDistinctTraces))
            {
                case ObligationPolicy.TraceObligation.Variants.MissingHappyPath:
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.MissingHappyPathVerification,
                        $"Function '{func.Name}' has no happy-path verification",
                        DiagnosticSeverity.Error,
                        func.Location));
                    break;

                case ObligationPolicy.TraceObligation.Variants.InsufficientTraces insufficient:
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InsufficientHappyPathDistinctTraces,
                        $"Function '{func.Name}' requires {insufficient.Required} distinct happy-path execution trace(s) (TCC-scaled) but has only {happyPathCount} verify row(s); add row(s) exercising different paths",
                        DiagnosticSeverity.Error,
                        func.Location));
                    break;
            }
        }

        // The remaining obligations are specific to the rejection contract.
        if (func.Rejects is null)
            return;

        var rejectsTypeName = func.Rejects.Name;

        // Collect declared rejection variants from the error type
        var declaredVariants = GetErrorVariants(rejectsTypeName);

        // Collect rejection variants actually used: reject statements in the
        // body, plus check clauses — `check ... rejects V` constructs V
        // through the emitted guard, so V is producible (and still owes a
        // rejection verify row via obligation 2).
        var usedVariants = func.Body is not null
            ? CollectRejectVariants(func.Body)
            : new HashSet<string>();
        foreach (var check in func.Checks)
        {
            var checkVariant = ExtractVariantName(check.RejectsExpr);
            if (checkVariant is not null)
                usedVariants.Add(checkVariant);
        }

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
        // #415: a union used as a transition rejection type gains an injected
        // InvalidState variant, so a match on it must cover InvalidState too.
        var injectInvalidState = _symbols.TransitionRejectionUnions.Contains(errorTypeName);
        if (entry?.Declaration is ErrorDecl errorDecl)
            return ExternContracts.GetEffectiveErrorVariantNames(
                errorTypeName,
                errorDecl.Variants,
                _symbols.AllFunctions
                    .Where(f => f.Declaration is FunctionDecl)
                    .Select(f => (FunctionDecl)f.Declaration),
                injectInvalidState);

        if (string.Equals(errorTypeName, "ExternFault", StringComparison.Ordinal))
            return ExternContracts.GetEffectiveErrorVariantNames(
                errorTypeName,
                [],
                _symbols.AllFunctions
                    .Where(f => f.Declaration is FunctionDecl)
                    .Select(f => (FunctionDecl)f.Declaration));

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
            // Construct form `Error.Variant { ... }` carries the qualified
            // union+variant in Type.Name; the variant is the last segment. The
            // dotted string verbatim would never match a bare declared variant,
            // fabricating TRULIC3003/3004 and misnaming TRULIC3002 (#468(c)).
            ConstructExpr construct => LastSegment(construct.Type.Name),
            _ => null
        };
    }
}
