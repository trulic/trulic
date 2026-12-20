using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>Where the subject <c>it</c> applies the function under test.</summary>
internal static class SubjectApplications
{
    /// <summary>The function <paramref name="node"/> applies: <paramref name="underTest"/> for <c>it(…)</c>, and for a
    /// bare <c>it</c> over a function that takes no arguments; null otherwise.</summary>
    internal static FunctionDeclarationSyntax? AppliedFunction(SyntaxView node, FunctionDeclarationSyntax? underTest) =>
        underTest is not null
        && (node is CallExpressionSyntax { Target: ItExpressionSyntax } || (node is ItExpressionSyntax && underTest.Params.Count == 0))
            ? underTest
            : null;
}
