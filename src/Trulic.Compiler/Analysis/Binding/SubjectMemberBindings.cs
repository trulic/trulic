using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class SubjectMemberBindings
{
    /// <summary>The names a predicate over <paramref name="subject"/> reads
    /// as the subject's members (<see cref="FieldTypes"/>).</summary>
    public static ISet<string> FieldNames(TypeRef? subject, ModuleAnalysis analysis) =>
        new HashSet<string>(FieldTypes(subject, analysis).Keys, StringComparer.Ordinal);

    /// <summary>
    /// The names a predicate over <paramref name="subject"/> reads as the
    /// subject's members, with their types (#1353): the fields it declares,
    /// then the members its value carries with no argument (<c>Length</c> of
    /// a <c>String</c>, <c>Distinct</c> of a <c>List</c>, <c>Year</c> of a
    /// <c>Date</c>, an alias's <c>Value</c>, and <c>Text</c> on a value that
    /// is not a record). A declared field wins over a built-in member of the
    /// same name (#1249).
    /// </summary>
    public static IReadOnlyDictionary<string, TypeRef> FieldTypes(TypeRef? subject, ModuleAnalysis analysis)
    {
        var bound = subject is null ? null : analysis.BindType(subject);
        var members = DeclaredFields(bound, analysis);
        if (bound is not null)
            foreach (var name in BuiltInMemberNames(bound, analysis))
                if (!members.ContainsKey(name)
                    && ScalarMemberPatterns.MemberTypeOf(bound, name, bound.Type.Location, analysis) is { } type)
                    members[name] = type.Type;
        return members;
    }

    private static Dictionary<string, TypeRef> DeclaredFields(BoundType? bound, ModuleAnalysis analysis)
    {
        var fields = RecordOf(bound, analysis) switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            TraitDecl trait => trait.Fields,
            _ => null,
        };
        return (fields ?? Enumerable.Empty<FieldDecl>())
            .GroupBy(field => field.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => bound is not null
                    ? analysis.MemberTypeOf(bound, group.Key)?.Type ?? group.Single().Type
                    : group.Single().Type,
                StringComparer.Ordinal);
    }

    /// <summary>The record, or trait, a value of <paramref name="bound"/> is
    /// through its aliases, or null.</summary>
    private static AstNode? RecordOf(BoundType? bound, ModuleAnalysis analysis) =>
        bound is null ? null : analysis.ResolvedDeclarationOf(bound)?.Declaration switch
        {
            ShapeDecl shape => shape,
            EntityDecl entity => entity,
            TraitDecl trait => trait,
            _ => null,
        };

    /// <summary>
    /// The built-in members a value of <paramref name="subject"/> may read
    /// with no argument. A record has no implicit <c>Text</c>: its rendering
    /// is never what a verify row means, and a renamed field <c>Text</c> would
    /// read it silently.
    /// </summary>
    private static IEnumerable<string> BuiltInMemberNames(BoundType subject, ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(subject);
        var kind = resolved?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } builtIn
            && analysis.DeclarationOf(builtIn) is null
                ? name
                : null;
        return (RecordOf(subject, analysis) is null ? IntrinsicMemberCalls.UniversalProjectionNames : [])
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

    private readonly ISet<NodeKey> _nodes;
    private readonly ISet<NodeKey> _lexicalNodes;

    private SubjectMemberBindings(ISet<NodeKey> nodes, ISet<NodeKey> lexicalNodes)
    {
        _nodes = nodes;
        _lexicalNodes = lexicalNodes;
    }

    /// <summary>
    /// The names under <paramref name="root"/> that read a member of the
    /// subject: a name headed by one of <paramref name="members"/>
    /// (<see cref="FieldTypes"/>), unless an inner binder takes it, the head
    /// of a qualified name spells a type whose case or static value it names
    /// (<c>DayOfWeek.Tuesday</c>, <see cref="ColorColorCalls"/>), or the
    /// typing pass read a bare name as the variant its slot asks for
    /// (<c>Kind: == Text</c>).
    /// </summary>
    public static SubjectMemberBindings Collect(
        AstNode root,
        IReadOnlyDictionary<string, TypeRef> members,
        ModuleAnalysis analysis,
        TypedModule? typed = null)
    {
        var sites = BoundSites.Collect(
            root,
            new Dictionary<string, string>(StringComparer.Ordinal),
            analysis,
            Array.Empty<PathGuard>(),
            static node => node is IdentifierExpr or QualifiedIdentifierExpr);
        bool ReadsMember(AstNode node, string head) =>
            members.TryGetValue(head, out var type)
            && !(node is QualifiedIdentifierExpr { Parts.Count: >= 2 } path
                 && ColorColorCalls.StaticReading(head, path.Parts[1], type, analysis) != ColorColorCalls.StaticMember.None)
            && !(node is IdentifierExpr && typed?.SymbolOf(node) is Symbol.Variant);
        return new SubjectMemberBindings(
            new HashSet<NodeKey>(sites
            .Where(site => HeadOf(site.Node) is { } head
                && ReadsMember(site.Node, head)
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
