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
    internal static ISet<AstNode> PresentReads(ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var present = new HashSet<AstNode>(ByIdentity.Instance);
        foreach (var (root, facts, byName) in Roots(module, modules))
            GuardFlow.Walk(root.Node, facts, new Collector(present, byName));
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
                    entry.AddRange(guard.Negated ? FactsOfNegated(boundGuard) : FactsOf(boundGuard));
                }
                facts = entry;
            }

            // A read of `.Value` through `self` reads a field by its name, which no entry guard's presence test
            // states as the read it is; it is not checked here.
            var byName = readsByName && facts.Count > 0
                ? new HashSet<BoundExpr>(facts, ByBoundIdentity.Instance)
                : null;
            if (claimFilter is not null)
                facts = ConcatBound(facts, FactsOf(claimFilter));

            WalkBound(root, facts, hir.ScopeAt(root), hir, byName, readsByName, diagnostics);
        }

        return diagnostics;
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
        var fromState = wholeRecord ? TransitionFacts.FromStateOf(row.Written) : null;
        foreach (var input in row.Inputs)
        {
            if (fromState is not null && ReferenceEquals(input.Syntax, fromState))
                continue;
            yield return input.Value;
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

    private static void WalkBound(
        BoundNode node,
        IReadOnlyList<BoundExpr> facts,
        BoundScope? scope,
        BoundModule hir,
        ISet<BoundExpr>? byName,
        bool readsByName,
        List<Diagnostic> diagnostics)
    {
        if (node is BoundConversion conv)
        {
            WalkBound(conv.Operand, facts, scope, hir, byName, readsByName, diagnostics);
            return;
        }
        if (node is BoundLanding landing)
        {
            WalkBound(landing.Operand, facts, scope, hir, byName, readsByName, diagnostics);
            return;
        }
        if (node is BoundPresentRead present)
        {
            WalkBound(present.Operand, facts, scope, hir, byName, readsByName, diagnostics);
            return;
        }

        var currentScope = hir.ScopeAt(node) ?? scope;
        CheckValueRead(node, facts, currentScope, hir, byName, readsByName, diagnostics);

        switch (node)
        {
            case BoundBlock block:
                WalkBoundBlock(block, facts, currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundConditional ife:
                WalkBound(ife.Condition, facts, currentScope, hir, byName, readsByName, diagnostics);
                WalkBound(ife.Then, ConcatBound(facts, FactsOf(ife.Condition)), currentScope, hir, byName, readsByName, diagnostics);
                WalkBound(ife.Else, ConcatBound(facts, FactsOfNegated(ife.Condition)), currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundMatch match:
                WalkBound(match.Subject, facts, currentScope, hir, byName, readsByName, diagnostics);
                foreach (var arm in match.Arms)
                {
                    var inside = DropShadowed(facts, arm.Pattern.Binders.Select(b => b.Name));
                    if (arm.Guard is { } guard)
                    {
                        WalkBound(guard, inside, currentScope, hir, byName, readsByName, diagnostics);
                        WalkBound(arm.Body, ConcatBound(inside, FactsOf(guard)), currentScope, hir, byName, readsByName, diagnostics);
                    }
                    else
                    {
                        WalkBound(arm.Body, inside, currentScope, hir, byName, readsByName, diagnostics);
                    }
                }
                return;
            case BoundTable table:
                foreach (var input in table.Inputs)
                    WalkBound(input, facts, currentScope, hir, byName, readsByName, diagnostics);
                foreach (var row in table.Rows)
                {
                    var bound = row.Patterns.SelectMany(p => p.Binders.Select(b => b.Name));
                    WalkBound(row.Result, DropShadowed(facts, bound), currentScope, hir, byName, readsByName, diagnostics);
                }
                return;
            case BoundLambda lambda:
                WalkBound(lambda.Body, DropShadowed(facts, [lambda.Parameter]), currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundBinary { Operator: "&&" } conj:
                WalkBound(conj.Left, facts, currentScope, hir, byName, readsByName, diagnostics);
                WalkBound(conj.Right, ConcatBound(facts, FactsOf(conj.Left)), currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundBinary { Operator: "||" } disj:
                WalkBound(disj.Left, facts, currentScope, hir, byName, readsByName, diagnostics);
                WalkBound(disj.Right, ConcatBound(facts, FactsOfNegated(disj.Left)), currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundLet let:
                WalkBound(let.Value, facts, currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundReturn ret:
                WalkBound(ret.Value, facts, currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundReject rej:
                WalkBound(rej.Error, facts, currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundEmit emit:
                WalkBound(emit.Event, facts, currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundExpressionStatement es:
                WalkBound(es.Expression, facts, currentScope, hir, byName, readsByName, diagnostics);
                return;
            case BoundIf ifs:
                WalkBound(ifs.Condition, facts, currentScope, hir, byName, readsByName, diagnostics);
                WalkBoundBlock(ifs.Then, ConcatBound(facts, FactsOf(ifs.Condition)), currentScope, hir, byName, readsByName, diagnostics);
                if (ifs.Else is { } elseBlock)
                    WalkBoundBlock(elseBlock, ConcatBound(facts, FactsOfNegated(ifs.Condition)), currentScope, hir, byName, readsByName, diagnostics);
                return;
        }

        foreach (var child in HirWalk.EvaluatedChildren(node))
            WalkBound(child, facts, currentScope, hir, byName, readsByName, diagnostics);
    }

    private static void WalkBoundBlock(
        BoundBlock block,
        IReadOnlyList<BoundExpr> facts,
        BoundScope? scope,
        BoundModule hir,
        ISet<BoundExpr>? byName,
        bool readsByName,
        List<Diagnostic> diagnostics)
    {
        var current = new List<BoundExpr>(facts);
        foreach (var stmt in block.Statements)
        {
            WalkBound(stmt, current, scope, hir, byName, readsByName, diagnostics);

            if (stmt is BoundIf { Else: null } guard && Diverges(guard.Then))
                current.AddRange(FactsOfNegated(guard.Condition));

            if (stmt is BoundLet let)
            {
                var bound = HoldsValueBound(let, current, byName);
                current = new List<BoundExpr>(DropShadowed(current, [let.Name]));
                if (bound is not null)
                    current.Add(bound);
            }
        }

        if (block.Result is { } result)
            WalkBound(result, current, scope, hir, byName, readsByName, diagnostics);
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
                || selfCandidate.Syntax is QualifiedIdentifierExpr { Parts: ["self", "Value"] });

        if (!isMemberValue && !isPathValue && !isSelfValue)
            return;

        if (readsByName && ReadsThroughSelfBound(node))
            return;

        if (MemberSpellings.ReadsAfterASpellingReport(
                node.Syntax, called => QualifiedCallReadsAValue(called, hir, scope)))
            return;

        var analysis = hir.Analysis;
        switch (node)
        {
            case BoundMemberAccess { Member: "Value" } member:
                if (member.Syntax is QualifiedIdentifierExpr dotted
                    && ColorColorCalls.VariantAndWrapperMember(dotted.Parts, HeadType(scope, dotted.Parts[0]), analysis))
                    return;
                if (WrapperOf(ReceiverTypeOf(member.Object, hir, scope), analysis) is { } wrapper
                    && (wrapper != "Option" || !ProvesBound(member.Object, facts, byName)))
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
                    var at = selfVal.Syntax switch
                    {
                        MemberAccessExpr m => MemberSpellings.NameLocation(m),
                        QualifiedIdentifierExpr q => MemberSpellings.NameLocation(q, 1),
                        _ => selfVal.Location,
                    };
                    diagnostics.Add(UnwrapRefusedText(selfWrapper, "self", isPath: true, at));
                }
                break;
        }
    }

    private static bool QualifiedCallReadsAValue(
        QualifiedIdentifierExpr called, BoundModule hir, BoundScope? scope)
    {
        var head = called.Parts[0];
        if (scope is not null
            && (scope.Types.ContainsKey(head)
                || scope.BoundTypes.ContainsKey(head)
                || scope.Binders.Contains(head)))
        {
            return true;
        }
        if (called.Parts.Count < 3)
            return false;
        return hir.PathPrefixTypeOf(called, called.Parts.Count - 1) is not null
            || hir.PathValueRootOf(called) is not null;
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

    private static SourceLocation MemberLocation(BoundMemberAccess member) => member.Syntax switch
    {
        MemberAccessExpr written => MemberSpellings.NameLocation(written),
        QualifiedIdentifierExpr path => MemberSpellings.NameLocation(path, path.Parts.Count - 1),
        _ => member.Location,
    };

    private static SourceLocation PathMemberLocation(BoundPath path, int index) =>
        path.Syntax is QualifiedIdentifierExpr written
            ? MemberSpellings.NameLocation(written, index)
            : new(path.Location.Line,
                path.Location.Column + path.Parts.Take(index).Sum(part => part.Length + 1));

    private static Diagnostic UnwrapRefusedBound(string wrapper, BoundExpr receiver, SourceLocation location)
    {
        var unwrapped = HirBinder.Unwrap(receiver);
        var spelled = Formatter.FormatExpression(AstFragmentText.Expression(unwrapped.Syntax));
        return UnwrapRefusedText(wrapper, spelled, BoundParts(unwrapped) is not null, location);
    }

    internal static Diagnostic UnwrapRefused(string wrapper, AstNode receiver, SourceLocation location)
    {
        var spelled = Formatter.FormatExpression(AstFragmentText.Expression(receiver));
        return UnwrapRefusedText(wrapper, spelled, Parts(receiver) is not null, location);
    }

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

    private static bool ProvesBound(BoundExpr read, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName)
    {
        var unwrapped = HirBinder.Unwrap(read);
        if (unwrapped is BoundSome)
            return true;
        return BoundParts(unwrapped) is { } readParts && ProvesPath(readParts, facts, byName);
    }

    private static bool ProvesPath(IReadOnlyList<string> readParts, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName) =>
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
        BoundReference { Syntax: QualifiedIdentifierExpr { Parts: ["self", var field] } } =>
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
        BoundReference { Syntax: QualifiedIdentifierExpr { Parts: ["self", _] } } => true,
        BoundPath { Parts.Length: >= 2 } path when path.Parts[0] == "self" => true,
        _ => HirWalk.Children(node).Any(ReadsThroughSelfBound),
    };

    private static BoundBinary? HoldsValueBound(BoundLet let, IReadOnlyList<BoundExpr> facts, ISet<BoundExpr>? byName) =>
        ProvesBound(let.Value, facts, byName)
            ? new BoundBinary(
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
            }
            : null;

    private static IReadOnlyList<BoundExpr> FactsOf(BoundExpr cond) => HirBinder.Unwrap(cond) switch
    {
        BoundBinary { Operator: "&&" } bin => FactsOf(bin.Left).Concat(FactsOf(bin.Right)).ToList(),
        BoundUnary { Operator: "!" } not => FactsOfNegated(not.Operand),
        BoundBinary { Operator: "||" } => [],
        var unwrapped => [unwrapped],
    };

    private static IReadOnlyList<BoundExpr> FactsOfNegated(BoundExpr cond) => HirBinder.Unwrap(cond) switch
    {
        BoundBinary cmp when Flip(cmp.Operator) is { } flipped => [cmp with { Operator = flipped }],
        BoundUnary { Operator: "!" } not => FactsOf(not.Operand),
        BoundBinary { Operator: "||" } bin => FactsOfNegated(bin.Left).Concat(FactsOfNegated(bin.Right)).ToList(),
        _ => [],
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

    private static bool Diverges(BoundBlock block)
    {
        if (block.Result is not null || block.Statements.Length == 0)
            return false;
        return block.Statements[^1] switch
        {
            BoundReturn or BoundReject => true,
            BoundIf { Else: { } elseBlock } ifs => Diverges(ifs.Then) && Diverges(elseBlock),
            _ => false,
        };
    }

    private static IReadOnlyList<BoundExpr> DropShadowed(
        IReadOnlyList<BoundExpr> facts, IEnumerable<string> bound)
    {
        var names = new List<string>(bound);
        if (names.Count == 0 || facts.Count == 0) return facts;
        var kept = new List<BoundExpr>(facts.Count);
        foreach (var fact in facts)
        {
            var shadowed = false;
            foreach (var name in names)
                if (ReferencesName(fact, name)) { shadowed = true; break; }
            if (!shadowed) kept.Add(fact);
        }
        return kept;
    }

    private static bool ReferencesName(BoundNode node, string name)
    {
        foreach (var current in HirWalk.DescendantsAndSelf(node))
        {
            switch (current)
            {
                case BoundFieldReference { WrittenWithSelf: true }:
                case BoundReference { SelfObject: not null }:
                case BoundReference { Syntax: QualifiedIdentifierExpr { Parts: ["self", _] } }:
                    if (string.Equals("self", name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundReference reference:
                    if (string.Equals(reference.Name, name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundPath { Parts.Length: > 0 } path:
                    if (string.Equals(path.Parts[0], name, StringComparison.Ordinal))
                        return true;
                    break;
            }
        }
        return false;
    }

    private static IReadOnlyList<BoundExpr> ConcatBound(IReadOnlyList<BoundExpr> a, IReadOnlyList<BoundExpr> b)
    {
        if (b.Count == 0) return a;
        var list = new List<BoundExpr>(a);
        list.AddRange(b);
        return list;
    }

    /// <summary>Whether one of <paramref name="facts"/> proves that <paramref name="read"/> holds a value. A fact in
    /// <paramref name="byName"/> reads <c>self.Field</c> as the field <c>Field</c>.</summary>
    internal static bool Proves(AstNode read, IReadOnlyList<AstNode> facts, ISet<AstNode>? byName = null) =>
        read is SomeExpr
        || facts.Any(fact => fact is BinaryExpr comparison && Proves(read, comparison, byName?.Contains(fact) == true));

    private static bool Proves(AstNode read, BinaryExpr comparison, bool byName) => comparison.Operator switch
    {
        "!=" => SameRead(comparison.Left, read, byName) && IsNone(comparison.Right)
             || SameRead(comparison.Right, read, byName) && IsNone(comparison.Left),
        "==" => SameRead(comparison.Left, read, byName) && comparison.Right is SomeExpr
             || SameRead(comparison.Right, read, byName) && comparison.Left is SomeExpr,
        _ => false,
    };

    private static bool IsNone(AstNode node) => node is NoneExpr or LiteralExpr { Kind: LiteralKind.None };

    private static bool SameRead(AstNode fact, AstNode read, bool byName) =>
        Parts(fact, byName) is { } left && Parts(read) is { } right && left.SequenceEqual(right);

    private static IReadOnlyList<string>? Parts(AstNode node, bool byName = false) => node switch
    {
        _ when byName && SelfFieldReads.PathOf(node) is { } field => field,
        IdentifierExpr id => [id.Name],
        QualifiedIdentifierExpr path => path.Parts,
        MemberAccessExpr member when Parts(member.Object, byName) is { } head => [.. head, member.MemberName],
        _ => null,
    };

    /// <summary>Each expression root of <paramref name="module"/> with the facts that hold on entry to it, and those
    /// of them that read <c>self.Field</c> as the field <c>Field</c>.</summary>
    internal static IEnumerable<(ExpressionRoot Root, IReadOnlyList<AstNode> Facts, ISet<AstNode>? ByName)> Roots(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var codeRoots = CodeRootEnumerator.Enumerate(module, modules, boundaryParser: true).ToList();
        var filters = ClaimFilters(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, modules))
        {
            var facts = GuardFlow.EntryGuards(root, codeRoots);
            var byName = GuardFlow.EntryGuardsReadSelfFieldsByName(root) && facts.Count > 0
                ? new HashSet<AstNode>(facts, ByIdentity.Instance)
                : null;
            if (filters.TryGetValue(root.Node, out var where))
                facts = GuardFlow.Concat(facts, GuardFlow.FactsOf(where));
            yield return (root, facts, byName);
        }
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

    private sealed class Collector(ISet<AstNode> present, ISet<AstNode>? byName) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (node is IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr
                && facts.Count > 0 && Proves(node, facts, byName))
                present.Add(node);
        }

        public override IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) =>
            HoldsValue(let, facts, byName);
    }

    internal static IEnumerable<AstNode> HoldsValue(
        LetStatement let, IReadOnlyList<AstNode> facts, ISet<AstNode>? byName = null) =>
        Proves(let.Value, facts, byName)
            ? [new BinaryExpr(new IdentifierExpr(let.Name, let.Location), "!=", new NoneExpr(let.Location), let.Location)]
            : [];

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
