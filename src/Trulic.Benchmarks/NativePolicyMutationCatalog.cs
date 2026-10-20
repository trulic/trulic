using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

internal sealed record NativeMutationIdentity(
    string Target, string SubjectKind, string Operator, int Line, int Column,
    int EndLine, int EndColumn, string Original, string Replacement, ulong VariantModuleHash, ulong VariantLogicHash);

internal sealed record NativeMutationSite(
    string Function, string Operator, string Anchor, string Fragment, string EditedFragment,
    string? Original = null, string? Replacement = null);

internal static class NativePolicyMutationCatalog
{
    public static NativeMutationIdentity[] Expected(string scope, string source, string module)
    {
        var sites = scope switch
        {
            "cli" => CliSites,
            "lsp" => LspSites,
            "worstof" => WorstOfSites,
            _ => throw new InvalidOperationException("Unknown native mutation fixture."),
        };
        return sites.Select(site => IdentityOf(site, source, module))
            .OrderBy(identity => identity.Line).ThenBy(identity => identity.Column).ToArray();
    }

    private static NativeMutationIdentity IdentityOf(NativeMutationSite site, string source, string module)
    {
        var anchorStart = source.IndexOf(site.Anchor, StringComparison.Ordinal);
        if (anchorStart < 0 || source.IndexOf(site.Anchor, anchorStart + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("A native catalog source anchor is missing or ambiguous.");
        var withinAnchor = site.Anchor.IndexOf(site.Fragment, StringComparison.Ordinal);
        if (withinAnchor < 0)
            throw new InvalidOperationException("A native catalog fragment is outside its anchor.");
        var start = anchorStart + withinAnchor;
        var line = source.AsSpan(0, start).Count('\n') + 1;
        var previousLine = source.LastIndexOf('\n', Math.Max(0, start - 1));
        var column = start - previousLine;
        if (site.Fragment.Contains('\n'))
            throw new InvalidOperationException("Native catalog spans must occupy one source line.");
        var changedSource = source[..start] + site.EditedFragment + source[(start + site.Fragment.Length)..];
        var (changedModule, diagnostics) = TrulicParser.TryParse(changedSource);
        if (changedModule is null || diagnostics.Count != 0)
            throw new InvalidOperationException("The independently edited native variant does not parse cleanly.");
        var target = module + "." + site.Function;
        return new NativeMutationIdentity(target, "Function", site.Operator, line, column,
            line, column + site.Fragment.Length, site.Original ?? site.Fragment,
            site.Replacement ?? site.EditedFragment, LogicHasher.NodeHash(changedModule),
            LogicHasher.ComputeTargetHashes([changedModule])[target]);
    }

    private static readonly NativeMutationSite[] CliSites =
    [
        Cell("LoggerSelection", "(Unknown, _) => LoggerDecision.RejectUnknownFormat", "LoggerDecision.RejectUnknownFormat", "LoggerDecision.RejectFileWithoutFormat"),
        Cell("LoggerSelection", "(NoLogger, true) => LoggerDecision.RejectFileWithoutFormat", "LoggerDecision.RejectFileWithoutFormat", "LoggerDecision.Proceed"),
        Cell("LoggerSelection", "(_, _) => LoggerDecision.Proceed", "LoggerDecision.Proceed", "LoggerDecision.RejectUnknownFormat"),
        Cell("FailOnSelection", "(true, true, _) => FailOnMode.RejectBothFlags", "FailOnMode.RejectBothFlags", "FailOnMode.RejectNoneOnAdditive"),
        Cell("FailOnSelection", "(true, _, true) => FailOnMode.RejectNoneOnAdditive", "FailOnMode.RejectNoneOnAdditive", "FailOnMode.RejectBothFlags"),
        new("StateFailsBuild", "BooleanConnectiveSwap", "(AddToDefault, _, _) => mentioned || inDefaultSet", "mentioned || inDefaultSet", "mentioned && inDefaultSet", "||", "&&"),
        Cell("StateFailsBuild", "(_, _, _) => false", "false", "true"),
        Cell("EmptyInputVerdict", "(true, _) => EmptyInputDecision.Proceed", "EmptyInputDecision.Proceed", "EmptyInputDecision.AllowEmpty"),
        Cell("EmptyInputVerdict", "(_, true) => EmptyInputDecision.AllowEmpty", "EmptyInputDecision.AllowEmpty", "EmptyInputDecision.RejectEmpty"),
        Cell("EmptyInputVerdict", "(_, _) => EmptyInputDecision.RejectEmpty", "EmptyInputDecision.RejectEmpty", "EmptyInputDecision.Proceed"),
    ];

    private static readonly NativeMutationSite[] LspSites =
    [
        Arm("CompletionRendering", "Keyword", "LspCompletionKind.Keyword", "LspCompletionKind.Class"),
        Arm("CompletionRendering", "Type", "LspCompletionKind.Class", "LspCompletionKind.Function"),
        Arm("CompletionRendering", "Function", "LspCompletionKind.Function", "LspCompletionKind.Field"),
        Arm("CompletionRendering", "Field", "LspCompletionKind.Field", "LspCompletionKind.Variable"),
        Arm("CompletionRendering", "Variable", "LspCompletionKind.Variable", "LspCompletionKind.EnumMember"),
        Arm("CompletionRendering", "EnumMember", "LspCompletionKind.EnumMember", "LspCompletionKind.Keyword"),
        Arm("SymbolRendering", "Module", "LspSymbolKind.Module", "LspSymbolKind.Class"),
        Arm("SymbolRendering", "Shape", "LspSymbolKind.Class", "LspSymbolKind.Enum"),
        Arm("SymbolRendering", "Union", "LspSymbolKind.Enum", "LspSymbolKind.Interface"),
        Arm("SymbolRendering", "Enum", "LspSymbolKind.Enum", "LspSymbolKind.Interface"),
        Arm("SymbolRendering", "Error", "LspSymbolKind.Enum", "LspSymbolKind.Interface"),
        Arm("SymbolRendering", "Trait", "LspSymbolKind.Interface", "LspSymbolKind.Function"),
        Arm("SymbolRendering", "Function", "LspSymbolKind.Function", "LspSymbolKind.TypeParameter"),
        Arm("SymbolRendering", "TypeAlias", "LspSymbolKind.TypeParameter", "LspSymbolKind.Key"),
        Arm("SymbolRendering", "Tag", "LspSymbolKind.Key", "LspSymbolKind.Event"),
        Arm("SymbolRendering", "Projection", "LspSymbolKind.Event", "LspSymbolKind.Field"),
        Arm("SymbolRendering", "Field", "LspSymbolKind.Field", "LspSymbolKind.EnumMember"),
        Arm("SymbolRendering", "Variant", "LspSymbolKind.EnumMember", "LspSymbolKind.Module"),
        Arm("SymbolRendering", "Member", "LspSymbolKind.EnumMember", "LspSymbolKind.Module"),
    ];

    private static readonly NativeMutationSite[] WorstOfSites =
    [
        new("WorstOf", "RelationalSwap", "return if (SeverityRank(a) >= SeverityRank(b))", "SeverityRank(a) >= SeverityRank(b)", "SeverityRank(a) > SeverityRank(b)", ">=", ">"),
    ];

    private static NativeMutationSite Cell(string function, string anchor, string before, string after) =>
        new(function, "TableCellFlip", anchor, before, after);

    private static NativeMutationSite Arm(string function, string pattern, string before, string after) =>
        new(function, "MatchArmResultStep", pattern + " => " + before, before, after);
}
