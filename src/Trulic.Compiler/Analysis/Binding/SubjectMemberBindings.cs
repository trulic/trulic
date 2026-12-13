using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class SubjectMemberBindings
{
    public static ISet<string> FieldNames(TypeRef? subject, ModuleAnalysis analysis) =>
        new HashSet<string>(FieldTypes(subject, analysis).Keys, StringComparer.Ordinal);

    /// <summary>The members a predicate over <paramref name="subject"/> reads by name, each at its type.</summary>
    public static IReadOnlyDictionary<string, ScopeType> FieldTypes(TypeRef? subject, ModuleAnalysis analysis)
    {
        var bound = subject is null ? null : analysis.BindType(subject);
        var fields = RecordFields(bound, analysis);
        var members = DeclaredFields(fields, bound, analysis);
        if (bound is not null)
            foreach (var name in BuiltInMemberNames(bound, fields is not null, analysis))
                if (!members.ContainsKey(name)
                    && ScalarMemberPatterns.MemberTypeOf(bound, name, bound.Location, analysis) is { } type)
                    members[name] = ScopeType.Of(type);
        return members;
    }

    private static IReadOnlyList<FieldDecl>? RecordFields(BoundType? bound, ModuleAnalysis analysis) =>
        bound is null ? null : analysis.ResolvedDeclarationOf(bound)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            TraitDecl trait => trait.Fields,
            _ => null,
        };

    private static Dictionary<string, ScopeType> DeclaredFields(
        IReadOnlyList<FieldDecl>? fields, BoundType? bound, ModuleAnalysis analysis) =>
        (fields ?? [])
            .GroupBy(field => field.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => bound is not null && analysis.MemberTypeOf(bound, group.Key) is { } member
                    ? ScopeType.Of(member)
                    : ScopeType.Of(group.Single().Type),
                StringComparer.Ordinal);

    private static IEnumerable<string> BuiltInMemberNames(BoundType subject, bool isRecord, ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(subject);
        var kind = resolved?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } builtIn
            && analysis.DeclarationOf(builtIn) is null
                ? name
                : null;
        return (isRecord ? [] : IntrinsicMemberCalls.UniversalProjectionNames)
            .Concat(resolved is { AliasHops: > 0 } ? ["Value"] : [])
            .Concat(kind is null ? [] : IntrinsicReceivers.MembersOf(kind).Where(member => TakesNoArgument(kind, member)))
            .Distinct(StringComparer.Ordinal);
    }

    private static bool TakesNoArgument(string kind, string member) =>
        TemporalMembers.Of(kind, member) is { } temporal
            ? temporal.Arity == 0
            : string.Equals(kind, IntrinsicReceivers.Bytes, StringComparison.Ordinal)
                ? BytesMembers.Of(member) is { Arity: 0 }
                : IntrinsicMemberCalls.ZeroArgument(member);

    private readonly ISet<AstNode> _nodes;
    private readonly ISet<AstNode> _lexicalNodes;

    private SubjectMemberBindings(ISet<AstNode> nodes, ISet<AstNode> lexicalNodes)
    {
        _nodes = nodes;
        _lexicalNodes = lexicalNodes;
    }

    public static SubjectMemberBindings Collect(
        AstNode root,
        IReadOnlyDictionary<string, ScopeType> members,
        ModuleAnalysis analysis,
        BoundFacts? typed = null) =>
        Collect(root, members, analysis, typed is null ? null : node => typed.SymbolOf(node) is Symbol.Variant);

    /// <summary>The member reads of a predicate. <paramref name="namesACase"/> says whether a bare name reads a case
    /// rather than a member; without it, no name does.</summary>
    public static SubjectMemberBindings Collect(
        AstNode root,
        IReadOnlyDictionary<string, ScopeType> members,
        ModuleAnalysis analysis,
        Func<AstNode, bool>? namesACase)
    {
        var sites = HirReader.After.Collect(
            root,
            new Dictionary<string, string>(StringComparer.Ordinal),
            analysis,
            Array.Empty<PathGuard>(),
            static node => node is IdentifierExpr or QualifiedIdentifierExpr);
        bool ReadsMember(AstNode node, string head) =>
            members.TryGetValue(head, out var type)
            && !(node is QualifiedIdentifierExpr { Parts.Count: >= 2 } path
                 && ColorColorCalls.StaticReading(head, path.Parts[1], type, analysis) != ColorColorCalls.StaticMember.None)
            && !(node is IdentifierExpr && namesACase?.Invoke(node) == true);
        // A runtime predicate can enter declarations in other modules with identical source spans.
        var identity = RejectionSites.ReferenceComparer<AstNode>.Instance;
        var membersRead = new HashSet<AstNode>(identity);
        var lexicalReads = new HashSet<AstNode>(identity);
        foreach (var site in sites)
        {
            if (HeadOf(site.Node) is not { } head) continue;
            if (site.Binders.Contains(head))
                lexicalReads.Add(site.Node);
            else if (ReadsMember(site.Node, head))
                membersRead.Add(site.Node);
        }
        return new SubjectMemberBindings(membersRead, lexicalReads);
    }

    public bool Contains(AstNode node) => _nodes.Contains(node);

    public bool IsLexicallyBound(AstNode node) => _lexicalNodes.Contains(node);

    private static string? HeadOf(AstNode node) => node switch
    {
        IdentifierExpr identifier => identifier.Name,
        QualifiedIdentifierExpr { Parts.Count: > 0 } qualified => qualified.Parts[0],
        _ => null,
    };
}
