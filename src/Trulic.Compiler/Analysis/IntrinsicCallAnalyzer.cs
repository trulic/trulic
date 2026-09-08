using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class IntrinsicCallAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module,
        ModuleAnalysis analysis,
        SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            var sites = BoundSites.Collect(root, analysis, IsCandidate);
            var callTargets = sites
                .Where(site => site.Node is CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr })
                .Select(site => (Start: ((CallExpr)site.Node).Target.Location, ((CallExpr)site.Node).Target.End))
                .ToList();

            foreach (var site in sites)
            {
                if (site.Node is MemberAccessExpr or QualifiedIdentifierExpr
                    && callTargets.Contains((site.Node.Location, site.Node.End)))
                {
                    continue;
                }

                Check(site, analysis, symbols, diagnostics);
            }
        }
        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) => node is
        MemberAccessExpr
        or QualifiedIdentifierExpr { Parts.Count: 2 }
        or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: 2 } };

    private static void Check(
        BoundSite site,
        ModuleAnalysis analysis,
        SymbolTable symbols,
        List<Diagnostic> diagnostics)
    {
        var (node, arguments, called) = site.Node switch
        {
            CallExpr call => (call.Target, call.Arguments, true),
            _ => (site.Node, (IReadOnlyList<AstNode>)Array.Empty<AstNode>(), false),
        };
        var member = BytesMembers.AsMemberPath(node, site.Scope);
        if (member is null) return;
        var named = IntrinsicCallSignatures.Named(member.MemberName);
        if (named.Count == 0) return;

        var receiver = ExpressionTypes.ResolveDeclaredTypeRef(member.Object, site.Scope, site.Types, analysis);
        if (receiver is not null
            && string.Equals(analysis.ResolveBaseTypeName(receiver.Name), "Bytes", StringComparison.Ordinal))
        {
            return;
        }

        var signature = named.FirstOrDefault(candidate => candidate.Arity == arguments.Count);
        if (signature is null)
        {
            var expected = string.Join(" or ", named.Select(candidate => candidate.Arity));
            Add($"`{member.MemberName}` takes {expected} {Arguments(named[0].Arity)}, and this call passes {arguments.Count}.");
            return;
        }
        if (!called && !signature.AllowsProperty)
        {
            Add($"`{member.MemberName}` must be called with parentheses.");
            return;
        }

        if (receiver is not null && !IntrinsicCallSignatures.ReceiverMatches(signature, receiver, analysis))
        {
            Add($"`{signature.Name}` requires a `{signature.ReceiverType}` receiver, and "
                + $"`{ExpressionTypes.DescribeInput(member.Object)}` has type `{receiver.Format()}`.");
            return;
        }

        if (receiver is not null && signature.RequiresDeclaredEquality
            && IntrinsicCallSignatures.ListElement(receiver) is { } element
            && !HasDeclaredEquality(element, symbols))
        {
            Add($"`{signature.Name}` requires an element type with declared equality, and `{element.Format()}` has none.");
            return;
        }

        for (var i = 0; i < signature.Arguments.Count; i++)
        {
            var expected = ExpectedArgument(signature.Arguments[i], receiver);
            var argument = ExpressionTypes.ResolveDeclaredTypeRef(arguments[i], site.Scope, site.Types, analysis);
            if (expected is null || argument is null || Matches(expected, argument, analysis)) continue;
            var position = signature.Arguments.Count > 1 ? $" at position {i + 1}" : string.Empty;
            var requirement = signature.Arguments[i].Kind == IntrinsicArgumentKind.MapKey
                ? $"a `{expected.Format()}` key"
                : $"{Article(expected.Name)} `{expected.Format()}` argument{position}";
            Add($"`{signature.Name}` requires {requirement}, and "
                + $"`{CodeGen.TrulicExpressionFormatter.Format(arguments[i])}` has type `{argument.Format()}`.");
        }

        void Add(string message)
        {
            var end = site.Node.End;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicCallTypeMismatch,
                message,
                DiagnosticSeverity.Error,
                site.Node.Location)
            {
                Length = end is not null && site.Node.Location.Line == end.Line
                    ? Math.Max(1, end.Column - site.Node.Location.Column)
                    : 1,
            });
        }
    }

    private static TypeRef? ExpectedArgument(IntrinsicArgument argument, TypeRef? receiver) => argument.Kind switch
    {
        IntrinsicArgumentKind.Exact => TypeRef.Simple(argument.Type!),
        IntrinsicArgumentKind.MapKey when receiver is not null => IntrinsicCallSignatures.MapParts(receiver)?.Key,
        _ => null,
    };

    private static bool Matches(TypeRef expected, TypeRef actual, ModuleAnalysis analysis) =>
        TypeRef.StructurallyEquals(expected, actual)
        || expected.TypeArgs.Count == 0 && actual.TypeArgs.Count == 0
            && string.Equals(
                analysis.ResolveBaseTypeName(expected.Name),
                analysis.ResolveBaseTypeName(actual.Name),
                StringComparison.Ordinal);

    private static bool HasDeclaredEquality(TypeRef type, SymbolTable symbols)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (seen.Add(type.Name) && symbols.ResolveType(type.Name)?.Declaration is TypeAliasDecl alias)
            type = alias.BaseType;
        return symbols.ResolveType(type.Name)?.Declaration is not TraitDecl;
    }

    private static string Arguments(int count) => count == 1 ? "argument" : "arguments";

    private static string Article(string type) => "AEIOU".Contains(type[0]) ? "an" : "a";
}
