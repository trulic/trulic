using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    private readonly record struct OrderedSubject(string Type, string Name, string Value, string? AfterBind = null);

    /// <summary>An arm or a row a decision tests in order: <see cref="Test"/> tests the bound scrutinees, and
    /// <see cref="Pattern"/> is the pattern a direct <c>switch</c> over the one scrutinee writes.</summary>
    private readonly record struct OrderedArm(int Index, Func<string> Test, AstNode Body, Func<string> Pattern);

    /// <summary>A <c>match</c> or a <c>table</c> staged from the decision it lowers to: the scrutinees it binds, the arms
    /// it tests in order, its branch site, and the flag that records an arm was taken. A <see cref="Direct"/> decision
    /// over one boolean scrutinee binds no scrutinee and switches on its value.</summary>
    private sealed record StagedDecision(
        int BranchId, IReadOnlyList<OrderedSubject> Subjects, IReadOnlyList<OrderedArm> Arms, string? Matched, bool Direct = false);

    /// <summary>Writes a <c>match</c> or a <c>table</c> whose value the body returns: each live arm or row tests the
    /// scrutinees in a block of its own and returns its value.</summary>
    private void WriteDecisionReturn(IndentedCodeWriter writer, CoreDecision decision, AstNode written, StatementFrame frame)
    {
        var staged = StageDecision(decision, written, flagged: false);
        WriteSubjects(writer, staged.Subjects);
        foreach (var arm in staged.Arms)
        {
            var test = arm.Test();
            var result = EmitRecordedOutcome(staged.BranchId, arm.Index, arm.Body,
                body => EmitResultOk(
                    body is ExprStatement { Expression: var expression } ? expression : body,
                    frame.ReturnType, frame.ErrorType));
            using (writer.Block())
            {
                writer.WriteRenderedLine($"if ({test})");
                using (writer.Indent())
                    writer.WriteRenderedLine($"return {ReturnOperand(result)};");
            }
        }
        writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
    }

    /// <summary>Writes a <c>match</c> or a <c>table</c> whose value a <c>let</c> holds: the first live arm or row whose
    /// test holds assigns its value to <paramref name="target"/>.</summary>
    private void WriteDecisionAssignment(
        IndentedCodeWriter writer, CoreDecision decision, AstNode written, string target, Func<AstNode, string> emitArm)
    {
        var staged = StageDecision(decision, written, flagged: true);
        var matched = staged.Matched!;
        WriteSubjects(writer, staged.Subjects);
        writer.WriteLine($"bool {matched} = false;");
        foreach (var arm in staged.Arms)
        {
            var test = arm.Test();
            var result = EmitRecordedOutcome(staged.BranchId, arm.Index, arm.Body, emitArm);
            using (writer.Block())
            {
                writer.WriteRenderedLine($"if (!{matched} && ({test}))");
                using (writer.Block())
                {
                    writer.WriteLine($"{matched} = true;");
                    writer.WriteRenderedLine($"{target} = {result};");
                }
            }
        }
        writer.WriteLine($"if (!{matched})");
        using (writer.Indent())
            writer.WriteLine($"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
    }

    /// <summary>Stages <paramref name="written"/> from <paramref name="decision"/>: a <c>match</c> binds its one
    /// scrutinee and a <c>table</c> one per column, and each live arm or row takes the branch that lowers it. In a value
    /// position (<paramref name="value"/>) a decision over one boolean scrutinee with a <c>true</c> and a <c>false</c>
    /// arm stays direct.</summary>
    private StagedDecision StageDecision(CoreDecision decision, AstNode written, bool flagged, bool value = false)
    {
        var branchId = _emitBranchTracking ? NextBranchId() : 0;
        switch (written)
        {
            case MatchExpr match when decision is { Kind: CoreDecisionKind.Match, Scrutinees.Length: 1 }:
            {
                var liveArms = LiveArms(match);
                if (_emitBranchTracking) RecordMatchSite(branchId, match, liveArms);
                if (value)
                {
                    var held = EmitMatchSubject(match);
                    if (CanEmitDirectBooleanSwitch(match, liveArms))
                        return new StagedDecision(
                            branchId, [new OrderedSubject(string.Empty, string.Empty, held)],
                            Branched(decision, MatchArms(match, liveArms, held)), Matched: null, Direct: true);
                    var heldName = NextMatchTemp("subject");
                    var heldSubject = new OrderedSubject(
                        MatchSubjectType(match), heldName, held,
                        HandlingIntentMergeStatement(decision.Handling is { SubjectEmits: true }, heldName));
                    return new StagedDecision(branchId, [heldSubject], Branched(decision, MatchArms(match, liveArms, heldName)), Matched: null);
                }
                var subjectName = NextMatchTemp("subject");
                var matched = flagged ? NextMatchTemp("matched") : null;
                var subject = new OrderedSubject(
                    MatchSubjectType(match), subjectName, EmitMatchSubject(match),
                    HandlingIntentMergeStatement(decision.Handling is { SubjectEmits: true }, subjectName));
                return new StagedDecision(branchId, [subject], Branched(decision, MatchArms(match, liveArms, subjectName)), matched);
            }
            case TableExpr table when decision.Kind == CoreDecisionKind.Table && decision.Scrutinees.Length == table.InputVars.Count:
            {
                var liveRows = LiveRows(table);
                if (_emitBranchTracking) RecordTableSite(branchId, table, liveRows);
                if (value && CanEmitDirectBooleanTable(table, liveRows))
                {
                    var input = new OrderedSubject(string.Empty, string.Empty, Emit(table.InputVars[0]));
                    return new StagedDecision(branchId, [input], Branched(decision, TableRows(table, liveRows, [input])), Matched: null, Direct: true);
                }
                var subjects = TableSubjects(table);
                var matched = flagged ? NextMatchTemp("matched") : null;
                return new StagedDecision(branchId, subjects, Branched(decision, TableRows(table, liveRows, subjects)), matched);
            }
            default:
                throw Unpaired(written, decision);
        }
    }

    /// <summary><paramref name="arms"/>, each of which <paramref name="decision"/> lowers to a branch.</summary>
    private static IReadOnlyList<OrderedArm> Branched(CoreDecision decision, IReadOnlyList<OrderedArm> arms)
    {
        foreach (var arm in arms)
            if (!decision.Branches.Any(branch => branch.SourceIndex == arm.Index))
                throw Unpaired(arm.Body, decision);
        return arms;
    }

    private static void WriteSubjects(IndentedCodeWriter writer, IReadOnlyList<OrderedSubject> subjects)
    {
        foreach (var subject in subjects)
        {
            writer.WriteRenderedLine($"{subject.Type} {subject.Name} = {subject.Value};");
            if (subject.AfterBind is not null)
                writer.WriteRenderedLine(subject.AfterBind);
        }
    }

    /// <summary>A <c>match</c> or a <c>table</c> in a value position, from the decision it lowers to. A direct
    /// decision switches on its scrutinee; any other binds its scrutinees in a lambda whose first live arm or row whose
    /// test holds returns its value. <paramref name="emitArm"/> writes each arm's value, by default at the slot the
    /// decision fills; <paramref name="resultType"/> is the type the lambda returns, by default that slot's or the join
    /// of the arms.</summary>
    private string EmitDecisionValue(AstNode written, Func<AstNode, string>? emitArm = null, string? resultType = null)
    {
        var decision = _session.Nodes.DecisionOf(written);
        var slot = TakeBranchSlot() ?? (emitArm is null ? UntargetedJoinOf(written) : null);
        if (emitArm is null && slot is not null)
            emitArm = body => EmitBranchValue(body, slot);
        var staged = StageDecision(decision, written, flagged: false, value: true);
        if (staged.Direct)
        {
            var arms = staged.Arms.Select(arm =>
                $"{arm.Pattern()} => " + EmitRecordedOutcome(staged.BranchId, arm.Index, arm.Body, emitArm));
            return $"({staged.Subjects[0].Value} switch {{ {string.Join(", ", arms)} }})";
        }
        resultType ??= slot is { } target
            ? Common.SpellBoundType(MatchLocalResultType(target), BoundTypeNamespace)
            : BranchResultType(written, [.. staged.Arms.Select(arm => arm.Body)]);
        var sb = new StringBuilder();
        sb.Append($"((global::System.Func<{resultType}>)(() =>\n");
        sb.AppendLine("        {");
        foreach (var subject in staged.Subjects)
        {
            sb.AppendLine($"            {subject.Type} {subject.Name} = {subject.Value};");
            if (subject.AfterBind is not null)
                sb.AppendLine($"            {subject.AfterBind}");
        }
        foreach (var arm in staged.Arms)
        {
            var test = arm.Test();
            var recordedBody = EmitRecordedOutcome(staged.BranchId, arm.Index, arm.Body, emitArm);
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

    private IReadOnlyList<OrderedArm> MatchArms(
        MatchExpr match, IReadOnlyList<(MatchArm Arm, int Index)> liveArms, string subjectName) =>
        [.. liveArms.Select(live => new OrderedArm(live.Index, () =>
        {
            var (pattern, guard) = EmitArm(() => EmitArmPattern(match, live.Arm.Pattern), live.Arm.Guard);
            return IndependentArmTest(match, live.Arm.Pattern, subjectName, pattern, guard);
        }, live.Arm.Body, () => EmitArmPattern(match, live.Arm.Pattern)))];

    private static string IndependentTest(bool handled, AstNode sourcePattern, string subject, string pattern) =>
        pattern == "_" ? "true"
            : !handled
              && ComparisonPatterns.AsLeadingOperatorPattern(sourcePattern) is { Operator: var op }
              && pattern.StartsWith(op + " ", StringComparison.Ordinal)
                ? $"{subject} {op} {pattern[(op.Length + 1)..]}"
                : $"{subject} is {pattern}";

    private IReadOnlyList<(TableRow Row, int Index)> LiveRows(TableExpr table) =>
        MatchArmSubsumption.LiveRows(table, _typeAnalysis);

    private void RecordTableSite(int branchId, TableExpr table, IReadOnlyList<(TableRow Row, int Index)> liveRows) =>
        Branches.Record(new EmittedBranchSite(branchId, BranchSiteKind.Table, table.Location,
            [.. liveRows.Select(live => new BranchOutcome(live.Index, live.Row.Result.Location, live.Row.Result.End))]));

    private BoundType? ColumnType(TableExpr table, int column) =>
        table.EmissionColumnTypes?[column] as BoundType ?? PatternSubjectTypeOf(table.InputVars[column]);

    private string ColumnTypeName(TableExpr table, int column) =>
        table.EmissionColumnTypes?[column] is BoundType unwrapped
            ? Common.SpellBoundType(unwrapped, BoundTypeNamespace)
            : PatternSubjectTypeOf(table.InputVars[column]) is { } bound
                ? Common.ResolveType(bound)
                : "var";

    private List<OrderedSubject> TableSubjects(TableExpr table)
    {
        var subjects = new List<OrderedSubject>();
        for (var i = 0; i < table.InputVars.Count; i++)
        {
            var value = Emit(table.InputVars[i]);
            subjects.Add(new OrderedSubject(ColumnTypeName(table, i), NextMatchTemp("column"), value));
        }
        return subjects;
    }

    private IReadOnlyList<OrderedArm> TableRows(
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
        }, live.Row.Result, () => EmitPatternOver(live.Row.Patterns[0], table.InputVars[0], ColumnType(table, 0))))];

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
}
