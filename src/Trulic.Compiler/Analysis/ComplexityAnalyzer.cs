using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Computes Trulic Cyclomatic Complexity (TCC) and table complexity
/// for verification obligation scaling.
/// </summary>
public static class ComplexityAnalyzer
{
    /// <summary>
    /// Computes TCC for a function body.
    /// Start TCC = 1, +1 for each if/else-if, +1 for each &amp;&amp;/|| in conditions,
    /// +(arms-1) for match expressions. Table expressions do NOT add to TCC.
    /// </summary>
    public static int ComputeTCC(FunctionDecl func)
    {
        if (func.Body is null) return 1;
        return 1 + ComputeBlockComplexity(func.Body);
    }

    /// <summary>
    /// Counts distinct right-hand-side values in a table expression.
    /// </summary>
    public static int ComputeTableComplexity(TableExpr table)
    {
        var distinctValues = new HashSet<string>();
        foreach (var row in table.Rows)
            distinctValues.Add(NormalizeExpr(row.Result));
        return distinctValues.Count;
    }

    /// <summary>
    /// Computes the required number of distinct execution traces a
    /// function's happy-path verifies must collectively exercise
    /// (#42). For TCC-only functions: <c>1 + floor((TCC - 1) / 4)</c>.
    /// For functions with a single table expression at TCC=1: the
    /// table's distinct-RHS count. For mixed shapes: the max of both.
    /// <para>
    /// Renamed from <see cref="RequiredHappyPaths"/> per the
    /// 2026-05-27 grilling — the semantic shifted from counting verify
    /// rows to counting distinct execution-trace fingerprints. The
    /// formula is unchanged; only the obligation interpretation moved.
    /// </para>
    /// </summary>
    public static int RequiredDistinctTraces(FunctionDecl func) =>
        RequiredHappyPaths(func);

    /// <summary>
    /// Computes the required number of happy-path verifications for a function.
    /// </summary>
    public static int RequiredHappyPaths(FunctionDecl func)
    {
        if (func.Body is null) return 0;

        var tables = new List<TableExpr>();
        CollectTables(func.Body, tables);

        var tcc = ComputeTCC(func);
        var totalTableComplexity = 0;
        foreach (var table in tables)
            totalTableComplexity += ComputeTableComplexity(table);

        bool hasOnlyTable = tables.Count > 0 && tcc == 1;

        if (hasOnlyTable)
            return totalTableComplexity;

        var tccBased = 1 + (tcc - 1) / 4;

        if (tables.Count > 0)
            return Math.Max(tccBased, totalTableComplexity);

        return tccBased;
    }

    private static int ComputeBlockComplexity(Block block)
    {
        int complexity = 0;
        foreach (var stmt in block.Statements)
            complexity += ComputeNodeComplexity(stmt);
        if (block.TrailingExpr is not null)
            complexity += ComputeNodeComplexity(block.TrailingExpr);
        return complexity;
    }

    private static int ComputeNodeComplexity(AstNode node)
    {
        switch (node)
        {
            case IfStatement ifStmt:
                int c = 1; // +1 for the if
                c += CountBooleanOperators(ifStmt.Condition);
                c += ComputeBlockComplexity(ifStmt.ThenBlock);
                if (ifStmt.ElseBlock is not null)
                {
                    // Check if else block is an else-if (single IfStatement inside)
                    if (ifStmt.ElseBlock.Statements.Count == 1
                        && ifStmt.ElseBlock.Statements[0] is IfStatement)
                    {
                        c += ComputeNodeComplexity(ifStmt.ElseBlock.Statements[0]);
                    }
                    else
                    {
                        c += ComputeBlockComplexity(ifStmt.ElseBlock);
                    }
                }
                return c;

            case MatchExpr matchExpr:
                int mc = matchExpr.Arms.Count > 0 ? matchExpr.Arms.Count - 1 : 0;
                foreach (var arm in matchExpr.Arms)
                {
                    if (arm.Guard is not null)
                        mc += 1 + CountBooleanOperators(arm.Guard);
                    mc += ComputeNodeComplexity(arm.Body);
                }
                return mc;

            case LetStatement let:
                return ComputeNodeComplexity(let.Value);

            case ReturnStatement ret:
                return ComputeNodeComplexity(ret.Value);

            case ExprStatement expr:
                return ComputeNodeComplexity(expr.Expression);

            case Block block:
                return ComputeBlockComplexity(block);

            // Table expressions do NOT add to TCC
            case TableExpr:
                return 0;

            default:
                return 0;
        }
    }

    private static int CountBooleanOperators(AstNode condition)
    {
        if (condition is BinaryExpr bin)
        {
            if (bin.Operator == "&&" || bin.Operator == "||")
                return 1 + CountBooleanOperators(bin.Left) + CountBooleanOperators(bin.Right);
            return CountBooleanOperators(bin.Left) + CountBooleanOperators(bin.Right);
        }
        return 0;
    }

    private static void CollectTables(AstNode node, List<TableExpr> tables)
    {
        switch (node)
        {
            case TableExpr table:
                tables.Add(table);
                break;
            case Block block:
                foreach (var stmt in block.Statements)
                    CollectTables(stmt, tables);
                if (block.TrailingExpr is not null)
                    CollectTables(block.TrailingExpr, tables);
                break;
            case ReturnStatement ret:
                CollectTables(ret.Value, tables);
                break;
            case LetStatement let:
                CollectTables(let.Value, tables);
                break;
            case IfStatement ifStmt:
                CollectTables(ifStmt.ThenBlock, tables);
                if (ifStmt.ElseBlock is not null)
                    CollectTables(ifStmt.ElseBlock, tables);
                break;
            case MatchExpr match:
                foreach (var arm in match.Arms)
                    CollectTables(arm.Body, tables);
                break;
            case ExprStatement expr:
                CollectTables(expr.Expression, tables);
                break;
        }
    }

    private static string NormalizeExpr(AstNode node)
    {
        return node switch
        {
            LiteralExpr lit => $"{lit.Kind}:{lit.RawValue}",
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr qid => string.Join(".", qid.Parts),
            BinaryExpr bin => $"({NormalizeExpr(bin.Left)}{bin.Operator}{NormalizeExpr(bin.Right)})",
            UnaryExpr un => $"({un.Operator}{NormalizeExpr(un.Operand)})",
            CallExpr call => $"{NormalizeExpr(call.Target)}({string.Join(",", call.Arguments.Select(NormalizeExpr))})",
            MemberAccessExpr m => $"{NormalizeExpr(m.Object)}.{m.MemberName}",
            _ => node.GetType().Name
        };
    }
}
