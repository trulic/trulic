using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ComparisonOperatorAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successType = ExternContracts.GetSuccessType(fn);
            var success = successType.Name;

            foreach (var block in fn.VerifyBlocks)
                CheckRows(
                    block.Assertions, ClaimRowComparison.Scope(success, [], fn, forall: false),
                    ClaimRowComparison.Types(successType, [], fn, forall: false), analysis, diagnostics);
            foreach (var block in fn.ForallBlocks)
                CheckRows(
                    block.Assertions, ClaimRowComparison.Scope(success, block.Bindings, fn, forall: true),
                    ClaimRowComparison.Types(successType, block.Bindings, fn, forall: true),
                    analysis, diagnostics);
        }

        return diagnostics;
    }

    private static void CheckRows(
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            if (!ExpressionTypes.IsOrderingOperator(assertion.Expected.ComparisonOp)) continue;
            if (assertion.Expected.EqualityValue is null) continue;

            var comparison = ClaimRowComparison.Lower(assertion);

            TemporalArithmeticAnalyzer.CheckBinary(comparison, scope, analysis, diagnostics);
            ScalarArithmeticAnalyzer.CheckBinary(comparison, scope, analysis, diagnostics);
            OrderabilityAnalyzer.CheckRelation(comparison, scope, types, analysis, diagnostics);
        }
    }

}
