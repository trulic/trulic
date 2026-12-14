using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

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
        return CollectFile(source.Bound![^1], analyses,
            source.ModuleDiagnostics.Where(report => report.ModuleName == module.Name
                && report.Diagnostic.Severity == DiagnosticSeverity.Error).Select(report => report.Diagnostic).ToList());
    }

    internal static IReadOnlyList<Finding> CollectFile(
        ModuleDecl module, ModuleAnalysis analysis, ModuleAnalysisSet analyses, IReadOnlyList<Diagnostic> errors) =>
        CollectFile(HirBinder.BindOver(module, analysis), analyses, errors);

    internal static IReadOnlyList<Finding> CollectFile(
        BoundModule hir, ModuleAnalysisSet analyses, IReadOnlyList<Diagnostic> moduleErrors)
    {
        var findings = new List<Finding>();
        var analysis = hir.Analysis;
        var conversions = new System.Lazy<TemporalRejectionSites.Sites>(
            () => TemporalRejectionSites.Collect(analysis.Module, analysis));
        foreach (var function in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            if (function.Body is not { } body || function.EffectiveRejects is null
                || !analysis.FunctionsByName.TryGetValue(function.Name, out var bound)
                || bound.Location != function.Location || bound.Body is not { } boundBody
                || boundBody.Statements.Count != body.Statements.Length)
                continue;
            AnalyzeBody(function, body, hir, analyses, conversions, moduleErrors, findings);
        }
        return findings;
    }

    private static bool Refused(IReadOnlyList<Diagnostic> errors, List<AstNode> changed, AstNode? inlinedHead) =>
        errors.Any(d => !(inlinedHead?.Location == d.Location && d.Code == DiagnosticCodes.ClosedRejectionSetViolation)
            && changed.Any(node => RejectionHeads.ContainsLocation(node, d.Location)));

    private static void AnalyzeBody(
        BoundFunctionDecl func, BoundBlock body,
        BoundModule hir, ModuleAnalysisSet analyses,
        System.Lazy<TemporalRejectionSites.Sites> conversions,
        IReadOnlyList<Diagnostic> errors, List<Finding> findings)
    {
        var paramNames = new HashSet<string>(func.Parameters.Select(p => p.Name), System.StringComparer.Ordinal);
        var statements = body.Statements;

        var i = 0;
        while (i < statements.Length)
        {
            var lets = new List<BoundLet>();
            var j = i;
            while (j < statements.Length && statements[j] is BoundLet let)
            {
                lets.Add(let);
                j++;
            }

            if (j >= statements.Length || statements[j] is not BoundIf ifs)
                return; // first non-guard statement: the precondition prefix ends.

            var below = new List<BoundNode>();
            for (var k = j + 1; k < statements.Length; k++)
                below.Add(statements[k]);
            if (body.Result is not null)
                below.Add(body.Result);

            var classified = Classify(func, paramNames, lets, ifs, below,
                hir, analyses, conversions, errors);
            if (classified is null)
                return; // not a clean guard: stop — the rest is body logic.

            findings.Add(classified);
            i = j + 1; // continue scanning for further stacked guards.
        }
    }

    private static Finding? Classify(
        BoundFunctionDecl func,
        HashSet<string> paramNames,
        List<BoundLet> lets,
        BoundIf ifs,
        List<BoundNode> below,
        BoundModule hir, ModuleAnalysisSet analyses,
        System.Lazy<TemporalRejectionSites.Sites> conversions, IReadOnlyList<Diagnostic> errors)
    {
        if (!TrySingleReject(ifs.Then, out var reject))
            return null;
        if (lets.Any(let => let.Annotation is not null || !CanMoveInitializer(let.Value, hir, analyses)))
            return null;

        bool CanUseCondition(BoundNode condition) =>
            (condition is not BoundCall call || !CannotMoveCallToCheck(call, hir, conversions))
            && HirWalk.EvaluatedChildren(condition).All(CanUseCondition);

        if (!CanUseCondition(ifs.Condition))
            return null;

        bool AllBranchesReject(BoundIf branch)
        {
            if (!TrySingleReject(branch.Then, out _) || !CanUseCondition(branch.Condition))
                return false;
            if (branch.Else is null)
                return true;
            if (branch.Else is { Result: null, Statements: [BoundIf nested] })
                return AllBranchesReject(nested);
            return TrySingleReject(branch.Else, out _);
        }

        var conditionRoots = new HashSet<string>(
            CollectIdentifiers(ifs.Condition).Concat(ReceiverFunctions(ifs.Condition)),
            System.StringComparer.Ordinal);
        var letNames = new HashSet<string>(lets.Select(l => l.Name), System.StringComparer.Ordinal);

        foreach (var root in conditionRoots)
        {
            if (!paramNames.Contains(root) && !letNames.Contains(root))
                return null;
        }
        // A capability that heads a dotted name (`CauseId.Text`) is a read too.
        if (!func.Capabilities.IsEmpty && ReadsCapability(ifs.Condition, func.Capabilities))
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
        var toRemove = lets.Select(let => let.Syntax).Append(ifs.Syntax).ToList();
        if (ifs.Else is not null)
        {
            if (Refused(errors, toRemove, null) || !AllBranchesReject(ifs))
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
            substitution[let.Name] = let.Value.Syntax;
        }
        var inlinedCondition = Substitute(ifs.Condition.Syntax, substitution);
        var inlinedError = Substitute(reject.Error.Syntax, substitution);
        var unwrappedReject = HirBinder.Unwrap(reject.Error);
        var initializer = unwrappedReject is BoundLocalReference local
            ? lets.FirstOrDefault(let => let.Name == local.Name)
            : unwrappedReject.WrittenName is { } name
                ? lets.FirstOrDefault(let => let.Name == name)
                : null;
        if (!RejectionHeads.FitsCheckHead(initializer?.Value ?? reject.Error, func, hir.Analysis)
            || Refused(errors, toRemove, initializer is null ? null : reject.Error.Syntax))
            return null;
        if (lets.Count > 0)
        {
            var unbound = new UnboundHir(null);
            var remaining = new HashSet<string>(
                CollectIdentifiers(unbound.Expression(inlinedCondition))
                    .Concat(CollectIdentifiers(unbound.Expression(inlinedError))),
                System.StringComparer.Ordinal);
            if (lets.Any(l => remaining.Contains(l.Name)))
                return null;
        }

        var negated = Negate(inlinedCondition);
        var syntaxMap = hir.Syntax.SyntaxTree?.AstMap;
        if (inlinedCondition is BinaryExpr { Operator: "&&" or "||" })
        {
            return Advisory(
                DiagnosticCodes.CompoundIfRejectShouldBePrecondition,
                $"this compound `if`-reject can be expressed as a precondition: `check {RenderCheck(negated, inlinedError, syntaxMap)}`",
                ifs.Location);
        }

        var newCheck = new CheckClause(Label: null, negated, inlinedError, Because: null, ifs.Location);
        var rewrite = new PreconditionRewrite(func.Written, (IfStatement)ifs.Syntax, toRemove, newCheck);
        var checkText = RenderCheck(negated, inlinedError, syntaxMap);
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
    private static bool CanMoveInitializer(BoundExpr value, BoundModule hir,
        ModuleAnalysisSet analyses, bool allowCalls = true) =>
        LandingSites.In(value.Syntax, hir.Analysis, includeStoredElements: true).Count == 0
        && CanInlineInitializer(value, hir, analyses, allowCalls);

    private static bool CanInlineInitializer(BoundExpr value, BoundModule hir,
        ModuleAnalysisSet analyses, bool allowCalls = true) => HirBinder.Unwrap(value) switch
    {
        BoundLiteral or BoundReference or BoundPath or BoundNone => true,
        BoundMemberAccess member => CanInlineInitializer(member.Object, hir, analyses, allowCalls),
        BoundUnary { Operator: "!" } unary => CanInlineInitializer(unary.Operand, hir, analyses, allowCalls),
        BoundUnary { Operator: "-", Operand: var operand } when HirBinder.Unwrap(operand) is BoundLiteral => true,
        BoundBinary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" } binary =>
            CanInlineInitializer(binary.Left, hir, analyses, allowCalls)
            && CanInlineInitializer(binary.Right, hir, analyses, allowCalls),
        BoundSome some => CanInlineInitializer(some.Value, hir, analyses, allowCalls),
        BoundConditional conditional => CanInlineInitializer(conditional.Condition, hir, analyses, allowCalls)
            && CanInlineInitializer(conditional.Then, hir, analyses, allowCalls)
            && CanInlineInitializer(conditional.Else, hir, analyses, allowCalls),
        BoundBlock { Statements.IsEmpty: true, Result: { } trailing } => CanInlineInitializer(trailing, hir, analyses, allowCalls),
        BoundRecord construct when hir.Analysis.ConstructType(construct.Written.Written) is { } type
            && UncheckedFields(hir.Analysis.DeclarationOf(type)?.Declaration) is { } fields
            && construct.Fields.Length == fields.Count =>
            construct.Fields.All(field => CanInlineInitializer(field.Value, hir, analyses, allowCalls)),
        BoundCall call when allowCalls => CanInlineCall(call, hir, analyses),
        _ => false,
    };

    private static IReadOnlyList<FieldDecl>? UncheckedFields(AstNode? declaration) => declaration switch
    {
        ShapeDecl { Checks.Count: 0 } shape => shape.Fields,
        EntityDecl { Checks.Count: 0 } entity => entity.Fields,
        _ => null,
    };

    private static bool CanInlineCall(BoundCall call, BoundModule hir, ModuleAnalysisSet analyses)
    {
        var analysis = hir.Analysis;
        var (callee, owner) = GuardCallee(call, analysis);
        if (callee is not { Kind: FunctionKind.Pure, Checks.Count: 0, Capabilities.Count: 0,
                Body: { Statements: [ReturnStatement returns], TrailingExpr: null } }
            || ExternContracts.GetEffectiveRejects(callee) is not null
            || (owner is not null && analysis.FunctionEmits(owner, callee.Name))
            || call.Arguments.Any(argument => !CanInlineInitializer(argument, hir, analyses, allowCalls: false))
            || call.Receiver is { } receiver
                && !CanInlineInitializer(receiver, hir, analyses, allowCalls: false)
            || call.Receiver is null && HirBinder.Unwrap(call.Callee) is BoundMemberAccess member
                && !CanInlineInitializer(member.Object, hir, analyses, allowCalls: false))
            return false;
        var ownerModule = owner is not null && owner != analysis.Module.Name && analysis.ModuleNamed(owner) is { } module
            ? HirBinder.BindOver(module, analyses.For(module))
            : hir;
        return ownerModule.Expression(returns.Value) is { } boundReturn
            && CanMoveInitializer(boundReturn, ownerModule, analyses, allowCalls: false);
    }

    private static bool CannotMoveCallToCheck(BoundCall call, BoundModule hir,
        System.Lazy<TemporalRejectionSites.Sites> conversions)
    {
        var analysis = hir.Analysis;
        if (call.Syntax is CallExpr written && conversions.Value.ByNode.ContainsKey(written))
            return true;
        var (callee, owner) = GuardCallee(call, analysis);
        if (callee is not null)
            return ExternContracts.GetEffectiveRejects(callee) is not null
                || (owner is not null && analysis.FunctionEmits(owner, callee.Name));
        return analysis.CallEmits(call.Callee.Syntax);
    }

    private static (FunctionDecl? Function, string? Owner) GuardCallee(BoundCall call, ModuleAnalysis analysis)
    {
        if (call.Target is BoundDeclarationSymbol declaration)
            return (analysis.ModuleNamed(declaration.Module)?.Declarations.OfType<FunctionDecl>()
                .FirstOrDefault(function => function.Name == declaration.Name), declaration.Module);

        var receiverName = HirBinder.Unwrap(call.Callee) switch
        {
            BoundMemberAccess member => member.Member,
            BoundPath { Parts.Length: > 1, Symbol: BoundMemberSymbol } path => path.Parts[path.Parts.Length - 1],
            BoundReference { SelfObject: not null } selfMember => selfMember.Name,
            _ => null,
        };
        if (receiverName is null || IntrinsicMemberCalls.IsReserved(receiverName) || !analysis.TakesAReceiver(receiverName))
            return (null, null);
        if (analysis.FunctionsByName.TryGetValue(receiverName, out var function))
            return (function, analysis.Module.Name);
        var symbols = SymbolTable.ForModule(analysis.Module, analysis.ModuleLookup);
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

    private static string RenderCheck(AstNode condition, AstNode error, AstSyntaxMap? map) =>
        $"{FormatExpr(condition, map)} rejects {FormatExpr(error, map)}";

    private static string FormatExpr(AstNode node, AstSyntaxMap? map) =>
        map is not null && map.NodeOf(node) is { } syntax && !map.IsDesugared(node)
            ? Formatter.FormatExpressionNode(syntax)
            : Formatter.FormatExpression(SpellSubstituted(node, map));

    private static string SpellSubstituted(AstNode node, AstSyntaxMap? map)
    {
        if (map is not null && map.NodeOf(node) is { } syntax && !map.IsDesugared(node))
            return Formatter.FormatExpressionNode(syntax);
        return node switch
        {
            BinaryExpr b => $"({SpellSubstituted(b.Left, map)}) {b.Operator} ({SpellSubstituted(b.Right, map)})",
            UnaryExpr u => $"{u.Operator}({SpellSubstituted(u.Operand, map)})",
            MemberAccessExpr m => $"({SpellSubstituted(m.Object, map)}).{m.MemberName}",
            IndexExpr ix => $"({SpellSubstituted(ix.Collection, map)})[{SpellSubstituted(ix.Index, map)}]",
            CallExpr c => $"({SpellSubstituted(c.Target, map)})({string.Join(", ", c.Arguments.Select(a => SpellSubstituted(a, map)))})",
            RoundedExpr r => $"({SpellSubstituted(r.Operand, map)}) rounded {r.RoundingMode}"
                + (r.Increment is not null
                    ? $" by {SpellSubstituted(r.Increment, map)}"
                    : $" to {r.DecimalPlaces.ToString(CultureInfo.InvariantCulture)}"),
            SomeExpr { NoPayload: true } => "Some",
            SomeExpr s => $"Some({SpellSubstituted(s.Value, map)})",
            ListExpr list => "[" + string.Join(", ", list.Elements.Select(e => SpellSubstituted(e, map))) + (list.TrailingComma ? ",]" : "]"),
            WithExpr w => $"({SpellSubstituted(w.Base, map)}) with {{ "
                + string.Join(", ", w.Assignments.Select(a => SpellSubstituted(a, map)))
                + (w.TrailingComma ? ", }" : " }"),
            ConstructExpr ce => (ce.Type.Name.Length == 0 ? "" : ce.Type.Format() + " ")
                + SpellConstructFields(ce, map),
            FieldAssignment fa => (fa.Key is { } key ? SpellSubstituted(key, map) : string.Join(".", fa.Path))
                + ": " + SpellSubstituted(fa.Value, map),
            _ => TrulicExpressionFormatter.Format(node),
        };
    }

    private static string SpellConstructFields(ConstructExpr ce, AstSyntaxMap? map)
    {
        var written = ce.WrittenAssignments ?? ce.Assignments;
        if (written.Count == 0)
            return "{}";
        return "{ " + string.Join(", ", written.Select(a => SpellSubstituted(a, map))) + (ce.TrailingComma ? ", }" : " }");
    }

    private static bool TrySingleReject(BoundBlock block, out BoundReject reject)
    {
        if (block.Result is null &&
            block.Statements.Length == 1 &&
            block.Statements[0] is BoundReject r)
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

    private static AstNode Substitute(AstNode node, Dictionary<string, AstNode> bindings)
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

    /// <summary>The function each receiver call under <paramref name="node"/> applies, such as <c>Twice</c> in
    /// <c>n.Twice()</c>: a root of the condition, as the head of <c>Twice(n)</c> is.</summary>
    private static IEnumerable<string> ReceiverFunctions(BoundNode node)
    {
        foreach (var current in HirWalk.DescendantsAndSelf(node))
            if (current is BoundCall { IsReceiverCall: true, Target: BoundDeclarationSymbol function })
                yield return function.Name;
    }

    private static bool ReadsCapability(BoundExpr condition, System.Collections.Immutable.ImmutableArray<string> capabilities)
    {
        var capSet = new HashSet<string>(capabilities, System.StringComparer.Ordinal);
        return Walk(condition, new HashSet<string>(System.StringComparer.Ordinal));

        bool Walk(BoundNode node, HashSet<string> shadowed)
        {
            if (node is BoundCapabilityReference || node is BoundPath { Head: BoundCapabilitySymbol })
                return true;
            if (node.WrittenHead is { } head && capSet.Contains(head) && !shadowed.Contains(head))
                return true;
            switch (node)
            {
                case BoundLambda lambda:
                {
                    var inner = new HashSet<string>(shadowed, System.StringComparer.Ordinal) { lambda.Parameter };
                    return Walk(lambda.Body, inner);
                }
                case BoundBlock block:
                {
                    var inner = new HashSet<string>(shadowed, System.StringComparer.Ordinal);
                    foreach (var stmt in block.Statements)
                    {
                        if (Walk(stmt, inner))
                            return true;
                        if (stmt is BoundLet let)
                            inner.Add(let.Name);
                    }
                    return block.Result is not null && Walk(block.Result, inner);
                }
                case BoundMatch match:
                    if (Walk(match.Subject, shadowed))
                        return true;
                    foreach (var arm in match.Arms)
                    {
                        var inner = new HashSet<string>(shadowed, System.StringComparer.Ordinal);
                        foreach (var binder in arm.Pattern.Binders)
                            inner.Add(binder.Name);
                        if ((arm.Guard is not null && Walk(arm.Guard, inner)) || Walk(arm.Body, inner))
                            return true;
                    }
                    return false;
                case BoundTable table:
                    foreach (var input in table.Inputs)
                        if (Walk(input, shadowed))
                            return true;
                    foreach (var row in table.Rows)
                    {
                        var inner = new HashSet<string>(shadowed, System.StringComparer.Ordinal);
                        foreach (var pattern in row.Patterns)
                            foreach (var binder in pattern.Binders)
                                inner.Add(binder.Name);
                        if (Walk(row.Result, inner))
                            return true;
                    }
                    return false;
                default:
                    foreach (var child in HirWalk.EvaluatedChildren(node))
                        if (Walk(child, shadowed))
                            return true;
                    return false;
            }
        }
    }

    private static IEnumerable<string> CollectIdentifiers(BoundNode node)
    {
        foreach (var current in HirWalk.DescendantsAndSelf(node))
            if (current.WrittenName is { } name)
                yield return name;
    }
}

public sealed record PreconditionRewrite(
    FunctionDecl Function,
    IfStatement Guard,
    IReadOnlyList<AstNode> StatementsToRemove,
    CheckClause NewCheck);
