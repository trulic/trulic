using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Refactoring;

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
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> allModules,
        string source,
        IReadOnlyDictionary<string, FunctionObligations>? measured = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(allModules);
        ArgumentNullException.ThrowIfNull(source);

        var functions = module.Declarations.OfType<FunctionDecl>().Where(f => f.Body is not null);
        var lenses = new List<ObligationCodeLens>();
        Trulic.Compiler.Syntax.Tree.SyntaxTree? tree = null;
        foreach (var (function, obligations) in functions.Zip(
            ContractValidator.ObligationsOf(module, allModules.Count > 0 ? allModules : [module])))
        {
            var current = measured is not null && measured.TryGetValue($"{module.Name}.{function.Name}", out var observed)
                ? observed : obligations;
            var (line, character) = Target(function, current, () => tree ??= Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source));
            lenses.Add(new ObligationCodeLens(
                function.Name, function.Location.Line, function.Location.Column, current.Summary, line, character));
        }
        return lenses;
    }

    private static (int Line, int Character) Target(
        FunctionDecl function, FunctionObligations obligations, Func<Trulic.Compiler.Syntax.Tree.SyntaxTree> tree)
    {
        if (obligations.IsMet
            && function.VerifyBlocks.SelectMany(b => b.Assertions).FirstOrDefault() is { } row)
            return LspPositionConverter.ToLsp(row.Location.Line, row.Location.Column);
        if (function.Visibility == Visibility.Private && !function.VerifyBlocks.Any(b => b.Assertions.Count > 0))
            return LspPositionConverter.ToLsp(function.Location.Line, function.Location.Column);
        if (VerifyRowInsertion.For(tree(), function, "") is { } insertion
            && tree().GetLocation(insertion.Span.Start) is var at)
            return LspPositionConverter.ToLsp(at.Line, at.Column);
        return LspPositionConverter.ToLsp(function.Location.Line, function.Location.Column);
    }
}
