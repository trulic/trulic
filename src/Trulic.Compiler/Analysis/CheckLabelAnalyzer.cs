using System.Collections.Generic;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class CheckLabelAnalyzer
{
    private const int MaxLabelLength = 48;

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        return module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? Analyze(syntax)
            : [];
    }

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleSyntax module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDeclarationSyntax alias:
                    ValidateScope($"type `{alias.Name ?? ""}`", alias.Checks, diagnostics);
                    break;
                case ShapeDeclarationSyntax shape:
                    ValidateScope($"shape `{shape.Name ?? ""}`", shape.Checks, diagnostics);
                    ValidateTransitions($"shape `{shape.Name ?? ""}`", shape.Transitions, diagnostics);
                    break;
                case EntityDeclarationSyntax entity:
                    ValidateScope($"entity `{entity.Name ?? ""}`", entity.Checks, diagnostics);
                    ValidateTransitions($"entity `{entity.Name ?? ""}`", entity.Transitions, diagnostics);
                    break;
                case UnionDeclarationSyntax union:
                    ValidateTransitions($"union `{union.Name ?? ""}`", union.Transitions, diagnostics);
                    break;
                case FunctionDeclarationSyntax func:
                    ValidateScope($"function `{func.Name ?? ""}`", func.Checks, diagnostics);
                    break;
            }
        }

        return diagnostics;
    }

    private static void ValidateTransitions(
        string owner, TransitionsBlockSyntax? transitions, List<Diagnostic> diagnostics)
    {
        if (transitions is null)
            return;

        var arrowChecks = new List<CheckClauseSyntax>();
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                arrowChecks.AddRange(arrow.Checks);
            if (entry.Clauses is { } clauses)
                arrowChecks.AddRange(clauses.Checks);
        }
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    arrowChecks.AddRange(arrow.Checks);
        ValidateScope($"the transitions block on {owner}", arrowChecks, diagnostics);
    }

    private static void ValidateScope(
        string container, IReadOnlyList<CheckClauseSyntax> checks, List<Diagnostic> diagnostics)
    {
        var counts = new Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var check in checks)
            if (check.Label is not null)
                counts[check.Label] = counts.TryGetValue(check.Label, out var c) ? c + 1 : 1;

        foreach (var check in checks)
        {
            var label = check.Label;
            if (label is null)
                continue;

            if (!IsValidLabel(label))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidCheckLabelFormat,
                    $"check label '{label}' in {container} is not a valid label — a label must match " +
                    $"[a-zA-Z][a-zA-Z0-9_-]* and be 1–{MaxLabelLength} characters",
                    DiagnosticSeverity.Error,
                    check.Location));
            }

            if (counts[label] > 1)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateCheckLabel,
                    $"check label '{label}' is declared more than once in {container}; check labels must be " +
                    "unique within their declaration — rename one",
                    DiagnosticSeverity.Error,
                    check.Location));
            }
        }
    }

    private static bool IsValidLabel(string label)
    {
        if (label.Length == 0 || label.Length > MaxLabelLength)
            return false;

        if (!IsAsciiLetter(label[0]))
            return false;

        for (var i = 1; i < label.Length; i++)
        {
            var ch = label[i];
            if (!IsAsciiLetter(ch) && !IsAsciiDigit(ch) && ch != '_' && ch != '-')
                return false;
        }

        return true;
    }

    private static bool IsAsciiLetter(char ch) =>
        (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z');

    private static bool IsAsciiDigit(char ch) => ch >= '0' && ch <= '9';
}
