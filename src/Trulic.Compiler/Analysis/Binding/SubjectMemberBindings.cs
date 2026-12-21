using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class SubjectMemberBindings
{
    public static ISet<string> FieldNames(WrittenType? subject, ModuleAnalysis analysis) =>
        new HashSet<string>(FieldTypes(subject, analysis).Keys, StringComparer.Ordinal);

    /// <summary>The members a predicate over <paramref name="subject"/> reads by name, each at its type.</summary>
    public static IReadOnlyDictionary<string, ScopeType> FieldTypes(WrittenType? subject, ModuleAnalysis analysis)
    {
        var bound = subject is null ? null : analysis.BindPredicateSubject(subject);
        var fields = RecordFields(bound, analysis);
        var members = DeclaredFields(fields, bound, analysis);
        if (bound is not null && ScalarMemberPatterns.ScalarOf(bound, analysis) is not null)
            members["value"] = ScopeType.Of(bound);
        var payload = PayloadFields(bound, analysis);
        foreach (var (name, type) in payload ?? [])
            members[name] = ScopeType.Of(type);
        if (bound is not null)
            foreach (var name in BuiltInMemberNames(bound, fields is not null || payload is not null, analysis))
                if (!members.ContainsKey(name)
                    && ScalarMemberPatterns.MemberTypeOf(bound, name, bound.Location, analysis) is { } type)
                    members[name] = ScopeType.Of(type);
        return members;
    }

    private static List<(string Name, BoundType Type)>? PayloadFields(BoundType? bound, ModuleAnalysis analysis)
    {
        if (bound?.Identity is not BoundTypeIdentity.Case @case || analysis.UnionOfCase(bound) is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.PayloadOf(@case.CaseName) is not { } payload)
            return null;
        return [.. payload
            .Select(field => (field.Name, Type: analysis.MemberTypeOf(bound, field.Name)))
            .Where(field => field.Type is not null)
            .Select(field => (field.Name, field.Type!))];
    }

    private static IReadOnlyList<FieldDeclarationSyntax>? RecordFields(BoundType? bound, ModuleAnalysis analysis) =>
        bound is null ? null : analysis.ResolvedDeclarationOf(bound)?.Declaration switch
        {
            RecordDeclarationSyntax record => record.Fields,
            TraitDeclarationSyntax trait => trait.Fields,
            _ => null,
        };

    private static Dictionary<string, ScopeType> DeclaredFields(
        IReadOnlyList<FieldDeclarationSyntax>? fields, BoundType? bound, ModuleAnalysis analysis) =>
        (fields ?? [])
            .Where(field => field.Name is not null)
            .GroupBy(field => field.Name!, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => bound is not null && analysis.MemberTypeOf(bound, group.Key) is { } member
                    ? ScopeType.Of(member)
                    : group.Single().Type is { } declared
                        ? ScopeType.Of(declared)
                        : ScopeType.Of(WrittenType.Simple("", group.Single().Location)),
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

    private readonly ISet<SyntaxView> _nodes;
    private readonly ISet<SyntaxView> _lexicalNodes;

    private SubjectMemberBindings(ISet<SyntaxView> nodes, ISet<SyntaxView> lexicalNodes)
    {
        _nodes = nodes;
        _lexicalNodes = lexicalNodes;
    }

    public static SubjectMemberBindings Collect(
        SyntaxView root,
        IReadOnlyDictionary<string, ScopeType> members,
        ModuleAnalysis analysis,
        BoundFacts? typed = null) =>
        Collect(root, members, analysis, typed is null ? null : node => typed.SymbolOf(node) is Symbol.Variant);

    /// <summary>The member reads of a predicate. <paramref name="namesACase"/> says whether a bare name reads a case
    /// rather than a member; without it, no name does.</summary>
    public static SubjectMemberBindings Collect(
        SyntaxView root,
        IReadOnlyDictionary<string, ScopeType> members,
        ModuleAnalysis analysis,
        Func<SyntaxView, bool>? namesACase)
    {
        var sites = HirReader.After.Collect(
            root,
            new Dictionary<string, string>(StringComparer.Ordinal),
            analysis,
            Array.Empty<PathGuard>(),
            static node => node is NameExpressionSyntax or QualifiedNameExpressionSyntax);
        bool ReadsMember(SyntaxView node, string head) =>
            members.TryGetValue(head, out var type)
            && !(node is QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path
                 && ColorColorCalls.StaticReading(head, path.Parts[1], type, analysis) != ColorColorCalls.StaticMember.None)
            && !(node is NameExpressionSyntax && namesACase?.Invoke(node) == true);
        var membersRead = new HashSet<SyntaxView>();
        var lexicalReads = new HashSet<SyntaxView>();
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

    public bool Contains(SyntaxView node) => _nodes.Contains(node);

    public bool IsLexicallyBound(SyntaxView node) => _lexicalNodes.Contains(node);

    private static string? HeadOf(SyntaxView node) => node switch
    {
        NameExpressionSyntax { Name: { } name } => name,
        QualifiedNameExpressionSyntax { Parts.Count: > 0 } qualified => qualified.Parts[0],
        _ => null,
    };
}
