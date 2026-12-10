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
                            MatchArms(match, decision, liveArms, held), Matched: null, Direct: true);
                    var heldName = NextMatchTemp("subject");
                    var heldSubject = new OrderedSubject(
                        MatchSubjectType(match), heldName, held,
                        HandlingIntentMergeStatement(decision.Handling is { SubjectEmits: true }, heldName));
                    return new StagedDecision(branchId, [heldSubject], MatchArms(match, decision, liveArms, heldName), Matched: null);
                }
                var subjectName = NextMatchTemp("subject");
                var matched = flagged ? NextMatchTemp("matched") : null;
                var subject = new OrderedSubject(
                    MatchSubjectType(match), subjectName, EmitMatchSubject(match),
                    HandlingIntentMergeStatement(decision.Handling is { SubjectEmits: true }, subjectName));
                return new StagedDecision(branchId, [subject], MatchArms(match, decision, liveArms, subjectName), matched);
            }
            case TableExpr table when decision.Kind == CoreDecisionKind.Table && decision.Scrutinees.Length == table.InputVars.Count:
            {
                var liveRows = LiveRows(table);
                if (_emitBranchTracking) RecordTableSite(branchId, table, liveRows);
                if (value && CanEmitDirectBooleanTable(table, liveRows))
                {
                    var input = new OrderedSubject(string.Empty, string.Empty, Emit(table.InputVars[0]));
                    return new StagedDecision(branchId, [input], TableRows(table, decision, liveRows, [input]), Matched: null, Direct: true);
                }
                var subjects = TableSubjects(table);
                var matched = flagged ? NextMatchTemp("matched") : null;
                return new StagedDecision(branchId, subjects, TableRows(table, decision, liveRows, subjects), matched);
            }
            default:
                throw Unpaired(written, decision);
        }
    }

    /// <summary>The branch <paramref name="decision"/> lowers the arm or row <paramref name="index"/> of
    /// <paramref name="written"/> to.</summary>
    private static CoreBranch BranchOf(CoreDecision decision, int index, AstNode written) =>
        decision.Branches.FirstOrDefault(branch => branch.SourceIndex == index) ?? throw Unpaired(written, decision);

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

    /// <summary>Each live arm of <paramref name="match"/>, tested as the branch <paramref name="decision"/> lowers it
    /// to, over the scrutinee <paramref name="subjectName"/> holds.</summary>
    private IReadOnlyList<OrderedArm> MatchArms(
        MatchExpr match, CoreDecision decision, IReadOnlyList<(MatchArm Arm, int Index)> liveArms, string subjectName)
    {
        var scope = MatchScope(match, decision, subjectName);
        return [.. liveArms.Select(live =>
        {
            var branch = BranchOf(decision, live.Index, live.Arm);
            return new OrderedArm(
                live.Index, () => BranchCondition(branch, scope, live.Arm.Guard), live.Arm.Body, () => DirectPattern(branch));
        })];
    }

    /// <summary>The scrutinee of <paramref name="match"/> as <paramref name="subjectName"/>, with the type it holds: a
    /// subject whose rejections the arms take holds the call's result.</summary>
    private DecisionScope MatchScope(MatchExpr match, CoreDecision decision, string subjectName) =>
        new(decision, [new Held(subjectName, decision.Handling is not null
            ? null
            : match.EmissionSubjectType as BoundType ?? PatternSubjectTypeOf(match.Subject) ?? decision.Scrutinees[0].Local.Type)],
            match.Arms.Select(arm => arm.Pattern));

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

    /// <summary>Each live row of <paramref name="table"/>, tested as the branch <paramref name="decision"/> lowers it
    /// to, over the columns <paramref name="subjects"/> hold.</summary>
    private IReadOnlyList<OrderedArm> TableRows(
        TableExpr table, CoreDecision decision, IReadOnlyList<(TableRow Row, int Index)> liveRows, IReadOnlyList<OrderedSubject> subjects)
    {
        var scope = new DecisionScope(decision, [.. subjects.Select((subject, column) =>
            new Held(subject.Name, ColumnType(table, column) ?? decision.Scrutinees[column].Local.Type))],
            table.Rows.SelectMany(row => row.Patterns));
        return [.. liveRows.Select(live =>
        {
            var branch = BranchOf(decision, live.Index, live.Row.Result);
            return new OrderedArm(
                live.Index, () => BranchCondition(branch, scope, guard: null), live.Row.Result, () => DirectPattern(branch));
        })];
    }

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
