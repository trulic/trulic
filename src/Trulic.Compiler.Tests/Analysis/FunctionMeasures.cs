using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Complexity and branch sites of one function, typed in the fixture module
/// that declares it, so the typed table sees every type the fixture declares.
/// A function a test builds as a tree has no fixture, so it is typed alone.
/// </summary>
internal static class FunctionMeasures
{
    private static readonly ConditionalWeakTable<FunctionDecl, ModuleDecl> Fixtures = new();

    /// <summary>The first function of a fixture source.</summary>
    public static FunctionDecl Parse(string source) => In(TrulicParser.Parse(source))[0];

    /// <summary>The functions of <paramref name="module"/>, each measured in it.</summary>
    public static IReadOnlyList<FunctionDecl> In(ModuleDecl module)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        foreach (var function in functions)
            Fixtures.AddOrUpdate(function, module);
        return functions;
    }

    /// <summary><paramref name="replacement"/>, measured in the fixture module of
    /// <paramref name="original"/> with the replacement in its place.</summary>
    public static FunctionDecl Replacing(FunctionDecl original, FunctionDecl replacement)
    {
        var module = ModuleOf(original);
        Fixtures.AddOrUpdate(replacement, module with
        {
            Declarations = module.Declarations
                .Select(declaration => ReferenceEquals(declaration, original) ? replacement : declaration).ToList(),
        });
        return replacement;
    }

    public static int Complexity(FunctionDecl function) =>
        CyclomaticComplexity.Of(function, ModuleAnalysis.Build(ModuleOf(function)));

    public static IEnumerable<BranchSite> Sites(FunctionDecl function) =>
        BranchSites.Enumerate(function, ModuleAnalysis.Build(ModuleOf(function)));

    private static ModuleDecl ModuleOf(FunctionDecl function) =>
        Fixtures.TryGetValue(function, out var module)
            ? module
            : new ModuleDecl("Test", [], [function], null, function.Location);

}
