using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Benchmarks;

internal sealed record NativeMutationIdentity(
    string Target, string SubjectKind, string Operator, int Line, int Column,
    int EndLine, int EndColumn, string Original, string Replacement, ulong VariantModuleHash, ulong VariantLogicHash);

/// <summary>One expected variant. <c>Fragment</c> inside <c>Anchor</c> is the
/// variant's span. The source edit replaces that fragment with
/// <c>EditedFragment</c>, or, when <c>Body</c> is given, replaces the body
/// fragment instead: a parameter transposition spans the signature but edits
/// the reads in the body.</summary>
internal sealed record NativeMutationSite(
    string Function, string Operator, string Anchor, string Fragment, string EditedFragment,
    string? Original = null, string? Replacement = null, NativeBodyEdit? Body = null);

internal sealed record NativeBodyEdit(string Anchor, string Fragment, string EditedFragment);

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
        var end = start + site.Fragment.Length;
        var endLine = line + site.Fragment.Count(c => c == '\n');
        var endColumn = end - source.LastIndexOf('\n', end - 1);
        var changedSource = site.Body is { } body
            ? Edit(source, body.Anchor, body.Fragment, body.EditedFragment)
            : source[..start] + site.EditedFragment + source[(start + site.Fragment.Length)..];
        var (changedModule, diagnostics) = TrulicParser.TryParse(changedSource);
        if (changedModule is null || diagnostics.Count != 0)
            throw new InvalidOperationException("The independently edited native variant does not parse cleanly.");
        var target = module + "." + site.Function;
        return new NativeMutationIdentity(target, "Function", site.Operator, line, column,
            endLine, endColumn, site.Original ?? site.Fragment,
            site.Replacement ?? site.EditedFragment, LogicHasher.HirModuleHash(HirBinder.Bind([changedModule])[0]),
            LogicHasher.ComputeTargetHashes([changedModule])[target]);
    }

    private static string Edit(string source, string anchor, string fragment, string edited)
    {
        var anchorStart = source.IndexOf(anchor, StringComparison.Ordinal);
        if (anchorStart < 0 || source.IndexOf(anchor, anchorStart + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("A native catalog body anchor is missing or ambiguous.");
        var withinAnchor = anchor.IndexOf(fragment, StringComparison.Ordinal);
        if (withinAnchor < 0)
            throw new InvalidOperationException("A native catalog body fragment is outside its anchor.");
        var start = anchorStart + withinAnchor;
        return source[..start] + edited + source[(start + fragment.Length)..];
    }

    private const string MemberSourceArms =
        "(\"none\", _) => \"none\"\n    (_, \"none\") => \"none\"\n    (\"links\", _) => \"links\"\n    (_, \"links\") => \"links\"";

    private static readonly NativeMutationSite[] CliSites =
    [
        new("NeedsCompileDefault", "ParameterTransposition",
            "pure NeedsCompileDefault(\n  command: String,\n  buildInvocation: Boolean,\n  requestsHelp: Boolean\n)",
            "buildInvocation: Boolean,\n  requestsHelp: Boolean", "requestsHelp: Boolean,\n  buildInvocation: Boolean",
            "(buildInvocation: Boolean, requestsHelp: Boolean)", "(requestsHelp: Boolean, buildInvocation: Boolean)",
            Body: new("return command == \"compile\" && buildInvocation && !requestsHelp",
                "buildInvocation && !requestsHelp", "requestsHelp && !buildInvocation")),
        new("NeedsCompileDefault", "BooleanConnectiveSwap", "return command == \"compile\" && buildInvocation && !requestsHelp",
            "command == \"compile\" && buildInvocation && !requestsHelp", "command == \"compile\" && buildInvocation || !requestsHelp", "&&", "||"),
        new("NeedsCompileDefault", "BooleanConnectiveSwap", "return command == \"compile\" && buildInvocation && !requestsHelp",
            "command == \"compile\" && buildInvocation", "(command == \"compile\" || buildInvocation)", "&&", "||"),
        new("NeedsCompileDefault", "RelationalSwap", "return command == \"compile\" && buildInvocation && !requestsHelp",
            "command == \"compile\"", "command != \"compile\"", "==", "!="),
        new("NeedsCompileDefault", "NegationRemoval", "return command == \"compile\" && buildInvocation && !requestsHelp",
            "!requestsHelp", "requestsHelp"),
        Arm("ReportKindOf", "\"junit\"", "ReportKind.Junit", "ReportKind.Trx"),
        Arm("ReportKindOf", "\"trx\"", "ReportKind.Trx", "ReportKind.Cobertura"),
        Arm("ReportKindOf", "\"cobertura\"", "ReportKind.Cobertura", "ReportKind.Proofs"),
        Arm("ReportKindOf", "\"proofs\"", "ReportKind.Proofs", "ReportKind.Diagnostics"),
        Arm("ReportKindOf", "\"diagnostics\"", "ReportKind.Diagnostics", "ReportKind.Unknown"),
        Arm("ReportKindOf", "_", "ReportKind.Unknown", "ReportKind.Junit"),
        Arm("ProofArtifactIsChecked", "GeneratedAndChecked", "true", "false"),
        Arm("ProofArtifactIsChecked", "_", "false", "true"),
        new("MemberSource", "ParameterTransposition",
            "pure MemberSource(requested: String, limit: String)", "requested: String, limit: String", "limit: String, requested: String",
            "(requested: String, limit: String)", "(limit: String, requested: String)",
            Body: new("return match (requested, limit)", "requested, limit", "limit, requested")),
        new("MemberSource", "ArmReorder", MemberSourceArms, MemberSourceArms,
            "(_, \"none\") => \"none\"\n    (\"links\", _) => \"links\"\n    (_, \"links\") => \"links\"\n    (\"none\", _) => \"none\"",
            "(\"none\", _); (_, \"links\")", "(_, \"links\"); (\"none\", _)"),
        new("MemberSource", "ArmReorder", MemberSourceArms, "(_, \"none\") => \"none\"\n    (\"links\", _) => \"links\"",
            "(\"links\", _) => \"links\"\n    (_, \"none\") => \"none\"",
            "(_, \"none\"); (\"links\", _)", "(\"links\", _); (_, \"none\")"),
        new("SupportsMigration", "ParameterTransposition",
            "pure SupportsMigration(source: String, target: String)", "source: String, target: String", "target: String, source: String",
            "(source: String, target: String)", "(target: String, source: String)",
            Body: new("return source == \"0.4\" && target == \"0.5\"", "source == \"0.4\" && target", "target == \"0.4\" && source")),
        new("SupportsMigration", "BooleanConnectiveSwap", "return source == \"0.4\" && target == \"0.5\"",
            "source == \"0.4\" && target == \"0.5\"", "source == \"0.4\" || target == \"0.5\"", "&&", "||"),
        new("SupportsMigration", "RelationalSwap", "return source == \"0.4\" && target == \"0.5\"", "source == \"0.4\"", "source != \"0.4\"", "==", "!="),
        new("SupportsMigration", "RelationalSwap", "return source == \"0.4\" && target == \"0.5\"", "target == \"0.5\"", "target != \"0.5\"", "==", "!="),
        Cell("PlanInstructions", "(Conflict, _)", "InstructionEdit.Decline", "InstructionEdit.Add"),
        Cell("PlanInstructions", "(Absent, false)", "InstructionEdit.Add", "InstructionEdit.Remove"),
        Cell("PlanInstructions", "(Intact, true)", "InstructionEdit.Remove", "InstructionEdit.Unchanged"),
        Cell("PlanInstructions", "(_, _)", "InstructionEdit.Unchanged", "InstructionEdit.Decline"),
    ];

    private static readonly NativeMutationSite[] LspSites =
    [
        Arm("CompletionRendering", "Keyword", "LspCompletionKind.Keyword", "LspCompletionKind.Class"),
        Arm("CompletionRendering", "Type", "LspCompletionKind.Class", "LspCompletionKind.Function"),
        Arm("CompletionRendering", "Function", "LspCompletionKind.Function", "LspCompletionKind.Constant"),
        Arm("CompletionRendering", "Constant", "LspCompletionKind.Constant", "LspCompletionKind.Field"),
        Arm("CompletionRendering", "Field", "LspCompletionKind.Field", "LspCompletionKind.Variable"),
        Arm("CompletionRendering", "Variable", "LspCompletionKind.Variable", "LspCompletionKind.EnumMember"),
        Arm("CompletionRendering", "EnumMember", "LspCompletionKind.EnumMember", "LspCompletionKind.Keyword"),
        Arm("SymbolRendering", "Module", "LspSymbolKind.Module", "LspSymbolKind.Class"),
        Arm("SymbolRendering", "Shape", "LspSymbolKind.Class", "LspSymbolKind.Enum"),
        Arm("SymbolRendering", "Union", "LspSymbolKind.Enum", "LspSymbolKind.Interface"),
        Arm("SymbolRendering", "Enum", "LspSymbolKind.Enum", "LspSymbolKind.Interface"),
        Arm("SymbolRendering", "Error", "LspSymbolKind.Enum", "LspSymbolKind.Interface"),
        Arm("SymbolRendering", "Trait", "LspSymbolKind.Interface", "LspSymbolKind.Function"),
        Arm("SymbolRendering", "Function", "LspSymbolKind.Function", "LspSymbolKind.Constant"),
        Arm("SymbolRendering", "Constant", "LspSymbolKind.Constant", "LspSymbolKind.TypeParameter"),
        Arm("SymbolRendering", "TypeAlias", "LspSymbolKind.TypeParameter", "LspSymbolKind.Key"),
        Arm("SymbolRendering", "Tag", "LspSymbolKind.Key", "LspSymbolKind.Field"),
        Arm("SymbolRendering", "Field", "LspSymbolKind.Field", "LspSymbolKind.EnumMember"),
        Arm("SymbolRendering", "Variant", "LspSymbolKind.EnumMember", "LspSymbolKind.Module"),
        Arm("SymbolRendering", "Member", "LspSymbolKind.EnumMember", "LspSymbolKind.Module"),
    ];

    private static readonly NativeMutationSite[] WorstOfSites =
    [
        new("WorstOf", "RelationalSwap", "return SeverityRank(a) >= SeverityRank(b) ? a : b", "SeverityRank(a) >= SeverityRank(b)", "SeverityRank(a) > SeverityRank(b)", ">=", ">"),
        new("WorstOf", "ParameterTransposition", "pure WorstOf(a: VerificationState, b: VerificationState)",
            "a: VerificationState, b: VerificationState", "b: VerificationState, a: VerificationState",
            "(a: VerificationState, b: VerificationState)", "(b: VerificationState, a: VerificationState)",
            Body: new("return SeverityRank(a) >= SeverityRank(b) ? a : b",
                "SeverityRank(a) >= SeverityRank(b) ? a : b",
                "SeverityRank(b) >= SeverityRank(a) ? b : a")),
    ];

    private static NativeMutationSite Cell(string function, string pattern, string before, string after) =>
        new(function, "TableCellFlip", pattern + " => " + before, before, after);

    private static NativeMutationSite Arm(string function, string pattern, string before, string after) =>
        new(function, "MatchArmResultStep", pattern + " => " + before, before, after);
}
