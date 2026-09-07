using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Checks the TEXT of a string literal that names its own scalar. It covers
/// the two positions the declared-type walk in <c>TypeChecker</c> cannot see.
/// <list type="bullet">
/// <item>A literal SPELLING — <c>Instant("2026-01-01")</c> and its siblings
/// (ADR-0029). The head names the type.</item>
/// <item>A target-typed comparison OPERAND — <c>d &gt;= "P1M"</c> over a
/// <c>Duration</c> (#794). The other operand names the type.</item>
/// </list>
/// <para>
/// The verdict comes from <see cref="ScalarLiteralTextRules"/>, the same owner
/// the declared-type walk reads. A text refused in a field position is refused
/// in both of these. The code and the words are the same. Without this pass
/// each would be a route into a value the boundary parser refuses.
/// </para>
/// </summary>
public static class ScalarLiteralSpellingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        var seen = new HashSet<SourceLocation>();


        foreach (var spelling in ScalarLiteralConstructors.Collect(module, analysis))
        {
            Refuse(
                diagnostics, seen, spelling.TypeName, spelling.Literal,
                $"the type the `{spelling.TypeName}` literal names");
        }

        foreach (var operand in ScalarLiteralOperands.Collect(module, analysis))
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
        // A `check` clause reaches two code roots, so one expression can be
        // enumerated twice. The location de-duplicates it.
        if (refusal is not null && seen.Add(literal.Location))
            diagnostics.Add(refusal);
    }
}
