using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Checks that transition blocks cover all variants of the target union type.
/// Emits warnings for uncovered variants.
/// </summary>
public static class TransitionAnalyzer
{
    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDecl shape, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();

        if (shape.Transitions is null)
            return diagnostics;

        var transitions = shape.Transitions;

        // Find the field type for the transition target
        var targetField = shape.Fields
            .FirstOrDefault(f => f.Name == transitions.TargetField);

        if (targetField is null)
            return diagnostics;

        // Resolve the union type
        var entry = symbols.ResolveType(targetField.Type.Name);
        if (entry?.Declaration is not UnionDecl unionDecl)
            return diagnostics;

        // Collect all declared variants
        var allVariants = new HashSet<string>(
            unionDecl.Variants.Select(v => v.Name));

        // Collect all source variants used in transition arrows
        var coveredVariants = new HashSet<string>();
        foreach (var transitionEntry in transitions.Entries)
        {
            foreach (var arrow in transitionEntry.Arrows)
            {
                foreach (var source in arrow.SourceVariants)
                    coveredVariants.Add(source);
            }
        }

        // Warn about uncovered variants
        foreach (var variant in allVariants)
        {
            if (!coveredVariants.Contains(variant))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TransitionNotExhaustive,
                    $"Transition on '{transitions.TargetField}' in shape '{shape.Name}' does not cover variant '{variant}'",
                    DiagnosticSeverity.Warning,
                    transitions.Location));
            }
        }

        return diagnostics;
    }

    // -----------------------------------------------------------------------
    // Projection when-handler exhaustiveness
    // -----------------------------------------------------------------------

    public static IReadOnlyList<Diagnostic> CheckProjectionExhaustiveness(
        ProjectionDecl projection, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();

        var entry = symbols.ResolveType(projection.EventUnion.Name);
        if (entry?.Declaration is not UnionDecl unionDecl)
            return diagnostics;

        var allVariants = new HashSet<string>(unionDecl.Variants.Select(v => v.Name), StringComparer.Ordinal);
        var coveredVariants = new HashSet<string>(projection.Handlers.Select(h => h.EventVariantName), StringComparer.Ordinal);

        foreach (var variant in allVariants)
        {
            if (!coveredVariants.Contains(variant))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveProjection,
                    $"Projection '{projection.Name}' does not handle variant '{variant}' of '{projection.EventUnion.Name}'",
                    DiagnosticSeverity.Error,
                    projection.Location));
            }
        }

        return diagnostics;
    }

    // -----------------------------------------------------------------------
    // Decision table exhaustiveness and reachability analysis
    // -----------------------------------------------------------------------

    public static IReadOnlyList<Diagnostic> CheckTableExhaustiveness(FunctionDecl func)
    {
        var diagnostics = new List<Diagnostic>();
        if (func.Body is null) return diagnostics;

        foreach (var table in FindTables(func.Body))
        {
            CheckTable(table, diagnostics);
        }

        return diagnostics;
    }

    private static void CheckTable(TableExpr table, List<Diagnostic> diagnostics)
    {
        var inputCount = table.InputVars.Count;

        // Check for shadowed rows: if a wildcard-only row appears before non-wildcard rows
        var wildcardRowIndex = -1;
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var isAllWildcard = table.Rows[i].Patterns.All(IsWildcard);
            if (isAllWildcard)
            {
                wildcardRowIndex = i;
                break;
            }
        }

        if (wildcardRowIndex >= 0 && wildcardRowIndex < table.Rows.Count - 1)
        {
            for (var i = wildcardRowIndex + 1; i < table.Rows.Count; i++)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnreachableTableRow,
                    $"Table row {i + 1} is unreachable because row {wildcardRowIndex + 1} matches all cases",
                    DiagnosticSeverity.Warning,
                    table.Rows[i].Location));
            }
        }

        // Boolean exhaustiveness check: if all inputs are boolean-typed
        // (we detect boolean domain by checking if patterns use true/false literals)
        var isBooleanDomain = DetectBooleanDomain(table, inputCount);
        if (isBooleanDomain)
        {
            CheckBooleanExhaustiveness(table, inputCount, diagnostics);
        }
        else if (wildcardRowIndex < 0)
        {
            // For non-boolean domains without a wildcard row, warn
            var hasComparisonPattern = table.Rows.Any(r =>
                r.Patterns.Any(p => p is BinaryExpr { Left: IdentifierExpr { Name: "_" } }));
            if (hasComparisonPattern)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.NonExhaustiveTable,
                    "Decision table with comparison patterns should include a wildcard (_) catch-all row",
                    DiagnosticSeverity.Warning,
                    table.Location));
            }
        }
    }

    private static bool DetectBooleanDomain(TableExpr table, int inputCount)
    {
        if (table.Rows.Count == 0) return false;

        // All non-wildcard patterns must be boolean literals for this to be a boolean domain
        var hasAnyBooleanPattern = false;
        foreach (var row in table.Rows)
        {
            foreach (var pattern in row.Patterns)
            {
                if (IsWildcard(pattern))
                    continue;

                if (pattern is LiteralExpr { Kind: LiteralKind.Boolean })
                {
                    hasAnyBooleanPattern = true;
                }
                else
                {
                    // Non-wildcard, non-boolean pattern → not a boolean domain
                    return false;
                }
            }
        }
        return hasAnyBooleanPattern;
    }

    private static void CheckBooleanExhaustiveness(TableExpr table, int inputCount, List<Diagnostic> diagnostics)
    {
        // Guard against overflow: 1 << n is only valid for n < 31
        if (inputCount > 20) return;

        // Generate all possible boolean combinations
        var totalCombinations = 1 << inputCount;
        var covered = new HashSet<string>();

        foreach (var row in table.Rows)
        {
            if (row.Patterns.All(IsWildcard))
            {
                // Wildcard covers everything
                return;
            }

            var combo = string.Join(",", row.Patterns.Select(p =>
            {
                if (IsWildcard(p)) return "*";
                if (p is LiteralExpr { Kind: LiteralKind.Boolean } lit)
                    return lit.RawValue;
                return "?";
            }));

            // Expand wildcards
            ExpandBooleanCombination(combo.Split(','), 0, new List<string>(), covered);
        }

        if (covered.Count < totalCombinations)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.NonExhaustiveTable,
                $"Decision table is not exhaustive; {totalCombinations - covered.Count} boolean combination(s) are not covered",
                DiagnosticSeverity.Warning,
                table.Location));
        }
    }

    private static void ExpandBooleanCombination(string[] parts, int index, List<string> current, HashSet<string> result)
    {
        if (index == parts.Length)
        {
            result.Add(string.Join(",", current));
            return;
        }

        if (parts[index] == "*")
        {
            current.Add("true");
            ExpandBooleanCombination(parts, index + 1, current, result);
            current[current.Count - 1] = "false";
            ExpandBooleanCombination(parts, index + 1, current, result);
            current.RemoveAt(current.Count - 1);
        }
        else
        {
            current.Add(parts[index]);
            ExpandBooleanCombination(parts, index + 1, current, result);
            current.RemoveAt(current.Count - 1);
        }
    }

    private static bool IsWildcard(AstNode pattern) =>
        pattern is IdentifierExpr { Name: "_" };

    private static IEnumerable<TableExpr> FindTables(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var t in FindTables(stmt))
                        yield return t;
                if (block.TrailingExpr is not null)
                    foreach (var t in FindTables(block.TrailingExpr))
                        yield return t;
                break;
            case ReturnStatement ret:
                foreach (var t in FindTables(ret.Value))
                    yield return t;
                break;
            case LetStatement let:
                foreach (var t in FindTables(let.Value))
                    yield return t;
                break;
            case IfStatement ifs:
                foreach (var t in FindTables(ifs.Condition))
                    yield return t;
                foreach (var t in FindTables(ifs.ThenBlock))
                    yield return t;
                if (ifs.ElseBlock is not null)
                    foreach (var t in FindTables(ifs.ElseBlock))
                        yield return t;
                break;
            case ExprStatement expr:
                foreach (var t in FindTables(expr.Expression))
                    yield return t;
                break;
            case CallExpr call:
                foreach (var arg in call.Arguments)
                    foreach (var t in FindTables(arg))
                        yield return t;
                break;
            case BinaryExpr bin:
                foreach (var t in FindTables(bin.Left))
                    yield return t;
                foreach (var t in FindTables(bin.Right))
                    yield return t;
                break;
            case WithExpr with:
                foreach (var t in FindTables(with.Base))
                    yield return t;
                foreach (var assignment in with.Assignments)
                    foreach (var t in FindTables(assignment))
                        yield return t;
                break;
            case TableExpr table:
                yield return table;
                break;
        }
    }
}
