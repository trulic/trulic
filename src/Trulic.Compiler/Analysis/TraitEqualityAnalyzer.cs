using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class TraitEqualityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable table) =>
        Analyze(module, table, ModuleAnalysis.Build(module));

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable table, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (table is null) throw new System.ArgumentNullException(nameof(table));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();

        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsEquality))
            {
                if (site.Node is not BinaryExpr b) continue;
                var trait = TypedTrait(b.Left, analysis) ?? TypedTrait(b.Right, analysis);
                if (trait is not null)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitOperandEquality,
                        Message(b.Operator, trait),
                        DiagnosticSeverity.Error,
                        b.Location));
            }
        }

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    CheckVerifyRowEquality(ExternContracts.GetSuccessType(func).Name, func.VerifyBlocks, table, diagnostics);
                    CheckVerifyRowEquality(ExternContracts.GetSuccessType(func).Name, func.ForallBlocks, table, diagnostics);
                    break;
                case TypeAliasDecl alias:
                    CheckVerifyRowEquality(alias.BaseType.Name, alias.VerifyBlocks, table, diagnostics);
                    break;
            }
        }

        return diagnostics;
    }

    private static bool IsEquality(AstNode node) =>
        node is BinaryExpr { Operator: "==" or "!=" };

    private static void CheckVerifyRowEquality(
        string successType, IEnumerable<VerifyBlock> blocks,
        SymbolTable table, List<Diagnostic> diagnostics)
    {
        if (table.ResolveType(successType)?.Declaration is not TraitDecl) return;
        foreach (var block in blocks)
            CheckAssertions(successType, block.Assertions, diagnostics);
    }

    private static void CheckVerifyRowEquality(
        string successType, IEnumerable<ForallBlock> blocks,
        SymbolTable table, List<Diagnostic> diagnostics)
    {
        if (table.ResolveType(successType)?.Declaration is not TraitDecl) return;
        foreach (var block in blocks)
            CheckAssertions(successType, block.Assertions, diagnostics);
    }

    private static void CheckAssertions(
        string successType, IReadOnlyList<VerifyAssertion> assertions, List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            var expected = assertion.Expected;
            if (expected.EqualityValue is null || expected.ComparisonOp is not ("==" or "!="))
                continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TraitOperandEquality,
                Message(expected.ComparisonOp, successType),
                DiagnosticSeverity.Error,
                assertion.Location));
        }
    }

    private static string Message(string op, string trait) =>
        $"operator `{op}` is not defined on trait-typed operand (trait `{trait}`) — " +
        "a trait is a structural view with no declared equality, so `==`/`!=` would fall back to " +
        "reference equality. Compare the implementing declaration (the shape or entity) instead";

    private static string? TypedTrait(AstNode operand, ModuleAnalysis analysis) =>
        analysis.Typed.TypeOf(operand) is { } type
        && analysis.ResolvedDeclarationOf(type)?.Declaration is TraitDecl trait
            ? trait.Name
            : null;
}
