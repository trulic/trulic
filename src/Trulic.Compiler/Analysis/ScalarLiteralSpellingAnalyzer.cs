using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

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
        if (refusal is not null && seen.Add(literal.Location))
            diagnostics.Add(refusal);
    }
}
