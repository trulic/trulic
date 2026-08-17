using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Checks the TEXT of a string literal that names its own scalar, in the two
/// positions the declared-type walk in <c>TypeChecker</c> cannot see.
/// <list type="bullet">
/// <item>A literal SPELLING — <c>Instant("2026-01-01")</c> and its siblings
/// (ADR-0029). The head names the type.</item>
/// <item>A target-typed comparison OPERAND — <c>d &gt;= "P1M"</c> over a
/// <c>Duration</c> (#794). The other operand names the type.</item>
/// </list>
/// <para>
/// The verdict comes from <see cref="ScalarLiteralTextRules"/>, the same owner
/// the declared-type walk reads. A text refused in a field position is refused
/// in both of these, with the same code and the same words. Without this pass
/// each would be a route into a value the boundary parser refuses.
/// </para>
/// </summary>
public static class ScalarLiteralSpellingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        var seen = new HashSet<SourceLocation>();

        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var node in Descendants(root.Node))
            {
                if (node is not CallExpr call) continue;
                if (ScalarLiteralConstructors.Classify(call) is not { } spelling) continue;
                Refuse(
                    diagnostics, seen, spelling.TypeName, spelling.Literal,
                    $"the type the `{spelling.TypeName}` literal names");
            }
        }

        foreach (var operand in ScalarLiteralOperands.Collect(module, allModules))
        {
            Refuse(
                diagnostics, seen, operand.TypeName, operand.Literal,
                $"the `{operand.TypeName}` it is compared with");
        }

        return diagnostics;
    }

    private static void Refuse(
        List<Diagnostic> diagnostics,
        HashSet<SourceLocation> seen,
        string typeName,
        LiteralExpr literal,
        string position)
    {
        var refusal = ScalarLiteralTextRules.Check(
            typeName, literal.RawValue, position, literal.Location);
        // One expression can be enumerated twice (a `check` clause reached
        // through two code roots), so the location de-duplicates.
        if (refusal is not null && seen.Add(literal.Location))
            diagnostics.Add(refusal);
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var child in AstWalk.Children(root))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }
}
