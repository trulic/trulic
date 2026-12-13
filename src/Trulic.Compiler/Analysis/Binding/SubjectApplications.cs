using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>Where the subject <c>it</c> of a <c>verify</c> row applies the function under test, and the capabilities
/// such an application leaves out.</summary>
internal static class SubjectApplications
{
    /// <summary>The function <paramref name="node"/> applies: <paramref name="underTest"/> for <c>it(…)</c>, and for a
    /// bare <c>it</c> over a function that takes no arguments; null otherwise.</summary>
    internal static FunctionDecl? AppliedFunction(AstNode node, FunctionDecl? underTest) =>
        underTest is not null
        && (node is CallExpr { Target: ItExpr } || (node is ItExpr && underTest.Params.Count == 0))
            ? underTest
            : null;

    /// <summary>The capabilities of <paramref name="underTest"/> that an application of it in
    /// <paramref name="assertion"/> leaves unwritten.</summary>
    internal static IEnumerable<string> CapabilitiesLeftOut(VerifyAssertion assertion, FunctionDecl underTest) =>
        ExpressionRootEnumerator.RootsOf(assertion)
            .SelectMany(root => WrittenCounts(root.Node, underTest))
            .SelectMany(written => LeftOut(underTest, written));

    private static IEnumerable<int> WrittenCounts(AstNode node, FunctionDecl underTest)
    {
        if (AppliedFunction(node, underTest) is not null)
            yield return node is CallExpr applied ? applied.Arguments.Count : 0;
        var children = node is CallExpr { Target: ItExpr } application ? application.Arguments : AstWalk.EvaluatedChildren(node);
        foreach (var child in children)
            foreach (var written in WrittenCounts(child, underTest))
                yield return written;
    }

    private static IEnumerable<string> LeftOut(FunctionDecl underTest, int written)
    {
        if (underTest.Kind != FunctionKind.Contextual)
            yield break;
        for (var i = written; HirTyping.PositionalRowSlot(underTest, i) is (_, var name, var kind); i++)
            if (kind == RowSlotKind.Capability)
                yield return name;
    }
}
