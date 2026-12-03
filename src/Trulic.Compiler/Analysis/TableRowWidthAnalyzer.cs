using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

internal static class TableRowWidthAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
    {
        var seen = new HashSet<TableExpr>(RejectionSites.ReferenceComparer<TableExpr>.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            foreach (var table in Tables(root.Node))
            {
                if (!seen.Add(table))
                    continue;

                var columns = table.InputVars.Count;
                foreach (var row in table.Rows)
                {
                    var cells = row.Patterns.Count;
                    if (cells != columns)
                        yield return new Diagnostic(
                            DiagnosticCodes.TableRowWidthMismatch,
                            $"Table row has {cells} {(cells == 1 ? "cell" : "cells")}, "
                            + $"but the table has {columns} {(columns == 1 ? "column" : "columns")}.",
                            DiagnosticSeverity.Error,
                            row.Location);
                }
            }
    }

    private static IEnumerable<TableExpr> Tables(AstNode node)
    {
        if (node is TableExpr table)
            yield return table;
        foreach (var child in AstWalk.Children(node))
            foreach (var nested in Tables(child))
                yield return nested;
    }
}
