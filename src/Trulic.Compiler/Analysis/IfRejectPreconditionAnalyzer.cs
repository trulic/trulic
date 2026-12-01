using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Advisory analyzer (#209) that detects imperative <c>if (cond) { reject E; }</c>
/// guards at the top of a function body and suggests the equivalent declarative
/// <c>check !cond rejects E</c> precondition (#211). Declarative checks surface
/// in generated docs, feed structured error-data inference (#69), and lower to
/// proof <c>requires</c> (#201); the imperative guard does none of these.
///
/// <para>
/// The analyzer only ever fires inside the leading contiguous run of guard
/// statements — preconditions belong at the front. Once a statement that is not
/// a hoistable guard appears, everything after it is body logic and is left
/// alone. It is tooling, never a gate: every diagnostic is <c>info</c> and
/// overridable via <c>trulic.json</c> (#212).
/// </para>
///
/// <para>
/// The same classification powers <c>trulic fix</c> and the LSP "Convert to
/// precondition check" code action through <see cref="Collect"/>: each
/// auto-applicable finding carries a <see cref="PreconditionRewrite"/> the
/// rewriter applies mechanically.
/// </para>
/// </summary>
public static class IfRejectPreconditionAnalyzer
{
    /// <summary>A diagnostic plus, when the shape is mechanically rewritable, the rewrite that produces it.</summary>
    public sealed record Finding(Diagnostic Diagnostic, PreconditionRewrite? Rewrite);

    /// <summary>Runs the analyzer over a module and returns just the diagnostics (pipeline entry point).</summary>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyList<ModuleDecl>? scopeModules = null) =>
        Collect(module, scopeModules).Select(f => f.Diagnostic).ToList();

    /// <summary>
    /// Classifies every rewritable / advisory <c>if</c>-reject guard in the
    /// module. Auto-applicable findings carry a non-null
    /// <see cref="Finding.Rewrite"/>.
    /// </summary>
    public static IReadOnlyList<Finding> Collect(ModuleDecl module, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        var scope = (scopeModules ?? []).Where(other => other.Name != module.Name).Append(module).ToList();
        return CollectProject(scope, SemanticAnalyzer.AnalyzeWithoutPreconditionAdvice(scope).ModuleDiagnostics,
            config: null, onlyModule: module)[module.Name].ToList();
    }

    private sealed record Candidate(Finding Finding, PreconditionRewrite? ProposedCheck);

    internal static ILookup<string, Finding> CollectProject(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<ModuleDiagnostic> diagnostics,
        TrulicProjectConfig? config, ModuleDecl? onlyModule = null)
    {
        var enabled = new HashSet<string>();
        foreach (var code in new[] { DiagnosticCodes.IfRejectShouldBePrecondition,
                     DiagnosticCodes.LetBoundIfRejectShouldBePrecondition, DiagnosticCodes.CompoundIfRejectShouldBePrecondition,
                     DiagnosticCodes.IfRejectChainShouldBePreconditions })
            if (config is null || TrulicProjectConfigLoader.TryApplyOverride(
                    new Diagnostic(code, "", DiagnosticSeverity.Info, new SourceLocation(1, 1)), config, out _))
                enabled.Add(code);

        var groups = new List<(ModuleDecl Module, List<Candidate> Candidates)>();
        var errors = ErrorsByModule(diagnostics);
        if (enabled.Count > 0)
            foreach (var module in modules)
            {
                if (onlyModule is not null && !ReferenceEquals(module, onlyModule))
                    continue;
                var analysis = new System.Lazy<ModuleAnalysis>(() => ModuleAnalysis.Build(module, modules));
                var conversions = new System.Lazy<TemporalRejectionSites.Sites>(
                () => TemporalRejectionSites.Collect(module, analysis.Value));
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
                {
                    if (func.Body is not { } body) continue;
                    var candidates = new List<Candidate>();
                    AnalyzeBody(func, body, analysis, errors[module.Name], candidates);
                    candidates.RemoveAll(candidate => !enabled.Contains(candidate.Finding.Diagnostic.Code));
                    if (candidates.Count > 0)
                        groups.Add((module, candidates));
                }
            }

        var checksByModule = groups.ToLookup(group => group.Module,
            group => group.Candidates, RejectionSites.ReferenceComparer<ModuleDecl>.Instance);
        var batch = modules.Select(module => Apply(module, checksByModule[module]
            .SelectMany(candidates => candidates))).ToArray();
        var batchErrors = AnalyzeChanges(batch);
        var findings = new List<(string Module, Finding Finding)>();
        foreach (var (module, candidates) in groups)
        {
            // A refused check can affect other checks in the same function.
            if (candidates.Count > 1 && candidates.Any(candidate => Refused(candidate, batchErrors[module.Name])))
            {
                var prefix = new List<Candidate>();
                foreach (var candidate in candidates)
                {
                    prefix.Add(candidate);
                    if (candidate.ProposedCheck is not null)
                    {
                        var proposal = modules.Select(other => ReferenceEquals(other, module) ? Apply(module, prefix) : other).ToArray();
                        var proposedErrors = AnalyzeChanges(proposal)[module.Name];
                        if (prefix.Any(held => Refused(held, proposedErrors)))
                            break;
                    }
                    findings.Add((module.Name, candidate.Finding));
                }
                continue;
            }
            foreach (var candidate in candidates)
            {
                if (Refused(candidate, batchErrors[module.Name])) break;
                findings.Add((module.Name, candidate.Finding));
            }
        }
        return findings.ToLookup(finding => finding.Module, finding => finding.Finding);

        ILookup<string?, Diagnostic> AnalyzeChanges(IReadOnlyList<ModuleDecl> proposal)
        {
            if (proposal.Where((module, index) => !ReferenceEquals(module, modules[index])).Any())
                return ErrorsByModule(SemanticAnalyzer.AnalyzeWithoutPreconditionAdvice(
                    proposal, config is null ? null : config with { ModuleNames = null }).ModuleDiagnostics);
            return ErrorsByModule([]);
        }
    }

    private static ModuleDecl Apply(ModuleDecl module, IEnumerable<Candidate> candidates)
    {
        var rewrites = candidates.Select(candidate => candidate.ProposedCheck).OfType<PreconditionRewrite>().ToList();
        return rewrites.Count == 0 ? module : IfRejectRewriter.ApplyAll(module, rewrites);
    }

    private static ILookup<string?, Diagnostic> ErrorsByModule(IReadOnlyList<ModuleDiagnostic> diagnostics) =>
        diagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error)
            .ToLookup(d => d.ModuleName, d => d.Diagnostic);

    private static bool Refused(Candidate candidate, IEnumerable<Diagnostic> errors) =>
        candidate.ProposedCheck is { } rewrite && Refused(errors, rewrite.StatementsToRemove);

    private static bool Refused(IEnumerable<Diagnostic> errors, IReadOnlyList<AstNode> changed, AstNode? inlinedHead = null) =>
        errors.Any(d => !(inlinedHead?.Location == d.Location && d.Code == DiagnosticCodes.ClosedRejectionSetViolation)
            && changed.Any(node => RejectionHeads.ContainsLocation(node, d.Location)));

    private static void AnalyzeBody(
        FunctionDecl func, Block body, System.Lazy<ModuleAnalysis> analysis,
        System.Lazy<TemporalRejectionSites.Sites> conversions,
        IEnumerable<Diagnostic> errors, List<Candidate> findings)
    {
        var paramNames = new HashSet<string>(func.Params.Select(p => p.Name), System.StringComparer.Ordinal);
        var statements = body.Statements;

        var i = 0;
        while (i < statements.Count)
        {
            // A guard unit is an optional run of `let`s feeding the guard, then a
            // single-`reject` `if`. Gather the leading lets first.
            var lets = new List<LetStatement>();
            var j = i;
            while (j < statements.Count && statements[j] is LetStatement let)
            {
                lets.Add(let);
                j++;
            }

            if (j >= statements.Count || statements[j] is not IfStatement ifs)
                return; // first non-guard statement: the precondition prefix ends.

            // Statements after the guard (its reject body excluded) — used to
            // decide whether a leading `let` is hoistable (used only by the guard).
            var below = statements.Skip(j + 1).Cast<AstNode>().ToList();
            if (body.TrailingExpr is not null)
                below.Add(body.TrailingExpr);

            var classified = Classify(func, paramNames, lets, ifs, below, analysis, conversions, errors);
            if (classified is null)
                return; // not a clean guard: stop — the rest is body logic.

            findings.Add(classified);
            i = j + 1; // continue scanning for further stacked guards.
        }
    }

    private static Candidate? Classify(
        FunctionDecl func,
        HashSet<string> paramNames,
        IReadOnlyList<LetStatement> lets,
        IfStatement ifs,
        IReadOnlyList<AstNode> below,
        System.Lazy<ModuleAnalysis> analysis, System.Lazy<TemporalRejectionSites.Sites> conversions,
        IEnumerable<Diagnostic> errors)
    {
        // The guard body must be exactly one `reject` and nothing else. A mixed
        // body (`{ log; reject E; }`) is not a pure guard. An else branch makes
        // it a chain.
        if (!TrySingleReject(ifs.ThenBlock, out var reject))
            return null;
        if (lets.Any(let => let.TypeAnnotation is not null || !CanMoveInitializer(let.Value, analysis.Value)))
            return null;

        bool CanUseCondition(AstNode condition) =>
            (condition is not CallExpr call || !CannotMoveCallToCheck(call, analysis.Value, conversions))
            && AstWalk.EvaluatedChildren(condition).All(CanUseCondition);

        if (!CanUseCondition(ifs.Condition))
            return null;

        bool AllBranchesReject(IfStatement branch)
        {
            if (!TrySingleReject(branch.ThenBlock, out _) || !CanUseCondition(branch.Condition))
                return false;
            if (branch.ElseBlock is null)
                return true;
            if (branch.ElseBlock is { TrailingExpr: null, Statements: [IfStatement nested] })
                return AllBranchesReject(nested);
            return TrySingleReject(branch.ElseBlock, out _);
        }

        var conditionRoots = new HashSet<string>(CollectIdentifiers(ifs.Condition), System.StringComparer.Ordinal);
        var letNames = new HashSet<string>(lets.Select(l => l.Name), System.StringComparer.Ordinal);

        // Every root must resolve to a parameter or one of the leading lets.
        // Anything else means the condition reads state we cannot see (a capability,
        // a local from further up) — leave it alone.
        foreach (var root in conditionRoots)
        {
            if (!paramNames.Contains(root) && !letNames.Contains(root))
                return null;
        }
        // A capability that heads a dotted name (`CauseId.Text`) is a read too.
        if (func.Capabilities.Count > 0
            && Binding.CapabilityReads.Under(ifs.Condition, func.Capabilities, analysis.Value).Any())
            return null;

        // Leading lets are only hoistable when the guard is their sole consumer:
        // each must be read by the guard (condition or reject error) and by
        // nothing below it — otherwise inlining it would either be pointless or
        // leave a dangling reference in the body.
        var guardRoots = new HashSet<string>(conditionRoots, System.StringComparer.Ordinal);
        guardRoots.UnionWith(CollectIdentifiers(reject.Error));
        // Identifiers read after the guard, gathered once: a leading `let` is only
        // hoistable when nothing below references it (else inlining strands the
        // body). Precomputed so the per-let check below is O(1), not a re-walk.
        var belowIdentifiers = new HashSet<string>(below.SelectMany(CollectIdentifiers), System.StringComparer.Ordinal);
        var inlinedLets = new List<LetStatement>();
        foreach (var let in lets)
        {
            var usedByGuard = guardRoots.Contains(let.Name);
            var usedBelow = belowIdentifiers.Contains(let.Name);
            if (!usedByGuard || usedBelow)
                return null; // a let that does real body work — not a precondition.
            inlinedLets.Add(let);
        }
        var toRemove = inlinedLets.Cast<AstNode>().Append(ifs).ToList();
        var inlinedHead = ifs.ElseBlock is null && reject.Error is IdentifierExpr id && letNames.Contains(id.Name)
            ? reject.Error : null;
        if (Refused(errors, toRemove, inlinedHead))
            return null;

        // An `if`/`else` (chain) is advisory only: ordering and shared
        // sub-conditions make the sequence-of-checks rewrite a judgement call.
        if (ifs.ElseBlock is not null)
        {
            if (!AllBranchesReject(ifs))
                return null;
            return new Candidate(Advisory(
                DiagnosticCodes.IfRejectChainShouldBePreconditions,
                "this `if`/`else if` reject chain can be expressed as a sequence of `check` preconditions",
                ifs.Location), null);
        }

        // Build the inlining substitution. Duplicate `let` names (shadowing) would
        // make a single mapping ambiguous — decline rather than inline the wrong
        // binding, the same posture as the dangling-name safety net below.
        var substitution = new Dictionary<string, AstNode>(System.StringComparer.Ordinal);
        foreach (var let in inlinedLets)
        {
            if (substitution.ContainsKey(let.Name))
                return null;
            substitution[let.Name] = let.Value;
        }
        var inlinedCondition = Substitute(ifs.Condition, substitution);
        var inlinedError = Substitute(reject.Error, substitution);
        if (RejectionHeads.RefusesParameterCheckHead(inlinedError, func))
            return null;
        // Safety net: if a consumed `let` name survives substitution (its use
        // sat inside an expression form Substitute does not rewrite), inlining
        // would leave a dangling reference. Decline rather than emit a broken
        // rewrite. (Vacuous when there are no lets — the param-only path.)
        if (inlinedLets.Count > 0)
        {
            var remaining = new HashSet<string>(
                CollectIdentifiers(inlinedCondition).Concat(CollectIdentifiers(inlinedError)),
                System.StringComparer.Ordinal);
            if (inlinedLets.Any(l => remaining.Contains(l.Name)))
                return null;
        }

        var negated = Negate(inlinedCondition);
        var newCheck = new CheckClause(Label: null, negated, inlinedError, Because: null, ifs.Location);
        var rewrite = new PreconditionRewrite(func, ifs, toRemove, newCheck);
        // A conjunction is advisory only: the author may prefer one check per
        // conjunct over a single `check !(a && b)`.
        if (inlinedCondition is BinaryExpr { Operator: "&&" or "||" })
        {
            return new Candidate(Advisory(
                DiagnosticCodes.CompoundIfRejectShouldBePrecondition,
                $"this compound `if`-reject can be expressed as a precondition: `check {RenderCheck(negated, inlinedError)}`",
                ifs.Location), rewrite);
        }

        // Auto-applicable single guard (with or without inlinable lets).
        var checkText = RenderCheck(negated, inlinedError);
        var code = inlinedLets.Count > 0
            ? DiagnosticCodes.LetBoundIfRejectShouldBePrecondition
            : DiagnosticCodes.IfRejectShouldBePrecondition;

        var diagnostic = new Diagnostic(
            code,
            $"this `if`-reject can be expressed as a precondition: `check {checkText}`",
            DiagnosticSeverity.Info,
            ifs.Location)
        {
            Help = "declarative `check` preconditions surface in docs, structured error data (#69), " +
                   "and proof lowering (#201); apply with the 'Convert to precondition check' code action or `trulic fix`",
        };

        return new Candidate(new Finding(diagnostic, rewrite), rewrite);
    }

    // Inlining can delay or duplicate evaluation of a let.
    private static bool CanMoveInitializer(AstNode value, ModuleAnalysis analysis, bool allowCalls = true) =>
        LandingSites.In(value, analysis, includeStoredElements: true).Count == 0
        && CanInlineInitializer(value, analysis, allowCalls);

    private static bool CanInlineInitializer(AstNode value, ModuleAnalysis analysis, bool allowCalls = true) => value switch
    {
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr or NoneExpr => true,
        MemberAccessExpr member => CanInlineInitializer(member.Object, analysis, allowCalls),
        UnaryExpr { Operator: "!" } unary => CanInlineInitializer(unary.Operand, analysis, allowCalls),
        UnaryExpr { Operator: "-", Operand: LiteralExpr } => true,
        BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" } binary =>
            CanInlineInitializer(binary.Left, analysis, allowCalls)
            && CanInlineInitializer(binary.Right, analysis, allowCalls),
        SomeExpr some => CanInlineInitializer(some.Value, analysis, allowCalls),
        IfExpr conditional => CanInlineInitializer(conditional.Condition, analysis, allowCalls)
            && CanInlineInitializer(conditional.ThenBranch, analysis, allowCalls)
            && CanInlineInitializer(conditional.ElseBranch, analysis, allowCalls),
        Block { Statements.Count: 0, TrailingExpr: { } trailing } => CanInlineInitializer(trailing, analysis, allowCalls),
        ConstructExpr construct when analysis.ConstructType(construct.Type) is { } type
            && UncheckedFields(analysis.DeclarationOf(type)?.Declaration) is { } fields
            && construct.Assignments.Count == fields.Count =>
            construct.Assignments.All(field => CanInlineInitializer(field.Value, analysis, allowCalls)),
        CallExpr call when allowCalls => CanInlineCall(call, analysis),
        _ => false,
    };

    private static IReadOnlyList<FieldDecl>? UncheckedFields(AstNode? declaration) => declaration switch
    {
        ShapeDecl { Checks.Count: 0 } shape => shape.Fields,
        EntityDecl { Checks.Count: 0 } entity => entity.Fields,
        _ => null,
    };

    private static bool CanInlineCall(CallExpr call, ModuleAnalysis analysis)
    {
        var (callee, owner) = GuardCallee(call, analysis);
        if (callee is not { Kind: FunctionKind.Pure, Checks.Count: 0, Capabilities.Count: 0,
                Body: { Statements: [ReturnStatement returns], TrailingExpr: null } }
            || ExternContracts.GetEffectiveRejects(callee) is not null
            || analysis.CallEmits(call.Target)
            || call.Arguments.Any(argument => !CanInlineInitializer(argument, analysis, allowCalls: false))
            || call.Target is MemberAccessExpr receiver
                && !CanInlineInitializer(receiver.Object, analysis, allowCalls: false))
            return false;
        var ownerAnalysis = owner is not null && owner != analysis.Module.Name && analysis.ModuleNamed(owner) is { } module
            ? ModuleAnalysis.Build(module, analysis.BuiltOver)
            : analysis;
        return CanMoveInitializer(returns.Value, ownerAnalysis, allowCalls: false);
    }

    private static bool CannotMoveCallToCheck(CallExpr call, ModuleAnalysis analysis,
        System.Lazy<TemporalRejectionSites.Sites> conversions)
    {
        if (conversions.Value.ByNode.ContainsKey(call) || analysis.CallEmits(call.Target))
            return true;
        var (callee, _) = GuardCallee(call, analysis);
        return callee is not null && (ExternContracts.GetEffectiveRejects(callee) is not null
            || analysis.Typed.SymbolOf(call.Target) is not Symbol.Declaration
                && analysis.CallEmits(new IdentifierExpr(callee.Name, call.Location)));
    }

    private static (FunctionDecl? Function, string? Owner) GuardCallee(CallExpr call, ModuleAnalysis analysis)
    {
        if (analysis.Typed.SymbolOf(call.Target) is Symbol.Declaration declaration)
            return (analysis.ModuleNamed(declaration.Module)?.Declarations.OfType<FunctionDecl>()
                .FirstOrDefault(function => function.Name == declaration.Name), declaration.Module);

        var receiverName = call.Target switch
        {
            MemberAccessExpr member => member.MemberName,
            QualifiedIdentifierExpr { Parts.Count: > 1 } path
                when analysis.Typed.SymbolOf(path) is Symbol.Member => path.Parts[^1],
            _ => null,
        };
        if (receiverName is null || IntrinsicMemberCalls.IsReserved(receiverName) || !analysis.TakesAReceiver(receiverName))
            return (null, null);
        if (analysis.FunctionsByName.TryGetValue(receiverName, out var function))
            return (function, analysis.Module.Name);
        var symbols = PreRewriteCache.BuildSymbolTable(analysis.Module, analysis.ModuleLookup);
        return (RejectionSites.ResolveCallee(null, receiverName, symbols, analysis.FunctionsByName, out var owner), owner);
    }

    private static Finding Advisory(string code, string message, SourceLocation location) =>
        new(new Diagnostic(
                code,
                message,
                DiagnosticSeverity.Info,
                location)
        {
            Help = "declarative `check` preconditions surface in docs, structured error data (#69), and proof lowering (#201)",
        },
        Rewrite: null);

    /// <summary>The <c>check &lt;cond&gt; rejects &lt;error&gt;</c> one-liner (no trailing newline).</summary>
    private static string RenderCheck(AstNode condition, AstNode error) =>
        $"{Formatter.FormatExpression(condition)} rejects {Formatter.FormatExpression(error)}";

    /// <summary>A block holding exactly one <c>reject</c> statement and nothing else.</summary>
    private static bool TrySingleReject(Block block, out RejectStatement reject)
    {
        if (block.TrailingExpr is null &&
            block.Statements.Count == 1 &&
            block.Statements[0] is RejectStatement r)
        {
            reject = r;
            return true;
        }
        reject = null!;
        return false;
    }

    // -------------------------------------------------------------------------
    // Condition negation
    // -------------------------------------------------------------------------

    /// <summary>
    /// Negates a guard condition for its <c>check</c> form, flipping comparisons
    /// (<c>&gt;= 10</c> → <c>&lt; 10</c>) and cancelling a leading <c>!</c> so the
    /// rewrite reads naturally; anything else is wrapped in <c>!(...)</c>.
    /// </summary>
    private static AstNode Negate(AstNode condition) => condition switch
    {
        BinaryExpr b when Flip(b.Operator) is { } flipped =>
            b with { Operator = flipped },
        UnaryExpr { Operator: "!" } u => u.Operand,
        _ => new UnaryExpr("!", condition, condition.Location),
    };

    private static string? Flip(string op) => op switch
    {
        ">=" => "<",
        ">" => "<=",
        "<" => ">=",
        "<=" => ">",
        "==" => "!=",
        "!=" => "==",
        _ => null,
    };

    // -------------------------------------------------------------------------
    // Let inlining
    // -------------------------------------------------------------------------

    /// <summary>Returns <paramref name="node"/> with every <c>IdentifierExpr</c> whose name is a key replaced by the bound value.</summary>
    private static AstNode Substitute(AstNode node, IReadOnlyDictionary<string, AstNode> bindings)
    {
        if (bindings.Count == 0)
            return node;

        switch (node)
        {
            case IdentifierExpr id when bindings.TryGetValue(id.Name, out var value):
                return value;
            case BinaryExpr b:
                return b with { Left = Substitute(b.Left, bindings), Right = Substitute(b.Right, bindings) };
            case UnaryExpr u:
                return u with { Operand = Substitute(u.Operand, bindings) };
            case MemberAccessExpr m:
                return m with { Object = Substitute(m.Object, bindings) };
            case IndexExpr ix:
                return ix with { Collection = Substitute(ix.Collection, bindings), Index = Substitute(ix.Index, bindings) };
            case CallExpr c:
                return c with
                {
                    Target = Substitute(c.Target, bindings),
                    Arguments = c.Arguments.Select(a => Substitute(a, bindings)).ToList(),
                };
            case RoundedExpr rounded:
                return rounded with { Operand = Substitute(rounded.Operand, bindings) };
            case SomeExpr some:
                return some with { Value = Substitute(some.Value, bindings) };
            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => Substitute(e, bindings)).ToList() };
            case WithExpr w:
                return w with
                {
                    Base = Substitute(w.Base, bindings),
                    Assignments = w.Assignments.Select(a => Substitute(a, bindings)).ToList(),
                };
            case ConstructExpr ce:
                return ce with
                {
                    Assignments = ce.Assignments.Select(a => (FieldAssignment)Substitute(a, bindings)).ToList(),
                };
            case FieldAssignment fa:
                return fa with { Value = Substitute(fa.Value, bindings) };
            default:
                return node;
        }
    }

    // -------------------------------------------------------------------------
    // Identifier collection (reflection over AST children, cached per type)
    // -------------------------------------------------------------------------

    /// <summary>All <c>IdentifierExpr</c> names (value roots) reachable from a node.</summary>
    private static IEnumerable<string> CollectIdentifiers(AstNode node)
    {
        if (node is IdentifierExpr id)
            yield return id.Name;

        foreach (var child in ChildNodes(node))
            foreach (var name in CollectIdentifiers(child))
                yield return name;
    }

    private static readonly Dictionary<System.Type, PropertyInfo[]> ChildProps = new();

    private static IEnumerable<AstNode> ChildNodes(AstNode node)
    {
        PropertyInfo[] props;
        lock (ChildProps)
        {
            if (!ChildProps.TryGetValue(node.GetType(), out props!))
            {
                props = node.GetType()
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => typeof(AstNode).IsAssignableFrom(p.PropertyType) ||
                                typeof(IEnumerable<AstNode>).IsAssignableFrom(p.PropertyType))
                    .ToArray();
                ChildProps[node.GetType()] = props;
            }
        }

        foreach (var p in props)
        {
            var value = p.GetValue(node);
            if (value is AstNode child)
            {
                yield return child;
            }
            else if (value is IEnumerable<AstNode> children)
            {
                foreach (var c in children)
                    yield return c;
            }
        }
    }
}

/// <summary>
/// A mechanically-applicable <c>if</c>-reject → <c>check</c> rewrite: remove the
/// guard (and any leading <c>let</c>s it consumes) from the function body and
/// add <see cref="NewCheck"/> to the function's check clauses. Produced by
/// <see cref="IfRejectPreconditionAnalyzer.Collect"/>, applied by the CLI
/// <c>fix</c> command and the LSP code action.
/// </summary>
public sealed record PreconditionRewrite(
    FunctionDecl Function,
    IfStatement Guard,
    IReadOnlyList<AstNode> StatementsToRemove,
    CheckClause NewCheck);
