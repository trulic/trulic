using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Analysis;

public static class IfRejectPreconditionAnalyzer
{
    public sealed record Finding(Diagnostic Diagnostic, PreconditionRewrite? Rewrite);

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyList<ModuleDecl>? scopeModules = null) =>
        Collect(module, scopeModules).Select(f => f.Diagnostic).ToList();

    public static IReadOnlyList<Finding> Collect(ModuleDecl module, IReadOnlyList<ModuleDecl>? scopeModules = null)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (scopeModules?.Count(other => other.Name == module.Name) > 1)
            return [];
        var scope = (scopeModules ?? []).Where(other => other.Name != module.Name).Append(module).ToArray();
        var source = SemanticAnalyzer.AnalyzeWithoutPreconditionAdvice(scope);
        var analyses = source.Analyses!;
        return CollectFile(module, analyses.For(analyses.Modules[^1]), analyses,
            source.ModuleDiagnostics.Where(report => report.ModuleName == module.Name
                && report.Diagnostic.Severity == DiagnosticSeverity.Error).Select(report => report.Diagnostic).ToList());
    }

    internal static IReadOnlyList<Finding> CollectFile(
        ModuleDecl module, ModuleAnalysis analysis, ModuleAnalysisSet analyses, IReadOnlyList<Diagnostic> errors)
    {
        var findings = new List<Finding>();
        var conversions = new System.Lazy<TemporalRejectionSites.Sites>(
            () => TemporalRejectionSites.Collect(analysis.Module, analysis));
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            if (function.Body is not { } body || ExternContracts.GetEffectiveRejects(function) is null
                || !analysis.FunctionsByName.TryGetValue(function.Name, out var bound)
                || bound.Location != function.Location || bound.Body is not { } boundBody
                || boundBody.Statements.Count != body.Statements.Count)
                continue;
            AnalyzeBody(function, bound, body, boundBody, analysis, analyses, conversions, errors, findings);
        }
        return findings;
    }

    private static bool Refused(IReadOnlyList<Diagnostic> errors, IReadOnlyList<AstNode> changed, AstNode? inlinedHead) =>
        errors.Any(d => !(inlinedHead?.Location == d.Location && d.Code == DiagnosticCodes.ClosedRejectionSetViolation)
            && changed.Any(node => RejectionHeads.ContainsLocation(node, d.Location)));

    private static void AnalyzeBody(
        FunctionDecl func, FunctionDecl bound, Block body, Block boundBody,
        ModuleAnalysis analysis, ModuleAnalysisSet analyses,
        System.Lazy<TemporalRejectionSites.Sites> conversions,
        IReadOnlyList<Diagnostic> errors, List<Finding> findings)
    {
        var paramNames = new HashSet<string>(func.Params.Select(p => p.Name), System.StringComparer.Ordinal);
        var statements = body.Statements;

        var i = 0;
        while (i < statements.Count)
        {
            var lets = new List<LetStatement>();
            var boundLets = new List<LetStatement>();
            var j = i;
            while (j < statements.Count && statements[j] is LetStatement let)
            {
                if (boundBody.Statements[j] is not LetStatement boundLet || boundLet.Location != let.Location)
                    return;
                lets.Add(let);
                boundLets.Add(boundLet);
                j++;
            }

            if (j >= statements.Count || statements[j] is not IfStatement ifs
                || boundBody.Statements[j] is not IfStatement boundIf || boundIf.Location != ifs.Location)
                return; // first non-guard statement: the precondition prefix ends.

            var below = statements.Skip(j + 1).Cast<AstNode>().ToList();
            if (body.TrailingExpr is not null)
                below.Add(body.TrailingExpr);

            var classified = Classify(func, bound, paramNames, lets, boundLets, ifs, boundIf, below,
                analysis, analyses, conversions, errors);
            if (classified is null)
                return; // not a clean guard: stop — the rest is body logic.

            findings.Add(classified);
            i = j + 1; // continue scanning for further stacked guards.
        }
    }

    private static Finding? Classify(
        FunctionDecl func, FunctionDecl bound,
        HashSet<string> paramNames,
        List<LetStatement> lets, IReadOnlyList<LetStatement> boundLets,
        IfStatement ifs, IfStatement boundIf,
        IReadOnlyList<AstNode> below,
        ModuleAnalysis analysis, ModuleAnalysisSet analyses,
        System.Lazy<TemporalRejectionSites.Sites> conversions, IReadOnlyList<Diagnostic> errors)
    {
        if (!TrySingleReject(ifs.ThenBlock, out var reject)
            || !TrySingleReject(boundIf.ThenBlock, out var boundReject))
            return null;
        if (boundLets.Any(let => let.TypeAnnotation is not null || !CanMoveInitializer(let.Value, analysis, analyses)))
            return null;

        bool CanUseCondition(AstNode condition) =>
            (condition is not CallExpr call || !CannotMoveCallToCheck(call, analysis, conversions))
            && AstWalk.EvaluatedChildren(condition).All(CanUseCondition);

        if (!CanUseCondition(boundIf.Condition))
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

        foreach (var root in conditionRoots)
        {
            if (!paramNames.Contains(root) && !letNames.Contains(root))
                return null;
        }
        // A capability that heads a dotted name (`CauseId.Text`) is a read too.
        if (func.Capabilities.Count > 0
            && Binding.CapabilityReads.Under(boundIf.Condition, func.Capabilities, analysis).Any())
            return null;

        var guardRoots = new HashSet<string>(conditionRoots, System.StringComparer.Ordinal);
        guardRoots.UnionWith(CollectIdentifiers(reject.Error));
        var belowIdentifiers = new HashSet<string>(below.SelectMany(CollectIdentifiers), System.StringComparer.Ordinal);
        foreach (var let in lets)
        {
            var usedByGuard = guardRoots.Contains(let.Name);
            var usedBelow = belowIdentifiers.Contains(let.Name);
            if (!usedByGuard || usedBelow)
                return null; // a let that does real body work — not a precondition.
        }
        var toRemove = lets.Cast<AstNode>().Append(ifs).ToList();
        if (ifs.ElseBlock is not null)
        {
            if (Refused(errors, toRemove, null) || !AllBranchesReject(boundIf))
                return null;
            return Advisory(
                DiagnosticCodes.IfRejectChainShouldBePreconditions,
                "this `if`/`else if` reject chain can be expressed as a sequence of `check` preconditions",
                ifs.Location);
        }

        var substitution = new Dictionary<string, AstNode>(System.StringComparer.Ordinal);
        foreach (var let in lets)
        {
            if (substitution.ContainsKey(let.Name))
                return null;
            substitution[let.Name] = let.Value;
        }
        var inlinedCondition = Substitute(ifs.Condition, substitution);
        var inlinedError = Substitute(reject.Error, substitution);
        var initializer = boundReject.Error is IdentifierExpr id
            ? boundLets.FirstOrDefault(let => let.Name == id.Name) : null;
        if (!RejectionHeads.FitsCheckHead(initializer?.Value ?? boundReject.Error, bound, analysis)
            || Refused(errors, toRemove, initializer is null ? null : reject.Error))
            return null;
        if (lets.Count > 0)
        {
            var remaining = new HashSet<string>(
                CollectIdentifiers(inlinedCondition).Concat(CollectIdentifiers(inlinedError)),
                System.StringComparer.Ordinal);
            if (lets.Any(l => remaining.Contains(l.Name)))
                return null;
        }

        var negated = Negate(inlinedCondition);
        if (inlinedCondition is BinaryExpr { Operator: "&&" or "||" })
        {
            return Advisory(
                DiagnosticCodes.CompoundIfRejectShouldBePrecondition,
                $"this compound `if`-reject can be expressed as a precondition: `check {RenderCheck(negated, inlinedError)}`",
                ifs.Location);
        }

        var newCheck = new CheckClause(Label: null, negated, inlinedError, Because: null, ifs.Location);
        var rewrite = new PreconditionRewrite(func, ifs, toRemove, newCheck);
        var checkText = RenderCheck(negated, inlinedError);
        var code = lets.Count > 0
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

        return new Finding(diagnostic, rewrite);
    }

    // Inlining can delay or duplicate evaluation of a let.
    private static bool CanMoveInitializer(AstNode value, ModuleAnalysis analysis,
        ModuleAnalysisSet analyses, bool allowCalls = true) =>
        LandingSites.In(value, analysis, includeStoredElements: true).Count == 0
        && CanInlineInitializer(value, analysis, analyses, allowCalls);

    private static bool CanInlineInitializer(AstNode value, ModuleAnalysis analysis,
        ModuleAnalysisSet analyses, bool allowCalls = true) => value switch
    {
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr or NoneExpr => true,
        MemberAccessExpr member => CanInlineInitializer(member.Object, analysis, analyses, allowCalls),
        UnaryExpr { Operator: "!" } unary => CanInlineInitializer(unary.Operand, analysis, analyses, allowCalls),
        UnaryExpr { Operator: "-", Operand: LiteralExpr } => true,
        BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" } binary =>
            CanInlineInitializer(binary.Left, analysis, analyses, allowCalls)
            && CanInlineInitializer(binary.Right, analysis, analyses, allowCalls),
        SomeExpr some => CanInlineInitializer(some.Value, analysis, analyses, allowCalls),
        IfExpr conditional => CanInlineInitializer(conditional.Condition, analysis, analyses, allowCalls)
            && CanInlineInitializer(conditional.ThenBranch, analysis, analyses, allowCalls)
            && CanInlineInitializer(conditional.ElseBranch, analysis, analyses, allowCalls),
        Block { Statements.Count: 0, TrailingExpr: { } trailing } => CanInlineInitializer(trailing, analysis, analyses, allowCalls),
        ConstructExpr construct when analysis.ConstructType(construct.Type) is { } type
            && UncheckedFields(analysis.DeclarationOf(type)?.Declaration) is { } fields
            && construct.Assignments.Count == fields.Count =>
            construct.Assignments.All(field => CanInlineInitializer(field.Value, analysis, analyses, allowCalls)),
        CallExpr call when allowCalls => CanInlineCall(call, analysis, analyses),
        _ => false,
    };

    private static IReadOnlyList<FieldDecl>? UncheckedFields(AstNode? declaration) => declaration switch
    {
        ShapeDecl { Checks.Count: 0 } shape => shape.Fields,
        EntityDecl { Checks.Count: 0 } entity => entity.Fields,
        _ => null,
    };

    private static bool CanInlineCall(CallExpr call, ModuleAnalysis analysis, ModuleAnalysisSet analyses)
    {
        var (callee, owner) = GuardCallee(call, analysis);
        if (callee is not { Kind: FunctionKind.Pure, Checks.Count: 0, Capabilities.Count: 0,
                Body: { Statements: [ReturnStatement returns], TrailingExpr: null } }
            || ExternContracts.GetEffectiveRejects(callee) is not null
            || analysis.CallEmits(call.Target)
            || call.Arguments.Any(argument => !CanInlineInitializer(argument, analysis, analyses, allowCalls: false))
            || call.Target is MemberAccessExpr receiver
                && !CanInlineInitializer(receiver.Object, analysis, analyses, allowCalls: false))
            return false;
        var ownerAnalysis = owner is not null && owner != analysis.Module.Name && analysis.ModuleNamed(owner) is { } module
            ? analyses.For(module)
            : analysis;
        return CanMoveInitializer(returns.Value, ownerAnalysis, analyses, allowCalls: false);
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

    private static string RenderCheck(AstNode condition, AstNode error) =>
        $"{Formatter.FormatExpression(condition)} rejects {Formatter.FormatExpression(error)}";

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

public sealed record PreconditionRewrite(
    FunctionDecl Function,
    IfStatement Guard,
    IReadOnlyList<AstNode> StatementsToRemove,
    CheckClause NewCheck);
