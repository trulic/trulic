using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Unified analyzer for bytes/intrinsic receivers, temporal member calls,
/// advisory collection spellings, and function call arity.
/// </summary>
internal static class MemberCallAnalyzer
{
    private const int NamedCarriers = 6;

    internal static IReadOnlyList<Diagnostic> AnalyzePostRewrite(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        CheckBytesReceivers(hir, diagnostics);
        CheckIntrinsicReceivers(hir, diagnostics);
        CheckCollectionSpellings(hir, diagnostics);
        CheckCallArity(hir, diagnostics);
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> AnalyzeTemporalMembers(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRoots(hir))
        {
            foreach (var node in WalkExpressionNodes(root))
            {
                if (node is not BoundCall call) continue;
                if (ResolveTemporalCall(call, hir) is not (var receiverType, var receiverSyntax, var receiverLocation, var subject, var memberName))
                    continue;
                CheckTemporalCall(call, receiverType, receiverSyntax, receiverLocation, subject, memberName, hir, diagnostics);
            }
        }
        return diagnostics;
    }

    private static void CheckBytesReceivers(BoundModule hir, List<Diagnostic> diagnostics)
    {
        foreach (var entry in BytesMembers.Collect(hir.Analysis.Module, hir.Analysis))
        {
            if (!entry.Value.Refused) continue;
            if (entry.Value.Member is { Arity: 0 } value && IntrinsicMemberCalls.ZeroArgument(value.Name)) continue;
            var msg = entry.Value.Member is { } member
                ? $"'{member.Name}' on a 'Bytes' takes {ArgCount(member.Arity)}; this spelling passes {ArgCount(entry.Value.Arguments)}."
                : $"'{entry.Value.Name}' is not a member of 'Bytes'. A byte string is a binary value, "
                    + $"not a sequence to work through; it carries {string.Join(", ", BytesMembers.Names.OrderBy(n => n, StringComparer.Ordinal))}.";
            diagnostics.Add(new Diagnostic(DiagnosticCodes.BytesMemberReceiver, msg, DiagnosticSeverity.Error, entry.Key.Location));
        }
    }

    private static void CheckIntrinsicReceivers(BoundModule hir, List<Diagnostic> diagnostics)
    {
        foreach (var entry in IntrinsicReceivers.Collect(hir.Analysis.Module, hir.Analysis))
        {
            var r = entry.Value;
            var mapEntry = MapEntry.DescribeName(r.Declared, '\'');
            var subject = mapEntry
                ?? (string.Equals(r.Declared, r.Receiver, StringComparison.Ordinal)
                    ? $"'{r.Receiver}'"
                    : $"'{r.Declared}', an alias over '{r.Receiver}'");
            var carried = IntrinsicReceivers.MembersOf(r.Receiver);
            string msg;
            if (carried.Count == 0)
            {
                msg = $"'{r.Member}' is not a member of {subject}. "
                    + (mapEntry is null ? $"'{r.Receiver}'" : "An entry")
                    + " carries no intrinsic member; every value carries 'Text'.";
            }
            else
            {
                var carriedText = carried.Count <= NamedCarriers
                    ? string.Join(", ", carried)
                    : string.Join(", ", carried.Take(NamedCarriers)) + $" and {carried.Count - NamedCarriers} more (the reference lists them)";
                var suggestion = Suggestions.ClosestKeyword(r.Member, [.. carried])
                    ?? carried.FirstOrDefault(n => r.Member.Length != n.Length && (r.Member.Length > n.Length
                        ? r.Member.StartsWith(n, StringComparison.Ordinal)
                        : n.StartsWith(r.Member, StringComparison.Ordinal)));
                var migration = IntrinsicReceivers.MigrationFor(r.Receiver, r.Member);
                msg = $"'{r.Member}' is not a member of {subject}. '{r.Receiver}' carries {carriedText}."
                    + (migration is not null ? $" {migration}" : suggestion is null ? "" : $" Did you mean '{suggestion}'?");
            }
            diagnostics.Add(new Diagnostic(DiagnosticCodes.IntrinsicMemberReceiver, msg, DiagnosticSeverity.Error, entry.Key.Location));
        }
    }

    private static void CheckCollectionSpellings(BoundModule hir, List<Diagnostic> diagnostics)
    {
        foreach (var root in CodeRoots(hir))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                switch (node)
                {
                    case BoundIndex { Collection: var collection, Index: var indexExpr } index
                        when HirBinder.Unwrap(indexExpr) is BoundLiteral { Kind: Syntax.LiteralKind.Integer, Value: "0" }
                             && IsCollectionFilterCall(HirBinder.Unwrap(collection), hir):
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.FirstMatchByIndex,
                            "`[0]` throws if the filtered list is empty; `.Head` returns an `Option` that a `match` handles.",
                            DiagnosticSeverity.Info, index.Location)
                        { Help = "use `.Head` in place of `[0]` and match its `Some` and `None`" });
                        break;
                    case BoundMemberAccess { Member: "Length", Object: var obj } length
                        when length.WrittenMemberAccess is not null
                             && IsCollectionFilterCall(HirBinder.Unwrap(obj), hir):
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.CountByFilteredLength,
                            "`.filter(p).Length` builds a list only to count it; `.count(p)` counts the matches.",
                            DiagnosticSeverity.Info, length.Location)
                        { Help = "write `.count(p)` in place of `.filter(p).Length`" });
                        break;
                }
            }
        }
    }

    private static bool IsCollectionFilterCall(BoundExpr expr, BoundModule hir)
    {
        if (expr is not BoundCall { Arguments.Length: 1 } call)
            return false;
        var callee = HirBinder.Unwrap(call.Callee);
        BoundType? receiver;
        var analysis = hir.Analysis;
        var scope = hir.ScopeAt(call);
        if (callee.WrittenMemberAccess is (var obj, var memberName))
        {
            if (memberName != "filter") return false;
            receiver = call.ReceiverType ?? ReadType(obj, scope, analysis);
        }
        else if (callee is BoundMemberAccess member)
        {
            if (member.Member != "filter") return false;
            receiver = call.ReceiverType ?? ReadType(member.Object, scope, analysis);
        }
        else if (callee is BoundPath { Parts.Length: >= 2 } path)
        {
            if (path.Parts[path.Parts.Length - 1] != "filter") return false;
            var prefixCount = path.Parts.Length - 1;
            receiver = call.ReceiverType
                ?? hir.PathPrefixTypeOf(path, prefixCount)
                ?? FallbackReadPath(path.Parts.Take(prefixCount).ToList(), path.Location, scope, analysis);
        }
        else
        {
            return false;
        }

        if (receiver is null || analysis.DeclaresMember(receiver, "filter"))
            return false;
        var contract = IntrinsicCallSignatures.CollectionOperation("filter");
        return contract is not null
            && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, analysis) is not null;
    }

    private static void CheckCallArity(BoundModule hir, List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        foreach (var (root, payloadOnly) in EmittedRoots(hir))
        {
            var topCall = payloadOnly && root is BoundExpr rootExpr ? HirBinder.Unwrap(rootExpr) : null;
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is not BoundCall call) continue;
                if (topCall is not null && ReferenceEquals(call, topCall)) continue;
                CheckEmittedCallArity(call, hir, analysis, diagnostics);
            }
        }
        foreach (var function in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            foreach (var verify in function.Verify)
                foreach (var row in verify.Rows)
                    foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: true))
                        WalkSubjectApplications(root, function, diagnostics);
            foreach (var forall in function.Forall)
                foreach (var row in forall.Rows)
                    foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: true))
                        WalkSubjectApplications(root, function, diagnostics);
        }
    }

    private static void CheckEmittedCallArity(
        BoundCall call, BoundModule hir, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (call.Synthesized) return;
        var scope = hir.ScopeAt(call);
        var callee = HirBinder.Unwrap(call.Callee);
        var isMemberAccess = callee.WrittenMemberAccess is not null;
        var declared = callee.Synthesized
            ? null
            : SyntaxView.Of(callee.Syntax) switch
            {
                NameExpressionSyntax or QualifiedNameExpressionSyntax => analysis.CallParameterSlots(callee.Syntax, scope?.Binders),
                MemberAccessExpressionSyntax member => analysis.ReceiverCallParameterSlots(member),
                _ => null,
            };
        var written = call.Arguments.Length + (isMemberAccess ? 1 : 0);
        if (declared is null || declared.Count == written) return;

        var name = callee.WrittenName
            ?? (callee.WrittenPath is { Count: > 0 } parts ? parts[parts.Count - 1] : null)
            ?? (callee.WrittenMemberAccess is (_, var memberName) ? memberName : "");
        var message = $"'{name}' takes {ArgCount(declared.Count)}, and this call passes {written}.";
        if (isMemberAccess
            || (call.Arguments.Length > 0 && !(call.Location.Line < call.Arguments[0].Location.Line
                || (call.Location.Line == call.Arguments[0].Location.Line && call.Location.Column < call.Arguments[0].Location.Column))))
            message += " A receiver written before the name is the first argument.";
        diagnostics.Add(new Diagnostic(DiagnosticCodes.FunctionCallArity, message, DiagnosticSeverity.Error, call.Location));
    }

    private static void WalkSubjectApplications(BoundNode node, BoundFunctionDecl underTest, List<Diagnostic> diagnostics)
    {
        var current = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
        if (current is BoundCall { Callee: var callee } application && HirBinder.Unwrap(callee) is BoundIt)
        {
            var written = application.Arguments.Length;
            if (written < underTest.Parameters.Length
                || written > underTest.Parameters.Length + underTest.Capabilities.Length)
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.FunctionCallArity,
                    $"'{underTest.Name}' takes {Takes(underTest)}, and this call passes {written}.",
                    DiagnosticSeverity.Error, application.Location));
            foreach (var argument in application.Arguments)
                WalkSubjectApplications(argument, underTest, diagnostics);
            return;
        }
        if (current is BoundIt && underTest.Parameters.Length > 0)
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FunctionCallArity,
                $"'{underTest.Name}' takes {Takes(underTest)}, and a bare `it` passes none; "
                + "write `it(…)` with one argument for each parameter.",
                DiagnosticSeverity.Error, current.Location));
        foreach (var child in HirWalk.EvaluatedChildren(current))
            WalkSubjectApplications(child, underTest, diagnostics);
    }

    private static string Takes(BoundFunctionDecl function) => function.Capabilities.Length switch
    {
        0 => ArgCount(function.Parameters.Length),
        1 => $"{ArgCount(function.Parameters.Length)} and up to 1 capability",
        var capabilities => $"{ArgCount(function.Parameters.Length)} and up to {capabilities} capabilities",
    };

    private static (BoundType? ReceiverType, SyntaxNode? ReceiverSyntax, SourceLocation ReceiverLocation, string Subject, string MemberName)?
        ResolveTemporalCall(BoundCall call, BoundModule hir)
    {
        var callee = HirBinder.Unwrap(call.Callee);
        var analysis = hir.Analysis;
        var scope = hir.ScopeAt(call);
        if (callee.WrittenMemberAccess is (var obj, var memberName))
        {
            if (!TemporalMembers.CallNames.Contains(memberName)) return null;
            var receiverExpr = HirBinder.Unwrap(obj);
            var receiverType = call.ReceiverType ?? ReadType(receiverExpr, scope, analysis);
            return (receiverType, receiverExpr.Syntax, receiverExpr.Location, HirReader.DescribeInput(receiverExpr.Syntax), memberName);
        }
        if (callee is BoundMemberAccess member)
        {
            if (!TemporalMembers.CallNames.Contains(member.Member)) return null;
            var receiverExpr = HirBinder.Unwrap(member.Object);
            var receiverType = call.ReceiverType ?? ReadType(receiverExpr, scope, analysis);
            return (receiverType, receiverExpr.Syntax, receiverExpr.Location, HirReader.DescribeInput(receiverExpr.Syntax), member.Member);
        }
        if (callee is BoundPath { Parts.Length: >= 2 } path)
        {
            var name = path.Parts[path.Parts.Length - 1];
            if (!TemporalMembers.CallNames.Contains(name)) return null;
            var prefixCount = path.Parts.Length - 1;
            var prefixParts = path.Parts.Take(prefixCount).ToList();
            var receiverType = call.ReceiverType
                ?? hir.PathPrefixTypeOf(path, prefixCount)
                ?? FallbackReadPath(prefixParts, path.Location, scope, analysis);
            if (receiverType is null) return null;
            return (receiverType, null, path.Location, string.Join(".", prefixParts), name);
        }
        if (callee is BoundFieldReference { WrittenWithSelf: true, SelfObject: null } selfField)
        {
            if (!TemporalMembers.CallNames.Contains(selfField.Name)) return null;
            var selfType = call.ReceiverType ?? (scope is not null ? NamedType(scope, "self", analysis) : null);
            if (selfType is null) return null;
            return (selfType, null, selfField.Location, "self", selfField.Name);
        }
        return null;
    }

    private static void CheckTemporalCall(
        BoundCall call,
        BoundType? receiverType,
        SyntaxNode? receiverSyntax,
        SourceLocation receiverLocation,
        string subject,
        string name,
        BoundModule hir,
        List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        var scope = hir.ScopeAt(call);
        var remedy = name switch
        {
            "in" => "A `Date`, a `Time` and a `LocalDateTime` carry no zone already, so they need no projection.",
            "daysUntil" => "Two calendar days count the days between them. Subtract two `Instant` values for the window between them.",
            _ => string.Empty,
        };
        if (TemporalMembers.ArityOf(name) is { } arity && call.Arguments.Length != arity)
        {
            var arg = TemporalMembers.ArgumentOf(name) is { } type ? $"`{type}`" : "argument";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TemporalMemberArity,
                $"`.{name}` takes exactly {arity} {arg}, and `{subject}.{name}` is given {call.Arguments.Length}. {remedy}",
                DiagnosticSeverity.Error, call.Location));
            return;
        }
        var receiver = BaseOrAggregateName(receiverType, receiverSyntax, receiverLocation, scope, analysis);
        if (receiver is null) return;
        if (TemporalMembers.Of(receiver, name) is not { } member)
        {
            var receivers = TemporalMembers.ReceiversCarrying(name).Select(TypeProse.Describe).ToList();
            var carriers = receivers.Count == 1 ? receivers[0]
                : string.Join(", ", receivers.Take(receivers.Count - 1)) + " and " + receivers[receivers.Count - 1];
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TemporalMemberReceiver,
                $"`.{name}` is defined on {carriers}, and `{subject}` is {TypeProse.Describe(receiver)}."
                + (remedy.Length > 0 ? " " + remedy : ""),
                DiagnosticSeverity.Error, call.Location));
            return;
        }
        if (member.Argument is null || call.Arguments.Length == 0) return;
        var argExpr = HirBinder.Unwrap(call.Arguments[0]);
        var argType = ReadType(argExpr, scope, analysis);
        var given = BaseOrAggregateName(argType, argExpr.Syntax, argExpr.Location, scope, analysis);
        if (given is null || given == member.Argument) return;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TemporalMemberArgument,
            $"`.{name}` takes {TypeProse.Describe(member.Argument)}, and `{HirReader.DescribeInput(argExpr.Syntax)}` is {TypeProse.Describe(given)}.",
            DiagnosticSeverity.Error, call.Location));
    }

    private static string? BaseOrAggregateName(
        BoundType? type, SyntaxNode? syntax, SourceLocation location, BoundScope? scope, ModuleAnalysis analysis)
    {
        if (type is not null)
        {
            if (analysis.ResolveBaseType(type)?.Base is { } boundBase
                && HirReader.ScopeName(boundBase) is { Length: > 0 } scopeName
                && analysis.BindTypeNamed(scopeName, location) is { } here
                && here.Identity == boundBase.Identity)
                return scopeName;
            if (HirReader.AggregateName(type, analysis) is { } aggregate)
                return aggregate;
        }
        return scope is null || syntax is null ? null : HirReader.After.BaseOrAggregateName(syntax, ToTypedScope(scope), analysis);
    }

    internal static BoundType? ReadType(BoundExpr expr, BoundScope? scope, ModuleAnalysis analysis)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (unwrapped.Type is { } known) return known;
        if (analysis.Facts.TryGetType(unwrapped.Syntax, out var recorded)) return recorded;
        return FallbackRead(unwrapped.Syntax, scope, analysis);
    }

    internal static BoundType? FallbackRead(SyntaxNode node, BoundScope? scope, ModuleAnalysis analysis)
    {
        if (scope is null)
            return HirReader.After.Read(
                node, EmptyScopeNames, EmptyTypes, null, analysis, null);
        return HirReader.After.Read(
            node, ScopeNames(scope), scope.Types, scope.BoundTypes, analysis, scope.Binders);
    }

    internal static BoundType? FallbackReadPath(
        IReadOnlyList<string> parts, SourceLocation location, BoundScope? scope, ModuleAnalysis analysis)
    {
        if (scope is null)
            return HirReader.After.SynthesizePath(
                parts, location, EmptyScopeNames, EmptyTypes, null, analysis, null);
        return HirReader.After.SynthesizePath(
            parts, location, ScopeNames(scope), scope.Types, scope.BoundTypes, analysis, scope.Binders);
    }

    internal static bool HasInScope(BoundScope scope, string name) =>
        scope.Types.ContainsKey(name) || scope.BoundTypes.ContainsKey(name) || scope.Binders.Contains(name);

    private static BoundType? NamedType(BoundScope scope, string name, ModuleAnalysis analysis) =>
        scope.BoundTypes.TryGetValue(name, out var bound) ? bound
        : scope.Types.TryGetValue(name, out var written) ? analysis.BindType(written)
        : null;

    private static TypedScope ToTypedScope(BoundScope scope) =>
        new(ScopeNames(scope), scope.Types, scope.BoundTypes, scope.Binders);

    internal static Dictionary<string, string> ScopeNames(BoundScope scope)
    {
        var map = new Dictionary<string, string>(scope.Types.Count + scope.BoundTypes.Count, StringComparer.Ordinal);
        foreach (var pair in scope.Types)
            map[pair.Key] = pair.Value.Head;
        foreach (var pair in scope.BoundTypes)
            if (!map.TryGetValue(pair.Key, out var existing) || existing.Length == 0)
                map[pair.Key] = HirReader.ScopeName(pair.Value);
        return map;
    }

    internal static IEnumerable<BoundExpr> MemberOperations(BoundModule hir)
    {
        foreach (var root in ExpressionRoots(hir))
            foreach (var op in MemberOperationsIn(root, hir))
                yield return op;
    }

    private static IEnumerable<BoundExpr> MemberOperationsIn(BoundNode root, BoundModule hir)
    {
        var pending = new Stack<BoundNode>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is BoundExpr expr)
            {
                var unwrapped = HirBinder.Unwrap(expr);
                if (!ReferenceEquals(unwrapped, expr))
                {
                    pending.Push(unwrapped);
                    continue;
                }
                switch (unwrapped)
                {
                    case BoundCall call:
                    {
                        var callee = HirBinder.Unwrap(call.Callee);
                        if (call.WrittenCallPath is { Count: >= 2 })
                        {
                            if (!IsSelfSingleField(call, hir.ScopeAt(call)))
                                yield return call;
                            for (var i = call.Arguments.Length - 1; i >= 0; i--)
                                pending.Push(call.Arguments[i]);
                            continue;
                        }
                        if (callee.WrittenMemberAccess is (var obj, _))
                        {
                            if (!IsSelfSingleField(call, hir.ScopeAt(call)))
                                yield return call;
                            for (var i = call.Arguments.Length - 1; i >= 0; i--)
                                pending.Push(call.Arguments[i]);
                            pending.Push(obj);
                            continue;
                        }
                        for (var i = call.Arguments.Length - 1; i >= 0; i--)
                            pending.Push(call.Arguments[i]);
                        pending.Push(call.Callee);
                        continue;
                    }
                    case BoundMemberAccess member:
                        if (!IsSelfSingleField(member, hir.ScopeAt(member)))
                            yield return member;
                        pending.Push(member.Object);
                        continue;
                    case BoundPath { Parts.Length: >= 2 } path:
                        if (!IsSelfSingleField(path, hir.ScopeAt(path)))
                            yield return path;
                        continue;
                    case BoundFieldReference { WrittenWithSelf: true } selfField:
                        if (!IsSelfSingleField(selfField, hir.ScopeAt(selfField)))
                            yield return selfField;
                        if (selfField.SelfObject is not null)
                            pending.Push(selfField.SelfObject);
                        continue;
                }
            }
            var children = ExpressionChildren(current);
            for (var i = children.Count - 1; i >= 0; i--)
                pending.Push(children[i]);
        }
    }

    private static bool IsSelfSingleField(BoundExpr expr, BoundScope? scope)
    {
        if (scope is not null && HasInScope(scope, "self"))
            return false;
        var target = expr is BoundCall call ? HirBinder.Unwrap(call.Callee) : expr;
        if (target.WrittenPath is ["self", _])
            return true;
        return target.WrittenMemberAccess is (var obj, _) && HirBinder.Unwrap(obj).WrittenName == "self";
    }

    private static IEnumerable<BoundNode> WalkExpressionNodes(BoundNode root)
    {
        var pending = new Stack<BoundNode>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            yield return current;
            var children = ExpressionChildren(current);
            for (var i = children.Count - 1; i >= 0; i--)
                pending.Push(children[i]);
        }
    }

    private static List<BoundNode> ExpressionChildren(BoundNode node)
    {
        var result = new List<BoundNode>();
        switch (node)
        {
            case BoundMatch match:
                result.Add(match.Subject);
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) result.Add(arm.Guard);
                    result.Add(arm.Body);
                }
                break;
            case BoundRecord record:
                foreach (var field in record.Fields) result.Add(field);
                break;
            case BoundMap map:
                foreach (var entry in map.Entries) result.Add(entry);
                break;
            case BoundLet let:
                result.Add(let.Value);
                break;
            case BoundVariantPattern variant:
                foreach (var payload in variant.Payload) result.Add(payload);
                break;
            case BoundComparisonPattern comparison:
                result.Add(comparison.Operand);
                break;
            case BoundTypeRef:
            case BoundTag:
                break;
            default:
                foreach (var child in HirWalk.Children(node))
                    if (child is not (BoundTypeRef or BoundTag))
                        result.Add(child);
                break;
        }
        return result;
    }

    private static IEnumerable<BoundNode> CodeRoots(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    if (fn.Body is { } body) yield return body;
                    foreach (var check in fn.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    break;
                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionCodeRoots(recordTransitions))
                            yield return root;
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionCodeRoots(unionTransitions))
                        yield return root;
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return check.Condition;
                        yield return check.Rejects;
                    }
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> TransitionCodeRoots(BoundTransitions transitions)
    {
        if (transitions.InitRecord is { } initFields)
            foreach (var field in initFields)
                yield return field.Value;
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var root in ArrowRoots(arrow))
                    yield return root;
            if (entry.Clauses is { } clauses)
                foreach (var root in ArrowRoots(clauses))
                    yield return root;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
        }
        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                foreach (var arrow in fact.Arrows)
                    foreach (var root in ArrowRoots(arrow))
                        yield return root;
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return otherwise;
            }
        }
    }

    private static IEnumerable<BoundNode> ArrowRoots(BoundTransitionArrow arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.Rejects;
        }
        if (!arrow.Inherited && arrow.Target is { } target) yield return target;
        foreach (var update in arrow.Updates) yield return update.Value;
    }

    private static IEnumerable<BoundNode> ExpressionRoots(BoundModule hir)
    {
        foreach (var root in CodeRoots(hir))
            yield return root;
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundTypeAliasDecl alias:
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: true))
                                yield return root;
                    break;
                case BoundFunctionDecl fn:
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: true))
                                yield return root;
                    foreach (var forall in fn.Forall)
                    {
                        if (forall.Where is { } where) yield return where;
                        foreach (var row in forall.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false, includeTaggedWith: true))
                                yield return root;
                    }
                    foreach (var param in fn.Parameters)
                        foreach (var root in TagRoots(param.Tags))
                            yield return root;
                    break;
                case BoundRecordDecl record:
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionSpecAndTagRoots(recordTransitions))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return field.Value;
                    foreach (var field in record.Fields)
                        foreach (var root in TagRoots(field.Tags))
                            yield return root;
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionSpecAndTagRoots(unionTransitions))
                        yield return root;
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> TransitionSpecAndTagRoots(BoundTransitions transitions)
    {
        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord, includeTaggedWith: true))
                    yield return root;
        foreach (var forall in transitions.Forall)
        {
            if (forall.Where is { } where) yield return where;
            foreach (var row in forall.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord, includeTaggedWith: true))
                    yield return root;
        }
        foreach (var entry in transitions.Entries)
            foreach (var param in entry.Parameters)
                foreach (var root in TagRoots(param.Tags))
                    yield return root;
    }

    private static IEnumerable<(BoundNode Root, bool PayloadOnly)> EmittedRoots(BoundModule hir)
    {
        foreach (var root in CodeRoots(hir))
            yield return (root, false);
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundTypeAliasDecl alias:
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in EmittedRowRoots(row, transitionRows: false, wholeRecord: false))
                                yield return root;
                    break;
                case BoundFunctionDecl fn:
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in EmittedRowRoots(row, transitionRows: false, wholeRecord: false))
                                yield return root;
                    foreach (var param in fn.Parameters)
                        foreach (var root in TagRoots(param.Tags))
                            yield return (root, false);
                    break;
                case BoundRecordDecl record:
                    if (record.Transitions is { } recordTransitions)
                    {
                        foreach (var verify in recordTransitions.Verify)
                            foreach (var row in verify.Rows)
                                foreach (var root in EmittedRowRoots(row, transitionRows: true, recordTransitions.WholeRecord))
                                    yield return root;
                        foreach (var entry in recordTransitions.Entries)
                            foreach (var param in entry.Parameters)
                                foreach (var root in TagRoots(param.Tags))
                                    yield return (root, false);
                    }
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return (field.Value, false);
                    foreach (var field in record.Fields)
                        foreach (var root in TagRoots(field.Tags))
                            yield return (root, false);
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var verify in unionTransitions.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in EmittedRowRoots(row, transitionRows: true, unionTransitions.WholeRecord))
                                yield return root;
                    foreach (var entry in unionTransitions.Entries)
                        foreach (var param in entry.Parameters)
                            foreach (var root in TagRoots(param.Tags))
                                yield return (root, false);
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> RowRoots(BoundVerifyRow row, bool wholeRecord, bool includeTaggedWith)
    {
        var fromState = wholeRecord ? TransitionFacts.FromStateOf(row) : null;
        foreach (var input in row.Inputs)
        {
            if (fromState is not null && ReferenceEquals(input.Value, fromState)) continue;
            yield return input.Value;
        }
        var expected = row.Expectation;
        if (expected.Equality is { } eq) yield return eq;
        if (expected.Rejects is { } rej) yield return rej;
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return emitted;
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field) yield return field;
                if (item.Predicate is { } predicate) yield return predicate;
            }
        }
        if (includeTaggedWith && expected.TaggedWith is { } tags)
            foreach (var root in TagRoots(tags))
                yield return root;
    }

    private static IEnumerable<(BoundNode Root, bool PayloadOnly)> EmittedRowRoots(
        BoundVerifyRow row, bool transitionRows, bool wholeRecord)
    {
        var fromState = wholeRecord ? TransitionFacts.FromStateOf(row) : null;
        var hasTransitionHead = transitionRows && row.CalledTransition is not null;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            var input = row.Inputs[i];
            if (fromState is not null && ReferenceEquals(input.Value, fromState)) continue;
            yield return (input.Value, hasTransitionHead && i == 0);
        }
        var expected = row.Expectation;
        if (expected.Equality is { } eq) yield return (eq, false);
        if (expected.Rejects is { } rej) yield return (rej, true);
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return (emitted, false);
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field) yield return (field, false);
                if (item.Predicate is { } predicate) yield return (predicate, false);
            }
        }
    }

    private static IEnumerable<BoundNode> TagRoots(System.Collections.Immutable.ImmutableArray<BoundTag> tags)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Arguments)
                yield return arg.Value;
    }

    internal static readonly Dictionary<string, string> EmptyScopeNames = new(0, StringComparer.Ordinal);
    internal static readonly Dictionary<string, WrittenType> EmptyTypes = new(0, StringComparer.Ordinal);

    private static string ArgCount(int count) => count == 1 ? "1 argument" : $"{count} arguments";
}
