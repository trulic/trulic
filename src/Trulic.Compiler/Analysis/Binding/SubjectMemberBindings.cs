using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class SubjectMemberBindings
{
    /// <summary>The names a predicate over <paramref name="subject"/> reads
    /// as the subject's members (<see cref="FieldTypes"/>).</summary>
    public static ISet<string> FieldNames(TypeRef? subject, ModuleAnalysis analysis, AstNode? predicate = null) =>
        new HashSet<string>(FieldTypes(subject, analysis, predicate).Keys, StringComparer.Ordinal);

    /// <summary>
    /// The names a predicate over <paramref name="subject"/> reads as the
    /// subject's members, with their types: the fields the subject declares,
    /// and the built-in members that the paths of <paramref name="predicate"/>
    /// compare (<see cref="PathMembers"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, TypeRef> FieldTypes(
        TypeRef? subject, ModuleAnalysis analysis, AstNode? predicate = null)
    {
        var bound = subject is null ? null : analysis.BindType(subject);
        var members = DeclaredFields(bound, analysis);
        if (bound is not null && predicate is not null)
            foreach (var pair in PathMembers(bound, members, predicate, analysis))
                members[pair.Key] = pair.Value;
        return members;
    }

    /// <summary>
    /// The built-in members that a compared path of <paramref name="predicate"/>
    /// names (#1353): <c>Length</c> in <c>Length: &gt;= 2</c> over a
    /// <c>String</c>, as the value item <c>Length: 2</c> reads it. A declared
    /// field of the same name wins (#1249). A name that no comparison compares
    /// keeps its own meaning: <c>Kind == Text</c> still compares with a
    /// variant <c>Text</c>. A compared name reads the member in the whole
    /// predicate, as a declared field does, except where its qualified form
    /// names a case or a value of the type it spells
    /// (<c>DayOfWeek.Tuesday</c>, <see cref="ColorColorCalls"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, TypeRef> PathMembers(
        TypeRef? subject, AstNode predicate, ModuleAnalysis analysis)
    {
        var bound = subject is null ? null : analysis.BindType(subject);
        return bound is null
            ? new Dictionary<string, TypeRef>(StringComparer.Ordinal)
            : PathMembers(bound, DeclaredFields(bound, analysis), predicate, analysis);
    }

    private static Dictionary<string, TypeRef> PathMembers(
        BoundType subject, Dictionary<string, TypeRef> declared, AstNode predicate, ModuleAnalysis analysis)
    {
        var members = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var head in ComparedPaths(predicate).Select(HeadOf).OfType<string>())
            if (!declared.ContainsKey(head) && !members.ContainsKey(head)
                && BuiltInMemberType(subject, head, analysis) is { } type)
                members[head] = type.Type;
        return members;
    }

    private static Dictionary<string, TypeRef> DeclaredFields(BoundType? bound, ModuleAnalysis analysis)
    {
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

    /// <summary>
    /// The paths <paramref name="predicate"/> compares: the left operand of
    /// each comparison in its chain of <c>&amp;&amp;</c> and <c>||</c>. The
    /// parser builds a chain item over its bound path
    /// (<c>Length: &gt;= 2 &amp;&amp; &lt; 9</c>) and a nested block over each
    /// entry's path, and a colon-less comparison (<c>Length &gt;= 2</c>) has
    /// the same form.
    /// </summary>
    internal static IEnumerable<AstNode> ComparedPaths(AstNode predicate) => predicate switch
    {
        BinaryExpr chain when ComparisonPatterns.IsChainOperator(chain.Operator) =>
            ComparedPaths(chain.Left).Concat(ComparedPaths(chain.Right)),
        BinaryExpr { Left: IdentifierExpr or QualifiedIdentifierExpr } comparison
            when ComparisonPatterns.IsFieldComparisonOperator(comparison.Operator) => [comparison.Left],
        _ => [],
    };

    /// <summary>
    /// The type of <paramref name="member"/> on a value of
    /// <paramref name="subject"/> when the value carries it with no argument:
    /// a <c>String</c>'s <c>Length</c>, a <c>List</c>'s <c>Distinct</c>, a
    /// <c>Date</c>'s <c>Year</c>, an alias's <c>Value</c>, or the <c>Text</c>
    /// every value has. The type is the one the member access
    /// <c>value.Member</c> has.
    /// </summary>
    private static BoundType? BuiltInMemberType(BoundType subject, string member, ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(subject);
        var kind = resolved?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } builtIn
            && analysis.DeclarationOf(builtIn) is null
                ? name
                : null;
        var carried = IntrinsicMemberCalls.UniversalProjection(member)
            || resolved is { AliasHops: > 0 } && string.Equals(member, "Value", StringComparison.Ordinal)
            || kind is not null
               && IntrinsicReceivers.MembersOf(kind).Contains(member, StringComparer.Ordinal)
               && TakesNoArgument(kind, member);
        return carried
            ? ScalarMemberPatterns.MemberTypeOf(subject, member, subject.Type.Location, analysis)
            : null;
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
    /// subject: a name headed by one of <paramref name="subjectFields"/> or
    /// <paramref name="pathMembers"/> (<see cref="PathMembers"/>). A name an
    /// inner binder takes is the binder's, and a built-in member's qualified
    /// form that the binder reads as a case or a value of the type it spells
    /// (<c>DayOfWeek.Tuesday</c> beside <c>DayOfWeek: == …</c>) is that case.
    /// </summary>
    public static SubjectMemberBindings Collect(
        AstNode root,
        ISet<string> subjectFields,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, TypeRef>? pathMembers = null)
    {
        var sites = BoundSites.Collect(
            root,
            new Dictionary<string, string>(StringComparer.Ordinal),
            analysis,
            Array.Empty<PathGuard>(),
            static node => node is IdentifierExpr or QualifiedIdentifierExpr);
        bool ReadsMember(AstNode node, string head) =>
            subjectFields.Contains(head)
            || pathMembers is not null && pathMembers.TryGetValue(head, out var type)
               && !(node is QualifiedIdentifierExpr { Parts: [_, var member] }
                    && ColorColorCalls.StaticReading(head, member, type, analysis) != ColorColorCalls.StaticMember.None);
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
