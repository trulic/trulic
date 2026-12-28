using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Lsp.Refactoring;
using Trulic.Verification.Fixes;

namespace Trulic.Lsp.Verification;

public sealed record ObligationCodeLens(
    string FunctionName,
    int Line,
    int Column,
    string Title,
    int TargetLine,
    int TargetCharacter);

public static class ObligationCodeLensProvider
{
    public const string GoToCommand = "trulic.goToObligation";

    public static IReadOnlyList<ObligationCodeLens> GetCodeLenses(
        SourceModule module,
        IReadOnlyList<SourceModule> allModules,
        IReadOnlyDictionary<string, FunctionObligations>? measured = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(allModules);

        var tree = module.Tree;
        var functions = ModuleSyntax.Of(tree)!.Declarations.OfType<FunctionDeclarationSyntax>().Where(f => f.Body is not null);
        var lenses = new List<ObligationCodeLens>();
        // ContractValidator still reads the Ast (phase 3 of #1651).
        var written = module.Module;
        foreach (var (function, obligations) in functions.Zip(
            ContractValidator.ObligationsOf(written, allModules.Count > 0 ? [.. allModules.Select(m => m.Module)] : [written])))
        {
            var current = measured is not null && measured.TryGetValue($"{module.Name}.{function.Name}", out var observed)
                ? observed : obligations;
            var (line, character) = Target(function, current, tree);
            lenses.Add(new ObligationCodeLens(
                function.Name!, function.Location.Line, function.Location.Column, current.Summary, line, character));
        }
        return lenses;
    }

    private static (int Line, int Character) Target(
        FunctionDeclarationSyntax function, FunctionObligations obligations, Trulic.Compiler.Syntax.Tree.SyntaxTree tree)
    {
        if (obligations.IsMet
            && function.VerifyBlocks.SelectMany(b => b.Assertions).FirstOrDefault() is { } row)
            return LspPositionConverter.ToLsp(row.Location.Line, row.Location.Column);
        if (function.Visibility == Visibility.Private && !function.VerifyBlocks.Any(b => b.Assertions.Count > 0))
            return LspPositionConverter.ToLsp(function.Location.Line, function.Location.Column);
        if (VerifyRowInsertion.For(tree, function, "") is { } insertion
            && tree.GetLocation(insertion.Span.Start) is var at)
            return LspPositionConverter.ToLsp(at.Line, at.Column);
        return LspPositionConverter.ToLsp(function.Location.Line, function.Location.Column);
    }
}
