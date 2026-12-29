using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class IfRejectPreconditionAnalyzer
{
    public sealed record Finding(Diagnostic Diagnostic, PreconditionRewrite? Rewrite);

    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module, IReadOnlyList<ParsedModule>? scopeModules = null) =>
        Collect(module, scopeModules).Select(f => f.Diagnostic).ToList();

    public static IReadOnlyList<Finding> Collect(ParsedModule module, IReadOnlyList<ParsedModule>? scopeModules = null)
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
        ParsedModule module, ModuleAnalysis analysis, ModuleAnalysisSet analyses, IReadOnlyList<Diagnostic> errors) =>
        CollectFile(HirBinder.BindOver(module, analysis), analyses, errors);

    internal static IReadOnlyList<Finding> CollectFile(
        BoundModule hir, ModuleAnalysisSet analyses, IReadOnlyList<Diagnostic> moduleErrors, DocHiddenSource? hiddenSource = null)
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
            AnalyzeBody(function, body, hir, analyses, conversions, moduleErrors, hiddenSource, findings);
        }
        return findings;
    }

    private static readonly Dictionary<string, string> EmptyBindings = new(0, System.StringComparer.Ordinal);

    private static bool Refused(IReadOnlyList<Diagnostic> errors, List<SyntaxNode> changed, SyntaxNode? inlinedHead) =>
        errors.Any(d => !(inlinedHead?.Location == d.Location && d.Code == DiagnosticCodes.ClosedRejectionSetViolation)
            && changed.Any(node => RejectionHeads.ContainsLocation(node, d.Location)));

    private static void AnalyzeBody(
        BoundFunctionDecl func, BoundBlock body,
        BoundModule hir, ModuleAnalysisSet analyses,
        System.Lazy<TemporalRejectionSites.Sites> conversions,
        IReadOnlyList<Diagnostic> errors, DocHiddenSource? hiddenSource, List<Finding> findings)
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
                hir, analyses, conversions, errors, hiddenSource);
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
        System.Lazy<TemporalRejectionSites.Sites> conversions, IReadOnlyList<Diagnostic> errors,
        DocHiddenSource? hiddenSource)
    {
        if (!TrySingleReject(ifs.Then, out var reject))
            return null;
        if (lets.Any(let => let.Annotation is not null || !CanMoveInitializer(let.Value, hir, analyses)))
            return null;

        bool CanUseCondition(BoundNode condition) =>
            (condition is not BoundCall call || !CanRejectOrEmit(call, hir, conversions))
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
        // A precondition cannot preserve the target of a decision on a guard, rejection or local binding.
        if (toRemove.Any(node => node.DescendantNodes().Any(child => child.Kind == SyntaxKind.DecisionGroup)))
            return null;
        if (ifs.Else is not null)
        {
            if (Refused(errors, toRemove, null) || !AllBranchesReject(ifs))
                return null;
            return Advisory(
                DiagnosticCodes.IfRejectChainShouldBePreconditions,
                "this `if`/`else if` reject chain can be expressed as a sequence of `check` preconditions",
                ifs.Location);
        }

        if (SyntaxView.Of(ifs.Syntax) is not IfStatementSyntax guardSyntax
            || SyntaxView.Of(ifs.Condition.Syntax) is not { } rawCondition
            || SyntaxView.Of(reject.Error.Syntax) is not { } errorView)
            return null;

        var bindingViews = new Dictionary<string, SyntaxView>(System.StringComparer.Ordinal);
        var bindingTexts = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var let in lets)
        {
            if (bindingViews.ContainsKey(let.Name) || SyntaxView.Of(let.Value.Syntax) is not { } valueView)
                return null;
            bindingViews[let.Name] = valueView;
            bindingTexts[let.Name] = RawText(valueView.Node);
        }

        var unwrappedReject = HirBinder.Unwrap(reject.Error);
        var initializer = unwrappedReject is BoundLocalReference local
            ? lets.FirstOrDefault(let => let.Name == local.Name)
            : unwrappedReject.WrittenName is { } name
                ? lets.FirstOrDefault(let => let.Name == name)
                : null;
        if (!RejectionHeads.FitsCheckHead(initializer?.Value ?? reject.Error, func, hir.Analysis)
            || Refused(errors, toRemove, initializer is null ? null : reject.Error.Syntax))
            return null;

        if (lets.Count > 0
            && (HasRemainingLet(rawCondition, bindingViews, letNames)
                || HasRemainingLet(errorView, bindingViews, letNames)))
            return null;

        var condition = UnwrapParens(rawCondition);
        var condBindings = bindingTexts;
        if (condition is NameExpressionSyntax { Name: { } condName }
            && bindingViews.TryGetValue(condName, out var boundCondition))
        {
            condition = UnwrapParens(boundCondition);
            condBindings = EmptyBindings;
        }

        var checkText = RenderCheck(condition, condBindings, errorView, bindingTexts);
        var shownText = checkText;
        if (hiddenSource?.InRule(hir, func) is { } hidden)
        {
            Dictionary<string, string> Shown(Dictionary<string, string> bindings) => bindings.Keys.ToDictionary(
                name => name, name => SubstituteText(bindingViews[name], EmptyBindings, hidden), System.StringComparer.Ordinal);
            shownText = RenderCheck(condition, Shown(condBindings), errorView, Shown(bindingTexts), hidden);
        }
        if (condition is BinaryExpressionSyntax { Operator: "&&" or "||" })
        {
            return Advisory(
                DiagnosticCodes.CompoundIfRejectShouldBePrecondition,
                $"this compound `if`-reject can be expressed as a precondition: `check {shownText}`",
                ifs.Location);
        }

        var rewrite = func.WrittenSyntax is { } funcSyntax
            ? new PreconditionRewrite(funcSyntax, guardSyntax, toRemove, checkText)
            : null;
        var code = lets.Count > 0
            ? DiagnosticCodes.LetBoundIfRejectShouldBePrecondition
            : DiagnosticCodes.IfRejectShouldBePrecondition;

        var diagnostic = new Diagnostic(
            code,
            $"this `if`-reject can be expressed as a precondition: `check {shownText}`",
            DiagnosticSeverity.Info,
            ifs.Location)
        {
            Help = "declarative `check` preconditions surface in docs, structured error data (#69), " +
                   "and proof lowering (#201); apply with the 'Convert to precondition check' code action or `trulic compile fix`",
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
        BoundRecord construct when hir.Analysis.ConstructType(construct.Written.WrittenType) is { } type
            && UncheckedFields(hir.Analysis.DeclarationOf(type)?.Declaration) is { } fields
            && construct.Fields.Length == fields.Count =>
            construct.Fields.All(field => CanInlineInitializer(field.Value, hir, analyses, allowCalls)),
        BoundCall call when allowCalls => CanInlineCall(call, hir, analyses),
        _ => false,
    };

    private static IReadOnlyList<FieldDeclarationSyntax>? UncheckedFields(SyntaxView? declaration) => declaration switch
    {
        RecordDeclarationSyntax { Checks.Count: 0 } record => record.Fields,
        _ => null,
    };

    private static bool CanInlineCall(BoundCall call, BoundModule hir, ModuleAnalysisSet analyses)
    {
        var analysis = hir.Analysis;
        var (callee, owner) = GuardCallee(call, analysis);
        if (callee is not { FunctionKind: FunctionKind.Pure, Checks.Count: 0, Capabilities.Count: 0,
                Body: { Statements: [ReturnStatementSyntax { Value: { } returnValue }] } }
            || ExternContracts.GetEffectiveRejects(callee) is not null
            || (owner is not null && callee.Name is { } calleeName && analysis.FunctionEmits(owner, calleeName))
            || call.Arguments.Any(argument => !CanInlineInitializer(argument, hir, analyses, allowCalls: false))
            || call.Receiver is { } receiver
                && !CanInlineInitializer(receiver, hir, analyses, allowCalls: false)
            || call.Receiver is null && HirBinder.Unwrap(call.Callee) is BoundMemberAccess member
                && !CanInlineInitializer(member.Object, hir, analyses, allowCalls: false))
            return false;
        var ownerModule = owner is not null && owner != analysis.Module.Name && analysis.ModuleNamed(owner) is { } module
            ? HirBinder.BindOver(module, analyses.For(module))
            : hir;
        return ownerModule.Expression(returnValue.Node) is { } boundReturn
            && CanMoveInitializer(boundReturn, ownerModule, analyses, allowCalls: false);
    }

    /// <summary>Whether <paramref name="call"/> can reject or emit, so running it has an effect.</summary>
    /// <param name="handled">A <c>match</c> handles declared rejections. An emit or a validation failure can still escape.</param>
    /// <param name="mayFail">Whether a declared callee, with the module that declares it, can end other than by
    /// returning; the last argument says whether a handling <c>match</c> takes the rejections it declares.</param>
    internal static bool CanRejectOrEmit(BoundCall call, BoundModule hir,
        System.Lazy<TemporalRejectionSites.Sites> conversions, bool handled = false,
        System.Func<FunctionDeclarationSyntax, string?, bool, bool>? mayFail = null,
        System.Func<FunctionDeclarationSyntax, string, bool>? emits = null, bool includeEmits = true)
    {
        var analysis = hir.Analysis;
        if (!handled && SyntaxView.Of(call.Syntax) is CallExpressionSyntax written && conversions.Value.ByNode.ContainsKey(written))
            return true;
        var (callee, owner) = GuardCallee(call, analysis);
        if (callee is not null)
            return !handled && ExternContracts.GetEffectiveRejects(callee) is not null
                || mayFail is not null && mayFail(callee, owner, handled)
                || (includeEmits && owner is not null && callee.Name is { } calleeName
                    && (emits is null ? analysis.FunctionEmits(owner, calleeName) : emits(callee, owner)));
        return includeEmits && analysis.CallEmits(call.Callee.Syntax);
    }

    private static (FunctionDeclarationSyntax? Function, string? Owner) GuardCallee(BoundCall call, ModuleAnalysis analysis)
    {
        if (call.Target is BoundDeclarationSymbol declaration)
            return (analysis.ModuleNamed(declaration.Module) is { } targetModule
                ? VariantDomains.TryModuleSyntax(targetModule)?.Declarations.OfType<FunctionDeclarationSyntax>()
                    .FirstOrDefault(function => function.Name == declaration.Name)
                : null, declaration.Module);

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

    private static string RenderCheck(
        SyntaxView condition, Dictionary<string, string> condBindings,
        SyntaxView error, Dictionary<string, string> errorBindings, HashSet<SyntaxNode>? hidden = null)
    {
        string conditionText;
        if (hidden is not null && DocHiddenSource.Hides(hidden, condition.Node))
        {
            conditionText = DocRedaction.Placeholder;
        }
        else if (condition is BinaryExpressionSyntax { Left: { } left, Right: { } right, Operator: { } op }
            && Flip(op) is { } flipped)
        {
            conditionText = $"({SubstituteText(left, condBindings, hidden)}) {flipped} ({SubstituteText(right, condBindings, hidden)})";
        }
        else if (condition is UnaryExpressionSyntax { Operator: "!", Operand: { } operand })
        {
            conditionText = SubstituteText(operand, condBindings, hidden);
        }
        else
        {
            conditionText = $"!({SubstituteText(condition, condBindings, hidden)})";
        }

        var errorText = SubstituteText(error, errorBindings, hidden);
        return $"{Formatter.FormatExpression(conditionText)} rejects {Formatter.FormatExpression(errorText)}";
    }

    private static SyntaxView UnwrapParens(SyntaxView view)
    {
        while (view is ParenthesizedExpressionSyntax { Expression: { } inner })
            view = inner;
        return view;
    }

    private static string RawText(SyntaxNode node) =>
        node.Tree.Text.Substring(node.Span.Start, node.Span.Length);

    private static string SubstituteText(SyntaxView expr, Dictionary<string, string> bindings, HashSet<SyntaxNode>? hidden)
    {
        var baseSpan = expr.Node.Span;
        var text = expr.Node.Tree.Text.Substring(baseSpan.Start, baseSpan.Length);
        if (bindings.Count == 0 && hidden is null)
            return text;
        var changes = new List<TextChange>();
        CollectSubstitutions(expr, baseSpan.Start, bindings, hidden, changes);
        return changes.Count == 0 ? text : TextChange.Apply(text, changes);
    }

    private static void CollectSubstitutions(
        SyntaxView view, int baseOffset, Dictionary<string, string> bindings, HashSet<SyntaxNode>? hidden,
        List<TextChange> changes)
    {
        if (hidden is not null && DocHiddenSource.Hides(hidden, view.Node))
        {
            var span = view.Node.Span;
            changes.Add(new TextChange(new SourceSpan(span.Start - baseOffset, span.Length), DocRedaction.Placeholder));
            return;
        }
        if (view is NameExpressionSyntax { Name: { } name } && bindings.TryGetValue(name, out var replacement))
        {
            var span = view.Node.Span;
            changes.Add(new TextChange(new SourceSpan(span.Start - baseOffset, span.Length), "(" + replacement + ")"));
            return;
        }
        foreach (var child in SyntaxWalk.Children(view))
            CollectSubstitutions(child, baseOffset, bindings, hidden, changes);
    }

    private static bool HasRemainingLet(
        SyntaxView view, Dictionary<string, SyntaxView> bindings, HashSet<string> letNames)
    {
        if (view is NameExpressionSyntax { Name: { } name })
        {
            if (bindings.TryGetValue(name, out var replacement))
                return ContainsAnyLetName(replacement, letNames);
            return letNames.Contains(name);
        }
        foreach (var child in SyntaxWalk.Children(view))
            if (HasRemainingLet(child, bindings, letNames))
                return true;
        return false;
    }

    private static bool ContainsAnyLetName(SyntaxView view, HashSet<string> letNames)
    {
        if (view is NameExpressionSyntax { Name: { } name } && letNames.Contains(name))
            return true;
        foreach (var child in SyntaxWalk.Children(view))
            if (ContainsAnyLetName(child, letNames))
                return true;
        return false;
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
                    var inner = new HashSet<string>(shadowed, System.StringComparer.Ordinal);
                    inner.UnionWith(lambda.ParameterNames);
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
    FunctionDeclarationSyntax Function,
    IfStatementSyntax Guard,
    IReadOnlyList<SyntaxNode> StatementsToRemove,
    string CheckText);
