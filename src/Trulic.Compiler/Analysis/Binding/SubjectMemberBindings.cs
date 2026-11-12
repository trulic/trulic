using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class SubjectMemberBindings
{
    public static ISet<string> FieldNames(TypeRef? subject, ModuleAnalysis analysis) =>
        new HashSet<string>(FieldTypes(subject, analysis).Keys, StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, TypeRef> FieldTypes(TypeRef? subject, ModuleAnalysis analysis)
    {
        var bound = subject is null ? null : analysis.BindType(subject);
        var declaration = bound is not null
            ? analysis.ResolvedDeclarationOf(bound)
            : null;
        var fields = declaration?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            TraitDecl trait => trait.Fields,
            _ => null,
        };
        var members = (fields ?? Enumerable.Empty<FieldDecl>())
            .GroupBy(field => field.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => bound is not null
                    ? analysis.MemberTypeOf(bound, group.Key)?.Type ?? group.Single().Type
                    : group.Single().Type,
                StringComparer.Ordinal);
        if (bound is not null)
            foreach (var (name, type) in BuiltInMembers(bound, analysis))
                if (!members.ContainsKey(name))
                    members[name] = type;
        return members;
    }

    /// <summary>
    /// The members a value of <paramref name="subject"/> carries with no
    /// argument (#1353): <c>Length</c> of a <c>String</c>, <c>Distinct</c> of a
    /// <c>List</c>, <c>Year</c> of a <c>Date</c>, an alias's <c>Value</c>, and
    /// the <c>Text</c> every value has. A value expectation reads them
    /// (<c>is { Length: 2 }</c>), so a comparison reads them too
    /// (<c>is { Length: &gt;= 2 }</c>). A declared field of the same name wins
    /// (#1249), and each member has the type of the member access
    /// <c>value.Name</c>.
    /// </summary>
    private static IEnumerable<(string Name, TypeRef Type)> BuiltInMembers(BoundType subject, ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(subject);
        var kind = resolved?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } builtIn
            && analysis.DeclarationOf(builtIn) is null
                ? name
                : null;
        var names = IntrinsicMemberCalls.UniversalProjectionNames
            .Concat(kind is null ? [] : IntrinsicReceivers.MembersOf(kind).Where(member => TakesNoArgument(kind, member)))
            .Concat(resolved is { AliasHops: > 0 } ? ["Value"] : []);
        foreach (var member in names.Distinct(StringComparer.Ordinal))
            if (ScalarMemberPatterns.MemberTypeOf(subject, member, subject.Type.Location, analysis) is { } type)
                yield return (member, type.Type);
    }

    private static bool TakesNoArgument(string kind, string member) =>
        TemporalMembers.Of(kind, member) is { } temporal
            ? temporal.Arity == 0
            : string.Equals(kind, IntrinsicReceivers.Bytes, StringComparison.Ordinal)
                ? BytesMembers.Of(member) is { Arity: 0 }
                : IntrinsicMemberCalls.ZeroArgument(member);

    private readonly ISet<NodeKey> _nodes;
    private readonly ISet<NodeKey> _lexicalNodes;

    private SubjectMemberBindings(ISet<NodeKey> nodes, ISet<NodeKey> lexicalNodes)
    {
        _nodes = nodes;
        _lexicalNodes = lexicalNodes;
    }

    public static SubjectMemberBindings Collect(
        AstNode root,
        ISet<string> subjectFields,
        ModuleAnalysis analysis)
    {
        var sites = BoundSites.Collect(
            root,
            new Dictionary<string, string>(StringComparer.Ordinal),
            analysis,
            Array.Empty<PathGuard>(),
            static node => node is IdentifierExpr or QualifiedIdentifierExpr);
        return new SubjectMemberBindings(
            new HashSet<NodeKey>(sites
            .Where(site => HeadOf(site.Node) is { } head
                && subjectFields.Contains(head)
                && !site.Binders.Contains(head))
            .Select(site => NodeKey.Of(site.Node))),
            new HashSet<NodeKey>(sites
                .Where(site => HeadOf(site.Node) is { } head && site.Binders.Contains(head))
                .Select(site => NodeKey.Of(site.Node))));
    }

    public bool Contains(AstNode node) => _nodes.Contains(NodeKey.Of(node));

    public bool IsLexicallyBound(AstNode node) => _lexicalNodes.Contains(NodeKey.Of(node));

    private static string? HeadOf(AstNode node) => node switch
    {
        IdentifierExpr identifier => identifier.Name,
        QualifiedIdentifierExpr { Parts.Count: > 0 } qualified => qualified.Parts[0],
        _ => null,
    };

    private readonly record struct NodeKey(
        Type Type,
        SourceLocation Location,
        SourceLocation? End,
        string Head)
    {
        public static NodeKey Of(AstNode node) =>
            new(node.GetType(), node.Location, node.End, HeadOf(node) ?? string.Empty);
    }
}
