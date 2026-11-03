using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Verification;

/// <summary>
/// One obligation-map CodeLens (#204): the function's summary line, and where
/// a click goes, in LSP coordinates (0-based line and character).
/// </summary>
/// <param name="FunctionName">The function the lens sits above.</param>
/// <param name="Line">1-based line of the function declaration.</param>
/// <param name="Column">1-based column of the function declaration.</param>
/// <param name="Title">The summary, as the docs print it.</param>
/// <param name="TargetLine">0-based line a click moves to.</param>
/// <param name="TargetCharacter">0-based character a click moves to.</param>
public sealed record ObligationCodeLens(
    string FunctionName,
    int Line,
    int Column,
    string Title,
    int TargetLine,
    int TargetCharacter);

/// <summary>
/// Puts each function's obligation map above it as a CodeLens (#204), counted
/// by <see cref="ContractValidator.ObligationsOf"/>, with current measured
/// private rejections supplied by the coordinator. A private function with
/// no own rows navigates to its declaration. Otherwise a click goes to the
/// first row that covers the function when every
/// obligation has one, and otherwise to where the next row goes: the end of
/// its last verify block, or a new block before its body
/// (<see cref="VerifyRowInsertion"/>).
/// </summary>
public static class ObligationCodeLensProvider
{
    /// <summary>The client command a lens runs: it moves the cursor to (uri, line, character).</summary>
    public const string GoToCommand = "trulic.goToObligation";

    public static IReadOnlyList<ObligationCodeLens> GetCodeLenses(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> allModules,
        string source,
        IReadOnlyList<Token> tokens,
        IReadOnlyDictionary<string, FunctionObligations>? measured = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(allModules);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(tokens);

        // One entry for each function with a body, in declaration order, so
        // the pairing holds when two functions share a name (TRULIC2003).
        var functions = module.Declarations.OfType<FunctionDecl>().Where(f => f.Body is not null);
        var lenses = new List<ObligationCodeLens>();
        foreach (var (function, obligations) in functions.Zip(
            ContractValidator.ObligationsOf(module, allModules.Count > 0 ? allModules : [module])))
        {
            var current = measured is not null && measured.TryGetValue($"{module.Name}.{function.Name}", out var observed)
                ? observed : obligations;
            var (line, character) = Target(function, current, source, tokens);
            lenses.Add(new ObligationCodeLens(
                function.Name, function.Location.Line, function.Location.Column, current.Summary, line, character));
        }
        return lenses;
    }

    private static (int Line, int Character) Target(
        FunctionDecl function, FunctionObligations obligations, string source, IReadOnlyList<Token> tokens)
    {
        if (obligations.IsMet
            && function.VerifyBlocks.SelectMany(b => b.Assertions).FirstOrDefault() is { } row)
            return LspPositionConverter.ToLsp(row.Location.Line, row.Location.Column);
        if (function.Visibility == Visibility.Private && !function.VerifyBlocks.Any(b => b.Assertions.Count > 0))
            return LspPositionConverter.ToLsp(function.Location.Line, function.Location.Column);
        if (VerifyRowInsertion.For(source, tokens, function, "") is { } insertion)
            return (insertion.StartLine, insertion.StartCharacter);
        return LspPositionConverter.ToLsp(function.Location.Line, function.Location.Column);
    }
}
