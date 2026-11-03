using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The Roslyn walk the no-inference gate reads.</summary>
internal static class HostInferenceOracle
{
    /// <summary>The path prefix of an extern module's hand-written host
    /// implementation in a corpus compilation, which the walk does not judge.</summary>
    public const string HostImplementationPrefix = "host-impl:";

    public static IReadOnlyList<HostInferenceViolation> Violations(CSharpCompilation compilation)
    {
        var violations = new List<HostInferenceViolation>();
        // Every type parameter name an emitted declaration declares; one that
        // binds to nothing was named outside the declaration.
        var parameters = compilation.SyntaxTrees
            .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<TypeParameterSyntax>())
            .Select(parameter => parameter.Identifier.Text)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees.Where(tree =>
                     !tree.FilePath.StartsWith(HostImplementationPrefix, StringComparison.Ordinal)))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                var kind = node is IdentifierNameSyntax open
                    && parameters.Contains(open.Identifier.Text)
                    && model.GetSymbolInfo(open).Symbol is null
                    && model.GetTypeInfo(open).Type is null or IErrorTypeSymbol
                        ? "open-type-parameter"
                        : Classify(node, model);
                if (kind is null) continue;
                var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                var text = node.ToString().ReplaceLineEndings(" ");
                violations.Add(new HostInferenceViolation(
                    kind, Path.GetFileName(tree.FilePath), line, text.Length > 120 ? text[..120] : text));
            }
        }
        return violations;
    }

    private static string? Classify(SyntaxNode node, SemanticModel model)
    {
        switch (node)
        {
            case IdentifierNameSyntax { IsVar: true } name when IsTypePosition(name):
                return "var";
            case VarPatternSyntax:
                return "var";
            case InvocationExpressionSyntax invocation:
                return model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { IsGenericMethod: true } method
                       && !WritesTypeArguments(invocation.Expression)
                       && method.TypeArguments.Length > 0
                    ? "generic-inference"
                    : null;
            case ParameterSyntax { Type: null, Parent: ParameterListSyntax { Parent: ParenthesizedLambdaExpressionSyntax } }:
            case ParameterSyntax { Type: null, Parent: SimpleLambdaExpressionSyntax }:
                return "untyped-lambda-parameter";
            case ExpressionSyntax expression when expression.Parent is not CastExpressionSyntax:
                var conversion = model.GetConversion(expression);
                return conversion.IsUserDefined && conversion.IsImplicit ? "implicit-conversion" : null;
            default:
                return null;
        }
    }

    private static bool IsTypePosition(IdentifierNameSyntax name) => name.Parent switch
    {
        VariableDeclarationSyntax declaration => declaration.Type == name,
        DeclarationExpressionSyntax declaration => declaration.Type == name,
        ForEachStatementSyntax loop => loop.Type == name,
        _ => false,
    };

    private static bool WritesTypeArguments(ExpressionSyntax target) => target switch
    {
        GenericNameSyntax => true,
        MemberAccessExpressionSyntax { Name: GenericNameSyntax } => true,
        MemberBindingExpressionSyntax { Name: GenericNameSyntax } => true,
        _ => false,
    };
}
