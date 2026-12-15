using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class BytesMembers
{
    public readonly record struct Member(
        string Name, string Result, int Arity, string Call, bool Static = false)
    {
        public string? Parameter => Arity == 1 ? "Integer" : null;
    }

    public readonly record struct Site(SourceLocation Location, SourceLocation? End, int Segment = 0);

    private static readonly Member[] Table =
    [
        new("Length", "Integer", 0, ".Length", Static: true),
        new("get", "Option<Integer>", 1, ".Get({1})"),
        new("contains", "Boolean", 1, ".Contains({1})"),
        new("take", "Bytes", 1, ".Take({1})"),
        new("drop", "Bytes", 1, ".Drop({1})"),
        new("Reverse", "Bytes", 0, ".Reverse()"),
    ];

    public static string? ScalarResultOf(string name) =>
        Of(name) is { } member && member.Result.IndexOf('<') < 0 ? member.Result : null;

    internal static BoundType? ResultTypeOf(string name, SourceLocation location, ModuleAnalysis analysis) =>
        Of(name) is not { } member ? null
        : ScalarResultOf(name) is { } scalar ? analysis.BuiltInType(scalar, location)
        : member.Result == "Option<Integer>"
            ? analysis.BuiltInType("Option", [analysis.BuiltInType("Integer", location)], location)
            : null;

    private static readonly Dictionary<string, Member> ByName =
        Table.ToDictionary(m => m.Name, StringComparer.Ordinal);

    public static Member? Of(string name) =>
        ByName.TryGetValue(name, out var member) ? member : null;

    public static IReadOnlyCollection<string> Names { get; } =
        [.. Table.Select(m => m.Name)];

    public static IReadOnlyCollection<string> RefusedNames { get; } =
    [
        .. IntrinsicMemberCalls.All
            .Where(name => !ByName.ContainsKey(name))
            .Where(name => !IntrinsicMemberCalls.UniversalProjection(name))
            .Where(name => !TemporalMembers.CallNames.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    public static IReadOnlyCollection<(string Member, string Spelling)> RefusedSpellings { get; } =
    [
        .. RefusedNames.SelectMany(name =>
            new[] { (name, "call"), (name, "parenless") }),
        .. IntrinsicMemberCalls.All
            .Where(name => !ByName.ContainsKey(name))
            .Where(name => TemporalMembers.CallNames.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => (name, "parenless")),
    ];

    public static IReadOnlyCollection<string> DeferredToTimeMembers { get; } =
        [.. TemporalMembers.CallNames.Where(name => !ByName.ContainsKey(name))];

    internal static IReadOnlyDictionary<Site, Found> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<Site, Found>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            Record(root, analysis, sites);
        return sites;
    }

    internal static IReadOnlyDictionary<Site, Found> Collect(
        ExpressionRoot root, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<Site, Found>();
        Record(root, analysis, sites);
        return sites;
    }

    private static void Record(ExpressionRoot root, ModuleAnalysis analysis, Dictionary<Site, Found> sites)
    {
        foreach (var site in HirReader.After.CollectMemberOperations(root, analysis, IsCandidate))
            Record(site.Node, site.Scope, site.Types, site.BoundTypes, analysis, sites);
    }

    internal readonly record struct Found(
        string Name, Member? Member, int Arguments, string? Shape)
    {
        public bool Refused => Member is not { } member || member.Arity != Arguments;
    }

    internal static bool ReceiverIsAByteString(
        SyntaxView receiver, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        NamesAByteString(HirReader.After.TypeNameOf(receiver, scope, analysis), analysis);

    /// <summary>Whether <paramref name="declared"/>, the type name a receiver is declared with, is
    /// <c>ByteString</c> or an alias of it.</summary>
    internal static bool NamesAByteString(string? declared, ModuleAnalysis analysis) =>
        declared is not null && AliasHops(declared, analysis) >= 0;

    private static bool IsCandidate(SyntaxView node) =>
        node is MemberAccessExpressionSyntax
            or QualifiedNameExpressionSyntax { Parts.Count: >= 2 }
            or CallExpressionSyntax { Target: MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax { Parts.Count: >= 2 } };

    internal static MemberAccessExpressionSyntax? AsMemberPath(
        SyntaxView? node, IReadOnlyDictionary<string, string> scope) => node switch
    {
        MemberAccessExpressionSyntax member => member,
        QualifiedNameExpressionSyntax { Parts.Count: 2 } qualified => MemberPath(qualified, scope),
        QualifiedNameExpressionSyntax { Parts.Count: > 2 } longer => Segment(longer, longer.Parts.Count - 1),
        _ => null,
    };

    internal static MemberAccessExpressionSyntax? AsMemberPath(
        SyntaxNode? node, IReadOnlyDictionary<string, string> scope) =>
        AsMemberPath(SyntaxView.Of(node), scope);

    internal static IEnumerable<(int Index, MemberAccessExpressionSyntax Member)> PathSegments(
        QualifiedNameExpressionSyntax path, IReadOnlyDictionary<string, string> scope)
    {
        if (path.Parts.Count <= 2) yield break;
        for (var i = scope.ContainsKey(path.Parts[0]) ? 1 : 2; i < path.Parts.Count; i++)
            yield return (i, Segment(path, i));
    }

    /// <summary>The prefix of <paramref name="path"/> containing its first <paramref name="partCount"/> parts as a
    /// <see cref="NameExpressionSyntax"/> (when 1 part without type arguments) or <see cref="QualifiedNameExpressionSyntax"/>,
    /// anchored at the same tree and position so all spans and locations stay exact.</summary>
    internal static SyntaxView Prefix(QualifiedNameExpressionSyntax path, int partCount)
    {
        var children = path.Node.Green.Children;
        var partsSeen = 0;
        var dotIndex = -1;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is GreenToken token && token.Kind != TokenKind.Dot)
            {
                if (partsSeen == partCount)
                    break;
                partsSeen++;
            }
            else if (children[i] is GreenToken { Kind: TokenKind.Dot } && partsSeen == partCount)
            {
                dotIndex = i;
                break;
            }
        }
        var prefixLen = dotIndex >= 0 ? dotIndex : children.Length;
        var prefixElements = new GreenElement[prefixLen];
        Array.Copy(children, 0, prefixElements, 0, prefixLen);
        var kind = prefixLen == 1 && prefixElements[0] is GreenToken
            ? SyntaxKind.NameExpression
            : SyntaxKind.QualifiedNameExpression;
        var green = new GreenNode(kind, prefixElements);
        var node = new SyntaxNode(path.Node.Tree, green, parent: null, position: path.Node.Position);
        return SyntaxView.Of(node)!;
    }

    /// <summary>The <paramref name="index"/>-th segment of <paramref name="path"/> as a
    /// <see cref="MemberAccessExpressionSyntax"/> whose <c>Object</c> is the preceding prefix and whose
    /// <c>MemberToken</c> is part <paramref name="index"/>, preserving exact tree locations and spans.</summary>
    internal static MemberAccessExpressionSyntax Segment(QualifiedNameExpressionSyntax path, int index)
    {
        var children = path.Node.Green.Children;
        var partsSeen = 0;
        var dotPos = -1;
        var memberPos = -1;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is GreenToken token)
            {
                if (token.Kind == TokenKind.Dot)
                {
                    if (partsSeen == index)
                        dotPos = i;
                }
                else
                {
                    if (partsSeen == index)
                    {
                        memberPos = i;
                        break;
                    }
                    partsSeen++;
                }
            }
        }
        var prefixLen = dotPos >= 0 ? dotPos : 0;
        var prefixElements = new GreenElement[prefixLen];
        Array.Copy(children, 0, prefixElements, 0, prefixLen);
        var prefixKind = prefixLen == 1 && prefixElements[0] is GreenToken
            ? SyntaxKind.NameExpression
            : SyntaxKind.QualifiedNameExpression;
        var prefixGreen = new GreenNode(prefixKind, prefixElements);
        var memberGreen = new GreenNode(SyntaxKind.MemberAccessExpression, [prefixGreen, children[dotPos], children[memberPos]]);
        var node = new SyntaxNode(path.Node.Tree, memberGreen, parent: null, position: path.Node.Position);
        return (MemberAccessExpressionSyntax)SyntaxView.Of(node)!;
    }

    private static MemberAccessExpressionSyntax? MemberPath(
        QualifiedNameExpressionSyntax qualified, IReadOnlyDictionary<string, string> scope) =>
        scope.ContainsKey(qualified.Parts[0])
            ? Segment(qualified, 1)
            : null;

    private static void Record(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Dictionary<Site, Found> sites)
    {
        switch (node)
        {
            case CallExpressionSyntax call when AsMemberPath(call.Target, scope) is { } callPath:
                Add(new Site(call.Location, call.End), callPath, call.Arguments.Count, called: true,
                    scope, types, boundTypes, analysis, sites);
                if (call.Target is QualifiedNameExpressionSyntax { Parts.Count: > 2 } calledPath)
                {
                    foreach (var (index, segment) in PathSegments(calledPath, scope))
                    {
                        if (index == calledPath.Parts.Count - 1) break;
                        Add(new Site(calledPath.Location, calledPath.End, index), segment, 0,
                            called: false, scope, types, boundTypes, analysis, sites);
                    }
                }
                return;
            case QualifiedNameExpressionSyntax { Parts.Count: > 2 } longer:
                foreach (var (index, segment) in PathSegments(longer, scope))
                    Add(new Site(longer.Location, longer.End, index), segment, 0,
                        called: false, scope, types, boundTypes, analysis, sites);
                return;
            case QualifiedNameExpressionSyntax qualified when AsMemberPath(qualified, scope) is { } path:
                Add(new Site(qualified.Location, qualified.End), path, 0, called: false,
                    scope, types, boundTypes, analysis, sites);
                return;
            case MemberAccessExpressionSyntax access:
                Add(new Site(access.Location, access.End), access, 0, called: false,
                    scope, types, boundTypes, analysis, sites);
                return;
        }
    }

    private static void Add(
        Site site,
        MemberAccessExpressionSyntax access,
        int arguments,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Dictionary<Site, Found> sites)
    {
        if (access.MemberName is not { } memberName || access.Object is not { } obj) return;
        if (!IntrinsicMemberCalls.IsReserved(memberName)) return;
        if (IntrinsicMemberCalls.UniversalProjection(memberName)) return;
        if (called && TemporalMembers.CallNames.Contains(memberName)) return;
        var declared = HirReader.After.Read(obj, scope, types, boundTypes, analysis);
        var resolved = declared is null ? null : analysis.ResolveBaseType(declared);
        if (resolved?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Bytes" }) return;
        var hops = resolved.AliasHops;
        var member = Of(memberName);
        sites[site] = new Found(
            memberName,
            member,
            arguments,
            member is { } carried && carried.Arity == arguments && NeedsShape(carried, hops)
                ? Receiver(hops) + carried.Call
                : null);
    }

    private static bool NeedsShape(Member member, int hops) =>
        member.Static ? hops > 1 : true;

    private static int AliasHops(string declared, ModuleAnalysis analysis)
    {
        var current = declared;
        var seen = new HashSet<string>(StringComparer.Ordinal) { current };
        for (var hops = 0; ; hops++)
        {
            if (string.Equals(current, "Bytes", StringComparison.Ordinal)) return hops;
            var next = analysis.BaseTypeName(current, maxDepth: 1);
            if (!seen.Add(next)) return -1;
            current = next;
        }
    }

    private static string Receiver(int hops)
    {
        var receiver = "({0})";
        for (var i = 0; i < hops; i++) receiver = $"({receiver}.Value)";
        return receiver;
    }
}
