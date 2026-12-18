using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

/// <summary>The refusal of a dotted name whose qualifier no import gives it (ADR-0070): an import alias replaces the
/// head, or the import list leaves out the type after the qualifier. Each position that resolves a qualified name
/// reports it with the code of that position and the same fix.</summary>
internal static class QualifierRefusals
{
    /// <summary>The refusal of <paramref name="parts"/>, written at <paramref name="at"/> or later on its line; null
    /// when its qualifier is not the cause.</summary>
    internal static Diagnostic? Of(ModuleAnalysis analysis, IReadOnlyList<string> parts, SourceLocation at, string code) =>
        parts.Count < 2 ? null : Replaced(analysis, parts, at, code) ?? LeftOut(analysis, parts, at, code);

    /// <summary>The refusal of the owner of the rejection <paramref name="form"/>, read as a dotted name.</summary>
    internal static Diagnostic? OfOwner(ModuleAnalysis? analysis, RejectionForm form, SourceLocation at) =>
        analysis is null || form.Owner is null
            ? null
            : Of(analysis, [.. form.Spelling.Split('.').Where(part => part.Length > 0)], at, DiagnosticCodes.UndefinedType);

    private static Diagnostic? Replaced(ModuleAnalysis analysis, IReadOnlyList<string> parts, SourceLocation at, string code)
    {
        if (analysis.AliasesReplacing(parts) is not { Count: > 0 } renamed)
            return null;
        var head = parts[0];
        var path = string.Join(".", parts);
        var rest = path[head.Length..];
        var imports = string.Join(" and ", renamed.Select(import => $"`import {import.Module} as {import.Alias}`"));
        return new Diagnostic(
            code,
            $"Qualified name '{path}' is not defined: {imports} {(renamed.Count == 1 ? "names" : "name")} the module "
                + $"{string.Join(" or ", renamed.Select(import => $"`{import.Alias}`"))}, not `{head}`",
            DiagnosticSeverity.Error,
            at)
        {
            Help = $"write {string.Join(" or ", renamed.Select(import => $"`{import.Alias}{rest}`"))}; an import alias replaces the module's last segment",
            Fix = renamed.Count == 1 && HeadToken(analysis.Module.SyntaxTree, at, parts) is { } token
                ? new SourceFix($"Write `{renamed[0].Alias}{rest}`",
                    [new SourceChange(token.Location, token.EndLocation, renamed[0].Alias)])
                : null,
        };
    }

    private static Diagnostic? LeftOut(ModuleAnalysis analysis, IReadOnlyList<string> parts, SourceLocation at, string code)
    {
        if (analysis.LeftOutQualifier(parts) is not var (qualifier, type, module))
            return null;
        // No list can bring a private type in.
        if (VisibilityAnalyzer.IsPrivateType(analysis.ModuleNamed(module), type))
            return SymbolTable.PrivateReference(type, module, at);
        var import = (VariantDomains.TryModuleSyntax(analysis.Module)?.Imports ?? [])
            .FirstOrDefault(candidate => candidate.ModulePath == module
                && ImportBindings.QualifiersOf(candidate).Contains(qualifier));
        var spelled = import is null
            ? $"import {module}"
            : $"import {module}{(import.Alias is { } alias ? $" as {alias}" : "")} {{ {string.Join(", ", import.TypeList)} }}";
        return new Diagnostic(
            code,
            $"Qualified name '{string.Join(".", parts)}' is not defined: the import list of `{spelled}` leaves out `{type}`",
            DiagnosticSeverity.Error,
            at)
        {
            Help = $"add `{type}` to `{spelled}`; a qualifier reaches only the names its import brings in",
            MissingImport = new MissingImport(module, type) { Qualifier = qualifier },
        };
    }

    /// <summary>The token of the head of <paramref name="parts"/>: the first one at or after <paramref name="at"/> on
    /// its line that the next segment follows after a dot. Null when the line holds no such spelling.</summary>
    private static SyntaxToken? HeadToken(SyntaxTree tree, SourceLocation at, IReadOnlyList<string> parts)
    {
        var offset = tree.GetOffset(at);
        if (offset < 0)
            return null;
        for (SyntaxToken? token = tree.FindToken(offset); token is not null && token.Location.Line == at.Line;
             token = token.NextToken())
        {
            if (token.Span.Start >= offset && token.Text == parts[0]
                && token.NextToken() is { Kind: TokenKind.Dot } dot && dot.NextToken() is { } next && next.Text == parts[1])
                return token;
        }
        return null;
    }
}
