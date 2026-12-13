using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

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
        AstNode receiver, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        NamesAByteString(HirReader.After.TypeNameOf(receiver, scope, analysis), analysis);

    /// <summary>Whether <paramref name="declared"/>, the type name a receiver is declared with, is
    /// <c>ByteString</c> or an alias of it.</summary>
    internal static bool NamesAByteString(string? declared, ModuleAnalysis analysis) =>
        declared is not null && AliasHops(declared, analysis) >= 0;

    private static bool IsCandidate(AstNode node) =>
        node is MemberAccessExpr
            or QualifiedIdentifierExpr { Parts.Count: >= 2 }
            or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    internal static MemberAccessExpr? AsMemberPath(
        AstNode node, IReadOnlyDictionary<string, string> scope) => node switch
    {
        MemberAccessExpr member => member,
        QualifiedIdentifierExpr { Parts.Count: 2 } qualified => MemberPath(qualified, scope),
        QualifiedIdentifierExpr { Parts.Count: > 2 } longer => Segment(longer, longer.Parts.Count - 1),
        _ => null,
    };

    internal static IEnumerable<(int Index, MemberAccessExpr Member)> PathSegments(
        QualifiedIdentifierExpr path, IReadOnlyDictionary<string, string> scope)
    {
        if (path.Parts.Count <= 2) yield break;
        for (var i = scope.ContainsKey(path.Parts[0]) ? 1 : 2; i < path.Parts.Count; i++)
            yield return (i, Segment(path, i));
    }

    private static MemberAccessExpr Segment(QualifiedIdentifierExpr path, int index) =>
        new(index == 1
                ? new IdentifierExpr(path.Parts[0], path.Location)
                : path.Prefix(index),
            path.Parts[index],
            path.Location) { End = path.End, MemberSpan = path.PartSpan(index) };

    private static MemberAccessExpr? MemberPath(
        QualifiedIdentifierExpr qualified, IReadOnlyDictionary<string, string> scope) =>
        scope.ContainsKey(qualified.Parts[0])
            ? new MemberAccessExpr(
                new IdentifierExpr(qualified.Parts[0], qualified.Location),
                qualified.Parts[1],
                qualified.Location)
            : null;

    private static void Record(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Dictionary<Site, Found> sites)
    {
        switch (node)
        {
            case CallExpr call when AsMemberPath(call.Target, scope) is { } callPath:
                Add(new Site(call.Location, call.End), callPath, call.Arguments.Count, called: true,
                    scope, types, boundTypes, analysis, sites);
                if (call.Target is QualifiedIdentifierExpr { Parts.Count: > 2 } calledPath)
                {
                    foreach (var (index, segment) in PathSegments(calledPath, scope))
                    {
                        if (index == calledPath.Parts.Count - 1) break;
                        Add(new Site(calledPath.Location, calledPath.End, index), segment, 0,
                            called: false, scope, types, boundTypes, analysis, sites);
                    }
                }
                return;
            case QualifiedIdentifierExpr { Parts.Count: > 2 } longer:
                foreach (var (index, segment) in PathSegments(longer, scope))
                    Add(new Site(longer.Location, longer.End, index), segment, 0,
                        called: false, scope, types, boundTypes, analysis, sites);
                return;
            case QualifiedIdentifierExpr qualified when AsMemberPath(qualified, scope) is { } path:
                Add(new Site(qualified.Location, qualified.End), path, 0, called: false,
                    scope, types, boundTypes, analysis, sites);
                return;
            case MemberAccessExpr access:
                Add(new Site(access.Location, access.End), access, 0, called: false,
                    scope, types, boundTypes, analysis, sites);
                return;
        }
    }

    private static void Add(
        Site site,
        MemberAccessExpr access,
        int arguments,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        Dictionary<Site, Found> sites)
    {
        if (!IntrinsicMemberCalls.IsReserved(access.MemberName)) return;
        if (IntrinsicMemberCalls.UniversalProjection(access.MemberName)) return;
        if (called && TemporalMembers.CallNames.Contains(access.MemberName)) return;
        var declared = HirReader.After.Read(access.Object, scope, types, boundTypes, analysis);
        var resolved = declared is null ? null : analysis.ResolveBaseType(declared);
        if (resolved?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Bytes" }) return;
        var hops = resolved.AliasHops;
        var member = Of(access.MemberName);
        sites[site] = new Found(
            access.MemberName,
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
