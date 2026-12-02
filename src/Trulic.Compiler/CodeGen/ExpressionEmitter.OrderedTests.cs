using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The ordered-test lowering a <c>match</c> and a <c>table</c> share (#1340):
/// each subject is staged once, each live arm or row is an independent test
/// in source order, and the non-exhaustive throw follows the last test. The
/// lowering never asks what C# would judge exhaustive. A match has one
/// subject; a table has one per column, and a row's test is the conjunction
/// of its cells' tests. The dead arms and rows are already gone: the coverage
/// owner (<see cref="MatchArmSubsumption.LiveArms(MatchExpr, ModuleAnalysis)"/>,
/// <see cref="MatchArmSubsumption.LiveRows"/>) decides which run.
/// </summary>
public static partial class ExpressionEmitter
{
    /// <summary>A staged subject: its C# type, its temp and its value.</summary>
    private readonly record struct OrderedSubject(string Type, string Name, string Value);

    /// <summary>A live arm or row: its source index (the branch outcome), its
    /// test over the staged subjects, and its body. The test is emitted when
    /// the lowering reaches the arm, so names and branch ids keep the order
    /// the source gives them.</summary>
    private readonly record struct OrderedArm(int Index, Func<string> Test, AstNode Body);

    /// <summary>The decision as an expression: a local function body that
    /// returns the first arm whose test holds.</summary>
    private static string EmitOrderedValue(
        IReadOnlyList<OrderedSubject> subjects, IReadOnlyList<OrderedArm> arms,
        string resultType, int branchId, Func<AstNode, string>? emitBody)
    {
        var sb = new StringBuilder();
        sb.Append($"((global::System.Func<{resultType}>)(() =>\n");
        sb.AppendLine("        {");
        foreach (var subject in subjects)
            sb.AppendLine($"            {subject.Type} {subject.Name} = {subject.Value};");
        foreach (var arm in arms)
        {
            var test = arm.Test();
            var recordedBody = EmitRecordedOutcome(branchId, arm.Index, arm.Body, emitBody);
            sb.AppendLine("            {");
            sb.AppendLine($"                if ({test})");
            sb.AppendLine("                {");
            sb.AppendLine($"                    return {recordedBody};");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
        }
        sb.AppendLine($"            throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        sb.Append("        }))()");
        return sb.ToString();
    }

    /// <summary>The decision as the value of a <c>return</c>: each arm returns
    /// from the function, so nothing is allocated.</summary>
    private static string EmitOrderedReturn(
        IReadOnlyList<OrderedSubject> subjects, IReadOnlyList<OrderedArm> arms, string indent,
        int branchId, string? resultReturnType, string? resultErrorType)
    {
        var sb = new StringBuilder();
        foreach (var subject in subjects)
            sb.AppendLine($"{indent}{subject.Type} {subject.Name} = {subject.Value};");
        foreach (var arm in arms)
        {
            var test = arm.Test();
            var result = EmitRecordedOutcome(branchId, arm.Index, arm.Body,
                body => EmitResultOk(
                    body is ExprStatement { Expression: var expression } ? expression : body,
                    resultReturnType, resultErrorType));
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    if ({test})");
            sb.AppendLine($"{indent}        return {ReturnOperand(result)};");
            sb.AppendLine($"{indent}}}");
        }
        sb.AppendLine($"{indent}throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        return sb.ToString();
    }

    /// <summary>The decision as the value of a <c>let</c>: the first arm whose
    /// test holds assigns <paramref name="target"/>, so nothing is
    /// allocated.</summary>
    private static string EmitOrderedAssignment(
        IReadOnlyList<OrderedSubject> subjects, IReadOnlyList<OrderedArm> arms, string target,
        string matchedName, string indent, int branchId, Func<AstNode, string> emitArm)
    {
        var sb = new StringBuilder();
        foreach (var subject in subjects)
            sb.AppendLine($"{indent}{subject.Type} {subject.Name} = {subject.Value};");
        sb.AppendLine($"{indent}bool {matchedName} = false;");
        foreach (var arm in arms)
        {
            var test = arm.Test();
            var result = EmitRecordedOutcome(branchId, arm.Index, arm.Body, emitArm);
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    if (!{matchedName} && ({test}))");
            sb.AppendLine($"{indent}    {{");
            sb.AppendLine($"{indent}        {matchedName} = true;");
            sb.AppendLine($"{indent}        {target} = {result};");
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine($"{indent}}}");
        }
        sb.AppendLine($"{indent}if (!{matchedName})");
        sb.AppendLine($"{indent}    throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        return sb.ToString();
    }

    /// <summary>A match's live arms, each tested against its one subject.</summary>
    private static IReadOnlyList<OrderedArm> MatchArms(
        MatchExpr match, IReadOnlyList<(MatchArm Arm, int Index)> liveArms, string subjectName) =>
        [.. liveArms.Select(live => new OrderedArm(live.Index, () =>
        {
            var (pattern, guard) = EmitArm(() => EmitArmPattern(match, live.Arm.Pattern), live.Arm.Guard);
            return IndependentArmTest(match, live.Arm.Pattern, subjectName, pattern, guard);
        }, live.Arm.Body))];

    /// <summary>The test of one cell against its staged subject: a wildcard
    /// holds, a leading comparison compares, and any other pattern is an
    /// <c>is</c> test.</summary>
    private static string IndependentTest(bool handled, AstNode sourcePattern, string subject, string pattern) =>
        pattern == "_" ? "true"
            : !handled
              && ComparisonPatterns.AsLeadingOperatorPattern(sourcePattern) is { Operator: var op }
              && pattern.StartsWith(op + " ", StringComparison.Ordinal)
                ? $"{subject} {op} {pattern[(op.Length + 1)..]}"
                : $"{subject} is {pattern}";

    // -------------------------------------------------------------------
    // Tables
    // -------------------------------------------------------------------

    /// <summary>The rows a table runs (<see cref="MatchArmSubsumption.LiveRows"/>).</summary>
    private static IReadOnlyList<(TableRow Row, int Index)> LiveRows(TableExpr table) =>
        MatchArmSubsumption.LiveRows(table, _typeAnalysis);

    /// <summary>Registers a table's decision point: one outcome per live row,
    /// at the row's result, as a match registers its live arms.</summary>
    private static void RecordTableSite(int branchId, TableExpr table, IReadOnlyList<(TableRow Row, int Index)> liveRows) =>
        BranchTableCollector.Record(new EmittedBranchSite(branchId, BranchSiteKind.Table, table.Location,
            [.. liveRows.Select(live => new BranchOutcome(live.Index, live.Row.Result.Location, live.Row.Result.End))]));

    /// <summary>The type a column is matched at: the type the rewrite unwraps
    /// it to (<see cref="TableExpr.EmissionColumnTypes"/>), else the binder's
    /// type of the column.</summary>
    private static BoundType? ColumnType(TableExpr table, int column) =>
        table.EmissionColumnTypes?[column] as BoundType ?? PatternSubjectTypeOf(table.InputVars[column]);

    private static string ColumnTypeName(TableExpr table, int column) =>
        table.EmissionColumnTypes?[column] is BoundType unwrapped
            ? CommonEmitter.SpellBoundType(unwrapped, BoundTypeNamespace)
            : PatternSubjectTypeOf(table.InputVars[column]) is { } bound
                ? CommonEmitter.ResolveType(bound)
                : "var";

    /// <summary>Each column staged once, in column order.</summary>
    private static List<OrderedSubject> TableSubjects(TableExpr table)
    {
        var subjects = new List<OrderedSubject>();
        for (var i = 0; i < table.InputVars.Count; i++)
        {
            var value = Emit(table.InputVars[i]);
            subjects.Add(new OrderedSubject(ColumnTypeName(table, i), NextMatchTemp("column"), value));
        }
        return subjects;
    }

    /// <summary>A table's live rows, each the conjunction of its cells' tests
    /// and the member tests its scalar patterns add. A row with another cell
    /// count than the table has columns is tested as one tuple, so the host
    /// refuses it (CS8502, probes/1023-table-row-wider-than-its-columns)
    /// rather than the lowering dropping a cell or reading a missing one as a
    /// wildcard.</summary>
    private static IReadOnlyList<OrderedArm> TableRows(
        TableExpr table, IReadOnlyList<(TableRow Row, int Index)> liveRows, IReadOnlyList<OrderedSubject> subjects) =>
        [.. liveRows.Select(live => new OrderedArm(live.Index, () =>
        {
            var cells = new List<string>();
            var (_, when) = EmitArm(() =>
            {
                for (var i = 0; i < live.Row.Patterns.Count; i++)
                    cells.Add(i < subjects.Count
                        ? EmitPatternOver(live.Row.Patterns[i], table.InputVars[i], ColumnType(table, i))
                        : EmitPattern(live.Row.Patterns[i]));
                return "";
            }, null);
            if (live.Row.Patterns.Count != subjects.Count)
                return $"({string.Join(", ", subjects.Select(subject => subject.Name))}) is ({string.Join(", ", cells)})";
            var tests = cells
                .Select((cell, i) => IndependentTest(handled: false, live.Row.Patterns[i], subjects[i].Name, cell))
                .Where(test => test != "true")
                .ToList();
            var test = tests.Count == 0 ? "true" : string.Join(" && ", tests);
            return when.Length == 0 ? test : $"{test} && ({when[6..]})";
        }, live.Row.Result))];

    /// <summary>Whether a table is a match's direct Boolean switch: one
    /// Boolean column and exactly its two literal rows, both live. C# sees
    /// that switch as exhaustive, and it allocates nothing.</summary>
    private static bool CanEmitDirectBooleanTable(TableExpr table, IReadOnlyList<(TableRow Row, int Index)> liveRows)
    {
        if (table.InputVars.Count != 1 || table.Rows.Count != 2 || liveRows.Count != 2
            || table.ColumnCoverageDomains is not [MatchArmSubsumption.CoverageDomain { Kind: MatchArmSubsumption.CoverageKind.Boolean }])
            return false;
        var values = new HashSet<string>(liveRows
            .Select(live => live.Row.Patterns.Count == 1 ? live.Row.Patterns[0] : null)
            .OfType<LiteralExpr>()
            .Where(literal => literal.Kind == LiteralKind.Boolean)
            .Select(literal => literal.RawValue), StringComparer.Ordinal);
        return values.SetEquals(["true", "false"]);
    }

    private static string EmitTable(TableExpr table, Func<AstNode, string>? emitResult = null,
        string? orderedResultType = null)
    {
        var slot = TakeBranchSlot() ?? (emitResult is null ? UntargetedJoinOf(table) : null);
        if (emitResult is null && slot is not null)
            emitResult = body => EmitBranchValue(body, slot);
        // #42: one branch id per table, one outcome per live row.
        var branchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveRows = LiveRows(table);
        if (_emitBranchTracking) RecordTableSite(branchId, table, liveRows);
        if (CanEmitDirectBooleanTable(table, liveRows))
        {
            var input = Emit(table.InputVars[0]);
            var rows = liveRows.Select(live =>
                $"{EmitPatternOver(live.Row.Patterns[0], table.InputVars[0], ColumnType(table, 0))} => "
                + EmitRecordedOutcome(branchId, live.Index, live.Row.Result, emitResult));
            return $"({input} switch {{ {string.Join(", ", rows)} }})";
        }

        var subjects = TableSubjects(table);
        var resultType = orderedResultType ?? (slot is { } target
            ? CommonEmitter.SpellBoundType(MatchLocalResultType(target), BoundTypeNamespace)
            : BranchResultType(table, [.. liveRows.Select(live => live.Row.Result)]));
        return EmitOrderedValue(subjects, TableRows(table, liveRows, subjects), resultType, branchId, emitResult);
    }

    private static string EmitTableReturn(
        TableExpr table, string indent, string? resultReturnType, string? resultErrorType)
    {
        var branchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveRows = LiveRows(table);
        if (_emitBranchTracking) RecordTableSite(branchId, table, liveRows);
        var subjects = TableSubjects(table);
        return EmitOrderedReturn(
            subjects, TableRows(table, liveRows, subjects), indent, branchId, resultReturnType, resultErrorType);
    }

    private static string EmitTableAssignment(
        TableExpr table, string target, string indent, Func<AstNode, string> emitRow)
    {
        var branchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveRows = LiveRows(table);
        if (_emitBranchTracking) RecordTableSite(branchId, table, liveRows);
        var subjects = TableSubjects(table);
        var matchedName = NextMatchTemp("matched");
        return EmitOrderedAssignment(
            subjects, TableRows(table, liveRows, subjects), target, matchedName, indent, branchId, emitRow);
    }
}
