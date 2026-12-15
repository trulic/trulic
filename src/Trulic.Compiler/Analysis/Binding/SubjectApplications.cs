using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>Where the subject <c>it</c> of a <c>verify</c> row applies the function under test, and the capabilities
/// such an application leaves out.</summary>
internal static class SubjectApplications
{
    /// <summary>The function <paramref name="node"/> applies: <paramref name="underTest"/> for <c>it(…)</c>, and for a
    /// bare <c>it</c> over a function that takes no arguments; null otherwise.</summary>
    internal static FunctionDeclarationSyntax? AppliedFunction(SyntaxView node, FunctionDeclarationSyntax? underTest) =>
        underTest is not null
        && (node is CallExpressionSyntax { Target: ItExpressionSyntax } || (node is ItExpressionSyntax && underTest.Params.Count == 0))
            ? underTest
            : null;

    /// <summary>The capabilities of <paramref name="underTest"/> that an application of it in
    /// <paramref name="row"/> leaves unwritten.</summary>
    internal static IEnumerable<string> CapabilitiesLeftOut(BoundVerifyRow row, BoundFunctionDecl underTest) =>
        WrittenCounts(row, underTest)
            .SelectMany(written => LeftOut(underTest, written));

    private static IEnumerable<int> WrittenCounts(BoundNode node, BoundFunctionDecl underTest)
    {
        if (node is BoundCall call && HirBinder.Unwrap(call.Callee) is BoundIt)
        {
            yield return call.Arguments.Length;
            foreach (var arg in call.Arguments)
                foreach (var written in WrittenCounts(arg, underTest))
                    yield return written;
            yield break;
        }
        if (node is BoundIt && underTest.Parameters.Length == 0)
            yield return 0;
        foreach (var child in HirWalk.EvaluatedChildren(node))
            foreach (var written in WrittenCounts(child, underTest))
                yield return written;
    }

    private static IEnumerable<string> LeftOut(BoundFunctionDecl underTest, int written)
    {
        if (underTest.Kind != FunctionKind.Contextual)
            yield break;
        for (var i = Math.Max(0, written - underTest.Parameters.Length); i < underTest.Capabilities.Length; i++)
            yield return underTest.Capabilities[i];
    }
}
