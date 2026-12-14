using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class OptionPresence
{
    internal static ISet<AstNode> PresentReads(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules, TransitionFold? fold = null)
    {
        var present = new HashSet<AstNode>(ByIdentity.Instance);
        foreach (var (root, facts, byName) in Roots(module, modules, fold))
            GuardFlow.Walk(root, facts, new Collector(present, byName));
        return present;
    }

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis) =>
        Analyze(HirBinder.BindOver(module, analysis));

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var codeRoots = new Dictionary<AstNode, CodeRoot>(ByIdentity.Instance);
        foreach (var codeRoot in CodeRootEnumerator.Enumerate(analysis.Module, analysis.BuiltOver, boundaryParser: true))
            if (!codeRoots.ContainsKey(codeRoot.Node))
                codeRoots[codeRoot.Node] = codeRoot;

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
                    var boundGuard = hir.Bind(guard.Node);
                    entry.AddRange(guard.Negated ? GuardFlow.FactsOfNegated(boundGuard) : GuardFlow.FactsOf(boundGuard));
                }
                facts = entry;
            }

            // A read of `.Value` through `self` reads a field by its name, which no entry guard's presence test
            // states as the read it is; it is not checked here.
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
        foreach (var decl in hir.Declarations)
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
                    foreach (var param in fn.Parameters)
                        foreach (var root in TagRoots(param.Tags))
                            yield return (root, null, true);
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
                    foreach (var field in record.Fields)
                        foreach (var root in TagRoots(field.Tags))
                            yield return (root, null, true);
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

        foreach (var entry in transitions.Entries)
            foreach (var param in entry.Parameters)
                foreach (var root in TagRoots(param.Tags))
                    yield return (root, null, true);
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
        foreach (var update in arrow.Updates)
            yield return update.Value;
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
        if (expected.TaggedWith is { } tags)
            foreach (var root in TagRoots(tags))
                yield return root;
    }

    private static IEnumerable<BoundNode> TagRoots(IEnumerable<BoundTag> tags)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Arguments)
                yield return arg.Value;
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

        if (readsByName && ReadsThroughSelfBound(node))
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
                    && (wrapper != "Option" || !ProvesBound(member.Object, facts, byName)))
                {
                    diagnostics.Add(UnwrapRefusedBound(wrapper, member.Object, MemberLocation(member), hir));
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
                    if (pathWrapper != "Option" || !ProvesPath(receiverParts, facts, byName))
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

    private static Diagnostic UnwrapRefusedBound(string wrapper, BoundExpr receiver, SourceLocation location, BoundModule hir)
    {
        var unwrapped = HirBinder.Unwrap(receiver);
        var spelled = TryFormatExpression(hir, unwrapped)
            ?? Formatter.FormatExpression(Mutation.AstShape.Format(unwrapped));
        return UnwrapRefusedText(wrapper, spelled, BoundParts(unwrapped) is not null, location);
    }

    private static string? TryFormatExpression(BoundModule hir, BoundExpr expr) =>
        !expr.Synthesized
        && hir.Syntax.SyntaxTree?.AstMap is { } map
        && map.NodeOf(expr.Syntax) is { } syntax
        && !map.IsDesugared(expr.Syntax)
            ? Formatter.FormatExpressionNode(syntax)
            : null;

    private static Diagnostic UnwrapRefusedText(string wrapper, string spelled, bool isPath, SourceLocation location)
    {
        var message = wrapper != "Option"
            ? $"`{spelled}.Value` throws when `{spelled}` holds an error. A `Result` has no `.Value`; pass it on whole."
            : $"`{spelled}.Value` throws when `{spelled}` is `None`, and no guard rules that out here. "
              + (!isPath
                  ? $"Name it first, as `let x = {spelled};`, then rule out `None` with `if (x == None) {{ return …; }}` "
                    + "and read `x` itself as its value, or match `Some(x)`."
                  : $"Rule it out first, as `if ({spelled} == None) {{ return …; }}`, then read `{spelled}` itself "
                    + "as its value, or match `Some(x)`.");
        return new(DiagnosticCodes.UnwrapRefused, message, DiagnosticSeverity.Error, location);
    }

    internal static bool ProvesBound(BoundExpr read, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName = null)
    {
        var unwrapped = HirBinder.Unwrap(read);
        if (unwrapped is BoundSome)
            return true;
        return BoundParts(unwrapped) is { } readParts && ProvesPath(readParts, facts, byName);
    }

    internal static bool ProvesPath(IReadOnlyList<string> readParts, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName = null) =>
        facts.Any(fact => HirBinder.Unwrap(fact) is BoundBinary cmp
            && ProvesPathComparison(readParts, cmp, byName?.Contains(fact) == true));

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

    private static bool ReadsThroughSelfBound(BoundNode node) => node switch
    {
        BoundFieldReference { WrittenWithSelf: true } => true,
        BoundReference { SelfObject: not null } => true,
        BoundReference when node.WrittenPath is ["self", _] => true,
        BoundPath { Parts.Length: >= 2 } path when path.Parts[0] == "self" => true,
        _ => HirWalk.Children(node).Any(ReadsThroughSelfBound),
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
    internal static IEnumerable<(BoundNode Root, IReadOnlyList<BoundExpr> Facts, ISet<BoundExpr>? ByName)> Roots(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules, TransitionFold? fold = null)
    {
        var unbound = new UnboundHir(null);
        var codeRoots = CodeRootEnumerator.Enumerate(module, modules, boundaryParser: true, fold: fold).ToList();
        var filters = ClaimFilters(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, modules, fold: fold))
        {
            IReadOnlyList<BoundExpr> facts = EntryGuards(root, codeRoots, unbound);
            var byName = !root.Scope.ContainsKey("self") && facts.Count > 0
                ? new HashSet<BoundExpr>(facts, ByBoundIdentity.Instance)
                : null;
            if (filters.TryGetValue(root.Node, out var where))
                facts = GuardFlow.Concat(facts, GuardFlow.FactsOf(unbound.Expression(where)));
            yield return (unbound.Expression(root.Node), facts, byName);
        }
    }

    private static List<BoundExpr> EntryGuards(
        ExpressionRoot expressionRoot, IReadOnlyList<CodeRoot> codeRoots, UnboundHir unbound)
    {
        foreach (var root in codeRoots)
        {
            if (!ReferenceEquals(root.Node, expressionRoot.Node)) continue;
            var facts = new List<BoundExpr>();
            foreach (var guard in root.InitialGuards)
            {
                var boundGuard = unbound.Expression(guard.Node);
                facts.AddRange(guard.Negated ? GuardFlow.FactsOfNegated(boundGuard) : GuardFlow.FactsOf(boundGuard));
            }
            return facts;
        }
        return [];
    }

    private static Dictionary<AstNode, AstNode> ClaimFilters(ModuleDecl module)
    {
        var filters = new Dictionary<AstNode, AstNode>(ByIdentity.Instance);
        var blocks = module.Declarations.SelectMany(declaration => declaration switch
        {
            FunctionDecl function => function.ForallBlocks,
            ShapeDecl { Transitions: { } transitions } => transitions.ForallBlocks,
            EntityDecl { Transitions: { } transitions } => transitions.ForallBlocks,
            UnionDecl { Transitions: { } transitions } => transitions.ForallBlocks,
            _ => (IReadOnlyList<ForallBlock>)[],
        });
        foreach (var block in blocks)
        {
            if (block.Where is null) continue;
            foreach (var assertion in block.Assertions)
                foreach (var root in ExpressionRootEnumerator.RootsOf(assertion))
                    filters[root.Node] = block.Where;
        }
        return filters;
    }

    private sealed class Collector(ISet<AstNode> present, ISet<BoundExpr>? byName) : GuardFlow.Visitor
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

    private sealed class ByIdentity : IEqualityComparer<AstNode>
    {
        public static readonly ByIdentity Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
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
