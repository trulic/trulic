using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Complexity and branch sites of one function, typed in a module that holds
/// only that function. A fixture with no scalar field pattern reads nothing
/// else from the typed table.
/// </summary>
internal static class FunctionMeasures
{
    public static int Complexity(FunctionDecl function) =>
        CyclomaticComplexity.Of(function, AnalysisOf(function));

    public static IEnumerable<BranchSite> Sites(FunctionDecl function) =>
        BranchSites.Enumerate(function, AnalysisOf(function));

    private static ModuleAnalysis AnalysisOf(FunctionDecl function) =>
        ModuleAnalysis.Build(new ModuleDecl("Test", [], [function], null, function.Location));
}
