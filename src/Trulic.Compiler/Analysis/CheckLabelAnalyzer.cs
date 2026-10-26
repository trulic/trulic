using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates the optional labels on <c>check</c> clauses (#210). A label is an
/// author-chosen stable identity for a check, used by doc anchors,
/// cross-references, and diagnostics. Two rules apply, both only to clauses that
/// carry a label — omitting a label is never a diagnostic:
/// <list type="bullet">
/// <item><b>Uniqueness</b> (<see cref="DiagnosticCodes.DuplicateCheckLabel"/>):
/// labels are unique within their containing declaration — a type alias, a
/// shape/entity's invariant checks, a function's preconditions, or a transitions
/// block (all arrows across all entries). A shape's invariant checks and its
/// transitions block are independent scopes.</item>
/// <item><b>Format</b> (<see cref="DiagnosticCodes.InvalidCheckLabelFormat"/>):
/// a label must match <c>[a-zA-Z][a-zA-Z0-9_-]*</c> and be 1–48 characters, so
/// it survives as an anchor fragment and a localization key.</item>
/// </list>
/// </summary>
public static class CheckLabelAnalyzer
{
    private const int MaxLabelLength = 48;

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDecl alias:
                    ValidateScope($"type `{alias.Name}`", alias.Checks, diagnostics);
                    break;
                case ShapeDecl shape:
                    ValidateScope($"shape `{shape.Name}`", shape.Checks, diagnostics);
                    ValidateTransitions($"shape `{shape.Name}`", shape.Transitions, diagnostics);
                    break;
                case EntityDecl entity:
                    ValidateScope($"entity `{entity.Name}`", entity.Checks, diagnostics);
                    ValidateTransitions($"entity `{entity.Name}`", entity.Transitions, diagnostics);
                    break;
                case UnionDecl union:
                    ValidateTransitions($"union `{union.Name}`", union.Transitions, diagnostics);
                    break;
                case FunctionDecl func:
                    ValidateScope($"function `{func.Name}`", func.Checks, diagnostics);
                    break;
            }
        }

        return diagnostics;
    }

    private static void ValidateTransitions(
        string owner, TransitionsBlock? transitions, List<Diagnostic> diagnostics)
    {
        if (transitions is null)
            return;

        // A transitions block is a single label scope spanning every arrow of
        // every entry and every fact (#744), distinct from the declaration's
        // own invariant checks. A decorating block's clause is declared once,
        // however many arrows its copies stand on (#744, Q5).
        var arrowChecks = transitions.Entries
            .Concat(transitions.Handles.SelectMany(group => group.Facts))
            .SelectMany(e => e.Arrows)
            .Where(a => !a.ClauseCopy)
            .SelectMany(a => a.Checks)
            .ToList();
        ValidateScope($"the transitions block on {owner}", arrowChecks, diagnostics);
    }

    private static void ValidateScope(
        string container, IReadOnlyList<CheckClause> checks, List<Diagnostic> diagnostics)
    {
        // Count each label's occurrences so every clause of a duplicated label is
        // flagged — the author needs all colliding locations, not just the later
        // ones. Ordinal comparison: labels are identifiers, not culture text.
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

    /// <summary>
    /// A label matches <c>[a-zA-Z][a-zA-Z0-9_-]*</c> and is 1–48 characters.
    /// Validated char-by-char rather than with a regex to keep the analyzer
    /// allocation-free on the hot path and free of ReDoS surface.
    /// </summary>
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
