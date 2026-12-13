using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Unified analyzer for bytes/intrinsic receivers, temporal member calls,
/// advisory collection spellings, and function call arity.
/// </summary>
internal static class MemberCallAnalyzer
{
    private const int NamedCarriers = 6;

    internal static IReadOnlyList<Diagnostic> AnalyzePostRewrite(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        CheckBytesReceivers(module, analysis, diagnostics);
        CheckIntrinsicReceivers(module, analysis, diagnostics);
        CheckCollectionSpellings(module, analysis, diagnostics);
        CheckCallArity(module, analysis, diagnostics);
        return diagnostics;
    }

    internal static IReadOnlyList<Diagnostic> AnalyzeTemporalMembers(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in HirReader.After.Collect(root, analysis, IsTemporalMemberCall))
            {
                var call = (CallExpr)site.Node;
                if (TemporalMembers.CalledMember(call, site.Scope, analysis) is not { } target) continue;
                if (!TemporalMembers.CallNames.Contains(target.MemberName)) continue;
                CheckTemporalCall(call, target, site.Scope, analysis, diagnostics);
            }
        }
        return diagnostics;
    }

    private static void CheckBytesReceivers(ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var entry in BytesMembers.Collect(module, analysis))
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

    private static void CheckIntrinsicReceivers(ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var entry in IntrinsicReceivers.Collect(module, analysis))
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

    private static void CheckCollectionSpellings(ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            var sites = HirReader.After.CollectMemberOperations(root, analysis, IsFilterCall);
            var filters = new HashSet<AstNode>(
                sites.Where(site => IntrinsicOperations.Resolve(site, analysis) is
                    { Called: true, CollectionContract.Name: "filter", ResolvedCollectionReceiver: not null })
                    .Select(site => site.Node),
                ByReference.Instance);
            if (filters.Count == 0) continue;
            VisitFilterUses(sites[0].Root, filters, diagnostics);
        }
    }

    private static bool IsFilterCall(AstNode node) => node is CallExpr
    {
        Target: MemberAccessExpr { MemberName: "filter" }
            or QualifiedIdentifierExpr { Parts: [.., "filter"], Parts.Count: >= 2 },
        Arguments.Count: 1,
    };

    private static void VisitFilterUses(AstNode node, HashSet<AstNode> filters, List<Diagnostic> diagnostics)
    {
        switch (node)
        {
            case IndexExpr { Index: LiteralExpr { Kind: LiteralKind.Integer, RawValue: "0" } } index
                when filters.Contains(index.Collection):
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.FirstMatchByIndex,
                    "`[0]` throws if the filtered list is empty; `.Head` returns an `Option` that a `match` handles.",
                    DiagnosticSeverity.Info, index.Location)
                { Help = "use `.Head` in place of `[0]` and match its `Some` and `None`" });
                break;
            case MemberAccessExpr { MemberName: "Length" } length
                when filters.Contains(length.Object):
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.CountByFilteredLength,
                    "`.filter(p).Length` builds a list only to count it; `.count(p)` counts the matches.",
                    DiagnosticSeverity.Info, length.Location)
                { Help = "write `.count(p)` in place of `.filter(p).Length`" });
                break;
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            VisitFilterUses(child, filters, diagnostics);
    }

    private static void CheckCallArity(ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
        {
            var binders = HirReader.After.CollectEvaluated(root, analysis, static node => node is CallExpr)
                .ToDictionary(site => (site.Node.Location, site.Node.End), site => site.Binders);
            WalkCalls(root.Node, analysis, binders, diagnostics, root.PayloadOnly);
        }
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            foreach (var row in function.VerifyBlocks.SelectMany(b => b.Assertions)
                .Concat(function.ForallBlocks.SelectMany(b => b.Assertions)))
                foreach (var root in ExpressionRootEnumerator.RootsOf(row))
                    WalkSubjectApplications(root.Node, function, diagnostics);
    }

    private static void WalkSubjectApplications(AstNode node, FunctionDecl underTest, List<Diagnostic> diagnostics)
    {
        if (node is CallExpr { Target: ItExpr } application)
        {
            var written = application.Arguments.Count;
            if (written < underTest.Params.Count
                || (written > 0 && HirTyping.PositionalRowSlot(underTest, written - 1) is null))
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.FunctionCallArity,
                    $"'{underTest.Name}' takes {Takes(underTest)}, and this call passes {written}.",
                    DiagnosticSeverity.Error, application.Location));
            foreach (var argument in application.Arguments)
                WalkSubjectApplications(argument, underTest, diagnostics);
            return;
        }
        if (node is ItExpr && SubjectApplicationLowerer.AppliedFunction(node, underTest) is null)
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.FunctionCallArity,
                $"'{underTest.Name}' takes {Takes(underTest)}, and a bare `it` passes none; "
                + "write `it(…)` with one argument for each parameter.",
                DiagnosticSeverity.Error, node.Location));
        foreach (var child in AstWalk.EvaluatedChildren(node))
            WalkSubjectApplications(child, underTest, diagnostics);
    }

    private static string Takes(FunctionDecl function) => function.Capabilities.Count switch
    {
        0 => ArgCount(function.Params.Count),
        1 => $"{ArgCount(function.Params.Count)} and up to 1 capability",
        var capabilities => $"{ArgCount(function.Params.Count)} and up to {capabilities} capabilities",
    };

    private static void WalkCalls(
        AstNode node, ModuleAnalysis analysis,
        IReadOnlyDictionary<(SourceLocation, SourceLocation?), ISet<string>> binders,
        List<Diagnostic> diagnostics, bool payloadOnly = false)
    {
        if (!payloadOnly && node is CallExpr call
            && binders.TryGetValue((call.Location, call.End), out var atCall))
        {
            var declared = call.Target switch
            {
                IdentifierExpr or QualifiedIdentifierExpr => analysis.CallParameterSlots(call.Target, atCall),
                MemberAccessExpr member => analysis.ReceiverCallParameterSlots(member),
                _ => null,
            };
            var written = call.Arguments.Count + (call.Target is MemberAccessExpr ? 1 : 0);
            if (declared is not null && declared.Count != written)
            {
                var name = call.Target switch
                {
                    IdentifierExpr id => id.Name,
                    QualifiedIdentifierExpr path => path.Parts[^1],
                    MemberAccessExpr member => member.MemberName,
                    _ => "",
                };
                var message = $"'{name}' takes {ArgCount(declared.Count)}, and this call passes {written}.";
                if (call.Target is MemberAccessExpr
                    || (call.Arguments.Count > 0 && !(call.Location.Line < call.Arguments[0].Location.Line
                        || (call.Location.Line == call.Arguments[0].Location.Line && call.Location.Column < call.Arguments[0].Location.Column))))
                    message += " A receiver written before the name is the first argument.";
                diagnostics.Add(new Diagnostic(DiagnosticCodes.FunctionCallArity, message, DiagnosticSeverity.Error, call.Location));
            }
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            WalkCalls(child, analysis, binders, diagnostics);
    }

    private static void CheckTemporalCall(
        CallExpr call, MemberAccessExpr target, IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var name = target.MemberName;
        var subject = HirReader.DescribeInput(target.Object);
        var remedy = name switch
        {
            "in" => "A `Date`, a `Time` and a `LocalDateTime` carry no zone already, so they need no projection.",
            "daysUntil" => "Two calendar days count the days between them. Subtract two `Instant` values for the window between them.",
            _ => string.Empty,
        };
        if (TemporalMembers.ArityOf(name) is { } arity && call.Arguments.Count != arity)
        {
            var arg = TemporalMembers.ArgumentOf(name) is { } type ? $"`{type}`" : "argument";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TemporalMemberArity,
                $"`.{name}` takes exactly {arity} {arg}, and `{subject}.{name}` is given {call.Arguments.Count}. {remedy}",
                DiagnosticSeverity.Error, call.Location));
            return;
        }
        var receiver = HirReader.After.BaseOrAggregateName(target.Object, scope, analysis);
        if (receiver is null) return;
        if (TemporalMembers.Of(receiver, name) is not { } member)
        {
            var receivers = TemporalMembers.ReceiversCarrying(name).Select(TypeProse.Describe).ToList();
            var carriers = receivers.Count == 1 ? receivers[0]
                : string.Join(", ", receivers.Take(receivers.Count - 1)) + " and " + receivers[^1];
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TemporalMemberReceiver,
                $"`.{name}` is defined on {carriers}, and `{subject}` is {TypeProse.Describe(receiver)}."
                + (remedy.Length > 0 ? " " + remedy : ""),
                DiagnosticSeverity.Error, call.Location));
            return;
        }
        if (member.Argument is null || call.Arguments.Count == 0) return;
        var given = HirReader.After.BaseOrAggregateName(call.Arguments[0], scope, analysis);
        if (given is null || given == member.Argument) return;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TemporalMemberArgument,
            $"`.{name}` takes {TypeProse.Describe(member.Argument)}, and `{HirReader.DescribeInput(call.Arguments[0])}` is {TypeProse.Describe(given)}.",
            DiagnosticSeverity.Error, call.Location));
    }

    private static bool IsTemporalMemberCall(AstNode node) =>
        node is CallExpr { Target: MemberAccessExpr member } && TemporalMembers.CallNames.Contains(member.MemberName)
        || node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } path } && TemporalMembers.CallNames.Contains(path.Parts[^1]);

    private static string ArgCount(int count) => count == 1 ? "1 argument" : $"{count} arguments";

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
