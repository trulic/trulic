using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class OptionPresence
{
    internal static ISet<SyntaxNode> PresentReads(
        ParsedModule module, IReadOnlyList<ParsedModule> modules, TransitionFold? fold = null) =>
        PresentReads(Roots(module, modules, fold));

    internal static ISet<SyntaxNode> PresentReads(
        IEnumerable<(BoundNode Root, IReadOnlyList<BoundExpr> Facts, ISet<BoundExpr>? ByName)> roots)
    {
        var present = new HashSet<SyntaxNode>(ByIdentity.Instance);
        foreach (var (root, facts, byName) in roots)
            GuardFlow.Walk(root, facts, new Collector(present, byName));
        return present;
    }

    internal static IReadOnlyList<Diagnostic> Analyze(ParsedModule module, ModuleAnalysis analysis) =>
        Analyze(HirBinder.BindOver(module, analysis));

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var codeRoots = new Dictionary<SyntaxNode, CodeRoot>(ByIdentity.Instance);
        IEnumerable<CodeRoot> enumeratedCodeRoots = hir.SingleDeclarationIndex is { } singleIdx
            && VariantDomains.TryModuleSyntax(analysis.Module) is { } singleModSyntax
            && (uint)singleIdx < (uint)singleModSyntax.Declarations.Count
                ? CodeRootEnumerator.Enumerate(analysis.Module, singleModSyntax.Declarations[singleIdx], analysis.BuiltOver, boundaryParser: true)
                : CodeRootEnumerator.Enumerate(analysis.Module, analysis.BuiltOver, boundaryParser: true);
        foreach (var codeRoot in enumeratedCodeRoots)
            if (!codeRoots.ContainsKey(codeRoot.Node.Node))
                codeRoots[codeRoot.Node.Node] = codeRoot;

        foreach (var (root, claimFilter, defaultReadsByName) in HirRoots(hir))
        {
            var hasCodeRoot = codeRoots.TryGetValue(root.Syntax, out var codeRoot);
            var readsByName = hasCodeRoot
                ? !codeRoot.Scope.ContainsKey("self")
                : defaultReadsByName;
            IReadOnlyList<BoundExpr> facts = [];
            if (hasCodeRoot && codeRoot.InitialGuards.Count > 0)
            {
                var entry = new List<BoundExpr>();
                foreach (var guard in codeRoot.InitialGuards)
                {
                    var boundGuard = hir.Bind(guard.Node.Node);
                    entry.AddRange(guard.Negated ? GuardFlow.FactsOfNegated(boundGuard) : GuardFlow.FactsOf(boundGuard));
                }
                facts = entry;
            }

            var byName = readsByName && facts.Count > 0
                ? new HashSet<BoundExpr>(facts, ByBoundIdentity.Instance)
                : null;
            if (claimFilter is not null)
                facts = GuardFlow.Concat(facts, GuardFlow.FactsOf(claimFilter));

            GuardFlow.Walk(root, facts, new AnalyzerVisitor(hir, hir.ScopeAt(root), byName, readsByName, diagnostics));
        }

        return diagnostics;
    }

    private sealed class AnalyzerVisitor(
        BoundModule hir,
        BoundScope? rootScope,
        ISet<BoundExpr>? byName,
        bool readsByName,
        List<Diagnostic> diagnostics) : GuardFlow.Visitor
    {
        private readonly Stack<BoundScope?> _scopes = new();

        public override void Enter(BoundNode node, IReadOnlyList<BoundExpr> facts)
        {
            var parentScope = _scopes.Count > 0 ? _scopes.Peek() : rootScope;
            var currentScope = hir.ScopeAt(node) ?? parentScope;
            _scopes.Push(currentScope);
            CheckValueRead(node, facts, currentScope, hir, byName, readsByName, diagnostics);
        }

        public override void Leave(BoundNode node) => _scopes.Pop();

        public override IEnumerable<BoundExpr> Bound(BoundLet let, IReadOnlyList<BoundExpr> facts) =>
            HoldsValue(let, facts, byName);
    }

    private static IEnumerable<(BoundNode Root, BoundExpr? ClaimFilter, bool DefaultReadsByName)> HirRoots(BoundModule hir)
    {
        foreach (var root in hir.DeclarationTagArguments())
            yield return (root, null, true);
        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                {
                    var readsByName = !fn.Parameters.Any(p => p.Name == "self");
                    if (fn.Body is { } body)
                        yield return (body, null, readsByName);
                    foreach (var check in fn.Checks)
                    {
                        yield return (check.Condition, null, readsByName);
                        yield return (check.Rejects, null, readsByName);
                    }
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return (root, null, true);
                    foreach (var forall in fn.Forall)
                    {
                        var forallReadsByName = !forall.Bindings.Any(b => b.Name == "self");
                        if (forall.Where is { } where)
                            yield return (where, null, forallReadsByName);
                        foreach (var row in forall.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return (root, forall.Where, forallReadsByName);
                    }
                    break;
                }

                case BoundRecordDecl record:
                {
                    var readsByName = !record.Fields.Any(f => f.Name == "self");
                    foreach (var check in record.Checks)
                    {
                        yield return (check.Condition, null, readsByName);
                        yield return (check.Rejects, null, readsByName);
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionRoots(recordTransitions, readsByName))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return (field.Value, null, true);
                    break;
                }

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionRoots(unionTransitions, defaultReadsByName: true))
                        yield return root;
                    break;

                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return (check.Condition, null, true);
                        yield return (check.Rejects, null, true);
                    }
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return (root, null, true);
                    break;
            }
        }
    }

    private static IEnumerable<(BoundNode Root, BoundExpr? ClaimFilter, bool DefaultReadsByName)> TransitionRoots(
        BoundTransitions transitions, bool defaultReadsByName)
    {
        if (transitions.InitRecord is { } initFields)
            foreach (var field in initFields)
                yield return (field.Value, null, true);

        foreach (var entry in transitions.Entries)
        {
            var entryReadsByName = defaultReadsByName && !entry.Parameters.Any(p => p.Name == "self");
            foreach (var arrow in entry.Arrows)
                foreach (var root in ArrowRoots(arrow))
                    yield return (root, null, entryReadsByName);
            if (entry.Clauses is { } clauses)
                foreach (var root in ArrowRoots(clauses))
                    yield return (root, null, entryReadsByName);
            if (entry.OtherwiseRejects is { } otherwise)
                yield return (otherwise, null, entryReadsByName);
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                var factReadsByName = defaultReadsByName && fact.Binding != "self";
                foreach (var arrow in fact.Arrows)
                    foreach (var root in ArrowRoots(arrow))
                        yield return (root, null, factReadsByName);
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return (otherwise, null, factReadsByName);
            }
        }

        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord))
                    yield return (root, null, true);

        foreach (var forall in transitions.Forall)
        {
            var forallReadsByName = !forall.Bindings.Any(b => b.Name == "self");
            if (forall.Where is { } where)
                yield return (where, null, forallReadsByName);
            foreach (var row in forall.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord))
                    yield return (root, forall.Where, forallReadsByName);
        }
    }

    private static IEnumerable<BoundNode> ArrowRoots(BoundTransitionArrow arrow)
    {
        if (arrow.Guard is { } guard)
            yield return guard;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.Rejects;
        }
        if (!arrow.Inherited && arrow.Target is { } target)
            yield return target;
        foreach (var value in arrow.WrittenValues) yield return value;
    }

    private static IEnumerable<BoundNode> RowRoots(BoundVerifyRow row, bool wholeRecord)
    {
        var skipFromState = wholeRecord && row.HasFromState;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            if (skipFromState && i == 1)
                continue;
            yield return row.Inputs[i].Value;
        }

        var expected = row.Expectation;
        if (expected.Equality is { } eq)
            yield return eq;
        if (expected.Law is { } law)
            yield return law;
        if (expected.Rejects is { } rej)
            yield return rej;
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return emitted;
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field)
                    yield return field;
                if (item.Predicate is { } predicate)
                    yield return predicate;
            }
        }
    }

    private static void CheckValueRead(
        BoundNode node,
        IReadOnlyList<BoundExpr> facts,
        BoundScope? scope,
        BoundModule hir,
        ISet<BoundExpr>? byName,
        bool readsByName,
        List<Diagnostic> diagnostics)
    {
        var isMemberValue = node is BoundMemberAccess { Member: "Value" };
        var isPathValue = node is BoundPath pathCandidate && pathCandidate.Parts.Skip(1).Contains("Value");
        var isSelfValue = !readsByName
            && node is BoundReference { Name: "Value" } selfCandidate
            && (selfCandidate is BoundFieldReference { WrittenWithSelf: true }
                || selfCandidate.SelfObject is not null
                || selfCandidate.WrittenPath is ["self", "Value"]);

        if (!isMemberValue && !isPathValue && !isSelfValue)
            return;

        if (ReadsAfterASpellingReport(node, hir, scope))
            return;

        var analysis = hir.Analysis;
        switch (node)
        {
            case BoundMemberAccess { Member: "Value" } member:
                if (member.WrittenPath is { Count: > 0 } dotted
                    && ColorColorCalls.VariantAndWrapperMember(dotted, HeadType(scope, dotted[0]), analysis))
                    return;
                if (WrapperOf(ReceiverTypeOf(member.Object, hir, scope), analysis) is { } wrapper
                    && (wrapper != "Option" || !ProvesBound(member.Object, facts, byName, readsByName)))
                {
                    diagnostics.Add(UnwrapRefusedBound(wrapper, member.Object, MemberLocation(member)));
                }
                break;

            // A path that also reads a variant `Value` is TRULIC2130's.
            case BoundPath path when !ColorColorCalls.VariantAndWrapperMember(
                path.Parts, HeadType(scope, path.Parts[0]), analysis):
                for (var index = 1; index < path.Parts.Length; index++)
                {
                    if (path.Parts[index] != "Value") continue;
                    var receiverType = PathPrefixType(path, index, hir, scope);
                    if (WrapperOf(receiverType, analysis) is not { } pathWrapper) continue;
                    var receiverParts = path.Parts.Take(index).ToArray();
                    if (pathWrapper != "Option" || !ProvesPath(receiverParts, facts, byName, readsByName))
                    {
                        diagnostics.Add(UnwrapRefusedText(
                            pathWrapper, string.Join(".", receiverParts), isPath: true,
                            PathMemberLocation(path, index)));
                    }
                }
                break;

            case BoundReference { Name: "Value" } selfVal when isSelfValue:
                if (scope is not null
                    && WrapperOf(NamedType(scope, "self", analysis), analysis) is { } selfWrapper
                    && (selfWrapper != "Option" || !ProvesPath(["self"], facts, byName)))
                {
                    diagnostics.Add(UnwrapRefusedText(selfWrapper, "self", isPath: true, SelfValueLocation(selfVal)));
                }
                break;
        }
    }

    private static bool ReadsAfterASpellingReport(BoundNode node, BoundModule hir, BoundScope? scope)
    {
        for (var current = node; ;)
        {
            if (current is BoundExpr expr)
                current = HirBinder.Unwrap(expr);
            switch (current)
            {
                case BoundMemberAccess member when member.WrittenPath is { } dotted:
                    return dotted.Take(dotted.Count - 1).Skip(1).Any(part => MemberSpellings.CurrentOf(part) is not null);
                case BoundMemberAccess member:
                    current = member.Object;
                    break;
                case BoundCall call when call.WrittenCallPath is { Count: >= 2 } path:
                    return (Reported(path[^1]) && QualifiedCallReadsAValue(call, path, hir, scope))
                        || path.Take(path.Count - 1).Skip(1).Any(part => MemberSpellings.CurrentOf(part) is not null);
                case BoundCall call when HirBinder.Unwrap(call.Callee) is BoundMemberAccess target:
                    if (Reported(target.Member)) return true;
                    current = target.Object;
                    break;
                case BoundPath path:
                    return path.Parts.Take(path.Parts.Length - 1).Skip(1).Any(part => MemberSpellings.CurrentOf(part) is not null);
                case BoundReference { SelfObject: { } selfObject }:
                    current = selfObject;
                    break;
                default:
                    return false;
            }
        }

        static bool Reported(string member) =>
            MemberSpellings.CurrentOf(member) is not null
            || IntrinsicMemberCalls.ZeroArgument(member)
            || TemporalMembers.All.Any(row => row.Arity == 0 && row.Rejects is null && row.Name == member);
    }

    private static bool QualifiedCallReadsAValue(
        BoundCall call, IReadOnlyList<string> path, BoundModule hir, BoundScope? scope)
    {
        var head = path[0];
        if (scope is not null
            && (scope.Types.ContainsKey(head)
                || scope.BoundTypes.ContainsKey(head)
                || scope.Binders.Contains(head)))
        {
            return true;
        }
        if (path.Count < 3)
            return false;
        return call.ReceiverType is not null
            || hir.PathPrefixTypeAt(call.Callee, path.Count - 1) is not null
            || (HirBinder.Unwrap(call.Callee) is BoundPath boundPath && hir.PathValueRootOf(boundPath) is not null);
    }

    private static ScopeType? HeadType(BoundScope? scope, string head) =>
        scope is null ? null : ScopeType.In(head, scope.Types, scope.BoundTypes);

    private static BoundType? NamedType(BoundScope scope, string name, ModuleAnalysis analysis) =>
        scope.BoundTypes.TryGetValue(name, out var bound) ? bound
        : scope.Types.TryGetValue(name, out var written) ? analysis.BindType(written)
        : null;

    private static BoundType? ReceiverTypeOf(BoundExpr receiver, BoundModule hir, BoundScope? scope)
    {
        if (receiver is BoundPresentRead presentRead)
            return presentRead.OptionType;
        var unwrapped = HirBinder.Unwrap(receiver);
        if (unwrapped.Type is { } direct)
            return direct;
        if (unwrapped is BoundReference { SelfObject: null } id && scope is not null)
            return NamedType(scope, id.Name, hir.Analysis);
        return null;
    }

    private static BoundType? PathPrefixType(BoundPath path, int index, BoundModule hir, BoundScope? scope)
    {
        if (hir.PathPrefixTypeOf(path, index) is { } known)
            return known;
        if (index == 1)
            return scope is not null ? NamedType(scope, path.Parts[0], hir.Analysis) : null;

        BoundType? current = null;
        var start = 0;
        if (scope is not null && NamedType(scope, path.Parts[0], hir.Analysis) is { } head)
        {
            current = head;
            start = 1;
        }
        else if (scope is not null && path.Parts[0] == "self" && index >= 2)
        {
            current = NamedType(scope, path.Parts[1], hir.Analysis);
            start = 2;
        }
        else if (hir.PathValueRootOf(path) is { } root && root.Parts <= index)
        {
            current = root.Type;
            start = root.Parts;
        }
        for (var i = start; i < index && current is not null; i++)
            current = hir.MemberTypeOf(current, path.Parts[i]);
        return current;
    }

    private static string? WrapperOf(BoundType? type, ModuleAnalysis analysis) =>
        type is not null
        && analysis.ResolveBaseType(type) is
            { AliasHops: 0, Base.Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "Result" } builtIn }
            ? builtIn.Name
            : null;

    private static SourceLocation MemberLocation(BoundMemberAccess member)
    {
        if (member.WrittenPath is { Count: > 0 } dotted)
            return member.WrittenPartSpan(dotted.Count - 1)?.Start
                ?? new(member.Location.Line,
                    member.Location.Column + dotted.Take(dotted.Count - 1).Sum(part => part.Length + 1));
        if (member.End is { } end && end.Column > member.Member.Length)
            return new(end.Line, end.Column - member.Member.Length);
        return member.Location;
    }

    private static SourceLocation SelfValueLocation(BoundReference selfVal)
    {
        if (selfVal.WrittenPath is { Count: >= 2 } dotted)
            return selfVal.WrittenPartSpan(1)?.Start
                ?? new(selfVal.Location.Line, selfVal.Location.Column + dotted[0].Length + 1);
        if (selfVal.End is { } end && end.Column > selfVal.Name.Length)
            return new(end.Line, end.Column - selfVal.Name.Length);
        return selfVal.Location;
    }

    private static SourceLocation PathMemberLocation(BoundPath path, int index) =>
        path.WrittenPartSpan(index)?.Start
        ?? new(path.Location.Line,
            path.Location.Column + path.Parts.Take(index).Sum(part => part.Length + 1));

    private static Diagnostic UnwrapRefusedBound(string wrapper, BoundExpr receiver, SourceLocation location)
    {
        var unwrapped = HirBinder.Unwrap(receiver);
        var spelled = TryFormatExpression(unwrapped)
            ?? Formatter.FormatExpression(Mutation.AstShape.Format(unwrapped));
        return UnwrapRefusedText(wrapper, spelled, BoundParts(unwrapped) is not null, location);
    }

    private static string? TryFormatExpression(BoundExpr expr) =>
        !expr.Synthesized
            ? Formatter.FormatExpressionNode(expr.Syntax)
            : null;

    private static Diagnostic UnwrapRefusedText(string wrapper, string spelled, bool isPath, SourceLocation location)
    {
        var message = wrapper != "Option"
            ? $"`{spelled}.Value` throws when `{spelled}` holds an error. A `Result` has no `.Value`; pass it on whole."
            : $"`{spelled}.Value` throws when `{spelled}` is `None`, and no guard rules that out here. "
              + (!isPath
                  ? $"Name it first, as `let x = {spelled}`, then rule out `None` with `if (x == None) {{ return … }}` "
                    + "and read `x` itself as its value, or match `Some(x)`."
                  : $"Rule it out first, as `if ({spelled} == None) {{ return … }}`, then read `{spelled}` itself "
                    + "as its value, or match `Some(x)`.");
        return new(DiagnosticCodes.UnwrapRefused, message, DiagnosticSeverity.Error, location);
    }

    internal static bool ProvesBound(BoundExpr read, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName = null, bool readsByName = false)
    {
        var unwrapped = HirBinder.Unwrap(read);
        if (unwrapped is BoundSome)
            return true;
        return BoundParts(unwrapped) is { } readParts && ProvesPath(readParts, facts, byName, readsByName);
    }

    internal static bool ProvesPath(IReadOnlyList<string> readParts, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName = null, bool readsByName = false)
    {
        if (readsByName && readParts is ["self", _, ..])
            readParts = readParts.Skip(1).ToArray();
        return facts.Any(fact => HirBinder.Unwrap(fact) is BoundBinary cmp
            && ProvesPathComparison(readParts, cmp, readsByName || byName?.Contains(fact) == true));
    }

    private static bool ProvesPathComparison(IReadOnlyList<string> readParts, BoundBinary comparison, bool byName) =>
        comparison.Operator switch
        {
            "!=" => SameBoundRead(comparison.Left, readParts, byName) && IsBoundNone(comparison.Right)
                 || SameBoundRead(comparison.Right, readParts, byName) && IsBoundNone(comparison.Left),
            "==" => SameBoundRead(comparison.Left, readParts, byName) && HirBinder.Unwrap(comparison.Right) is BoundSome
                 || SameBoundRead(comparison.Right, readParts, byName) && HirBinder.Unwrap(comparison.Left) is BoundSome,
            _ => false,
        };

    private static bool IsBoundNone(BoundExpr node) =>
        HirBinder.Unwrap(node) is BoundNone or BoundLiteral { Kind: LiteralKind.None };

    private static bool SameBoundRead(BoundExpr fact, IReadOnlyList<string> readParts, bool byName) =>
        BoundParts(fact, byName) is { } left && left.SequenceEqual(readParts);

    private static IReadOnlyList<string>? BoundParts(BoundExpr node, bool byName = false) => HirBinder.Unwrap(node) switch
    {
        BoundFieldReference { WrittenWithSelf: true, Name: var field } =>
            byName ? [field] : ["self", field],
        BoundReference { SelfObject: not null, Name: var field } =>
            byName ? [field] : ["self", field],
        BoundReference selfRef when selfRef.WrittenPath is ["self", var field] =>
            byName ? [field] : ["self", field],
        BoundPath { Parts.Length: >= 2 } selfPath when byName && selfPath.Parts[0] == "self" =>
            [.. selfPath.Parts.Skip(1)],
        BoundReference id => [id.Name],
        BoundPath path => path.Parts,
        BoundMemberAccess member when BoundParts(member.Object, byName) is { } head => [.. head, member.Member],
        _ => null,
    };

    internal static IEnumerable<BoundExpr> HoldsValue(BoundLet let, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName = null) =>
        ProvesBound(let.Value, facts, byName)
            ? [new BoundBinary(
                Synthesis.NoSyntax, null,
                new BoundLocalReference(Synthesis.NoSyntax, let.Type, let.Name, null)
                {
                    Synthesized = true,
                    SynthesizedAt = let.Location,
                },
                "!=",
                new BoundNone(Synthesis.NoSyntax, null)
                {
                    Synthesized = true,
                    SynthesizedAt = let.Location,
                })
            {
                Synthesized = true,
                SynthesizedAt = let.Location,
            }]
            : [];

    /// <summary>Each expression root of <paramref name="module"/> with the facts that hold on entry to it, and those
    /// of them that read <c>self.Field</c> as the field <c>Field</c>.</summary>
    internal static IEnumerable<(BoundNode Root, IReadOnlyList<BoundExpr> Facts, ISet<BoundExpr>? ByName)> RootsForFunction(
        ParsedModule module, FunctionDeclarationSyntax function)
    {
        var codeRoots = CodeRootEnumerator.Enumerate(module, function, boundaryParser: true).ToList();
        Dictionary<SyntaxNode, SyntaxView>? filters = null;
        if (function.ForallBlocks.Count > 0)
        {
            filters = new Dictionary<SyntaxNode, SyntaxView>(ByIdentity.Instance);
            foreach (var block in function.ForallBlocks)
            {
                if (block.Where is null) continue;
                foreach (var assertion in block.Assertions)
                    foreach (var root in ExpressionRootEnumerator.RootsOf(assertion))
                        filters[root.Node.Node] = block.Where;
            }
        }
        foreach (var root in ExpressionRootEnumerator.EnumerateFunction(module, function))
        {
            IReadOnlyList<BoundExpr> facts = EntryGuards(root, codeRoots);
            var byName = !root.Scope.ContainsKey("self") && facts.Count > 0
                ? new HashSet<BoundExpr>(facts, ByBoundIdentity.Instance)
                : null;
            if (filters is not null && filters.TryGetValue(root.Node.Node, out var where))
                facts = GuardFlow.Concat(facts, GuardFlow.FactsOf(LiftExpression(where)));
            yield return (LiftExpression(root.Node), facts, byName);
        }
    }

    internal static IEnumerable<(BoundNode Root, IReadOnlyList<BoundExpr> Facts, ISet<BoundExpr>? ByName)> Roots(
        ParsedModule module, IReadOnlyList<ParsedModule> modules, TransitionFold? fold = null)
    {
        var codeRoots = CodeRootEnumerator.Enumerate(module, modules, boundaryParser: true, fold: fold).ToList();
        var filters = ClaimFilters(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, modules, fold: fold))
        {
            IReadOnlyList<BoundExpr> facts = EntryGuards(root, codeRoots);
            var byName = !root.Scope.ContainsKey("self") && facts.Count > 0
                ? new HashSet<BoundExpr>(facts, ByBoundIdentity.Instance)
                : null;
            if (filters.TryGetValue(root.Node.Node, out var where))
                facts = GuardFlow.Concat(facts, GuardFlow.FactsOf(LiftExpression(where)));
            yield return (LiftExpression(root.Node), facts, byName);
        }
    }

    private static List<BoundExpr> EntryGuards(
        ExpressionRoot expressionRoot, IReadOnlyList<CodeRoot> codeRoots)
    {
        foreach (var root in codeRoots)
        {
            if (!ReferenceEquals(root.Node.Node, expressionRoot.Node.Node)) continue;
            var facts = new List<BoundExpr>();
            foreach (var guard in root.InitialGuards)
            {
                var boundGuard = LiftExpression(guard.Node);
                facts.AddRange(guard.Negated ? GuardFlow.FactsOfNegated(boundGuard) : GuardFlow.FactsOf(boundGuard));
            }
            return facts;
        }
        return [];
    }

    /// <summary>Lifts a CST expression, statement, or block view into untyped HIR by written form alone,
    /// without invoking the binder's typing pass.</summary>
    internal static BoundExpr LiftExpression(SyntaxView node)
    {
        node = UnwrapParens(node);
        switch (node)
        {
            case LiteralExpressionSyntax literal:
                return new BoundLiteral(node.Node, null, literal.LiteralKind, literal.RawValue ?? "");
            case LiteralPatternSyntax literalPat:
                return new BoundLiteral(node.Node, null, literalPat.LiteralKind, literalPat.RawValue ?? "");
            case ItExpressionSyntax:
                return new BoundIt(node.Node, null, null);
            case NameExpressionSyntax id:
                return new BoundUnresolvedReference(node.Node, null, id.Name ?? "");
            case NamePatternSyntax id:
                return new BoundUnresolvedReference(node.Node, null, id.Name ?? "");
            case WildcardPatternSyntax:
                return new BoundUnresolvedReference(node.Node, null, "_");
            case QualifiedNameExpressionSyntax { Parts: ["self", var field] }:
                return new BoundFieldReference(node.Node, null, field, new BoundFieldSymbol(field), WrittenWithSelf: true);
            case QualifiedNameExpressionSyntax path:
                return new BoundPath(node.Node, null, [.. path.Parts], null, null);
            case CasePatternSyntax { Parts: ["self", var field] }:
                return new BoundFieldReference(node.Node, null, field, new BoundFieldSymbol(field), WrittenWithSelf: true);
            case CasePatternSyntax { Parts.Count: 1 } singleCase:
                return new BoundUnresolvedReference(node.Node, null, singleCase.Parts[0]);
            case CasePatternSyntax casePath:
                return new BoundPath(node.Node, null, [.. casePath.Parts], null, null);
            case MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: "self" } self } member:
            {
                var memberName = member.MemberName ?? "";
                return new BoundFieldReference(node.Node, null, memberName, new BoundFieldSymbol(memberName), WrittenWithSelf: true)
                {
                    SelfObject = LiftExpression(self),
                };
            }
            case MemberAccessExpressionSyntax member:
                return new BoundMemberAccess(
                    node.Node, null,
                    member.Object is { } obj ? LiftExpression(obj) : MissingExpr(node.Location),
                    member.MemberName ?? "", null);
            case MemberAccessPatternSyntax { Object: NameExpressionSyntax { Name: "self" } self } member:
            {
                var memberName = member.MemberName ?? "";
                return new BoundFieldReference(node.Node, null, memberName, new BoundFieldSymbol(memberName), WrittenWithSelf: true)
                {
                    SelfObject = LiftExpression(self),
                };
            }
            case MemberAccessPatternSyntax { Object: NamePatternSyntax { Name: "self" } self } member:
            {
                var memberName = member.MemberName ?? "";
                return new BoundFieldReference(node.Node, null, memberName, new BoundFieldSymbol(memberName), WrittenWithSelf: true)
                {
                    SelfObject = LiftExpression(self),
                };
            }
            case MemberAccessPatternSyntax member:
                return new BoundMemberAccess(
                    node.Node, null,
                    member.Object is { } patObj ? LiftExpression(patObj) : MissingExpr(node.Location),
                    member.MemberName ?? "", null);
            case BinaryExpressionSyntax binary:
                return new BoundBinary(
                    node.Node, null,
                    binary.Left is { } left ? LiftExpression(left) : MissingExpr(node.Location),
                    binary.Operator ?? "",
                    binary.Right is { } right ? LiftExpression(right) : MissingExpr(node.Location));
            case BinaryPatternSyntax binary:
                return new BoundBinary(
                    node.Node, null,
                    binary.Left is { } patLeft ? LiftExpression(patLeft) : MissingExpr(node.Location),
                    binary.Operator ?? "",
                    binary.Right is { } patRight ? LiftExpression(patRight) : MissingExpr(node.Location));
            case UnaryExpressionSyntax unary:
                return new BoundUnary(
                    node.Node, null, unary.Operator ?? "",
                    unary.Operand is { } operand ? LiftExpression(operand) : MissingExpr(node.Location));
            case UnaryPatternSyntax unary:
                return new BoundUnary(
                    node.Node, null, unary.Operator ?? "",
                    unary.Operand is { } patOperand ? LiftExpression(patOperand) : MissingExpr(node.Location));
            case CallExpressionSyntax call:
                return new BoundCall(
                    node.Node, null,
                    call.Target is { } target ? LiftExpression(target) : MissingExpr(node.Location),
                    [.. call.Arguments.Select(LiftExpression)], null, null, null);
            case IndexExpressionSyntax index:
                return new BoundIndex(
                    node.Node, null,
                    index.Collection is { } collection ? LiftExpression(collection) : MissingExpr(node.Location),
                    index.Index is { } idx ? LiftExpression(idx) : MissingExpr(node.Location));
            case FieldAssignmentSyntax field:
                return LiftFieldInit(field);
            case IndexedFieldAssignmentSyntax indexed:
                return new BoundIndexedFieldUpdate(
                    node.Node, null,
                    [.. indexed.Segments.Select(segment => new BoundPathSegment(
                        segment.Node, segment.FieldName ?? "",
                        segment.Index is null ? null : LiftExpression(segment.Index)))],
                    indexed.Value is { } indexedVal ? LiftExpression(indexedVal) : MissingExpr(node.Location));
            case WithExpressionSyntax with:
                return new BoundWith(
                    node.Node, null,
                    with.Base is { } baseExpr ? LiftExpression(baseExpr) : MissingExpr(node.Location),
                    [.. with.Assignments.Select(LiftExpression)]);
            case MatchExpressionSyntax match:
                return new BoundMatch(
                    node.Node, null,
                    match.Subject is { } subject ? LiftExpression(subject) : MissingExpr(node.Location),
                    [.. match.Arms.Select(arm => new BoundMatchArm(
                        arm.Node,
                        arm.Pattern is { } pat
                            ? LiftPattern(pat)
                            : new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = arm.Location },
                        arm.Guard is null ? null : LiftExpression(arm.Guard),
                        arm.Body is { } body ? LiftExpression(body) : MissingExpr(arm.Location)))],
                    MatchArmSubsumption.DecisionOf(match, null));
            case TableExpressionSyntax table:
                return new BoundTable(
                    node.Node, null,
                    [.. table.InputVars.Select(LiftExpression)],
                    [.. table.Rows.Select(row => new BoundTableRow(
                        row.Node,
                        [.. row.Patterns.Select(LiftPattern)],
                        row.Result is { } res ? LiftExpression(res) : MissingExpr(row.Location)))]);
            case ConstructExpressionSyntax { Type.Name: "Map" } map when map.Assignments.All(assignment => assignment.IsMapEntry):
                return new BoundMap(
                    node.Node, null,
                    LiftTypeRef(map.Type, node.Location),
                    [.. map.Assignments.Select(LiftFieldInit)]);
            case ConstructExpressionSyntax construct:
                return new BoundRecord(
                    node.Node, null,
                    LiftTypeRef(construct.Type, node.Location),
                    [.. construct.Assignments.Select(LiftFieldInit)],
                    construct.Bare);
            case SomeExpressionSyntax some:
                return new BoundSome(
                    node.Node, null,
                    some.Value is { } someVal ? LiftExpression(someVal) : MissingExpr(node.Location));
            case SomePatternSyntax some:
                return new BoundSome(
                    node.Node, null,
                    some.Value is { } patSomeVal ? LiftExpression(patSomeVal) : MissingExpr(node.Location));
            case NoneExpressionSyntax or NonePatternSyntax:
                return new BoundNone(node.Node, null);
            case TernaryExpressionSyntax conditional:
                return new BoundConditional(
                    node.Node, null,
                    conditional.Condition is { } cond ? LiftExpression(cond) : MissingExpr(node.Location),
                    conditional.ThenBranch is { } thenBranch ? LiftExpression(thenBranch) : MissingExpr(node.Location),
                    conditional.ElseBranch is { } elseBranch ? LiftExpression(elseBranch) : MissingExpr(node.Location));
            case ListExpressionSyntax list:
                return new BoundList(node.Node, null, [.. list.Elements.Select(LiftExpression)]);
            case ListPatternSyntax list:
                return new BoundList(node.Node, null, [.. list.Elements.Select(LiftExpression)]);
            case VerifyFactSequenceSyntax seq:
                return new BoundList(node.Node, null, [.. seq.Elements.Select(LiftExpression)]);
            case LambdaExpressionSyntax lambda:
                return new BoundLambda(
                    node.Node, null, BoundLambda.Untyped(lambda.Parameters),
                    lambda.Body is { } body ? LiftExpression(body) : MissingExpr(node.Location));
            case RoundedExpressionSyntax rounded:
                return new BoundRounded(
                    node.Node, null,
                    rounded.Operand is { } op ? LiftExpression(op) : MissingExpr(node.Location),
                    rounded.RoundingMode ?? "", rounded.DecimalPlaces,
                    rounded.Increment is null ? null : LiftExpression(rounded.Increment));
            case BlockSyntax block:
                return LiftBlock(block);
            case ExpressionStatementSyntax { Expression: var value }:
                return new BoundBlock(node.Node, null, [], value is null ? null : LiftExpression(value));
            case LetStatementSyntax or ReturnStatementSyntax or RejectStatementSyntax or EmitStatementSyntax or IfStatementSyntax:
                return new BoundBlock(node.Node, null, [LiftStatement(node)], null);
            default:
                return new BoundErrorExpr(node.Node, null, [.. SyntaxWalk.Children(node).Select(LiftExpression)]);
        }
    }

    private static SyntaxView UnwrapParens(SyntaxView view)
    {
        while (true)
        {
            if (view is ParenthesizedExpressionSyntax { Expression: { } innerExpr })
                view = innerExpr;
            else if (view is ParenthesizedPatternSyntax { Pattern: { } innerPat })
                view = innerPat;
            else
                return view;
        }
    }

    private static BoundFieldInit LiftFieldInit(FieldAssignmentSyntax field) =>
        new(
            field.Node, null, [.. field.Path],
            field.Key is null ? null : LiftExpression(field.Key),
            field.Value is { } val ? LiftExpression(val) : MissingExpr(field.Location));

    private static BoundTypeRef LiftTypeRef(TypeReferenceSyntax? type, SourceLocation fallback) =>
        type is not null
            ? new BoundTypeRef(type.Node, null)
            : new BoundTypeRef(Synthesis.NoSyntax, null)
            {
                Synthesized = true,
                SynthesizedAt = fallback,
            };

    private static BoundBlock LiftBlock(BlockSyntax block) =>
        new(
            block.Node, null,
            [.. block.Statements.Select(LiftStatement)],
            null);

    private static BoundStmt LiftStatement(SyntaxView statement) => statement switch
    {
        LetStatementSyntax let => new BoundLet(
            let.Node, let.Name ?? "",
            let.TypeAnnotation is null ? null : LiftTypeRef(let.TypeAnnotation, let.Location),
            let.Value is { } val ? LiftExpression(val) : MissingExpr(let.Location), null),
        ReturnStatementSyntax @return => new BoundReturn(
            @return.Node, @return.Value is { } val ? LiftExpression(val) : MissingExpr(@return.Location)),
        RejectStatementSyntax reject => new BoundReject(
            reject.Node, reject.Error is { } err ? LiftExpression(err) : MissingExpr(reject.Location)),
        EmitStatementSyntax emit => new BoundEmit(
            emit.Node, emit.Event is { } ev ? LiftExpression(ev) : MissingExpr(emit.Location)),
        IfStatementSyntax @if => new BoundIf(
            @if.Node,
            @if.Condition is { } cond ? LiftExpression(cond) : MissingExpr(@if.Location),
            @if.ThenBlock is { } thenBlock ? LiftBlock(thenBlock) : EmptyBlock(@if.Location),
            @if.ElseBlock is { } elseBlock
                ? LiftBlock(elseBlock)
                : @if.ElseIf is { } elseIf
                    ? new BoundBlock(Synthesis.NoSyntax, null, [LiftStatement(elseIf)], null)
                    {
                        Synthesized = true,
                        SynthesizedAt = elseIf.Location,
                        SynthesizedEnd = elseIf.End,
                    }
                    : null),
        ExpressionStatementSyntax expression => new BoundExpressionStatement(
            expression.Node, expression.Expression is { } expr ? LiftExpression(expr) : MissingExpr(expression.Location)),
        _ => new BoundExpressionStatement(statement.Node, LiftExpression(statement)),
    };

    private static BoundPattern LiftPattern(SyntaxView pattern)
    {
        pattern = UnwrapParens(pattern);
        switch (pattern)
        {
            case WildcardPatternSyntax:
                return new BoundWildcardPattern(pattern.Node, null, null);
            case NamePatternSyntax { Name: "_" }:
                return new BoundWildcardPattern(pattern.Node, null, null);
            case NamePatternSyntax id when HirReader.IsValueName(id.Name ?? ""):
                return new BoundBinderPattern(pattern.Node, null, null, id.Name ?? "", null);
            case NamePatternSyntax id:
                return new BoundVariantPattern(pattern.Node, null, null, id.Name ?? "", null, null, []);
            case NameExpressionSyntax { Name: "_" }:
                return new BoundWildcardPattern(pattern.Node, null, null);
            case NameExpressionSyntax id when HirReader.IsValueName(id.Name ?? ""):
                return new BoundBinderPattern(pattern.Node, null, null, id.Name ?? "", null);
            case NameExpressionSyntax id:
                return new BoundVariantPattern(pattern.Node, null, null, id.Name ?? "", null, null, []);
            case CasePatternSyntax { Parts.Count: > 0 } c:
                return new BoundVariantPattern(pattern.Node, null, null, c.Parts[c.Parts.Count - 1], null, null, []);
            case QualifiedNameExpressionSyntax { Parts.Count: > 0 } path:
                return new BoundVariantPattern(pattern.Node, null, null, path.Parts[path.Parts.Count - 1], null, null, []);
            case CasePayloadPatternSyntax payload:
                return new BoundVariantPattern(
                    pattern.Node, null, null, MatchArmSubsumption.VariantName(payload) ?? HirBinder.CaseName(payload.Target), null,
                    payload.Target is { } target ? LiftExpression(target) : null,
                    [.. payload.Arguments.Select(LiftPattern)]);
            case CallExpressionSyntax call:
                return new BoundVariantPattern(
                    pattern.Node, null, null, MatchArmSubsumption.VariantName(call) ?? HirBinder.CaseName(call.Target), null,
                    call.Target is { } callTarget ? LiftExpression(callTarget) : null,
                    [.. call.Arguments.Select(LiftPattern)]);
            case RecordPatternSyntax record:
                return new BoundRecordPattern(
                    pattern.Node, null, null,
                    record.Type is null ? null : LiftTypeRef(record.Type, pattern.Location),
                    [.. record.Fields.Select(LiftPatternField)]);
            case ConstructExpressionSyntax construct:
                return new BoundRecordPattern(
                    pattern.Node, null, null,
                    construct.Bare ? null : LiftTypeRef(construct.Type, pattern.Location),
                    [.. construct.Assignments.Select(LiftPatternField)]);
            case SomePatternSyntax some:
                return new BoundSomePattern(
                    pattern.Node, null, null,
                    some.Value is { } val
                        ? LiftPattern(val)
                        : new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = pattern.Location });
            case SomeExpressionSyntax some:
                return new BoundSomePattern(
                    pattern.Node, null, null,
                    some.Value is { } exprVal
                        ? LiftPattern(exprVal)
                        : new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = pattern.Location });
            case NonePatternSyntax or NoneExpressionSyntax:
                return new BoundNonePattern(pattern.Node, null, null);
            case LiteralPatternSyntax or LiteralExpressionSyntax
                or UnaryExpressionSyntax { Operand: LiteralExpressionSyntax }
                or UnaryPatternSyntax { Operand: LiteralPatternSyntax }:
                return new BoundLiteralPattern(pattern.Node, null, null, LiftExpression(pattern));
            case ComparisonPatternSyntax comparison:
                return new BoundComparisonPattern(
                    pattern.Node, null, null,
                    new BoundUnresolvedReference(Synthesis.NoSyntax, null, "_") { Synthesized = true, SynthesizedAt = pattern.Location },
                    comparison.Operator ?? "",
                    comparison.Right is { } right ? LiftExpression(right) : MissingExpr(pattern.Location));
            case BinaryExpressionSyntax { Operator: ">" or ">=" or "<" or "<=" } comparison:
                return new BoundComparisonPattern(
                    pattern.Node, null, null,
                    comparison.Left is { } left ? LiftExpression(left) : MissingExpr(pattern.Location),
                    comparison.Operator ?? "",
                    comparison.Right is { } binRight ? LiftExpression(binRight) : MissingExpr(pattern.Location));
            case BoundCasePatternSyntax binding:
            {
                BoundPattern inner = binding.Arguments is { } bArgs
                    ? new BoundVariantPattern(
                        pattern.Node, null, null,
                        MatchArmSubsumption.VariantName(binding) ?? HirBinder.CaseName(binding.Case),
                        null,
                        binding.Case is { } ct ? LiftExpression(ct) : null,
                        [.. bArgs.Select(LiftPattern)])
                    : binding.Fields is { } bFields
                        ? new BoundRecordPattern(
                            pattern.Node, null, null, null,
                            [.. bFields.Select(LiftPatternField)])
                        : binding.Case is { } innerCase
                            ? LiftPattern(innerCase)
                            : new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = pattern.Location };
                var binder = new BoundBinderPattern(Synthesis.NoSyntax, null, null, binding.Name ?? "", null)
                {
                    Synthesized = true,
                    SynthesizedAt = binding.NameLocation ?? binding.Location,
                };
                return new BoundAsPattern(pattern.Node, null, null, inner, binder);
            }
            case TypeCasePatternSyntax typeCase:
                return new BoundTypeCasePattern(pattern.Node, null, null, LiftTypeRef(typeCase.Type, pattern.Location));
            case FieldAssignmentSyntax { Value: { } assigned }:
                return LiftPattern(assigned);
            default:
                return new BoundValuePattern(pattern.Node, null, null, LiftExpression(pattern));
        }
    }

    private static BoundRecordPatternField LiftPatternField(FieldAssignmentSyntax field) =>
        new(
            field.Node, [.. field.Path],
            field.Value is { } val
                ? LiftPattern(val)
                : new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = field.Location });

    private static BoundErrorExpr MissingExpr(SourceLocation location) =>
        new(Synthesis.NoSyntax, null, [])
        {
            Synthesized = true,
            SynthesizedAt = location,
        };

    private static BoundBlock EmptyBlock(SourceLocation location) =>
        new(Synthesis.NoSyntax, null, [], null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };

    private static Dictionary<SyntaxNode, SyntaxView> ClaimFilters(ParsedModule module)
    {
        var filters = new Dictionary<SyntaxNode, SyntaxView>(ByIdentity.Instance);
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return filters;
        var blocks = syntax.Declarations.SelectMany(declaration => declaration switch
        {
            FunctionDeclarationSyntax function => function.ForallBlocks,
            RecordDeclarationSyntax { Transitions: { } transitions } => transitions.ForallBlocks,
            UnionDeclarationSyntax { Transitions: { } transitions } => transitions.ForallBlocks,
            _ => (IReadOnlyList<ForallBlockSyntax>)[],
        });
        foreach (var block in blocks)
        {
            if (block.Where is null) continue;
            foreach (var assertion in block.Assertions)
                foreach (var root in ExpressionRootEnumerator.RootsOf(assertion))
                    filters[root.Node.Node] = block.Where;
        }
        return filters;
    }

    private sealed class Collector(ISet<SyntaxNode> present, ISet<BoundExpr>? byName) : GuardFlow.Visitor
    {
        public override void Node(BoundNode node, IReadOnlyList<BoundExpr> facts)
        {
            if (node is BoundReference or BoundPath or BoundMemberAccess
                && facts.Count > 0 && ProvesBound((BoundExpr)node, facts, byName))
                present.Add(node.Syntax);
        }

        public override IEnumerable<BoundExpr> Bound(BoundLet let, IReadOnlyList<BoundExpr> facts) =>
            HoldsValue(let, facts, byName);
    }

    private sealed class ByIdentity : IEqualityComparer<SyntaxNode>
    {
        public static readonly ByIdentity Instance = new();
        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(SyntaxNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private sealed class ByBoundIdentity : IEqualityComparer<BoundExpr>
    {
        public static readonly ByBoundIdentity Instance = new();
        public bool Equals(BoundExpr? x, BoundExpr? y) => ReferenceEquals(x, y);
        public int GetHashCode(BoundExpr obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
